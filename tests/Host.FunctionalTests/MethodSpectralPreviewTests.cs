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

        // Exercise F5 on the same guarded fresh database and owner serialization as F4.
        var (referenceAcquisition, referenceArtifact) = await SealReferenceAsync(
            app.Services.GetRequiredService<IManagedSpectrumStorage>(), countConnection);
        var referenceBytes = await client.GetByteArrayAsync($"/api/acquisitions/{referenceAcquisition:D}/sp");
        var info = (await client.GetFromJsonAsync<JsonObject>($"/api/acquisitions/{referenceAcquisition:D}/artifact-info"))!;
        Assert.Equal(referenceArtifact.ContentSha256, info["contentSha256"]!.GetValue<string>());
        var referenceStepId = Guid.NewGuid();
        var pin = new Dictionary<string, string>
        {
            ["referenceAcquisitionId"] = referenceAcquisition.ToString("D"),
            ["referenceArtifactId"] = referenceArtifact.ArtifactId.ToString("D"),
            ["referenceFormatId"] = referenceArtifact.FormatId,
            ["referenceSha256"] = referenceArtifact.ContentSha256.ToLowerInvariant(),
            ["factor"] = "2",
        };
        var referenceConfig = JsonSerializer.SerializeToNode(MethodTestBody.Scan(), JsonOptions)!.AsObject();
        referenceConfig["processing"] = JsonSerializer.SerializeToNode(new
        {
            preProcessChain = new[] { Step(referenceStepId, "Difference", [], pin) },
            postProcessChain = Array.Empty<object>(),
        }, JsonOptions);
        using var pinned = await client.PostAsJsonAsync("/api/methods", new
        {
            requestId = Guid.NewGuid(), name = "Saved reference difference", configuration = referenceConfig,
        });
        Assert.Equal(HttpStatusCode.Created, pinned.StatusCode);
        var pinnedDetail = (await pinned.Content.ReadFromJsonAsync<JsonObject>())!;
        var referenceMethodId = pinnedDetail["methodId"]!.GetValue<Guid>();
        var referenceRevision = pinnedDetail["processingRevision"]!.GetValue<string>();
        var beforeReference = await ReadPreviewAsync(client, referenceConfig["processing"]!["preProcessChain"]);
        Assert.Null(beforeReference["issue"]);
        var evidence = Assert.Single(beforeReference["references"]!.AsArray())!;
        Assert.Equal(referenceArtifact.ArtifactId, evidence["artifactId"]!.GetValue<Guid>());
        Assert.Equal(referenceAcquisition, evidence["acquisitionId"]!.GetValue<Guid>());
        Assert.Equal(pin["referenceSha256"], evidence["contentSha256"]!.GetValue<string>());
        Assert.Equal(2d, evidence["differenceFactor"]!.GetValue<double>());
        var actualRaw = beforeReference["raw"]!.AsArray();
        var actualOutput = beforeReference["output"]!.AsArray();
        Assert.Equal(actualRaw.Count, actualOutput.Count);
        for (var i = 0; i < actualRaw.Count; i++)
        {
            Assert.Equal(actualRaw[i]!["x"]!.GetValue<double>(), actualOutput[i]!["x"]!.GetValue<double>());
            Assert.Equal(Math.Round(actualRaw[i]!["y"]!.GetValue<double>() - 1, 5, MidpointRounding.AwayFromZero),
                actualOutput[i]!["y"]!.GetValue<double>());
        }

        await AssertReferenceFailureAsync(client, new() { ["factor"] = "2" }, "PreviewReferenceRequired");
        await AssertReferenceFailureAsync(client, new(pin) { ["referenceSha256"] = new string('0', 64) }, "PreviewReferenceChanged");
        await AssertReferenceFailureAsync(client, new(pin) { ["referenceAcquisitionId"] = Guid.NewGuid().ToString("D") }, "PreviewReferenceUnavailable");
        await AssertReferenceFailureAsync(client, new(pin) { ["referenceArtifactId"] = artifact.ArtifactId.ToString("D") }, "PreviewReferenceChanged");
        // F6 uses an independent recorded source verification and keeps the peak snapshot at its own step.
        var transformId = Guid.NewGuid();
        var peakId = Guid.NewGuid();
        var regrid = Step(transformId, "Interpolate", [], new()
            { ["start"] = "500.000049", ["end"] = "519.999951", ["delta"] = "0.5" });
        var transformSteps = new[]
        {
            regrid,
            Step(peakId, "PeakTable", [transformId], new() {
                ["start"] = "505", ["end"] = "515", ["threshold"] = "0.1", ["peaks"] = "true", ["bases"] = "true",
                ["refinePosition"] = "false", ["topCount"] = "10", ["xDecimals"] = "4", ["yDecimals"] = "5" }),
            Step(Guid.NewGuid(), "ConvertX", [peakId], new() { ["unit"] = "um", ["delta"] = "0.001" }),
            Step(Guid.NewGuid(), "ConvertY", [], new() { ["unit"] = "%T" }),
        };
        var transformConfig = JsonSerializer.SerializeToNode(MethodTestBody.Scan(), JsonOptions)!.AsObject();
        transformConfig["acquisition"]!["startWavelengthNm"] = 520;
        transformConfig["acquisition"]!["endWavelengthNm"] = 500;
        transformConfig["processing"] = JsonSerializer.SerializeToNode(new
        {
            preProcessChain = transformSteps, postProcessChain = Array.Empty<object>(),
        }, JsonOptions);
        using var transformSaved = await client.PostAsJsonAsync("/api/methods", new
        {
            requestId = Guid.NewGuid(), name = "Saved transforms and a peak snapshot", configuration = transformConfig,
        });
        Assert.True(transformSaved.StatusCode == HttpStatusCode.Created, await transformSaved.Content.ReadAsStringAsync());
        var transformDetail = (await transformSaved.Content.ReadFromJsonAsync<JsonObject>())!;
        var transformMethodId = transformDetail["methodId"]!.GetValue<Guid>();
        var transformRevision = transformDetail["processingRevision"]!.GetValue<string>();
        using var publication = await client.PostAsJsonAsync($"/api/methods/{transformMethodId:D}/revisions", new
            { expectedDraftVersion = 1, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, publication.StatusCode);

        var beforeTransform = await ReadPreviewAsync(client, transformSteps);
        Assert.Null(beforeTransform["issue"]);
        Assert.Null(beforeTransform["references"]);
        Assert.Equal("nm", beforeTransform["xUnit"]!.GetValue<string>());
        Assert.Equal("A", beforeTransform["yUnit"]!.GetValue<string>());
        Assert.Equal("um", beforeTransform["transformOutput"]!["xUnit"]!.GetValue<string>());
        Assert.Equal("%T", beforeTransform["transformOutput"]!["yUnit"]!.GetValue<string>());
        Assert.False(beforeTransform["rawOverlayCompatible"]!.GetValue<bool>());
        Assert.True(beforeTransform["transformOutput"]!["derivedGrid"]!.GetValue<bool>());
        Assert.Equal(500.000049 / 1000, beforeTransform["output"]![0]!["x"]!.GetValue<double>());
        Assert.Equal(519.999951 / 1000, beforeTransform["output"]!.AsArray().Last()!["x"]!.GetValue<double>());
        Assert.True(JsonNode.DeepEquals(originalPreview["raw"], beforeTransform["raw"]));
        var peakAtStep = beforeTransform["peakTable"]!;
        Assert.Equal("nm", peakAtStep["basis"]!["xUnit"]!.GetValue<string>());
        Assert.Equal("A", peakAtStep["basis"]!["yUnit"]!.GetValue<string>());
        Assert.Equal(peakId, peakAtStep["stepId"]!.GetValue<Guid>());
        Assert.False(peakAtStep["canHighlight"]!.GetValue<bool>());
        Assert.NotEmpty(peakAtStep["rows"]!.AsArray());
        var peakPrefix = await ReadPreviewAsync(client, transformSteps, throughStepId: peakId);
        Assert.True(peakPrefix["peakTable"]!["canHighlight"]!.GetValue<bool>());
        Assert.True(JsonNode.DeepEquals(peakAtStep["rows"], peakPrefix["peakTable"]!["rows"]));
        foreach (var row in peakPrefix["peakTable"]!["rows"]!.AsArray())
        {
            Assert.Equal("CurrentGridPoint", row!["position"]!.GetValue<string>());
            Assert.Contains(peakPrefix["output"]!.AsArray(), point => JsonNode.DeepEquals(point!["x"], row["x"]) &&
                JsonNode.DeepEquals(point["y"], row["y"]));
        }

        var outsideId = Guid.NewGuid();
        var outside = await ReadPreviewAsync(client, new[] { regrid, Step(outsideId, "Interpolate", [transformId], new()
            { ["start"] = "500", ["end"] = "510", ["delta"] = "1" }) });
        Assert.Equal("PreviewTransformExtrapolation", outside["issue"]!["code"]!.GetValue<string>());
        Assert.Equal(outsideId, outside["issue"]!["stepId"]!.GetValue<Guid>());
        Assert.Null(outside["output"]);
        var ambiguous = await ReadPreviewAsync(client, new[] { Step(stepB, "Derivative", [], new() { ["width"] = "5" }), regrid });
        Assert.Equal("PreviewTransformOrderUnsupported", ambiguous["issue"]!["code"]!.GetValue<string>());
        var mixed = await ReadPreviewAsync(client, transformSteps.Append(Step(referenceStepId, "Difference", [], pin)));
        Assert.Equal("PreviewTransformOrderUnsupported", mixed["issue"]!["code"]!.GetValue<string>());
        Assert.Null(mixed["peakTable"]);

        // The real storage codec preserves IEEE nonfinite values even in an otherwise
        // correctly sealed, named Spectrum. F6 must reject before JSON sees raw values.
        foreach (var invalidPoint in new[] { new SpectrumChunkPoint(510, double.NaN), new(double.PositiveInfinity, .5) })
        {
            var (invalidSource, _) = await SealReferenceAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(),
                countConnection, [new(500, .4), invalidPoint, new(520, .6)]);
            using var invalid = await client.PostAsJsonAsync(previewPath, new { acquisitionId = invalidSource, steps = transformSteps });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
            var refusal = (await invalid.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("PreviewSpectrumIncomplete", refusal["code"]!.GetValue<string>());
            Assert.False(refusal.ContainsKey("raw"));
            Assert.False(refusal.ContainsKey("output"));
            Assert.False(refusal.ContainsKey("peakTable"));

            // Existing F4/F5 route without a transform remains unchanged: malformed X
            // already returns 422; malformed Y is returned as null with the preview issue.
            using var legacy = await client.PostAsJsonAsync(previewPath, new { acquisitionId = invalidSource, steps = new[] { steps[0] } });
            if (!double.IsFinite(invalidPoint.WavelengthNm))
                Assert.Equal(HttpStatusCode.UnprocessableEntity, legacy.StatusCode);
            else
            {
                Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);
                var legacyResult = (await legacy.Content.ReadFromJsonAsync<JsonObject>())!;
                Assert.Equal("PreviewSpectrumInputInvalid", legacyResult["issue"]!["code"]!.GetValue<string>());
                Assert.Null(legacyResult["raw"]![1]!["y"]);
                Assert.Null(legacyResult["output"]);
            }
        }

        // A non-native action can keep a legacy plot but not be relabelled as a wavelength transform source.
        await ChangeActionAsync("TimeDrive");
        try
        {
            using var mismatch = await client.PostAsJsonAsync(previewPath, new { acquisitionId, steps = transformSteps });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.StatusCode);
            Assert.Equal("PreviewTransformSourceUnavailable",
                (await mismatch.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
        }
        finally { await ChangeActionAsync("PassiveScan"); }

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
        var referenceHistory = await newClient.GetFromJsonAsync<JsonObject>(
            $"/api/methods/{referenceMethodId:D}/processing-revisions/{referenceRevision}");
        Assert.True(JsonNode.DeepEquals(referenceConfig["processing"], referenceHistory!["configuration"]));
        Assert.True(JsonNode.DeepEquals(beforeReference, await ReadPreviewAsync(newClient, referenceHistory["configuration"]!["preProcessChain"])));
        Assert.Equal(referenceBytes, await newClient.GetByteArrayAsync($"/api/acquisitions/{referenceAcquisition:D}/sp"));

        // Simulate damaged fixture contents in this isolated store and ensure no successful preview is returned.
        var referenceFile = Path.GetFullPath(Path.Combine(storageRoot, referenceArtifact.RelativePath));
        var changedBytes = referenceBytes.ToArray();
        changedBytes[^1] ^= 1;
        try
        {
            await File.WriteAllBytesAsync(referenceFile, changedBytes);
            await AssertReferenceFailureAsync(newClient, pin, "PreviewReferenceIntegrity");
        }
        finally { await File.WriteAllBytesAsync(referenceFile, referenceBytes); }
        Assert.True(JsonNode.DeepEquals(beforeReference, await ReadPreviewAsync(newClient, referenceHistory["configuration"]!["preProcessChain"])));
        Assert.Equal(rawBefore, await newClient.GetByteArrayAsync(rawPath));
        Assert.Equal(referenceBytes, await newClient.GetByteArrayAsync($"/api/acquisitions/{referenceAcquisition:D}/sp"));
        var transformHistory = await newClient.GetFromJsonAsync<JsonObject>(
            $"/api/methods/{transformMethodId:D}/processing-revisions/{transformRevision}");
        Assert.True(JsonNode.DeepEquals(transformConfig["processing"], transformHistory!["configuration"]));
        Assert.True(JsonNode.DeepEquals(beforeTransform, await ReadPreviewAsync(newClient, transformHistory["configuration"]!["preProcessChain"])));
        Assert.Equal(rawBefore, await newClient.GetByteArrayAsync(rawPath));
        Assert.Equal(formalBefore, await countConnection.ExecuteScalarAsync<int>("SELECT count(*) FROM scientific_processing.calculation_executions;"));

        async Task ChangeActionAsync(string action) => await countConnection.ExecuteAsync("""
            UPDATE measurement.acquisitions
            SET method_snapshot_json = jsonb_set(method_snapshot_json, '{actionType}', to_jsonb(CAST(@Action AS text)))
            WHERE acquisition_id = @AcquisitionId;
            """, new { AcquisitionId = acquisitionId, Action = action });

        async Task<JsonObject> ReadPreviewAsync(HttpClient host, object? sequence, Guid? throughStepId = null)
        {
            using var response = await host.PostAsJsonAsync(previewPath, new { acquisitionId, steps = sequence, throughStepId });
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        }

        async Task AssertReferenceFailureAsync(HttpClient host, Dictionary<string, string> parameters, string code)
        {
            var response = await ReadPreviewAsync(host, new[] { Step(referenceStepId, "Difference", [], parameters) });
            Assert.Equal(code, response["issue"]!["code"]!.GetValue<string>());
            Assert.Equal(referenceStepId, response["issue"]!["stepId"]!.GetValue<Guid>());
            Assert.Null(response["output"]);
            Assert.Null(response["references"]);
        }
    }

    private static async Task<(Guid AcquisitionId, ArtifactRecord Artifact)> SealReferenceAsync(
        IManagedSpectrumStorage storage, NpgsqlConnection connection, SpectrumChunkPoint[]? fixturePoints = null)
    {
        var acquisitionId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        var commitId = Guid.NewGuid();
        var label = fixturePoints is null ? "F5 recorded reference fixture" : "F6 sealed non-finite source fixture";
        SpectrumChunkPoint[] points = fixturePoints ?? [new(499, 0.5), new(521, 0.5)];
        var staged = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(commitId, operationId, "primary", 0, 0, points));
        Assert.Equal(ChunkReceiveStatus.Accepted, staged.Status);
        var sealedReference = await storage.SealAndPublishAsync(new SealAndPublishRequest(commitId, "primary", false,
            new SealSpectrumMetadata
            {
                SpectrumId = acquisitionId.ToString("D"),
                Alias = label,
                AcquisitionMetadata = new SpAcquisitionMetadata
                {
                    IsPartial = false, ReceivedPointCount = points.Length, ExpectedPointCount = points.Length,
                    InstrumentId = "inst-phoenix-1", InstrumentModel = "GA", AcquisitionId = acquisitionId.ToString("D"),
                    OperationId = operationId.ToString("D"),
                },
            }, ExpectedChunkCount: 1, ExpectedPointCount: points.Length));
        Assert.Equal(SealAndPublishStatus.Committed, sealedReference.Status);
        var artifact = sealedReference.Receipt!.Artifact;
        var snapshot = JsonSerializer.Serialize(new
        {
            startWavelengthNm = 499.0, endWavelengthNm = 521.0, intervalNm = 22.0, scanSpeedCode = 7u,
            expectedPointCount = points.Length, actionType = "PassiveScan", actionVersion = 1, semanticDigest = "f5-preview-test",
        }, JsonOptions);
        await connection.ExecuteAsync("""
            INSERT INTO measurement.acquisition_requests
                (request_id, idempotency_key, instrument_id, sample_label, method_snapshot_json, state)
            VALUES (@RequestId, @Key, 'inst-phoenix-1', @Label, @Snapshot::jsonb, 'Completed');

            INSERT INTO measurement.acquisitions
                (acquisition_id, request_id, instrument_id, operation_id, sample_label, method_snapshot_json,
                 coverage_state, received_point_count, expected_point_count, artifact_id, state)
            VALUES (@AcquisitionId, @RequestId, 'inst-phoenix-1', @OperationId, @Label, @Snapshot::jsonb,
                    'Full', @Count, @Count, @ArtifactId, 'Completed');
            """, new { AcquisitionId = acquisitionId, RequestId = requestId, OperationId = operationId, Snapshot = snapshot,
                Count = points.Length, artifact.ArtifactId, Label = label, Key = requestId.ToString("D") });
        return (acquisitionId, artifact);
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
                    InstrumentId = "inst-phoenix-1", InstrumentModel = "GA",
                    AcquisitionId = acquisitionId.ToString("D"), OperationId = opId.ToString("D"),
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
