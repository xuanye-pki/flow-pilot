using FlowPilot.Modules.Instruments.Contracts;

namespace FlowPilot.Modules.Instruments.Application.Ports;

/// <summary>
/// Standalone read-only queries for Instruments that execute without opening a write UnitOfWork.
/// </summary>
internal interface IInstrumentReadQueries
{
    Task<InstrumentRuntimeSnapshot?> GetRuntimeAsync(
        string instrumentId,
        CancellationToken cancellationToken = default);

    Task<InstrumentOperationRecord?> GetOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InstrumentOperationRecord>> GetPendingConfirmationOperationsAsync(
        string instrumentId,
        CancellationToken cancellationToken = default);

    Task<TechnicalConfirmationSummary?> GetLatestConfirmationAsync(
        string instrumentId,
        CancellationToken cancellationToken = default);

    Task<ConfirmedOperationsBackfillResult> GetConfirmedOperationIntersectionAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, TechnicalConfirmationSummary>> GetConfirmationsByOperationIdsAsync(
        IReadOnlyList<Guid> operationIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RegisteredInstrument>> ListInstrumentsAsync(
        CancellationToken cancellationToken = default);

    Task<RegisteredInstrument?> FindInstrumentAsync(
        string instrumentId,
        CancellationToken cancellationToken = default);
}
