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
    gateState.MarkStartupReconciled(requiresOperatorConfirmation: singleInstanceLock.RecoveredFromAbandonedLock);

    var registeredHostId = deviceHostSection["RegisteredDeviceHostId"] ?? "host-1";
    var defaultInstrumentId = builder.Configuration["FlowPilot:Instruments:DefaultInstrumentId"] ?? "inst-phoenix-1";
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
            DefaultInstrumentSerialNumber = builder.Configuration["FlowPilot:Instruments:DefaultSerialNumber"] ?? "SIM-PHOENIX-0001",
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

        var runtimeService = app.Services.GetRequiredService<IInstrumentRuntimeService>();
        var seededRuntime = await runtimeService.EnsureDefaultInstrumentSeededAsync(openGateImmediately: false);
        if (seededRuntime.RequiresOperatorConfirmation)
        {
            gateState.MarkStartupReconciled(requiresOperatorConfirmation: true);
            app.Services.GetRequiredService<IDeviceHostGateway>().MarkReconciliationRequired(
                "Server restarted over existing state; reconciliation and operator confirmation required.");
        }
    }

    app.MapHealthChecks("/health/live");
    app.MapGet("/health/gate", (RuntimeGateState state) => Results.Ok(state.GetSnapshot()));
    app.MapDeviceHostGrpcBridge();
    app.MapAcquisitionApi();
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
        gateState.TripCommunicationGate(reason);
        EnqueueNotification(() => runtimeAlreadySynced
            ? PublishStatusBroadcastAsync(InstrumentGateStates.BlockedCommunication, reason)
            : SyncDatabaseGateAsync(
                InstrumentGateStates.BlockedCommunication,
                reason,
                requiresOperatorConfirmation: true,
                hostGen: null,
                connGen: null));
    }

    public void OnCommunicationReconnected(string deviceHostId, bool hasUnreconciledState)
    {
        gateState.NotifyCommunicationRecovered();
        EnqueueNotification(() => HandleReconnectedAsync(hasUnreconciledState));
    }

    public void OnHostStatusChanged(DeviceHostSessionSnapshot snapshot)
    {
        EnqueueNotification(() => PublishHostStatusChangedAsync(snapshot));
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
            if (runtimeService is not null)
            {
                var runtime = await runtimeService.GetRuntimeAsync(defaultInstrumentId).ConfigureAwait(false);
                if (runtime is not null)
                {
                    gateStateName = runtime.GateState;
                }
            }

            var reason = snapshot.BlockingReasons is { Count: > 0 }
                ? snapshot.BlockingReasons[0].Summary
                : snapshot.LastGateReason;

            await publisher.PublishSystemStatusChangedAsync(defaultInstrumentId, gateStateName, reason).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort non-authoritative SignalR broadcast.
        }
    }

    private async Task HandleReconnectedAsync(bool hasUnreconciledState)
    {
        var runtimeService = serviceProvider.GetService<IInstrumentRuntimeService>();
        var gateway = serviceProvider.GetService<IDeviceHostGateway>();
        var session = gateway?.GetSessionSnapshot();

        InstrumentRuntimeSnapshot? currentRuntime = null;
        if (runtimeService is not null)
        {
            try
            {
                currentRuntime = await runtimeService.GetRuntimeAsync(defaultInstrumentId).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort read from background transport callback.
            }
        }

        var needsReconciliation =
            hasUnreconciledState ||
            gateState.RequiresOperatorConfirmation ||
            (session?.RequiresReconciliation ?? false) ||
            (session?.RequiresOperatorConfirmation ?? false) ||
            (currentRuntime?.RequiresOperatorConfirmation ?? false) ||
            currentRuntime?.ActiveOperationId is not null;

        if (needsReconciliation)
        {
            await SyncDatabaseGateAsync(
                InstrumentGateStates.BlockedReconciling,
                "DeviceHost connected; reconciling pending operations and spool backlog.",
                requiresOperatorConfirmation: true,
                hostGen: session?.HostGeneration,
                connGen: session?.ConnectionGeneration).ConfigureAwait(false);

            var signalDispatcher = serviceProvider.GetService<ISignalDispatcher>();
            if (signalDispatcher is not null)
            {
                try
                {
                    await signalDispatcher.SignalWorkAvailableAsync("devicehost-reconnected").ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort wakeup; PeriodicTimer also reconciles.
                }
            }
        }
        else
        {
            await SyncDatabaseGateAsync(
                InstrumentGateStates.Open,
                null,
                requiresOperatorConfirmation: false,
                hostGen: session?.HostGeneration,
                connGen: session?.ConnectionGeneration).ConfigureAwait(false);
        }
    }

    private async Task SyncDatabaseGateAsync(
        string gateStateName,
        string? reason,
        bool requiresOperatorConfirmation,
        long? hostGen,
        long? connGen)
    {
        var runtimeService = serviceProvider.GetService<IInstrumentRuntimeService>();
        if (runtimeService is null)
        {
            return;
        }

        try
        {
            await runtimeService.UpdateGateStateAsync(
                defaultInstrumentId,
                gateStateName,
                reason,
                requiresOperatorConfirmation,
                hostGen,
                connGen).ConfigureAwait(false);

            await PublishStatusBroadcastAsync(gateStateName, reason).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort sync from background transport callback.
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
