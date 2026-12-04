namespace FlowPilot.Modules.Instruments.Contracts;

public sealed record RegisteredInstrument(
    string InstrumentId,
    string? DisplayName,
    string Model,
    string SerialNumber,
    string? Host,
    int? Port,
    bool IsEnabled)
{
    public bool CanConnect => IsEnabled && HasConnectionDetails;

    public bool HasConnectionDetails =>
        !string.IsNullOrWhiteSpace(DisplayName) &&
        !string.IsNullOrWhiteSpace(Model) &&
        !string.IsNullOrWhiteSpace(SerialNumber) &&
        !string.IsNullOrWhiteSpace(Host) &&
        Port is >= 1 and <= 65535;
}

public sealed record RegisterInstrument(
    string? DisplayName = null,
    string? Model = null,
    string? SerialNumber = null,
    string? Host = null,
    int? Port = null);

public sealed record UpdateInstrument(
    string? DisplayName = null,
    string? Host = null,
    int? Port = null,
    bool? IsEnabled = null);

public sealed record InstrumentRegistrationResult(RegisteredInstrument? Instrument, string? Code, string? Message);

public interface IInstrumentRegistrationService
{
    Task<IReadOnlyList<RegisteredInstrument>> ListAsync(CancellationToken cancellationToken);

    Task<RegisteredInstrument?> FindAsync(string instrumentId, CancellationToken cancellationToken);

    Task<InstrumentRegistrationResult> RegisterAsync(RegisterInstrument input, CancellationToken cancellationToken);

    Task<InstrumentRegistrationResult> UpdateAsync(
        string instrumentId, UpdateInstrument input, CancellationToken cancellationToken);
}

public sealed record WorkstationInstrumentSelection(string? ActiveInstrumentId, string? LastInstrumentId);

public sealed record InstrumentSelectionResult(string? Code = null, string? Message = null, Guid? OperationId = null);

public interface IWorkstationInstrumentService
{
    WorkstationInstrumentSelection Selection { get; }

    Task InitializeAsync(CancellationToken cancellationToken);

    Task SynchronizeHostAsync(CancellationToken cancellationToken);

    Task<InstrumentSelectionResult> SelectAsync(string? instrumentId, CancellationToken cancellationToken);

    Task<InstrumentRegistrationResult> UpdateRegistrationAsync(
        string instrumentId, UpdateInstrument input, CancellationToken cancellationToken);

    Task<TResult> WithSelectionAsync<TResult>(
        Func<WorkstationInstrumentSelection, Task<TResult>> action, CancellationToken cancellationToken);
}

public interface IDeviceHostInstrumentTarget
{
    Task<RebuildInstrumentSessionResult> ChangeTargetAsync(
        RegisteredInstrument? target,
        long authorityEpoch,
        bool recoverTarget,
        CancellationToken cancellationToken);
}
