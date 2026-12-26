using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodBaselineTests : MethodApiTestBase
{
    [FolderDeleteAcceptanceFact]
    public async Task RebuildFromV2PublishesV6WithoutReusingDiscardedDraftToken()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var id = await CreateTestFolderMethod(client, null);
        var queries = fixture.Queries;
        var drafts = fixture.Drafts;
        var archive = fixture.Archive;
        var revisions = new List<Guid>();
        for (var number = 1; number <= 6; number++)
        {
            var current = (await queries.GetMethodAsync(id))!;
            if (number > 1)
            {
                var basis = number == 6 ? revisions[1] : revisions[^1];
                Assert.True(await drafts.EditRevisionAsync(id, new(current.LibraryVersion!.Value, basis), null, default));
                current = (await queries.GetMethodAsync(id))!;
                Assert.False(await drafts.EditRevisionAsync(id, new(current.LibraryVersion!.Value, basis), null, default));
                if (number == 6)
                {
                    var discarded = current;
                    Assert.True(await drafts.DiscardDraftAsync(id,
                        new(current.LibraryVersion.Value, current.DraftVersion), null, default));
                    var clean = (await queries.GetMethodAsync(id))!;
                    Assert.False(clean.HasUnpublishedChanges);
                    Assert.True(await drafts.EditRevisionAsync(id, new(clean.LibraryVersion!.Value, basis), null, default));
                    current = (await queries.GetMethodAsync(id))!;
                    Assert.True(current.DraftVersion > discarded.DraftVersion);
                    var stale = await drafts.SaveDraftAsync(id, new(discarded.DraftVersion, "Stale", discarded.Configuration));
                    Assert.NotNull(stale.CurrentMethod);
                }
            }
            var command = new PublishWavelengthScanMethodRequest(current.DraftVersion, Guid.NewGuid(), current.LibraryVersion);
            var revision = Assert.IsType<WavelengthScanMethodRevision>((await drafts.PublishAsync(id, command)).Revision);
            Assert.Equal(number, revision.RevisionNumber);
            Assert.Equal(revision.RevisionId, (await drafts.PublishAsync(id, command)).Revision!.RevisionId);
            Assert.True((await drafts.PublishAsync(id, command with { ExpectedLibraryVersion = 99 })).RequestConflict);
            if (number == 6) Assert.Equal(revisions[1], revision.BaseRevisionId);
            revisions.Add(revision.RevisionId);
            Assert.Empty(await fixture.ReadDraftVersionsAsync(id));
        }
        var published = (await queries.GetMethodAsync(id))!;
        Assert.False(await archive.DeleteUnpublishedAsync(id, published.LibraryVersion!.Value, default));
    }

    [FolderDeleteAcceptanceFact]
    public async Task ActiveNamesAreUniquePerFolderAndDeletionDoesNotReplayCreation()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var folder = await CreateTestFolder(client, "Library");
        foreach (var folderId in new Guid?[] { null, folder })
        {
            var first = new { requestId = Guid.NewGuid(), name = " Library ", folderId, configuration = MethodTestBody.Scan() };
            var other = first with { requestId = Guid.NewGuid(), name = "library" };
            var replies = await Task.WhenAll(client.PostAsJsonAsync(MethodsUrl, first), client.PostAsJsonAsync(MethodsUrl, other));
            var created = Assert.Single(replies, r => r.StatusCode == HttpStatusCode.Created);
            Assert.Single(replies, r => r.StatusCode == HttpStatusCode.Conflict);
            var id = (await created.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
            if (folderId is null) continue;
            Assert.True(await fixture.Archive.DeleteUnpublishedAsync(id, 1, default));
            using var replay = await client.PostAsJsonAsync(MethodsUrl, created == replies[0] ? first : other);
            Assert.Equal(id, (await replay.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>());
            Assert.Null(await fixture.Queries.GetMethodAsync(id));
        }
    }

    [FolderDeleteAcceptanceFact]
    public async Task RestoreCanRenameAndUnpublishedCopySurvivesSourceDeletion()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection(), trustedUser: FolderAdmin());
        using var client = fixture.CreateClient();
        var queries = fixture.Queries;
        var drafts = fixture.Drafts;
        var archive = fixture.Archive;
        var source = await CreateTestFolderMethod(client, null);
        var draft = (await queries.GetMethodAsync(source))!;
        var copy = (await drafts.CreateAsync(new(Guid.NewGuid(), "Copy", draft.Configuration,
            Origin: new("Clone", source, draft.DraftVersion)))).Method!;
        Assert.True(await archive.DeleteUnpublishedAsync(source, 1, default));
        Assert.Equal(source, (await queries.GetMethodAsync(copy.MethodId))!.Origin!.SourceMethodId);
        var preview = (await archive.PreviewArchiveAsync(copy.MethodId)).Value!;
        Assert.NotNull((await archive.ArchiveMethodAsync(copy.MethodId, preview.Version, preview.References, "operator")).Value);
        Assert.NotNull((await drafts.CreateAsync(new(Guid.NewGuid(), "Copy", draft.Configuration))).Method);
        var archived = new MethodLibraryQuery(null, false, null, null, null, false, "name", false, 0, 25, ArchivedOnly: true);
        Assert.Single((await queries.BrowseLibraryAsync(archived, null)).Items);
        var url = $"{MethodsUrl}/{copy.MethodId}/restore";
        using var conflict = await client.PostAsJsonAsync(url, new RestoreMethodRequest(2, "Copy", null));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.True(await queries.IsMethodArchivedAsync(copy.MethodId));
        Assert.True(await archive.RestoreAsync(copy.MethodId, new(2, "Restored", null), "operator", default));
        Assert.Empty((await queries.BrowseLibraryAsync(archived, null)).Items);
        Assert.Equal("Restored", (await queries.GetMethodAsync(copy.MethodId))!.Name);
    }

    [FolderDeleteAcceptanceFact]
    public async Task BatchMoveRollsBackAllRowsOnStaleTarget()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();
        var queries = fixture.Queries;
        var drafts = fixture.Drafts;
        var library = fixture.Library;
        var folder = await CreateTestFolder(client, "Destination");
        var first = await CreateTestFolderMethod(client, null);
        var source = (await queries.GetMethodAsync(first))!;
        var second = (await drafts.CreateAsync(new(Guid.NewGuid(), "Second", source.Configuration))).Method!.MethodId;
        var ids = new[] { first, second }.Order().ToArray();
        Assert.False(await library.MoveManyAsync(new([new(ids[0], 1), new(ids[1], 42)], folder), null, default));
        foreach (var id in ids) Assert.Null((await queries.GetMethodAsync(id))!.FolderId);
        Assert.True(await library.MoveManyAsync(new([new(first, 1), new(second, 1)], folder), null, default));
        foreach (var id in ids) Assert.Equal(folder, (await queries.GetMethodAsync(id))!.FolderId);
    }

    [FolderDeleteAcceptanceFact]
    public async Task AllSixMethodTypesSavePublishAndRejectUnsupportedProcessingAndModels()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();

        var capabilities = (await client.GetFromJsonAsync<JsonArray>($"{MethodsUrl}/capabilities"))!;
        Assert.DoesNotContain(capabilities, c => c!["instrumentModel"]!.GetValue<string>() == "Lambda 45");
        Assert.DoesNotContain(capabilities, c =>
            c!["instrumentModel"]!.GetValue<string>() == "Lambda 35 Peak" &&
            c["methodType"]!.GetValue<string>() == "ThermalDenaturation");

        var waveId = Guid.NewGuid();
        var calibration = new
        {
            type = "Factor", curveType = "Linear", forceZero = false, factor = "1", slope = "1", intercept = "0",
            forceRecalibration = false, recalDays = 7, checkR2 = false, r2Limit = "0.995",
            checkStandardTolerance = false, standardTolerance = "5", checkControlTolerance = false, controlTolerance = "10",
            allowExtrapolation = false, standardLevel = (string?)null, standards = Array.Empty<object>(),
        };
        var validConfigs = new (string Type, string Model, object Config, string InvalidChain, string InvalidStepType)[]
        {
            ("Scan", "Lambda 35 Peak", MethodTestBody.Scan(), "postProcessChain", "Equation"),
            ("ScanningQuant", "Lambda 365+", new
            {
                methodType = "ScanningQuant", schemaVersion = 1, instrumentModel = "Lambda 365+",
                acquisition = new { startWavelengthNm = 200, endWavelengthNm = 400, intervalNm = 1, speedNmPerMin = 480 },
                analyticalWavelengthNm = 260,
                quant = new
                {
                    componentName = "DNA", concentrationUnit = "mg/mL", ordinateMode = "Wavelength",
                    signalStartNm = "260", signalEndNm = (string?)null, baselineMode = "None",
                    basePoint1Nm = (string?)null, basePoint2Nm = (string?)null,
                },
                calibration,
            }, "preProcessChain", "ConvertX"),
            ("WavelengthProgram", "Lambda 365", new
            {
                methodType = "WavelengthProgram", schemaVersion = 1, instrumentModel = "Lambda 365",
                wavelengths = new[] { new { id = waveId, wavelengthNm = 260 } },
            }, "preProcessChain", "Smooth"),
            ("WavelengthQuant", "Lambda 365+", new
            {
                methodType = "WavelengthQuant", schemaVersion = 1, instrumentModel = "Lambda 365+",
                wavelengths = new[] { new { id = waveId, wavelengthNm = 260 } },
                analyticalWavelengthId = waveId,
                quant = new
                {
                    componentName = "BSA", concentrationUnit = "mg/mL", ordinateMode = "Wavelength", baselineMode = "None",
                    signalEndWavelengthId = (Guid?)null, basePoint1WavelengthId = (Guid?)null, basePoint2WavelengthId = (Guid?)null,
                },
                calibration,
            }, "preProcessChain", "Smooth"),
            ("TimeDrive", "Lambda 35 Peak", new
            {
                methodType = "TimeDrive", schemaVersion = 1, instrumentModel = "Lambda 35 Peak",
                wavelengthNm = 340, durationSeconds = 60, intervalSeconds = 1, responseSeconds = 0.5, durationDisplayUnit = "s",
            }, "preProcessChain", "Difference"),
            ("ThermalDenaturation", "Lambda 365+", new
            {
                methodType = "ThermalDenaturation", schemaVersion = 1, instrumentModel = "Lambda 365+",
                wavelengthNm = 260,
                ramp = new[] { new { id = Guid.NewGuid(), startTemperatureC = 25, targetTemperatureC = 85, intervalTemperatureC = 1, rampRateCPerMin = 1, holdSeconds = 0, waitSeconds = 0, toleranceTemperatureC = 0.2, cycles = 1 } },
            }, "preProcessChain", "ConvertX"),
        };

        foreach (var (type, model, config, invalidChain, invalidStepType) in validConfigs)
        {
            using var create = await client.PostAsJsonAsync(MethodsUrl, new
            {
                requestId = Guid.NewGuid(), name = $"Type-{type}", instrumentTier = "mid-range", configuration = config,
            });
            Assert.True(create.StatusCode == HttpStatusCode.Created, $"{type}: {await create.Content.ReadAsStringAsync()}");
            var created = (await create.Content.ReadFromJsonAsync<JsonObject>())!;
            var id = created["methodId"]!.GetValue<Guid>();

            var badConfig = System.Text.Json.JsonSerializer.SerializeToNode(config, System.Text.Json.JsonSerializerOptions.Web)!.AsObject();
            badConfig["processing"] = new JsonObject
            {
                ["preProcessChain"] = new JsonArray(),
                ["postProcessChain"] = new JsonArray(),
            };
            badConfig["processing"]![invalidChain]!.AsArray().Add(new JsonObject
            {
                ["id"] = Guid.NewGuid(), ["type"] = invalidStepType, ["name"] = "Invalid",
                ["enabled"] = true, ["dependsOn"] = new JsonArray(), ["parameters"] = new JsonObject(),
            });
            using var rejectedStep = await client.PutAsJsonAsync($"{MethodsUrl}/{id}/draft", new
            {
                expectedDraftVersion = 1L, name = $"Type-{type}", configuration = badConfig,
            });
            Assert.Equal(HttpStatusCode.BadRequest, rejectedStep.StatusCode);
            Assert.Contains("UnsupportedProcessingStep", await rejectedStep.Content.ReadAsStringAsync());

            using var publish = await client.PostAsJsonAsync($"{MethodsUrl}/{id}/revisions", new
            {
                expectedDraftVersion = 1L, requestId = Guid.NewGuid(),
            });
            Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
            var rev = (await publish.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Equal(type, rev["methodType"]!.GetValue<string>());
            Assert.Equal(model, rev["configuration"]!["instrumentModel"]!.GetValue<string>());
            Assert.Empty(await fixture.ReadDraftVersionsAsync(id));
        }

        // Reject Lambda 45, wrong tier, ThermalDenaturation on Lambda 35 Peak, and schemaVersion 2.
        using var lambda45 = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "BadModel",
            configuration = new
            {
                methodType = "WavelengthProgram", schemaVersion = 1, instrumentModel = "Lambda 45",
                wavelengths = new[] { new { id = Guid.NewGuid(), wavelengthNm = 260 } },
            },
        });
        Assert.Equal(HttpStatusCode.BadRequest, lambda45.StatusCode);
        Assert.Contains("UnknownInstrumentModel", await lambda45.Content.ReadAsStringAsync());

        using var wrongTier = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "BadTier", instrumentTier = "high-end",
            configuration = MethodTestBody.Scan(),
        });
        Assert.Equal(HttpStatusCode.BadRequest, wrongTier.StatusCode);
        Assert.Contains("InvalidInstrumentTier", await wrongTier.Content.ReadAsStringAsync());

        using var thermalL35 = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "BadThermal",
            configuration = new
            {
                methodType = "ThermalDenaturation", schemaVersion = 1, instrumentModel = "Lambda 35 Peak",
                wavelengthNm = 260,
                ramp = new[] { new { id = Guid.NewGuid(), startTemperatureC = 25, targetTemperatureC = 85, intervalTemperatureC = 1, rampRateCPerMin = 1, holdSeconds = 0, waitSeconds = 0, toleranceTemperatureC = 0.2, cycles = 1 } },
            },
        });
        Assert.Equal(HttpStatusCode.BadRequest, thermalL35.StatusCode);
        Assert.Contains("ThermalDenaturationUnavailable", await thermalL35.Content.ReadAsStringAsync());

        using var badSchema = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "BadSchema",
            configuration = new
            {
                methodType = "WavelengthProgram", schemaVersion = 2, instrumentModel = "Lambda 365",
                wavelengths = new[] { new { id = Guid.NewGuid(), wavelengthNm = 260 } },
            },
        });
        Assert.Equal(HttpStatusCode.BadRequest, badSchema.StatusCode);
        Assert.Contains("UnsupportedSchemaVersion", await badSchema.Content.ReadAsStringAsync());
    }

    [FolderDeleteAcceptanceFact]
    public async Task FolderConcurrencyPreventsCyclesAllowsCrossFolderSameNameAndBlocksDeletingArchivedContents()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection(), trustedUser: FolderAdmin());
        using var client = fixture.CreateClient();
        var folderA = await CreateTestFolder(client, "CycleA");
        var folderB = await CreateTestFolder(client, "CycleB");

        // Same method name is allowed across different folders.
        await CreateNamedFolderMethod(client, folderA, "SharedName");
        await CreateNamedFolderMethod(client, folderB, "SharedName");

        // Concurrent opposing moves (A -> B vs B -> A) must never form a cycle.
        var race = await fixture.RaceWritesAsync(
            "LOCK TABLE methods.method_folders IN SHARE ROW EXCLUSIVE MODE;",
            ct => client.PutAsJsonAsync($"{MethodsUrl}/folders/{folderA}/parent", new { parentFolderId = folderB, expectedLibraryVersion = 1L }, ct),
            ct => client.PutAsJsonAsync($"{MethodsUrl}/folders/{folderB}/parent", new { parentFolderId = folderA, expectedLibraryVersion = 1L }, ct));
        var winners = race.Count(r => r.StatusCode == HttpStatusCode.OK);
        foreach (var r in race) r.Dispose();
        Assert.True(winners <= 1);
        var folders = (await client.GetFromJsonAsync<MethodFolderSummary[]>($"{MethodsUrl}/folders"))!.ToDictionary(f => f.FolderId);
        Assert.False(folders[folderA].ParentFolderId == folderB && folders[folderB].ParentFolderId == folderA);

        // Use a dedicated folder independent of the cycle-race winner.
        var folderArchive = await CreateTestFolder(client, "ArchiveFolder");
        var methodInArchive = await CreateNamedFolderMethod(client, folderArchive, "ArchivedChild");

        // Archiving the method in ArchiveFolder still occupies the folder and blocks deletion.
        var preview = (await fixture.Archive.PreviewArchiveAsync(methodInArchive)).Value!;
        Assert.NotNull((await fixture.Archive.ArchiveMethodAsync(methodInArchive, preview.Version, preview.References, "operator")).Value);
        var blockedImpact = await ReadDeleteImpact(client, folderArchive);
        Assert.Contains(methodInArchive, blockedImpact.MethodIds);
        using var blockedDelete = await DeleteFolder(client, folderArchive, new DeleteMethodFolderRequest(null, blockedImpact));
        Assert.Equal(HttpStatusCode.Conflict, blockedDelete.StatusCode);

        // Restore, move out to root, then deleting empty ArchiveFolder succeeds.
        Assert.True(await fixture.Archive.RestoreAsync(methodInArchive, new(2, "ArchivedChild", null), "operator", default));
        var emptyImpact = await ReadDeleteImpact(client, folderArchive);
        Assert.Empty(emptyImpact.MethodIds);
        Assert.Single(emptyImpact.FolderIds);
        using var deleted = await DeleteFolder(client, folderArchive, new DeleteMethodFolderRequest(null, emptyImpact));
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
    }

    [FolderDeleteAcceptanceFact]
    public async Task DoublePublishDeleteVsPublishAndRenameVsPublishRacesHaveSingleConsistentWinner()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection(), trustedUser: FolderAdmin());
        using var client = fixture.CreateClient();
        const string methodLock = "SELECT method_id FROM methods.methods FOR NO KEY UPDATE;";

        // 1. Double publish with different request IDs: single winner, 1 revision, 0 drafts.
        var doublePubId = await CreateNamedFolderMethod(client, null, "DoublePub");
        var pubRace = await fixture.RaceWritesAsync(methodLock,
            ct => client.PostAsJsonAsync($"{MethodsUrl}/{doublePubId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() }, ct),
            ct => client.PostAsJsonAsync($"{MethodsUrl}/{doublePubId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() }, ct));
        using var pubOk = Assert.Single(pubRace, r => r.StatusCode == HttpStatusCode.Created);
        using var pubConflict = Assert.Single(pubRace, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal((1, 1), await fixture.CountPublicationRowsAsync(doublePubId));
        Assert.Empty(await fixture.ReadDraftVersionsAsync(doublePubId));

        // 2. Rename after V1 and publish V2: V1 keeps old name, stale libraryVersion publish rejected.
        var renameId = await CreateNamedFolderMethod(client, null, "OriginalName");
        using var v1Resp = await client.PostAsJsonAsync($"{MethodsUrl}/{renameId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, v1Resp.StatusCode);
        var v1 = (await v1Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        var v1Id = v1["revisionId"]!.GetValue<Guid>();
        var afterV1 = (await fixture.Queries.GetMethodAsync(renameId))!;
        Assert.True(await fixture.Drafts.EditRevisionAsync(renameId, new(afterV1.LibraryVersion!.Value, v1Id), null, default));
        var editing = (await fixture.Queries.GetMethodAsync(renameId))!;
        var renamed = await fixture.Drafts.SaveDraftAsync(renameId, new(editing.DraftVersion, "RenamedV2", editing.Configuration));
        Assert.NotNull(renamed.Method);
        using var staleLibPub = await client.PostAsJsonAsync($"{MethodsUrl}/{renameId}/revisions",
            new { expectedDraftVersion = renamed.Method!.DraftVersion, requestId = Guid.NewGuid(), expectedLibraryVersion = editing.LibraryVersion });
        Assert.Equal(HttpStatusCode.Conflict, staleLibPub.StatusCode);
        using var v2Resp = await client.PostAsJsonAsync($"{MethodsUrl}/{renameId}/revisions",
            new { expectedDraftVersion = renamed.Method.DraftVersion, requestId = Guid.NewGuid(), expectedLibraryVersion = renamed.Method.LibraryVersion });
        Assert.Equal(HttpStatusCode.Created, v2Resp.StatusCode);
        var v2 = (await v2Resp.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("OriginalName", (await client.GetFromJsonAsync<JsonObject>($"{RevisionsUrl}/{v1Id}"))!["methodName"]!.GetValue<string>());
        Assert.Equal("RenamedV2", v2["methodName"]!.GetValue<string>());

        // 3. Delete vs Publish race: exactly one succeeds and DB stays consistent.
        var raceId = await CreateNamedFolderMethod(client, null, "DeleteVsPub");
        var delPubRace = await Task.WhenAll(
            client.DeleteAsync($"{MethodsUrl}/{raceId}/unpublished?expectedLibraryVersion=1"),
            client.PostAsJsonAsync($"{MethodsUrl}/{raceId}/revisions", new { expectedDraftVersion = 1L, requestId = Guid.NewGuid() }));
        using var delResp = delPubRace[0];
        using var racePubResp = delPubRace[1];
        Assert.NotEqual(delResp.IsSuccessStatusCode, racePubResp.IsSuccessStatusCode);
        var afterRace = await fixture.Queries.GetMethodAsync(raceId);
        if (delResp.IsSuccessStatusCode)
        {
            Assert.Null(afterRace);
            Assert.Equal((0, 0), await fixture.CountPublicationRowsAsync(raceId));
        }
        else
        {
            Assert.NotNull(afterRace);
            Assert.Equal((1, 1), await fixture.CountPublicationRowsAsync(raceId));
            Assert.Empty(await fixture.ReadDraftVersionsAsync(raceId));
        }
    }

    [FolderDeleteAcceptanceFact]
    public async Task CrossModelSaveAsCopiesCompatibleConfigAndRejectsIllegalTargetConfig()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = fixture.CreateClient();

        using var createSource = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Source-365Plus",
            configuration = new
            {
                methodType = "Scan", schemaVersion = 1, instrumentModel = "Lambda 365+",
                referenceAcquisition = new
                {
                    startWavelengthNm = 200, endWavelengthNm = 400, intervalNm = 1, speedNmPerMin = 480,
                    measurementMode = "Absorbance", slitBandwidthNm = 1, uvLampEnabled = true, visibleLampEnabled = true, lampSwitchWavelengthNm = 319.2,
                },
            },
        });
        Assert.Equal(HttpStatusCode.Created, createSource.StatusCode);
        var source = (await createSource.Content.ReadFromJsonAsync<JsonObject>())!;
        var sourceId = source["methodId"]!.GetValue<Guid>();

        // Clone must reject cross-model.
        using var badClone = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "BadClone",
            configuration = MethodTestBody.Scan(),
            origin = new { operation = "Clone", sourceMethodId = sourceId, sourceDraftVersion = 1L },
        });
        Assert.Equal(HttpStatusCode.BadRequest, badClone.StatusCode);

        // SaveAs to Lambda 35 Peak with incompatible ReferenceAcquisition must be explicitly rejected.
        using var badSaveAs = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "BadSaveAs",
            configuration = new
            {
                methodType = "Scan", schemaVersion = 1, instrumentModel = "Lambda 35 Peak",
                referenceAcquisition = new
                {
                    startWavelengthNm = 200, endWavelengthNm = 400, intervalNm = 1, speedNmPerMin = 480,
                    measurementMode = "Absorbance", slitBandwidthNm = 1, uvLampEnabled = true, visibleLampEnabled = true, lampSwitchWavelengthNm = 319.2,
                },
            },
            origin = new { operation = "SaveAs", sourceMethodId = sourceId, sourceDraftVersion = 1L },
        });
        Assert.Equal(HttpStatusCode.BadRequest, badSaveAs.StatusCode);
        Assert.Contains("InvalidScanProfile", await badSaveAs.Content.ReadAsStringAsync());

        // Valid cross-model SaveAs succeeds, retains source origin, and publishes as V1.
        using var okSaveAs = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(), name = "Adapted-L35",
            configuration = MethodTestBody.Scan(),
            origin = new { operation = "SaveAs", sourceMethodId = sourceId, sourceDraftVersion = 1L },
        });
        Assert.True(okSaveAs.StatusCode == HttpStatusCode.Created, await okSaveAs.Content.ReadAsStringAsync());
        var copy = (await okSaveAs.Content.ReadFromJsonAsync<JsonObject>())!;
        var copyId = copy["methodId"]!.GetValue<Guid>();
        Assert.Equal(sourceId, copy["origin"]!["sourceMethodId"]!.GetValue<Guid>());
        Assert.Equal("Lambda 35 Peak", copy["configuration"]!["instrumentModel"]!.GetValue<string>());

        using var pubCopy = await client.PostAsJsonAsync($"{MethodsUrl}/{copyId}/revisions", new
        {
            expectedDraftVersion = 1L, requestId = Guid.NewGuid(),
        });
        Assert.Equal(HttpStatusCode.Created, pubCopy.StatusCode);
        Assert.Equal(1, (await pubCopy.Content.ReadFromJsonAsync<JsonObject>())!["revisionNumber"]!.GetValue<int>());
    }

    [FolderDeleteAcceptanceFact]
    public async Task RestoreToDifferentFolderAndMultiUserFavoritesIsolationAcrossArchiveRestore()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection(), trustedUser: FolderAdmin());
        using var client = fixture.CreateClient();
        var queries = fixture.Queries;
        var library = fixture.Library;
        var archive = fixture.Archive;
        var folderA = await CreateTestFolder(client, "FavFolderA");
        var folderB = await CreateTestFolder(client, "FavFolderB");
        var methodId = await CreateNamedFolderMethod(client, folderA, "FavoriteTarget");

        var userA = new MethodVerifiedPrincipal("issuer-fav", "user-a");
        var userB = new MethodVerifiedPrincipal("issuer-fav", "user-b");
        Assert.True(await library.SetFavoriteAsync(methodId, userA, true));
        Assert.True(await library.SetFavoriteAsync(methodId, userB, false));

        var favQuery = new MethodLibraryQuery(null, false, null, null, null, FavoritesOnly: true, "name", false, 0, 25);
        Assert.Single((await queries.BrowseLibraryAsync(favQuery, userA)).Items);
        Assert.Empty((await queries.BrowseLibraryAsync(favQuery, userB)).Items);

        // Archive hides from User A's active favorites list; create conflicting name in Folder A.
        var preview = (await archive.PreviewArchiveAsync(methodId)).Value!;
        Assert.NotNull((await archive.ArchiveMethodAsync(methodId, preview.Version, preview.References, "operator")).Value);
        Assert.Empty((await queries.BrowseLibraryAsync(favQuery, userA)).Items);
        await CreateNamedFolderMethod(client, folderA, "FavoriteTarget");

        // Restore to Folder B keeping original name succeeds; User A's favorite reappears while User B remains empty.
        Assert.True(await archive.RestoreAsync(methodId, new(2, "FavoriteTarget", folderB), "operator", default));
        Assert.Equal(folderB, (await queries.GetMethodAsync(methodId))!.FolderId);
        Assert.Single((await queries.BrowseLibraryAsync(favQuery, userA)).Items);
        Assert.Empty((await queries.BrowseLibraryAsync(favQuery, userB)).Items);
    }

    private static async Task<Guid> CreateNamedFolderMethod(HttpClient client, Guid? folderId, string name)
    {
        using var response = await client.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(),
            name,
            folderId,
            configuration = MethodTestBody.Scan(),
        });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
    }
}
