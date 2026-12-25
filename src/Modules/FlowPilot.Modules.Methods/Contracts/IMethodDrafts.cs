namespace FlowPilot.Modules.Methods.Contracts;

public interface IMethodDrafts
{
    Task<CreateWavelengthScanMethodResult> CreateAsync(
        CreateMethodDraftRequest request,
        CancellationToken ct = default,
        string? updatedBy = null,
        MethodVerifiedPrincipal? principal = null,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None,
        bool allowPeakThresholdPair = false,
        int preparedCopyVersion = 0,
        bool manualDormantCopy = false);

    Task<SaveWavelengthScanMethodDraftResult> SaveDraftAsync(
        Guid methodId,
        SaveMethodDraftRequest request,
        CancellationToken ct = default,
        string? updatedBy = null,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None,
        bool allowPeakThresholdPair = false);

    Task<MethodValidationResult?> ValidateMethodDraftAsync(
        Guid methodId,
        ValidateMethodDraftRequest? request = null,
        CancellationToken ct = default,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None,
        bool allowPeakThresholdPair = false);

    Task<PublishWavelengthScanMethodResult> PublishAsync(
        Guid methodId,
        PublishWavelengthScanMethodRequest request,
        CancellationToken ct = default,
        string? updatedBy = null,
        MethodVerifiedPrincipal? principal = null,
        Func<string, bool>? validateEquation = null);

    Task<bool> EditRevisionAsync(Guid id, EditRevisionRequest request, string? actor, CancellationToken ct);
    Task<bool> DiscardDraftAsync(Guid id, DiscardDraftRequest request, string? actor, CancellationToken ct);
}
