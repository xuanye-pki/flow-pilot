namespace FlowPilot.Modules.ScientificData.Contracts.Storage;

public sealed record CommitStageContext(
    Guid CommitOperationId,
    Guid OperationId,
    Guid? ArtifactId = null,
    string? StreamId = null,
    int? ChunkIndex = null,
    string? TempFilePath = null,
    string? FinalFilePath = null);

/// <summary>
/// Narrow production-default NoOp DI hook (Seam A) for observing commit boundaries
/// without introducing test-mode branches into business code.
/// </summary>
public interface IScientificDataCommitObserver
{
    ValueTask OnAfterChunkFileFlushedBeforeDbCommitAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default);

    ValueTask OnAfterChunkDbCommittedBeforeAckAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default);

    ValueTask OnAfterTmpFlushedBeforeRenameAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default);

    ValueTask OnAfterRenameBeforeDbCommitAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default);

    ValueTask OnAfterArtifactDbCommittedBeforeReceiptAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default);

    ValueTask OnBeforePublishDbCommitAsync(
        CommitStageContext context,
        CancellationToken cancellationToken = default);
}
