using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Dapper;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.Samples;
using FlowPilot.Modules.Samples.Contracts;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using FlowPilot.Modules.Workflow;
using FlowPilot.Modules.Workflow.Contracts;
using FlowPilot.Server;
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
public sealed class WorkflowMethodProcessingTests
{
    private const string MethodsUrl = "/api/methods";
    private const string WorkflowUrl = "/api/workflows/chianti";

    private sealed class PostgresRequiredFactAttribute : FactAttribute
    {
        public PostgresRequiredFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")))
                Skip = "FLOWPILOT_TEST_POSTGRES is required.";
        }
    }

    [PostgresRequiredFact]
    public async Task WorkflowSupportsDefaultAndExplicitCrossModelProcessingSourcesArchiveGuardsAndRejectsIncompatibleInput()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!;
        await using var fixture = await ProcessingBindingFixture.StartAsync(connectionString);
        using var client = fixture.CreateClient();

        // 1. Scan method A V1 (Lambda 35 Peak, 780..380 nm, Absorbance) with an enabled Equation step.
        var scanConfig = new
        {
            methodType = "Scan",
            schemaVersion = 1,
            instrumentModel = "Lambda 35 Peak",
            acquisition = new
            {
                startWavelengthNm = 780.0,
                endWavelengthNm = 380.0,
                intervalNm = 1.0,
                scanSpeedCode = 7,
                measurementMode = "Absorbance",
                slitBandwidthNm = 1.0,
                uvLampEnabled = false,
                visibleLampEnabled = true,
                lampSwitchWavelengthNm = (int?)null,
            },
            processing = new
            {
                preProcessChain = new[]
                {
                    new
                    {
                        id = Guid.NewGuid(),
                        type = "Equation",
                        name = "A420",
                        enabled = true,
                        dependsOn = Array.Empty<Guid>(),
                        parameters = new Dictionary<string, string> { ["variableName"] = "A420" },
                        equation = new
                        {
                            kind = "Formula",
                            text = "YVal([Spectrum], 420)",
                            operands = new[]
                            {
                                new { name = "Spectrum", shape = "NumericSeries", scope = "All", unit = (string?)null, isResult = false },
                            },
                        },
                    },
                },
                postProcessChain = Array.Empty<object>(),
            },
        };
        var (scanMethodId, scanV1Id) = await CreateAndPublishAsync(client, "Scan Method A", scanConfig);

        // 2. Cross-model & cross-type method B V1 (Lambda 365+, ScanningQuant) with post-process Equation step.
        var quantConfig = new
        {
            methodType = "ScanningQuant",
            schemaVersion = 1,
            instrumentModel = "Lambda 365+",
            acquisition = new { startWavelengthNm = 380, endWavelengthNm = 780, intervalNm = 1, speedNmPerMin = 480 },
            analyticalWavelengthNm = 520,
            quant = new
            {
                componentName = "Color", concentrationUnit = "mg/mL", ordinateMode = "Wavelength",
                signalStartNm = "520", signalEndNm = (string?)null, baselineMode = "None",
                basePoint1Nm = (string?)null, basePoint2Nm = (string?)null,
            },
            calibration = new
            {
                type = "Factor", curveType = "Linear", forceZero = false, factor = "1", slope = "1", intercept = "0",
                forceRecalibration = false, recalDays = 7, checkR2 = false, r2Limit = "0.995",
                checkStandardTolerance = false, standardTolerance = "5", checkControlTolerance = false, controlTolerance = "10",
                allowExtrapolation = false, standardLevel = (string?)null, standards = Array.Empty<object>(),
            },
            processing = new
            {
                preProcessChain = Array.Empty<object>(),
                postProcessChain = new[]
                {
                    new
                    {
                        id = Guid.NewGuid(),
                        type = "Equation",
                        name = "ColorSum",
                        enabled = true,
                        dependsOn = Array.Empty<Guid>(),
                        parameters = new Dictionary<string, string> { ["variableName"] = "ColorSum" },
                        equation = new
                        {
                            kind = "Formula",
                            text = "YVal([Spectrum], 420) + YVal([Spectrum], 520)",
                            operands = new[]
                            {
                                new { name = "Spectrum", shape = "NumericSeries", scope = "All", unit = (string?)null, isResult = false },
                            },
                        },
                    },
                },
            },
        };
        var (quantMethodId, quantV1Id) = await CreateAndPublishAsync(client, "Quant Method B", quantConfig);

        // 3. Method C V1 references 260 nm (outside 380..780 nm scan range).
        var incompatConfig = new
        {
            methodType = "WavelengthProgram",
            schemaVersion = 1,
            instrumentModel = "Lambda 365",
            wavelengths = new[] { new { id = Guid.NewGuid(), wavelengthNm = 260 } },
            processing = new
            {
                preProcessChain = new[]
                {
                    new
                    {
                        id = Guid.NewGuid(),
                        type = "Equation",
                        name = "Uv260",
                        enabled = true,
                        dependsOn = Array.Empty<Guid>(),
                        parameters = new Dictionary<string, string> { ["variableName"] = "Uv260" },
                        equation = new
                        {
                            kind = "Formula",
                            text = "YVal([Spectrum], 260)",
                            operands = new[]
                            {
                                new { name = "Spectrum", shape = "NumericSeries", scope = "All", unit = (string?)null, isResult = false },
                            },
                        },
                    },
                },
                postProcessChain = Array.Empty<object>(),
            },
        };
        var (_, incompatV1Id) = await CreateAndPublishAsync(client, "UV Method C", incompatConfig);

        // Published non-executable method B V1 must be rejected on acquisition start.
        using var rejectedAcq = await client.PostAsJsonAsync("/api/acquisitions", new
        {
            idempotencyKey = "exec-non-scan-" + Guid.NewGuid().ToString("N"),
            instrumentId = fixture.InstrumentId,
            methodRevisionId = quantV1Id,
            startWavelengthNm = 780.0,
            endWavelengthNm = 380.0,
            intervalNm = 1.0,
            scanSpeedCode = 7u,
        });
        Assert.True(rejectedAcq.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound);
        Assert.Equal(0, await fixture.CountRowsAsync("measurement.acquisitions"));
        Assert.Equal(0, await fixture.CountRowsAsync("instruments.instrument_operations"));

        // Verify incompatible wavelength is rejected during workflow validation.
        var draft = (await client.GetFromJsonAsync<JsonObject>($"{WorkflowUrl}/draft"))!;
        var incompatDef = SetMethodNodes(draft["definition"]!.AsObject(), scanV1Id, new JsonObject
        {
            ["sourceMode"] = "explicit",
            ["methodRevisionId"] = incompatV1Id.ToString(),
        });
        using var incompatVal = await client.PostAsJsonAsync($"{WorkflowUrl}/validate", incompatDef);
        Assert.Equal(HttpStatusCode.BadRequest, incompatVal.StatusCode);
        Assert.Contains("NotSampled", await incompatVal.Content.ReadAsStringAsync());

        // Verify default processing source resolves to scan method A V1.
        var defaultDef = SetMethodNodes(draft["definition"]!.AsObject(), scanV1Id, new JsonObject
        {
            ["sourceMode"] = "default",
        });
        using var saveDefault = await client.PutAsJsonAsync($"{WorkflowUrl}/draft", new
        {
            expectedVersion = draft["version"]!.GetValue<long>(),
            definition = defaultDef,
            positions = draft["positions"],
        });
        Assert.Equal(HttpStatusCode.OK, saveDefault.StatusCode);
        var defaultDraftVersion = (await saveDefault.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<long>();
        using var pubDefault = await client.PostAsJsonAsync($"{WorkflowUrl}/revisions", new { expectedVersion = defaultDraftVersion });
        Assert.Equal(HttpStatusCode.Created, pubDefault.StatusCode);
        var defaultRev = (await pubDefault.Content.ReadFromJsonAsync<JsonObject>())!;
        var defaultBinding = defaultRev["plan"]!["steps"]!.AsArray()
            .Single(s => s!["typeId"]!.GetValue<string>() == "processing.scientific")!["processing"]!["processingConfigSnapshot"]!["methodBinding"]!;
        Assert.Equal("default", defaultBinding["bindingMode"]!.GetValue<string>());
        Assert.Equal(scanV1Id, defaultBinding["methodRevisionId"]!.GetValue<Guid>());
        Assert.Equal(scanMethodId, defaultBinding["methodId"]!.GetValue<Guid>());

        // Verify explicit cross-model/cross-type processing source B V1 freezes provenance and maps to ScientificProcessing.
        var explicitDef = SetMethodNodes(draft["definition"]!.AsObject(), scanV1Id, new JsonObject
        {
            ["sourceMode"] = "explicit",
            ["methodRevisionId"] = quantV1Id.ToString(),
        });
        using var saveExplicit = await client.PutAsJsonAsync($"{WorkflowUrl}/draft", new
        {
            expectedVersion = defaultDraftVersion,
            definition = explicitDef,
            positions = draft["positions"],
        });
        Assert.Equal(HttpStatusCode.OK, saveExplicit.StatusCode);
        var explicitDraftVersion = (await saveExplicit.Content.ReadFromJsonAsync<JsonObject>())!["version"]!.GetValue<long>();
        using var pubExplicit = await client.PostAsJsonAsync($"{WorkflowUrl}/revisions", new { expectedVersion = explicitDraftVersion });
        Assert.Equal(HttpStatusCode.Created, pubExplicit.StatusCode);
        var explicitRev = (await pubExplicit.Content.ReadFromJsonAsync<JsonObject>())!;
        var explicitRevId = explicitRev["revisionId"]!.GetValue<Guid>();
        var explicitPlanStep = explicitRev["plan"]!["steps"]!.AsArray()
            .Single(s => s!["typeId"]!.GetValue<string>() == "processing.scientific")!;
        var explicitBinding = explicitPlanStep["processing"]!["processingConfigSnapshot"]!["methodBinding"]!;
        Assert.Equal("explicit", explicitBinding["bindingMode"]!.GetValue<string>());
        Assert.Equal(quantV1Id, explicitBinding["methodRevisionId"]!.GetValue<Guid>());
        Assert.Equal("Lambda 365+", explicitBinding["instrumentModel"]!.GetValue<string>());
        Assert.Equal("ScanningQuant", explicitBinding["methodType"]!.GetValue<string>());

        // Republish B V2 -> existing published workflow revision still points to B V1.
        var bDetail = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{quantMethodId}"))!;
        using var editB = await client.PostAsJsonAsync($"{MethodsUrl}/{quantMethodId}/draft/from-revision", new
        {
            expectedLibraryVersion = bDetail["libraryVersion"]!.GetValue<long>(),
            revisionId = quantV1Id,
        });
        Assert.Equal(HttpStatusCode.NoContent, editB.StatusCode);
        var bDraft = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{quantMethodId}"))!;
        using var pubBV2 = await client.PostAsJsonAsync($"{MethodsUrl}/{quantMethodId}/revisions", new
        {
            expectedDraftVersion = bDraft["draftVersion"]!.GetValue<long>(),
            requestId = Guid.NewGuid(),
        });
        Assert.Equal(HttpStatusCode.Created, pubBV2.StatusCode);
        var bV2Id = (await pubBV2.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();
        var reloadedRev = (await client.GetFromJsonAsync<JsonObject>($"{WorkflowUrl}/revisions/{explicitRevId}"))!;
        var reloadedBinding = reloadedRev["plan"]!["steps"]!.AsArray()
            .Single(s => s!["typeId"]!.GetValue<string>() == "processing.scientific")!["processing"]!["processingConfigSnapshot"]!["methodBinding"]!;
        Assert.Equal(quantV1Id, reloadedBinding["methodRevisionId"]!.GetValue<Guid>());

        // Verify formula trace exposes methodBinding provenance.
        var traceNodeId = explicitPlanStep["id"]!.GetValue<string>();
        var trace = (await client.GetFromJsonAsync<JsonObject>($"{WorkflowUrl}/revisions/{explicitRevId}/nodes/{traceNodeId}/formula-trace"))!;
        Assert.Equal(quantV1Id, trace["methodBinding"]!["methodRevisionId"]!.GetValue<Guid>());
        Assert.Equal("ScanningQuant", trace["methodBinding"]!["methodType"]!.GetValue<string>());

        // Verify archive-preview reports the published workflow revision referencing B.
        var preview = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{quantMethodId}/archive-preview"))!;
        Assert.Contains(explicitRevId, preview["references"]!["publishedWorkflowRevisionIds"]!.AsArray().Select(n => n!.GetValue<Guid>()));

        // Archive B -> new workflow binding to B V2 is rejected, while existing workflow revision stays readable.
        using var archiveReq = new HttpRequestMessage(HttpMethod.Delete, $"{MethodsUrl}/{quantMethodId}")
        {
            Content = JsonContent.Create(new
            {
                expectedMethodId = quantMethodId,
                expectedVersion = preview["version"],
                expectedReferences = preview["references"],
            }),
        };
        using var archiveResp = await client.SendAsync(archiveReq);
        Assert.Equal(HttpStatusCode.OK, archiveResp.StatusCode);

        var archivedBindDef = SetMethodNodes(draft["definition"]!.AsObject(), scanV1Id, new JsonObject
        {
            ["sourceMode"] = "explicit",
            ["methodRevisionId"] = bV2Id.ToString(),
        });
        using var archivedVal = await client.PostAsJsonAsync($"{WorkflowUrl}/validate", archivedBindDef);
        Assert.Equal(HttpStatusCode.BadRequest, archivedVal.StatusCode);
        Assert.Contains("ProcessingMethodRevisionUnavailable", await archivedVal.Content.ReadAsStringAsync());

        // Existing published workflow revision remains readable after archiving B.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{WorkflowUrl}/revisions/{explicitRevId}")).StatusCode);
    }

    private static JsonObject SetMethodNodes(JsonObject sourceDef, Guid scanRevisionId, JsonObject processingConfig)
    {
        var def = sourceDef.DeepClone().AsObject();
        var nodes = def["nodes"]!.AsArray();
        nodes.Single(n => n!["typeId"]!.GetValue<string>() == "measurement.scan")!["config"]!["methodRevisionId"] = scanRevisionId.ToString();
        nodes.Single(n => n!["typeId"]!.GetValue<string>() == "processing.scientific")!["config"] = processingConfig;
        return def;
    }

    private static async Task<(Guid MethodId, Guid RevisionId)> CreateAndPublishAsync(HttpClient client, string name, object configuration)
    {
        using var create = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name, configuration });
        Assert.True(create.StatusCode == HttpStatusCode.Created, $"{name}: {await create.Content.ReadAsStringAsync()}");
        var methodId = (await create.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        using var pub = await client.PostAsJsonAsync($"{MethodsUrl}/{methodId}/revisions", new
        {
            expectedDraftVersion = 1L,
            requestId = Guid.NewGuid(),
        });
        Assert.True(pub.StatusCode == HttpStatusCode.Created, $"{name} publish: {await pub.Content.ReadAsStringAsync()}");
        var revisionId = (await pub.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>();
        return (methodId, revisionId);
    }

    private sealed class ProcessingBindingFixture : IAsyncDisposable
    {
        private readonly string _tempDir;
        private readonly WebApplication _app;
        public string InstrumentId { get; } = "inst-wf-proc-1";

        private ProcessingBindingFixture(string tempDir, WebApplication app)
        {
            _tempDir = tempDir;
            _app = app;
        }

        public HttpClient CreateClient() => _app.GetTestClient();

        public async Task<int> CountRowsAsync(string table)
        {
            await using var conn = new NpgsqlConnection(Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!);
            await conn.OpenAsync();
            return await conn.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {table};");
        }

        public static async Task<ProcessingBindingFixture> StartAsync(string connectionString)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"fp-wf-proc-{Guid.NewGuid():N}");
            var storageRoot = Path.Combine(tempDir, "storage");
            var lockDir = Path.Combine(tempDir, "lock");
            Directory.CreateDirectory(storageRoot);
            Directory.CreateDirectory(lockDir);

            await using (var conn = new NpgsqlConnection(connectionString))
            {
                await conn.OpenAsync();
                await conn.ExecuteAsync("""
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

            await using (var conn = new NpgsqlConnection(connectionString))
            {
                await conn.OpenAsync();
                await conn.ExecuteAsync("""
                    INSERT INTO instruments.host_registrations (device_host_id, transport_mode) VALUES ('host-wf', 'uds');
                    INSERT INTO instruments.instruments
                        (instrument_id, device_host_id, display_name, model, protocol_model, serial_number, host, port, is_enabled, device_source, tier, verified_at_utc)
                    VALUES
                        ('inst-wf-proc-1', 'host-wf', 'Lambda 35 Peak #1', 'Lambda 35 Peak', 'GA', 'SIM-WF-001', '127.0.0.1', 5025, true, 'simulator', 'mid-range', NOW());
                    INSERT INTO instruments.instrument_runtime
                        (instrument_id, gate_state, gate_reason, authority_epoch, host_generation, connection_generation, requires_operator_confirmation, version)
                    VALUES
                        ('inst-wf-proc-1', 'Open', NULL, 1, 1, 1, false, 1);
                    INSERT INTO instruments.workstation_selection (singleton, active_instrument_id, last_instrument_id, default_instrument_id)
                    VALUES (true, 'inst-wf-proc-1', 'inst-wf-proc-1', 'inst-wf-proc-1')
                    ON CONFLICT (singleton) DO UPDATE SET
                        active_instrument_id = EXCLUDED.active_instrument_id,
                        last_instrument_id = EXCLUDED.last_instrument_id,
                        default_instrument_id = EXCLUDED.default_instrument_id;
                    """);
            }

            var gateState = new RuntimeGateState();
            gateState.MarkStartupReconciled(requiresOperatorConfirmation: false);
            gateState.NotifyCommunicationRecovered();

            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton(gateState);
            builder.Services.AddSingleton<IDeviceHostGateway>(new NoopGateway());
            builder.Services.AddSingleton<IDeviceHostInstrumentTarget, NoopTarget>();
            builder.Services.AddInstrumentsPersistence(new InstrumentsPersistenceOptions
            {
                ConnectionString = connectionString,
                DefaultDeviceHostId = "host-wf",
                DefaultInstrumentId = "inst-wf-proc-1",
                DefaultInstrumentModel = "GA",
                DefaultInstrumentSerialNumber = "SIM-WF-001",
                UseManagedInstrumentSelection = true,
                TransportMode = "uds",
            });
            builder.Services.AddMethodsModule();
            builder.Services.AddMethodsPersistence(new MethodsPersistenceOptions
            {
                ConnectionString = connectionString,
            });
            builder.Services.AddSingleton<IMethodRevisionLookupPort, MethodRevisionLookupPortAdapter>();
            builder.Services.AddSamplesPersistence(new SamplesPersistenceOptions
            {
                ConnectionString = connectionString,
            });
            builder.Services.AddScientificDataModule();
            builder.Services.AddScientificDataManagedStorage(new ManagedStorageOptions
            {
                ConnectionString = connectionString,
                StorageRoot = storageRoot,
            }, allowDevelopmentUnverifiedWindowsPublication: true);
            builder.Services.AddServerIntegration();
            builder.Services.AddMeasurementPersistence(
                new MeasurementPersistenceOptions { ConnectionString = connectionString, DefaultInstrumentId = "inst-wf-proc-1" },
                new MeasurementAdvancementOptions { EnableBackgroundWorker = false });
            builder.Services.AddScientificProcessingPersistence(new ScientificProcessingPersistenceOptions
            {
                ConnectionString = connectionString,
            });
            builder.Services.AddCalculationArtifactStorage(new CalculationArtifactStorageOptions
            {
                ConnectionString = connectionString,
            });
            builder.Services.AddSingleton<ICalculationSpectrumSource, ManagedCalculationSpectrumSource>();
            builder.Services.AddSingleton<ICalculationArtifactStore, ManagedCalculationArtifactStore>();
            builder.Services.AddSingleton<IWorkflowDependencyLookup, WorkflowDependencyLookupAdapter>();
            builder.Services.AddSingleton<IWorkflowFormulaValidator, WorkflowFormulaAdapter>();
            builder.Services.AddSingleton<IWorkflowSampleInputStore, WorkflowSampleInputStoreAdapter>();
            builder.Services.AddWorkflowPersistence(new WorkflowPersistenceOptions
            {
                ConnectionString = connectionString,
            });
            builder.Services.AddSingleton<IWorkflowMethodReferenceReader, WorkflowMethodReferenceReaderAdapter>();
            builder.Services.AddSingleton<IMethodInstrumentCatalog, MethodInstrumentCatalogAdapter>();
            builder.Services.AddSingleton<WorkflowScanCoordinator>();

            var app = builder.Build();
            await app.Services.GetRequiredService<IWorkstationInstrumentService>().InitializeAsync(CancellationToken.None);
            app.Use((context, next) =>
            {
                var identity = new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, "wf-proc-admin"), new Claim(ClaimTypes.Role, "MethodLibraryAdministrator")],
                    "SyntheticTest");
                context.User = new ClaimsPrincipal(identity);
                return next(context);
            });
            app.MapSamplesApi();
            app.MapWorkflowApi();
            app.MapWorkflowRunApi();
            app.MapAcquisitionApi();
            app.MapMethodApi();
            app.MapInstrumentApi();
            await app.StartAsync();
            return new ProcessingBindingFixture(tempDir, app);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private sealed class NoopTarget : IDeviceHostInstrumentTarget
    {
        public Task<(DeviceHardwareIdentity? Identity, string? Detail)> TestConnectionAsync(string host, int port, CancellationToken cancellationToken) =>
            Task.FromResult<(DeviceHardwareIdentity?, string?)>((null, null));
        public Task<RebuildInstrumentSessionResult> ChangeTargetAsync(RegisteredInstrument? target, long authorityEpoch, bool recoverTarget, CancellationToken cancellationToken) =>
            Task.FromResult(new RebuildInstrumentSessionResult(true, true, "cs-1", 1, InstrumentLinkState.Connected, null));
    }

    private sealed class NoopGateway : IDeviceHostGateway
    {
        public DeviceHostSessionSnapshot GetSessionSnapshot() => new(
            DeviceHostId: "host-wf", HostSessionId: "hs-1", HostGeneration: 1,
            ConnectionSessionId: "cs-1", ConnectionGeneration: 1, AccessGeneration: 1, AuthorityEpoch: 1,
            ControlStreamConnected: true, SpectrumStreamConnected: true, ControlConnectionId: "ctrl-1", SpectrumConnectionId: "spec-1",
            CanAcceptNewOrdinaryWork: true, RequiresReconciliation: false, RequiresOperatorConfirmation: false,
            HardwareIdentity: new DeviceHardwareIdentity("SIM-WF-001", "GA", "0.4.5.18", "1.0"),
            LastGateReason: null, AccessSessionId: "as-1",
            InstrumentLinkState: InstrumentLinkState.Connected, InstrumentState: "Idle", InstrumentErrorCode: 0,
            CanExecuteNewScan: true, BlockingReasons: [], SelectedInstrumentId: "inst-wf-proc-1");
        public Task<DeviceHostLiveSessionState> QueryHostSessionStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeviceHostLiveSessionState(true, true, 0, null));
        public Task<DeviceCommandDispatchResult> DispatchPassiveScanAsync(PassiveScanCommandRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<DeviceCommandDispatchResult> DispatchAutoZeroAsync(AutoZeroCommandRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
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
