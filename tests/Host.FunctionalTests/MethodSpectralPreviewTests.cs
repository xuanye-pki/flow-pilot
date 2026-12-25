using System.Globalization;
using System.Net;
using Dapper;
using FlowPilot.HostRuntime;
using FlowPilot.Modules.Instruments;
using FlowPilot.Modules.Instruments.Contracts;
using FlowPilot.Modules.Measurement;
using FlowPilot.Modules.Methods;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificData;
using FlowPilot.Modules.ScientificData.Contracts.SpFormat;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing;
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

        // Seal the shared F5 refusal inputs before restart; neither layer substitutes a mock reference.
        var referenceFixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "spectral-reference-preview.json")))!;
        var sharedRaw = referenceFixture["sample"]!.AsArray();
        var (sharedAcquisition, _) = await SealReferenceAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(),
            countConnection, ChunkPoints(sharedRaw), "F5 shared refusal sample", (220, 200, 10));
        var sharedRawPath = $"/api/acquisitions/{sharedAcquisition:D}/sp";
        var sharedBytes = await client.GetByteArrayAsync(sharedRawPath);
        var orderedReferences = await ExerciseOrderedReferencePreviewAsync(
            app, client, countConnection, referenceFixture, sharedAcquisition);
        var sharedRefusals = new List<(Guid StepId, string Type, string Code, Dictionary<string, string> Parameters)>();
        (Guid Id, Dictionary<string, string> Pin)? transmissionReference = null;
        foreach (var item in referenceFixture["negativeVectors"]!.AsArray())
        {
            var vector = item!;
            var parameters = vector["parameters"]!.Deserialize<Dictionary<string, string>>()!;
            if (vector["reference"] is { } input)
            {
                var (id, sealedArtifact) = await SealReferenceAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(),
                    countConnection, ChunkPoints(input["points"]!.AsArray()), $"F5 refusal {vector["name"]}",
                    xUnit: (string?)input["xUnit"] == "s" ? SpUnitType.Second : SpUnitType.Nanometer,
                    yUnit: (string?)input["yUnit"] == "%T" ? SpUnitType.PercentTransmittance : SpUnitType.Absorbance);
                parameters["referenceAcquisitionId"] = id.ToString("D");
                parameters["referenceArtifactId"] = sealedArtifact.ArtifactId.ToString("D");
                parameters["referenceFormatId"] = sealedArtifact.FormatId;
                parameters["referenceSha256"] = sealedArtifact.ContentSha256.ToLowerInvariant();
                if ((string?)input["yUnit"] == "%T") transmissionReference = (id, parameters);
            }
            sharedRefusals.Add((vector["stepId"]!.GetValue<Guid>(), (string)vector["type"]!, (string)vector["code"]!, parameters));
        }
        var (transmissionRefId, transmissionPin) = transmissionReference
            ?? throw new InvalidOperationException("Missing shared %T fixture.");
        var (transmissionId, _) = await SealReferenceAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(),
            countConnection, ChunkPoints(sharedRaw), "F5 shared %T sample", (220, 200, 10),
            yUnit: SpUnitType.PercentTransmittance);
        var transmissionPath = $"/api/acquisitions/{transmissionId:D}/sp";
        var transmissionRefPath = $"/api/acquisitions/{transmissionRefId:D}/sp";
        var transmissionBytes = await client.GetByteArrayAsync(transmissionPath);
        var transmissionRefBytes = await client.GetByteArrayAsync(transmissionRefPath);
        var transmissionSteps = new[] { Step(Guid.NewGuid(), "Arithmetic", [], transmissionPin) };
        var transmission = await ReadPreviewAsync(client, transmissionSteps, sourceId: transmissionId);
        Assert.Null(transmission["issue"]);
        Assert.Equal("%T", transmission["yUnit"]!.GetValue<string>());
        Assert.Equal(new[] { 220d, 210d, 200d }, transmission["output"]!.AsArray().Select(point => point!["x"]!.GetValue<double>()));
        Assert.Equal(new[] { 4.5d, 3d, 2.5d }, transmission["output"]!.AsArray().Select(point => point!["y"]!.GetValue<double>()));
        Assert.Equal(transmissionPin["referenceSha256"],
            Assert.Single(transmission["references"]!.AsArray())!["contentSha256"]!.GetValue<string>());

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
        Assert.Equal(HttpStatusCode.Created, publication.StatusCode);
        var publishedTransform = (await publication.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(publishedTransform["parameters"]);
        Assert.Null(publishedTransform["acquisitionType"]);
        var transformPublishedRevisionId = publishedTransform["revisionId"]!.GetValue<Guid>();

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

        // Repository replay fixture, not a measured instrument trace. The real owner seals
        // the supplied descending nm/A data as a named Spectrum for isolated HTTP coverage.
        var wineLines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "wine-analysis", "chianti-1.csv"));
        Assert.Equal("wavelength_nm,absorbance_reconstructed,absorbance_digitized", wineLines[0]);
        var winePoints = wineLines.Skip(1).Select(line =>
        {
            var fields = line.Split(',');
            return new SpectrumChunkPoint(double.Parse(fields[0], CultureInfo.InvariantCulture),
                double.Parse(fields[1], CultureInfo.InvariantCulture));
        }).ToArray();
        Assert.Equal(401, winePoints.Length);
        var (wineAcquisition, _) = await SealReferenceAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(),
            countConnection, winePoints, "Synthetic Chianti 1 replay", (780, 380, 1));
        var wineRawPath = $"/api/acquisitions/{wineAcquisition:D}/sp";
        var wineRaw = await client.GetByteArrayAsync(wineRawPath);
        var formatId = Guid.NewGuid();
        var legacyFormats = new Dictionary<string, string> {
            ["start"] = "380", ["end"] = "780", ["threshold"] = "0.1", ["peaks"] = "true", ["bases"] = "true",
            ["refinePosition"] = "false", ["topCount"] = "10", ["xDecimals"] = "1.e0", ["yDecimals"] = "4.",
        };
        var legacyWine = await ReadPreviewAsync(client, new[] { Step(formatId, "PeakTable", [], legacyFormats) }, sourceId: wineAcquisition);
        var legacyPeak = legacyWine["peakTable"]!.AsObject();
        Assert.Equal(1, legacyPeak["xDecimals"]!.GetValue<int>());
        Assert.Equal(4, legacyPeak["yDecimals"]!.GetValue<int>());
        Assert.False(legacyPeak.ContainsKey("xSignificantFigures"));
        Assert.False(legacyPeak.ContainsKey("ySignificantFigures"));

        var advancedFormats = new Dictionary<string, string>(legacyFormats)
        {
            ["xPrecisionMode"] = "SignificantFigure", ["xSignificantFigures"] = "2",
            ["yPrecisionMode"] = "DecimalPlace", ["ySignificantFigures"] = "15", ["yDecimals"] = "15",
        };
        var wineSteps = new[] { Step(formatId, "PeakTable", [], advancedFormats) };
        var wineConfig = JsonSerializer.SerializeToNode(MethodTestBody.Scan(), JsonOptions)!.AsObject();
        wineConfig["acquisition"]!["startWavelengthNm"] = 780;
        wineConfig["acquisition"]!["endWavelengthNm"] = 380;
        wineConfig["processing"] = JsonSerializer.SerializeToNode(new { preProcessChain = wineSteps, postProcessChain = Array.Empty<object>() }, JsonOptions);
        using var wineSaved = await client.PostAsJsonAsync("/api/methods", new
        {
            requestId = Guid.NewGuid(), name = "Display precision for synthetic Chianti 1", configuration = wineConfig,
        });
        Assert.True(wineSaved.StatusCode == HttpStatusCode.Created, await wineSaved.Content.ReadAsStringAsync());
        var wineDetail = (await wineSaved.Content.ReadFromJsonAsync<JsonObject>())!;
        var wineMethodId = wineDetail["methodId"]!.GetValue<Guid>();
        var wineRevision = wineDetail["processingRevision"]!.GetValue<string>();
        var advancedWine = await ReadPreviewAsync(client, wineSteps, sourceId: wineAcquisition);
        var newPeak = advancedWine["peakTable"]!.AsObject();
        Assert.Equal(2, newPeak["xSignificantFigures"]!.GetValue<int>());
        Assert.Equal(15, newPeak["yDecimals"]!.GetValue<int>());
        Assert.False(newPeak.ContainsKey("ySignificantFigures"));
        Assert.Equal(formatId, newPeak["stepId"]!.GetValue<Guid>());
        Assert.Equal(508d, newPeak["rows"]![0]!["x"]!.GetValue<double>());
        Assert.Equal(.742138539, newPeak["rows"]![0]!["y"]!.GetValue<double>());
        Assert.Equal(513d, newPeak["rows"]![1]!["x"]!.GetValue<double>());
        Assert.Equal(.740509498, newPeak["rows"]![1]!["y"]!.GetValue<double>());
        Assert.True(JsonNode.DeepEquals(legacyPeak["rows"], newPeak["rows"]));
        Assert.True(JsonNode.DeepEquals(legacyWine["output"], advancedWine["output"]));
        Assert.True(JsonNode.DeepEquals(legacyWine["raw"], advancedWine["raw"]));
        Assert.Equal(780d, advancedWine["raw"]![0]!["x"]!.GetValue<double>());
        Assert.Equal(380d, advancedWine["raw"]!.AsArray()[400]!["x"]!.GetValue<double>());

        foreach (var (key, value) in new[] {
            ("xPrecisionMode", "Unknown"), ("xSignificantFigures", "0"), ("ySignificantFigures", "16"), ("yDecimals", "16"),
            ("xDecimals", "15.00000000000000000000000000000001"), ("yDecimals", "0.99999999999999999999999999999999"),
            ("xDecimals", "1e-1000"), ("xDecimals", "0e1000"), ("xDecimals", " 4.00 "), ("xDecimals", "4\0"),
            ("xSignificantFigures", "2.00000000000000000001"), ("ySignificantFigures", "4\0"), ("strokeWidth", "2"),
        })
        {
            var badFormats = new Dictionary<string, string>(advancedFormats);
            // Use a recognized-size payload when specifically testing the unknown-key whitelist.
            if (!badFormats.ContainsKey(key)) badFormats.Remove("ySignificantFigures");
            badFormats[key] = value;
            var badSteps = new[] { Step(formatId, "PeakTable", [], badFormats) };
            var badConfig = (JsonObject)wineConfig.DeepClone();
            badConfig["processing"]!["preProcessChain"] = JsonSerializer.SerializeToNode(badSteps, JsonOptions);
            using var invalidDraft = await client.PostAsJsonAsync("/api/methods", new
            {
                requestId = Guid.NewGuid(), name = "Invalid display precision", configuration = badConfig,
            });
            Assert.Equal(HttpStatusCode.BadRequest, invalidDraft.StatusCode);
            var invalidDetail = (await invalidDraft.Content.ReadFromJsonAsync<JsonObject>())!;
            var field = key == "strokeWidth" ? "parameters" : $"parameters.{key}";
            Assert.Contains(invalidDetail["issues"]!.AsArray(), issue =>
                issue!["field"]!.GetValue<string>() == $"configuration.processing.preProcessChain[0].{field}");
            var refused = await ReadPreviewAsync(client, badSteps, sourceId: wineAcquisition);
            Assert.Equal(formatId, refused["issue"]!["stepId"]!.GetValue<Guid>());
            if (key != "strokeWidth") Assert.Contains(key, refused["issue"]!["message"]!.GetValue<string>());
            Assert.Null(refused["peakTable"]);
        }

        // The selected step's actual ordinate, not the acquisition's A unit, chooses the threshold.
        const string pairHeader = "X-FlowPilot-Peak-Thresholds";
        var pairPoints = new[] { .2, .4, .75, .3, .02, .2, .7, .4, .2 }
            .Select((y, i) => new SpectrumChunkPoint(200 + i, y)).ToArray();
        var (pairSource, _) = await SealReferenceAsync(app.Services.GetRequiredService<IManagedSpectrumStorage>(),
            countConnection, pairPoints, fixtureLabel: "Separate A and %T thresholds",
            axis: (200, 208, 1));
        var pairRawPath = $"/api/acquisitions/{pairSource:D}/sp";
        var pairRaw = await client.GetByteArrayAsync(pairRawPath);
        var pairId = Guid.NewGuid();
        var pairConvertId = Guid.NewGuid();
        var pairParameters = new Dictionary<string, string> { ["start"] = "200", ["end"] = "208",
            ["threshold"] = "9.00000000000000000001", ["thresholdA"] = ".72", ["thresholdT"] = "98",
            ["refinePosition"] = "false" };
        var pairPeak = Step(pairId, "PeakTable", [], pairParameters);
        var pairConvert = Step(pairConvertId, "ConvertY", [], new() { ["unit"] = "%T" });
        var pairSequence = new[] { pairConvert, pairPeak };
        using var unnegotiated = await client.PostAsJsonAsync(previewPath, new
        {
            acquisitionId = pairSource, steps = pairSequence, throughStepId = pairConvertId,
        });
        Assert.Equal(HttpStatusCode.BadRequest, unnegotiated.StatusCode);
        var unnegotiatedBody = (await unnegotiated.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("MethodPeakThresholdsClientUnsupported", (string?)unnegotiatedBody["code"]);
        Assert.False(unnegotiatedBody.ContainsKey("raw"));
        Assert.True(unnegotiated.Headers.CacheControl?.NoStore);
        var pairA = await ReadPairPreviewAsync(client, new[] { pairPeak });
        Assert.Equal("A", (string?)pairA["peakTable"]!["basis"]!["yUnit"]);
        var pairRow = Assert.Single(pairA["peakTable"]!["rows"]!.AsArray());
        Assert.Equal(202d, (double)pairRow!["x"]!);
        Assert.Equal(.75, (double)pairRow["y"]!);
        var pairT = await ReadPairPreviewAsync(client, pairSequence);
        Assert.Equal("%T", (string?)pairT["peakTable"]!["basis"]!["yUnit"]);
        Assert.Empty(pairT["peakTable"]!["rows"]!.AsArray());
        Assert.True(JsonNode.DeepEquals(pairA["raw"], pairT["raw"]));
        var partialPair = new Dictionary<string, string>(pairParameters);
        partialPair.Remove("thresholdT");
        var invalidPair = await ReadPairPreviewAsync(client, new[] { Step(pairId, "PeakTable", [], partialPair) });
        Assert.Equal("PreviewInvalidPeakTableParameter", (string?)invalidPair["issue"]!["code"]);
        Assert.Null(invalidPair["peakTable"]);

        // Reuse the same refusal vectors as the pure-domain and frontend contract tests.
        var transformFixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "spectral-transform-preview.json")))!;
        foreach (var item in transformFixture["negativeVectors"]!.AsArray())
        {
            var vector = item!;
            var step = vector["step"]!;
            var points = vector["input"]!.AsArray();
            var expected = vector["http"]!;
            var recorded = points.Count == 0 ? Guid.NewGuid() : (await SealReferenceAsync(
                app.Services.GetRequiredService<IManagedSpectrumStorage>(), countConnection,
                points.Select(point => new SpectrumChunkPoint(point!["x"]!.GetValue<double>(), point["y"]!.GetValue<double>())).ToArray(),
                fixtureLabel: $"F6 refusal {vector["name"]}",
                xUnit: (string?)vector["xUnit"] == "s" ? SpUnitType.Second : SpUnitType.Nanometer)).AcquisitionId;
            using var response = await client.PostAsJsonAsync(previewPath, new { acquisitionId = recorded, steps = new[] { step } });
            Assert.Equal(expected["status"]!.GetValue<int>(), (int)response.StatusCode);
            var refusal = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            if (expected["retainsRaw"]!.GetValue<bool>())
            {
                Assert.True(JsonNode.DeepEquals(points, refusal["raw"]));
                Assert.Equal(step["id"]!.GetValue<Guid>(), refusal["issue"]!["stepId"]!.GetValue<Guid>());
                Assert.Equal((string?)expected["code"], (string?)refusal["issue"]!["code"]);
                Assert.Equal((string?)expected["message"], (string?)refusal["issue"]!["message"]);
            }
            else
            {
                Assert.False(refusal.ContainsKey("raw"));
                Assert.Equal((string?)expected["code"], (string?)refusal["code"]);
                Assert.Equal((string?)expected["message"], (string?)refusal["message"]);
            }
            Assert.Null(refusal["output"]);
            Assert.Null(refusal["peakTable"]);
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

        var peakPair = await ExercisePeakThresholdPairDraftAsync(client);

        await app.StopAsync();
        await app.DisposeAsync();
        var (restarted, newClient) = await StartPreviewServerAsync(connectionString, storageRoot);
        Assert.NotSame(restarted, app);
        await AssertPeakThresholdPairDraftAfterRestartAsync(newClient, peakPair);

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

        foreach (var (stepId, type, code, parameters) in sharedRefusals)
        {
            var refusal = await ReadPreviewAsync(newClient, new[] { Step(stepId, type, [], parameters) }, sourceId: sharedAcquisition);
            AssertReferenceFailure(refusal, code, stepId, sharedRaw);
        }
        Assert.Equal(sharedBytes, await newClient.GetByteArrayAsync(sharedRawPath));
        await AssertOrderedReferencePreviewAfterRestartAsync(newClient, orderedReferences);
        Assert.True(JsonNode.DeepEquals(transmission, await ReadPreviewAsync(newClient, transmissionSteps, sourceId: transmissionId)));
        Assert.Equal(transmissionBytes, await newClient.GetByteArrayAsync(transmissionPath));
        Assert.Equal(transmissionRefBytes, await newClient.GetByteArrayAsync(transmissionRefPath));

        // Metadata refusal cases are separate from the shared arithmetic/axis vectors.
        var missingDigest = new Dictionary<string, string>(pin);
        Assert.True(missingDigest.Remove("referenceSha256"));
        await AssertPinFailureAsync(missingDigest, "PreviewReferencePinInvalid");
        await AssertPinFailureAsync(new(pin) { ["referenceAcquisitionId"] = Guid.NewGuid().ToString("D") }, "PreviewReferenceUnavailable");
        await AssertPinFailureAsync(new(pin) { ["referenceArtifactId"] = artifact.ArtifactId.ToString("D") }, "PreviewReferenceChanged");
        var otherFormat = pin["referenceFormatId"] + ".other";
        await AssertPinFailureAsync(new(pin) { ["referenceFormatId"] = otherFormat }, "PreviewReferenceChanged");
        await AssertPinFailureAsync(new(pin) { ["referenceSha256"] = new string('0', 64) }, "PreviewReferenceChanged");

        // Simulate damaged fixture contents in this isolated store and ensure no successful preview is returned.
        var referenceFile = Path.GetFullPath(Path.Combine(storageRoot, referenceArtifact.RelativePath));
        var changedBytes = referenceBytes.ToArray();
        changedBytes[^1] ^= 1;
        try
        {
            await File.WriteAllBytesAsync(referenceFile, changedBytes);
            await AssertPinFailureAsync(pin, "PreviewReferenceIntegrity");
        }
        finally { await File.WriteAllBytesAsync(referenceFile, referenceBytes); }
        Assert.True(JsonNode.DeepEquals(beforeReference, await ReadPreviewAsync(newClient, referenceHistory["configuration"]!["preProcessChain"])));
        Assert.Equal(rawBefore, await newClient.GetByteArrayAsync(rawPath));
        Assert.Equal(referenceBytes, await newClient.GetByteArrayAsync($"/api/acquisitions/{referenceAcquisition:D}/sp"));
        using var consumedTransformDraft = await newClient.GetAsync(
            $"/api/methods/{transformMethodId:D}/processing-revisions/{transformRevision}");
        Assert.Equal(HttpStatusCode.NotFound, consumedTransformDraft.StatusCode);
        var transformHistory = await newClient.GetFromJsonAsync<JsonObject>(
            $"/api/methods/{transformMethodId:D}/processing-revisions/{transformPublishedRevisionId:D}");
        Assert.True(JsonNode.DeepEquals(transformConfig["processing"], transformHistory!["configuration"]));
        Assert.True(JsonNode.DeepEquals(beforeTransform, await ReadPreviewAsync(newClient, transformHistory["configuration"]!["preProcessChain"])));
        Assert.Equal(rawBefore, await newClient.GetByteArrayAsync(rawPath));
        var wineHistory = await newClient.GetFromJsonAsync<JsonObject>(
            $"/api/methods/{wineMethodId:D}/processing-revisions/{wineRevision}");
        Assert.True(JsonNode.DeepEquals(wineConfig["processing"], wineHistory!["configuration"]));
        Assert.True(JsonNode.DeepEquals(advancedWine, await ReadPreviewAsync(newClient,
            wineHistory["configuration"]!["preProcessChain"], sourceId: wineAcquisition)));
        Assert.Equal(wineRaw, await newClient.GetByteArrayAsync(wineRawPath));
        Assert.True(JsonNode.DeepEquals(pairT, await ReadPairPreviewAsync(newClient, pairSequence)));
        Assert.Equal(pairRaw, await newClient.GetByteArrayAsync(pairRawPath));
        Assert.Equal(formalBefore, await countConnection.ExecuteScalarAsync<int>("SELECT count(*) FROM scientific_processing.calculation_executions;"));

        async Task ChangeActionAsync(string action) => await countConnection.ExecuteAsync("""
            UPDATE measurement.acquisitions
            SET method_snapshot_json = jsonb_set(method_snapshot_json, '{actionType}', to_jsonb(CAST(@Action AS text)))
            WHERE acquisition_id = @AcquisitionId;
            """, new { AcquisitionId = acquisitionId, Action = action });

        async Task<JsonObject> ReadPairPreviewAsync(HttpClient host, object sequence)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, previewPath)
                { Content = JsonContent.Create(new { acquisitionId = pairSource, steps = sequence }) };
            request.Headers.Add(pairHeader, "1");
            using var response = await host.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            Assert.Equal("1", Assert.Single(response.Headers.GetValues(pairHeader)));
            Assert.True(response.Headers.CacheControl?.NoStore);
            return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        }

        async Task<JsonObject> ReadPreviewAsync(HttpClient host, object? sequence, Guid? throughStepId = null, Guid? sourceId = null)
        {
            using var response = await host.PostAsJsonAsync(previewPath, new { acquisitionId = sourceId ?? acquisitionId, steps = sequence, throughStepId });
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        }

        async Task AssertPinFailureAsync(Dictionary<string, string> parameters, string code)
        {
            var response = await ReadPreviewAsync(newClient, new[] { Step(referenceStepId, "Difference", [], parameters) });
            AssertReferenceFailure(response, code, referenceStepId, beforeReference["raw"]!);
        }
    }

    private static SpectrumChunkPoint[] ChunkPoints(JsonArray points) =>
        points.Select(point => new SpectrumChunkPoint(point!["x"]!.GetValue<double>(), point["y"]!.GetValue<double>())).ToArray();

    private static void AssertReferenceFailure(JsonObject response, string code, Guid stepId, JsonNode raw)
    {
        Assert.Equal(code, (string?)response["issue"]?["code"]);
        Assert.Equal(stepId, response["issue"]!["stepId"]!.GetValue<Guid>());
        Assert.True(JsonNode.DeepEquals(raw, response["raw"]), $"Raw spectrum changed for {code}.");
        Assert.Null(response["output"]);
        Assert.Null(response["references"]);
        Assert.Null(response["transformOutput"]);
        Assert.Null(response["peakTable"]);
    }

    private sealed record PeakPairFixture(Guid MethodId, string LegacyRevision, string LegacyDraftRevision, string PairRevision, Guid StepId, JsonObject Expected);

    private static async Task<PeakPairFixture> ExercisePeakThresholdPairDraftAsync(HttpClient client)
    {
        const string methods = "/api/methods";
        const string capabilityPath = methods + "/capabilities/lambda35-peak";
        using var legacyCapabilities = await SendPeakPairAsync(client, HttpMethod.Get, capabilityPath);
        Assert.Equal(HttpStatusCode.OK, legacyCapabilities.StatusCode);
        Assert.False(legacyCapabilities.Headers.Contains(MethodPeakThresholdPair.HeaderName));
        Assert.False((await legacyCapabilities.Content.ReadFromJsonAsync<JsonObject>())!.ContainsKey("scanPeakThresholdPairVersion"));
        using var capabilities = await SendPeakPairAsync(client, HttpMethod.Get, capabilityPath, supportsPair: true);
        Assert.Equal(HttpStatusCode.OK, capabilities.StatusCode);
        Assert.Equal("1", Assert.Single(capabilities.Headers.GetValues(MethodPeakThresholdPair.HeaderName)));
        Assert.Equal(1, (await capabilities.Content.ReadFromJsonAsync<JsonObject>())!["scanPeakThresholdPairVersion"]!.GetValue<int>());

        var stepId = Guid.NewGuid();
        var legacy = JsonSerializer.SerializeToNode(MethodTestBody.Scan(), JsonOptions)!.AsObject();
        legacy["processing"] = new JsonObject
        {
            ["preProcessChain"] = new JsonArray(new JsonObject
            {
                ["id"] = stepId, ["type"] = "PeakTable",
                ["enabled"] = false, ["dependsOn"] = new JsonArray(),
                ["parameters"] = new JsonObject { ["threshold"] = "9.00000000000000000001" },
            }),
            ["postProcessChain"] = new JsonArray(),
        };

        static JsonObject PeakStep(JsonObject configuration) =>
            configuration["processing"]!["preProcessChain"]![0]!.AsObject();
        static JsonObject Parameters(JsonObject configuration) => PeakStep(configuration)["parameters"]!.AsObject();

        using var createdLegacy = await SendPeakPairAsync(client, HttpMethod.Post, methods,
            new { requestId = Guid.NewGuid(), name = "Legacy Peak threshold", configuration = legacy });
        Assert.Equal(HttpStatusCode.Created, createdLegacy.StatusCode);
        var v1 = (await createdLegacy.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = v1["methodId"]!.GetValue<Guid>();
        var legacyRevision = v1["processingRevision"]!.GetValue<string>();
        var detailPath = $"{methods}/{methodId:D}";
        var draftPath = detailPath + "/draft";
        var publishPath = detailPath + "/revisions";
        var historicalPath = detailPath + "/processing-revisions/";
        using var legacyPublish = await SendPeakPairAsync(client, HttpMethod.Post, publishPath,
            new { requestId = Guid.NewGuid(), expectedDraftVersion = 1 });
        Assert.Equal(HttpStatusCode.Created, legacyPublish.StatusCode);
        var legacyPublishedRevision = (await legacyPublish.Content.ReadFromJsonAsync<JsonObject>())!["revisionId"]!.GetValue<Guid>().ToString("D");

        var paired = (JsonObject)legacy.DeepClone();
        Parameters(paired)[MethodPeakThresholdPair.AbsorbanceKey] = "1e-5";
        Parameters(paired)[MethodPeakThresholdPair.TransmittanceKey] = "100.000000000000000000000";

        var incomplete = (JsonObject)paired.DeepClone();
        Parameters(incomplete).Remove(MethodPeakThresholdPair.TransmittanceKey);
        using var refusedIncomplete = await SendPeakPairAsync(client, HttpMethod.Put, draftPath,
            new { expectedDraftVersion = 1, name = "Incomplete thresholds", configuration = incomplete }, supportsPair: true);
        Assert.Equal(HttpStatusCode.BadRequest, refusedIncomplete.StatusCode);
        await AssertPeakPairIssueAsync(refusedIncomplete, "InvalidProcessingParameters", ".parameters.thresholdT");

        var outside = (JsonObject)paired.DeepClone();
        Parameters(outside)[MethodPeakThresholdPair.AbsorbanceKey] = "0.00000999999999999999999999999999999";
        using var refusedOutside = await SendPeakPairAsync(client, HttpMethod.Post, methods + "/validate",
            new { name = "Out-of-domain threshold", configuration = outside }, supportsPair: true);
        Assert.Equal(HttpStatusCode.OK, refusedOutside.StatusCode);
        await AssertPeakPairIssueAsync(refusedOutside, "InvalidProcessingParameters", ".parameters.thresholdA");

        using var saved = await SendPeakPairAsync(client, HttpMethod.Put, draftPath,
            new { expectedDraftVersion = 1, name = "Separate Peak thresholds", configuration = paired }, supportsPair: true);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("1", Assert.Single(saved.Headers.GetValues(MethodPeakThresholdPair.HeaderName)));
        var v2 = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(2, v2["draftVersion"]!.GetValue<long>());
        var pairRevision = v2["processingRevision"]!.GetValue<string>();
        Assert.NotEqual(legacyRevision, pairRevision);
        Assert.True(JsonNode.DeepEquals(PeakStep(paired), PeakStep(v2["configuration"]!.AsObject())));

        using var unawareRead = await SendPeakPairAsync(client, HttpMethod.Get, detailPath);
        await AssertPeakPairClientRequiredAsync(unawareRead);
        using var unawareHistory = await SendPeakPairAsync(client, HttpMethod.Get, historicalPath + pairRevision);
        await AssertPeakPairClientRequiredAsync(unawareHistory);
        using var unawareStaleSave = await SendPeakPairAsync(client, HttpMethod.Put, draftPath,
            new { expectedDraftVersion = 1, name = "Legacy stale Save", configuration = legacy });
        await AssertPeakPairClientRequiredAsync(unawareStaleSave);
        using var unawareCurrentSave = await SendPeakPairAsync(client, HttpMethod.Put, draftPath,
            new { expectedDraftVersion = 2, name = "Legacy matching Save", configuration = legacy });
        Assert.Equal(HttpStatusCode.BadRequest, unawareCurrentSave.StatusCode);
        await AssertPeakPairIssueAsync(unawareCurrentSave, MethodPeakThresholdPair.ClientUnsupportedCode, "configuration.processing");
        using var unawareStalePublish = await SendPeakPairAsync(client, HttpMethod.Post, publishPath,
            new { requestId = Guid.NewGuid(), expectedDraftVersion = 1 });
        // A fresh command against the former revision is stale; an actual old receipt replay remains unaffected.
        await AssertPeakPairClientRequiredAsync(unawareStalePublish);
        foreach (var operation in new[] { "Clone", "SaveAs" })
        {
            var origin = new { operation, sourceMethodId = methodId, sourceDraftVersion = 2 };
            using var oldCopy = await SendPeakPairAsync(client, HttpMethod.Post, methods,
                new { requestId = Guid.NewGuid(), name = "Old stripped copy", configuration = legacy, origin });
            Assert.Equal(HttpStatusCode.BadRequest, oldCopy.StatusCode);
            await AssertPeakPairIssueAsync(oldCopy, MethodPeakThresholdPair.ClientUnsupportedCode, "origin");
            using var newStripped = await SendPeakPairAsync(client, HttpMethod.Post, methods,
                new { requestId = Guid.NewGuid(), name = "Modern stripped copy", configuration = legacy, origin }, supportsPair: true);
            Assert.Equal(HttpStatusCode.BadRequest, newStripped.StatusCode);
            await AssertPeakPairIssueAsync(newStripped, "MethodPeakThresholdsCopyUnavailable", "origin");
            using var newCopy = await SendPeakPairAsync(client, HttpMethod.Post, methods,
                new { requestId = Guid.NewGuid(), name = "Qualified copy " + operation, configuration = paired, origin }, supportsPair: true);
            Assert.True(newCopy.StatusCode == HttpStatusCode.Created, await newCopy.Content.ReadAsStringAsync());
            var copied = (await newCopy.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True(JsonNode.DeepEquals(PeakStep(paired), PeakStep(copied["configuration"]!.AsObject())));
        }
        using var historicalLegacyCopy = await SendPeakPairAsync(client, HttpMethod.Post, methods,
            new { requestId = Guid.NewGuid(), name = "Historical legacy copy", configuration = legacy,
                origin = new { operation = "SaveAs", sourceMethodId = methodId, sourceDraftVersion = 1 } });
        Assert.Equal(HttpStatusCode.Conflict, historicalLegacyCopy.StatusCode);

        var dormant = (JsonObject)paired.DeepClone();
        Parameters(dormant)["threshold"] = "1e-";
        using var dormantSaved = await SendPeakPairAsync(client, HttpMethod.Post, methods,
            new { requestId = Guid.NewGuid(), name = "Dormant raw threshold", configuration = dormant }, supportsPair: true);
        Assert.True(dormantSaved.StatusCode == HttpStatusCode.Created, await dormantSaved.Content.ReadAsStringAsync());
        var dormantDetail = (await dormantSaved.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("1e-", (string?)Parameters(dormantDetail["configuration"]!.AsObject())["threshold"]);

        var requestId = Guid.NewGuid();
        var pairedSnapshot = (JsonObject)paired.DeepClone();
        using var createdPair = await SendPeakPairAsync(client, HttpMethod.Post, methods,
            new { requestId, name = "Separate Peak thresholds create", configuration = paired }, supportsPair: true);
        Assert.Equal(HttpStatusCode.Created, createdPair.StatusCode);
        Assert.Equal("1", Assert.Single(createdPair.Headers.GetValues(MethodPeakThresholdPair.HeaderName)));
        var first = (await createdPair.Content.ReadFromJsonAsync<JsonObject>())!;
        using var replay = await SendPeakPairAsync(client, HttpMethod.Post, methods,
            new { requestId, name = "Separate Peak thresholds create", configuration = paired }, supportsPair: true);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(first, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        Parameters(paired)[MethodPeakThresholdPair.TransmittanceKey] = "99.5";
        using var replayMismatch = await SendPeakPairAsync(client, HttpMethod.Post, methods,
            new { requestId, name = "Separate Peak thresholds create", configuration = paired }, supportsPair: true);
        Assert.Equal(HttpStatusCode.Conflict, replayMismatch.StatusCode);
        Assert.Equal("MethodCreateRequestConflict", (string?)(await replayMismatch.Content.ReadFromJsonAsync<JsonObject>())!["code"]);
        var createdPairId = first["methodId"]!.GetValue<Guid>();
        using var awarePublish = await SendPeakPairAsync(client, HttpMethod.Post, $"{methods}/{createdPairId:D}/revisions",
            new { requestId = Guid.NewGuid(), expectedDraftVersion = 1 }, supportsPair: true);
        Assert.Equal(HttpStatusCode.Created, awarePublish.StatusCode);
        var publishedPaired = (await awarePublish.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Null(publishedPaired["parameters"]);
        Assert.Null(publishedPaired["acquisitionType"]);
        Assert.True(JsonNode.DeepEquals(PeakStep(pairedSnapshot), PeakStep(publishedPaired["configuration"]!.AsObject())));
        return new(methodId, legacyPublishedRevision, legacyRevision, pairRevision, stepId, (JsonObject)PeakStep(v2["configuration"]!.AsObject()).DeepClone());
    }

    private static async Task AssertPeakThresholdPairDraftAfterRestartAsync(HttpClient client, PeakPairFixture fixture)
    {
        var detailPath = $"/api/methods/{fixture.MethodId:D}";
        using var response = await SendPeakPairAsync(client, HttpMethod.Get, detailPath, supportsPair: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("1", Assert.Single(response.Headers.GetValues(MethodPeakThresholdPair.HeaderName)));
        var detail = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(2, detail["draftVersion"]!.GetValue<long>());
        Assert.Equal(fixture.PairRevision, (string?)detail["processingRevision"]);
        Assert.True(JsonNode.DeepEquals(fixture.Expected, detail["configuration"]!["processing"]!["preProcessChain"]![0]));
        using var historicalPair = await SendPeakPairAsync(client, HttpMethod.Get,
            $"{detailPath}/processing-revisions/{fixture.PairRevision}", supportsPair: true);
        Assert.Equal(HttpStatusCode.OK, historicalPair.StatusCode);
        var paired = (await historicalPair.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(fixture.Expected, paired["configuration"]!["preProcessChain"]![0]));
        using var supersededDraft = await SendPeakPairAsync(client, HttpMethod.Get,
            $"{detailPath}/processing-revisions/{fixture.LegacyDraftRevision}");
        Assert.Equal(HttpStatusCode.NotFound, supersededDraft.StatusCode);
        using var historicalLegacy = await SendPeakPairAsync(client, HttpMethod.Get,
            $"{detailPath}/processing-revisions/{fixture.LegacyRevision}");
        Assert.Equal(HttpStatusCode.OK, historicalLegacy.StatusCode);
        var legacy = (await historicalLegacy.Content.ReadFromJsonAsync<JsonObject>())!["configuration"]!["preProcessChain"]![0]!;
        Assert.Equal(fixture.StepId, legacy["id"]!.GetValue<Guid>());
        var parameters = legacy["parameters"]!.AsObject();
        Assert.Equal("9.00000000000000000001", (string?)parameters["threshold"]);
        Assert.False(parameters.ContainsKey(MethodPeakThresholdPair.AbsorbanceKey));
        Assert.False(parameters.ContainsKey(MethodPeakThresholdPair.TransmittanceKey));

        // Modern removal is an explicit whole-step edit, and its successful echo must survive loss of the marker.
        var removed = (JsonObject)detail["configuration"]!.DeepClone();
        removed["processing"]!["preProcessChain"] = new JsonArray();
        using var removedResponse = await SendPeakPairAsync(client, HttpMethod.Put, detailPath + "/draft",
            new { expectedDraftVersion = 2, name = "Remove paired Peak Table", configuration = removed }, supportsPair: true);
        Assert.Equal(HttpStatusCode.OK, removedResponse.StatusCode);
        Assert.Equal("1", Assert.Single(removedResponse.Headers.GetValues(MethodPeakThresholdPair.HeaderName)));
        using var nowLegacy = await SendPeakPairAsync(client, HttpMethod.Get, detailPath);
        Assert.Equal(HttpStatusCode.OK, nowLegacy.StatusCode);
        Assert.False(nowLegacy.Headers.Contains(MethodPeakThresholdPair.HeaderName));
    }

    private static async Task AssertPeakPairClientRequiredAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        var problem = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(MethodPeakThresholdPair.ClientUnsupportedCode, (string?)problem["code"]);
        Assert.False(problem.ContainsKey("currentDraft"));
        Assert.False(problem.ContainsKey("configuration"));
    }

    private static async Task AssertPeakPairIssueAsync(HttpResponseMessage response, string code, string fieldEnd)
    {
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Contains(body["issues"]!.AsArray(), item =>
            (string?)item?["code"] == code && item?["field"]?.GetValue<string>().EndsWith(fieldEnd, StringComparison.Ordinal) == true);
    }

    private static async Task<HttpResponseMessage> SendPeakPairAsync(HttpClient client, HttpMethod method,
        string path, object? body = null, bool supportsPair = false)
    {
        using var request = new HttpRequestMessage(method, path);
        if (supportsPair) request.Headers.Add(MethodPeakThresholdPair.HeaderName, MethodPeakThresholdPair.VersionToken);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static async Task<(Guid AcquisitionId, ArtifactRecord Artifact)> SealReferenceAsync(
        IManagedSpectrumStorage storage, NpgsqlConnection connection, SpectrumChunkPoint[]? fixturePoints = null,
        string? fixtureLabel = null, (double Start, double End, double Interval)? axis = null, SpUnitType xUnit = SpUnitType.Nanometer,
        SpUnitType yUnit = SpUnitType.Absorbance)
    {
        var acquisitionId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        var commitId = Guid.NewGuid();
        var label = fixtureLabel ?? (fixturePoints is null ? "F5 recorded reference fixture" : "F6 sealed non-finite source fixture");
        SpectrumChunkPoint[] points = fixturePoints ?? [new(499, 0.5), new(521, 0.5)];
        var staged = await storage.ReceiveChunkAsync(new ReceiveSpectrumChunkRequest(commitId, operationId, "primary", 0, 0, points));
        Assert.Equal(ChunkReceiveStatus.Accepted, staged.Status);
        var sealedReference = await storage.SealAndPublishAsync(new SealAndPublishRequest(commitId, "primary", false,
            new SealSpectrumMetadata
            {
                SpectrumId = acquisitionId.ToString("D"),
                Alias = label,
                XUnitType = xUnit,
                YUnitType = yUnit,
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
            startWavelengthNm = axis?.Start ?? 499.0, endWavelengthNm = axis?.End ?? 521.0, intervalNm = axis?.Interval ?? 22.0, scanSpeedCode = 7u,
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
            var cluster = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES_CLUSTER_ID");
            Assert.False(string.IsNullOrWhiteSpace(cluster));
            Assert.Equal(cluster, await verify.ExecuteScalarAsync<string>("SELECT system_identifier::text FROM pg_control_system();"));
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
        builder.Services.AddScientificProcessingModule();
        builder.Services.AddSingleton<IWorkflowMethodReferenceReader, EmptyWorkflowMethodReferenceReader>();
        builder.Services.AddMethodsPersistence(new MethodsPersistenceOptions
        {
            ConnectionString = connectionString,
        });
        builder.Services.AddSingleton<IMethodRevisionLookupPort, MethodRevisionLookupPortAdapter>();
        builder.Services.AddMeasurementPersistence(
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
        new { id, type, enabled = true, dependsOn, parameters };
}
