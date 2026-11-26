using FlowPilot.Modules.ScientificData.Contracts.Storage;

namespace FlowPilot.Modules.ScientificData.Infrastructure.Storage;

internal sealed class NoOpScientificDataCommitObserver : IScientificDataCommitObserver
{
    public static NoOpScientificDataCommitObserver Instance { get; } = new();

    public ValueTask OnAfterChunkFileFlushedBeforeDbCommitAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public ValueTask OnAfterChunkDbCommittedBeforeAckAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public ValueTask OnAfterTmpFlushedBeforeRenameAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public ValueTask OnAfterRenameBeforeDbCommitAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public ValueTask OnAfterArtifactDbCommittedBeforeReceiptAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public ValueTask OnBeforePublishDbCommitAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
}
