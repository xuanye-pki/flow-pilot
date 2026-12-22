using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    [FolderDeleteAcceptanceFact]
    public async Task VerifiedProgramReceiptPreservesExactWavelengthAndRejectsChangedExactCommand()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var client = ReceiptClient(fixture, "tenant-a");
        var id = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        const string exact = "260.1234567890123456789";
        var configuration = new
        {
            methodType = "WavelengthProgram", schemaVersion = 1, instrumentModel = "Lambda 365",
            wavelengths = new[] { new { id, wavelengthNm = 260.1234567890123m } },
        };
        object Payload(string value) => new { requestId, name = "Exact verified program", configuration, wavelengthDecimalText = new[] { new { id, text = value } } };

        using var created = await client.PostAsJsonAsync(MethodsUrl, Payload(exact));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var saved = await created.Content.ReadFromJsonAsync<JsonObject>();
        var methodId = saved!["methodId"]!.GetValue<Guid>();
        await using var reopened = await fixture.ReopenAsync();
        using var sameSubject = ReceiptClient(reopened, "tenant-a-renamed");
        var receipt = await sameSubject.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/commands/create/{requestId}");
        Assert.Equal(exact, receipt!["wavelengthDecimalText"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(260.1234567890123456789m, receipt["configuration"]!["wavelengths"]![0]!["wavelengthNm"]!.GetValue<decimal>());
        using var retry = await sameSubject.PostAsJsonAsync(MethodsUrl, Payload(exact));
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.True(JsonNode.DeepEquals(receipt, await retry.Content.ReadFromJsonAsync<JsonObject>()));
        await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict",
            sameSubject.PostAsJsonAsync(MethodsUrl, Payload("260.1234567890123456788")));
        Assert.Single(await fixture.ReadDraftVersionsAsync(methodId));
    }

    [FolderDeleteAcceptanceFact]
    public async Task C8VerifiedReceiptScopeRejectsChangedCommandsAndQueriesOriginalResultsAfterRestart()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var a = ReceiptClient(fixture, "tenant-a");
        using var b = ReceiptClient(fixture, "tenant-b");
        using var otherSubject = ReceiptClient(fixture, "tenant-a-other");
        using var unverified = ReceiptClient(fixture, "display-only");
        using var anonymous = fixture.CreateClient();
        var requestId = Guid.NewGuid();
        var createReceiptUrl = $"{MethodsUrl}/commands/create/{requestId}";
        var publishReceiptUrl = $"{MethodsUrl}/commands/publish/{requestId}";
        object Create(string name) => new { requestId, name, configuration = MethodTestBody.Scan(ValidParameters()) };
        var create = Create("Original A");

        // Lose both POST response bodies, then recover through the receipt lookup on a reopened Server.
        Guid methodId;
        using (var created = await a.PostAsJsonAsync(MethodsUrl, create))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            methodId = Guid.Parse(created.Headers.Location!.ToString().Split('/').Last());
        }
        await AssertCode(HttpStatusCode.NotFound, "MethodCommandReceiptNotFound", b.GetAsync(createReceiptUrl));
        await AssertCode(HttpStatusCode.NotFound, "MethodCommandReceiptNotFound", otherSubject.GetAsync(createReceiptUrl));
        await AssertCode(HttpStatusCode.Unauthorized, "MethodReceiptRequiresVerifiedIdentity", anonymous.GetAsync(createReceiptUrl));
        await AssertCode(HttpStatusCode.Unauthorized, "MethodReceiptRequiresVerifiedIdentity", unverified.GetAsync(createReceiptUrl));
        await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", anonymous.PostAsJsonAsync(MethodsUrl, create));
        using var createdB = await b.PostAsJsonAsync(MethodsUrl, Create("Independent issuer B"));
        Assert.Equal(HttpStatusCode.Created, createdB.StatusCode);
        var bMethod = (await createdB.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        Assert.NotEqual(methodId, bMethod);
        using var createdOtherSubject = await otherSubject.PostAsJsonAsync(MethodsUrl, Create("Independent subject"));
        Assert.Equal(HttpStatusCode.Created, createdOtherSubject.StatusCode);
        Assert.NotEqual(createdB.Headers.Location, createdOtherSubject.Headers.Location);

        var url = $"{MethodsUrl}/{methodId}";
        var publish = new { requestId, expectedDraftVersion = 1 };
        await AssertCode(HttpStatusCode.NotFound, "MethodCommandReceiptNotFound", a.GetAsync(publishReceiptUrl));
        using (var published = await a.PostAsJsonAsync(url + "/revisions", publish))
            Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        await AssertCode(HttpStatusCode.Conflict, "MethodPublishRequestConflict", anonymous.PostAsJsonAsync(url + "/revisions", publish));
        await AssertCode(HttpStatusCode.NotFound, "MethodCommandReceiptNotFound", b.GetAsync(publishReceiptUrl));
        using var publishedB = await b.PostAsJsonAsync($"{MethodsUrl}/{bMethod}/revisions", publish);
        Assert.Equal(HttpStatusCode.Created, publishedB.StatusCode);
        Assert.Equal(bMethod, (await b.GetFromJsonAsync<JsonObject>(publishReceiptUrl))!["methodId"]!.GetValue<Guid>());
        using var changed = await a.PutAsJsonAsync(url + "/draft",
            new { name = "Newer live draft", expectedDraftVersion = 1, configuration = MethodTestBody.Scan() });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        await using var reopened = await fixture.ReopenAsync();
        using var renamedA = ReceiptClient(reopened, "tenant-a-renamed");
        using var lookup = await renamedA.GetAsync(createReceiptUrl);
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        Assert.Contains("no-store", lookup.Headers.CacheControl?.ToString());
        var originalCreate = (await lookup.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal("Original A", originalCreate["name"]!.GetValue<string>());
        Assert.Equal(1, originalCreate["draftVersion"]!.GetValue<long>());
        Assert.Equal("First display", originalCreate["updatedBy"]!.GetValue<string>());
        using var createReplay = await renamedA.PostAsJsonAsync(MethodsUrl, create);
        Assert.Equal(HttpStatusCode.Created, createReplay.StatusCode);
        Assert.True(JsonNode.DeepEquals(originalCreate, await createReplay.Content.ReadFromJsonAsync<JsonObject>()));
        await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict",
            renamedA.PostAsJsonAsync(MethodsUrl, Create("Different new content")));

        var originalPublish = (await renamedA.GetFromJsonAsync<JsonObject>(publishReceiptUrl))!;
        Assert.Equal(1, originalPublish["draftVersion"]!.GetValue<long>());
        Assert.Equal("Original A", originalPublish["methodName"]!.GetValue<string>());
        using var publishReplay = await renamedA.PostAsJsonAsync(url + "/revisions", publish);
        Assert.Equal(HttpStatusCode.Created, publishReplay.StatusCode);
        Assert.True(JsonNode.DeepEquals(originalPublish, await publishReplay.Content.ReadFromJsonAsync<JsonObject>()));
        await AssertCode(HttpStatusCode.Conflict, "MethodPublishRequestConflict", renamedA.PostAsJsonAsync(url + "/revisions",
            new { requestId, expectedDraftVersion = 2 }));
        await AssertCode(HttpStatusCode.Conflict, "MethodPublishRequestConflict", renamedA.PostAsJsonAsync($"{MethodsUrl}/{bMethod}/revisions", publish));
        Assert.Equal(3, (await renamedA.GetFromJsonAsync<JsonArray>(MethodsUrl))!.Count);
        Assert.Equal((1, 1), await fixture.CountPublicationRowsAsync(methodId));
        Assert.Equal(new long[] { 1, 2 }, (await fixture.ReadDraftVersionsAsync(methodId)).Select(row => row.Version));
    }

    [FolderDeleteAcceptanceFact]
    public async Task C8LegacyPostReplayStillWorksButCannotClaimAReceiptInTheVerifiedLane()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var legacy = fixture.CreateClient();
        using var verified = ReceiptClient(fixture, "tenant-a");
        var requestId = Guid.NewGuid();
        var createPayload = new { requestId, name = "Legacy exact replay", configuration = MethodTestBody.Scan(ValidParameters()) };
        using var created = await legacy.PostAsJsonAsync(MethodsUrl, createPayload);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var original = (await created.Content.ReadFromJsonAsync<JsonObject>())!;
        var url = $"{MethodsUrl}/{original["methodId"]!.GetValue<Guid>()}";
        var publishPayload = new { requestId, expectedDraftVersion = 1 };
        using var published = await legacy.PostAsJsonAsync(url + "/revisions", publishPayload);
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        await AssertCode(HttpStatusCode.NotFound, "MethodCommandReceiptNotFound", verified.GetAsync($"{MethodsUrl}/commands/create/{requestId}"));
        await AssertCode(HttpStatusCode.NotFound, "MethodCommandReceiptNotFound", verified.GetAsync($"{MethodsUrl}/commands/publish/{requestId}"));
        await AssertCode(HttpStatusCode.Conflict, "MethodCreateRequestConflict", verified.PostAsJsonAsync(MethodsUrl, createPayload));
        await AssertCode(HttpStatusCode.Conflict, "MethodPublishRequestConflict", verified.PostAsJsonAsync(url + "/revisions", publishPayload));
        using var replay = await legacy.PostAsJsonAsync(MethodsUrl, createPayload);
        Assert.True(JsonNode.DeepEquals(original, await replay.Content.ReadFromJsonAsync<JsonObject>()));
        using var replayPublish = await legacy.PostAsJsonAsync(url + "/revisions", publishPayload);
        Assert.True(JsonNode.DeepEquals(await published.Content.ReadFromJsonAsync<JsonObject>(), await replayPublish.Content.ReadFromJsonAsync<JsonObject>()));
        Assert.Single((await legacy.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
        Assert.Single((await legacy.GetFromJsonAsync<JsonArray>(RevisionsUrl))!);
    }

    [FolderDeleteAcceptanceFact]
    public async Task C8DisplayOnlyLoginCannotReplayOrBorrowHistoricalAliasesOrAnonymousReceipts()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var anonymous = fixture.CreateClient();
        using var unverified = ReceiptClient(fixture, "display-only");
        using var verified = ReceiptClient(fixture, "tenant-a-matching-alias");

        var requestId = Guid.NewGuid();
        var create = new { requestId, name = "Old display alias", configuration = MethodTestBody.Scan(ValidParameters()) };
        using var created = await anonymous.PostAsJsonAsync(MethodsUrl, create);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        var publishUrl = $"{MethodsUrl}/{id}/revisions";
        var publish = new { requestId, expectedDraftVersion = 1 };
        using var published = await anonymous.PostAsJsonAsync(publishUrl, publish);
        Assert.Equal(HttpStatusCode.Created, published.StatusCode);
        await fixture.MarkHistoricalDisplayReceiptsAsync(requestId, "verified-primary-name");
        await AssertCode(HttpStatusCode.NotFound, "MethodCommandReceiptNotFound", verified.GetAsync($"{MethodsUrl}/commands/create/{requestId}"));
        await AssertCode(HttpStatusCode.NotFound, "MethodCommandReceiptNotFound", verified.GetAsync($"{MethodsUrl}/commands/publish/{requestId}"));

        foreach (var client in new[] { unverified, anonymous, verified })
        {
            var legacy = client != unverified;
            var status = legacy ? HttpStatusCode.Conflict : HttpStatusCode.Unauthorized;
            await AssertCode(status, legacy ? "MethodCreateRequestConflict" : "MethodCommandRequiresVerifiedIdentity",
                client.PostAsJsonAsync(MethodsUrl, create));
            await AssertCode(status, legacy ? "MethodPublishRequestConflict" : "MethodCommandRequiresVerifiedIdentity",
                client.PostAsJsonAsync(publishUrl, publish));
        }

        // An authenticated display name is not a legacy anonymous lane even with an unused key.
        var freshId = Guid.NewGuid();
        var freshCreate = new { requestId = freshId, name = "Explicit anonymous", configuration = MethodTestBody.Scan(ValidParameters()) };
        var freshPublish = new { requestId = freshId, expectedDraftVersion = 1 };
        await AssertCode(HttpStatusCode.Unauthorized, "MethodCommandRequiresVerifiedIdentity",
            unverified.PostAsJsonAsync(MethodsUrl, freshCreate));
        await AssertCode(HttpStatusCode.Unauthorized, "MethodCommandRequiresVerifiedIdentity",
            unverified.PostAsJsonAsync(publishUrl, freshPublish));
        Assert.Single((await anonymous.GetFromJsonAsync<JsonArray>(MethodsUrl))!);
        Assert.Equal((1, 1), await fixture.CountPublicationRowsAsync(id));

        using var anonymousFresh = await anonymous.PostAsJsonAsync(MethodsUrl, freshCreate);
        using var anonymousReplay = await anonymous.PostAsJsonAsync(MethodsUrl, freshCreate);
        Assert.Equal(HttpStatusCode.Created, anonymousFresh.StatusCode);
        Assert.Equal(anonymousFresh.Headers.Location, anonymousReplay.Headers.Location);
        using var anonPublish = await anonymous.PostAsJsonAsync(publishUrl, freshPublish);
        using var anonPublishReplay = await anonymous.PostAsJsonAsync(publishUrl, freshPublish);
        Assert.Equal(HttpStatusCode.Created, anonPublish.StatusCode);
        Assert.Equal(anonPublish.Headers.Location, anonPublishReplay.Headers.Location);
        Assert.Equal((1, 2), await fixture.CountPublicationRowsAsync(id));
    }

    [FolderDeleteAcceptanceFact]
    public async Task SaveDraftRejectsDisplayOnlyAuthenticatedIdentitiesAndLeavesDraftVersionUnchanged()
    {
        await using var fixture = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection());
        using var verified = ReceiptClient(fixture, "tenant-a");
        using var displayOnly = ReceiptClient(fixture, "display-only");
        using var blank = ReceiptClient(fixture, "blank");
        using var anonymous = fixture.CreateClient();

        using var created = await verified.PostAsJsonAsync(MethodsUrl, new
        {
            requestId = Guid.NewGuid(),
            name = "Original Draft",
            configuration = MethodTestBody.Scan(ValidParameters()),
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var methodId = (await created.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        var draftUrl = $"{MethodsUrl}/{methodId}/draft";

        foreach (var unverified in new[] { displayOnly, blank })
        {
            await AssertCode(HttpStatusCode.Unauthorized, "MethodCommandRequiresVerifiedIdentity",
                unverified.PutAsJsonAsync(draftUrl, new
                {
                    expectedDraftVersion = 1L,
                    name = "Unauthorized Rewrite",
                    configuration = MethodTestBody.Scan(ValidParameters()),
                }));
        }

        var unchanged = (await verified.GetFromJsonAsync<JsonObject>($"{MethodsUrl}/{methodId}"))!;
        Assert.Equal(1L, unchanged["draftVersion"]!.GetValue<long>());
        Assert.Equal("Original Draft", unchanged["name"]!.GetValue<string>());
        Assert.Equal([1L], (await fixture.ReadDraftVersionsAsync(methodId)).Select(row => row.Version));

        using var anonymousSave = await anonymous.PutAsJsonAsync(draftUrl, new
        {
            expectedDraftVersion = 1L,
            name = "Anonymous Legacy Save",
            configuration = MethodTestBody.Scan(ValidParameters()),
        });
        Assert.Equal(HttpStatusCode.OK, anonymousSave.StatusCode);
        Assert.Equal(2L, (await anonymousSave.Content.ReadFromJsonAsync<JsonObject>())!["draftVersion"]!.GetValue<long>());

        using var verifiedSave = await verified.PutAsJsonAsync(draftUrl, new
        {
            expectedDraftVersion = 2L,
            name = "Verified Save",
            configuration = MethodTestBody.Scan(ValidParameters()),
        });
        Assert.Equal(HttpStatusCode.OK, verifiedSave.StatusCode);
        Assert.Equal(3L, (await verifiedSave.Content.ReadFromJsonAsync<JsonObject>())!["draftVersion"]!.GetValue<long>());
    }

    private static HttpClient ReceiptClient(MethodApiFixture fixture, string scenario)
    {
        var client = fixture.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Publisher", scenario);
        return client;
    }
}
