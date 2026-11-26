using FlowPilot.DeviceHost.Grpc;
using FlowPilot.DeviceHost.Instrument;
using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

var deviceHostSection = builder.Configuration.GetSection("FlowPilot:DeviceHost");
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

var journalPath = deviceHostSection["JournalPath"]
    ?? Environment.GetEnvironmentVariable("FLOWPILOT_DEVICEHOST_JOURNAL_PATH")
    ?? Path.Combine(AppContext.BaseDirectory, "data", "devicehost-journal.db");

var lockDirectory = builder.Configuration["FlowPilot:Runtime:LockDirectory"]
    ?? Environment.GetEnvironmentVariable("FLOWPILOT_LOCK_DIR");
var watchdogIntervalMs = builder.Configuration.GetValue<int?>("FlowPilot:Runtime:WatchdogIntervalMs") ?? 1000;

var lockOptions = new SingleInstanceLockOptions
{
    // ADR-0003: DeviceHost lock identity is bound to canonical local Journal path,
    // independent of UDS/TCP transport configuration.
    LockName = SingleInstanceLockIdentity.ComputeDeviceHostLockName(journalPath),
    LockDirectory = lockDirectory,
    WatchdogInterval = TimeSpan.FromMilliseconds(Math.Max(20, watchdogIntervalMs)),
};

ISingleInstanceLock singleInstanceLock;
try
{
    // ADR-0003: Acquire machine-wide exclusive lock BEFORE touching SQLite or connecting to Server.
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
    var gateState = new RuntimeGateState();
    gateState.MarkStartupReconciled(requiresOperatorConfirmation: singleInstanceLock.RecoveredFromAbandonedLock);

    builder.Services.AddSingleton(lockOptions);
    builder.Services.AddSingleton(singleInstanceLock);
    builder.Services.AddSingleton(gateState);
    builder.Services.AddHostedService<SingleInstanceLockWatchdog>();

    using var host = builder.Build();
    var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FlowPilot.DeviceHost");

    PhoenixResidentSession? phoenixSession = null;
    DeviceHostDualStreamClient? grpcClient = null;

    var instrumentPort = builder.Configuration.GetValue<int?>("FlowPilot:Instrument:Port");
    if (instrumentPort is > 0)
    {
        var phoenixOptions = new PhoenixConnectionOptions
        {
            Host = builder.Configuration["FlowPilot:Instrument:Host"] ?? "127.0.0.1",
            Port = instrumentPort.Value,
            ExpectedSerialNumber = builder.Configuration["FlowPilot:Instrument:ExpectedSerialNumber"],
            ExpectedModel = builder.Configuration["FlowPilot:Instrument:ExpectedModel"],
        };

        phoenixSession = await PhoenixResidentSession.StartStrictAsync(
            singleInstanceLock,
            journalPath,
            phoenixOptions);

        if (clientTransportOptions is not null)
        {
            grpcClient = new DeviceHostDualStreamClient(clientTransportOptions, phoenixSession);
            var connectResult = await grpcClient.ConnectAsync();
            if (!connectResult.ControlAccepted || !connectResult.SpectrumAccepted)
            {
                logger.LogError(
                    "FlowPilot.DeviceHost rejected by Server (control={ControlCode}:{ControlReason}, spectrum={SpectrumCode}:{SpectrumReason}).",
                    connectResult.ControlRejectCode,
                    connectResult.ControlRejectReason,
                    connectResult.SpectrumRejectCode,
                    connectResult.SpectrumRejectReason);
                await grpcClient.DisposeAsync();
                await phoenixSession.DisposeAsync();
                return 1;
            }
        }
    }

    logger.LogInformation(
        "FlowPilot.DeviceHost started (lock={LockName}, transport={Transport}).",
        singleInstanceLock.LockName,
        deviceHostSection["Transport"] ?? "uds");

    try
    {
        await host.RunAsync();
    }
    finally
    {
        if (grpcClient is not null)
        {
            await grpcClient.DisposeAsync();
        }

        if (phoenixSession is not null)
        {
            await phoenixSession.DisposeAsync();
        }
    }

    return 0;
}
