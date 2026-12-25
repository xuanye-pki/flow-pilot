using System.Text.Json;
using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Application.Drafts;

internal sealed class SaveMethodDraftHandler(
    IMethodsUnitOfWork unitOfWork,
    IMethodReadQueries readQueries)
{
    public async Task<SaveWavelengthScanMethodDraftResult> HandleAsync(
        Guid methodId,
        SaveMethodDraftRequest request,
        CancellationToken ct = default,
        string? updatedBy = null,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None,
        bool allowPeakThresholdPair = false)
    {
        if (request.Configuration is { SampleTemplate: { } template } &&
            MethodSamplePreparationRules.ClientIssue(template, preparationSupport) is { } unsupported)
            return new(Issues: [unsupported]);

        var normalizedName = request.Name?.Trim() ?? string.Empty;
        var normalizedDescription = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        var (configuration, precisionIssue) = MethodWireAndValidationRules.ReadDecimalWire(
            request.Configuration,
            request.WavelengthDecimalText,
            request.TimeDriveDecimalText,
            request.ScanningQuantDecimalText,
            request.ThermalDecimalText,
            request.SipperDecimalText,
            request.AutoSamplerDecimalText,
            request.PeltierDecimalText);
        if (precisionIssue is not null)
            return new(Issues: [precisionIssue]);
        if (!allowPeakThresholdPair && configuration is { } submitted && MethodPeakThresholdPair.HasAny(submitted.Processing))
            return new(Issues: [MethodWireAndValidationRules.PeakThresholdPairClientIssue]);

        var validation = MethodConfigurationRules.Validate(normalizedName, normalizedDescription, configuration, draftOnly: true);
        if (!validation.IsValid)
        {
            return new SaveWavelengthScanMethodDraftResult(Issues: validation.Issues);
        }

        // Old clients can submit a valid whole draft missing newer fields even if their own
        // preparation marker is intact. The expected-version predicate still guards the write
        // against a concurrent opt-in after this check.
        var omittedPreparation = configuration.SampleTemplate?.PreparationMode is null;
        var checkPreparation = (configuration is ScanningQuantMethodConfiguration or WavelengthQuantMethodConfiguration)
            && (omittedPreparation || preparationSupport < MethodPreparationSupport.DissolvedAndDilution);
        var checkPeakThresholdPair = configuration is ScanMethodConfiguration && !allowPeakThresholdPair;
        if (checkPreparation || checkPeakThresholdPair)
        {
            var current = await readQueries.GetMethodHeadAsync(methodId, ct).ConfigureAwait(false);
            if (current is { ArchivedAtUtc: null } && current.DraftVersion == request.ExpectedDraftVersion)
            {
                if (checkPeakThresholdPair && MethodPeakThresholdPair.HasAny(current.Configuration.Processing))
                    return new(Issues: [MethodWireAndValidationRules.PeakThresholdPairClientIssue]);
                if (checkPreparation && current.Configuration.SampleTemplate is { RequiresPreparationClient: true } currentTemplate)
                {
                    var issue = MethodSamplePreparationRules.ClientIssue(currentTemplate, preparationSupport);
                    if (issue is not null)
                        return new(Issues: [issue]);
                    if (omittedPreparation)
                        return new(Issues: [MethodSamplePreparationRules.MissingMarker]);
                }
            }
        }

        MethodHeadState? updated;
        IReadOnlyList<WavelengthScanMethodRevisionSummary> revisions = [];
        await using (var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false))
        {
            updated = await tx.Methods.UpdateDraftHeadAsync(
                new UpdateMethodDraftHeadRecord(
                    MethodId: methodId,
                    ExpectedDraftVersion: request.ExpectedDraftVersion,
                    ExpectedLibraryVersion: request.ExpectedLibraryVersion,
                    Name: normalizedName,
                    Description: normalizedDescription,
                    MethodType: configuration.Type,
                    AcquisitionType: MethodConfigurationRules.IsExecutableScan(configuration)
                        ? WavelengthScanMethodConstants.MpAcquisitionType
                        : null,
                    InstrumentModel: configuration.InstrumentModel,
                    UpdatedBy: updatedBy),
                ct).ConfigureAwait(false);

            if (updated is null)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
            }
            else
            {
                var updatedDraftJson = JsonSerializer.Serialize(configuration, MethodCommandDigest.JsonOptions);
                updated = updated with
                {
                    Configuration = configuration,
                    DraftConfigurationJson = updatedDraftJson,
                    HasDraft = true,
                };
                await tx.Methods.UpsertDraftAsync(
                    new UpsertMethodDraftRecord(
                        updated.MethodId,
                        updated.DraftVersion,
                        updated.UpdatedAtUtc,
                        updated.UpdatedBy,
                        JsonSerializer.Serialize(MethodWireAndValidationRules.WithProcessing(configuration), MethodCommandDigest.JsonOptions)),
                    ct).ConfigureAwait(false);
                // Read revision summaries within the save transaction before commit.
                revisions = await tx.Methods.ListRevisionSummariesAsync(methodId, ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
        }

        if (updated is null)
        {
            var current = await readQueries.GetMethodAsync(methodId, ct).ConfigureAwait(false);
            if (current is null) return new(NotFound: true);
            if (current.ArchivedAtUtc is not null) return new(Archived: true);
            if (new MethodLifecycle(current.LifecycleStatus ?? "", current.MethodVersion ?? 0).IsReadOnly)
                return new(Issues: [new("lifecycleStatus", "MethodReadOnly", "受控方法不能修改。")]);
            return current.Configuration.Type != configuration.Type ||
                current.Configuration.InstrumentModel != configuration.InstrumentModel
                ? new(Issues: [new("configuration", "MethodConfigurationIdentityMismatch", "已保存方法的仪器型号和方法类型不能更改。")])
                : new(CurrentMethod: current);
        }

        return new SaveWavelengthScanMethodDraftResult(Method: updated.ToDetail(revisions));
    }
}
