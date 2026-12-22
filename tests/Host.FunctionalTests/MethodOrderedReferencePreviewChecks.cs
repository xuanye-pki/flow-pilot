using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowPilot.Modules.Methods.Contracts;
using FlowPilot.Modules.ScientificData.Contracts.Storage;
using FlowPilot.Modules.ScientificProcessing.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodAcquisitionEndToEndTests
{
    private sealed record OrderedReferenceFixture(Guid MethodId, string ProcessingRevision, Guid SourceId,
        JsonNode Configuration, JsonObject FinalPreview, Dictionary<Guid, byte[]> OriginalFiles);

    private static async Task<OrderedReferenceFixture> ExerciseOrderedReferencePreviewAsync(WebApplication app,
        HttpClient client, NpgsqlConnection connection, JsonNode fixture, Guid sourceId)
    {
        var vector = fixture["orderedChain"]!;
        var storage = app.Services.GetRequiredService<IManagedSpectrumStorage>();
        // Same visible label, different immutable owner records. No lookup by name.
        const string label = "F5 same-label reference";
        var first = await SealReferenceAsync(storage, connection, ChunkPoints(fixture["reference"]!.AsArray()), label, (200, 220, 20));
        var last = await SealReferenceAsync(storage, connection, ChunkPoints(vector["secondReference"]!.AsArray()), label, (220, 200, 10));
        Assert.NotEqual(first.Artifact.ArtifactId, last.Artifact.ArtifactId);
        Assert.NotEqual(first.Artifact.ContentSha256, last.Artifact.ContentSha256);
        var inputs = new[] { sourceId, first.AcquisitionId, last.AcquisitionId };
        var files = new Dictionary<Guid, byte[]>();
        foreach (var id in inputs) files[id] = await client.GetByteArrayAsync($"/api/acquisitions/{id:D}/sp");

        var vectors = vector["steps"].Deserialize<SpectralPreviewStep[]>(JsonOptions)!;
        MethodProcessingStep[] steps = [WithPin(vectors[0], first), ToStep(vectors[1], vectors[1].Parameters), WithPin(vectors[2], last)];
        var config = JsonSerializer.SerializeToNode(MethodTestBody.Scan(), JsonOptions)!.AsObject();
        var processing = JsonSerializer.SerializeToNode(new MethodProcessingConfiguration(steps, []), JsonOptions)!;
        config["processing"] = processing;
        using var created = await client.PostAsJsonAsync("/api/methods", new
        {
            requestId = Guid.NewGuid(), name = "F5 ordered sealed references", configuration = config,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var detail = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.True(JsonNode.DeepEquals(processing, detail["configuration"]!["processing"]));

        var prefix = await ReadOrderedReferencePreviewAsync(client, sourceId, steps, steps[1].Id);
        AssertOutput(prefix, "prefixExpected");
        var prefixUse = Assert.Single(prefix["references"]!.AsArray())!;
        AssertUse(prefixUse, steps[0].Id, first, 2);
        var final = await ReadOrderedReferencePreviewAsync(client, sourceId, steps);
        AssertOutput(final, "finalExpected");
        Assert.Collection(final["references"]!.AsArray(),
            use => AssertUse(use!, steps[0].Id, first, 2),
            use => AssertUse(use!, steps[2].Id, last, null));

        var reordered = await ReadOrderedReferencePreviewAsync(client, sourceId, new[] { steps[2], steps[1], steps[0] });
        AssertOutput(reordered, "reorderedExpected");
        Assert.Collection(reordered["references"]!.AsArray(),
            use => AssertUse(use!, steps[2].Id, last, null),
            use => AssertUse(use!, steps[0].Id, first, 2));

        var stalePin = new Dictionary<string, string>(steps[2].Parameters)
        {
            ["referenceArtifactId"] = first.Artifact.ArtifactId.ToString("D"),
        };
        MethodProcessingStep[] stale = [steps[0], steps[1], steps[2] with { Parameters = stalePin }];
        Assert.True(JsonNode.DeepEquals(prefix, await ReadOrderedReferencePreviewAsync(client, sourceId, stale, steps[1].Id)));
        AssertReferenceFailure(await ReadOrderedReferencePreviewAsync(client, sourceId, stale),
            "PreviewReferenceChanged", steps[2].Id, final["raw"]!);

        return new(detail["methodId"]!.GetValue<Guid>(), detail["processingRevision"]!.GetValue<string>(),
            sourceId, processing, final, files);

        void AssertOutput(JsonObject result, string expected)
        {
            Assert.Null(result["issue"]);
            Assert.Equal(sourceId, result["acquisitionId"]!.GetValue<Guid>());
            Assert.Equal("nm", (string?)result["xUnit"]);
            Assert.Equal("A", (string?)result["yUnit"]);
            Assert.True(result["rawOverlayCompatible"]!.GetValue<bool>());
            Assert.True(JsonNode.DeepEquals(fixture["sample"], result["raw"]));
            Assert.Equal(vector[expected]!.AsArray().Select(y => y!.GetValue<double>()),
                result["output"]!.AsArray().Select(point => point!["y"]!.GetValue<double>()));
            Assert.Equal(fixture["sample"]!.AsArray().Select(point => point!["x"]!.GetValue<double>()),
                result["output"]!.AsArray().Select(point => point!["x"]!.GetValue<double>()));
        }

        static MethodProcessingStep WithPin(SpectralPreviewStep step, (Guid AcquisitionId, ArtifactRecord Artifact) pin) =>
            ToStep(step, new Dictionary<string, string>(step.Parameters)
            {
                ["referenceAcquisitionId"] = pin.AcquisitionId.ToString("D"),
                ["referenceArtifactId"] = pin.Artifact.ArtifactId.ToString("D"),
                ["referenceFormatId"] = pin.Artifact.FormatId,
                ["referenceSha256"] = pin.Artifact.ContentSha256.ToLowerInvariant(),
            });

        static MethodProcessingStep ToStep(SpectralPreviewStep step, IReadOnlyDictionary<string, string> parameters) =>
            new(step.Id, step.Type, step.Type, step.Enabled, step.DependsOn, parameters);

        static void AssertUse(JsonNode evidence, Guid step, (Guid AcquisitionId, ArtifactRecord Artifact) pin, double? factor)
        {
            Assert.Equal(step, evidence["stepId"]!.GetValue<Guid>());
            Assert.Equal(pin.AcquisitionId, evidence["acquisitionId"]!.GetValue<Guid>());
            Assert.Equal(pin.Artifact.ArtifactId, evidence["artifactId"]!.GetValue<Guid>());
            Assert.Equal(pin.Artifact.FormatId, (string?)evidence["formatId"]);
            Assert.Equal(pin.Artifact.ContentSha256.ToLowerInvariant(), (string?)evidence["contentSha256"]);
            Assert.Equal(factor, evidence["differenceFactor"]?.GetValue<double>());
        }
    }

    private static async Task AssertOrderedReferencePreviewAfterRestartAsync(HttpClient client, OrderedReferenceFixture fixture)
    {
        var reopened = await client.GetFromJsonAsync<JsonObject>(
            $"/api/methods/{fixture.MethodId:D}/processing-revisions/{fixture.ProcessingRevision}");
        Assert.True(JsonNode.DeepEquals(fixture.Configuration, reopened!["configuration"]));
        Assert.True(JsonNode.DeepEquals(fixture.FinalPreview,
            await ReadOrderedReferencePreviewAsync(client, fixture.SourceId, reopened["configuration"]!["preProcessChain"]!)));
        foreach (var (id, original) in fixture.OriginalFiles)
            Assert.Equal(original, await client.GetByteArrayAsync($"/api/acquisitions/{id:D}/sp"));
    }

    private static async Task<JsonObject> ReadOrderedReferencePreviewAsync(HttpClient client, Guid acquisitionId, object steps,
        Guid? throughStepId = null)
    {
        using var response = await client.PostAsJsonAsync("/api/methods/processing-preview", new { acquisitionId, steps, throughStepId });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }
}
