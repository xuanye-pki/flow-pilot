using System.Net;
using Dapper;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Server;
using FlowPilot.Server.DeviceHostAdapter;
using FlowPilot.Server.Endpoints;
using FlowPilot.Server.Integration;
using FlowPilot.Server.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowPilot.Modules.Measurement.Contracts;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodAcquisitionEndToEndTests
{
    private const string SpectralPreviewDatabaseVariable = "FLOWPILOT_TEST_POSTGRES_SPECTRAL_PREVIEW";

    private sealed class DisposableSpectralPreviewDatabaseFactAttribute : FactAttribute
    {
        public DisposableSpectralPreviewDatabaseFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("FLOWPILOT_POSTGRES_ACCEPTANCE") != "1" ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SpectralPreviewDatabaseVariable)))
                Skip = "The explicitly enabled, disposable PostgreSQL spectral preview database is required.";
        }
    }

    [DisposableSpectralPreviewDatabaseFact]
    public async Task SpectralFilterPreviewRepeatsFromTheSavedDraftAndSealedSpectrumAfterServerRestart()
    {
        var connectionString = Environment.GetEnvironmentVariable(SpectralPreviewDatabaseVariable)!;
        var (app, client, artifact, acquisitionId, storageRoot) = await StartSeededPreviewServerAsync(connectionString);
        await using var countConnection = new NpgsqlConnection(connectionString);
        var formalBefore = await countConnection.ExecuteScalarAsync<int>("SELECT count(*) FROM scientific_processing.calculation_executions;");

        var stepA = Guid.NewGuid();
        var stepB = Guid.NewGuid();
        var stepC = Guid.NewGuid();
        var steps = new[]
        {
            Step(stepA, "Smooth", [], new() { ["smoothType"] = "Triangular", ["width"] = "5",
                ["overRange"] = "true", ["start"] = "500", ["end"] = "520" }),
            Step(stepB, "Derivative", [stepA], new() { ["width"] = "5", ["order"] = "1" }),
            Step(stepC, "Normalize", [stepB], new() { ["value"] = "0.5", ["zeroPoint"] = "Autozero" }),
        };
        var config = JsonSerializer.SerializeToNode(MethodTestBody.Scan(), JsonOptions)!.AsObject();
        config["processing"] = JsonSerializer.SerializeToNode(new { preProcessChain = steps, postProcessChain = Array.Empty<object>() }, JsonOptions);

        using var created = await client.PostAsJsonAsync("/api/methods", new
        {
            requestId = Guid.NewGuid(), name = "Filter Preview saved config", configuration = config,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var detail = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = detail["methodId"]!.GetValue<Guid>();
        var version = detail["processingRevision"]!.GetValue<string>();
        var previewPath = "/api/methods/processing-preview";
        using var preview = await client.PostAsJsonAsync(previewPath, new { acquisitionId = acquisitionId, steps });
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var originalPreview = (await preview.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(originalPreview["issue"]);
        Assert.Equal(artifact.ArtifactId, originalPreview["artifactId"]!.GetValue<Guid>());
        Assert.Equal("nm", originalPreview["xUnit"]!.GetValue<string>());
        Assert.Equal("A", originalPreview["yUnit"]!.GetValue<string>());
        Assert.False(originalPreview["rawOverlayCompatible"]!.GetValue<bool>());
        Assert.Equal(artifact.PointCount, originalPreview["output"]!.AsArray().Count);
        Assert.Equal(originalPreview["raw"]!.AsArray().Select(point => point!["x"]!.GetValue<double>()),
            originalPreview["output"]!.AsArray().Select(point => point!["x"]!.GetValue<double>()));

        using var prefix = await client.PostAsJsonAsync(previewPath, new { acquisitionId = acquisitionId, steps, throughStepId = stepA });
        var first = (await prefix.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(first["rawOverlayCompatible"]!.GetValue<bool>());
        Assert.False(JsonNode.DeepEquals(first["output"], originalPreview["output"]));

        using var unknownSource = await client.PostAsJsonAsync(previewPath, new { acquisitionId = Guid.NewGuid(), steps });
        Assert.Equal(HttpStatusCode.NotFound, unknownSource.StatusCode);
        using var unsupported = await client.PostAsJsonAsync(previewPath, new
        {
            acquisitionId = acquisitionId, steps = steps.Append(Step(Guid.NewGuid(), "Equation", [stepC], [])),
        });
        var blocked = (await unsupported.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("PreviewUnsupportedOperator", blocked["issue"]!["code"]!.GetValue<string>());
        Assert.Null(blocked["output"]);

        // The real HTTP path checks persisted coverage/count before invoking spectrum decoding.
        await countConnection.ExecuteAsync("""
            UPDATE measurement.acquisitions SET received_point_count = 20001, expected_point_count = 20001
            WHERE acquisition_id = @AcquisitionId;
            """, new { AcquisitionId = acquisitionId });
        using var oversized = await client.PostAsJsonAsync(previewPath, new { acquisitionId, steps });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, oversized.StatusCode);
        await countConnection.ExecuteAsync("""
            UPDATE measurement.acquisitions SET received_point_count = @Count, expected_point_count = @Count
            WHERE acquisition_id = @AcquisitionId;
            """, new { Count = artifact.PointCount, AcquisitionId = acquisitionId });

        var rawPath = $"/api/acquisitions/{acquisitionId:D}/sp";
        var rawBefore = await client.GetByteArrayAsync(rawPath);
        await app.StopAsync();
        await app.DisposeAsync();
        var (restarted, newClient) = await StartPreviewServerAsync(connectionString, storageRoot);
        Assert.NotSame(restarted, app);

        var history = await newClient.GetFromJsonAsync<JsonObject>($"/api/methods/{methodId:D}/processing-revisions/{version}");
        var reopenedSteps = history!["configuration"]!["preProcessChain"];
        Assert.True(JsonNode.DeepEquals(config["processing"]!["preProcessChain"], reopenedSteps));
        using var rerun = await newClient.PostAsJsonAsync(previewPath, new { acquisitionId = acquisitionId, steps = reopenedSteps });
        Assert.Equal(HttpStatusCode.OK, rerun.StatusCode);
        Assert.True(JsonNode.DeepEquals(originalPreview, await rerun.Content.ReadFromJsonAsync<JsonObject>()));
        Assert.Equal(rawBefore, await newClient.GetByteArrayAsync(rawPath));
        Assert.Equal(formalBefore, await countConnection.ExecuteScalarAsync<int>("SELECT count(*) FROM scientific_processing.calculation_executions;"));
    }

    private async Task<(WebApplication App, HttpClient Client, ArtifactRecord Artifact, Guid AcquisitionId, string StorageRoot)>
        StartSeededPreviewServerAsync(string connectionString)
    {
        var storageRoot = Path.Combine(_tempDir, "preview-storage");
        Directory.CreateDirectory(storageRoot);
        // Defense in depth: never invoke the older destructive reset helper from this test.
        Assert.Equal("1", Environment.GetEnvironmentVariable("FLOWPILOT_POSTGRES_ACCEPTANCE"));
        Assert.Equal(Environment.GetEnvironmentVariable(SpectralPreviewDatabaseVariable), connectionString);
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Equal("127.0.0.1", settings.Host);
        Assert.InRange(settings.Port, 1025, 65535);
        Assert.NotEqual(55432, settings.Port);
        Assert.Matches("^fp_accept_[0-9a-f]{24}$", settings.Username ?? "");
        Assert.Equal(settings.Username + "_spectral_preview", settings.Database);
        await using (var verify = new NpgsqlConnection(connectionString))
        {
            await verify.OpenAsync();
            Assert.Equal(settings.Database, await verify.ExecuteScalarAsync<string>("SELECT current_database();"));
            Assert.Equal(settings.Username, await verify.ExecuteScalarAsync<string>("SELECT current_user;"));
            Assert.Equal("127.0.0.1", await verify.ExecuteScalarAsync<string>("SELECT host(inet_server_addr());"));
            Assert.Equal(0, await verify.ExecuteScalarAsync<int>("""
                SELECT count(*) FROM pg_catalog.pg_tables
                WHERE schemaname NOT IN ('pg_catalog', 'information_schema');
                """));
        }
        var lockDir = Path.Combine(_tempDir, "preview-migration-lock");
        Directory.CreateDirectory(lockDir);
        using (var migrationLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
        {
            LockName = SingleInstanceLockIdentity.ServerLockName, LockDirectory = lockDir,
        }))
            await DatabaseMigrationRunner.MigrateAsync(migrationLock, connectionString);
        var (app, client) = await StartPreviewServerAsync(connectionString, storageRoot);

        // Deterministic integrity fixture, not a simulated or physical instrument measurement.
        // The production ScientificData owner writes the bytes, DB identity, and digest.
        var storage = app.Services.GetRequiredService<IManagedSpectrumStorage>();
        var acquisitionId = Guid.NewGuid();
        var reqId = Guid.NewGuid();
        var opId = Guid.NewGuid();
        var commitId = Guid.NewGuid();
        var points = Enumerable.Range(0, 41).Select(i =>
            new SpectrumChunkPoint(520 - i * 0.5, 0.2 + Math.Sin(i / 4.0) * 0.1 + i * 0.004)).ToArray();
        var staged = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(commitId, opId, "primary", 0, 0, points));
        Assert.Equal(ChunkReceiveStatus.Accepted, staged.Status);
        var sealedSpectrum = await storage.SealAndPublishAsync(new SealAndPublishRequest(commitId, "primary", false,
            new SealSpectrumMetadata
            {
                SpectrumId = acquisitionId.ToString("D"),
                Alias = "F4 sealed test fixture",
                AcquisitionMetadata = new SpAcquisitionMetadata
                {
                    IsPartial = false, ReceivedPointCount = points.Length, ExpectedPointCount = points.Length,
                    InstrumentId = "inst-phoenix-1", InstrumentModel = "GA", OperationId = opId.ToString("D"),
                },
            }, ExpectedChunkCount: 1, ExpectedPointCount: points.Length));
        Assert.Equal(SealAndPublishStatus.Committed, sealedSpectrum.Status);
        var artifact = sealedSpectrum.Receipt!.Artifact;
        var snapshot = JsonSerializer.Serialize(new
        {
            startWavelengthNm = 520.0, endWavelengthNm = 500.0, intervalNm = 0.5, scanSpeedCode = 7u,
            expectedPointCount = points.Length, actionType = "PassiveScan", actionVersion = 1, semanticDigest = "preview-test",
        }, JsonOptions);
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.ExecuteAsync("""
            INSERT INTO measurement.acquisition_requests
                (request_id, idempotency_key, instrument_id, sample_label, method_snapshot_json, state)
            VALUES (@ReqId, 'f4-stored-contract-fixture', 'inst-phoenix-1', 'F4 sealed test fixture', @Snapshot::jsonb, 'Completed');

            INSERT INTO measurement.acquisitions
                (acquisition_id, request_id, instrument_id, operation_id, sample_label, method_snapshot_json,
                 coverage_state, received_point_count, expected_point_count, artifact_id, state)
            VALUES (@AcquisitionId, @ReqId, 'inst-phoenix-1', @OpId, 'F4 sealed test fixture', @Snapshot::jsonb,
                    'Full', @Count, @Count, @ArtifactId, 'Completed');
            """, new { AcquisitionId = acquisitionId, ReqId = reqId, OpId = opId, Snapshot = snapshot,
                Count = points.Length, artifact.ArtifactId });
        return (app, client, artifact, acquisitionId, storageRoot);
    }

    private async Task<(WebApplication App, HttpClient Client)> StartPreviewServerAsync(string connectionString, string storageRoot)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        var gate = new RuntimeGateState();
        builder.Services.AddSingleton(gate);
        builder.Services.AddHealthChecks();
        builder.Services.AddInstrumentsPersistence(new InstrumentsPersistenceOptions
        {
            ConnectionString = connectionString, DefaultDeviceHostId = "host-1",
            DefaultInstrumentId = "inst-phoenix-1", DefaultInstrumentModel = "GA",
            DefaultInstrumentSerialNumber = "F4-FIXTURE", UseManagedInstrumentSelection = false, TransportMode = "uds",
        });
        builder.Services.AddSingleton<IWindowsDurabilityProbe, TestVerifiedWindowsDurabilityProbe>();
        builder.Services.AddScientificDataManagedStorage(new ManagedStorageOptions { ConnectionString = connectionString, StorageRoot = storageRoot });
        builder.Services.AddMethodsModule();
        builder.Services.AddMethodsPersistence(connectionString);
        builder.Services.AddSingleton<IMethodRevisionLookupPort, MethodRevisionLookupPortAdapter>();
        builder.Services.AddMeasurementRuntime(
            new MeasurementPersistenceOptions { ConnectionString = connectionString, DefaultInstrumentId = "inst-phoenix-1" },
            new MeasurementAdvancementOptions { EnableBackgroundWorker = false });
        builder.Services.AddServerDeviceHostAdapter();
        builder.Services.AddServerIntegration();
        builder.Services.AddFlowPilotOpenApi();
        var app = builder.Build();
        var runtime = app.Services.GetRequiredService<IInstrumentRuntimeService>();
        await runtime.EnsureDefaultInstrumentSeededAsync(openGateImmediately: false);
        app.MapHealthChecks("/health/live");
        app.MapAcquisitionApi();
        app.MapInstrumentApi();
        app.MapMethodApi();
        await app.StartAsync();
        _asyncDisposables.Add(app);
        var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        _disposables.Add(client);
        return (app, client);
    }

    private static object Step(Guid id, string type, Guid[] dependsOn, Dictionary<string, string> parameters) =>
        new { id, type, name = type, enabled = true, dependsOn, parameters };
}
