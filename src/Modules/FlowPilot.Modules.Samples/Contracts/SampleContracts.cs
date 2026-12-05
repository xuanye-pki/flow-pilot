namespace FlowPilot.Modules.Samples.Contracts;

public sealed record SampleRecord(Guid SampleId, string Name);

public interface ISamples
{
    Task<SampleRecord> CreateAsync(string name, CancellationToken ct = default);
    Task<SampleRecord?> GetAsync(Guid sampleId, CancellationToken ct = default);
    Task<IReadOnlyList<SampleRecord>> ListAsync(CancellationToken ct = default);
}
