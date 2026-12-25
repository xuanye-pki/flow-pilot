using FlowPilot.Modules.Measurement.Contracts;

namespace FlowPilot.Modules.Measurement.Application.Ports;

/// <summary>
/// Standalone read queries for Measurement that execute without opening a write UnitOfWork.
/// </summary>
internal interface IMeasurementReadQueries
{
    Task<AcquisitionRecord?> GetByIdAsync(
        Guid acquisitionId,
        CancellationToken ct = default);

    Task<AcquisitionRecord?> GetByIdempotencyKeyAsync(
        string idempotencyKey,
        CancellationToken ct = default);

    Task<AcquisitionListResult> ListAsync(
        int limit,
        int offset,
        CancellationToken ct = default);

    Task<IReadOnlyDictionary<Guid, AcquisitionRecord>> GetByOperationIdsAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken ct = default);

    Task<IReadOnlyList<AcquisitionRecord>> ListPendingAsync(
        int limit,
        CancellationToken ct = default);

    Task<int> CountNonTerminalAsync(CancellationToken ct = default);
}
