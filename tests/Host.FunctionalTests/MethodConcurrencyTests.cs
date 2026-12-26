using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FlowPilot.Server.Endpoints;

namespace FlowPilot.Tests.Host;

[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class MethodConcurrencyTests : MethodApiTestBase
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
        const string methodLock = "SELECT method_id FROM methods.methods FOR NO KEY UPDATE;";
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
            var conflict = (await staleSave.Content.ReadFromJsonAsync<MethodDraftConflict>())!;
            Assert.Equal("MethodDraftVersionConflict", conflict.Code);
            Assert.Equal(2, conflict.CurrentDraftVersion);
            Assert.Equal(winner["name"]!.GetValue<string>(), conflict.CurrentDraft.Name);
            Assert.Equal(2, conflict.CurrentDraft.LibraryVersion);
        }
        Assert.Equal(new long[] { 2 }, (await fixture.ReadDraftVersionsAsync(methodId)).Select(row => row.Version));

        var (moved, staleMove) = SingleWinner(await fixture.RaceWritesAsync(methodLock,
            ct => first.PutAsJsonAsync(url + "/folder", Move(2, folderA), ct),
            ct => second.PutAsJsonAsync(url + "/folder", Move(2, folderB), ct)));
        Guid movedTo;
        using (moved)
        using (staleMove)
        {
            var winner = (await moved.Content.ReadFromJsonAsync<JsonObject>())!;
            movedTo = winner["folderId"]!.GetValue<Guid>();
            var conflict = (await staleMove.Content.ReadFromJsonAsync<MethodLibraryVersionConflict>())!;
            Assert.Equal("MethodLibraryVersionConflict", conflict.Code);
            Assert.Equal(3, conflict.CurrentLibraryVersion);
            Assert.Equal(movedTo, conflict.CurrentMethod!.FolderId);
            Assert.Equal(2, conflict.CurrentMethod.DraftVersion);
            Assert.Equal(3, conflict.CurrentMethod.LibraryVersion);
        }
        Assert.Equal(new long[] { 2 }, (await fixture.ReadDraftVersionsAsync(methodId)).Select(row => row.Version));

        var differentFolder = movedTo == folderA ? folderB : folderA;
        var racing = await fixture.RaceWritesAsync(methodLock,
            ct => first.PutAsJsonAsync(url + "/draft", new { expectedDraftVersion = 2, expectedLibraryVersion = 3,
                name = "Independent content", configuration = MethodTestBody.Scan(ValidParameters()) }, ct),
            ct => second.PutAsJsonAsync(url + "/folder", Move(3, differentFolder), ct));
        var (successful, conflictReply) = SingleWinner(racing);
        successful.Dispose();
        conflictReply.Dispose();
        using var missingVersion = await first.PutAsJsonAsync(url + "/folder", new { folderId = folderA });
        Assert.Equal(HttpStatusCode.BadRequest, missingVersion.StatusCode);
        using var invalidVersion = await first.PutAsJsonAsync(url + "/folder", Move(0, folderA));
        Assert.Equal(HttpStatusCode.BadRequest, invalidVersion.StatusCode);
        using var sameDestinationWithStaleToken = await first.PutAsJsonAsync(url + "/folder", Move(2, differentFolder));
        Assert.Equal(HttpStatusCode.Conflict, sameDestinationWithStaleToken.StatusCode);
        Assert.Equal(4, (await sameDestinationWithStaleToken.Content.ReadFromJsonAsync<MethodLibraryVersionConflict>())!.CurrentLibraryVersion);

        await using var restarted = await fixture.ReopenAsync();
        using var reloaded = restarted.CreateClient();
        var final = (await reloaded.GetFromJsonAsync<JsonObject>(url))!;
        var saveWon = final["draftVersion"]!.GetValue<long>() == 3;
        Assert.Equal(saveWon, final["name"]!.GetValue<string>() == "Independent content");
        Assert.Equal(saveWon ? movedTo : differentFolder, final["folderId"]!.GetValue<Guid>());
        Assert.Equal(4, final["libraryVersion"]!.GetValue<long>());
        Assert.Equal(saveWon ? 3 : 2, Assert.Single(await fixture.ReadDraftVersionsAsync(methodId)).Version);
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
            var stale = (await conflict.Content.ReadFromJsonAsync<MethodLibraryVersionConflict>())!;
            Assert.Equal(2, stale.CurrentLibraryVersion);
            Assert.Equal(saved, stale.CurrentFolder);
            Assert.True(saved.ParentFolderId == target ^ saved.Name == "Renamed source");
        }
    }

    private static (HttpResponseMessage Winner, HttpResponseMessage Conflict) SingleWinner(HttpResponseMessage[] replies) =>
        (Assert.Single(replies, reply => reply.StatusCode == HttpStatusCode.OK),
         Assert.Single(replies, reply => reply.StatusCode == HttpStatusCode.Conflict));
}
