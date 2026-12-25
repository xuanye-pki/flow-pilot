namespace FlowPilot.Modules.Methods.Contracts;

public interface IMethodValidation
{
    MethodValidationResult ValidateDraft(
        ValidateMethodDraftRequest request,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None,
        bool allowPeakThresholdPair = false);
}
