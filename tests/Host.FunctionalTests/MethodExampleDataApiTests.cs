using System.Net;
using System.Net.Http.Json;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    [FolderDeleteAcceptanceFact]
    public async Task ExampleFoldersAndSixDraftsAreOptInAndKeptAcrossHostRestart()
    {
        await using var host = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = host.CreateClient();

        async Task<MethodFolderSummary[]> Folders(HttpClient browser) =>
            (await browser.GetFromJsonAsync<MethodFolderSummary[]>(MethodsUrl + "/folders"))!;
        async Task<WavelengthScanMethodSummary[]> Methods(HttpClient browser) =>
            (await browser.GetFromJsonAsync<WavelengthScanMethodSummary[]>(MethodsUrl))!;

        Assert.Empty(await Folders(client));
        Assert.Empty(await Methods(client));
        var userFolder = await CreateTestFolder(client, "QC Routine");
        Assert.True(await host.SeedExamplesAsync(includeDrafts: false));
        var seededFolders = await Folders(client);
        Assert.Equal(15, seededFolders.Length);
        var examples = Assert.Single(seededFolders, folder => folder.Name == "Examples");
        Assert.Null(examples.ParentFolderId);
        Assert.Equal(3, seededFolders.Count(folder => folder.ParentFolderId == examples.FolderId));
        Assert.Equal(userFolder, Assert.Single(seededFolders, folder => folder.ParentFolderId is null && folder.Name == "QC Routine").FolderId);
        Assert.Empty(await Methods(client));

        Assert.True(await host.SeedExamplesAsync(includeDrafts: true));
        var drafts = await Methods(client);
        Assert.Equal(6, drafts.Length);
        Assert.Equal(["Scan", "ScanningQuant", "ThermalDenaturation", "TimeDrive", "WavelengthProgram", "WavelengthQuant"],
            drafts.Select(draft => draft.MethodType).OrderBy(type => type, StringComparer.Ordinal).ToArray());
        Assert.All(drafts, draft =>
        {
            Assert.StartsWith("[Example]", draft.Name);
            Assert.NotNull(draft.FolderId);
            Assert.NotEqual(userFolder, draft.FolderId);
            Assert.Null(draft.LatestPublishedRevisionId);
            Assert.Equal(1L, draft.DraftVersion);
        });
        var folderToRename = Assert.Single(seededFolders, folder => folder.Name == "Forced Degradation");
        using var renamed = await client.PutAsJsonAsync(MethodsUrl + "/folders/" + folderToRename.FolderId,
            new RenameMethodFolderRequest("My renamed example folder", folderToRename.LibraryVersion));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);

        await using var restarted = await host.ReopenAsync();
        using var freshClient = restarted.CreateClient();
        Assert.True(await restarted.SeedExamplesAsync(includeDrafts: true));
        Assert.Equal(drafts.Select(draft => draft.MethodId), (await Methods(freshClient)).Select(draft => draft.MethodId));
        var restartedFolders = await Folders(freshClient);
        Assert.Equal(seededFolders.Select(folder => folder.FolderId).Order(), restartedFolders.Select(folder => folder.FolderId).Order());
        Assert.Equal("My renamed example folder", Assert.Single(restartedFolders, folder => folder.FolderId == folderToRename.FolderId).Name);
    }

    [FolderDeleteAcceptanceFact]
    public async Task ExistingUserExamplesRootIsNotAdoptedOrModified()
    {
        await using var host = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = host.CreateClient();
        var userRoot = await CreateTestFolder(client, "eXamples");
        var userChild = await CreateTestFolder(client, "User content", userRoot);
        var userMethod = await CreateTestFolderMethod(client, userChild);

        Assert.False(await host.SeedExamplesAsync(includeDrafts: true));
        Assert.False(await host.SeedExamplesAsync(includeDrafts: true));
        var folders = (await client.GetFromJsonAsync<MethodFolderSummary[]>(MethodsUrl + "/folders"))!;
        Assert.Equal(2, folders.Length);
        Assert.Equal("eXamples", Assert.Single(folders, folder => folder.FolderId == userRoot).Name);
        Assert.Equal(userRoot, Assert.Single(folders, folder => folder.FolderId == userChild).ParentFolderId);
        var methods = (await client.GetFromJsonAsync<WavelengthScanMethodSummary[]>(MethodsUrl))!;
        Assert.Equal(userMethod, Assert.Single(methods).MethodId);
    }
}
