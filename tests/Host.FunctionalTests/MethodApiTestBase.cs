using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace FlowPilot.Tests.Host;

public abstract class MethodApiTestBase
{
    protected const string MethodsUrl = "/api/methods";
    protected const string RevisionsUrl = "/api/methods/revisions";
    protected const string CapabilitiesUrl = "/api/methods/capabilities/lambda35-peak";
    protected const string ScratchSpectrumUrl = "/api/methods/equation-spectrum-preview";
    protected const string PreparationHeader = "X-FlowPilot-Quant-Preparation";
    protected const string PreparationModePath = "configuration.sampleTemplate.preparationMode";
    protected const string PreparationUnsupported = "MethodPreparationClientUnsupported";
    protected const string DilutionHeader = "X-FlowPilot-Quant-Dilution";
    protected const string ManualDormantCopyHeader = "X-FlowPilot-Manual-Dormant-Copy";
    protected const string PreparedSampleSaveAsHeader = "X-FlowPilot-Prepared-Sample-Save-As";

    protected static ClaimsPrincipal FolderAdmin() => new(new ClaimsIdentity([
        new Claim(ClaimTypes.NameIdentifier, "method-admin-subject"),
        new Claim(ClaimTypes.Name, "Methods administrator"),
        new Claim(ClaimTypes.Role, "MethodLibraryAdministrator"),
    ], "FunctionalTest"));

    protected static string? FolderDeleteAcceptanceSkip =>
        Environment.GetEnvironmentVariable("FLOWPILOT_POSTGRES_ACCEPTANCE") == "1" &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES"))
            ? null : "Run the isolated PostgreSQL acceptance lane for folder reassignment.";

    protected sealed class FolderDeleteAcceptanceFactAttribute : FactAttribute
    {
        public FolderDeleteAcceptanceFactAttribute() => Skip = FolderDeleteAcceptanceSkip;
    }

    protected sealed class FolderDeleteAcceptanceTheoryAttribute : TheoryAttribute
    {
        public FolderDeleteAcceptanceTheoryAttribute() => Skip = FolderDeleteAcceptanceSkip;
    }

    protected static string GuardedFolderDeleteTestConnection()
    {
        var connectionString = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES")!;
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Equal("127.0.0.1", settings.Host);
        Assert.InRange(settings.Port, 1025, 65535);
        Assert.NotEqual(55432, settings.Port);
        Assert.Matches("^fp_accept_[a-f0-9]{24}(_isolated)?$", settings.Database!);
        Assert.Matches("^fp_accept_[a-f0-9]{24}$", settings.Username!);
        Assert.True(settings.Database == settings.Username || settings.Database == settings.Username + "_isolated");
        return connectionString;
    }

