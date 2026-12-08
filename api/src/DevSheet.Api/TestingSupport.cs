using DevSheet.Application.Abstractions;
using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.Accounts;
using DevSheet.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DevSheet.Api;

/// <summary>
/// Support for the end-to-end tests (Playwright). Everything here exists only when the API runs in the
/// <c>Testing</c> environment; in Development and Production the endpoint is not mapped at all (404).
/// </summary>
public static class TestingSupport
{
    public const string Environment = "Testing";

    public static bool IsTesting(this IHostEnvironment env) => env.IsEnvironment(Environment);

    /// <summary>
    /// With <c>Testing:StubGitHub=true</c>, syncing reads fixed, fictional repositories instead of calling GitHub.
    /// Off by default so the API's own integration tests (also in Testing) keep their own fakes.
    /// </summary>
    public static void AddTestingServices(this IServiceCollection services, IHostEnvironment env, IConfiguration config)
    {
        if (!env.IsTesting() || !config.GetValue("Testing:StubGitHub", false)) return;
        services.RemoveAll<IGitHubRepoSource>();
        services.AddScoped<IGitHubRepoSource, StubRepoSource>();
    }

    public record SignInRequest(string? Login, bool CompleteOnboarding = true);

    /// <summary>The password of every account the test sign-in creates (fictional; Testing only).</summary>
    public const string Password = "e2e-password-1234";

    /// <summary>
    /// POST /api/testing/sign-in {login}: signs this browser in as a fictional user, created on first use with a
    /// confirmed password login ({login}@e2e.example.test, <see cref="Password"/>) and a GitHub connection (a fake
    /// token, used only by the stub). Replaces signing up through the inbox, which most tests do not need.
    /// </summary>
    public static void MapTestingEndpoints(this WebApplication app)
    {
        if (!app.Environment.IsTesting()) return;

        app.MapPost("/api/testing/sign-in", async ([FromBody] SignInRequest body, HttpContext http, [FromServices] AppDbContext db,
            [FromServices] ITokenProtector tokens, [FromServices] OnboardingService onboarding) =>
        {
            var login = string.IsNullOrWhiteSpace(body.Login) ? "e2e-user" : body.Login.Trim().ToLowerInvariant();
            // A stable id per login, so signing in again finds the same account.
            var githubId = 900_000_000L + StableHash(login) % 1_000_000;
            var email = $"{login}@e2e.example.test";
            var normalized = PasswordLogin.Normalize(email);
            // Also finds accounts made before sign-in by GitHub was removed: they kept their GitHub connection.
            var user = await db.Users.Include(u => u.PasswordLogin).FirstOrDefaultAsync(u =>
                u.PasswordLogin!.NormalizedEmail == normalized || u.GithubConnection!.GithubId == githubId);
            if (user is null)
            {
                user = new User
                {
                    DisplayName = "Test " + login, Email = email,
                    Slug = await AccountService.FreeSlugAsync(db, login, http.RequestAborted),
                };
                user.GithubConnection = new GithubConnection
                {
                    UserId = user.Id, GithubId = githubId, Login = login, EncryptedToken = tokens.Protect("e2e-fake-token"),
                };
                db.Users.Add(user);
            }
            if (user.PasswordLogin is null)
            {
                var now = DateTime.UtcNow;
                user.PasswordLogin = new PasswordLogin
                {
                    UserId = user.Id, Email = email, NormalizedEmail = normalized, CreatedAt = now, PasswordChangedAt = now,
                    EmailConfirmedAt = now, PasswordHash = new PasswordHasher<PasswordLogin>().HashPassword(new PasswordLogin(), Password),
                };
            }
            await db.SaveChangesAsync(http.RequestAborted);
            if (body.CompleteOnboarding) await onboarding.CompleteAsync(user.Id);

            await Sessions.SignInAsync(http, user.Id);
            return Results.Ok(new { user.Id, user.Slug });
        });
    }

    // FNV-1a: string.GetHashCode changes with every process start.
    private static uint StableHash(string s)
    {
        var h = 2166136261u;
        foreach (var c in s) h = (h ^ c) * 16777619u;
        return h;
    }

    /// <summary>Fixed, fictional repositories for the stubbed sync.</summary>
    public sealed class StubRepoSource : IGitHubRepoSource
    {
        private static readonly Dictionary<string, Dictionary<string, long>> Languages = new()
        {
            ["ledger-api"] = new() { ["C#"] = 90_000, ["PLpgSQL"] = 4_000 },
            ["trail-map"] = new() { ["TypeScript"] = 50_000, ["CSS"] = 6_000 },
            ["dotfiles"] = new() { ["Shell"] = 2_000 },
        };

        public Task<RemoteRepoList> GetPublicReposAsync(string login, string token, int max, CancellationToken ct = default) =>
            Task.FromResult(new RemoteRepoList(
            [
                new(910_001, login, "ledger-api", "A double-entry bookkeeping API.", $"https://github.com/{login}/ledger-api", 12, false,
                    new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), "main"),
                new(910_002, login, "trail-map", "Hiking trails on a map.", $"https://github.com/{login}/trail-map", 3, false,
                    new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc), "main"),
                new(910_003, login, "dotfiles", null, $"https://github.com/{login}/dotfiles", 0, false,
                    new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc), "main"),
            ], Rate: null));

        /// <summary>The stub's data never changes, so a request with the stub's ETag gets 304.</summary>
        public Task<RemoteLanguages> GetLanguagesAsync(string token, RemoteRepo repo, string? etag, CancellationToken ct = default)
        {
            var current = $"\"stub-{repo.Name}\"";
            return Task.FromResult(etag == current ? RemoteLanguages.NotModified() : RemoteLanguages.Changed(Languages[repo.Name], current));
        }

        /// <summary>Every file is a manifest the real adapter would fetch, plus a few it would only list.</summary>
        public Task<RemoteManifests> GetManifestsAsync(string token, RemoteRepo repo, CancellationToken ct = default)
        {
            var files = Files.GetValueOrDefault(repo.Name, []);
            var paths = files.Select(f => f.Path).Concat(Listed.GetValueOrDefault(repo.Name, [])).ToList();
            return Task.FromResult(new RemoteManifests(paths, files));
        }

        private static readonly Dictionary<string, ManifestFile[]> Files = new()
        {
            ["ledger-api"] =
            [
                new("src/Ledger.Api/Ledger.Api.csproj", """
                    <Project Sdk="Microsoft.NET.Sdk.Web">
                      <ItemGroup><PackageReference Include="Npgsql.EntityFrameworkCore.PostgreSQL" Version="9.0.0" /></ItemGroup>
                    </Project>
                    """),
            ],
            ["trail-map"] = [new("package.json", """{"dependencies":{"react":"^19.0.0","leaflet":"^1.9.4"}}""")],
        };

        private static readonly Dictionary<string, string[]> Listed = new()
        {
            ["ledger-api"] = ["Dockerfile", ".github/workflows/ci.yml", "src/Ledger.Api/Program.cs"],
            ["dotfiles"] = [".zshrc"],
        };
    }
}
