using System.Runtime.CompilerServices;
using System.Text.Json;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.TestHost;

namespace FlowPilot.Tests.Host;

public sealed class OpenApiContractTests
{
    [Fact]
    public async Task OpenApiDocumentCoversAllPublicEndpointsWithTypedSchemas()
    {
        await using var app = OpenApiSetup.BuildOpenApiDocumentApp(webHost => webHost.UseTestServer());
        await app.StartAsync();
        try
        {
            using var client = app.GetTestClient();
            var rawJson = await client.GetStringAsync("/openapi/v1.json");
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;

            Assert.False(
                root.TryGetProperty("servers", out var servers) && servers.GetArrayLength() > 0,
                "Exported OpenAPI document must not embed ephemeral server URLs.");

            var paths = root.GetProperty("paths");
            AssertEndpointOperation(paths, "/api/acquisitions", "post", "202");
            AssertEndpointOperation(paths, "/api/acquisitions", "get", "200");
            AssertEndpointOperation(paths, "/api/acquisitions/method-check", "get", "200");
            AssertEndpointOperation(paths, "/api/acquisitions/by-idempotency-key", "get", "200");
            AssertEndpointOperation(paths, "/api/acquisitions/{id}/stop", "post", "200");
            AssertEndpointOperation(paths, "/api/acquisitions/{id}", "get", "200");
            AssertEndpointOperation(paths, "/api/acquisitions/{id}/spectrum", "get", "200");
            AssertEndpointOperation(paths, "/api/acquisitions/{id}/sp", "get", "200");
            AssertEndpointOperation(paths, "/api/acquisitions/{id}/artifact-info", "get", "200");
            AssertEndpointOperation(paths, "/api/system/status", "get", "200");
            AssertEndpointOperation(paths, "/api/system/confirm-recovery", "post", "200");
            AssertEndpointOperation(paths, "/api/system/rebuild-instrument-session", "post", "200");
            AssertEndpointOperation(paths, "/api/instruments", "get", "200");
            AssertEndpointOperation(paths, "/api/instruments", "post", "201");
            AssertEndpointOperation(paths, "/api/instruments/{instrumentId}", "put", "200");
            AssertEndpointOperation(paths, "/api/instruments/{instrumentId}", "get", "200");
            AssertEndpointOperation(paths, "/api/instruments/selection", "put", "200");
            AssertEndpointOperation(paths, "/api/instruments/selection", "delete", "200");
            AssertEndpointOperation(paths, "/api/instruments/test-connection", "post", "200");
            AssertEndpointOperation(paths, "/api/instruments/autozero", "post", "200");
            AssertEndpointOperation(paths, "/api/instruments/autozero", "post", "409");
            AssertEndpointOperation(paths, "/api/instruments/{instrumentId}/default", "put", "200");
            AssertEndpointOperation(paths, "/api/instruments/{instrumentId}", "delete", "204");
            AssertEndpointOperation(paths, "/api/workflows/chianti/draft", "get", "200");
            AssertEndpointOperation(paths, "/api/workflows/chianti/draft", "put", "200");
            AssertEndpointOperation(paths, "/api/workflows/chianti/validate", "post", "200");
            AssertEndpointOperation(paths, "/api/workflows/chianti/revisions", "post", "201");
            AssertEndpointOperation(paths, "/api/workflows/chianti/revisions", "get", "200");
            AssertEndpointOperation(paths, "/api/workflows/chianti/revisions/latest", "get", "200");
            AssertEndpointOperation(paths, "/api/workflows/chianti/revisions/{revisionId}", "get", "200");
            AssertEndpointOperation(paths, "/api/workflows/chianti/runs/{runId}/results", "get", "200");
            AssertEndpointOperation(paths, "/api/methods/capabilities/lambda35-peak", "get", "200");
            AssertEndpointOperation(paths, "/api/methods", "get", "200");
            AssertEndpointOperation(paths, "/api/methods", "post", "201");
            AssertEndpointOperation(paths, "/api/methods", "post", "409");
            AssertEndpointOperation(paths, "/api/methods/validate", "post", "200");
            var configuration = root.GetProperty("components").GetProperty("schemas").GetProperty("MethodConfiguration");
            var discriminator = configuration.GetProperty("discriminator");
            Assert.Equal("methodType", discriminator.GetProperty("propertyName").GetString());
            Assert.Equal(new[] { "Scan", "ScanningQuant", "ThermalDenaturation", "TimeDrive", "WavelengthProgram", "WavelengthQuant" },
                discriminator.GetProperty("mapping").EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));

            AssertEndpointOperation(paths, "/api/methods/{methodId}", "get", "200");
            AssertEndpointOperation(paths, "/api/methods/{methodId}/draft", "put", "200");
            AssertEndpointOperation(paths, "/api/methods/{methodId}/validate", "post", "200");
            AssertEndpointOperation(paths, "/api/methods/{methodId}/revisions", "post", "201");
            AssertEndpointOperation(paths, "/api/methods/{methodId}/lifecycle", "post", "200");
            AssertEndpointOperation(paths, "/api/methods/{methodId}/lifecycle", "post", "409");
            AssertEndpointOperation(paths, "/api/methods/{methodId}/lifecycle-events", "get", "200");
            AssertEndpointOperation(paths, "/api/methods/revisions", "get", "200");
            AssertEndpointOperation(paths, "/api/scientific-calculations/configs", "get", "200");
            AssertEndpointOperation(paths, "/api/scientific-calculations", "post", "403");
            AssertEndpointOperation(paths, "/api/scientific-calculations/{calculationId}", "get", "200");
            AssertEndpointOperation(paths, "/api/scientific-calculations/{calculationId}/artifact", "get", "409");
            AssertEndpointOperation(paths, "/api/methods/revisions/{revisionId}", "get", "200");

            var spSchema = paths
                .GetProperty("/api/acquisitions/{id}/sp")
                .GetProperty("get")
                .GetProperty("responses")
                .GetProperty("200")
                .GetProperty("content")
                .GetProperty("application/octet-stream")
                .GetProperty("schema");
            Assert.Equal("string", spSchema.GetProperty("type").GetString());
            Assert.Equal("binary", spSchema.GetProperty("format").GetString());

            var idempotencyParam = paths
                .GetProperty("/api/acquisitions/by-idempotency-key")
                .GetProperty("get")
                .GetProperty("parameters")
                .EnumerateArray()
                .Single(p => p.GetProperty("name").GetString() == "idempotencyKey");
            Assert.True(idempotencyParam.GetProperty("required").GetBoolean());

            var schemas = root.GetProperty("components").GetProperty("schemas");
            var totalCountType = schemas
                .GetProperty("AcquisitionListResult")
                .GetProperty("properties")
                .GetProperty("totalCount")
                .GetProperty("type")
                .GetString();
            Assert.Equal("integer", totalCountType);

            var startRequired = schemas
                .GetProperty("StartAcquisitionHttpRequest")
                .GetProperty("required")
                .EnumerateArray()
                .Select(x => x.GetString()!)
                .ToArray();
            Assert.Equal(["startWavelengthNm", "endWavelengthNm", "intervalNm"], startRequired);

            var confirmRequired = schemas
                .GetProperty("ConfirmRecoveryHttpRequest")
                .GetProperty("required")
                .EnumerateArray()
                .Select(x => x.GetString()!)
                .ToArray();
            Assert.Equal(["operatorName", "reason", "expectedRuntimeVersion"], confirmRequired);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task CommittedOpenApiSnapshotMatchesCurrentServerContract()
    {
        var snapshotPath = Path.Combine(FindRepoRoot(), "web", "flow-pilot-web", "contracts", "openapi.json");
        Assert.True(File.Exists(snapshotPath), $"Expected OpenAPI snapshot at '{snapshotPath}'.");

        var committed = (await File.ReadAllTextAsync(snapshotPath)).Replace("\r\n", "\n");

        await using var app = OpenApiSetup.BuildOpenApiDocumentApp(webHost => webHost.UseTestServer());
        await app.StartAsync();
        try
        {
            using var client = app.GetTestClient();
            var rawJson = await client.GetStringAsync("/openapi/v1.json");
            var current = OpenApiSetup.FormatOpenApiJson(rawJson);

            Assert.Equal(current, committed);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static void AssertEndpointOperation(JsonElement paths, string path, string method, string expectedSuccessStatus)
    {
        Assert.True(paths.TryGetProperty(path, out var pathItem), $"Missing path '{path}'.");
        Assert.True(pathItem.TryGetProperty(method, out var operation), $"Missing method '{method.ToUpperInvariant()} {path}'.");
        var responses = operation.GetProperty("responses");
        Assert.True(responses.TryGetProperty(expectedSuccessStatus, out _), $"Missing '{expectedSuccessStatus}' response on '{method.ToUpperInvariant()} {path}'.");
    }

    private static string FindRepoRoot([CallerFilePath] string sourcePath = "")
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory(), Path.GetDirectoryName(sourcePath) })
        {
            if (string.IsNullOrWhiteSpace(start))
            {
                continue;
            }

            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "FlowPilot.sln")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }
        }

        throw new DirectoryNotFoundException("Could not locate FlowPilot.sln from test base directory.");
    }
}