    protected static string FolderUrl(Guid folderId) => $"{MethodsUrl}/folders/{folderId}";
    protected static async Task<Guid> CreateTestFolder(HttpClient client, string name, Guid? parentFolderId = null)
    {
        using var response = await client.PostAsJsonAsync(MethodsUrl + "/folders", new { name, parentFolderId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MethodFolderSummary>())!.FolderId;
    }

    protected static async Task<Guid> CreateTestFolderMethod(HttpClient client, Guid? folderId)
    {
        using var response = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Method for deletion test", folderId, configuration = MethodTestBody.Scan(ValidParameters()),
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
    }

    protected static async Task<Guid?> ReadMethodFolder(HttpClient client, Guid methodId) =>
        (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{methodId}"))!["folderId"]?.GetValue<Guid>();

    protected static async Task<MethodFolderDeleteImpact> ReadDeleteImpact(HttpClient client, Guid folderId) =>
        (await client.GetFromJsonAsync<MethodFolderDeleteImpact>(FolderUrl(folderId) + "/deletion-preview"))!;

    protected static async Task<HttpResponseMessage> DeleteFolder(HttpClient client, Guid folderId, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, FolderUrl(folderId)) { Content = JsonContent.Create(body) };
        return await client.SendAsync(request);
    }

    protected static async Task AssertCode(HttpStatusCode status, string code, Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
    }

    protected static JsonObject ValidParameters() => new()
    {
        ["startWavelengthNm"] = 600,
        ["endWavelengthNm"] = 400,
        ["intervalNm"] = 1.0,
        ["scanSpeedCode"] = 7,
        ["measurementMode"] = "Absorbance",
        ["slitBandwidthNm"] = 2.0,
        ["uvLampEnabled"] = true,
        ["visibleLampEnabled"] = true,
        ["lampSwitchWavelengthNm"] = 340,
    };

    protected sealed class MethodApiFixture : IAsyncDisposable
    {
        private readonly string _schema;
        private readonly bool _ownsSchema;
        private readonly string _connectionString;
        private readonly WebApplication _app;

        public IMethodQueries Queries => _app.Services.GetRequiredService<IMethodQueries>();
        public IMethodDrafts Drafts => _app.Services.GetRequiredService<IMethodDrafts>();
        public IMethodArchive Archive => _app.Services.GetRequiredService<IMethodArchive>();
        public IMethodLibrary Library => _app.Services.GetRequiredService<IMethodLibrary>();

        public async Task SetLifecycleAsync(Guid id, string status, int version)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            Assert.Equal(1, await connection.ExecuteAsync($"""
                UPDATE {_schema}.methods SET lifecycle_status = @status, method_version = @version
                WHERE method_id = @id;
                """, new { id, status, version }));
        }

        private MethodApiFixture(string connectionString, bool oneConnection, string? reopenSchema = null, ClaimsPrincipal? trustedUser = null)
        {
            _schema = reopenSchema ?? "methods_test_" + Guid.NewGuid().ToString("N");
            _ownsSchema = reopenSchema is null;
            _connectionString = connectionString;
            var settings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _schema, Pooling = oneConnection, ApplicationName = _schema };
            if (oneConnection)
            {
                settings.MaxPoolSize = 1;
                settings.Timeout = 5;
            }
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddMethodsModule();
            builder.Services.AddScientificProcessingModule();
            builder.Services.AddFlowPilotOpenApi();
            builder.Services.AddSingleton<IWorkflowMethodReferenceReader, EmptyWorkflowMethodReferenceReader>();
            builder.Services.AddSingleton<IMethodInstrumentCatalog, FlowPilot.Server.Integration.MethodInstrumentCatalogAdapter>();
            builder.Services.AddMethodsPersistence(new MethodsPersistenceOptions
            {
                ConnectionString = settings.ConnectionString,
            });
            _app = builder.Build();
            // Synthetic identity at the test boundary; production continues to use its principal.
            _app.Use(async (context, next) =>
            {
                if (trustedUser is not null)
                    context.User = trustedUser;
                else if (context.Request.Headers.TryGetValue("X-Test-Publisher", out var publisher))
                    context.User = CreateTestPrincipal(publisher.ToString());
                await next(context);
            });
            _app.MapMethodApi();
        }

