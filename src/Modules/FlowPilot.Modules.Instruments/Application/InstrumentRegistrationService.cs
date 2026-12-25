using FlowPilot.Modules.Instruments.Application.Ports;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Domain;

namespace FlowPilot.Modules.Instruments.Application;

internal sealed class InstrumentRegistrationService(
    InstrumentsPersistenceOptions options,
    IInstrumentUnitOfWork unitOfWork,
    IInstrumentReadQueries readQueries) : IInstrumentRegistrationService
{
    public async Task<WorkstationInstrumentSelection> InitializeSelectionAsync(CancellationToken ct)
    {
        await using var tx = await unitOfWork.BeginAsync(cancellationToken: ct).ConfigureAwait(false);
        try
        {
            var selection = await tx.Registrations
                .InitializeSelectionAsync(options.DefaultDeviceHostId, options.TransportMode, ct)
                .ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return selection;
        }
        catch
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            throw;
        }
    }

    public async Task SaveSelectionAsync(WorkstationInstrumentSelection selection, CancellationToken ct)
    {
        await using var tx = await unitOfWork.BeginAsync(cancellationToken: ct).ConfigureAwait(false);
        try
        {
            await tx.Registrations.SaveSelectionAsync(selection, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            throw;
        }
    }

    public Task<IReadOnlyList<RegisteredInstrument>> ListAsync(CancellationToken cancellationToken) =>
        readQueries.ListInstrumentsAsync(cancellationToken);

    public Task<RegisteredInstrument?> FindAsync(string instrumentId, CancellationToken cancellationToken) =>
        readQueries.FindInstrumentAsync(instrumentId, cancellationToken);

    public Task<InstrumentRegistrationResult> RegisterAsync(RegisterInstrument input, CancellationToken ct) =>
        RegisterAsync(input, evidence: null, ct);

    internal async Task<InstrumentRegistrationResult> RegisterAsync(
        RegisterInstrument input,
        InstrumentProbeEvidence? evidence,
        CancellationToken cancellationToken)
    {
        var (isValid, hasProductModel) = InstrumentRegistrationPolicy.ValidateRegister(input, evidence is not null);
        if (!isValid)
        {
            return InstrumentRegistrationPolicy.InvalidDetails();
        }

        var record = new NewInstrumentRegistration(
            InstrumentId: Guid.NewGuid().ToString("N"),
            DeviceHostId: options.DefaultDeviceHostId,
            DisplayName: input.DisplayName!.Trim(),
            Model: hasProductModel ? input.Model : null,
            ProtocolModel: evidence?.Identity.Model ?? (hasProductModel ? null : input.Model!.Trim()),
            SerialNumber: evidence?.Identity.SerialNumber ?? input.SerialNumber?.Trim(),
            Host: input.Host!.Trim(),
            Port: input.Port!.Value,
            DeviceSource: input.DeviceSource,
            Tier: hasProductModel ? InstrumentRegistrationModels.Lambda35PeakTier : input.Tier,
            Location: input.Location?.Trim(),
            Notes: input.Notes?.Trim(),
            VerifiedAtUtc: evidence?.VerifiedAtUtc,
            FirmwareVersion: evidence?.Identity.FirmwareVersion,
            HardwareVersion: evidence?.Identity.HardwareVersion);

        await using var tx = await unitOfWork.BeginAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            var instrument = await tx.Registrations
                .UpsertInstrumentAsync(record, cancellationToken)
                .ConfigureAwait(false);

            if (instrument is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return InstrumentRegistrationPolicy.AlreadyRegistered();
            }

            await tx.Registrations
                .EnsureRuntimeRowAsync(instrument.InstrumentId, cancellationToken)
                .ConfigureAwait(false);

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new(instrument, null, null);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    public Task<InstrumentRegistrationResult> UpdateAsync(
        string instrumentId,
        UpdateInstrument input,
        CancellationToken ct) =>
        UpdateAsync(instrumentId, input, evidence: null, ct);

    internal async Task<InstrumentRegistrationResult> UpdateAsync(
        string instrumentId,
        UpdateInstrument input,
        InstrumentProbeEvidence? evidence,
        CancellationToken cancellationToken)
    {
        if (!InstrumentRegistrationPolicy.ValidateUpdate(input, evidence is not null))
        {
            return InstrumentRegistrationPolicy.InvalidDetails();
        }

        var record = new UpdateInstrumentRecord(
            InstrumentId: instrumentId,
            DisplayName: input.DisplayName?.Trim(),
            Host: input.Host?.Trim(),
            Port: input.Port,
            IsEnabled: input.IsEnabled,
            DeviceSource: input.DeviceSource,
            Tier: input.Tier,
            Location: input.Location?.Trim(),
            Notes: input.Notes?.Trim(),
            VerifiedModel: evidence?.Identity.Model,
            VerifiedSerial: evidence?.Identity.SerialNumber,
            VerifiedAtUtc: evidence?.VerifiedAtUtc,
            FirmwareVersion: evidence?.Identity.FirmwareVersion,
            HardwareVersion: evidence?.Identity.HardwareVersion);

        await using var tx = await unitOfWork.BeginAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            var instrument = await tx.Registrations
                .UpdateInstrumentAsync(record, cancellationToken)
                .ConfigureAwait(false);

            if (instrument is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return InstrumentRegistrationPolicy.NotFound();
            }

            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new(instrument, null, null);
        }
        catch (DuplicateInstrumentRegistrationException)
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return InstrumentRegistrationPolicy.AlreadyRegistered();
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    internal async Task<WorkstationInstrumentSelection?> ArchiveAsync(string instrumentId, CancellationToken ct)
    {
        await using var tx = await unitOfWork.BeginAsync(cancellationToken: ct).ConfigureAwait(false);
        try
        {
            var selection = await tx.Registrations
                .ArchiveInstrumentAndClearSelectionAsync(instrumentId, ct)
                .ConfigureAwait(false);

            if (selection is null)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return null;
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
            return selection;
        }
        catch
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            throw;
        }
    }
}
