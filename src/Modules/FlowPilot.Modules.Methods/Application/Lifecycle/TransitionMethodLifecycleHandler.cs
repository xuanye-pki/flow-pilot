using System.Text.Json;
using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Application.Lifecycle;

internal sealed class TransitionMethodLifecycleHandler(IMethodsUnitOfWork unitOfWork) : IMethodLifecycle
{
    public async Task<MethodLifecycleTransitionResult> TransitionLifecycleAsync(
        Guid methodId,
        MethodLifecycleTransitionRequest request,
        CancellationToken ct = default,
        string? authenticatedActorName = null,
        MethodVerifiedPrincipal? principal = null)
    {
        var (action, actorName, reason, authMode, issues) =
            MethodLifecycle.ValidateTransitionRequest(request, authenticatedActorName, principal);
        if (issues.Count > 0)
        {
            return new(Issues: issues);
        }

        byte[]? requestDigest = request.RequestId is null
            ? null
            : MethodCommandDigest.Compute(JsonSerializer.SerializeToElement(new
            {
                methodId,
                action,
                request.ExpectedMethodVersion,
                request.ExpectedDraftVersion,
                actorName,
                authMode,
                issuer = principal?.Issuer,
                subject = principal?.Subject,
                reason,
            }, MethodCommandDigest.JsonOptions));

        await using var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false);

        if (request.RequestId is { } reqId)
        {
            await tx.AcquireAdvisoryLockAsync($"methods.lifecycle:{reqId:D}", ct).ConfigureAwait(false);

            var existingEvent = await tx.Receipts.ReadLifecycleEventByRequestIdAsync(reqId, ct).ConfigureAwait(false);
            if (existingEvent is not null)
            {
                if (existingEvent.Event.MethodId != methodId ||
                    existingEvent.RequestDigest is null ||
                    requestDigest is null ||
                    !requestDigest.AsSpan().SequenceEqual(existingEvent.RequestDigest))
                {
                    await tx.RollbackAsync(ct).ConfigureAwait(false);
                    return new(RequestConflict: true);
                }

                // In-transaction reads keep the replayed method snapshot consistent with the locked receipt check.
                var replayedHead = await tx.Methods.GetHeadAsync(methodId, ct).ConfigureAwait(false);
                if (replayedHead is null)
                {
                    await tx.RollbackAsync(ct).ConfigureAwait(false);
                    return new(NotFound: true);
                }

                var replayedRevisions = await tx.Methods.ListRevisionSummariesAsync(methodId, ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return new(
                    Method: replayedHead.ToDetail(replayedRevisions),
                    Event: existingEvent.Event);
            }
        }

        var methodHead = await tx.Methods.LockForUpdateAndGetHeadAsync(methodId, ct).ConfigureAwait(false);
        if (methodHead is null)
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            return new(NotFound: true);
        }

        if (methodHead.ArchivedAtUtc is not null)
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            return new(Archived: true);
        }

        if (methodHead.MethodVersion != request.ExpectedMethodVersion ||
            methodHead.DraftVersion != request.ExpectedDraftVersion)
        {
            var revisions = await tx.Methods.ListRevisionSummariesAsync(methodId, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return new(CurrentMethod: methodHead.ToDetail(revisions), VersionConflict: true);
        }

        var currentLifecycle = new MethodLifecycle(methodHead.LifecycleStatus, methodHead.MethodVersion);
        var nextLifecycle = currentLifecycle.Transition(action);
        if (nextLifecycle is null)
        {
            var revisions = await tx.Methods.ListRevisionSummariesAsync(methodId, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return new(CurrentMethod: methodHead.ToDetail(revisions), InvalidTransition: true);
        }

        var updatedHead = await tx.Methods
            .UpdateLifecycleStateAsync(methodId, nextLifecycle.Status, nextLifecycle.Version, actorName, ct)
            .ConfigureAwait(false);

        Guid? revisionId = methodHead.LatestPublishedRevisionId is { } latestRevisionId &&
                           methodHead.LatestPublishedDraftVersion == methodHead.DraftVersion
            ? latestRevisionId
            : null;

        var insertedEvent = await tx.Methods.AppendLifecycleEventAsync(
            new AppendLifecycleEventRecord(
                EventId: Guid.NewGuid(),
                MethodId: methodId,
                Action: action,
                FromStatus: currentLifecycle.Status,
                ToStatus: nextLifecycle.Status,
                FromVersion: currentLifecycle.Version,
                ToVersion: nextLifecycle.Version,
                DraftVersion: methodHead.DraftVersion,
                RevisionId: revisionId,
                ActorName: actorName,
                ActorIssuer: principal?.Issuer,
                ActorSubject: principal?.Subject,
                AuthMode: authMode,
                Reason: reason,
                RequestId: request.RequestId,
                RequestDigest: requestDigest),
            ct).ConfigureAwait(false);

        var updatedRevisions = await tx.Methods.ListRevisionSummariesAsync(methodId, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new(
            Method: updatedHead.ToDetail(updatedRevisions),
            Event: insertedEvent);
    }
}
