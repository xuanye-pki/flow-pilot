using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodManualDormantCopyApiTests : MethodApiTestBase
{
    // Provisional names for the isolated acceptance draft. Do not couple this lane to prepared Save As V1–V6.
    [FolderDeleteAcceptanceTheory]
    [InlineData(false, "Clone")]
    [InlineData(false, "SaveAs")]
    [InlineData(true, "Clone")]
    [InlineData(true, "SaveAs")]
    public async Task ManualDormantCopyPreservesTheSnapshotAndAllowsOnlyActiveCoefficientsAndWaveAnalyteInSaveAs(bool discrete, string operation)
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var aware = fixture.CreateClient();
        EnableDilution(aware);
        using var old = fixture.CreateClient();
        old.DefaultRequestHeaders.Add(PreparationHeader, "1");
        var active = discrete ? DilutedConfiguration(true, out _, out _) : DissolvedConfiguration(false, out _, out _);
        var rows = active["sampleTemplate"]!["rows"]!.AsArray();
        rows[0]!["dissolvedSolid"]!["weightMg"] = " 0005.00000 ";
        rows[0]!["dissolvedSolid"]!["preparationVolumeMl"] = "005.0000";
        rows[0]!["concentration"] = "01.0000";
        rows[1]!["type"] = "Control";
        rows[1]!["sampleId"] = "Full lexical control";
        rows[1]!["concentration"] = "02.00";
        rows[1]!["dissolvedSolid"]!["weightMg"] = "+0010.00000";
        var row0 = (Guid)rows[0]!["id"]!;
        var partial = DissolvedInput("0003.25000", null);
        var allNull = DissolvedInput(null, null);
        if (discrete)
        {
            partial["dilution"] = DilutionInput("02.50000", null);
            allNull["dilution"] = DilutionInput(null, null);
        }
        rows.Add(OrdinarySample("Partial optional sample", partial));
        rows.Add(OrdinarySample("All null optional sample", allNull));
        rows.Add(OrdinarySample("No dormant object"));
        var calibration = active["calibration"]!;
        calibration["type"] = discrete ? "SlopeIntercept" : "Factor";
        calibration["factor"] = "000.40000";
        calibration["slope"] = "01.75000";
        calibration["intercept"] = "-000.12500";
        calibration["standardLevel"] = "009.00000";
        calibration["standards"] = new JsonArray(new JsonObject { ["rowId"] = row0, ["response"] = null, ["excluded"] = false });
        const string exactScan = "400.000000000000000000001";
        const string exactWave = "562.000000000000000000007";
        const string untouchedScaledWave = "650.00000";
        if (discrete)
        {
            active["wavelengths"]![0]!["wavelengthNm"] = JsonNode.Parse(exactWave);
            active["wavelengths"]![1]!["wavelengthNm"] = JsonNode.Parse(untouchedScaledWave);
        }
        else
        {
            active["acquisition"]!["endWavelengthNm"] = JsonNode.Parse(exactScan);
            active["analyticalWavelengthNm"] = JsonNode.Parse("260.000000000000000000001");
            active["quant"]!["signalStartNm"] = "260.000000000000000000001";
        }

        using var seed = await aware.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Active source", configuration = active });
        Assert.Equal(HttpStatusCode.Created, seed.StatusCode);
        var seeded = (await seed.Content.ReadFromJsonAsync<JsonObject>())!;
        var sourceId = (Guid)seeded["methodId"]!;
        var manual = seeded["configuration"]!.DeepClone();
        manual["sampleTemplate"]!["preparationMode"] = "Concentration";
        JsonNode? scanText = seeded["scanningQuantDecimalText"]?.DeepClone(), waveText = seeded["wavelengthDecimalText"]?.DeepClone();
        using var transition = await aware.PutAsJsonAsync($"{MethodsUrl}/{sourceId}/draft", new
        {
            expectedDraftVersion = 1, name = "Manual source", configuration = manual,
            // A lossless legacy numeric Wave caller can save a decimal with trailing scale.
            // Its GET companion is canonical; it must not rewrite the saved neighboring value on copy.
            scanningQuantDecimalText = scanText,
        });
        Assert.Equal(HttpStatusCode.OK, transition.StatusCode);
        var source = (await transition.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(2, (int?)source["draftVersion"]);
        Assert.True(JsonNode.DeepEquals(manual, source["configuration"]));
        Assert.True(JsonNode.DeepEquals(scanText, source["scanningQuantDecimalText"]));
        Assert.True(JsonNode.DeepEquals(waveText, source["wavelengthDecimalText"]));
        var originalHistory = await fixture.ReadDraftVersionsAsync(sourceId);
        Assert.Equal(new long[] { 2 }, originalHistory.Select(item => item.Version));
        if (discrete)
        {
            Assert.Equal("650", (string?)waveText![1]!["text"]);
            Assert.Equal(untouchedScaledWave, ReadRawSecondWavelength(Assert.Single(originalHistory).Configuration));
        }

        var expected = manual.DeepClone();
        if (operation == "SaveAs")
        {
            if (discrete)
            {
                expected["calibration"]!["slope"] = "02.125000";
                expected["calibration"]!["intercept"] = "-000.062500";
                expected["quant"]!["componentName"] = "Authored Wave analyte";
            }
            else expected["calibration"]!["factor"] = "000.50000";
        }

        var editedWaveText = waveText?.DeepClone();
        const string newExactWave = "562.000000000000000000008";
        if (operation == "SaveAs")
            expected["sampleTemplate"]!["rows"]![2]!["concentration"] = "0003.125000000000000000";
        if (discrete && operation == "SaveAs")
        {
            expected["wavelengths"]![0]!["wavelengthNm"] = JsonNode.Parse(newExactWave);
            editedWaveText![0]!["text"] = newExactWave;
            // A JS client sends the rounded numeric projection along with the changed exact companion.
            Assert.Equal((double)manual["wavelengths"]![0]!["wavelengthNm"]!, (double)expected["wavelengths"]![0]!["wavelengthNm"]!);
        }

        object Copy(Guid requestId, JsonNode config, long sourceVersion = 2, bool sidecars = true) => new
        {
            requestId, name = "Detached " + operation, description = "Independent copy metadata",
            configuration = config,
            scanningQuantDecimalText = sidecars ? scanText : null, wavelengthDecimalText = sidecars ? editedWaveText : null,
            newFolder = new { name = "Only on confirmed save" },
            origin = new { operation, sourceMethodId = sourceId, sourceDraftVersion = sourceVersion },
        };

        async Task<HttpResponseMessage> Send(HttpClient client, object payload, bool optedIn = true)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, MethodsUrl) { Content = JsonContent.Create(payload) };
            if (optedIn) message.Headers.Add(ManualDormantCopyHeader, "1");
            return await client.SendAsync(message);
        }

        async Task<(int Methods, int Folders)> Counts() => (
            (await aware.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count, (await aware.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);

        var initialCounts = await Counts();
        var submitted = expected.DeepClone();
        if (discrete && operation == "SaveAs")
            submitted["wavelengths"]![0]!["wavelengthNm"] = 562; // Same rounded number, new exact text above.
        var command = Copy(Guid.NewGuid(), submitted);
        using (var unaware = await Send(aware, command, optedIn: false))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unaware.StatusCode);
            AssertIssue((await unaware.Content.ReadFromJsonAsync<JsonObject>())!, "MethodPreparedCopyUnavailable", "origin");
        }
        var mixedIntent = System.Text.Json.JsonSerializer.SerializeToNode(command)!.AsObject();
        mixedIntent["preparedCalibrationAppends"] = new JsonArray(new JsonObject
            { ["rowId"] = row0, ["response"] = "3.00", ["excluded"] = false });
        using (var mixed = await Send(aware, mixedIntent))
        {
            Assert.Equal(HttpStatusCode.BadRequest, mixed.StatusCode);
            AssertIssue((await mixed.Content.ReadFromJsonAsync<JsonObject>())!, "MethodManualDormantCopyUnavailable", "origin");
        }
        if (discrete)
        {
            using var noDilution = await Send(old, command);
            Assert.Equal(HttpStatusCode.BadRequest, noDilution.StatusCode);
            AssertIssue((await noDilution.Content.ReadFromJsonAsync<JsonObject>())!, PreparationUnsupported, PreparationModePath);
        }
        foreach (var edit in new Action<JsonNode>[]
        {
            cfg => cfg["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]!["weightMg"] = "5", // Same number, different authored text.
            cfg => cfg["sampleTemplate"]!["rows"]![3]!.AsObject().Remove("dissolvedSolid"), // A present all-null subtree is still data.
            cfg => {
                var sampleRows = cfg["sampleTemplate"]!["rows"]!;
                sampleRows[4]!["dissolvedSolid"] = sampleRows[2]!["dissolvedSolid"]!.DeepClone();
                sampleRows[2]!.AsObject().Remove("dissolvedSolid"); // Changing the owning row is not a coefficient edit.
            },
            cfg => cfg["calibration"]![discrete ? "factor" : "slope"] = "7.5000", // Inactive authored coefficient.
            cfg => cfg["sampleTemplate"]!["rows"]![0]!["concentration"] = "003.7500", // Not an ordinary Sample.
            cfg => cfg["sampleTemplate"]!["rows"]![1]!["concentration"] = "003.7500", // Control remains untouched.
            cfg => {
                var sampleRows = cfg["sampleTemplate"]!["rows"]!.AsArray();
                var sample = sampleRows[2]!.DeepClone();
                sampleRows.RemoveAt(2);
                sampleRows.Add(sample); // Preserve each stable physical position.
            },
        })
        {
            var changed = expected.DeepClone();
            edit(changed);
            using var forbidden = await Send(aware, Copy(Guid.NewGuid(), changed));
            Assert.Equal(HttpStatusCode.BadRequest, forbidden.StatusCode);
        }
        if (operation == "Clone")
        {
            var editedClone = expected.DeepClone();
            editedClone["calibration"]![discrete ? "slope" : "factor"] = "7.5000";
            using var forbidden = await Send(aware, Copy(Guid.NewGuid(), editedClone));
            Assert.Equal(HttpStatusCode.BadRequest, forbidden.StatusCode);
        }
        if (operation == "Clone")
        {
            var onlySample = expected.DeepClone();
            onlySample["sampleTemplate"]!["rows"]![2]!["concentration"] = "003.7500";
            using var forbidden = await Send(aware, Copy(Guid.NewGuid(), onlySample));
            Assert.Equal(HttpStatusCode.BadRequest, forbidden.StatusCode);
            AssertIssue((await forbidden.Content.ReadFromJsonAsync<JsonObject>())!, "MethodManualDormantCopySnapshotMismatch", "configuration");
        }
        if (discrete)
        {
            var rebound = expected.DeepClone();
            rebound["analyticalWavelengthId"] = rebound["wavelengths"]![1]!["id"]!.DeepClone();
            using var forbidden = await Send(aware, Copy(Guid.NewGuid(), rebound));
            Assert.Equal(HttpStatusCode.BadRequest, forbidden.StatusCode);
            AssertIssue((await forbidden.Content.ReadFromJsonAsync<JsonObject>())!, "MethodManualDormantCopySnapshotMismatch", "configuration");
        }
        if (!discrete || operation == "Clone")
        {
            var editedName = expected.DeepClone();
            editedName["quant"]!["componentName"] = "Outside this copy scope";
            using var forbidden = await Send(aware, Copy(Guid.NewGuid(), editedName));
            Assert.Equal(HttpStatusCode.BadRequest, forbidden.StatusCode);
            AssertIssue((await forbidden.Content.ReadFromJsonAsync<JsonObject>())!, "MethodManualDormantCopySnapshotMismatch", "configuration");
        }
        using (var imprecise = await Send(aware, Copy(Guid.NewGuid(), expected, sidecars: false)))
            Assert.Equal(HttpStatusCode.BadRequest, imprecise.StatusCode);
        Assert.Equal(initialCounts, await Counts());
        Assert.Equal(originalHistory, await fixture.ReadDraftVersionsAsync(sourceId));
        Assert.True(JsonNode.DeepEquals(source, await aware.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));

        using var created = await Send(aware, command);
        Assert.True(created.StatusCode == HttpStatusCode.Created,
            $"Expected the negotiated {operation} of a saved manual-dormant {(discrete ? "Wavelength Quant" : "Scanning Quant")} draft, got {created.StatusCode}: {await created.Content.ReadAsStringAsync()}");
        var copy = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var copyId = (Guid)copy["methodId"]!;
        Assert.NotEqual(sourceId, copyId);
        Assert.NotEqual((string?)source["methodCode"], (string?)copy["methodCode"]);
        Assert.Equal(1, (int?)copy["draftVersion"]);
        Assert.Equal(operation, (string?)copy["origin"]!["operation"]);
        Assert.Equal(sourceId, (Guid)copy["origin"]!["sourceMethodId"]!);
        Assert.Equal(2, (int?)copy["origin"]!["sourceDraftVersion"]);
        Assert.Equal("Independent copy metadata", (string?)copy["description"]);
        Assert.True(JsonNode.DeepEquals(expected, copy["configuration"]));
        Assert.True(JsonNode.DeepEquals(scanText, copy["scanningQuantDecimalText"]));
        Assert.True(JsonNode.DeepEquals(editedWaveText, copy["wavelengthDecimalText"]));
        var storedCopy = Assert.Single(await fixture.ReadDraftVersionsAsync(copyId)).Configuration;
        Assert.Contains(discrete ? operation == "SaveAs" ? newExactWave : exactWave : exactScan, storedCopy);
        if (discrete) Assert.Equal(untouchedScaledWave, ReadRawSecondWavelength(storedCopy));
        Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(copyId));
        using var replay = await Send(aware, command);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(copy, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        using (var downgrade = await Send(aware, command, optedIn: false))
            Assert.Equal(HttpStatusCode.Conflict, downgrade.StatusCode); // The negotiated receipt identity is not a headerless command.
        using (var stale = await Send(aware, Copy(Guid.NewGuid(), expected, sourceVersion: 1)))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal((initialCounts.Methods + 1, initialCounts.Folders + 1), await Counts());

        JsonObject? analyticalCopy = null;
        if (discrete && operation == "SaveAs")
        {
            var original = source["configuration"]!.DeepClone();
            var rebound = original.DeepClone();
            rebound["analyticalWavelengthId"] = original["wavelengths"]![1]!["id"]!.DeepClone();
            JsonObject AnalyticalCopy(Guid requestId, JsonNode config, int version = 1) => new()
            {
                ["requestId"] = requestId, ["name"] = "Detached analytical wavelength",
                ["configuration"] = config.DeepClone(), ["wavelengthDecimalText"] = source["wavelengthDecimalText"]!.DeepClone(),
                ["newFolder"] = new JsonObject { ["name"] = "Analytical copy folder" },
                ["origin"] = new JsonObject { ["operation"] = "SaveAs", ["sourceMethodId"] = sourceId, ["sourceDraftVersion"] = 2 },
                ["preparedWaveDormantAnalyticalEditsVersion"] = version,
            };
            var unknown = rebound.DeepClone();
            unknown["analyticalWavelengthId"] = Guid.NewGuid();
            var clone = AnalyticalCopy(Guid.NewGuid(), rebound);
            clone["origin"]!["operation"] = "Clone";
            var baselineOnly = AnalyticalCopy(Guid.NewGuid(), rebound);
            baselineOnly.Remove("preparedWaveDormantAnalyticalEditsVersion");
            baselineOnly["preparedWaveDormantBaselineEditsVersion"] = 1;
            var before = await Counts();
            foreach (var bad in new[] { AnalyticalCopy(Guid.NewGuid(), original), AnalyticalCopy(Guid.NewGuid(), rebound, 2),
                AnalyticalCopy(Guid.NewGuid(), unknown), clone, baselineOnly })
            {
                using var refused = await Send(aware, bad);
                Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            }
            Assert.Equal(before, await Counts());
            var id = Guid.NewGuid();
            var request = AnalyticalCopy(id, rebound);
            using var response = await Send(aware, request);
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
            analyticalCopy = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.True(JsonNode.DeepEquals(rebound, analyticalCopy["configuration"]));
            Assert.True(JsonNode.DeepEquals(source["wavelengthDecimalText"], analyticalCopy["wavelengthDecimalText"]));
            using var repeat = await Send(aware, request);
            Assert.Equal(HttpStatusCode.Created, repeat.StatusCode);
            Assert.True(JsonNode.DeepEquals(analyticalCopy, await repeat.Content.ReadFromJsonAsync<JsonObject>()));
            request.Remove("preparedWaveDormantAnalyticalEditsVersion");
            using var stripped = await Send(aware, request);
            Assert.Equal(HttpStatusCode.Conflict, stripped.StatusCode);
            Assert.Equal((before.Methods + 1, before.Folders + 1), await Counts());
        }

        await fixture.StopAsync();
        await using var reopened = await fixture.ReopenAsync();
        using var fresh = reopened.CreateClient();
        EnableDilution(fresh);
        Assert.True(JsonNode.DeepEquals(copy, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{copyId}")));
        Assert.True(JsonNode.DeepEquals(source, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));
        Assert.Equal(originalHistory, await reopened.ReadDraftVersionsAsync(sourceId));
        if (analyticalCopy is not null)
            Assert.True(JsonNode.DeepEquals(analyticalCopy, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{(Guid)analyticalCopy["methodId"]!}")));
        if (discrete)
            Assert.Equal(untouchedScaledWave, ReadRawSecondWavelength(Assert.Single(await reopened.ReadDraftVersionsAsync(copyId)).Configuration));

        static string ReadRawSecondWavelength(string json)
        {
            using var record = System.Text.Json.JsonDocument.Parse(json);
            return record.RootElement.GetProperty("wavelengths")[1].GetProperty("wavelengthNm").GetRawText();
        }

        static JsonObject OrdinarySample(string label, JsonObject? dormant = null)
        {
            var sample = new JsonObject { ["id"] = Guid.NewGuid(), ["sampleId"] = label, ["type"] = "Sample", ["values"] = new JsonObject() };
            if (dormant is not null) sample["dissolvedSolid"] = dormant;
            return sample;
        }
    }

    [FolderDeleteAcceptanceTheory]
    [InlineData("OnePoint")]
    [InlineData("TwoPoint")]
    public async Task ManualDormantWaveSaveAsRebindsOnlyExistingActiveBaselinePoints(string mode)
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        EnableDilution(client);
        var active = DilutedConfiguration(true, out _, out _);
        var point1 = active["wavelengths"]![0]!["id"]!;
        var point2 = active["wavelengths"]![1]!["id"]!;
        active["calibration"]!["type"] = "SlopeIntercept";
        active["calibration"]!["slope"] = "01.75000";
        active["calibration"]!["intercept"] = "-000.12500";
        active["quant"]!["baselineMode"] = mode;
        active["quant"]!["basePoint1WavelengthId"] = point1.DeepClone();
        active["quant"]!["basePoint2WavelengthId"] = mode == "TwoPoint" ? point2.DeepClone() : null;
        using var seed = await client.PostAsJsonAsync(MethodsUrl, new { requestId = Guid.NewGuid(), name = "Baseline source", configuration = active });
        Assert.True(seed.StatusCode == HttpStatusCode.Created, await seed.Content.ReadAsStringAsync());
        var initial = (await seed.Content.ReadFromJsonAsync<JsonObject>())!;
        var sourceId = (Guid)initial["methodId"]!;
        var manual = initial["configuration"]!.DeepClone();
        manual["sampleTemplate"]!["preparationMode"] = "Concentration";
        using var transition = await client.PutAsJsonAsync($"{MethodsUrl}/{sourceId}/draft", new
            { expectedDraftVersion = 1, name = "Manual source", configuration = manual });
        Assert.True(transition.StatusCode == HttpStatusCode.OK, await transition.Content.ReadAsStringAsync());
        var source = (await transition.Content.ReadFromJsonAsync<JsonObject>())!;
        var history = await fixture.ReadDraftVersionsAsync(sourceId);
        client.DefaultRequestHeaders.Add(ManualDormantCopyHeader, "1");
        var working = source["configuration"]!.DeepClone();
        working["quant"]!["basePoint1WavelengthId"] = point2.DeepClone();
        if (mode == "TwoPoint") working["quant"]!["basePoint2WavelengthId"] = point1.DeepClone();

        JsonObject Copy(JsonNode config, Guid id, int? marker = 1, string operation = "SaveAs")
        {
            var payload = new JsonObject
            {
                ["requestId"] = id, ["name"] = "Detached baseline",
                ["configuration"] = config.DeepClone(), ["wavelengthDecimalText"] = source["wavelengthDecimalText"]!.DeepClone(),
                ["newFolder"] = new JsonObject { ["name"] = "Only after validation" },
                ["origin"] = new JsonObject { ["operation"] = operation, ["sourceMethodId"] = sourceId, ["sourceDraftVersion"] = 2 },
            };
            if (marker is not null) payload["preparedWaveDormantBaselineEditsVersion"] = marker.Value;
            return payload;
        }
        async Task<(int, int)> Counts() => (
            (await client.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count,
            (await client.GetFromJsonAsync<JsonArray>(MethodsUrl + "/folders"))!.Count);
        var before = await Counts();
        var modeChange = working.DeepClone();
        modeChange["quant"]!["baselineMode"] = mode == "TwoPoint" ? "OnePoint" : "TwoPoint";
        modeChange["quant"]!["basePoint2WavelengthId"] = point1.DeepClone();
        var outsideScope = working.DeepClone();
        outsideScope["sampleTemplate"]!["rows"]![0]!["dissolvedSolid"]!["weightMg"] = "123";
        var unknown = working.DeepClone();
        unknown["quant"]!["basePoint1WavelengthId"] = Guid.NewGuid();
        var wrongPoint2 = working.DeepClone();
        wrongPoint2["quant"]!["basePoint2WavelengthId"] = mode == "TwoPoint" ? JsonValue.Create(Guid.NewGuid()) : point1.DeepClone();
        foreach (var request in new[] { Copy(working, Guid.NewGuid(), null), Copy(working, Guid.NewGuid(), 2),
            Copy(working, Guid.NewGuid(), operation: "Clone"), Copy(manual, Guid.NewGuid()), Copy(modeChange, Guid.NewGuid()),
            Copy(outsideScope, Guid.NewGuid()), Copy(unknown, Guid.NewGuid()), Copy(wrongPoint2, Guid.NewGuid()) })
        {
            using var invalid = await client.PostAsJsonAsync(MethodsUrl, request);
            Assert.True(invalid.StatusCode == HttpStatusCode.BadRequest, await invalid.Content.ReadAsStringAsync());
        }
        Assert.Equal(before, await Counts());

        var id = Guid.NewGuid();
        var command = Copy(working, id);
        using var saved = await client.PostAsJsonAsync(MethodsUrl, command);
        Assert.True(saved.StatusCode == HttpStatusCode.Created, await saved.Content.ReadAsStringAsync());
        var copy = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
        var copyId = (Guid)copy["methodId"]!;
        Assert.NotEqual(sourceId, copyId);
        Assert.True(JsonNode.DeepEquals(working, copy["configuration"]));
        using var replay = await client.PostAsJsonAsync(MethodsUrl, command);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(copy, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        using var downgrade = await client.PostAsJsonAsync(MethodsUrl, Copy(working, id, null));
        Assert.Equal(HttpStatusCode.Conflict, downgrade.StatusCode);
        Assert.Equal((before.Item1 + 1, before.Item2 + 1), await Counts());

        await fixture.StopAsync();
        await using var reopened = await fixture.ReopenAsync();
        using var fresh = reopened.CreateClient();
        EnableDilution(fresh);
        Assert.True(JsonNode.DeepEquals(copy, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{copyId}")));
        Assert.True(JsonNode.DeepEquals(source, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));
        Assert.Equal(history, await reopened.ReadDraftVersionsAsync(sourceId));
    }
}
