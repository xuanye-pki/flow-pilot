using System.Globalization;
using System.Text.RegularExpressions;

namespace FlowPilot.Modules.ScientificData.Infrastructure.Storage;

/// <summary>
/// Enforces the frozen Plan C managed filesystem layout (ADR-0005):
///   StorageRoot/staging/{commitOperationId}/chunks.bin
///   StorageRoot/artifacts/yyyy/MM/.{artifactId}.{commitOperationId}.sp.tmp
///   StorageRoot/artifacts/yyyy/MM/{artifactId}.sp
/// </summary>
internal static partial class ManagedStoragePathLayout
{
    public const string StagingRootSegment = "staging";
    public const string ArtifactsRootSegment = "artifacts";
    public const string ChunksFileName = "chunks.bin";

    [GeneratedRegex(@"^[0-9]{4}/(0[1-9]|1[0-2])$", RegexOptions.CultureInvariant)]
    private static partial Regex DatePartitionRegex();

    public static string FormatDatePartition(DateTimeOffset timestampUtc)
    {
        var utc = timestampUtc.ToUniversalTime();
        return string.Create(CultureInfo.InvariantCulture, $"{utc.Year:D4}/{utc.Month:D2}");
    }

    public static void ValidateDatePartition(string artifactDatePartition)
    {
        if (string.IsNullOrWhiteSpace(artifactDatePartition) || !DatePartitionRegex().IsMatch(artifactDatePartition))
        {
            throw new ArgumentException(
                $"Invalid artifact date partition '{artifactDatePartition}'. Expected 'yyyy/MM'.",
                nameof(artifactDatePartition));
        }
    }

    public static string GetStagingRelativePath(Guid commitOperationId) =>
        $"{StagingRootSegment}/{commitOperationId:D}/{ChunksFileName}";

    public static string GetStagingDirectoryPath(string storageRoot, Guid commitOperationId) =>
        Path.Combine(storageRoot, StagingRootSegment, commitOperationId.ToString("D"));

    public static string GetStagingChunksFilePath(string storageRoot, Guid commitOperationId) =>
        Path.Combine(GetStagingDirectoryPath(storageRoot, commitOperationId), ChunksFileName);

    public static string GetArtifactPartitionDirectoryPath(string storageRoot, string artifactDatePartition)
    {
        ValidateDatePartition(artifactDatePartition);
        var parts = artifactDatePartition.Split('/');
        return Path.Combine(storageRoot, ArtifactsRootSegment, parts[0], parts[1]);
    }

    public static string GetArtifactRelativePath(string artifactDatePartition, Guid artifactId)
    {
        ValidateDatePartition(artifactDatePartition);
        return $"{ArtifactsRootSegment}/{artifactDatePartition}/{artifactId:D}.sp";
    }

    public static string GetArtifactFinalFilePath(string storageRoot, string artifactDatePartition, Guid artifactId) =>
        Path.Combine(GetArtifactPartitionDirectoryPath(storageRoot, artifactDatePartition), $"{artifactId:D}.sp");

    public static string GetArtifactTempFilePath(
        string storageRoot,
        string artifactDatePartition,
        Guid artifactId,
        Guid commitOperationId) =>
        Path.Combine(
            GetArtifactPartitionDirectoryPath(storageRoot, artifactDatePartition),
            $".{artifactId:D}.{commitOperationId:D}.sp.tmp");

    public static string ResolveRelativePath(string storageRoot, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);

        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
        var fullRoot = Path.GetFullPath(storageRoot);
        var combined = Path.GetFullPath(Path.Combine(fullRoot, normalized));

        if (!combined.StartsWith(fullRoot, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Resolved storage path '{combined}' escapes storage root '{fullRoot}'.");
        }

        return combined;
    }
}
