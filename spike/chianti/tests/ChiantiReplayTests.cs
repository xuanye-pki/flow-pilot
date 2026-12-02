using System.Net.Http.Json;
using System.Text.Json;
using FlowPilot.InstrumentSimulator.Spectra;
using FlowPilot.Modules.Measurement.Contracts;

namespace FlowPilot.Tests.Host;

public sealed partial class S1EndToEndAcquisitionTests
{
    [PostgresRequiredFact]
    public async Task ChiantiReplayPublishesRunsAndRegistersOneResultFromTheDownloadedSpectrum()
    {
        var connectionString = GetPostgresConnectionString();
        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "FlowPilot.sln")))
        {
            root = root.Parent ?? throw new DirectoryNotFoundException("FlowPilot.sln");
        }
        var fixture = Path.Combine(root.FullName, "tests", "fixtures", "wine-analysis", "samples", "chianti-1.csv");
        var source = new InMemorySpectrumSource(InMemorySpectrumSource.LoadFromCsv(fixture));
        var harness = await StartFullStackAsync(connectionString!, spectrumSource: source);
        var client = harness.HttpClient;
        const string api = "/api/chianti-replay";

        async Task<JsonElement> PostAsync(string path, object body)
        {
            using var response = await client.PostAsJsonAsync(api + path, body);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        var draft = await client.GetFromJsonAsync<JsonElement>(api + "/definition");
        Assert.Equal(JsonValueKind.Null, draft.GetProperty("published").ValueKind);
        Assert.Equal(new[] { "preparation", "visible-scan", "colour-intensity", "register-result" },
            draft.GetProperty("draft").GetProperty("steps").EnumerateArray().Select(step => step.GetProperty("id").GetString()));
        var published = await PostAsync("/publish", new { });
        var versionId = published.GetProperty("versionId").GetGuid();
        Assert.Equal("visible-scan", published.GetProperty("plan").GetProperty("binding").GetProperty("spectrumStepId").GetString());
        var publishedDefinition = await client.GetFromJsonAsync<JsonElement>(api + "/definition");
        Assert.Equal(versionId, publishedDefinition.GetProperty("published").GetProperty("versionId").GetGuid());

        var sample = await PostAsync("/samples", new { number = "W-001", name = "Chianti 1" });
        var sampleId = sample.GetProperty("sampleId").GetGuid();
        var samples = await client.GetFromJsonAsync<JsonElement>(api + "/samples");
        Assert.Contains(samples.EnumerateArray(), row => row.GetProperty("sampleId").GetGuid() == sampleId);
        var run = await PostAsync("/runs", new { sampleId, versionId });
        var runId = run.GetProperty("runId").GetGuid();
        var wait = run.GetProperty("preparation");
        Assert.Equal("AwaitingPreparation", run.GetProperty("state").GetString());
        Assert.False(string.IsNullOrWhiteSpace(wait.GetProperty("reason").GetString()));
        Assert.Equal(JsonValueKind.Null, wait.GetProperty("confirmedAtUtc").ValueKind);
        var storedWait = await client.GetFromJsonAsync<JsonElement>(api + $"/runs/{runId:D}");
        Assert.Equal(wait.GetProperty("waitId").GetGuid(), storedWait.GetProperty("preparation").GetProperty("waitId").GetGuid());
        var acquisitionsBeforeConfirmation = await client.GetFromJsonAsync<JsonElement>("/api/acquisitions");
        Assert.Equal(0, acquisitionsBeforeConfirmation.GetProperty("totalCount").GetInt32());
        var confirmation = await PostAsync($"/runs/{runId:D}/confirm-preparation", new { operatorName = "Replay operator" });
        Assert.Equal("Scanning", confirmation.GetProperty("state").GetString());
        Assert.Equal("Replay operator", confirmation.GetProperty("preparation").GetProperty("operatorName").GetString());
        var storedConfirmation = await client.GetFromJsonAsync<JsonElement>(api + $"/runs/{runId:D}");
        Assert.Equal(confirmation.GetProperty("preparation").GetProperty("confirmedAtUtc").GetDateTimeOffset(),
            storedConfirmation.GetProperty("preparation").GetProperty("confirmedAtUtc").GetDateTimeOffset());

        JsonElement settled = default;
        await WaitUntilAsync(async () =>
        {
            settled = await client.GetFromJsonAsync<JsonElement>(api + $"/runs/{runId:D}");
            return settled.GetProperty("state").GetString() is "Completed" or "Failed";
        }, TimeSpan.FromSeconds(30));
        Assert.True(settled.GetProperty("state").GetString() == "Completed", settled.ToString());
        var scanOutput = settled.GetProperty("scanOutput");
        Assert.Equal("visible-scan", scanOutput.GetProperty("stepId").GetString());
        Assert.Equal("stored-absorbance-spectrum", scanOutput.GetProperty("port").GetString());
        Assert.Equal("chianti-1:absorbance_reconstructed", scanOutput.GetProperty("simulatorSource").GetString());
        var savedSpectrum = scanOutput.GetProperty("spectrum");
        Assert.Equal(401, savedSpectrum.GetProperty("pointCount").GetInt32());
        var scanAcquisitionId = savedSpectrum.GetProperty("acquisitionId").GetGuid();
        var scanArtifactId = savedSpectrum.GetProperty("artifactId").GetGuid();

        var history = await client.GetFromJsonAsync<JsonElement>(api + "/results");
        var resultId = Assert.Single(history.EnumerateArray()).GetProperty("resultId").GetGuid();
        var result = await client.GetFromJsonAsync<JsonElement>(api + $"/results/{resultId:D}");
        Assert.Equal(runId, result.GetProperty("runId").GetGuid());
        Assert.Equal(sampleId, result.GetProperty("sample").GetProperty("sampleId").GetGuid());
        Assert.Equal("W-001", result.GetProperty("sample").GetProperty("number").GetString());
        Assert.Equal("Chianti 1", result.GetProperty("sample").GetProperty("name").GetString());
        Assert.Equal(versionId, result.GetProperty("workflow").GetProperty("versionId").GetGuid());
        Assert.All(result.GetProperty("steps").EnumerateArray(),
            step => Assert.Equal("Completed", step.GetProperty("state").GetString()));
        Assert.Equal(wait.GetProperty("waitId").GetGuid(), result.GetProperty("preparation").GetProperty("waitId").GetGuid());
        Assert.Equal("Replay operator", result.GetProperty("preparation").GetProperty("operatorName").GetString());

        var calculation = result.GetProperty("result");
        Assert.NotEqual(Guid.Empty, calculation.GetProperty("calculationId").GetGuid());
        Assert.Equal("chianti-1:absorbance_reconstructed", calculation.GetProperty("simulatorSource").GetString());
        Assert.Equal("wine-colour-intensity/v1", calculation.GetProperty("algorithmVersion").GetString());
        var acquisitionId = calculation.GetProperty("acquisitionId").GetGuid();
        Assert.Equal(scanAcquisitionId, acquisitionId);
        Assert.Equal(scanArtifactId, calculation.GetProperty("artifactId").GetGuid());
        var acquisition = await client.GetFromJsonAsync<AcquisitionRecord>($"/api/acquisitions/{acquisitionId:D}", JsonOptions);
        Assert.NotNull(acquisition);
        Assert.Equal(AcquisitionState.Completed, acquisition.State);
        Assert.Equal(calculation.GetProperty("artifactId").GetGuid(), acquisition.ArtifactId);
        Assert.NotNull(acquisition.OperationId);

        using var download = await client.GetAsync($"/api/acquisitions/{acquisitionId:D}/sp");
        download.EnsureSuccessStatusCode();
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal($"{scanArtifactId:D}.sp", download.Content.Headers.ContentDisposition?.FileNameStar);
        var bytes = await download.Content.ReadAsByteArrayAsync();
        Assert.Equal(calculation.GetProperty("contentSha256").GetString(), harness.SpCodec.ComputeSha256Hex(bytes));
        var spectrum = harness.SpCodec.Decode(bytes).DSets["Spectrum"];
        Assert.Equal(401, spectrum.PointCount);
        Assert.Equal(Enumerable.Range(380, 401).Reverse().Select(wavelength => (double)wavelength), spectrum.X.Values);
        var pathLengthMm = calculation.GetProperty("pathLengthMm").GetDouble();
        Assert.Equal(2, pathLengthMm);
        var recomputed = (spectrum.Y.Values[360] + spectrum.Y.Values[260] + spectrum.Y.Values[160]) * 10 / pathLengthMm;
        var registered = calculation.GetProperty("colourIntensity").GetDouble();
        Assert.InRange(Math.Abs(registered - 7.7), 0, 1e-5);
        Assert.InRange(Math.Abs(recomputed - 7.7), 0, 1e-5);
        Assert.InRange(Math.Abs(registered - recomputed), 0, 1e-5);
        WriteChiantiOutput($"PostgreSQL Chianti replay executed. Registered={registered:R}, recomputed={recomputed:R}, points={spectrum.PointCount}.");
    }
}
