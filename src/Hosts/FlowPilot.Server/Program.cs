using FlowPilot.DeviceHost.Protocol;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Samples;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Server;
using FlowPilot.Server.DeviceHostAdapter;
using FlowPilot.Server.Endpoints;
using FlowPilot.Server.Hubs;
using FlowPilot.Server.Integration;
using FlowPilot.Server.Persistence;

var exportOpenApiIndex = Array.IndexOf(args, "--export-openapi");
if (exportOpenApiIndex >= 0)
{
    if (exportOpenApiIndex + 1 >= args.Length || string.IsNullOrWhiteSpace(args[exportOpenApiIndex + 1]))
    {
        Console.Error.WriteLine("[FlowPilot.Server] Fatal: --export-openapi requires an output file path.");
        return 1;
    }

    var outputPath = Path.GetFullPath(args[exportOpenApiIndex + 1]);
    var directory = Path.GetDirectoryName(outputPath);
    if (!string.IsNullOrWhiteSpace(directory))
    {
        Directory.CreateDirectory(directory);
    }

    var json = await OpenApiSetup.GenerateOpenApiJsonAsync();
    await File.WriteAllTextAsync(outputPath, json, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    return 0;
}

var builder = WebApplication.CreateBuilder(args);

var methodExamples = builder.Configuration["FlowPilot:Methods:ExampleData"] ?? "Off";
if (methodExamples is not ("Off" or "Folders" or "FoldersAndMethods") ||
    methodExamples != "Off" && !builder.Environment.IsDevelopment())
{
    Console.Error.WriteLine("[FlowPilot.Server] Fatal: FlowPilot:Methods:ExampleData must be Off, Folders or FoldersAndMethods; seeding requires Development.");
    return 1;
}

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
    if (!DeviceHostStartup.TryConfigureListener(builder, deviceHostSection, rawTransport, singleInstanceLock))
    {
        return 1;
    }

    var connectionString = builder.Configuration.GetConnectionString("FlowPilot")
        ?? builder.Configuration["FlowPilot:Persistence:ConnectionString"];
    if (!string.IsNullOrWhiteSpace(connectionString))
    {
        // ADR-0005: Run embedded versioned SQL migrations ONLY after acquiring Server lock.
        await DatabaseMigrationRunner.MigrateAsync(singleInstanceLock, connectionString);
        try
        {
            await WorkflowModule.VerifyWorkflowStorageAsync(connectionString);
        }
        catch (WorkflowCompatibilityException ex)
        {
            Console.Error.WriteLine($"[FlowPilot.Server] Fatal: {ex.Code}: {ex.Message}");
            return 1;
        }
    }

    var gateState = new RuntimeGateState();
    gateState.MarkStartupReconciled(requiresOperatorConfirmation: false);

    var registeredHostId = deviceHostSection["RegisteredDeviceHostId"] ?? "host-1";
    var defaultInstrumentId = builder.Configuration["FlowPilot:Instruments:DefaultInstrumentId"] ?? "inst-phoenix-1";
    var defaultInstrumentSerial = builder.Configuration["FlowPilot:Instruments:DefaultSerialNumber"] ?? "SIM-PHOENIX-0001";
    var useFixedInstrument = builder.Environment.IsDevelopment() &&
        builder.Configuration.GetValue<bool>("FlowPilot:Instruments:UseFixedTarget");
    DeviceHostRegistration? preRegisteredHost = !string.IsNullOrWhiteSpace(deviceHostSection["RegisteredDeviceHostId"])
        ? new DeviceHostRegistration(
            DeviceHostId: registeredHostId,
            AllowedClientCertThumbprint: deviceHostSection["AllowedClientCertThumbprint"],
            AllowedClientCertSubject: deviceHostSection["AllowedClientCertSubject"],
            Enabled: true)
        : null;

    builder.Services.AddSingleton(gateState);
    builder.Services.AddSingleton<IDeviceHostGateObserver>(sp => new RuntimeGateDeviceHostObserver(
        gateState,
        defaultInstrumentId,
        sp));

    builder.Services.AddHealthChecks();
    builder.Services.AddFlowPilotOpenApi();
    builder.Services.AddSignalR();
    builder.Services.AddSingleton<IAcquisitionEventPublisher, SignalRAcquisitionEventPublisher>();
    builder.Services.AddMeasurementModule();
    builder.Services.AddMethodsModule();
    builder.Services.AddScientificDataModule();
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
        builder.Services.AddSingleton<IWorkflowDependencyLookup, WorkflowDependencyLookupAdapter>();
        builder.Services.AddSingleton<IWorkflowFormulaValidator, WorkflowFormulaAdapter>();
        builder.Services.AddWorkflowDefinitions(storageOptions.ConnectionString);
        builder.Services.AddMethodsPersistence(storageOptions.ConnectionString);
        builder.Services.AddSingleton<IMethodRevisionLookupPort, MethodRevisionLookupPortAdapter>();
        builder.Services.AddSamplesPersistence(storageOptions.ConnectionString);
        builder.Services.AddSingleton<IWorkflowSampleInputStore, WorkflowSampleInputStoreAdapter>();
        builder.Services.AddSingleton<WorkflowScanCoordinator>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkflowScanCoordinator>());
        builder.Services.AddScientificCalculations(storageOptions.ConnectionString);
        builder.Services.AddCalculationArtifactStorage(storageOptions.ConnectionString);
        builder.Services.AddSingleton<ICalculationSpectrumSource, ManagedCalculationSpectrumSource>();
        builder.Services.AddSingleton<ICalculationArtifactStore, ManagedCalculationArtifactStore>();
        builder.Services.AddHostedService<ScientificCalculationRecovery>();
        builder.Services.AddHostedService<WorkflowResultCoordinator>();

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
    }

    var app = builder.Build();

    if (methodExamples != "Off")
    {
        if (storageOptions is null)
        {
            app.Logger.LogError("Method examples require a configured PostgreSQL database.");
            return 1;
        }
        var methods = app.Services.GetRequiredService<IWavelengthScanMethods>();
        if (!await MethodLibraryExamples.SeedAsync(storageOptions.ConnectionString, methods, methodExamples == "FoldersAndMethods"))
            app.Logger.LogWarning("Method examples were not added because the Examples folder already exists.");
    }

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
    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
    }
    app.MapDeviceHostGrpcBridge();
    app.MapAcquisitionApi();
    if (storageOptions is not null)
    {
        app.MapInstrumentApi();
        app.MapWorkflowApi();
        app.MapMethodApi();
        app.MapSamplesApi();
        app.MapWorkflowRunApi();
        app.MapScientificCalculationApi();
    }
    app.MapHub<AcquisitionHub>("/hubs/acquisitions");

    await app.RunAsync();
    return 0;
}

public partial class Program;
