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

var journalPath = builder.Configuration["FlowPilot:DeviceHost:JournalPath"]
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
    logger.LogInformation(
        "FlowPilot.DeviceHost started (lock={LockName}, transport={Transport}).",
        singleInstanceLock.LockName,
        builder.Configuration["FlowPilot:DeviceHost:Transport"] ?? "uds");

    await host.RunAsync();
    return 0;
}
