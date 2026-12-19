using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Dapper;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods;
using FlowPilot.Server;
using FlowPilot.Modules.Samples;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Server.Endpoints;
using FlowPilot.Server.Integration;
using FlowPilot.Server.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FlowPilot.Tests.Host;

[Collection("Postgres")]
[Trait("RequiresPostgres", "true")]
public sealed class MethodRevisionSelectionApiTests
{
    private const string MethodsUrl = "/api/methods";
    private const string RevisionsUrl = "/api/methods/revisions";
    private const string AcquisitionsUrl = "/api/acquisitions";

    [Fact]
    public async Task PublishedRevisionsListIncludesAllNineParametersUnitsAndRejectsUnknownOrDraftIds()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await MethodRevisionFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        using var createResp = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "固定修订测试方法", description = "九项参数核对", configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var method = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = method["methodId"]!.GetValue<Guid>();
        var methodCode = method["methodCode"]!.GetValue<string>();

        // Draft-only methodId must be rejected with 404 when queried as a revision.
        using var draftAsRevisionResp = await client.GetAsync($"{RevisionsUrl}/{methodId}");
        Assert.Equal(HttpStatusCode.NotFound, draftAsRevisionResp.StatusCode);
        var draftError = (await draftAsRevisionResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodRevisionNotFound", draftError["code"]!.GetValue<string>());

        // Unknown GUID must return 404.
        using var unknownResp = await client.GetAsync($"{RevisionsUrl}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, unknownResp.StatusCode);

        // Publish V1
        using var pub1Resp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub1Resp.StatusCode);
        var v1 = (await pub1Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var v1Id = v1["revisionId"]!.GetValue<Guid>();

        // Edit draft to single-lamp V2 and publish V2
        var v2Params = new JsonObject
        {
            ["startWavelengthNm"] = 720,
            ["endWavelengthNm"] = 360,
            ["intervalNm"] = 0.5,
            ["scanSpeedCode"] = 6,
            ["measurementMode"] = "Absorbance",
            ["slitBandwidthNm"] = 1.0,
            ["uvLampEnabled"] = false,
            ["visibleLampEnabled"] = true,
            ["lampSwitchWavelengthNm"] = 340,
        };
        using var saveV2Resp = await client.PutAsJsonAsync($"{MethodsUrl}/{methodId}/draft", new
        {
            expectedDraftVersion = 1L,
            name = "固定修订测试方法",
            description = "单灯 V2",
            configuration = MethodTestBody.Scan(v2Params),
        });
        Assert.Equal(HttpStatusCode.OK, saveV2Resp.StatusCode);

        using var pub2Resp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 2L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub2Resp.StatusCode);
        var v2 = (await pub2Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var v2Id = v2["revisionId"]!.GetValue<Guid>();

        // List published revisions includes full parameters, effective switch point, speed nm/min, and unit.
        var revisions = (await client.GetFromJsonAsync<JsonArray>(RevisionsUrl))!;
        Assert.Equal(2, revisions.Count);

        var listedV1 = Assert.Single(revisions, r => r!["revisionId"]!.GetValue<Guid>() == v1Id)!;
        Assert.Equal(methodId, listedV1["methodId"]!.GetValue<Guid>());
        Assert.Equal(methodCode, listedV1["methodCode"]!.GetValue<string>());
        Assert.Equal("固定修订测试方法", listedV1["methodName"]!.GetValue<string>());
        Assert.Equal(1, listedV1["revisionNumber"]!.GetValue<int>());
        Assert.NotNull(listedV1["publishedAtUtc"]);
        Assert.Equal(480.0, listedV1["scanSpeedNmPerMin"]!.GetValue<double>());
        Assert.Equal("A", listedV1["resultUnit"]!.GetValue<string>());
        Assert.Equal(340, listedV1["effectiveLampSwitchWavelengthNm"]!.GetValue<int>());
        Assert.Equal(201, listedV1["expectedPointCount"]!.GetValue<int>());

        var listedV1Params = listedV1["parameters"]!.AsObject();
        Assert.Equal(600, listedV1Params["startWavelengthNm"]!.GetValue<double>());
        Assert.Equal(400, listedV1Params["endWavelengthNm"]!.GetValue<double>());
        Assert.Equal(1.0, listedV1Params["intervalNm"]!.GetValue<double>());
        Assert.Equal(7, listedV1Params["scanSpeedCode"]!.GetValue<int>());
        Assert.Equal("Absorbance", listedV1Params["measurementMode"]!.GetValue<string>());
        Assert.Equal(2.0, listedV1Params["slitBandwidthNm"]!.GetValue<double>());
        Assert.True(listedV1Params["uvLampEnabled"]!.GetValue<bool>());
        Assert.True(listedV1Params["visibleLampEnabled"]!.GetValue<bool>());
        Assert.Equal(340, listedV1Params["lampSwitchWavelengthNm"]!.GetValue<int>());

        var listedV2 = Assert.Single(revisions, r => r!["revisionId"]!.GetValue<Guid>() == v2Id)!;
        Assert.Equal(2, listedV2["revisionNumber"]!.GetValue<int>());
        Assert.Equal(300.0, listedV2["scanSpeedNmPerMin"]!.GetValue<double>());
        Assert.Equal("A", listedV2["resultUnit"]!.GetValue<string>());
        Assert.Null(listedV2["effectiveLampSwitchWavelengthNm"]);

        // V1 readback via GET /api/methods/revisions/{v1Id} remains unchanged after V2 publish.
        var readV1 = (await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{v1Id}"))!;
        Assert.True(JsonNode.DeepEquals(v1, readV1));
    }

    [Fact]
    public async Task StartAcquisitionRejectsUnknownOrDraftMethodRevisionWithZeroAcquisitionsAndZeroPhysicalCommands()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await FullServerFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        // Create an unpublished draft method.
        using var createResp = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "未发布草稿方法", configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var draftMethod = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var draftMethodId = draftMethod["methodId"]!.GetValue<Guid>();

        // 1. Unknown random revisionId -> 404 MethodRevisionNotFound
        using var unknownResp = await client.PostAsJsonAsync(AcquisitionsUrl, new
        {
            idempotencyKey = "unknown-rev-1",
            instrumentId = fixture.InstrumentId,
            startWavelengthNm = 600.0,
            endWavelengthNm = 400.0,
            intervalNm = 1.0,
            scanSpeedCode = 7u,
            methodRevisionId = Guid.NewGuid(),
        });
        Assert.Equal(HttpStatusCode.NotFound, unknownResp.StatusCode);
        var unknownErr = (await unknownResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodRevisionNotFound", unknownErr["code"]!.GetValue<string>());

        // 2. Empty GUID revisionId -> 404 MethodRevisionNotFound
        using var emptyResp = await client.PostAsJsonAsync(AcquisitionsUrl, new
        {
            idempotencyKey = "empty-rev-1",
            instrumentId = fixture.InstrumentId,
            startWavelengthNm = 600.0,
            endWavelengthNm = 400.0,
            intervalNm = 1.0,
            scanSpeedCode = 7u,
            methodRevisionId = Guid.Empty,
        });
        Assert.Equal(HttpStatusCode.NotFound, emptyResp.StatusCode);

        // 3. Draft-only methodId -> 400 MethodRevisionNotPublished
        using var draftResp = await client.PostAsJsonAsync(AcquisitionsUrl, new
        {
            idempotencyKey = "draft-rev-1",
            instrumentId = fixture.InstrumentId,
            startWavelengthNm = 600.0,
            endWavelengthNm = 400.0,
            intervalNm = 1.0,
            scanSpeedCode = 7u,
            methodRevisionId = draftMethodId,
        });
        Assert.Equal(HttpStatusCode.BadRequest, draftResp.StatusCode);
        var draftErr = (await draftResp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodRevisionNotPublished", draftErr["code"]!.GetValue<string>());

        // Zero acquisitions, zero requests, zero instrument operations, zero physical dispatches.
        Assert.Equal(0, await fixture.CountRowsAsync("measurement.acquisitions"));
        Assert.Equal(0, await fixture.CountRowsAsync("measurement.acquisition_requests"));
        Assert.Equal(0, await fixture.CountRowsAsync("instruments.instrument_operations"));
        Assert.Equal(0, fixture.Gateway.DispatchCount);
    }

    [Fact]
    public async Task MethodCheckRejectsUnknownOrDraftRevisionsAndPinsV1AfterV2Published()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var fixture = await FullServerFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        using var createResp = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "兼容性核对方法", configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = created["methodId"]!.GetValue<Guid>();

        // Unknown GUID -> 404
        using var unknownCheck = await client.GetAsync($"{AcquisitionsUrl}/method-check?methodRevisionId={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, unknownCheck.StatusCode);

        // Draft-only methodId -> 400 MethodRevisionNotPublished
        using var draftCheck = await client.GetAsync($"{AcquisitionsUrl}/method-check?methodRevisionId={methodId}");
        Assert.Equal(HttpStatusCode.BadRequest, draftCheck.StatusCode);
        var draftErr = (await draftCheck.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodRevisionNotPublished", draftErr["code"]!.GetValue<string>());

        // Publish V1
        using var pub1Resp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub1Resp.StatusCode);
        var v1 = (await pub1Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var v1Id = v1["revisionId"]!.GetValue<Guid>();

        // Edit and publish V2
        var v2Params = new JsonObject
        {
            ["startWavelengthNm"] = 760,
            ["endWavelengthNm"] = 320,
            ["intervalNm"] = 2.0,
            ["scanSpeedCode"] = 8,
            ["measurementMode"] = "Absorbance",
            ["slitBandwidthNm"] = 4.0,
            ["uvLampEnabled"] = false,
            ["visibleLampEnabled"] = true,
            ["lampSwitchWavelengthNm"] = 340,
        };
        using var saveV2 = await client.PutAsJsonAsync($"{MethodsUrl}/{methodId}/draft", new
        {
            expectedDraftVersion = 1L,
            name = "兼容性核对方法",
            description = "V2",
            configuration = MethodTestBody.Scan(v2Params),
        });
        Assert.Equal(HttpStatusCode.OK, saveV2.StatusCode);
        using var pub2Resp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 2L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, pub2Resp.StatusCode);

        // Check V1 -> still returns V1 parameters, compatible & ready against Lambda 35 Peak
        using var checkV1Resp = await client.GetAsync($"{AcquisitionsUrl}/method-check?methodRevisionId={v1Id}&instrumentId={fixture.InstrumentId}");
        Assert.Equal(HttpStatusCode.OK, checkV1Resp.StatusCode);
        var checkV1 = (await checkV1Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(checkV1["isCompatible"]!.GetValue<bool>());
        Assert.True(checkV1["canStartAcquisition"]!.GetValue<bool>());
        Assert.Empty(checkV1["compatibilityIssues"]!.AsArray());
        Assert.Empty(checkV1["readinessBlockingReasons"]!.AsArray());
        Assert.Equal("Lambda 35 Peak #1", checkV1["targetInstrument"]!["displayName"]!.GetValue<string>());
        Assert.Equal("Lambda 35 Peak", checkV1["targetInstrument"]!["model"]!.GetValue<string>());
        Assert.Equal("SIM-L35-7001", checkV1["targetInstrument"]!["serialNumber"]!.GetValue<string>());
        Assert.Equal(1, checkV1["revision"]!["revisionNumber"]!.GetValue<int>());
        Assert.Equal(600, checkV1["revision"]!["parameters"]!["startWavelengthNm"]!.GetValue<double>());
        Assert.Equal(480.0, checkV1["revision"]!["scanSpeedNmPerMin"]!.GetValue<double>());
        Assert.Equal("A", checkV1["revision"]!["resultUnit"]!.GetValue<string>());
    }

    [Fact]
    public async Task MethodCheckReportsIncompatibleInstrumentModelAndDisconnectedReadinessBlockingReasons()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        // 1. Incompatible model
        await using (var incompatFixture = await FullServerFixture.StartAsync(
            connectionString,
            connected: true,
            hardwareModel: "OTHER-900",
            registeredModel: "OtherSpectro"))
        {
            using var client = incompatFixture.CreateClient();
            using var createResp = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "机型不兼容检查", configuration = MethodTestBody.Scan() });
            var created = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
            var methodId = created["methodId"]!.GetValue<Guid>();
            using var pubResp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
            var v1 = (await pubResp.Content.ReadFromJsonAsync<JsonObject>())!;
            var v1Id = v1["revisionId"]!.GetValue<Guid>();

            using var checkResp = await client.GetAsync($"{AcquisitionsUrl}/method-check?methodRevisionId={v1Id}");
            Assert.Equal(HttpStatusCode.OK, checkResp.StatusCode);
            var check = (await checkResp.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.False(check["isCompatible"]!.GetValue<bool>());
            Assert.False(check["canStartAcquisition"]!.GetValue<bool>());
            Assert.Contains(check["compatibilityIssues"]!.AsArray(),
                issue => issue!["code"]!.GetValue<string>() == "InstrumentModelIncompatible");
        }

        // 2. Compatible model, disconnected DeviceHost -> isCompatible=true, canStartAcquisition=false with blocking reasons
        await using (var offlineFixture = await FullServerFixture.StartAsync(
            connectionString,
            connected: false,
            hardwareModel: "GA",
            registeredModel: "Lambda 35 Peak",
            openGate: false))
        {
            using var client = offlineFixture.CreateClient();
            using var createResp = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "离线阻断检查", configuration = MethodTestBody.Scan() });
            var created = (await createResp.Content.ReadFromJsonAsync<JsonObject>())!;
            var methodId = created["methodId"]!.GetValue<Guid>();
            using var pubResp = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
            var v1 = (await pubResp.Content.ReadFromJsonAsync<JsonObject>())!;
            var v1Id = v1["revisionId"]!.GetValue<Guid>();

            using var checkResp = await client.GetAsync($"{AcquisitionsUrl}/method-check?methodRevisionId={v1Id}");
            Assert.Equal(HttpStatusCode.OK, checkResp.StatusCode);
            var check = (await checkResp.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True(check["isCompatible"]!.GetValue<bool>());
            Assert.False(check["canStartAcquisition"]!.GetValue<bool>());
            Assert.Empty(check["compatibilityIssues"]!.AsArray());
            Assert.NotEmpty(check["readinessBlockingReasons"]!.AsArray());
        }
    }

    private sealed class MethodRevisionFixture : IAsyncDisposable
    {
        private readonly string _schema = "methods_sel_test_" + Guid.NewGuid().ToString("N");
        private readonly string _connectionString;
        private readonly WebApplication _app;

        private MethodRevisionFixture(string connectionString)
        {
            _connectionString = connectionString;
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _schema, Pooling = false };
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddMethodsModule();
            builder.Services.AddMethodsPersistence(settings.ConnectionString);
            _app = builder.Build();
            _app.MapMethodApi();
        }

        public HttpClient CreateClient() => _app.GetTestClient();

        public static async Task<MethodRevisionFixture> StartAsync(string connectionString)
        {
            var fixture = new MethodRevisionFixture(connectionString);
            try
            {
                var assembly = typeof(MethodEndpoints).Assembly;
                foreach (var file in new[] { "0013_wavelength_scan_methods.sql", "0015_wavelength_scan_method_type.sql", "0022_method_library.sql", "0023_versioned_method_configuration.sql", "0024_method_draft_versions.sql", "0025_method_publication_receipts.sql" })
                {
                    var migration = Assert.Single(assembly.GetManifestResourceNames(),
                        name => name.EndsWith($".Persistence.Migrations.{file}", StringComparison.Ordinal));
                    using var stream = assembly.GetManifestResourceStream(migration)!;
                    using var reader = new StreamReader(stream);
                    var sql = (await reader.ReadToEndAsync())
                        .Replace("EXISTS methods;", $"EXISTS {fixture._schema};", StringComparison.Ordinal)
                        .Replace("methods.", fixture._schema + ".", StringComparison.Ordinal);
                    await fixture.ExecuteAsync(sql);
                }
                await fixture._app.StartAsync();
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            await ExecuteAsync($"DROP SCHEMA IF EXISTS {_schema} CASCADE;");
        }

        private async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync();
            await connection.ExecuteAsync(sql);
        }
    }

