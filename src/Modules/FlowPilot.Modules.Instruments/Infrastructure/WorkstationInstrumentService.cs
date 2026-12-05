using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Instruments.Domain;

namespace FlowPilot.Modules.Instruments.Infrastructure;

internal sealed record InstrumentProbeEvidence(
    InstrumentConnectionTest Target, DeviceHardwareIdentity Identity, DateTime VerifiedAtUtc);

internal sealed class WorkstationInstrumentService(
    PostgresInstrumentRegistrationService registrations,
    IInstrumentRuntimeService runtime,
    IDeviceHostGateway host,
    IDeviceHostInstrumentTarget targetControl) : IWorkstationInstrumentService
{
    private readonly SemaphoreSlim _selectionLock = new(1, 1);
    private readonly Dictionary<Guid, InstrumentProbeEvidence> _probeEvidence = [];
    private static readonly TimeSpan ProbeValidity = TimeSpan.FromMinutes(10);
    private WorkstationInstrumentSelection _selection = new(null, null);
    private volatile string? _resolvedHostSession;
    private volatile bool _requiresStartupResolution = true;

    public WorkstationInstrumentSelection Selection => Volatile.Read(ref _selection);

    public async Task InitializeAsync(CancellationToken cancellationToken) =>
        Volatile.Write(ref _selection, await registrations.InitializeSelectionAsync(cancellationToken));

    public async Task SynchronizeHostAsync(CancellationToken ct)
    {
        var session = host.GetSessionSnapshot();
        if (!session.ControlStreamConnected || !session.SpectrumStreamConnected ||
            (!_requiresStartupResolution && session.HostSessionId == _resolvedHostSession))
        {
            return;
        }

        await _selectionLock.WaitAsync(ct);
        try
        {
            await ResolveHostSessionAsync(ct);
        }
        finally
        {
            _selectionLock.Release();
        }
    }

    public Task<InstrumentSelectionResult> SelectAsync(string? instrumentId, CancellationToken ct) =>
        WithSelectionAsync(async _ =>
        {
            if (!await ResolveHostSessionAsync(ct))
            {
                return new InstrumentSelectionResult("InstrumentRecoveryPending",
                    "Wait for DeviceHost to reconnect and resolve the current instrument.");
            }

            RegisteredInstrument? target = null;
            if (instrumentId is not null)
            {
                target = await registrations.FindAsync(instrumentId, ct);
                if (target is not { CanConnect: true })
                {
                    return new InstrumentSelectionResult("InstrumentNotSelectable",
                        "Choose an enabled instrument with complete connection details.");
                }
            }

            var current = Selection;
            if (current.ActiveInstrumentId is { } currentId)
            {
                if (instrumentId == currentId)
                {
                    return host.GetSessionSnapshot().InstrumentLinkState == InstrumentLinkState.Connected
                        ? new InstrumentSelectionResult()
                        : new InstrumentSelectionResult("InstrumentRecoveryPending",
                            "The selected instrument is reconnecting. Use the connection recovery controls if needed.");
                }

                var blocked = await GetReleaseBlockAsync(currentId, ct);
                if (blocked is not null)
                {
                    return blocked;
                }

                ct.ThrowIfCancellationRequested();
                var released = await targetControl.ChangeTargetAsync(null, 0, recoverTarget: false, CancellationToken.None);
                if (!released.Succeeded)
                {
                    return new InstrumentSelectionResult("InstrumentReleaseBlocked", released.Detail);
                }

                _requiresStartupResolution = true;
                current = current with { ActiveInstrumentId = null };
                await SaveAsync(current, CancellationToken.None);
                _requiresStartupResolution = false;
            }

            if (target is null)
            {
                return new InstrumentSelectionResult();
            }

            var targetRuntime = await runtime.UpdateGateStateAsync(target.InstrumentId,
                InstrumentGateStates.BlockedReconciling, "Verifying the selected instrument connection.",
                requiresOperatorConfirmation: false, cancellationToken: ct);
            ct.ThrowIfCancellationRequested();
            _requiresStartupResolution = true;
            await SaveAsync(current with { ActiveInstrumentId = target.InstrumentId }, CancellationToken.None);
            var connected = await targetControl.ChangeTargetAsync(
                target, targetRuntime.AuthorityEpoch, recoverTarget: false, CancellationToken.None);
            if (!connected.Succeeded)
            {
                if (connected.Accepted && host.GetSessionSnapshot().SelectedInstrumentId is null)
                {
                    await SaveAsync(current, CancellationToken.None);
                    _requiresStartupResolution = false;
                }
                else
                {
                    _requiresStartupResolution = true;
                }

                return new InstrumentSelectionResult("InstrumentConnectionFailed", connected.Detail);
            }

            await SaveAsync(Selection with { LastInstrumentId = target.InstrumentId }, CancellationToken.None);
            _requiresStartupResolution = false;
            return new InstrumentSelectionResult();
        }, ct);

    public Task<InstrumentConnectionTestResult> TestConnectionAsync(InstrumentConnectionTest input, CancellationToken ct) =>
        WithSelectionAsync<InstrumentConnectionTestResult>(async current =>
        {
            if (!PostgresInstrumentRegistrationService.ValidHost(input.Host) ||
                input.Model is not (null or InstrumentRegistrationModels.Lambda35Peak) ||
                input.Port is not (>= 1 and <= 65535) || input.DeviceSource is not ("physical" or "simulator"))
            {
                return new(Code: "InvalidInstrumentDetails", Message: "Choose a device source and enter a valid host and TCP port.");
            }

            if (current.ActiveInstrumentId is not null)
            {
                return new(Code: "DisconnectInstrumentFirst", Message: "Disconnect the current instrument before testing.");
            }

            if (!await ResolveHostSessionAsync(ct))
            {
                return new(Code: "InstrumentRecoveryPending", Message: "DeviceHost must be connected and reconciled before testing.");
            }

            RegisteredInstrument? registered = null;
            if (input.InstrumentId is { } instrumentId)
            {
                registered = await registrations.FindAsync(instrumentId, ct);
                if (registered is null || registered.ArchivedAtUtc is not null)
                {
                    return new(Code: "InstrumentNotFound", Message: "The instrument registration does not exist.");
                }
            }

            if (registered is not null && input.Model is not null && input.Model != registered.Model)
            {
                return new(Code: "InstrumentIdentityMismatch", Message: "The selected model differs from the instrument registration.");
            }

            ct.ThrowIfCancellationRequested();
            var target = input with { Host = input.Host!.Trim(), Model = input.Model ?? registered?.Model };
            var (identity, detail) = await targetControl.TestConnectionAsync(target.Host!, target.Port!.Value, CancellationToken.None);
            if (identity is null || !PostgresInstrumentRegistrationService.ValidText(identity.Model) ||
                !PostgresInstrumentRegistrationService.ValidText(identity.SerialNumber))
            {
                return new(Code: "InstrumentConnectionFailed", Message: detail ?? "DeviceHost did not return a valid instrument identity.");
            }

            if (!MatchesRegisteredIdentity(registered, identity))
            {
                return new(Code: "InstrumentIdentityMismatch", Message: "The device does not match the registered protocol identity or serial number.");
            }

            var now = DateTime.UtcNow;
            foreach (var expired in _probeEvidence.Where(entry => now - entry.Value.VerifiedAtUtc >= ProbeValidity).ToArray())
            {
                _probeEvidence.Remove(expired.Key);
            }
            if (_probeEvidence.Count >= 32)
            {
                _probeEvidence.Remove(_probeEvidence.MinBy(entry => entry.Value.VerifiedAtUtc).Key);
            }

            var verificationId = Guid.NewGuid();
            _probeEvidence.Add(verificationId, new(target, identity, now));
            return new(new InstrumentConnectionVerification(verificationId, target.Model, identity.Model, identity.SerialNumber,
                identity.FirmwareVersion, identity.HardwareVersion));
        }, ct);

    public Task<InstrumentRegistrationResult> RegisterAsync(RegisterInstrument input, CancellationToken ct) =>
        WithSelectionAsync(async _ =>
        {
            var evidence = FindEvidence(input.VerificationId,
                new(input.Host?.Trim(), input.Port, input.DeviceSource,
                    Model: input.Model == InstrumentRegistrationModels.LegacyUnverified ? null : input.Model));
            if (input.VerificationId is not null && (evidence is null || input.SerialNumber is not null ||
                input.Model is not (InstrumentRegistrationModels.Lambda35Peak or InstrumentRegistrationModels.LegacyUnverified)))
            {
                return VerificationRequired();
            }

            var result = await registrations.RegisterAsync(input, evidence, ct);
            ConsumeEvidence(input.VerificationId, result);
            return result;
        }, ct);

    public Task<InstrumentSelectionResult> SetDefaultAsync(string instrumentId, CancellationToken ct) =>
        WithSelectionAsync<InstrumentSelectionResult>(async current =>
        {
            if (await registrations.FindAsync(instrumentId, ct) is not { ArchivedAtUtc: null })
            {
                return new("InstrumentNotFound", "The instrument registration does not exist.");
            }

            await SaveAsync(current with { DefaultInstrumentId = instrumentId }, ct);
            return new();
        }, ct);

    public Task<InstrumentSelectionResult> ArchiveRegistrationAsync(string instrumentId, CancellationToken ct) =>
        WithSelectionAsync<InstrumentSelectionResult>(async current =>
        {
            if (await registrations.FindAsync(instrumentId, ct) is not { ArchivedAtUtc: null })
            {
                return new("InstrumentNotFound", "The instrument registration does not exist.");
            }

            if (current.ActiveInstrumentId == instrumentId || host.GetSessionSnapshot().SelectedInstrumentId == instrumentId)
            {
                return new("DisconnectInstrumentFirst", "Disconnect the current instrument before removing its registration.");
            }

            if (await GetReleaseBlockAsync(instrumentId, ct) is { } blocked)
            {
                return blocked;
            }

            ct.ThrowIfCancellationRequested();
            var updated = await registrations.ArchiveAsync(instrumentId, CancellationToken.None);
            if (updated is null)
            {
                return new("InstrumentNotFound", "The instrument registration does not exist.");
            }

            Volatile.Write(ref _selection, updated);
            return new();
        }, ct);

    public Task<InstrumentRegistrationResult> UpdateRegistrationAsync(
        string instrumentId, UpdateInstrument input, CancellationToken ct) =>
        WithSelectionAsync(async current =>
        {
            if (await registrations.FindAsync(instrumentId, ct) is not { ArchivedAtUtc: null } instrument)
            {
                return new InstrumentRegistrationResult(null, "InstrumentNotFound", "The instrument registration does not exist.");
            }

            if (instrument.Model == InstrumentRegistrationModels.Lambda35Peak &&
                input.Tier is not (null or InstrumentRegistrationModels.Lambda35PeakTier))
            {
                return new InstrumentRegistrationResult(null, "InvalidInstrumentDetails", "Lambda 35 Peak is a mid-range instrument.");
            }

            if (current.ActiveInstrumentId == instrumentId &&
                ((input.Host is not null && input.Host.Trim() != instrument.Host &&
                  (instrument.Host is not null || host.GetSessionSnapshot().SelectedInstrumentId is not null)) ||
                 (input.Port is not null && input.Port != instrument.Port &&
                  (instrument.Port is not null || host.GetSessionSnapshot().SelectedInstrumentId is not null)) ||
                 (input.IsEnabled == false && instrument.IsEnabled) ||
                 (input.DeviceSource is not null && input.DeviceSource != instrument.DeviceSource) ||
                 input.VerificationId is not null))
            {
                return new InstrumentRegistrationResult(null, "DisconnectInstrumentFirst",
                    "Disconnect the current instrument before changing its endpoint or disabling it.");
            }

            var evidence = FindEvidence(input.VerificationId,
                new(input.Host?.Trim() ?? instrument.Host, input.Port ?? instrument.Port,
                    input.DeviceSource ?? instrument.DeviceSource, instrumentId, instrument.Model));
            if (input.VerificationId is not null && (evidence is null || !MatchesRegisteredIdentity(instrument, evidence.Identity)))
            {
                return VerificationRequired();
            }

            var updated = await registrations.UpdateAsync(instrumentId, input, evidence, ct);
            ConsumeEvidence(input.VerificationId, updated);
            if (_requiresStartupResolution && current.ActiveInstrumentId == instrumentId &&
                updated.Instrument is { CanConnect: true })
            {
                await ResolveHostSessionAsync(CancellationToken.None);
            }

            return updated;
        }, ct);

    private InstrumentProbeEvidence? FindEvidence(Guid? verificationId, InstrumentConnectionTest target) =>
        verificationId is { } id && _probeEvidence.TryGetValue(id, out var evidence) &&
        evidence.Target == target && DateTime.UtcNow - evidence.VerifiedAtUtc < ProbeValidity ? evidence : null;

    private static bool MatchesRegisteredIdentity(RegisteredInstrument? registered, DeviceHardwareIdentity identity) =>
        registered is null ||
        registered is { SerialNumber: null, ProtocolModel: null or InstrumentRegistrationModels.LegacyUnverified } ||
        (registered.ProtocolModel == identity.Model &&
         (registered.SerialNumber is null || registered.SerialNumber == identity.SerialNumber));

    private void ConsumeEvidence(Guid? verificationId, InstrumentRegistrationResult result)
    {
        if (verificationId is { } id && result.Instrument is not null)
        {
            _probeEvidence.Remove(id);
        }
    }

    private static InstrumentRegistrationResult VerificationRequired() =>
        new(null, "InstrumentVerificationExpired", "Connection details have changed or verification has expired. Test the connection again.");

    public async Task<TResult> WithSelectionAsync<TResult>(
        Func<WorkstationInstrumentSelection, Task<TResult>> action, CancellationToken ct)
    {
        await _selectionLock.WaitAsync(ct);
        try
        {
            return await action(Selection);
        }
        finally
        {
            _selectionLock.Release();
        }
    }

    private async Task<bool> ResolveHostSessionAsync(CancellationToken ct)
    {
        var session = host.GetSessionSnapshot();
        if (!session.ControlStreamConnected || !session.SpectrumStreamConnected)
        {
            return false;
        }

        if (!_requiresStartupResolution && session.HostSessionId == _resolvedHostSession)
        {
            return true;
        }

        var current = Selection;
        if (current.ActiveInstrumentId is { } currentId)
        {
            var currentRuntime = await runtime.GetRuntimeAsync(currentId, ct);
            var hostHasResponsibility = session.ActiveOperationId is not null || session.PendingSpoolChunks > 0 ||
                session.BlockingReasons?.Any(r => r.Code is HostBlockingReasonCode.UnconfirmedUnknownOperation or
                    HostBlockingReasonCode.RecoveryConfirmationRequired) == true;
            if (currentRuntime is null || (hostHasResponsibility && session.SelectedInstrumentId is { } reportedId &&
                reportedId != currentId))
            {
                return false;
            }

            if (hostHasResponsibility || currentRuntime.ActiveOperationId is not null ||
                currentRuntime.HasUnknownOperation || currentRuntime.RequiresOperatorConfirmation)
            {
                var instrument = await registrations.FindAsync(currentId, ct);
                if (instrument is not { CanConnect: true })
                {
                    return false;
                }

                var recovery = await targetControl.ChangeTargetAsync(instrument, currentRuntime.AuthorityEpoch, recoverTarget: true, ct);
                if (!recovery.Accepted || host.GetSessionSnapshot().SelectedInstrumentId != currentId)
                {
                    return false;
                }
            }
            else
            {
                var released = await targetControl.ChangeTargetAsync(null, 0, recoverTarget: false, ct);
                if (!released.Succeeded)
                {
                    return false;
                }

                await SaveAsync(current with { ActiveInstrumentId = null }, CancellationToken.None);
            }
        }
        else if (session.SelectedInstrumentId is not null)
        {
            // Do not admit work while DeviceHost reports a connection outside the durable selection.
            return false;
        }

        _resolvedHostSession = session.HostSessionId;
        _requiresStartupResolution = false;
        return true;
    }

    private async Task<InstrumentSelectionResult?> GetReleaseBlockAsync(string instrumentId, CancellationToken ct)
    {
        var current = await runtime.GetRuntimeAsync(instrumentId, ct);
        if (current?.ActiveOperationId is { } active)
        {
            return new("InstrumentReleaseBlocked", $"Operation '{active}' must settle before releasing the instrument.", active);
        }

        if (current is null || current.HasUnknownOperation || current.RequiresOperatorConfirmation)
        {
            var pending = (await runtime.GetPendingConfirmationOperationsAsync(instrumentId, ct)).FirstOrDefault();
            return new("InstrumentReleaseBlocked", "Finish recovery for the current instrument before releasing it.", pending?.OperationId);
        }

        return null;
    }

    private async Task SaveAsync(WorkstationInstrumentSelection selection, CancellationToken ct)
    {
        await registrations.SaveSelectionAsync(selection, ct);
        Volatile.Write(ref _selection, selection);
    }
}
