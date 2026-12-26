using System.Data;
using System.Data.Common;
using FlowPilot.Modules.Measurement.Contracts;

namespace FlowPilot.Modules.Measurement.Application.Ports;

/// <summary>
/// Owns short PostgreSQL transactions for Measurement write paths.
/// The transaction handle exposes BCL <see cref="DbConnection"/> and <see cref="DbTransaction"/>
/// solely for the controlled ADR-0005 shared-transaction handoff with Instruments (see ADR-0008).
/// </summary>
internal interface IMeasurementUnitOfWork
{
    Task<IMeasurementTransaction> BeginAsync(
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken ct = default);
}

internal interface IMeasurementTransaction : IAsyncDisposable
{
    /// <summary>
    /// Open connection owned by this transaction. Callers must not dispose it directly.
    /// </summary>
    DbConnection Connection { get; }

    /// <summary>
    /// Active transaction owned by this unit of work. Participants enlisted via public contracts
    /// must never commit, roll back, or dispose it.
    /// </summary>
    DbTransaction Transaction { get; }

    IMeasurementAcquisitionRepository Acquisitions { get; }

    Task CommitAsync(CancellationToken ct = default);

    Task RollbackAsync(CancellationToken ct = default);
}

internal interface IMeasurementAcquisitionRepository
{
    Task<AcquisitionRequestRow?> LockRequestByIdempotencyKeyAsync(
        string idempotencyKey,
        CancellationToken ct = default);

    Task<AcquisitionRecord?> GetByIdAsync(
        Guid acquisitionId,
        CancellationToken ct = default);

    Task<AcquisitionRecord?> GetByRequestIdAsync(
        Guid requestId,
        CancellationToken ct = default);

    Task InsertRequestAsync(
        NewAcquisitionRequest request,
        CancellationToken ct = default);

    Task InsertAcquisitionAsync(
        NewAcquisition acquisition,
        CancellationToken ct = default);

    Task MarkArmedAsync(
        Guid requestId,
        Guid acquisitionId,
        Guid operationId,
        CancellationToken ct = default);

    Task<int> UpdateDeviceEvidenceAsync(
        Guid acquisitionId,
        long expectedVersion,
        OpticalVerificationEvidence deviceEvidence,
        CancellationToken ct = default);

    Task UpdateProgressAsync(
        Guid acquisitionId,
        long expectedVersion,
        int receivedPointCount,
        SpectrumCoverageState coverage,
        CancellationToken ct = default);

    Task TransitionStateAsync(
        Guid acquisitionId,
        long expectedVersion,
        AcquisitionState targetState,
        CancellationToken ct = default);

    /// <summary>
    /// Updates <c>acquisition_requests</c> then <c>acquisitions</c> using optimistic concurrency on <paramref name="expectedVersion"/>.
    /// Returns <see langword="false"/> on a version CAS conflict; the caller must roll back the transaction to undo the request update.
    /// </summary>
    Task<bool> SettleAsync(
        Guid requestId,
        Guid acquisitionId,
        long expectedVersion,
        AcquisitionState finalState,
        SpectrumCoverageState coverage,
        int receivedPointCount,
        Guid? artifactId,
        string? failureReason,
        CancellationToken ct = default);
}

internal sealed record AcquisitionRequestRow(
    Guid RequestId,
    string IdempotencyKey,
    string InstrumentId,
    string? SampleLabel,
    string MethodSnapshotJson,
    string State,
    long Version);

internal sealed record NewAcquisitionRequest(
    Guid RequestId,
    string IdempotencyKey,
    string InstrumentId,
    string? SampleLabel,
    string MethodSnapshotJson);

internal sealed record NewAcquisition(
    Guid AcquisitionId,
    Guid RequestId,
    string InstrumentId,
    string? SampleLabel,
    string MethodSnapshotJson,
    int ExpectedPointCount,
    Guid? MethodId,
    Guid? MethodRevisionId,
    int? MethodRevisionNumber,
    string MeasurementMode,
    string ResultUnit);

internal sealed class DuplicateAcquisitionRequestException(string idempotencyKey, Exception innerException)
    : Exception($"Concurrent idempotency conflict for key '{idempotencyKey}'.", innerException)
{
    public string IdempotencyKey { get; } = idempotencyKey;
}
