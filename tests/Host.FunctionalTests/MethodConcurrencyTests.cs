using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FlowPilot.Server.Endpoints;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    [FolderDeleteAcceptanceFact]
    public async Task C8SimultaneousDraftAndLibraryWritesCompareIndependentVersions()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var first = fixture.CreateClient();
        using var second = fixture.CreateClient();
        var methodId = await CreateTestFolderMethod(first, null);
        var folderA = await CreateTestFolder(first, "A");
        var folderB = await CreateTestFolder(first, "B");
        var url = $"{MethodsUrl}/{methodId}";
        const string methodLock = "SELECT method_id FROM methods.wavelength_scan_methods FOR NO KEY UPDATE;";
        object Save(long version, string name) =>
            new { expectedDraftVersion = version, name, configuration = MethodTestBody.Scan(ValidParameters()) };
        object Move(long version, Guid? folder) =>
            new { expectedLibraryVersion = version, folderId = folder };

        var (saved, staleSave) = SingleWinner(await fixture.RaceWritesAsync(methodLock,
            ct => first.PutAsJsonAsync(url + "/draft", Save(1, "A Save"), ct),
            ct => second.PutAsJsonAsync(url + "/draft", Save(1, "B Save"), ct)));
        using (saved)
        using (staleSave)
        {
            var winner = (await saved.Content.ReadFromJsonAsync<JsonObject>())!;
            var conflict = (await staleSave.Content.ReadFromJsonAsync<MethodEndpoints.MethodDraftConflict>())!;
            Assert.Equal("MethodDraftVersionConflict", conflict.Code);
            Assert.Equal(2, conflict.CurrentDraftVersion);
            Assert.Equal(winner["name"]!.GetValue<string>(), conflict.CurrentDraft.Name);
            Assert.Equal(1, conflict.CurrentDraft.LibraryVersion);
        }
        Assert.Equal(new long[] { 1, 2 }, (await fixture.ReadDraftVersionsAsync(methodId)).Select(row => row.Version));

        var (moved, staleMove) = SingleWinner(await fixture.RaceWritesAsync(methodLock,
            ct => first.PutAsJsonAsync(url + "/folder", Move(1, folderA), ct),
            ct => second.PutAsJsonAsync(url + "/folder", Move(1, folderB), ct)));
        Guid movedTo;
        using (moved)
        using (staleMove)
        {
            var winner = (await moved.Content.ReadFromJsonAsync<JsonObject>())!;
            movedTo = winner["folderId"]!.GetValue<Guid>();
            var conflict = (await staleMove.Content.ReadFromJsonAsync<MethodEndpoints.MethodLibraryVersionConflict>())!;
            Assert.Equal("MethodLibraryVersionConflict", conflict.Code);
            Assert.Equal(2, conflict.CurrentLibraryVersion);
            Assert.Equal(movedTo, conflict.CurrentMethod!.FolderId);
            Assert.Equal(2, conflict.CurrentMethod.DraftVersion);
            Assert.Equal(2, conflict.CurrentMethod.LibraryVersion);
        }
        Assert.Equal(new long[] { 1, 2 }, (await fixture.ReadDraftVersionsAsync(methodId)).Select(row => row.Version));

        var differentFolder = movedTo == folderA ? folderB : folderA;
        var independent = await fixture.RaceWritesAsync(methodLock,
            ct => first.PutAsJsonAsync(url + "/draft", Save(2, "Independent content"), ct),
            ct => second.PutAsJsonAsync(url + "/folder", Move(2, differentFolder), ct));
        foreach (var reply in independent)
        {
            using (reply)
                Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        }
        using var missingVersion = await first.PutAsJsonAsync(url + "/folder", new { folderId = folderA });
        Assert.Equal(HttpStatusCode.BadRequest, missingVersion.StatusCode);
        using var invalidVersion = await first.PutAsJsonAsync(url + "/folder", Move(0, folderA));
        Assert.Equal(HttpStatusCode.BadRequest, invalidVersion.StatusCode);
        using var sameDestinationWithStaleToken = await first.PutAsJsonAsync(url + "/folder", Move(2, differentFolder));
        Assert.Equal(HttpStatusCode.Conflict, sameDestinationWithStaleToken.StatusCode);
        Assert.Equal(3, (await sameDestinationWithStaleToken.Content.ReadFromJsonAsync<MethodEndpoints.MethodLibraryVersionConflict>())!.CurrentLibraryVersion);

        await using var restarted = await fixture.ReopenAsync();
        using var reloaded = restarted.CreateClient();
        var final = (await reloaded.GetFromJsonAsync<JsonObject>(url))!;
        Assert.Equal("Independent content", final["name"]!.GetValue<string>());
        Assert.Equal(differentFolder, final["folderId"]!.GetValue<Guid>());
        Assert.Equal(3, final["draftVersion"]!.GetValue<long>());
        Assert.Equal(3, final["libraryVersion"]!.GetValue<long>());
        Assert.Equal(new long[] { 1, 2, 3 }, (await fixture.ReadDraftVersionsAsync(methodId)).Select(row => row.Version));
    }

    [FolderDeleteAcceptanceFact]
    public async Task C8FolderRenameAndMoveWithSameVersionHaveOneWinner()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var first = fixture.CreateClient();
        using var second = fixture.CreateClient();
        var source = await CreateTestFolder(first, "Source");
        var target = await CreateTestFolder(first, "Target");
        var url = FolderUrl(source);

        var (winner, conflict) = SingleWinner(await fixture.RaceWritesAsync(
            "LOCK TABLE methods.method_folders IN SHARE ROW EXCLUSIVE MODE;",
            ct => first.PutAsJsonAsync(url, new { name = "Renamed source", expectedLibraryVersion = 1 }, ct),
            ct => second.PutAsJsonAsync(url + "/parent", new { parentFolderId = target, expectedLibraryVersion = 1 }, ct)));
        using (winner)
        using (conflict)
        {
            var saved = (await winner.Content.ReadFromJsonAsync<FlowPilot.Modules.Methods.Contracts.MethodFolderSummary>())!;
            var stale = (await conflict.Content.ReadFromJsonAsync<MethodEndpoints.MethodLibraryVersionConflict>())!;
            Assert.Equal(2, stale.CurrentLibraryVersion);
            Assert.Equal(saved, stale.CurrentFolder);
            Assert.True(saved.ParentFolderId == target ^ saved.Name == "Renamed source");
        }
    }

    private static (HttpResponseMessage Winner, HttpResponseMessage Conflict) SingleWinner(HttpResponseMessage[] replies) =>
        (Assert.Single(replies, reply => reply.StatusCode == HttpStatusCode.OK),
         Assert.Single(replies, reply => reply.StatusCode == HttpStatusCode.Conflict));
}
