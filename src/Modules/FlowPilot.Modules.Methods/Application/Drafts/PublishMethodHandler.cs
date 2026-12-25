using System.Text.Json;
using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Application.Drafts;

internal sealed class PublishMethodHandler(IMethodsUnitOfWork unitOfWork)
{
    private const string VerifiedActorKey = "verified";
    private const string AnonymousActorKey = "anonymous";

    public async Task<PublishWavelengthScanMethodResult> HandleAsync(
        Guid methodId,
        PublishWavelengthScanMethodRequest request,
        CancellationToken ct = default,
        string? updatedBy = null,
        MethodVerifiedPrincipal? principal = null,
        Func<string, bool>? validateEquation = null)
    {
        if (request.RequestId == Guid.Empty || request.ExpectedDraftVersion <= 0)
            return new(Issues: [new("requestId", "InvalidPublishRequest", "发布需要有效的请求标识和草稿版本。")]);

        var actorKey = principal is not null ? VerifiedActorKey : AnonymousActorKey;
        var requestDigest = principal is null
            ? null
            : MethodCommandDigest.Compute(JsonSerializer.SerializeToElement(
                new { methodId, request.ExpectedDraftVersion, request.ExpectedLibraryVersion },
                MethodCommandDigest.JsonOptions));

        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);

        // A retry may arrive after the current draft advanced. Reconcile the original command first.
        await tx.AcquireAdvisoryLockAsync($"methods.publish:{request.RequestId:D}", ct).ConfigureAwait(false);
        var receipt = await tx.Receipts.ReadPublishReceiptAsync(request.RequestId, actorKey, principal, ct).ConfigureAwait(false);
        if (receipt is not null)
        {
            if (receipt.ExpectedLibraryVersion != request.ExpectedLibraryVersion ||
                receipt.MethodId != methodId ||
                receipt.DraftVersion != request.ExpectedDraftVersion ||
                requestDigest is not null && !requestDigest.AsSpan().SequenceEqual(receipt.Digest))
                return new(RequestConflict: true);

            var original = await tx.Methods.GetRevisionRequiredAsync(receipt.RevisionId, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return new(Revision: original);
        }

        if (await tx.Receipts.HasConflictingPublishReceiptAsync(
                request.RequestId, isLegacy: principal is null, AnonymousActorKey, ct).ConfigureAwait(false))
            return new(RequestConflict: true);

        var methodHead = await tx.Methods.LockForUpdateAndGetHeadAsync(methodId, ct).ConfigureAwait(false);
        if (methodHead is null)
            return new(NotFound: true);

        if (methodHead.ArchivedAtUtc is not null)
            return new(Archived: true);

        if (request.ExpectedLibraryVersion is { } expected && methodHead.LibraryVersion != expected ||
            !methodHead.HasDraft || methodHead.DraftVersion != request.ExpectedDraftVersion)
        {
            var revisions = await tx.Methods.ListRevisionSummariesAsync(methodId, ct).ConfigureAwait(false);
            var currentMethod = methodHead.ToDetail(revisions);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return new(CurrentMethod: currentMethod);
        }

        var configuration = methodHead.Configuration;
        var validation = MethodConfigurationRules.Validate(methodHead.Name, methodHead.Description, configuration);
        if (!validation.IsValid)
            return new(Issues: validation.Issues);

        if (configuration.Processing is { } processing &&
            processing.PreProcessChain.Concat(processing.PostProcessChain).Any(step =>
                step is { Enabled: true, Type: "Equation" } &&
                (step.Equation is null || validateEquation?.Invoke(step.Equation.Text) != true)))
            return new(Issues: [new("configuration.processing", "InvalidEquationDefinition", "请检查已启用的公式。")]);

        var revisionId = Guid.NewGuid();
        var hasUnsupportedActiveProcessing = configuration.Processing is { } activeProcessing &&
            activeProcessing.PreProcessChain.Concat(activeProcessing.PostProcessChain)
                .Any(step => step.Enabled && step.Type != "Equation");
        var executable = MethodConfigurationRules.IsExecutableScan(configuration)
            && !hasUnsupportedActiveProcessing
            && !MethodPeakThresholdPair.HasAny(configuration.Processing);
        var draftParams = executable ? ((ScanMethodConfiguration)configuration).Acquisition : null;
        var effectiveSwitch = draftParams is null ? null : MpWavelengthScanMethodRules.ResolveEffectiveLampSwitchWavelengthNm(draftParams);
        var semanticDigest = draftParams is null
            ? Convert.ToHexStringLower(MethodCommandDigest.Compute(JsonSerializer.SerializeToElement(configuration, MethodCommandDigest.JsonOptions)))
            : MpWavelengthScanMethodRules.ComputeSemanticDigest(draftParams, effectiveSwitch);
        var publication = draftParams is null ? null : new ScanRevisionPublication(
            configuration,
            MpWavelengthScanMethodRules.ResolveSpeedNmPerMin(draftParams.ScanSpeedCode),
            MpWavelengthScanMethodRules.ResolveResultUnit(draftParams.MeasurementMode),
            MpWavelengthScanMethodRules.CapabilityVersion,
            MpWavelengthScanMethodRules.ValidationVersion,
            ProcessingAlgorithmVersion: null,
            ResourceReferences: [],
            PublishedBy: updatedBy,
            SlitPositionIndex: MpWavelengthScanMethodRules.ResolveSlitPositionIndex(draftParams.SlitBandwidthNm));

        var revision = await tx.Methods.PublishRevisionAsync(
            new PublishMethodRevisionRecord(
                RevisionId: revisionId,
                MethodId: methodHead.MethodId,
                InstrumentModel: configuration.InstrumentModel,
                UpdatedBy: updatedBy,
                MethodName: methodHead.Name,
                MethodDescription: methodHead.Description,
                AcquisitionType: executable ? WavelengthScanMethodConstants.MpAcquisitionType : null,
                MethodType: methodHead.MethodType,
                DraftVersion: methodHead.DraftVersion,
                ExpectedDraftVersion: request.ExpectedDraftVersion,
                ParametersJson: draftParams is null ? null : JsonSerializer.Serialize(draftParams, MethodCommandDigest.JsonOptions),
                EffectiveSwitchNm: effectiveSwitch,
                ExpectedPointCount: validation.ExpectedPointCount,
                SemanticDigest: semanticDigest,
                PublicationJson: publication is null ? null : JsonSerializer.Serialize(publication, MethodCommandDigest.JsonOptions)),
            ct).ConfigureAwait(false);

        await tx.Receipts.InsertPublishReceiptAsync(
            actorKey,
            request.RequestId,
            request.ExpectedLibraryVersion,
            revision.MethodId,
            revision.DraftVersion,
            revision.RevisionId,
            principal,
            requestDigest,
            ct).ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new(Revision: revision);
    }
}
