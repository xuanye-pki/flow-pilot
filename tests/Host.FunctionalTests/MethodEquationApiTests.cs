using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    [FolderDeleteAcceptanceFact]
    public async Task SharedEquationPreviewVectorsUseActualServerEvaluation()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var vectors = JsonNode.Parse(await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "equation-preview-vectors.json")))!;
        foreach (var (group, route) in new[] { ("numeric", $"{MethodsUrl}/equation-preview"), ("spectrum", ScratchSpectrumUrl) })
        foreach (var vector in vectors[group]!.AsArray())
        {
            using var response = await client.PostAsJsonAsync(route, vector!["request"]);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{vector["name"]}: {(int)response.StatusCode}");
            if (group == "spectrum") Assert.True(response.Headers.CacheControl?.NoStore);
            var actual = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            foreach (var (field, value) in vector["expected"]!.AsObject())
            {
                if (field == "diagnostic")
                {
                    foreach (var (key, detail) in value!.AsObject())
                        Assert.True(JsonNode.DeepEquals(detail, actual[field]?[key]),
                            $"{vector["name"]}: {field}.{key}: expected {detail}, actual {actual[field]?[key]}");
                }
                else if (field == "scalar" && value is not null)
                    Assert.Equal(value.GetValue<double>(), actual[field]!.GetValue<double>(), 12);
                else
                    Assert.True(JsonNode.DeepEquals(value, actual[field]), $"{vector["name"]}: {field}: expected {value}, actual {actual[field]}");
            }
        }
    }

    [Fact]
    public async Task EquationPreviewAndExactRawDraftReopenWithoutPersistingPreviewValuesOrAllowingPublication()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();

        var catalog = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/equation-functions"))!;
        Assert.Equal("equation-numeric-preview/4", catalog["version"]!.GetValue<string>());
        Assert.Equal(47, catalog["functions"]!.AsArray().Count);
        Assert.Equal(28, catalog["functions"]!.AsArray().Count(item => item!["supportsOfflinePreview"]!.GetValue<bool>()));

        var step = ProcessingStep("Equation", Guid.Parse("697780b6-b581-477a-b1f5-74bebd843258"));
        step["parameters"]!["variableName"] = "Estimate";
        var configuration = WithProcessing(ProcessingScan(), new(step));
        var requestId = Guid.NewGuid();
        const string name = "Equation draft";
        using var create = await client.PostAsJsonAsync(MethodsUrl, new { requestId, name, configuration });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var legacy = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("p1-3dbc67c1b57c2eb108e950a576e0ea92bc536276d66b6a65db890665b3705fab",
            legacy["processingRevision"]!.GetValue<string>());
        var id = legacy["methodId"]!.GetValue<Guid>();
        var methodUrl = $"{MethodsUrl}/{id}";
        var equation = JsonNode.Parse("""
            {"kind":"Formula","text":"  Mean([Abs A]+[Abs B])  ",
             "operands":[{"name":"Abs A","shape":"NumericSeries","scope":"Sample","unit":"Abs","isResult":false},
                         {"name":"Abs B","shape":"NumericSeries","scope":"Sample","unit":"Abs","isResult":true}]}
            """)!.AsObject();
        step["equation"] = equation;
        using var save = await client.PutAsJsonAsync($"{methodUrl}/draft",
            new { expectedDraftVersion = 1, name, configuration });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var saved = (await save.Content.ReadFromJsonAsync<JsonObject>())!;
        var savedRevision = saved["processingRevision"]!.GetValue<string>();
        Assert.NotEqual(legacy["processingRevision"]!.GetValue<string>(), savedRevision);

        await using var secondHost = await fixture.ReopenAsync();
        using var secondClient = secondHost.CreateClient();
        var reopened = (await secondClient.GetFromJsonAsync<JsonObject>(methodUrl))!;
        var raw = reopened["configuration"]!["processing"]!["preProcessChain"]![0]!["equation"];
        Assert.True(JsonNode.DeepEquals(equation, raw));
        var values = JsonNode.Parse("""
            [{"name":"Abs A","rows":[{"sampleId":"S1","value":1},{"sampleId":"S2","value":2},{"sampleId":"S4","value":4}]},
             {"name":"abs b","rows":[{"sampleId":"S4","value":40},{"sampleId":"S2","value":null},{"sampleId":"S1","value":10}]}]
            """);
        using var preview = await secondClient.PostAsJsonAsync($"{MethodsUrl}/equation-preview", new { equation = raw, values });
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var result = (await preview.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("Ready", result["state"]!.GetValue<string>());
        Assert.Equal("SampleCustom", result["target"]!.GetValue<string>());
        Assert.Equal(27.5, result["scalar"]!.GetValue<double>());
        Assert.Equal("Abs", result["unit"]!.GetValue<string>());

        var rms = equation.DeepClone().AsObject();
        rms["text"] = "RMS([Abs A])";
        rms["operands"]!.AsArray().RemoveAt(1);
        foreach (var magnitude in new[] { 1e-200, 1e200 })
        {
            var rmsValues = new[] { new { name = "Abs A", rows = new[]
            {
                new { sampleId = "S1", value = (double?)magnitude },
                new { sampleId = "S2", value = (double?)null },
                new { sampleId = "S4", value = (double?)-magnitude },
            } } };
            using var rmsPreview = await secondClient.PostAsJsonAsync(
                $"{MethodsUrl}/equation-preview", new { equation = rms, values = rmsValues });
            Assert.Equal(HttpStatusCode.OK, rmsPreview.StatusCode);
            var rmsResult = (await rmsPreview.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("Ready", rmsResult["state"]!.GetValue<string>());
            Assert.Equal("SampleCustom", rmsResult["target"]!.GetValue<string>());
            Assert.Equal("Abs", rmsResult["unit"]!.GetValue<string>());
            Assert.Equal(magnitude, rmsResult["scalar"]!.GetValue<double>());
            Assert.Null(rmsResult["diagnostic"]);

            var deviation = rms.DeepClone();
            deviation["text"] = "SD([Abs A])";
            using var deviationPreview = await secondClient.PostAsJsonAsync(
                $"{MethodsUrl}/equation-preview", new { equation = deviation, values = rmsValues });
            Assert.Equal(HttpStatusCode.OK, deviationPreview.StatusCode);
            var deviationResult = (await deviationPreview.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal("Ready", deviationResult["state"]!.GetValue<string>());
            Assert.Equal("SampleCustom", deviationResult["target"]!.GetValue<string>());
            Assert.Equal("Abs", deviationResult["unit"]!.GetValue<string>());
            Assert.InRange(deviationResult["scalar"]!.GetValue<double>() / (magnitude * Math.Sqrt(2)), 1 - 2e-15, 1 + 2e-15);
            Assert.Null(deviationResult["diagnostic"]);
        }

        var comparison = equation.DeepClone().AsObject();
        comparison["text"] = "  [Abs A] >= [Abs B]  ";
        var comparisonValues = values!.DeepClone();
        comparisonValues[1]!["rows"]![2]!["value"] = 0d; // S1 only; S2 is missing, S4 stays lower on the left.
        using var compared = await secondClient.PostAsJsonAsync($"{MethodsUrl}/equation-preview",
            new { equation = comparison, values = comparisonValues });
        Assert.Equal(HttpStatusCode.OK, compared.StatusCode);
        var flags = (await compared.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("Ready", flags["state"]!.GetValue<string>());
        Assert.Equal("SampleResult", flags["target"]!.GetValue<string>());
        Assert.Null(flags["unit"]);
        var flagRows = flags["rows"]!.AsArray();
        Assert.Equal(new[] { "S1", "S2", "S4" }, flagRows.Select(row => row!["sampleId"]!.GetValue<string>()).ToArray());
        Assert.Equal(1d, flagRows[0]!["value"]!.GetValue<double>());
        Assert.Null(flagRows[1]!["value"]);
        Assert.Equal("MissingNumericValue", flagRows[1]!["diagnostic"]!["code"]!.GetValue<string>());
        Assert.Equal(0d, flagRows[2]!["value"]!.GetValue<double>());
        Assert.Null(flagRows[2]!["diagnostic"]);

        var logic = comparison.DeepClone().AsObject();
        logic["text"] = "  Not ([Abs A] < [Abs B]) And [Abs A] >= [Abs B]  ";
        using var checkedLogic = await secondClient.PostAsJsonAsync($"{MethodsUrl}/equation-preview",
            new { equation = logic, values = comparisonValues });
        Assert.Equal(HttpStatusCode.OK, checkedLogic.StatusCode);
        var logicResult = (await checkedLogic.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("Ready", logicResult["state"]!.GetValue<string>());
        Assert.Equal("SampleResult", logicResult["target"]!.GetValue<string>());
        Assert.Null(logicResult["unit"]);
        var logicRows = logicResult["rows"]!.AsArray();
        Assert.Equal(new[] { "S1", "S2", "S4" }, logicRows.Select(row => row!["sampleId"]!.GetValue<string>()).ToArray());
        Assert.Equal(1d, logicRows[0]!["value"]!.GetValue<double>());
        Assert.Null(logicRows[1]!["value"]);
        Assert.Equal("MissingNumericValue", logicRows[1]!["diagnostic"]!["code"]!.GetValue<string>());
        Assert.Equal(0d, logicRows[2]!["value"]!.GetValue<double>());
        Assert.Null(logicRows[2]!["diagnostic"]);

        Assert.True(JsonNode.DeepEquals(reopened, await secondClient.GetFromJsonAsync<JsonObject>(methodUrl)));
        Assert.DoesNotContain("S4", string.Join(' ', (await fixture.ReadDraftVersionsAsync(id)).Select(x => x.Configuration)));

        var invalid = equation.DeepClone().AsObject();
        invalid["text"] = "   Mean([";
        step["equation"] = invalid;
        using var preserve = await secondClient.PutAsJsonAsync($"{methodUrl}/draft",
            new { expectedDraftVersion = 2, name, configuration });
        Assert.Equal(HttpStatusCode.OK, preserve.StatusCode);
        var after = (await secondClient.GetFromJsonAsync<JsonObject>(methodUrl))!;
        Assert.True(JsonNode.DeepEquals(invalid, after["configuration"]!["processing"]!["preProcessChain"]![0]!["equation"]));
        var historical = (await secondClient.GetFromJsonAsync<JsonObject>($"{methodUrl}/processing-revisions/{savedRevision}"))!;
        Assert.True(JsonNode.DeepEquals(equation, historical["configuration"]!["preProcessChain"]![0]!["equation"]));

        using var publish = await secondClient.PostAsJsonAsync($"{methodUrl}/revisions",
            new { expectedDraftVersion = 3, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, publish.StatusCode);
        Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(id));
    }

    [Fact]
    public async Task NumericSeriesOnlySignaturesReopenAndDistinguishMissingInvalidAndValidZero()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        var methodsCatalog = (await client.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/equation-functions"))!;
        var functions = methodsCatalog["functions"]!.AsArray();
        Assert.Equal("Numeric series, unitless scalar position", functions.Single(item => item!["name"]!.GetValue<string>() == "Index")!["previewSignature"]!.GetValue<string>());
        var yvalFunction = Assert.Single(functions, item => item!["name"]!.GetValue<string>() == "Yval")!;
        Assert.True(yvalFunction["supportsOfflinePreview"]!.GetValue<bool>());
        Assert.Equal(2, yvalFunction["previewMaxArguments"]!.GetValue<int>());
        Assert.Equal("Numeric series, unitless scalar position", yvalFunction["previewSignature"]!.GetValue<string>());

        var step = ProcessingStep("Equation", Guid.NewGuid());
        step["equation"] = JsonNode.Parse("""
            {"kind":"Formula","text":"  Gradient([X],[Y])  ","operands":[
               {"name":"X","shape":"NumericSeries","scope":"Standard"},
               {"name":"Y","shape":"NumericSeries","scope":"Standard"}]}
            """);
        var configuration = WithProcessing(ProcessingScan(), new(step));
        using var save = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Numeric regression", configuration });
        Assert.Equal(HttpStatusCode.Created, save.StatusCode);
        var saved = (await save.Content.ReadFromJsonAsync<JsonObject>())!;
        var methodId = saved["methodId"]!.GetValue<Guid>();
        await using var secondHost = await fixture.ReopenAsync();
        using var second = secondHost.CreateClient();
        var reopened = (await second.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{methodId}"))!;
        var equation = reopened["configuration"]!["processing"]!["preProcessChain"]![0]!["equation"]!.AsObject();
        Assert.Equal("  Gradient([X],[Y])  ", equation["text"]!.GetValue<string>());
        var values = JsonNode.Parse("""
            [{"name":"X","rows":[{"sampleId":"s4","value":4},{"sampleId":"s2","value":2},{"sampleId":"s1","value":1},{"sampleId":"s3","value":null}]},
             {"name":"Y","rows":[{"sampleId":"s1","value":10},{"sampleId":"s3","value":30},{"sampleId":"s2","value":null},{"sampleId":"s4","value":40}]}]
            """)!.AsArray();
        async Task<JsonObject> Preview(JsonObject definition, JsonArray operands)
        {
            using var post = await second.PostAsJsonAsync($"{MethodsUrl}/equation-preview", new { equation = definition, values = operands });
            Assert.Equal(HttpStatusCode.OK, post.StatusCode);
            return (await post.Content.ReadFromJsonAsync<JsonObject>())!;
        }
        var gradient = await Preview(equation, values);
        Assert.Equal("StandardCustom", gradient["target"]!.GetValue<string>());
        Assert.Equal(10d, gradient["scalar"]!.GetValue<double>(), 12);

        var constant = values.DeepClone().AsArray();
        foreach (var row in constant[1]!["rows"]!.AsArray()) row!["value"] = 100000000000000.1d;
        var zero = await Preview(equation, constant);
        Assert.Equal("Ready", zero["state"]!.GetValue<string>());
        Assert.Equal(0d, zero["scalar"]!.GetValue<double>());
        var candidate = equation.DeepClone().AsObject();
        candidate["text"] = "  Gradient([Y],[X])";
        var invalid = await Preview(candidate, constant);
        Assert.Null(invalid["scalar"]);
        Assert.Equal("UndefinedGradient", invalid["diagnostic"]!["code"]!.GetValue<string>());
        Assert.Equal(2, invalid["diagnostic"]!["start"]!.GetValue<int>());

        candidate["text"] = "Correl([X],[Y])";
        Assert.Equal("UndefinedCorrelation", (await Preview(candidate, constant))["diagnostic"]!["code"]!.GetValue<string>());
        candidate["text"] = "Correl([Y],[X])";
        Assert.Equal("UndefinedCorrelation", (await Preview(candidate, constant))["diagnostic"]!["code"]!.GetValue<string>());

        candidate["text"] = "Index([Y], 2.5)";
        var missing = await Preview(candidate, values);
        Assert.Null(missing["scalar"]);
        Assert.Equal("MissingNumericValue", missing["diagnostic"]!["code"]!.GetValue<string>());
        candidate["text"] = "Index([Y], 3.5)";
        Assert.Equal(40d, (await Preview(candidate, values))["scalar"]!.GetValue<double>());

        // Yval in typed numeric preview is positional; the separate spectrum route still reads nm.
        var yval = JsonNode.Parse("""
            {"kind":"Formula","text":"  Yval([Values],[Position])  ","operands":[
               {"name":"Values","shape":"NumericSeries","scope":"Standard","unit":"Abs"},
               {"name":"Position","shape":"Scalar","scope":"Sample"}]}
            """)!.AsObject();
        var positional = JsonNode.Parse("""
            [{"name":"Values","rows":[{"sampleId":"r-z","value":6},{"sampleId":"r-a","value":0},{"sampleId":"r-b","value":null}]},
             {"name":"Position","scalar":1.5}]
            """)!.AsArray();
        var yvalZero = await Preview(yval, positional);
        Assert.Equal("Ready", (string?)yvalZero["state"]);
        Assert.Equal("StandardCustom", (string?)yvalZero["target"]);
        Assert.Equal("Scalar", (string?)yvalZero["shape"]);
        Assert.Equal("Abs", (string?)yvalZero["unit"]);
        Assert.Equal(0d, yvalZero["scalar"]!.GetValue<double>());
        Assert.Null(yvalZero["rows"]);
        positional[1]!["scalar"] = 2.5;
        var yvalMissing = await Preview(yval, positional);
        Assert.Equal("Invalid", (string?)yvalMissing["state"]);
        Assert.Null(yvalMissing["scalar"]);
        Assert.Equal("MissingNumericValue", (string?)yvalMissing["diagnostic"]!["code"]);
        Assert.Equal(7, (int?)yvalMissing["diagnostic"]!["start"]);

        yval["operands"]![1]!["unit"] = "nm";
        Assert.Equal("DimensionlessInputRequired", (string?)(await Preview(yval, positional))["diagnostic"]!["code"]);
        Assert.True(JsonNode.DeepEquals(reopened, await second.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{methodId}")));
        Assert.DoesNotContain("\"s4\"", string.Join(' ', (await fixture.ReadDraftVersionsAsync(methodId)).Select(row => row.Configuration)));
        Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(methodId));
    }

    [Fact]
    public async Task TrigPreviewKeepsSignedZeroAndDoesNotTreatLabelsAsNumericContent()
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        const string body = """
            {"equation":{"kind":"Formula","text":"Atan2([Y \"SIGNED_ZERO\"], -1)","operands":[
              {"name":"Y \"SIGNED_ZERO\"","shape":"NumericSeries","scope":"Sample"}]},
             "values":[{"name":"Y \"SIGNED_ZERO\"","scalar":null,"rows":[
              {"sampleId":"row \"SIGNED_ZERO\"","value":-0.0},{"sampleId":"pos","value":0.0},{"sampleId":"missing","value":null}]}]}
            """;
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var preview = await client.PostAsync($"{MethodsUrl}/equation-preview", content);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var result = (await preview.Content.ReadFromJsonAsync<JsonObject>())!;
        var rows = result["rows"]!.AsArray();
        Assert.Equal("row \"SIGNED_ZERO\"", rows[0]!["sampleId"]!.GetValue<string>());
        Assert.Equal(-Math.PI, rows[0]!["value"]!.GetValue<double>(), 12);
        Assert.Equal(Math.PI, rows[1]!["value"]!.GetValue<double>(), 12);
        Assert.Equal("MissingNumericValue", rows[2]!["diagnostic"]!["code"]!.GetValue<string>());
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
    }

    [Theory]
    [InlineData("  Sqrt([A])", "InvalidNumericDomain", 2, 4, -1d)]
    [InlineData("2/[A]", "DivisionByZero", 1, 1, 0d)]
    public async Task EquationPreviewCarriesPerRowRuntimeSpansAndSeparateMissingValues(
        string text, string error, int start, int length, double invalidValue)
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        var values = new[] { new { name = "A", rows = new[]
        {
            new { sampleId = "s1", value = (double?)invalidValue },
            new { sampleId = "s2", value = (double?)null },
            new { sampleId = "s3", value = (double?)4 },
        } } };
        using var preview = await client.PostAsJsonAsync($"{MethodsUrl}/equation-preview", new
        {
            equation = new { kind = "Formula", text, operands = new[] { new { name = "A", shape = "NumericSeries", scope = "Sample" } } },
            values,
        });
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var data = (await preview.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("Ready", data["state"]!.GetValue<string>());
        var rows = data["rows"]!.AsArray();
        var invalid = rows[0]!["diagnostic"]!;
        Assert.Equal(error, invalid["code"]!.GetValue<string>());
        Assert.Equal((start, length), (invalid["start"]!.GetValue<int>(), invalid["length"]!.GetValue<int>()));
        Assert.NotEmpty(invalid["message"]!.GetValue<string>());
        Assert.Null(rows[0]!["value"]);
        Assert.Null(rows[1]!["value"]);
        Assert.Equal("MissingNumericValue", rows[1]!["diagnostic"]!["code"]!.GetValue<string>());
        Assert.Null(rows[2]!["diagnostic"]);
        Assert.True(rows[2]!["value"]!.GetValue<double>() is 0.5d or 2d);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
    }

    [Theory]
    [InlineData("""[{"name":"undeclared","scalar":6}]""")]
    [InlineData("""[{"name":"A","rows":[{"sampleId":"s","value":1},{"sampleId":"s","value":2}]}]""")]
    [InlineData("""[{"name":"A","rows":[]},{"name":"a","rows":[]}]""")]
    [InlineData("""[{"name":"A","rows":[{"sampleId":"s","value":1e9999}]}]""")]
    [InlineData("""[{"name":"A","scalar":6}]""")]
    public async Task EquationPreviewRejectsUnknownDuplicateWrongShapeAndNonFiniteInputs(string payload)
    {
        var connection = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await using var fixture = await MethodApiFixture.StartAsync(connection);
        using var client = fixture.CreateClient();
        using var rejected = await client.PostAsJsonAsync($"{MethodsUrl}/equation-preview", new
        {
            equation = new { kind = "Formula", text = "[A]", operands = new[] { new { name = "A", shape = "NumericSeries", scope = "Sample" } } },
            values = JsonNode.Parse(payload),
        });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
    }
}
