namespace FlowPilot.Modules.ScientificData.Domain;

internal readonly record struct ChunkManifestEntry(
    int ChunkIndex,
    int StartIndex,
    int PointCount,
    string ChunkSha256,
    int ByteLength);

/// <summary>
/// Pure domain chunk idempotency, continuity, and manifest completeness invariants
/// independent of SQL/Npgsql/filesystem I/O.
/// </summary>
internal static class ChunkIntegrityRules
{
    public static bool IsIdempotentReplay(
        ChunkManifestEntry existing,
        string computedSha256,
        int startIndex,
        int pointCount,
        int byteLength) =>
        string.Equals(existing.ChunkSha256, computedSha256, StringComparison.OrdinalIgnoreCase) &&
        existing.StartIndex == startIndex &&
        existing.PointCount == pointCount &&
        existing.ByteLength == byteLength;

    public static bool ValidateContinuity(
        string streamId,
        ChunkManifestEntry? lastStreamChunk,
        int incomingChunkIndex,
        int incomingStartIndex,
        out string? error)
    {
        int expectedChunkIndex = lastStreamChunk is null ? 0 : lastStreamChunk.Value.ChunkIndex + 1;
        int expectedStartIndex = lastStreamChunk is null ? 0 : lastStreamChunk.Value.StartIndex + lastStreamChunk.Value.PointCount;

        if (incomingChunkIndex != expectedChunkIndex || incomingStartIndex != expectedStartIndex)
        {
            error =
                $"Chunk continuity violation for stream '{streamId}': expected (ChunkIndex={expectedChunkIndex}, StartIndex={expectedStartIndex}), received (ChunkIndex={incomingChunkIndex}, StartIndex={incomingStartIndex}).";
            return false;
        }

        error = null;
        return true;
    }

    public static bool ValidateManifest(
        IReadOnlyList<ChunkManifestEntry> chunks,
        int? expectedChunkCount,
        int? expectedPointCount,
        out string? error)
    {
        if (chunks.Count == 0)
        {
            error = "Cannot seal a CommitOperation with zero staged chunks.";
            return false;
        }

        if (expectedChunkCount.HasValue && chunks.Count != expectedChunkCount.Value)
        {
            error = $"Chunk manifest count mismatch: expected {expectedChunkCount.Value}, found {chunks.Count}.";
            return false;
        }

        int runningStart = 0;
        for (int i = 0; i < chunks.Count; i++)
        {
            var c = chunks[i];
            if (c.ChunkIndex != i)
            {
                error = $"Chunk manifest gap at index {i}: observed ChunkIndex={c.ChunkIndex}.";
                return false;
            }

            if (c.StartIndex != runningStart)
            {
                error = $"Chunk StartIndex discontinuity at ChunkIndex={i}: expected {runningStart}, observed {c.StartIndex}.";
                return false;
            }

            runningStart += c.PointCount;
        }

        if (expectedPointCount.HasValue && runningStart != expectedPointCount.Value)
        {
            error = $"Total point count mismatch: expected {expectedPointCount.Value}, found {runningStart}.";
            return false;
        }

        error = null;
        return true;
    }
}
