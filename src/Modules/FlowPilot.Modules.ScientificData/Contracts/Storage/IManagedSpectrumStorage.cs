using FlowPilot.Modules.ScientificData.Contracts.SpFormat;

namespace FlowPilot.Modules.ScientificData.Contracts.Storage;

/// <summary>
/// Public contract for ScientificData managed filesystem storage (Plan C):
/// durable chunk staging (Phase A), atomic .sp publication (Phase B),
/// and recovery/CAS-fenced cleanup (Phase C).
/// </summary>
public interface IManagedSpectrumStorage
{
    Task<CommitOperationSnapshot> EnsureCommitOperationAsync(
        BeginCommitOperationRequest request,
        CancellationToken cancellationToken = default);

    Task<ChunkReceiveResult> ReceiveChunkAsync(
        ReceiveSpectrumChunkRequest request,
        CancellationToken cancellationToken = default);

    Task<SealAndPublishResult> SealAndPublishAsync(
        SealAndPublishRequest request,
        CancellationToken cancellationToken = default);

    Task<CommitOperationSnapshot?> GetCommitOperationAsync(
        Guid commitOperationId,
        CancellationToken cancellationToken = default);

    Task<ArtifactRecord?> GetArtifactByCommitOperationAsync(
        Guid commitOperationId,
        CancellationToken cancellationToken = default);

    Task<ArtifactRecord?> GetArtifactAsync(
        Guid artifactId,
        CancellationToken cancellationToken = default);

    Task<SpSpectrumDocument> ReadArtifactSpectrumAsync(
        Guid artifactId,
        SpDecodeOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<(ArtifactRecord Artifact, byte[] Content)?> ReadArtifactBytesAsync(
        Guid artifactId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SpectrumChunkPoint>> ReadStagedSpectrumPointsAsync(
        Guid commitOperationId,
        string streamId,
        CancellationToken cancellationToken = default);

    Task<CloseFailedResult> CloseFailedAsync(
        CloseFailedRequest request,
        CancellationToken cancellationToken = default);

    Task<ReconciliationSummary> ReconcilePendingOperationsAsync(
        CancellationToken cancellationToken = default);

    Task<StagingCleanupResult> CleanupStagingAsync(
        StagingCleanupRequest request,
        CancellationToken cancellationToken = default);
}
