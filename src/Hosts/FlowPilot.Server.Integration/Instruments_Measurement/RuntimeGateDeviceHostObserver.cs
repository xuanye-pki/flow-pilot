using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace FlowPilot.Server.Integration;

internal sealed class RuntimeGateDeviceHostObserver(
    RuntimeGateState gateState,
    string defaultInstrumentId,
    IServiceProvider serviceProvider,
    Func<DeviceHostSessionSnapshot, object?>? telemetryMapper = null) : IDeviceHostGateObserver
{
    private readonly Lock _queueSync = new();
    private Task _notificationChain = Task.CompletedTask;

    public void OnCommunicationDisconnected(string reason) =>
        OnCommunicationDisconnected(reason, runtimeAlreadySynced: false);

    public void OnCommunicationDisconnected(string reason, bool runtimeAlreadySynced)
    {
        EnqueueNotification(async () =>
        {
            if (HasCurrentDualStreams())
            {
                gateState.NotifyCommunicationRecovered();
                await WakeRecoveryAsync().ConfigureAwait(false);
                return;
            }

            gateState.TripCommunicationGate(reason, requiresOperatorConfirmation: false);
            if (!runtimeAlreadySynced)
            {
                var runtime = serviceProvider.GetService<IInstrumentRuntimeService>();
                var instrumentId = GetCurrentInstrumentId();
                if (runtime is not null && instrumentId is not null)
                {
                    await runtime.UpdateGateStateAsync(instrumentId, InstrumentGateStates.BlockedCommunication,
                        reason, requiresOperatorConfirmation: false).ConfigureAwait(false);
                }
            }

            await PublishStatusBroadcastAsync(InstrumentGateStates.BlockedCommunication, reason).ConfigureAwait(false);
        });
    }

    public void OnCommunicationReconnected(string deviceHostId, bool hasUnreconciledState)
    {
        EnqueueNotification(async () =>
        {
            if (HasCurrentDualStreams())
            {
                gateState.NotifyCommunicationRecovered();
                await SynchronizeWorkstationAsync().ConfigureAwait(false);
                await WakeRecoveryAsync().ConfigureAwait(false);
            }
        });
    }

    private bool HasCurrentDualStreams() =>
        serviceProvider.GetService<IDeviceHostGateway>()?.GetSessionSnapshot() is
            { ControlStreamConnected: true, SpectrumStreamConnected: true };

    public void OnHostStatusChanged(DeviceHostSessionSnapshot snapshot)
    {
        EnqueueNotification(async () =>
        {
            await SynchronizeWorkstationAsync().ConfigureAwait(false);
            await WakeRecoveryAsync().ConfigureAwait(false);
            await PublishHostStatusChangedAsync(snapshot).ConfigureAwait(false);
        });
    }

    public void OnInstrumentTelemetryChanged(DeviceHostSessionSnapshot snapshot)
    {
        var publisher = serviceProvider.GetService<IAcquisitionEventPublisher>();
        if (publisher is null)
        {
            return;
        }

        var workstation = serviceProvider.GetService<IWorkstationInstrumentService>();
        var instrumentId = workstation is not null ? workstation.Selection.ActiveInstrumentId : defaultInstrumentId;
        if (string.IsNullOrWhiteSpace(instrumentId))
        {
            return;
        }

        var targetVerified = workstation is null || snapshot.SelectedInstrumentId == instrumentId;
        var telemetry = targetVerified && telemetryMapper is not null ? telemetryMapper(snapshot) : null;
        _ = publisher.PublishInstrumentTelemetryUpdatedAsync(instrumentId, telemetry).AsTask();
    }

    private void EnqueueNotification(Func<Task> work)
    {
        lock (_queueSync)
        {
            _notificationChain = _notificationChain
                .ContinueWith(
                    static (_, state) => ExecuteSafelyAsync((Func<Task>)state!),
                    work,
                    CancellationToken.None,
                    TaskContinuationOptions.None,
                    TaskScheduler.Default)
                .Unwrap();
        }
    }

    private static async Task ExecuteSafelyAsync(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch
        {
            // Best-effort sequential notification delivery.
        }
    }

    private async Task PublishHostStatusChangedAsync(DeviceHostSessionSnapshot snapshot)
    {
        var publisher = serviceProvider.GetService<IAcquisitionEventPublisher>();
        if (publisher is null)
        {
            return;
        }

        try
        {
            var gateStateName = HostStatusCodeFormatter.ToWireCode(snapshot.InstrumentLinkState);
            var runtimeService = serviceProvider.GetService<IInstrumentRuntimeService>();
            var instrumentId = GetCurrentInstrumentId();
            if (runtimeService is not null && instrumentId is not null)
            {
                var runtime = await runtimeService.GetRuntimeAsync(instrumentId).ConfigureAwait(false);
                if (runtime is not null)
                {
                    gateStateName = runtime.GateState;
                }
            }

            var reason = snapshot.BlockingReasons is { Count: > 0 }
                ? snapshot.BlockingReasons[0].Summary
                : snapshot.LastGateReason;

            await publisher.PublishSystemStatusChangedAsync(instrumentId ?? defaultInstrumentId, gateStateName, reason).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort non-authoritative SignalR broadcast.
        }
    }

    private async Task WakeRecoveryAsync()
    {
        var signalDispatcher = serviceProvider.GetService<ISignalDispatcher>();
        if (signalDispatcher is not null)
        {
            await signalDispatcher.SignalWorkAvailableAsync("devicehost-recovery-evidence-changed").ConfigureAwait(false);
        }
    }

    private string? GetCurrentInstrumentId() =>
        serviceProvider.GetService<IWorkstationInstrumentService>() is { } workstation
            ? workstation.Selection.ActiveInstrumentId : defaultInstrumentId;

    private async Task SynchronizeWorkstationAsync()
    {
        if (serviceProvider.GetService<IWorkstationInstrumentService>() is { } workstation)
        {
            await workstation.SynchronizeHostAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task PublishStatusBroadcastAsync(string gateStateName, string? reason)
    {
        var publisher = serviceProvider.GetService<IAcquisitionEventPublisher>();
        if (publisher is null)
        {
            return;
        }

        try
        {
            await publisher.PublishSystemStatusChangedAsync(defaultInstrumentId, gateStateName, reason).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort non-authoritative SignalR broadcast.
        }
    }
}
