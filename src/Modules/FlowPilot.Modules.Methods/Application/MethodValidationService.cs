using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Application;

internal sealed class MethodValidationService : IMethodValidation
{
    public MethodValidationResult ValidateDraft(
        ValidateMethodDraftRequest request,
        MethodPreparationSupport preparationSupport = MethodPreparationSupport.None,
        bool allowPeakThresholdPair = false) =>
        MethodWireAndValidationRules.ValidateDraft(request, preparationSupport, allowPeakThresholdPair);
}
