using System.Data.Common;

namespace FlowPilot.Modules.Samples.Contracts;

public sealed record SampleRecord(Guid SampleId, string Name);

public interface ISamples
{
    Task<SampleRecord> CreateAsync(string name, CancellationToken ct = default);
    Task<SampleRecord?> GetAsync(Guid sampleId, CancellationToken ct = default);
    Task<IReadOnlyList<SampleRecord>> ListAsync(CancellationToken ct = default);
}

public sealed record AnalysisSampleValue(string Name, string? Unit, double Value);
public sealed record ConfirmedAnalysisSampleInput(Guid AnalysisScopeId, Guid RowId, Guid WaitId, Guid ResponseKey,
    Guid InputRevisionId, IReadOnlyList<AnalysisSampleValue> Fields);

public interface IAnalysisSampleInputs
{
    Task<ConfirmedAnalysisSampleInput?> ReadAsync(Guid analysisScopeId, DbTransaction? transaction, CancellationToken ct);
    Task<bool> TryAddAsync(ConfirmedAnalysisSampleInput input, DbTransaction transaction, CancellationToken ct);
}
