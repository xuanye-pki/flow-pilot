using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Reporting;
using FlowPilot.Modules.Samples;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.Workflow;
using FlowPilot.Server.DeviceHostAdapter;
using FlowPilot.Server.Endpoints;
using FlowPilot.Server.Hubs;
using FlowPilot.Server.Integration;
using FlowPilot.Server.Persistence;

var builder = WebApplication.CreateBuilder(args);

var lockDirectory = builder.Configuration["FlowPilot:Runtime:LockDirectory"]
    ?? Environment.GetEnvironmentVariable("FLOWPILOT_LOCK_DIR");
var lockOptions = new SingleInstanceLockOptions
{
    LockName = SingleInstanceLockIdentity.ServerLockName,
    LockDirectory = lockDirectory,
};

ISingleInstanceLock singleInstanceLock;
try
{
    // ADR-0003: Acquire machine-wide exclusive lock BEFORE DB, migrations, UDS cleanup, or listeners.
    singleInstanceLock = SingleInstanceLockFactory.Acquire(lockOptions);
}
catch (Exception ex) when (ex is SingleInstanceLockException or PlatformNotSupportedException or InvalidOperationException)
{
    Console.Error.WriteLine($"[FlowPilot.Server] Fatal: unable to acquire single-instance lock '{lockOptions.LockName}': {ex.Message}");
    return 1;
}

