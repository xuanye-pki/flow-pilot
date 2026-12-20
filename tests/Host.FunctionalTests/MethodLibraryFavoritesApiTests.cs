using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Nodes;
using FlowPilot.Modules.Methods.Contracts;

namespace FlowPilot.Tests.Host;

public sealed partial class MethodApiTests
{
    [FolderDeleteAcceptanceFact]
    public async Task C2FavoritesRemainPrivateAndPersistentAcrossHostRestart()
    {
        // Supply trusted test principals at the Host fixture boundary, not through production authentication.
        static ClaimsPrincipal User(string issuer, string subject, string display = "Same display") =>
            new(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, subject, ClaimValueTypes.String, issuer),
                new Claim(ClaimTypes.Name, display),
            ], "FunctionalTest"));
        const string issuer = "favorites-test-issuer";
        const string subjectA = "favorites-a";
        const string subjectB = "favorites-b";

        await using var firstHost = await MethodApiFixture.StartAsync(GuardedFolderDeleteTestConnection(), trustedUser: User(issuer, subjectA));
        Guid folder = default;
        async Task<Guid> Create(HttpClient client, string name)
        {
            using var response = await client.PostAsJsonAsync(MethodsUrl, new
            {
                requestId = Guid.NewGuid(), name, folderId = folder, configuration = MethodTestBody.Scan(),
            });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonObject>())!["methodId"]!.GetValue<Guid>();
        }
        static string FavoriteUrl(Guid method) => $"{MethodsUrl}/{method}/favorite";
        static async Task SetFavorite(HttpClient client, Guid method, bool value)
        {
            using var response = await client.PutAsJsonAsync(FavoriteUrl(method), new SetMethodFavoriteRequest(value));
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        async Task ExpectFavorites(HttpClient client, bool canFavorite, params Guid[] expected)
        {
            using var response = await client.GetAsync($"{MethodsUrl}/library?FolderOnly=true&FolderId={folder:D}&MethodType=Scan&Status=draft&FavoritesOnly=true&Query=Favorite&Sort=name");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
            var page = (await response.Content.ReadFromJsonAsync<MethodLibraryPage>())!;
            Assert.Equal(canFavorite, page.CanFavorite);
            Assert.Equal(expected.Length, page.TotalCount);
            Assert.Equal(expected, page.Items.Select(item => item.Method.MethodId).ToArray());
            Assert.All(page.Items, item => Assert.True(item.IsFavorite));
            var badge = Assert.Single(page.FolderCounts, row => row.FolderId == folder);
            Assert.Equal(2, badge.MethodCount);
            Assert.Equal(expected.Length, badge.FavoriteCount);
        }

        Guid alpha, beta;
        using (var a = firstHost.CreateClient())
        {
            folder = await CreateTestFolder(a, "Favorites integration");
            alpha = await Create(a, "Favorite Alpha");
            beta = await Create(a, "Favorite Beta");
            await using var secondHost = await firstHost.ReopenAsync(User(issuer, subjectB));
            using var b = secondHost.CreateClient();
            await using var anonymousHost = await firstHost.ReopenAsync();
            using var anonymous = anonymousHost.CreateClient();

            await SetFavorite(a, alpha, true);
            await SetFavorite(a, alpha, true);
            await SetFavorite(b, beta, true);
            await AssertCode(HttpStatusCode.Unauthorized, "MethodFavoritesRequireVerifiedIdentity",
                anonymous.PutAsJsonAsync(FavoriteUrl(alpha), new SetMethodFavoriteRequest(false)));
            await ExpectFavorites(anonymous, false);
            await ExpectFavorites(a, true, alpha);
            await ExpectFavorites(b, true, beta);
            await SetFavorite(b, alpha, true);
        }
        await firstHost.StopAsync();

        await using var restartedA = await firstHost.ReopenAsync(User(issuer, subjectA, "Renamed display"));
        await using var restartedB = await firstHost.ReopenAsync(User(issuer, subjectB));
        await using var otherIssuer = await firstHost.ReopenAsync(User("other-favorites-issuer", subjectA));
        using var newA = restartedA.CreateClient();
        using var newB = restartedB.CreateClient();
        using var crossIssuer = otherIssuer.CreateClient();
        await ExpectFavorites(newA, true, alpha);
        await ExpectFavorites(newB, true, alpha, beta);
        await ExpectFavorites(crossIssuer, true);
        await SetFavorite(newA, alpha, false);
        await ExpectFavorites(newA, true);
        await ExpectFavorites(newB, true, alpha, beta);
    }
}
