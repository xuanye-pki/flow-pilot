using FlowPilot.Modules.Instruments.Contracts;

namespace FlowPilot.Modules.Instruments.Infrastructure;

internal sealed class WorkstationInstrumentService(
    PostgresInstrumentRegistrationService registrations,
    IInstrumentRuntimeService runtime,
    IDeviceHostGateway host,
    IDeviceHostInstrumentTarget targetControl) : IWorkstationInstrumentService
{
    private readonly SemaphoreSlim _selectionLock = new(1, 1);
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

    public Task<InstrumentRegistrationResult> UpdateRegistrationAsync(
        string instrumentId, UpdateInstrument input, CancellationToken ct) =>
        WithSelectionAsync(async current =>
        {
            var instrument = await registrations.FindAsync(instrumentId, ct);
            if (instrument is not null && current.ActiveInstrumentId == instrumentId &&
                ((input.Host is not null && input.Host.Trim() != instrument.Host &&
                  (instrument.Host is not null || host.GetSessionSnapshot().SelectedInstrumentId is not null)) ||
                 (input.Port is not null && input.Port != instrument.Port &&
                  (instrument.Port is not null || host.GetSessionSnapshot().SelectedInstrumentId is not null)) ||
                 (input.IsEnabled == false && instrument.IsEnabled)))
            {
                return new InstrumentRegistrationResult(null, "DisconnectInstrumentFirst",
                    "Disconnect the current instrument before changing its endpoint or disabling it.");
            }

            var updated = await registrations.UpdateAsync(instrumentId, input, ct);
            if (_requiresStartupResolution && current.ActiveInstrumentId == instrumentId &&
                updated.Instrument is { CanConnect: true })
            {
                await ResolveHostSessionAsync(CancellationToken.None);
            }

            return updated;
        }, ct);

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
