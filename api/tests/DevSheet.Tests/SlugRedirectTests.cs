using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.Accounts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DevSheet.Tests;

/// <summary>#12: old public addresses send visitors to the owner's current one, never to someone else.</summary>
public class SlugRedirectTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>, IDisposable
{
    private readonly ApiHost _api = new(factory);

    private async Task<User> NewUser(string slug, bool published = true, bool cv = false)
    {
        using var db = _api.Db();
        var user = new User { DisplayName = "Vera Testova", Slug = slug, IsPublished = published, Email = "vera@example.test" };
        user.Logins.Add(new ExternalLogin { UserId = user.Id, Provider = LoginProviders.Google, ProviderKey = "g-" + slug });
        user.Profile = new Profile { UserId = user.Id, FullName = "Vera Testova", AllowPublicCvDownload = cv };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private async Task Move(Guid userId, string slug) =>
        Assert.Equal(HttpStatusCode.OK, (await _api.Client(userId).PatchAsJsonAsync("/api/me/slug", new { slug })).StatusCode);

    private async Task AssertRedirect(string from, string to)
    {
        var response = await _api.Client().GetAsync(from);
        Assert.Equal(HttpStatusCode.PermanentRedirect, response.StatusCode);
        Assert.Equal(to, response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task An_old_address_redirects_permanently_to_the_current_one()
    {
        var user = await NewUser("vera-old");
        await Move(user.Id, "vera-new");

        await AssertRedirect("/api/public/vera-old", "/api/public/vera-new");
    }

    [Fact]
    public async Task The_cv_link_at_an_old_address_redirects_too()
    {
        var user = await NewUser("cv-old", cv: true);
        await Move(user.Id, "cv-new");

        await AssertRedirect("/api/public/cv-old/cv.pdf", "/api/public/cv-new/cv.pdf");
    }

    [Fact]
    public async Task Mixed_case_old_address_redirects()
    {
        var user = await NewUser("case-old");
        await Move(user.Id, "case-new");

        await AssertRedirect("/api/public/Case-Old", "/api/public/case-new");
    }

    [Fact]
    public async Task A_chain_of_renames_redirects_in_one_hop()
    {
        var user = await NewUser("chain-a");
        await Move(user.Id, "chain-b");
        await Move(user.Id, "chain-c");

        await AssertRedirect("/api/public/chain-a", "/api/public/chain-c");
        await AssertRedirect("/api/public/chain-b", "/api/public/chain-c");
    }

    [Fact]
    public async Task No_redirect_when_the_owner_is_unpublished()
    {
        var user = await NewUser("hidden-old", published: false);
        await Move(user.Id, "hidden-new");

        Assert.Equal(HttpStatusCode.NotFound, (await _api.Client().GetAsync("/api/public/hidden-old")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.Client().GetAsync("/api/public/hidden-old/cv.pdf")).StatusCode);
    }

    [Fact]
    public async Task A_new_owner_of_an_expired_address_is_never_redirected_away()
    {
        var first = await NewUser("shared-name");
        await Move(first.Id, "first-elsewhere");
        using (var db = _api.Db())
        {
            (await db.SlugHistory.SingleAsync(h => h.Slug == "shared-name")).ReleasedAt = DateTime.UtcNow.AddDays(-91);
            await db.SaveChangesAsync();
        }
        var second = await NewUser("second-start", published: false);
        await Move(second.Id, "shared-name");

        Assert.Equal(HttpStatusCode.NotFound, (await _api.Client().GetAsync("/api/public/shared-name")).StatusCode);

        using (var db = _api.Db())
        {
            (await db.Users.FirstAsync(u => u.Id == second.Id)).IsPublished = true;
            await db.SaveChangesAsync();
        }
        var page = await _api.Client().GetAsync("/api/public/shared-name");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("shared-name", JsonDocument.Parse(await page.Content.ReadAsStringAsync()).RootElement.GetProperty("slug").GetString());
    }

    [Fact]
    public async Task A_renamed_GitHub_login_keeps_the_slug_and_the_page()
    {
        var user = await NewUser("vera-gh");
        using (var scope = _api.Factory.Services.CreateScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<AccountService>();
            Assert.Null(await accounts.ConnectGithubAsync(user.Id, new GithubGrant(4242, "vera-old-login", "gho_test")));
            Assert.Null(await accounts.ConnectGithubAsync(user.Id, new GithubGrant(4242, "vera-new-login", "gho_test")));
        }

        using (var db = _api.Db()) Assert.Equal("vera-gh", (await db.Users.FirstAsync(u => u.Id == user.Id)).Slug);
        var page = await _api.Client().GetAsync("/api/public/vera-gh");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("vera-new-login", JsonDocument.Parse(await page.Content.ReadAsStringAsync()).RootElement.GetProperty("githubLogin").GetString());
    }

    public void Dispose() => _api.Dispose();
}
