using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Application.Drafts;

internal sealed class MethodDraftsService(
    CreateMethodHandler createMethod,
    SaveMethodDraftHandler saveDraft,
    PublishMethodHandler publishMethod,
    EditMethodRevisionHandler editRevision,
    DiscardMethodDraftHandler discardDraft,
    IMethodReadQueries readQueries) : IMethodDrafts
{
    public Task<CreateWavelengthScanMethodResult> CreateAsync(
        CreateMethodDraftRequest request,
        CancellationToken ct = default,
        string? updatedBy = null,
        MethodVerifiedPrincipal? principal = null,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None,
        bool allowPeakThresholdPair = false,
        int preparedCopyVersion = 0,
        bool manualDormantCopy = false) =>
        createMethod.HandleAsync(request, ct, updatedBy, principal, preparationSupport, allowPeakThresholdPair, preparedCopyVersion, manualDormantCopy);

    public Task<SaveWavelengthScanMethodDraftResult> SaveDraftAsync(
        Guid methodId,
        SaveMethodDraftRequest request,
        CancellationToken ct = default,
        string? updatedBy = null,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None,
        bool allowPeakThresholdPair = false) =>
        saveDraft.HandleAsync(methodId, request, ct, updatedBy, preparationSupport, allowPeakThresholdPair);

    public async Task<MethodValidationResult?> ValidateMethodDraftAsync(
        Guid methodId,
        ValidateMethodDraftRequest? request = null,
        CancellationToken ct = default,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None,
        bool allowPeakThresholdPair = false)
    {
        var head = await readQueries.GetMethodHeadAsync(methodId, ct).ConfigureAwait(false);
        if (head is null)
        {
            return null;
        }

        var saved = head.Configuration;
        if (!allowPeakThresholdPair && MethodPeakThresholdPair.HasAny(saved.Processing))
            return new(false, null, null, [MethodWireAndValidationRules.PeakThresholdPairClientIssue]);
        if (saved.SampleTemplate is { RequiresPreparationClient: true } savedTemplate)
        {
            if (MethodSamplePreparationRules.ClientIssue(savedTemplate, preparationSupport) is { } unsupported)
                return new(false, null, null, [unsupported]);
            if (request is not null && request.Configuration?.SampleTemplate?.PreparationMode is null)
                return new(false, null, null, [MethodSamplePreparationRules.MissingMarker]);
        }
        if (request is null)
            return MethodConfigurationRules.Validate(head.Name, head.Description, saved);
        if (request.Configuration?.Type != saved.Type || request.Configuration.InstrumentModel != saved.InstrumentModel)
            return new(false, null, null, [new("configuration", "MethodConfigurationIdentityMismatch", "已保存方法的仪器型号和方法类型不能更改。")]);
        return MethodWireAndValidationRules.ValidateDraft(request, preparationSupport, allowPeakThresholdPair);
    }

    public Task<PublishWavelengthScanMethodResult> PublishAsync(
        Guid methodId,
        PublishWavelengthScanMethodRequest request,
        CancellationToken ct = default,
        string? updatedBy = null,
        MethodVerifiedPrincipal? principal = null,
        Func<string, bool>? validateEquation = null) =>
        publishMethod.HandleAsync(methodId, request, ct, updatedBy, principal, validateEquation);

    public Task<bool> EditRevisionAsync(Guid id, EditRevisionRequest request, string? actor, CancellationToken ct) =>
        editRevision.HandleAsync(id, request, actor, ct);

    public Task<bool> DiscardDraftAsync(Guid id, DiscardDraftRequest request, string? actor, CancellationToken ct) =>
        discardDraft.HandleAsync(id, request, actor, ct);
}