        private static ClaimsPrincipal CreateTestPrincipal(string scenario)
        {
            var anonymous = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "untrusted-id")]);
            var later = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "other-authenticated-id")], "TestPublisher");
            return scenario switch
            {
                "anonymous-claims" => new ClaimsPrincipal(anonymous),
                "mixed" => new ClaimsPrincipal([anonymous, new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, "verified-primary-id")], "TestPublisher"), later]),
                "display-only" => new ClaimsPrincipal([anonymous, new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, " "), new Claim(ClaimTypes.Name, "verified-primary-name")],
                    "TestPublisher"), later]),
                "blank" => new ClaimsPrincipal([anonymous, new ClaimsIdentity(
                    [new Claim(ClaimTypes.Name, " ")], "TestPublisher"), later]),
                "tenant-a" => ReceiptPrincipal("issuer-a", "shared-subject", "First display"),
                "tenant-a-renamed" => ReceiptPrincipal("issuer-a", "shared-subject", "Renamed display"),
                "tenant-a-matching-alias" => ReceiptPrincipal("issuer-a", "shared-subject", "verified-primary-name"),
                "tenant-b" => ReceiptPrincipal("issuer-b", "shared-subject", "First display"),
                "tenant-a-other" => ReceiptPrincipal("issuer-a", "other-subject", "First display"),
                _ => new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, scenario)], "TestPublisher")),
            };
        }

        private static ClaimsPrincipal ReceiptPrincipal(string issuer, string subject, string display) =>
            new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, subject, ClaimValueTypes.String, issuer),
                new Claim(ClaimTypes.Name, display)], "TestPublisher"));

        public Task BlockNewDraftVersionsAsync(bool blocked) => ExecuteAsync($"""
            ALTER TABLE {_schema}.method_drafts
                {(blocked ? "ADD CONSTRAINT test_refuse_new_draft CHECK (false) NOT VALID" : "DROP CONSTRAINT test_refuse_new_draft")};
            """);

        public async Task MarkHistoricalDisplayReceiptsAsync(Guid requestId, string display)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            var rows = await connection.ExecuteAsync($"""
                UPDATE {_schema}.method_create_receipts
                    SET create_request = jsonb_set(create_request, ARRAY['actor'], to_jsonb(CAST(@Display AS text)))
                    WHERE create_request_id = @RequestId AND create_issuer IS NULL;
                UPDATE {_schema}.method_publish_receipts
                    SET actor_key = 'principal:' || @Display
                    WHERE request_id = @RequestId AND actor_key = 'anonymous';
                """, new { RequestId = requestId, Display = display });
            Assert.Equal(2, rows);
        }

        public async Task SetReceiptInsertFailureAsync(bool fail)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.ExecuteAsync($"""
                ALTER TABLE {_schema}.method_publish_receipts
                    {(fail ? "ADD CONSTRAINT test_refuse_receipt CHECK (false) NOT VALID" : "DROP CONSTRAINT test_refuse_receipt")};
                """);
        }

        public Task StopAsync() => _app.StopAsync();

        public async Task<MethodApiFixture> ReopenAsync(ClaimsPrincipal? trustedUser = null)
        {
            var reopened = new MethodApiFixture(_connectionString, oneConnection: false, reopenSchema: _schema, trustedUser: trustedUser);
            await reopened._app.StartAsync();
            return reopened;
        }

        public async Task BlockFolderDeletionAsync(Guid folderId)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.ExecuteAsync($"""
                CREATE TABLE {_schema}.test_retains_folder (folder_id uuid REFERENCES {_schema}.method_folders(folder_id));
                INSERT INTO {_schema}.test_retains_folder VALUES (@FolderId);
                """, new { FolderId = folderId });
        }

        public async Task<HttpResponseMessage[]> RaceWritesAsync(
            string lockSql, Func<CancellationToken, Task<HttpResponseMessage>> first, Func<CancellationToken, Task<HttpResponseMessage>> second)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var ct = timeout.Token;
            await using var blocker = new NpgsqlConnection(_connectionString);
            await blocker.OpenAsync(ct);
            await using var tx = await blocker.BeginTransactionAsync(ct);
            await blocker.ExecuteAsync(new CommandDefinition(lockSql.Replace("methods.", _schema + ".", StringComparison.Ordinal),
                transaction: tx, cancellationToken: ct));

            var one = first(ct);
            var two = second(ct);
            await using var observer = new NpgsqlConnection(_connectionString);
            await observer.OpenAsync(ct);
            while (await observer.QuerySingleAsync<int>(new CommandDefinition("""
                SELECT count(*)::int FROM pg_stat_activity
                WHERE datname = current_database() AND application_name = @App AND wait_event_type = 'Lock';
                """, new { App = _schema }, cancellationToken: ct)) < 2)
            {
                if (one.IsCompleted || two.IsCompleted)
                    throw new InvalidOperationException("A request ended before both PostgreSQL writes waited on the lock.");
                await Task.Delay(20, ct);
            }
            await tx.CommitAsync(ct);
            return await Task.WhenAll(one, two);
        }

        public HttpClient CreateClient() => _app.GetTestClient();

        public async Task<(int Revisions, int Receipts)> CountPublicationRowsAsync(Guid methodId)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            return await connection.QuerySingleAsync<(int, int)>($"""
                SELECT (SELECT count(*)::int FROM {_schema}.method_revisions WHERE method_id = @MethodId),
                       (SELECT count(*)::int FROM {_schema}.method_publish_receipts WHERE method_id = @MethodId);
                """, new { MethodId = methodId });
        }

        public async Task<string> ReadCreateReceiptAsync(Guid methodId)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            return await connection.QuerySingleAsync<string>($"""
                SELECT create_request::text || create_response::text
                FROM {_schema}.method_create_receipts WHERE (create_response->>'methodId')::uuid = @MethodId;
                """, new { MethodId = methodId });
        }

        public async Task<IReadOnlyList<(long Version, string Configuration)>> ReadDraftVersionsAsync(Guid methodId)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            return (await connection.QueryAsync<(long, string)>($"""
                SELECT draft_version, configuration::text
                FROM {_schema}.method_drafts
                WHERE method_id = @MethodId ORDER BY draft_version;
                """, new { MethodId = methodId })).ToArray();
        }

        public static async Task<MethodApiFixture> StartAsync(
            string connectionString, bool oneConnection = false, Func<NpgsqlConnection, Task>? seedCurrentDraft = null,
            ClaimsPrincipal? trustedUser = null)
        {
            var fixture = new MethodApiFixture(connectionString, oneConnection, trustedUser: trustedUser);
            try
            {
                var assembly = typeof(MethodEndpoints).Assembly;
                foreach (var file in new[] { "0002_methods.sql" })
                {
                    var migration = Assert.Single(assembly.GetManifestResourceNames(),
                        name => name.EndsWith($".Persistence.Migrations.{file}", StringComparison.Ordinal));
                    using var stream = assembly.GetManifestResourceStream(migration)!;
                    using var reader = new StreamReader(stream);
                    var sql = (await reader.ReadToEndAsync())
                        .Replace("SCHEMA methods;", $"SCHEMA {fixture._schema};", StringComparison.Ordinal)
                        .Replace("methods.", fixture._schema + ".", StringComparison.Ordinal);
                    await fixture.ExecuteAsync(sql);
                    if (seedCurrentDraft is not null)
                    {
                        var legacySettings = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = fixture._schema, Pooling = false };
                        await using var legacyConnection = new NpgsqlConnection(legacySettings.ConnectionString);
                        await legacyConnection.OpenAsync();
                        await seedCurrentDraft(legacyConnection);
                    }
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
            if (_ownsSchema)
                await ExecuteAsync($"DROP SCHEMA IF EXISTS {_schema} CASCADE;");
        }

        private async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync();
            await connection.ExecuteAsync(sql);
        }
    }

    protected static HttpClient ReceiptClient(MethodApiFixture fixture, string scenario)
    {
        var client = fixture.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Publisher", scenario);
        return client;
    }

    protected static JsonObject ProcessingStep(string type, Guid id, params Guid[] dependsOn)
    {
        var step = new JsonObject
        {
            ["id"] = id,
            ["type"] = type,
            ["enabled"] = true,
            ["dependsOn"] = JsonSerializer.SerializeToNode(dependsOn),
            ["parameters"] = new JsonObject(),
        };
        if (type == "Equation") step["name"] = type;
        return step;
    }

    protected static JsonObject WithProcessing(JsonObject configuration, JsonArray pre, JsonArray? post = null)
    {
        configuration["processing"] = new JsonObject
        {
            ["preProcessChain"] = pre,
            ["postProcessChain"] = post ?? new JsonArray(),
        };
        return configuration;
    }

    protected static JsonObject ProcessingScan() =>
        JsonSerializer.SerializeToNode(MethodTestBody.Scan(), new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();

    protected static JsonObject SamplerSettings() => new()
    {
        ["enabled"] = true, ["model"] = "S23", ["trayPositions"] = 96, ["autozeroPosition"] = 1,
        ["probeDepthMm"] = 152m, ["flush"] = false, ["fillSeconds"] = 0m, ["purgeSeconds"] = 9999m,
        ["delaySeconds"] = 2m, ["description"] = "offline fixture",
    };

    protected static JsonObject DissolvedInput(string? weight, string? volume) => new()
    {
        ["weightMg"] = weight, ["preparationVolumeMl"] = volume,
    };

    protected static JsonObject DissolvedConfiguration(bool discrete, out Guid firstId, out Guid secondId)
    {
        var first = Std("77.000", "0.500");
        var second = Std("154.000", "1.000");
        firstId = first.RowId;
        secondId = second.RowId;
        var config = JsonSerializer.SerializeToNode(CalibrationConfig([first, second]))!.AsObject();
        config["analyticalWavelengthNm"] = 260;
        if (discrete)
        {
            config["methodType"] = "WavelengthQuant";
            config.Remove("acquisition");
            config.Remove("analyticalWavelengthNm");
            var firstWavelength = Guid.NewGuid();
            config["analyticalWavelengthId"] = firstWavelength;
            config["wavelengths"] = new JsonArray(
                new JsonObject { ["id"] = firstWavelength, ["wavelengthNm"] = 562 },
                new JsonObject { ["id"] = Guid.NewGuid(), ["wavelengthNm"] = 650 });
        }
        config["quant"] = new JsonObject
        {
            ["componentName"] = "Synthetic analyte", ["concentrationUnit"] = "mg/mL",
            ["ordinateMode"] = "Wavelength", ["baselineMode"] = "None",
        };
        if (!discrete) config["quant"]!["signalStartNm"] = "260";
        var sample = config["sampleTemplate"]!;
        sample["preparationMode"] = "DissolvedSolid";
        sample["rows"]![0]!["dissolvedSolid"] = DissolvedInput("0010.0000", "5.00");
        sample["rows"]![1]!["dissolvedSolid"] = DissolvedInput("20.0000", "5.0000");
        return config;
    }

    protected static async Task<JsonObject> ReadPreparationAsync(HttpClient client, JsonNode configuration, bool valid = true)
    {
        using var response = await client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Synthetic preparation preview", configuration });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(valid == result["isValid"]!.GetValue<bool>(), result.ToJsonString());
        return result;
    }

    protected static void AssertIssue(JsonObject result, string code, string path) =>
        Assert.Contains(result["issues"]!.AsArray(), issue => (string?)issue!["code"] == code && (string?)issue["field"] == path);

    protected static void EnableDilution(HttpClient client)
    {
        client.DefaultRequestHeaders.Add(PreparationHeader, "1");
        client.DefaultRequestHeaders.Add(DilutionHeader, "1");
    }

    protected static JsonObject DilutionInput(string? aliquot, string? final) => new()
    {
        ["aliquotVolumeMl"] = aliquot, ["finalVolumeMl"] = final,
    };

    protected static JsonObject DilutedConfiguration(bool discrete, out Guid firstId, out Guid secondId)
    {
        var config = DissolvedConfiguration(discrete, out firstId, out secondId);
        var template = config["sampleTemplate"]!;
        template["preparationMode"] = "DissolvedAndDilution";
        template["rows"]![0]!["dissolvedSolid"]!["dilution"] = DilutionInput("002.50000", "5.0000");
        template["rows"]![1]!["dissolvedSolid"]!["dilution"] = DilutionInput("2.5", "5.0");
        return config;
    }

    protected static object QuantConfig(decimal start = 200, decimal end = 400, decimal interval = 1,
        decimal speed = 480, decimal analytical = 255, object? quant = null)
    {
        var type = new { methodType = "ScanningQuant", schemaVersion = 1, instrumentModel = "Lambda 365+" };
        var acquisition = new { startWavelengthNm = start, endWavelengthNm = end, intervalNm = interval, speedNmPerMin = speed };
        return quant is null
            ? new { type.methodType, type.schemaVersion, type.instrumentModel, acquisition, analyticalWavelengthNm = analytical }
            : new { type.methodType, type.schemaVersion, type.instrumentModel, acquisition, analyticalWavelengthNm = analytical, quant };
    }

    protected sealed record CalStandard(Guid RowId, string Concentration, string? Response, bool Excluded = false);

    protected static object CalibrationConfig(CalStandard[] standards, string type = "MultiStandard", string curveType = "Linear",
        bool forceZero = false, string? standardLevel = null, string factor = "50", string slope = "1", string intercept = "0",
        int recalDays = 7, string r2Limit = "0.995", string standardTolerance = "5", string controlTolerance = "10",
        bool checkR2 = true, Guid? substituteResponseId = null, bool duplicateResponse = false)
    {
        var entries = standards.Select((row, i) => new {
            rowId = i == 0 && substituteResponseId.HasValue ? substituteResponseId.Value : row.RowId, response = row.Response, excluded = row.Excluded,
        }).ToList();
        if (duplicateResponse) entries.Add(entries[0]);
        return new {
            methodType = "ScanningQuant", schemaVersion = 1, instrumentModel = "Lambda 365+",
            acquisition = new { startWavelengthNm = 200, endWavelengthNm = 400, intervalNm = 1, speedNmPerMin = 480 },
            analyticalWavelengthNm = 255,
            sampleTemplate = new { rows = standards.Select((row, i) => new {
                id = row.RowId, sampleId = "STD_" + (i + 1), type = "Standard", concentration = row.Concentration, values = new { }
            }), columns = Array.Empty<object>() },
            calibration = new {
                type, curveType, forceZero, factor, slope, intercept, forceRecalibration = true, recalDays,
                checkR2, r2Limit, checkStandardTolerance = true, standardTolerance, checkControlTolerance = true,
                controlTolerance, allowExtrapolation = false, standardLevel, standards = entries,
            },
        };
    }

    protected static CalStandard Std(string concentration, string? response, bool excluded = false) =>
        new(Guid.NewGuid(), concentration, response, excluded);

    protected static Task<HttpResponseMessage> ValidateCalibrationAsync(HttpClient client, object configuration) =>
        client.PostAsJsonAsync(MethodsUrl + "/validate", new { name = "Calibration draft", configuration });

    protected static async Task<JsonObject> ReadCalibrationAsync(HttpClient client, object configuration)
    {
        using var response = await ValidateCalibrationAsync(client, configuration);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(body["isValid"]!.GetValue<bool>());
        return (JsonObject)body["calibrationPreview"]!;
    }

    protected static void Coefficients(JsonObject preview, params double[] expected)
    {
        Assert.Equal("Ready", preview["status"]!.GetValue<string>());
        var values = preview["coefficients"]!.AsArray().Select(node => node!.GetValue<double>()).ToArray();
        Assert.Equal(expected.Length, values.Length);
        for (var i = 0; i < expected.Length; i++) Assert.Equal(expected[i], values[i], 10);
        Assert.Equal(101, preview["curve"]!.AsArray().Count);
    }

    protected static JsonObject DiscreteQuantConfig(DiscreteQuantRow[] rows, Guid primary, object? quant = null, object? calibration = null)
    {
        var configuration = new JsonObject {
            ["methodType"] = "WavelengthQuant", ["schemaVersion"] = 1, ["instrumentModel"] = "Lambda 365+",
            ["wavelengths"] = JsonSerializer.SerializeToNode(rows, JsonSerializerOptions.Web),
            ["analyticalWavelengthId"] = primary,
        };
        if (quant is not null) configuration["quant"] = JsonSerializer.SerializeToNode(quant, JsonSerializerOptions.Web);
        if (calibration is not null)
        {
            var shared = JsonSerializer.SerializeToNode(calibration, JsonSerializerOptions.Web)!;
            configuration["sampleTemplate"] = shared["sampleTemplate"]?.DeepClone();
            configuration["calibration"] = shared["calibration"]?.DeepClone();
        }
        return configuration;
    }

    protected sealed record DiscreteQuantRow(Guid Id, decimal WavelengthNm);

    protected static object Bindings(Guid? end = null, Guid? baseline1 = null, Guid? baseline2 = null,
        string ordinate = "Wavelength", string baseline = "None") => new {
        componentName = "BSA Protein", concentrationUnit = "mg/mL", ordinateMode = ordinate, baselineMode = baseline,
        signalEndWavelengthId = end, basePoint1WavelengthId = baseline1, basePoint2WavelengthId = baseline2,
    };
}
