using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    // Provisional names for the isolated acceptance draft. Do not couple this lane to prepared Save As V1–V6.
    private const string ManualDormantCopyHeader = "X-FlowPilot-Manual-Dormant-Copy";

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
        Assert.Equal(new long[] { 1, 2 }, originalHistory.Select(item => item.Version));
        if (discrete)
        {
            Assert.Equal("650", (string?)waveText![1]!["text"]);
            Assert.Equal(untouchedScaledWave, ReadRawSecondWavelength(originalHistory[1].Configuration));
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

        await fixture.StopAsync();
        await using var reopened = await fixture.ReopenAsync();
        using var fresh = reopened.CreateClient();
        EnableDilution(fresh);
        Assert.True(JsonNode.DeepEquals(copy, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{copyId}")));
        Assert.True(JsonNode.DeepEquals(source, await fresh.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{sourceId}")));
        Assert.Equal(originalHistory, await reopened.ReadDraftVersionsAsync(sourceId));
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
}