using (singleInstanceLock)
{
    var deviceHostSection = builder.Configuration.GetSection("FlowPilot:DeviceHost");
    var rawTransport = deviceHostSection["Transport"];
    if (!string.IsNullOrWhiteSpace(rawTransport) &&
        !string.Equals(rawTransport, "uds", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(rawTransport, "tcp", StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine($"[FlowPilot.Server] Fatal: unsupported DeviceHost transport '{rawTransport}'. Expected 'uds' or 'tcp'.");
        return 1;
    }

    var deviceHostEnabled = deviceHostSection.GetValue<bool?>("Enabled") == true;
    var hasUdsEndpoint = !string.IsNullOrWhiteSpace(deviceHostSection["UdsSocketPath"]) &&
        !string.Equals(rawTransport, "tcp", StringComparison.OrdinalIgnoreCase);
    var hasTcpEndpoint = deviceHostSection.GetValue<int?>("TcpPort") is > 0;

    if (deviceHostEnabled || hasUdsEndpoint || hasTcpEndpoint)
    {
        var serverTransportOptions = new DeviceHostServerTransportOptions();
        deviceHostSection.Bind(serverTransportOptions);

        DeviceHostTransportMode mode;
        try
        {
            mode = serverTransportOptions.ValidateOrThrow();
        }
        catch (DeviceHostConfigurationException ex)
        {
            Console.Error.WriteLine($"[FlowPilot.Server] Fatal: invalid DeviceHost transport configuration: {ex.Message}");
            return 1;
        }

        if (mode == DeviceHostTransportMode.Uds)
        {
            var fullUdsPath = Path.GetFullPath(serverTransportOptions.UdsSocketPath!);
            var udsDir = Path.GetDirectoryName(fullUdsPath);
            if (!string.IsNullOrWhiteSpace(udsDir))
            {
                Directory.CreateDirectory(udsDir);
            }

            // ADR-0003: Safe stale UDS cleanup ONLY after acquiring Server lock and verifying S_IFSOCK.
            UdsSocketCleaner.CleanupStaleSocket(singleInstanceLock, fullUdsPath);
        }

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            DeviceHostServerTransportConfigurator.ConfigureKestrelListener(kestrel, serverTransportOptions);

            var configuredUrls = builder.Configuration["urls"]
                ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
            if (!string.IsNullOrWhiteSpace(configuredUrls))
            {
                foreach (var rawUrl in configuredUrls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) &&
                        System.Net.IPAddress.TryParse(uri.Host, out var ip))
                    {
                        kestrel.Listen(ip, uri.Port);
                    }
                    else if (Uri.TryCreate(rawUrl, UriKind.Absolute, out var localUri) &&
                             string.Equals(localUri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
                    {
                        kestrel.ListenLocalhost(localUri.Port);
                    }
                }
            }
        });
    }

    var connectionString = builder.Configuration.GetConnectionString("FlowPilot")
        ?? builder.Configuration["FlowPilot:Persistence:ConnectionString"];
    if (!string.IsNullOrWhiteSpace(connectionString))
    {
        // ADR-0005: Run embedded versioned SQL migrations ONLY after acquiring Server lock.
        await DatabaseMigrationRunner.MigrateAsync(singleInstanceLock, connectionString);
    }

    var gateState = new RuntimeGateState();
    gateState.MarkStartupReconciled(requiresOperatorConfirmation: false);

    var registeredHostId = deviceHostSection["RegisteredDeviceHostId"] ?? "host-1";
    var defaultInstrumentId = builder.Configuration["FlowPilot:Instruments:DefaultInstrumentId"] ?? "inst-phoenix-1";
    var defaultInstrumentSerial = builder.Configuration["FlowPilot:Instruments:DefaultSerialNumber"] ?? "SIM-PHOENIX-0001";
    var chiantiReplayEnabled = builder.Configuration.GetValue<bool>("FlowPilot:ChiantiReplay:Enabled");
    var useFixedInstrument = chiantiReplayEnabled || (builder.Environment.IsDevelopment() &&
        builder.Configuration.GetValue<bool>("FlowPilot:Instruments:UseFixedTarget"));
    DeviceHostRegistration? preRegisteredHost = !string.IsNullOrWhiteSpace(deviceHostSection["RegisteredDeviceHostId"])
        ? new DeviceHostRegistration(
            DeviceHostId: registeredHostId,
            AllowedClientCertThumbprint: deviceHostSection["AllowedClientCertThumbprint"],
            AllowedClientCertSubject: deviceHostSection["AllowedClientCertSubject"],
            Enabled: true)
        : null;

    builder.Services.AddSingleton(lockOptions);
    builder.Services.AddSingleton(singleInstanceLock);
    builder.Services.AddSingleton(gateState);
    builder.Services.AddSingleton<IDeviceHostGateObserver>(sp => new RuntimeGateDeviceHostObserver(
        gateState,
        defaultInstrumentId,
        sp));

    builder.Services.AddHealthChecks();
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<IAcquisitionEventPublisher, SignalRAcquisitionEventPublisher>();
    builder.Services.AddWorkflowModule();
    builder.Services.AddSamplesModule();
    builder.Services.AddMethodsModule();
    builder.Services.AddMeasurementModule();
    builder.Services.AddInstrumentsModule();
    builder.Services.AddScientificProcessingModule();
    builder.Services.AddScientificDataModule();
    builder.Services.AddReportingModule();
    builder.Services.AddServerDeviceHostAdapter(preRegisteredHost);

    var storageOptions = string.IsNullOrWhiteSpace(connectionString)
        ? null
        : new ManagedStorageOptions
        {
            ConnectionString = connectionString,
            StorageRoot = builder.Configuration["FlowPilot:Storage:RootPath"]
                ?? Path.Combine(AppContext.BaseDirectory, "flowpilot-storage"),
        };
    var developmentStorageOverrideConfigured = builder.Configuration.GetValue<bool>(
        "FlowPilot:Storage:AllowDevelopmentUnverifiedWindowsPublication");
    if (developmentStorageOverrideConfigured && !builder.Environment.IsDevelopment())
    {
        Console.Error.WriteLine(
            "[FlowPilot.Server] Fatal: FlowPilot:Storage:AllowDevelopmentUnverifiedWindowsPublication is restricted to the Development environment.");
        return 1;
    }

    if (chiantiReplayEnabled && (!builder.Environment.IsDevelopment() || storageOptions is null ||
        defaultInstrumentSerial != ChiantiReplayEndpoints.SimulatorSerialNumber))
    {
        Console.Error.WriteLine("[FlowPilot.Server] Fatal: Chianti replay requires Development, PostgreSQL and the registered Chianti simulator.");
        return 1;
    }

    if (storageOptions is not null)
    {
        builder.Services.AddServerIntegration();

        var rescanMs = builder.Configuration.GetValue<int?>("FlowPilot:Measurement:RescanIntervalMs") ?? 2000;
        var pageLimit = builder.Configuration.GetValue<int?>("FlowPilot:Measurement:PageLimit") ?? 50;
        var activePollMs = builder.Configuration.GetValue<int?>("FlowPilot:Measurement:ActivePollDelayMs") ?? 50;

        builder.Services.AddInstrumentsPersistence(new InstrumentsPersistenceOptions
        {
            ConnectionString = storageOptions.ConnectionString,
            DefaultDeviceHostId = registeredHostId,
            DefaultInstrumentId = defaultInstrumentId,
            DefaultInstrumentModel = builder.Configuration["FlowPilot:Instruments:DefaultModel"] ?? "GA",
            DefaultInstrumentSerialNumber = defaultInstrumentSerial,
            UseManagedInstrumentSelection = !useFixedInstrument,
            TransportMode = string.IsNullOrWhiteSpace(rawTransport) ? "uds" : rawTransport,
        });

        builder.Services.AddScientificDataManagedStorage(
            storageOptions,
            allowDevelopmentUnverifiedWindowsPublication: developmentStorageOverrideConfigured);

        builder.Services.AddMeasurementRuntime(
            new MeasurementPersistenceOptions
            {
                ConnectionString = storageOptions.ConnectionString,
                DefaultInstrumentId = defaultInstrumentId,
            },
            new MeasurementAdvancementOptions
            {
                RescanInterval = TimeSpan.FromMilliseconds(Math.Max(50, rescanMs)),
                PageLimit = Math.Clamp(pageLimit, 1, 200),
                ActivePollDelay = TimeSpan.FromMilliseconds(Math.Max(10, activePollMs)),
                EnableBackgroundWorker = builder.Configuration.GetValue<bool?>("FlowPilot:Measurement:EnableBackgroundWorker") ?? true,
            });

        if (chiantiReplayEnabled)
        {
            builder.Services.AddChiantiReplay(storageOptions.ConnectionString, defaultInstrumentId);
        }
    }

    var app = builder.Build();

    if (storageOptions is not null)
    {
        if (developmentStorageOverrideConfigured && OperatingSystem.IsWindows())
        {
            app.Logger.LogWarning(
                "Development-only Windows storage publication override is active. Database staging remains durable, but strong filesystem directory-metadata durability is not verified.");
        }

        var durablePublisher = app.Services.GetRequiredService<IDurableFilePublisher>();
        await durablePublisher.EnsureDirectoryDurableAsync(storageOptions.StorageRoot);

        if (app.Services.GetService<IWorkstationInstrumentService>() is { } workstation)
        {
            await workstation.InitializeAsync(CancellationToken.None);
        }
        else
        {
            var runtimeService = app.Services.GetRequiredService<IInstrumentRuntimeService>();
            var seededRuntime = await runtimeService.EnsureDefaultInstrumentSeededAsync(openGateImmediately: false);
            if (!seededRuntime.CanAcceptNewWork)
            {
                app.Services.GetRequiredService<IDeviceHostGateway>().MarkReconciliationRequired(
                    "Server startup requires DeviceHost reconciliation before new scans.");
            }
        }
    }

    app.MapHealthChecks("/health/live");
    app.MapGet("/health/gate", (RuntimeGateState state) => Results.Ok(state.GetSnapshot()));
    app.MapDeviceHostGrpcBridge();
    app.MapAcquisitionApi();
    if (storageOptions is not null)
    {
        app.MapInstrumentApi();
    }
    if (chiantiReplayEnabled)
    {
        app.MapChiantiReplay();
    }
    app.MapHub<AcquisitionHub>("/hubs/acquisitions");

    await app.RunAsync();
    return 0;
}

public partial class Program;

internal sealed class RuntimeGateDeviceHostObserver(
    RuntimeGateState gateState,
    string defaultInstrumentId,
    IServiceProvider serviceProvider) : IDeviceHostGateObserver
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
