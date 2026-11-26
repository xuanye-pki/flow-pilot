using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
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

    var registeredHostId = deviceHostSection["RegisteredDeviceHostId"];
    DeviceHostRegistration? preRegisteredHost = !string.IsNullOrWhiteSpace(registeredHostId)
        ? new DeviceHostRegistration(
            DeviceHostId: registeredHostId,
            AllowedClientCertThumbprint: deviceHostSection["AllowedClientCertThumbprint"],
            AllowedClientCertSubject: deviceHostSection["AllowedClientCertSubject"],
            Enabled: true)
        : null;

    builder.Services.AddSingleton(lockOptions);
    builder.Services.AddSingleton(singleInstanceLock);
    builder.Services.AddSingleton(gateState);
    builder.Services.AddSingleton<IDeviceHostGateObserver>(new RuntimeGateDeviceHostObserver(gateState));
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
    builder.Services.AddServerDeviceHostAdapter(preRegisteredHost);
    builder.Services.AddServerIntegration();

    var app = builder.Build();
    app.MapHealthChecks("/health/live");
    app.MapGet("/health/gate", (RuntimeGateState state) => Results.Ok(state.GetSnapshot()));
    app.MapDeviceHostGrpcBridge();

    await app.RunAsync();
    return 0;
}

public partial class Program;

internal sealed class RuntimeGateDeviceHostObserver(RuntimeGateState gateState) : IDeviceHostGateObserver
{
    public void OnCommunicationDisconnected(string reason) => gateState.TripCommunicationGate(reason);

    public void OnCommunicationReconnected(string deviceHostId, bool hasUnreconciledState)
    {
        gateState.NotifyCommunicationRecovered();
    }
}
