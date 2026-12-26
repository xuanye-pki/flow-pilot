using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using FlowPilot.Modules.ScientificProcessing;
using FlowPilot.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using FlowPilot.Tests.Support;

namespace FlowPilot.Tests.Host;

public sealed class MethodEquationSpectrumKestrelTests
{
    private const string ScratchSpectrumUrl = "/api/methods/equation-spectrum-preview";
    private const string BasicScratchRequest = """
        {"formula":"Yval([Spectrum], 251)","operandName":"Spectrum","yUnit":"A","points":[{"x":250,"y":1},{"x":252,"y":5}]}
        """;

    [Fact]
    public async Task ScratchSpectrumKestrelNeedsNoMethodOrStorageServicesAndBoundsJsonBeforeParsing()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddScientificProcessingModule();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        app.MapGroup("/api/methods").MapEquationPreview();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(Assert.Single(app.Urls)) };

        using var wrongMedia = await client.PostAsync(ScratchSpectrumUrl, new StringContent(BasicScratchRequest, Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongMedia.StatusCode);
        Assert.Empty(await wrongMedia.Content.ReadAsByteArrayAsync());

        using var accepted = await PostScratchJsonAsync(client, BasicScratchRequest);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.True(accepted.Headers.CacheControl?.NoStore);
        var result = (await accepted.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(3d, result["scalar"]!.GetValue<double>());
        using var signed = await PostScratchJsonAsync(client, BasicScratchRequest
            .Replace("[Spectrum], 251", "[Spectrum], 250").Replace(":1}", ":-0}"));
        var signedValue = (await signed.Content.ReadFromJsonAsync<JsonObject>())!["scalar"]!.GetValue<double>();
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0d), BitConverter.DoubleToInt64Bits(signedValue));
        using var indexedZero = await PostScratchJsonAsync(client, BasicScratchRequest
            .Replace("Yval([Spectrum], 251)", "Index([Spectrum], .5)").Replace(":1}", ":-0}"));
        Assert.Equal(HttpStatusCode.OK, indexedZero.StatusCode);
        Assert.True(indexedZero.Headers.CacheControl?.NoStore);
        var indexedZeroBody = (await indexedZero.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("Ready", (string?)indexedZeroBody["state"]);
        Assert.Equal("A", (string?)indexedZeroBody["unit"]);
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0d), BitConverter.DoubleToInt64Bits(indexedZeroBody["scalar"]!.GetValue<double>()));

        // Opt-in only; a descending trace resolves an exact tie to the earlier stored row.
        const string discrete = """
            {"formula":"Yval([Spectrum], 255.5)","operandName":"Spectrum","yUnit":"%T","points":[{"x":256,"y":12},{"x":255,"y":0},{"x":250,"y":5}]}
            """;
        foreach (var (formula, enabled, expected) in new (string, bool?, double?)[]
        {
            ("Yval([Spectrum], 255.5)", null, 6),
            ("Yval([Spectrum], 255.5)", false, 6),
            ("Yval([Spectrum], 255.5)", true, 12),
            ("Yval([Spectrum], 255)", true, 0),
            ("Yval([Spectrum], 254)", true, 1),
            ("Yval([Spectrum], 256.5)", true, 12),
            ("Yval([Spectrum], 256.51)", true, null),
            ("YShift([Spectrum], 255.5)", true, 12),
            ("YShift([Spectrum], 255.5, 0)", true, 12),
            ("YShift([Spectrum], 255.5, 1)", true, 6),
        })
        {
            var payload = JsonNode.Parse(discrete)!.AsObject();
            payload["formula"] = formula;
            if (enabled.HasValue) payload["preferDiscreteWavelengths"] = enabled.Value;
            using var response = await PostScratchJsonAsync(client, payload.ToJsonString());
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var value = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            if (expected.HasValue)
            {
                Assert.True((string?)value["state"] == "Ready", $"{formula}: {value}");
                Assert.Equal("%T", (string?)value["unit"]);
                Assert.Equal(expected.Value, value["scalar"]!.GetValue<double>(), 12);
            }
            else
            {
                Assert.Equal("Invalid", (string?)value["state"]);
                Assert.Null(value["scalar"]);
                Assert.Equal("SpectrumWavelengthOutsideRange", (string?)value["diagnostic"]!["code"]);
                Assert.Equal(17, (int)value["diagnostic"]!["start"]!);
                Assert.Equal(6, (int)value["diagnostic"]!["length"]!);
            }
        }
        using var invalidPolicy = await PostScratchJsonAsync(client, discrete.Insert(1, "\"preferDiscreteWavelengths\":\"true\","));
        Assert.Equal(HttpStatusCode.BadRequest, invalidPolicy.StatusCode);

        const int limit = 256 * 1024;
        var atLimit = BasicScratchRequest.PadRight(limit, ' ');
        using var exact = await PostScratchJsonAsync(client, atLimit, chunked: true);
        Assert.Equal(HttpStatusCode.OK, exact.StatusCode);
        foreach (var chunked in new[] { false, true })
        {
            using var oversized = await PostScratchJsonAsync(client, atLimit + " ", chunked);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
            Assert.Equal("SpectrumEquationPreviewTooLarge", (await oversized.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
        }

        foreach (var bad in new[]
        {
            "{", "null", "{}", BasicScratchRequest.Replace("\"operandName\":\"Spectrum\",", ""),
            BasicScratchRequest.Replace("\"formula\":", "\"acquisitionId\":\"synthetic\",\"formula\":"),
            BasicScratchRequest.Replace("\"x\":250", "\"xUnit\":\"nm\",\"x\":250"),
            BasicScratchRequest.Replace("\"x\":250", "\"x\":\"250\""),
            BasicScratchRequest.Replace("\"x\":250", "\"x\":1e999"),
            BasicScratchRequest.Replace("\"y\":1", "\"y\":null"),
            BasicScratchRequest.Replace("\"y\":1", "\"y\":1e999"),
            BasicScratchRequest.Replace("\"x\":250,\"y\":1", "\"x\":250"),
            BasicScratchRequest.Replace("{\"x\":250,\"y\":1}", "null"),
            BasicScratchRequest.Replace("\"yUnit\":\"A\"", "\"yUnit\":\"a\""),
            BasicScratchRequest.Replace("\"operandName\":\"Spectrum\"", "\"operandName\":\" Spectrum\""),
            BasicScratchRequest.Replace("\"operandName\":\"Spectrum\"", "\"operandName\":\"[Spectrum]\""),
            BasicScratchRequest.Replace("\"operandName\":\"Spectrum\"", "\"operandName\":\"Spéctrum\""),
        })
        {
            using var response = await PostScratchJsonAsync(client, bad);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var invalid = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("SpectrumEquationPreviewRequestInvalid", invalid["code"]!.GetValue<string>());
            Assert.True(response.Headers.CacheControl?.NoStore);
        }

        var points = Enumerable.Range(0, 4_001).Select(i => new { x = i + 250, y = 1 }).ToArray();
        using var max = await client.PostAsJsonAsync(ScratchSpectrumUrl,
            new { formula = "Npts([Spectrum])", operandName = "Spectrum", yUnit = "A", points = points.Take(4_000) });
        Assert.Equal(4_000d, (await max.Content.ReadFromJsonAsync<JsonObject>())!["scalar"]!.GetValue<double>());
        using var tooMany = await client.PostAsJsonAsync(ScratchSpectrumUrl,
            new { formula = "Npts([Spectrum])", operandName = "Spectrum", yUnit = "A", points });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal("SpectrumEquationPreviewRequestInvalid", (await tooMany.Content.ReadFromJsonAsync<JsonObject>())!["code"]!.GetValue<string>());
    }

    private static async Task<HttpResponseMessage> PostScratchJsonAsync(HttpClient client, string body, bool chunked = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ScratchSpectrumUrl);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        if (chunked) request.Headers.TransferEncodingChunked = true;
        return await client.SendAsync(request);
    }
}

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodEquationSpectrumApiTests : MethodApiTestBase
{
    [PostgresRequiredFact]
    public async Task ScratchSpectrumSupportsOnlyVerifiedFunctionsAndDoesNotChangeThePostgresDraft()
    {
        var connection = PostgresTestEnvironment.RequireConnectionString();
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        var config = WithProcessing(ProcessingScan(), new(ProcessingStep("Equation", Guid.NewGuid())));
        using var created = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Scratch preview assertion", configuration = config });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        var methodUrl = $"{MethodsUrl}/{id}";
        var before = (await client.GetFromJsonAsync<JsonObject>(methodUrl))!;
        var beforeHistory = await fixture.ReadDraftVersionsAsync(id);
        var version = before["processingRevision"]!.GetValue<string>();
        var revisionUrl = $"{methodUrl}/processing-revisions/{version}";
        var beforeRevision = await client.GetFromJsonAsync<JsonObject>(revisionUrl);

        var spectrum = new[] { new { x = 250, y = 1d }, new { x = 252, y = 5d }, new { x = 255, y = 6d }, new { x = 260, y = 10d } };
        foreach (var (formula, value, unit) in new (string, double, string?)[]
        {
            ("Npts([Spectrum])", 4, null), ("Start([Spectrum])", 250, "nm"), ("End([Spectrum])", 260, "nm"),
            ("Interval([Spectrum])", 2, "nm"), ("Yval([Spectrum], 251)", 3, "%T"),
            ("Index([Spectrum], .5)", 1, "%T"), ("Index([Spectrum], 1.5)", 5, "%T"),
            ("Index([Spectrum], 4.499999999999999)", 10, "%T"),
            ("MetaD([Spectrum], \"npts\")", 4, null), ("MetaD([Spectrum], 'start')", 250, "nm"),
            ("MetaD([Spectrum], \"END\")", 260, "nm"), ("MetaD([Spectrum], ' interval ')", 2, "nm"),
            ("Trend([Spectrum], 255, 252)", 1d / 3d, "%T/nm"), ("RCoeff([Spectrum], 252, 255)", 1, null),
            ("YShift([Spectrum], 254, 4)", 5.5, "%T"), ("YShift([Spectrum], 254, 0)", 5d + 2d / 3d, "%T"),
            ("Mean([Spectrum])", 5.5, "%T"), ("Mean([Spectrum], 254, 251)", 5, "%T"),
            ("SD([Spectrum])", Math.Sqrt(41d / 3), "%T"), ("RMS([Spectrum])", Math.Sqrt(40.5), "%T"),
            ("Ymax([Spectrum], 255, 252)", 6, "%T"), ("Ymin([Spectrum])", 1, "%T"),
            ("XYmax([Spectrum])", 260, "nm"), ("XYmin([Spectrum])", 250, "nm"),
            ("PeakX([Spectrum])", 260, "nm"),
            ("Tcalc([Spectrum], 400, 800, 1.5, 3, 0)", .8, "µm"),
            ("Ri([Spectrum], 800, 400, .8, 3, 0)", 1.5, null),
            ("PeakX([Spectrum], 255, 252, 10)", 255, "nm"),
            ("PeakX([Spectrum], 252, 255, 10, 1)", 252, "nm"),
            ("Area([Spectrum], 250, 252)", 6, "%T·nm"), ("Xval([Spectrum], 3)", 251, "nm"),
            ("Area([Spectrum], 250, 252, 251)", 0, "%T·nm"),
            ("Area([Spectrum], 252, 250, 250, 255)", 2, "%T·nm"),
            ("Height([Spectrum], 252, 250, 260)", 2.2, "%T"), ("MaxHt([Spectrum], 250, 260, 250, 260)", 0, "%T"),
        })
        {
            using var response = await client.PostAsJsonAsync(ScratchSpectrumUrl, new { formula, operandName = "Spectrum", yUnit = "%T", points = spectrum });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var result = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("Ready", result["state"]!.GetValue<string>());
            Assert.Equal("Scalar", result["shape"]!.GetValue<string>());
            Assert.Equal(value, result["scalar"]!.GetValue<double>(), 12);
            Assert.Equal(unit, result["unit"]?.GetValue<string>());
            Assert.Null(result["rows"]);
        }

        foreach (var (formula, points, expected) in new[]
        {
            ("SD([Spectrum])", new[] { new { x = 250, y = .1 }, new { x = 252, y = .1 }, new { x = 255, y = .1 } }, 0d),
            ("RMS([Spectrum])", new[] { new { x = 250, y = 1e-300 } }, 1e-300),
        })
        {
            using var response = await client.PostAsJsonAsync(ScratchSpectrumUrl, new { formula, operandName = "Spectrum", yUnit = "A", points });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("Ready", result["state"]!.GetValue<string>());
            Assert.Equal(expected, result["scalar"]!.GetValue<double>());
        }

        var crossings = new[] { new { x = 400, y = 0d }, new { x = 410, y = 2d },
            new { x = 420, y = 0d }, new { x = 430, y = 2d } };
        foreach (var (direction, expected) in new[] { (1, 425d), (2, 405d) })
        {
            using var response = await client.PostAsJsonAsync(ScratchSpectrumUrl, new
            {
                formula = $"Xval([Spectrum], 1, 430, 400, {direction})", operandName = "Spectrum", yUnit = "A",
                points = crossings.Reverse(),
            });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var result = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("Ready", result["state"]!.GetValue<string>());
            Assert.Equal(expected, result["scalar"]!.GetValue<double>());
            Assert.Equal("nm", result["unit"]!.GetValue<string>());
        }

        using var descending = await client.PostAsJsonAsync(ScratchSpectrumUrl,
            new { formula = "MetaD([Spectrum], 'start')", operandName = "Spectrum", yUnit = "A", points = spectrum.Reverse() });
        Assert.Equal(260d, (await descending.Content.ReadFromJsonAsync<JsonObject>())!["scalar"]!.GetValue<double>());
        using var descendingIndex = await client.PostAsJsonAsync(ScratchSpectrumUrl,
            new { formula = "Index([Spectrum], 1)", operandName = "Spectrum", yUnit = "A", points = spectrum.Reverse() });
        Assert.Equal(HttpStatusCode.OK, descendingIndex.StatusCode);
        Assert.Equal(10d, (await descendingIndex.Content.ReadFromJsonAsync<JsonObject>())!["scalar"]!.GetValue<double>());

        foreach (var (formula, code, offset) in new[]
        {
            ("  MetaD([Spectrum], 'speed')", "SpectrumGeometryMetadataUnavailable", 20),
            ("  MetaD([Spectrum], 10)", "SpectrumGeometryMetadataLiteralRequired", 20),
            ("  Yval([Spectrum], 500)", "SpectrumWavelengthOutsideRange", 19),
            ("  Yval([Other], 251)", "UnboundOperand", 7),
            ("  Index([Spectrum], 4.5)", "IndexOutOfRange", 20),
            ("  Index([Spectrum], 1e999)", "InvalidNumber", 20),
            ("  Index([Spectrum], [position])", "SpectrumPositionLiteralRequired", 20),
            ("  Index([Other], 1)", "UnboundOperand", 8),
            ("  YShift([Spectrum], 251, 1)", "SpectrumWindowHasNoPoints", 26),
            ("  Mean([Spectrum], 253, 254)", "SpectrumWindowHasNoPoints", 2),
            ("  Trend([Spectrum], 251, 253)", "InsufficientSpectrumRegressionPoints", 2),
            ("  PeakX([Spectrum], 252)", "WrongArgumentCount", 2),
            ("  Tcalc([Spectrum], 400, 400, 1.5, 4)", "SpectrumFringeWavelengthsEqual", 25),
            ("  Ri([Spectrum], 400, 600, 0, 4)", "SpectrumFringePropertyInvalid", 27),
            ("  Tcalc([Spectrum], 400, 600, 1.5, 4, 0, 1)", "SpectrumFringeExtendedArgumentsUnavailable", 2),
            ("  PeakX([Spectrum], 252, 255, 1, 0, 10)", "SpectrumPeakExtendedArgumentsUnavailable", 2),
            ("  PeakX([Spectrum], 253, 254)", "SpectrumWindowHasNoPoints", 2),
            ("  Area([Spectrum], 250, 252, 249)", "SpectrumBaselineAnchorOutsideRange", 29),
            ("  Area([Spectrum], 250, 252, 251, 251)", "SpectrumBaselineAnchorsMustDiffer", 34),
        })
        {
            using var response = await client.PostAsJsonAsync(ScratchSpectrumUrl, new { formula, operandName = "Spectrum", yUnit = "A", points = spectrum });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Null(result["scalar"]);
            Assert.Equal(code, result["diagnostic"]!["code"]!.GetValue<string>());
            Assert.Equal(offset, result["diagnostic"]!["start"]!.GetValue<int>());
        }

        foreach (var (points, code) in new[]
        {
            (new[] { spectrum[0], spectrum[2], spectrum[1] }, "SpectrumGeometryInvalidAxis"),
            (new[] { spectrum[0], spectrum[0] }, "SpectrumGeometryInvalidAxis"),
            (new[] { new { x = 0, y = 1d }, spectrum[0] }, "SpectrumGeometryInvalidPoints"),
        })
        {
            using var response = await client.PostAsJsonAsync(ScratchSpectrumUrl,
                new { formula = "Npts([Spectrum])", operandName = "Spectrum", yUnit = "A", points });
            var result = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Null(result["scalar"]);
            Assert.Equal(code, result["diagnostic"]!["code"]!.GetValue<string>());
        }

        await using var reopened = await fixture.ReopenAsync();
        using var afterClient = reopened.CreateClient();
        Assert.True(JsonNode.DeepEquals(before, await afterClient.GetFromJsonAsync<JsonObject>(methodUrl)));
        Assert.True(JsonNode.DeepEquals(beforeRevision, await afterClient.GetFromJsonAsync<JsonObject>(revisionUrl)));
        Assert.Equal(beforeHistory, await fixture.ReadDraftVersionsAsync(id));
        Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(id));
        var catalogue = (await afterClient.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/equation-functions"))!;
        var functions = catalogue["functions"]!.AsArray();
        Assert.Equal(28, functions.Count(f => f!["supportsOfflinePreview"]!.GetValue<bool>()));
        Assert.False(Assert.Single(functions, f => f!["name"]!.GetValue<string>() == "MetaD")!["supportsOfflinePreview"]!.GetValue<bool>());
        using var numeric = await afterClient.PostAsJsonAsync($"{MethodsUrl}/equation-preview",
            new { equation = new { kind = "Formula", text = "Yval([Spectrum], 251)", operands = Array.Empty<object>() }, values = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.OK, numeric.StatusCode);
        var unbound = (await numeric.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("Pending", (string?)unbound["state"]);
        Assert.Equal("UnboundOperand", (string?)unbound["diagnostic"]!["code"]);
        Assert.Null(unbound["scalar"]);
        using var numericRangedMean = await afterClient.PostAsJsonAsync($"{MethodsUrl}/equation-preview",
            new { equation = new { kind = "Formula", text = "Mean([Value], 251, 253)", operands = Array.Empty<object>() }, values = Array.Empty<object>() });
        Assert.Equal("SignatureUnavailable", (await numericRangedMean.Content.ReadFromJsonAsync<JsonObject>())!["diagnostic"]!["code"]!.GetValue<string>());
        using var numericMetaD = await afterClient.PostAsJsonAsync($"{MethodsUrl}/equation-preview",
            new { equation = new { kind = "Formula", text = "MetaD([Spectrum], 'start')", operands = Array.Empty<object>() }, values = Array.Empty<object>() });
        Assert.Equal("SyntaxUnavailable", (await numericMetaD.Content.ReadFromJsonAsync<JsonObject>())!["diagnostic"]!["code"]!.GetValue<string>());
    }
}