    private sealed class FullServerFixture : IAsyncDisposable
    {
        private readonly string _tempDir;
        private readonly string _connectionString;
        private readonly WebApplication _app;

        public string InstrumentId { get; } = "inst-phoenix-1";
        public SpyDeviceHostGateway Gateway { get; }

        private FullServerFixture(string tempDir, string connectionString, WebApplication app, SpyDeviceHostGateway gateway)
        {
            _tempDir = tempDir;
            _connectionString = connectionString;
            _app = app;
            Gateway = gateway;
        }

        public HttpClient CreateClient() => _app.GetTestClient();

        public async Task<int> CountRowsAsync(string table)
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            return await conn.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {table};");
        }

        public static async Task<FullServerFixture> StartAsync(
            string connectionString,
            bool connected = true,
            string hardwareModel = "GA",
            string registeredModel = "Lambda 35 Peak",
            bool instrumentEnabled = true,
            bool openGate = true)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"fp-meth-sel-{Guid.NewGuid():N}");
            var storageRoot = Path.Combine(tempDir, "storage");
            var lockDir = Path.Combine(tempDir, "mig-lock");
            Directory.CreateDirectory(storageRoot);
            Directory.CreateDirectory(lockDir);

            await using (var conn = new NpgsqlConnection(connectionString))
            {
                await conn.OpenAsync();
                await conn.ExecuteAsync(
                    """
                    DROP SCHEMA IF EXISTS methods CASCADE;
                    DROP SCHEMA IF EXISTS measurement CASCADE;
                    DROP SCHEMA IF EXISTS instruments CASCADE;
                    DROP SCHEMA IF EXISTS scientific_data CASCADE;
                    DROP SCHEMA IF EXISTS scientific_processing CASCADE;
                    DROP SCHEMA IF EXISTS workflow CASCADE;
                    DROP SCHEMA IF EXISTS samples CASCADE;
                    DROP TABLE IF EXISTS public.schema_migrations;
                    """);
            }

            using (var migrationLock = SingleInstanceLockFactory.Acquire(new SingleInstanceLockOptions
            {
                LockName = SingleInstanceLockIdentity.ServerLockName,
                LockDirectory = lockDir,
            }))
            {
                await DatabaseMigrationRunner.MigrateAsync(migrationLock, connectionString);
            }

            // Seed instrument matching requested test scenario
            await using (var conn = new NpgsqlConnection(connectionString))
            {
                await conn.OpenAsync();
                await conn.ExecuteAsync(
                    """
                    INSERT INTO instruments.host_registrations (device_host_id, transport_mode)
                    VALUES ('host-1', 'uds') ON CONFLICT DO NOTHING;

                    INSERT INTO instruments.instruments
                        (instrument_id, device_host_id, display_name, model, protocol_model, serial_number, host, port, is_enabled, device_source, tier, verified_at_utc)
                    VALUES
                        ('inst-phoenix-1', 'host-1', 'Lambda 35 Peak #1', @RegisteredModel, @HardwareModel, 'SIM-L35-7001', '127.0.0.1', 5025, @Enabled, 'simulator', 'mid-range', NOW());

                    INSERT INTO instruments.instrument_runtime
                        (instrument_id, gate_state, gate_reason, authority_epoch, host_generation, connection_generation, requires_operator_confirmation, version)
                    VALUES
                        ('inst-phoenix-1', @GateState, @GateReason, 1, 1, 1, false, 1);

                    INSERT INTO instruments.workstation_selection (singleton, active_instrument_id, last_instrument_id, default_instrument_id)
                    VALUES (true, 'inst-phoenix-1', 'inst-phoenix-1', 'inst-phoenix-1')
                    ON CONFLICT (singleton) DO UPDATE SET
                        active_instrument_id = EXCLUDED.active_instrument_id,
                        last_instrument_id = EXCLUDED.last_instrument_id,
                        default_instrument_id = EXCLUDED.default_instrument_id;
                    """,
                    new
                    {
                        RegisteredModel = registeredModel,
                        HardwareModel = hardwareModel,
                        Enabled = instrumentEnabled,
                        GateState = openGate ? InstrumentGateStates.Open : InstrumentGateStates.BlockedCommunication,
                        GateReason = openGate ? (string?)null : "DeviceHost offline in test",
                    });
            }

            var gateway = new SpyDeviceHostGateway(connected, hardwareModel);
            var gateState = new RuntimeGateState();
            gateState.MarkStartupReconciled(requiresOperatorConfirmation: false);
            if (connected)
            {
                gateState.NotifyCommunicationRecovered();
            }
            else
            {
                gateState.TripCommunicationGate("Disconnected in test", requiresOperatorConfirmation: false);
            }

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();

            builder.Services.AddSingleton(gateState);
            builder.Services.AddSingleton<IDeviceHostGateway>(gateway);
            builder.Services.AddSingleton<IDeviceHostInstrumentTarget, StubDeviceHostTarget>();
            builder.Services.AddInstrumentsPersistence(new InstrumentsPersistenceOptions
            {
                ConnectionString = connectionString,
                DefaultDeviceHostId = "host-1",
                DefaultInstrumentId = "inst-phoenix-1",
                DefaultInstrumentModel = hardwareModel,
                DefaultInstrumentSerialNumber = "SIM-L35-7001",
                UseManagedInstrumentSelection = false,
                TransportMode = "uds",
            });
            builder.Services.AddMethodsModule();
            builder.Services.AddMethodsPersistence(connectionString);
            builder.Services.AddSingleton<IMethodRevisionLookupPort, MethodRevisionLookupPortAdapter>();
            builder.Services.AddSamplesPersistence(connectionString);
            builder.Services.AddScientificDataModule();
            builder.Services.AddScientificDataManagedStorage(new ManagedStorageOptions
            {
                ConnectionString = connectionString,
                StorageRoot = storageRoot,
            }, allowDevelopmentUnverifiedWindowsPublication: true);
            builder.Services.AddServerIntegration();
            builder.Services.AddMeasurementRuntime(
                new MeasurementPersistenceOptions
                {
                    ConnectionString = connectionString,
                    DefaultInstrumentId = "inst-phoenix-1",
                },
                new MeasurementAdvancementOptions { EnableBackgroundWorker = false });

            var app = builder.Build();
            app.MapAcquisitionApi();
            app.MapMethodApi();
            app.MapInstrumentApi();

            await app.StartAsync();
            return new FullServerFixture(tempDir, connectionString, app, gateway);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    private sealed class StubDeviceHostTarget : IDeviceHostInstrumentTarget
    {
        public Task<(DeviceHardwareIdentity? Identity, string? Detail)> TestConnectionAsync(string host, int port, CancellationToken cancellationToken) =>
            Task.FromResult<(DeviceHardwareIdentity?, string?)>((null, null));

        public Task<RebuildInstrumentSessionResult> ChangeTargetAsync(RegisteredInstrument? target, long authorityEpoch, bool recoverTarget, CancellationToken cancellationToken) =>
            Task.FromResult(new RebuildInstrumentSessionResult(true, true, "cs-1", 1, InstrumentLinkState.Connected, null));
    }

    private sealed class SpyDeviceHostGateway(bool connected, string hardwareModel) : IDeviceHostGateway
    {
        private int _dispatchCount;
        public int DispatchCount => Volatile.Read(ref _dispatchCount);

        public DeviceHostSessionSnapshot GetSessionSnapshot() => new(
            DeviceHostId: "host-1",
            HostSessionId: "hs-1",
            HostGeneration: 1,
            ConnectionSessionId: "cs-1",
            ConnectionGeneration: 1,
            AccessGeneration: 1,
            AuthorityEpoch: 1,
            ControlStreamConnected: connected,
            SpectrumStreamConnected: connected,
            ControlConnectionId: connected ? "ctrl-1" : null,
            SpectrumConnectionId: connected ? "spec-1" : null,
            CanAcceptNewOrdinaryWork: connected,
            RequiresReconciliation: false,
            RequiresOperatorConfirmation: false,
            HardwareIdentity: new DeviceHardwareIdentity("SIM-L35-7001", hardwareModel, "0.4.5.18", "1.0"),
            LastGateReason: connected ? null : "Disconnected in test",
            AccessSessionId: "as-1",
            InstrumentLinkState: connected ? InstrumentLinkState.Connected : InstrumentLinkState.OfflineRetrying,
            InstrumentState: connected ? "Idle" : "Unknown",
            InstrumentErrorCode: 0,
            CanExecuteNewScan: connected,
            BlockingReasons: connected
                ? []
                : [new HostBlockingReason(HostBlockingReasonCode.InstrumentOffline, "仪器离线", "检查连接")],
            SelectedInstrumentId: "inst-phoenix-1");

        public Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeviceHostLiveSessionState(connected, connected, 0, null));

        public Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(PassiveScanCommandRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _dispatchCount);
            return Task.FromResult(new DeviceCommandDispatchResult(
                request.OperationId, request.DeviceCommandId, DeviceCommandStatus.Accepted, 1, 1, DeviceOperationState.InFlight, 0, null));
        }

        public Task<DeviceStopResult> DispatchStopAsync(DeviceStopRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DeviceOperationQueryResult> QueryOperationAsync(string operationId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DeviceSpoolBatchResult> FetchSpoolChunksAsync(string operationId, string streamId, uint fromChunkIndex, uint maxChunks = 64, uint maxBytes = 1048576, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DeviceSpoolAckResult> AckSpoolRangeAsync(string operationId, string streamId, uint fromChunkIndex, uint toChunkIndexInclusive, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public void MarkReconciliationRequired(string reason) { }

        public Task<RebuildInstrumentSessionResult> RebuildInstrumentSessionAsync(string? reason = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
