using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using FlowPilot.Modules.Measurement.Contracts;
using FlowPilot.Server.Endpoints;
using FlowPilot.Server.Hubs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FlowPilot.Tests.Host;

public sealed class StringEnumContractTests
{
    [Fact]
    public async Task HttpMinimalApi_SerializesAcquisitionEnumsAsStrings()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Services.AddFlowPilotOpenApi();

        await using var app = builder.Build();
        app.MapGet("/test/acquisition", () => Results.Ok(CreateSampleAcquisition()));
        await app.StartAsync();

        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
            var rawJson = await client.GetStringAsync("/test/acquisition");
            using var doc = JsonDocument.Parse(rawJson);

            var stateProp = doc.RootElement.GetProperty("state");
            var coverageProp = doc.RootElement.GetProperty("coverageState");
            Assert.Equal(JsonValueKind.String, stateProp.ValueKind);
            Assert.Equal("Completed", stateProp.GetString());
            Assert.Equal(JsonValueKind.String, coverageProp.ValueKind);
            Assert.Equal("Full", coverageProp.GetString());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task SignalRHub_SerializesHubEventEnumsAsStringsOverWebSocket()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Services.AddFlowPilotSignalR();

        await using var app = builder.Build();
        app.MapHub<AcquisitionHub>("/hubs/acquisitions");
        app.MapPost("/test/emit", async (IHubContext<AcquisitionHub> hub) =>
        {
            var acq = CreateSampleAcquisition();
            var evt = new AcquisitionUpdatedHubEvent(
                acq.AcquisitionId,
                acq.InstrumentId,
                acq.State,
                acq.State.ToString(),
                acq.CoverageState,
                acq.CoverageState.ToString(),
                acq.ReceivedPointCount,
                acq.ExpectedPointCount,
                acq.ArtifactId,
                acq.FailureReason,
                acq.SampleLabel,
                acq.Version,
                acq.UpdatedAtUtc);
            await hub.Clients.All.SendAsync(AcquisitionHubEvents.AcquisitionUpdated, evt);
            return Results.Ok();
        });
        await app.StartAsync();

        try
        {
            var baseUri = new Uri(app.Urls.First());
            var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);

            await using var connection = new HubConnectionBuilder()
                .WithUrl(new Uri(baseUri, "/hubs/acquisitions"), o => o.Transports = HttpTransportType.WebSockets)
                .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
                .Build();

            connection.On<JsonElement>(AcquisitionHubEvents.AcquisitionUpdated, payload => received.TrySetResult(payload.Clone()));
            await connection.StartAsync();

            using var client = new HttpClient { BaseAddress = baseUri };
            var resp = await client.PostAsync("/test/emit", content: null);
            resp.EnsureSuccessStatusCode();

            var payload = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JsonValueKind.String, payload.GetProperty("state").ValueKind);
            Assert.Equal("Completed", payload.GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.String, payload.GetProperty("coverageState").ValueKind);
            Assert.Equal("Full", payload.GetProperty("coverageState").GetString());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task OpenApiDocument_EmitsStringEnumsAndIncludesSignalRHubEventSchemas()
    {
        var openApiJson = await OpenApiSetup.GenerateOpenApiJsonAsync();
        using var doc = JsonDocument.Parse(openApiJson);
        var schemas = doc.RootElement.GetProperty("components").GetProperty("schemas");

        AssertStringEnumSchema(schemas.GetProperty("AcquisitionState"), "Accepted", "Completed", "Unknown", "Rejected");
        AssertStringEnumSchema(schemas.GetProperty("SpectrumCoverageState"), "None", "Partial", "Full");

        Assert.True(schemas.TryGetProperty("AcquisitionUpdatedHubEvent", out var updatedEvent));
        Assert.True(schemas.TryGetProperty("SpectrumChunkStagedHubEvent", out _));
        Assert.True(schemas.TryGetProperty("SystemStatusChangedHubEvent", out _));
        Assert.True(schemas.TryGetProperty("InstrumentTelemetryUpdatedHubEvent", out _));

        Assert.Equal("#/components/schemas/AcquisitionState",
            updatedEvent.GetProperty("properties").GetProperty("state").GetProperty("$ref").GetString());
        Assert.Equal("#/components/schemas/SpectrumCoverageState",
            updatedEvent.GetProperty("properties").GetProperty("coverageState").GetProperty("$ref").GetString());

        var telemetryEvent = schemas.GetProperty("InstrumentTelemetryUpdatedHubEvent");
        var telemetryOneOf = telemetryEvent.GetProperty("properties").GetProperty("telemetry").GetProperty("oneOf").EnumerateArray().ToArray();
        Assert.Contains(telemetryOneOf, item => item.TryGetProperty("type", out var t) && t.GetString() == "null");
        Assert.Contains(telemetryOneOf, item => item.TryGetProperty("$ref", out var r) && r.GetString() == "#/components/schemas/InstrumentTelemetryDto");

        var chunkEvent = schemas.GetProperty("SpectrumChunkStagedHubEvent");
        Assert.Equal("#/components/schemas/SpectrumPointJsonDto",
            chunkEvent.GetProperty("properties").GetProperty("points").GetProperty("items").GetProperty("$ref").GetString());
    }

    private static void AssertStringEnumSchema(JsonElement schema, params string[] expectedValues)
    {
        var enumItems = schema.GetProperty("enum").EnumerateArray().ToArray();
        Assert.NotEmpty(enumItems);
        Assert.All(enumItems, item => Assert.Equal(JsonValueKind.String, item.ValueKind));
        var values = enumItems.Select(e => e.GetString()).ToHashSet(StringComparer.Ordinal);
        foreach (var expected in expectedValues)
        {
            Assert.Contains(expected, values);
        }
    }

    private static AcquisitionRecord CreateSampleAcquisition()
    {
        var now = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        return new AcquisitionRecord(
            AcquisitionId: Guid.NewGuid(),
            RequestId: Guid.NewGuid(),
            InstrumentId: "inst-phoenix-1",
            OperationId: Guid.NewGuid(),
            SampleLabel: "ContractTest",
            MethodSnapshot: new PassiveScanMethodSnapshot(600, 500, 1, 7, 101, "PassiveScan", 1, "digest"),
            CoverageState: SpectrumCoverageState.Full,
            ReceivedPointCount: 101,
            ExpectedPointCount: 101,
            ArtifactId: Guid.NewGuid(),
            State: AcquisitionState.Completed,
            FailureReason: null,
            Version: 3,
            CreatedAtUtc: now,
            UpdatedAtUtc: now);
    }
}
