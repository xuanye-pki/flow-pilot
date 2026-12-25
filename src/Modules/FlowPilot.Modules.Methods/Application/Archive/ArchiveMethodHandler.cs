using FlowPilot.Modules.Methods.Application.Ports;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Methods.Domain;

namespace FlowPilot.Modules.Methods.Application.Archive;

internal sealed class ArchiveMethodHandler(
    IMethodsUnitOfWork unitOfWork,
    IMethodReadQueries readQueries,
    IWorkflowMethodReferenceReader workflowReferences)
{
    private const string BindingLockKey = "methods.binding";

    public async Task<MethodLibraryResult<MethodArchiveReceipt>> HandleAsync(
        Guid methodId,
        MethodArchiveVersion expectedVersion,
        MethodWorkflowReferences reviewedReferences,
        string actor,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        if (expectedVersion is not { DraftVersion: > 0 } ||
            reviewedReferences is not { PublishedWorkflowRevisionIds: not null, Drafts: not null })
        {
            return new(Error: MethodLibraryError.InvalidMethodArchivePreview);
        }

        // Step 1: RepeatableRead snapshot read of the archive source.
        var source = await readQueries.GetArchiveSourceAsync(methodId, ct).ConfigureAwait(false);
        if (source.Value is not { } current)
        {
            return new(Error: source.Error!.Value);
        }

        // Step 2: Confirm the client preview version matches current state.
        if (current.Version != expectedVersion)
        {
            return new(Error: MethodLibraryError.MethodArchiveVersionChanged);
        }

        // Step 3: Workflow-owned reference lookup outside the Methods write transaction.
        // There is no cross-module new-binding fence; existing and concurrent pins remain valid.
        var references = await workflowReferences
            .FindMethodReferencesAsync(methodId, current.PublishedMethodRevisionIds, ct)
            .ConfigureAwait(false);

        // Step 4: Ensure reviewed workflow reference sets have not changed.
        if (!MethodArchiveRules.AreWorkflowReferencesUnchanged(reviewedReferences, references))
        {
            return new(Error: MethodLibraryError.MethodArchiveReferencesChanged);
        }

        // Step 5: Write transaction with binding advisory lock and CAS update.
        DateTimeOffset? archivedAtUtc;
        await using (var tx = await unitOfWork.BeginAsync(ct: ct).ConfigureAwait(false))
        {
            await tx.AcquireAdvisoryLockAsync(BindingLockKey, ct).ConfigureAwait(false);
            archivedAtUtc = await tx.Methods
                .TryArchiveAsync(methodId, expectedVersion, actor, ct)
                .ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }

        if (archivedAtUtc is { } timestamp)
        {
            return new(Value: new(methodId, timestamp, actor));
        }

        // Step 6: Post-commit re-read outside the write transaction to classify the CAS failure.
        var latest = await readQueries.GetArchiveSourceAsync(methodId, ct).ConfigureAwait(false);
        return new(Error: latest.Error ?? MethodLibraryError.MethodArchiveVersionChanged);
    }
}
