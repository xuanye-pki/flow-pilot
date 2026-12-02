namespace FlowPilot.Modules.Samples.Contracts;

public sealed record ChiantiSample(Guid SampleId, string Number, string Name);

public interface IChiantiSamples
{
    Task<ChiantiSample> CreateAsync(string number, string name, CancellationToken ct);
    Task<ChiantiSample?> FindAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyList<ChiantiSample>> ListAsync(CancellationToken ct);
}
