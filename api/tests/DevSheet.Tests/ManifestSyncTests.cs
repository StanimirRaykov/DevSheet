using DevSheet.Application.Abstractions;
using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.GitHub;
using Microsoft.EntityFrameworkCore;

namespace DevSheet.Tests;

/// <summary>Sync reads each repo's manifests (once per push) and suggests the frameworks and tools it finds.</summary>
public class ManifestSyncTests
{
    private const string Csproj = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <ItemGroup><PackageReference Include="Npgsql.EntityFrameworkCore.PostgreSQL" Version="9.0.0" /></ItemGroup>
        </Project>
        """;

    private static readonly Dictionary<string, string> ApiFiles = new()
    {
        ["src/Api.csproj"] = Csproj,
        ["Dockerfile"] = "FROM mcr.microsoft.com/dotnet/aspnet:9.0",
        [".github/workflows/ci.yml"] = "on: push",
        ["README.md"] = "# api",
    };

    private static (GitHubSyncService svc, TestDb t, FakeSource src, FakeClock clock, User user) Setup()
    {
        var t = new TestDb();
        t.SeedSkills();
        var src = new FakeSource();
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 16, 9, 0, 0, TimeSpan.Zero));
        var user = t.AddUser();
        return (new GitHubSyncService(t.Db, new PassthroughProtector(), src, clock), t, src, clock, user);
    }

    private static void NextSyncWindow(FakeClock c) => c.Advance(GitHubSyncService.MinInterval + TimeSpan.FromMinutes(1));

    private static async Task<List<(string Name, LinkStatus Status)>> Links(TestDb t, long githubRepoId)
    {
        t.Db.ChangeTracker.Clear();
        var repo = await t.Db.GithubRepos.SingleAsync(r => r.GithubRepoId == githubRepoId);
        return (await t.Db.ProjectSkills.Include(l => l.Skill).Include(l => l.Project)
                .Where(l => l.Project!.GithubRepoId == repo.Id).ToListAsync())
            .Select(l => (l.Skill!.Name, l.Status)).OrderBy(l => l.Name).ToList();
    }

    [Fact]
    public async Task Manifests_add_Suggested_framework_and_tool_skills()
    {
        var (svc, t, src, _, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "api", files: ApiFiles)];

        await svc.SyncAsync(user.Id);

        var links = await Links(t, 1);
        Assert.Equal(["ASP.NET Core", "C#", "Docker", "GitHub Actions", "PostgreSQL"], links.Select(l => l.Name));
        Assert.All(links, l => Assert.Equal(LinkStatus.Suggested, l.Status));
    }

    [Fact]
    public async Task Scan_marks_the_push_it_read()
    {
        var (svc, t, src, _, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "api", files: ApiFiles)];

        await svc.SyncAsync(user.Id);

        var repo = await t.Db.GithubRepos.SingleAsync();
        Assert.Equal(FakeSource.Pushed, repo.ManifestsScannedPushedAt);
    }

    [Fact]
    public async Task Same_push_is_not_scanned_again_but_a_new_push_is()
    {
        var (svc, t, src, clock, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "api", files: ApiFiles)];
        await svc.SyncAsync(user.Id);

        NextSyncWindow(clock);
        await svc.SyncAsync(user.Id);
        Assert.Equal(["api"], src.ManifestCalls);

        NextSyncWindow(clock);
        src.Repos = [FakeSource.Repo(1, "api", files: ApiFiles, pushedAt: FakeSource.Pushed.AddDays(1))];
        await svc.SyncAsync(user.Id);
        Assert.Equal(["api", "api"], src.ManifestCalls);
    }

    [Fact]
    public async Task Fork_is_not_scanned()
    {
        var (svc, t, src, _, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "fork", isFork: true, files: ApiFiles)];

        await svc.SyncAsync(user.Id);

        Assert.Empty(src.ManifestCalls);
        Assert.Equal(0, await t.Db.ProjectSkills.CountAsync());
    }

    [Fact]
    public async Task One_repo_failing_does_not_fail_the_sync_and_is_retried_later()
    {
        var (svc, t, src, clock, user) = Setup();
        using var _ = t;
        src.ManifestsFailFor.Add("bad");
        src.Repos = [FakeSource.Repo(1, "bad", files: ApiFiles), FakeSource.Repo(2, "good", files: ApiFiles)];

        var result = await svc.SyncAsync(user.Id);

        Assert.Equal(new SyncResult(2, false, null), result);
        Assert.Contains(("Docker", LinkStatus.Suggested), await Links(t, 2));
        Assert.DoesNotContain(await Links(t, 1), l => l.Name == "Docker"); // languages still gave C#
        Assert.Null((await t.Db.GithubRepos.SingleAsync(r => r.GithubRepoId == 1)).ManifestsScannedPushedAt);

        NextSyncWindow(clock);
        src.ManifestsFailFor.Clear();
        await svc.SyncAsync(user.Id);
        Assert.Contains(("Docker", LinkStatus.Suggested), await Links(t, 1));
    }

    [Fact]
    public async Task Rate_limit_on_manifests_stops_the_rest_and_says_so()
    {
        var (svc, t, src, _, user) = Setup();
        using var _ = t;
        src.ManifestsRateLimitedAfter = 1;
        src.Repos = [FakeSource.Repo(1, "a", files: ApiFiles), FakeSource.Repo(2, "b", files: ApiFiles), FakeSource.Repo(3, "c", files: ApiFiles)];

        var result = await svc.SyncAsync(user.Id);

        Assert.Equal(new SyncResult(3, true, src.ResetsAt), result);
        Assert.Equal(["a"], src.ManifestCalls);
        Assert.Equal(1, await t.Db.GithubRepos.CountAsync(r => r.ManifestsScannedPushedAt != null));
    }

    [Fact]
    public async Task Low_quota_skips_the_manifests_call()
    {
        var (svc, t, src, _, user) = Setup();
        using var _ = t;
        // The list call leaves exactly the floor (languages still runs), languages takes it under (no manifests).
        src.Remaining = GitHubSyncService.MinRemaining + 1;
        src.Repos = [FakeSource.Repo(1, "a", files: ApiFiles)];

        var result = await svc.SyncAsync(user.Id);

        Assert.Single(src.LanguageCalls);
        Assert.Empty(src.ManifestCalls);
        Assert.True(result.RateLimited);
        Assert.Null((await t.Db.GithubRepos.SingleAsync()).ManifestsScannedPushedAt);
    }

    [Fact]
    public async Task Malformed_manifest_does_not_fail_the_sync()
    {
        var (svc, t, src, _, user) = Setup();
        using var _ = t;
        src.Repos =
        [
            FakeSource.Repo(1, "broken", files: new() { ["package.json"] = "{ not json", ["pom.xml"] = "<project" }),
            FakeSource.Repo(2, "api", files: ApiFiles),
        ];

        var result = await svc.SyncAsync(user.Id);

        Assert.Equal(new SyncResult(2, false, null), result);
        Assert.Equal(["C#"], (await Links(t, 1)).Select(l => l.Name)); // languages only
        Assert.NotNull((await t.Db.GithubRepos.SingleAsync(r => r.GithubRepoId == 1)).ManifestsScannedPushedAt);
        Assert.Contains(("ASP.NET Core", LinkStatus.Suggested), await Links(t, 2));
    }

    [Fact]
    public async Task E2e_stub_repos_suggest_their_frameworks()
    {
        using var t = new TestDb();
        t.SeedSkills();
        var user = t.AddUser();
        var svc = new GitHubSyncService(t.Db, new PassthroughProtector(), new DevSheet.Api.TestingSupport.StubRepoSource(),
            new FakeClock(new DateTimeOffset(2026, 11, 16, 9, 0, 0, TimeSpan.Zero)));

        await svc.SyncAsync(user.Id);

        Assert.Equal(["ASP.NET Core", "C#", "Docker", "GitHub Actions", "PostgreSQL"], (await Links(t, 910_001)).Select(l => l.Name));
        Assert.Contains("React", (await Links(t, 910_002)).Select(l => l.Name));
    }

    [Fact]
    public async Task Rejected_link_stays_Rejected_when_a_manifest_finds_it_again()
    {
        var (svc, t, src, clock, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "api", files: ApiFiles)];
        await svc.SyncAsync(user.Id);
        var docker = await t.Db.ProjectSkills.SingleAsync(l => l.SkillId == t.SkillId("Docker"));
        docker.Status = LinkStatus.Rejected;
        await t.Db.SaveChangesAsync();

        NextSyncWindow(clock);
        src.Repos = [FakeSource.Repo(1, "api", files: ApiFiles, pushedAt: FakeSource.Pushed.AddDays(1))];
        await svc.SyncAsync(user.Id);

        Assert.Contains(("Docker", LinkStatus.Rejected), await Links(t, 1));
        Assert.Equal(2, src.ManifestCalls.Count);
    }
}
