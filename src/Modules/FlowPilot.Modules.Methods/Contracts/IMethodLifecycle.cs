namespace FlowPilot.Modules.Methods.Contracts;

public interface IMethodLifecycle
{
    Task<MethodLifecycleTransitionResult> TransitionLifecycleAsync(
        Guid methodId,
        MethodLifecycleTransitionRequest request,
        CancellationToken ct = default,
        string? authenticatedActorName = null,
        MethodVerifiedPrincipal? principal = null);
}
