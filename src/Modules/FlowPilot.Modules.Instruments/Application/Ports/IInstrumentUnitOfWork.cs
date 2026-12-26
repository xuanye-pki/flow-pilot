using System.Data;
using System.Data.Common;
using FlowPilot.Modules.Instruments.Contracts;

namespace FlowPilot.Modules.Instruments.Application.Ports;

/// <summary>
/// Dual-mode unit of work for Instruments write paths (see ADR-0008):
/// - Owner mode (<see cref="BeginAsync"/>): opens and owns a short PostgreSQL transaction with synchronous_commit = on.
/// - Participant mode (<see cref="Enlist"/>): joins a caller-owned shared transaction without committing, rolling back, or disposing it.
/// </summary>
internal interface IInstrumentUnitOfWork
{
    Task<IInstrumentTransaction> BeginAsync(
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default);

    IInstrumentTransaction Enlist(DbConnection connection, DbTransaction transaction);
}

internal interface IInstrumentTransaction : IAsyncDisposable
{
    IInstrumentRuntimeRepository Runtime { get; }

    IInstrumentRegistrationRepository Registrations { get; }

    Task CommitAsync(CancellationToken cancellationToken = default);

    Task RollbackAsync(CancellationToken cancellationToken = default);
}

internal interface IInstrumentRuntimeRepository
{
    Task EnsureHostAndInstrumentSeededAsync(
        string deviceHostId,
        string transportMode,
        string instrumentId,
        string model,
        string serialNumber,
        CancellationToken cancellationToken = default);

    Task<InstrumentRuntimeSnapshot?> LoadRuntimeSnapshotAsync(
        string instrumentId,
        bool forUpdate,
        CancellationToken cancellationToken = default);

    Task InsertInitialRuntimeAsync(
        string instrumentId,
        string gateState,
        string? gateReason,
        CancellationToken cancellationToken = default);

    Task ResetRuntimeToReconcilingOnRestartAsync(
        string instrumentId,
        string gateState,
        string gateReason,
        CancellationToken cancellationToken = default);

    Task UpdateRuntimeGateAsync(
        string instrumentId,
        string gateState,
        string? gateReason,
        bool requiresOperatorConfirmation,
        bool incrementEpoch,
        long? hostGeneration,
        long? connectionGeneration,
        CancellationToken cancellationToken = default);

    Task MarkOperationRequiresRecoveryConfirmationAsync(
        Guid operationId,
        string? detail,
        CancellationToken cancellationToken = default);

    Task<InstrumentOperationRecord> InsertArmedOperationAsync(
        ArmOperationRequest request,
        InstrumentRuntimeSnapshot runtime,
        CancellationToken cancellationToken = default);

    Task SetActiveOperationAsync(
        string instrumentId,
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<string?> FindOperationInstrumentIdAsync(
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<InstrumentOperationRecord?> LockOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<InstrumentOperationRecord> UpdateOperationStateAsync(
        AdvanceOperationStateRequest request,
        string targetState,
        bool markRecoveryConfirm,
        CancellationToken cancellationToken = default);

    Task UpdateRuntimeOnUnknownOperationAsync(
        string instrumentId,
        string gateState,
        string reason,
        CancellationToken cancellationToken = default);

    Task UpdateRuntimeOnTerminalOperationAsync(
        string instrumentId,
        Guid operationId,
        bool shouldCloseGate,
        string blockedConfirmState,
        string? statusDetail,
        bool requiresRecoveryConfirmation,
        CancellationToken cancellationToken = default);

    Task<Guid[]> LockPendingConfirmationOperationIdsAsync(
        string instrumentId,
        CancellationToken cancellationToken = default);

    Task ApplyTechnicalConfirmationRuntimeUpdateAsync(
        string instrumentId,
        string reconcilingState,
        long expectedVersion,
        long resultingVersion,
        CancellationToken cancellationToken = default);

    Task<DateTimeOffset> InsertTechnicalConfirmationAsync(
        Guid confirmationId,
        string instrumentId,
        string operatorName,
        string reason,
        long expectedRuntimeVersion,
        long resultingRuntimeVersion,
        CancellationToken cancellationToken = default);

    Task InsertTechnicalConfirmationOperationAsync(
        Guid confirmationId,
        Guid operationId,
        CancellationToken cancellationToken = default);

    Task<int> ReleaseActiveOperationSlotAsync(
        string instrumentId,
        Guid operationId,
        CancellationToken cancellationToken = default);
}

internal interface IInstrumentRegistrationRepository
{
    Task<WorkstationInstrumentSelection> InitializeSelectionAsync(
        string defaultDeviceHostId,
        string transportMode,
        CancellationToken cancellationToken = default);

    Task SaveSelectionAsync(
        WorkstationInstrumentSelection selection,
        CancellationToken cancellationToken = default);

    Task<RegisteredInstrument?> UpsertInstrumentAsync(
        NewInstrumentRegistration record,
        CancellationToken cancellationToken = default);

    Task EnsureRuntimeRowAsync(
        string instrumentId,
        CancellationToken cancellationToken = default);

    Task<RegisteredInstrument?> UpdateInstrumentAsync(
        UpdateInstrumentRecord record,
        CancellationToken cancellationToken = default);

    Task<WorkstationInstrumentSelection?> ArchiveInstrumentAndClearSelectionAsync(
        string instrumentId,
        CancellationToken cancellationToken = default);
}

internal sealed record NewInstrumentRegistration(
    string InstrumentId,
    string DeviceHostId,
    string DisplayName,
    string? Model,
    string? ProtocolModel,
    string? SerialNumber,
    string Host,
    int Port,
    string? DeviceSource,
    string? Tier,
    string? Location,
    string? Notes,
    DateTime? VerifiedAtUtc,
    string? FirmwareVersion,
    string? HardwareVersion);

internal sealed record UpdateInstrumentRecord(
    string InstrumentId,
    string? DisplayName,
    string? Host,
    int? Port,
    bool? IsEnabled,
    string? DeviceSource,
    string? Tier,
    string? Location,
    string? Notes,
    string? VerifiedModel,
    string? VerifiedSerial,
    DateTime? VerifiedAtUtc,
    string? FirmwareVersion,
    string? HardwareVersion);

internal sealed class DuplicateInstrumentOperationException(Guid operationId, Exception innerException)
    : Exception($"Operation '{operationId:D}' conflicted with an existing operation.", innerException)
{
    public Guid OperationId { get; } = operationId;
}

internal sealed class DuplicateInstrumentRegistrationException(string instrumentId, Exception innerException)
    : Exception($"Instrument '{instrumentId}' conflicted with an existing model and serial number.", innerException)
{
    public string InstrumentId { get; } = instrumentId;
}
