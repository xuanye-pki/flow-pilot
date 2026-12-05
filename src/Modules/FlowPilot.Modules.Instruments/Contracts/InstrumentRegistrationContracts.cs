namespace FlowPilot.Modules.Instruments.Contracts;

public sealed record RegisteredInstrument(
    string InstrumentId,
    string? DisplayName,
    string? Model,
    string? SerialNumber,
    string? Host,
    int? Port,
    bool IsEnabled,
    string? DeviceSource = null,
    string? Tier = null,
    string? Location = null,
    string? Notes = null,
    DateTime? VerifiedAtUtc = null,
    DateTime? ArchivedAtUtc = null,
    string? ProtocolModel = null)
{
    public bool CanConnect => ArchivedAtUtc is null && IsEnabled && HasConnectionDetails &&
        !string.IsNullOrWhiteSpace(SerialNumber) && !string.IsNullOrWhiteSpace(ProtocolModel);

    public bool HasConnectionDetails =>
        !string.IsNullOrWhiteSpace(DisplayName) &&
        (!string.IsNullOrWhiteSpace(Model) || !string.IsNullOrWhiteSpace(ProtocolModel)) &&
        !string.IsNullOrWhiteSpace(Host) &&
        Port is >= 1 and <= 65535;
}

public sealed record RegisterInstrument(
    string? DisplayName = null,
    string? Model = null,
    string? SerialNumber = null,
    string? Host = null,
    int? Port = null,
    string? DeviceSource = null,
    string? Tier = null,
    string? Location = null,
    string? Notes = null,
    Guid? VerificationId = null);

public sealed record UpdateInstrument(
    string? DisplayName = null,
    string? Host = null,
    int? Port = null,
    bool? IsEnabled = null,
    string? DeviceSource = null,
    string? Tier = null,
    string? Location = null,
    string? Notes = null,
    Guid? VerificationId = null);

public sealed record InstrumentRegistrationResult(RegisteredInstrument? Instrument, string? Code, string? Message);

public sealed record InstrumentConnectionTest(
    string? Host = null, int? Port = null, string? DeviceSource = null, string? InstrumentId = null,
    string? Model = null);

public sealed record InstrumentConnectionVerification(
    Guid VerificationId, string? Model, string ProtocolModel, string SerialNumber, string FirmwareVersion, string HardwareVersion);

public sealed record InstrumentConnectionTestResult(
    InstrumentConnectionVerification? Verification = null, string? Code = null, string? Message = null);

public interface IInstrumentRegistrationService
{
    Task<IReadOnlyList<RegisteredInstrument>> ListAsync(CancellationToken cancellationToken);

    Task<RegisteredInstrument?> FindAsync(string instrumentId, CancellationToken cancellationToken);

    Task<InstrumentRegistrationResult> RegisterAsync(RegisterInstrument input, CancellationToken cancellationToken);

    Task<InstrumentRegistrationResult> UpdateAsync(
        string instrumentId, UpdateInstrument input, CancellationToken cancellationToken);
}

public sealed record WorkstationInstrumentSelection(
    string? ActiveInstrumentId, string? LastInstrumentId, string? DefaultInstrumentId = null);

public sealed record InstrumentSelectionResult(string? Code = null, string? Message = null, Guid? OperationId = null);

public interface IWorkstationInstrumentService
{
    WorkstationInstrumentSelection Selection { get; }

    Task InitializeAsync(CancellationToken cancellationToken);

    Task SynchronizeHostAsync(CancellationToken cancellationToken);

    Task<InstrumentSelectionResult> SelectAsync(string? instrumentId, CancellationToken cancellationToken);
    Task<InstrumentSelectionResult> SetDefaultAsync(string instrumentId, CancellationToken cancellationToken);
    Task<InstrumentSelectionResult> ArchiveRegistrationAsync(string instrumentId, CancellationToken cancellationToken);
    Task<InstrumentConnectionTestResult> TestConnectionAsync(InstrumentConnectionTest input, CancellationToken cancellationToken);
    Task<InstrumentRegistrationResult> RegisterAsync(RegisterInstrument input, CancellationToken cancellationToken);

    Task<InstrumentRegistrationResult> UpdateRegistrationAsync(
        string instrumentId, UpdateInstrument input, CancellationToken cancellationToken);

    Task<TResult> WithSelectionAsync<TResult>(
        Func<WorkstationInstrumentSelection, Task<TResult>> action, CancellationToken cancellationToken);
}

public interface IDeviceHostInstrumentTarget
{
    Task<(DeviceHardwareIdentity? Identity, string? Detail)> TestConnectionAsync(
        string host, int port, CancellationToken cancellationToken);

    Task<RebuildInstrumentSessionResult> ChangeTargetAsync(
        RegisteredInstrument? target,
        long authorityEpoch,
        bool recoverTarget,
        CancellationToken cancellationToken);
}
