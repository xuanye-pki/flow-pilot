using FlowPilot.DeviceHost.Grpc;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.LocalAdmin;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Local UDS query/stop CLI mode: strictly talks ONLY to the single running managed DeviceHost via local UDS.
// Never acquires Host lock, never opens SQLite, never connects to instrument directly.
if (args.Length > 0 && string.Equals(args[0], "cli", StringComparison.OrdinalIgnoreCase))
{
    return await LocalAdminCliRunner.RunAsync(args[1..], Console.Out, Console.Error);
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

var deviceHostSection = builder.Configuration.GetSection("FlowPilot:DeviceHost");

var journalPath = deviceHostSection["JournalPath"]
    ?? Environment.GetEnvironmentVariable("FLOWPILOT_DEVICEHOST_JOURNAL_PATH")
    ?? Path.Combine(AppContext.BaseDirectory, "data", "devicehost-journal.db");

var lockDirectory = builder.Configuration["FlowPilot:Runtime:LockDirectory"]
    ?? Environment.GetEnvironmentVariable("FLOWPILOT_LOCK_DIR");

var lockOptions = new SingleInstanceLockOptions
{
    // ADR-0003: DeviceHost lock identity is bound to canonical local Journal path,
    // independent of UDS/TCP transport configuration.
    LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(journalPath),
    LockDirectory = lockDirectory,
};

ISingleInstanceLock singleInstanceLock;
try
{
    // ADR-0003: Acquire machine-wide exclusive lock BEFORE validating transport, touching SQLite, or connecting to Server.
    // DeviceHost must NEVER unlink Server's UDS socket file.
    singleInstanceLock = SingleInstanceLockFactory.Acquire(lockOptions);
}
catch (Exception ex) when (ex is SingleInstanceLockException or PlatformNotSupportedException or InvalidOperationException)
{
    Console.Error.WriteLine($"[FlowPilot.DeviceHost] Fatal: unable to acquire single-instance lock '{lockOptions.LockName}': {ex.Message}");
    return 1;
}

using (singleInstanceLock)
{
    var rawTransport = deviceHostSection["Transport"];
    if (!string.IsNullOrWhiteSpace(rawTransport) &&
        !string.Equals(rawTransport, "uds", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(rawTransport, "tcp", StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine($"[FlowPilot.DeviceHost] Fatal: unsupported transport '{rawTransport}'. Expected 'uds' or 'tcp'.");
        return 1;
    }

    var deviceHostEnabled = deviceHostSection.GetValue<bool?>("Enabled") == true;
    DeviceHostClientTransportOptions? clientTransportOptions = null;
    if (deviceHostEnabled)
    {
        clientTransportOptions = new DeviceHostClientTransportOptions();
        deviceHostSection.Bind(clientTransportOptions);
        try
        {
            clientTransportOptions.ValidateOrThrow();
        }
        catch (DeviceHostConfigurationException ex)
        {
            Console.Error.WriteLine($"[FlowPilot.DeviceHost] Fatal: invalid transport configuration: {ex.Message}");
            return 1;
        }
    }

    var gateState = new RuntimeGateState();
    gateState.MarkStartupReconciled(requiresOperatorConfirmation: false);

    builder.Services.AddSingleton(lockOptions);
    builder.Services.AddSingleton(singleInstanceLock);
    builder.Services.AddSingleton(gateState);

    var shutdownBudgetMs = deviceHostSection.GetValue<int?>("GracefulShutdownBudgetMs") ?? 10_000;
    var shutdownBudget = TimeSpan.FromMilliseconds(Math.Max(500, shutdownBudgetMs));
    builder.Services.Configure<HostOptions>(opt => opt.ShutdownTimeout = shutdownBudget);

    using var host = builder.Build();
    var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FlowPilot.DeviceHost");

    PhoenixResidentSession? phoenixSession = null;
    DeviceHostDualStreamClient? grpcClient = null;
    LocalAdminUdsServer? localAdminServer = null;

    var instrumentPort = builder.Configuration.GetValue<int?>("FlowPilot:Instrument:Port");
    var fixedTarget = builder.Environment.IsDevelopment() &&
        builder.Configuration.GetValue<bool>("FlowPilot:Instrument:UseFixedTarget");
    if (clientTransportOptions is not null || (fixedTarget && instrumentPort is > 0))
    {
        var phoenixOptions = new PhoenixConnectionOptions
        {
            Host = builder.Configuration["FlowPilot:Instrument:Host"] ?? "127.0.0.1",
            Port = instrumentPort.GetValueOrDefault(),
            AwaitSelectedInstrument = !fixedTarget || instrumentPort is not > 0,
            ExpectedSerialNumber = builder.Configuration["FlowPilot:Instrument:ExpectedSerialNumber"],
            ExpectedModel = builder.Configuration["FlowPilot:Instrument:ExpectedModel"],
            // Simulator-only command; gated to Development so it can never be sent to a production instrument.
            SendSimulatorScanSampleName = builder.Environment.IsDevelopment() &&
                builder.Configuration.GetValue<bool>("FlowPilot:Instrument:SendSimulatorScanSampleName"),
            IdleObservationInterval = TimeSpan.FromMilliseconds(
                builder.Configuration.GetValue<int?>("FlowPilot:Instrument:IdleObservationIntervalMs") ?? 5000),
            TelemetryObservationInterval = TimeSpan.FromMilliseconds(
                Math.Max(200, builder.Configuration.GetValue<int?>("FlowPilot:Instrument:TelemetryObservationIntervalMs") ?? 1000)),
            FastReconnectWindow = TimeSpan.FromMilliseconds(
                builder.Configuration.GetValue<int?>("FlowPilot:Instrument:FastReconnectWindowMs") ?? 5000),
            OfflineRetryInterval = TimeSpan.FromMilliseconds(
                builder.Configuration.GetValue<int?>("FlowPilot:Instrument:OfflineRetryIntervalMs") ?? 10000),
            GracefulShutdownBudget = shutdownBudget,
        };
        deviceHostSection.GetSection("Capacity").Bind(phoenixOptions.Capacity);
        if (deviceHostSection.GetValue<int?>("Capacity:InFlightSpaceCheckIntervalMs") is { } inFlightCheckIntervalMs)
        {
            phoenixOptions.Capacity.InFlightSpaceCheckInterval = TimeSpan.FromMilliseconds(inFlightCheckIntervalMs);
        }

        phoenixSession = await PhoenixResidentSession.StartStrictAsync(
            singleInstanceLock,
            journalPath,
            phoenixOptions,
            runtimeGateState: gateState);

        var adminSocketPath = deviceHostSection["LocalAdminUdsPath"]
            ?? LocalAdminCliRunner.ResolveDefaultSocketPath(journalPath);
        localAdminServer = LocalAdminUdsServer.Start(singleInstanceLock, adminSocketPath, phoenixSession);

        if (clientTransportOptions is not null)
        {
            grpcClient = new DeviceHostDualStreamClient(clientTransportOptions, phoenixSession);
        }
    }

    var reconnectInitialMs = deviceHostSection.GetValue<int?>("ReconnectInitialBackoffMs") ?? 250;
    var reconnectMaxMs = deviceHostSection.GetValue<int?>("ReconnectMaxBackoffMs") ?? 5_000;
    var reconnectOptions = new DeviceHostReconnectOptions
    {
        InitialBackoff = TimeSpan.FromMilliseconds(Math.Max(20, reconnectInitialMs)),
        MaxBackoff = TimeSpan.FromMilliseconds(Math.Max(Math.Max(20, reconnectInitialMs), reconnectMaxMs)),
    };

    logger.LogInformation(
        "FlowPilot.DeviceHost started (lock={LockName}, transport={Transport}).",
        singleInstanceLock.LockName,
        deviceHostSection["Transport"] ?? "uds");

    var exitCode = 0;
    var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
    Task? reconnectLoopTask = null;

    if (grpcClient is not null)
    {
        reconnectLoopTask = Task.Run(async () =>
        {
            try
            {
                await grpcClient.RunReconnectLoopAsync(
                    reconnectOptions,
                    onConnected: res => logger.LogInformation(
                        "FlowPilot.DeviceHost connected to Server (accessGeneration={AccessGeneration}).",
                        res.BoundAccessGeneration),
                    cancellationToken: lifetime.ApplicationStopping);
            }
            catch (DeviceHostPermanentRejectionException ex)
            {
                logger.LogError(
                    ex,
                    "FlowPilot.DeviceHost permanently rejected by Server ({RejectCode}): {Reason}",
                    ex.RejectCode,
                    ex.Message);
                exitCode = 1;
                lifetime.StopApplication();
            }
            catch (DeviceHostConfigurationException ex)
            {
                logger.LogError(ex, "FlowPilot.DeviceHost fatal transport configuration error: {Reason}", ex.Message);
                exitCode = 1;
                lifetime.StopApplication();
            }
        });
    }

    try
    {
        await host.RunAsync();
        if (reconnectLoopTask is not null)
        {
            await reconnectLoopTask;
        }
    }
    finally
    {
        if (localAdminServer is not null)
        {
            await localAdminServer.DisposeAsync();
        }

        if (phoenixSession is not null)
        {
            await phoenixSession.GracefulShutdownAsync(shutdownBudget);
        }

        if (grpcClient is not null)
        {
            await grpcClient.DisposeAsync();
        }

        if (phoenixSession is not null)
        {
            await phoenixSession.DisposeAsync();
        }
    }

    return exitCode;
}
