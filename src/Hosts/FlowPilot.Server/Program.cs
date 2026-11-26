using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Reporting;
using FlowPilot.Modules.Samples;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.Workflow;
using FlowPilot.Server.DeviceHostAdapter;
using FlowPilot.Server.Integration;
using FlowPilot.Server.Persistence;

var builder = WebApplication.CreateBuilder(args);

var lockDirectory = builder.Configuration["FlowPilot:Runtime:LockDirectory"]
    ?? Environment.GetEnvironmentVariable("FLOWPILOT_LOCK_DIR");
var watchdogIntervalMs = builder.Configuration.GetValue<int?>("FlowPilot:Runtime:WatchdogIntervalMs") ?? 1000;
var lockOptions = new SingleInstanceLockOptions
{
    LockName = SingleInstanceLockIdentity.ServerLockName,
    LockDirectory = lockDirectory,
    WatchdogInterval = TimeSpan.FromMilliseconds(Math.Max(20, watchdogIntervalMs)),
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
    var transport = builder.Configuration["FlowPilot:DeviceHost:Transport"] ?? "uds";
    var udsSocketPath = builder.Configuration["FlowPilot:DeviceHost:UdsSocketPath"];
    if (string.Equals(transport, "uds", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(udsSocketPath))
    {
        var fullUdsPath = Path.GetFullPath(udsSocketPath);
        var udsDir = Path.GetDirectoryName(fullUdsPath);
        if (!string.IsNullOrWhiteSpace(udsDir))
        {
            Directory.CreateDirectory(udsDir);
        }

        // ADR-0003: Safe stale UDS cleanup ONLY after acquiring Server lock and verifying S_IFSOCK.
        UdsSocketCleaner.CleanupStaleSocket(singleInstanceLock, fullUdsPath);

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.ListenUnixSocket(fullUdsPath);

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

    builder.Services.AddSingleton(lockOptions);
    builder.Services.AddSingleton(singleInstanceLock);
    builder.Services.AddSingleton(gateState);
    builder.Services.AddHostedService<SingleInstanceLockWatchdog>();

    builder.Services.AddHealthChecks();
    builder.Services.AddWorkflowModule();
    builder.Services.AddSamplesModule();
    builder.Services.AddMethodsModule();
    builder.Services.AddMeasurementModule();
    builder.Services.AddInstrumentsModule();
    builder.Services.AddScientificProcessingModule();
    builder.Services.AddScientificDataModule();
    builder.Services.AddReportingModule();
    builder.Services.AddServerDeviceHostAdapter();
    builder.Services.AddServerIntegration();

    var app = builder.Build();
    app.MapHealthChecks("/health/live");
    app.MapGet("/health/gate", (RuntimeGateState state) => Results.Ok(state.GetSnapshot()));

    await app.RunAsync();
    return 0;
}

public partial class Program;
