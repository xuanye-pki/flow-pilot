namespace FlowPilot.Modules.ScientificData.Contracts.Storage;

public sealed record CalculationArtifact(Guid ArtifactId, string FormatId, string ContentSha256, long ByteLength);

public interface ICalculationArtifactStorage
{
    Task<(CalculationArtifact Artifact, byte[] Content)?> ReadAsync(Guid calculationId, CancellationToken ct = default);
    Task<CalculationArtifact> CommitAsync(Guid calculationId, byte[] content, CancellationToken ct = default);
}
