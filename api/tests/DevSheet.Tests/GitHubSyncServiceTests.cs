using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.GitHub;
using Microsoft.EntityFrameworkCore;

namespace DevSheet.Tests;

public class GitHubSyncServiceTests
{
    private static (GitHubSyncService svc, TestDb t, FakeSource src, FakeClock clock, User user) Setup()
    {
        var t = new TestDb();
        var src = new FakeSource();
        var clock = new FakeClock(new DateTimeOffset(2026, 11, 16, 9, 0, 0, TimeSpan.Zero));
        var user = t.AddUser();
        return (new GitHubSyncService(t.Db, new PassthroughProtector(), src, clock), t, src, clock, user);
    }

    [Fact]
    public async Task New_repos_arrive_as_Pending_projects()
    {
        var (svc, t, src, _, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "a"), FakeSource.Repo(2, "b")];

        var added = (await svc.SyncAsync(user.Id)).Added;

        Assert.Equal(2, added);
        var projects = await t.Db.Projects.ToListAsync();
        Assert.Equal(2, projects.Count);
        Assert.All(projects, p => Assert.Equal(ProjectStatus.Pending, p.Status));
    }

    [Fact]
    public async Task Resync_updates_synced_data_but_never_overwrites_user_edits()
    {
        var (svc, t, src, clock, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "a", stars: 1)];
        await svc.SyncAsync(user.Id);

        var project = await t.Db.Projects.SingleAsync();
        project.TitleOverride = "My nicer title";
        project.Status = ProjectStatus.Visible;
        await t.Db.SaveChangesAsync();

        clock.Advance(GitHubSyncService.MinInterval + TimeSpan.FromMinutes(1));
        src.Repos = [FakeSource.Repo(1, "a", stars: 99)];
        var added = (await svc.SyncAsync(user.Id)).Added;

        Assert.Equal(0, added);
        var repo = await t.Db.GithubRepos.SingleAsync();
        Assert.Equal(99, repo.Stars); // synced layer refreshed
        var again = await t.Db.Projects.SingleAsync();
        Assert.Equal("My nicer title", again.TitleOverride); // user layer intact
        Assert.Equal(ProjectStatus.Visible, again.Status);
    }

    [Fact]
    public async Task Vanished_repo_is_flagged_and_its_project_kept()
    {
        var (svc, t, src, clock, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "a"), FakeSource.Repo(2, "b")];
        await svc.SyncAsync(user.Id);

        clock.Advance(GitHubSyncService.MinInterval + TimeSpan.FromMinutes(1));
        src.Repos = [FakeSource.Repo(1, "a")];
        await svc.SyncAsync(user.Id);

        Assert.Equal(2, await t.Db.Projects.CountAsync());
        var gone = await t.Db.GithubRepos.SingleAsync(r => r.GithubRepoId == 2);
        Assert.True(gone.SourceMissing);
        var kept = await t.Db.GithubRepos.SingleAsync(r => r.GithubRepoId == 1);
        Assert.False(kept.SourceMissing);
    }

    [Fact]
    public async Task First_sync_stores_the_languages_ETag_and_sends_none()
    {
        var (svc, t, src, _, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "a")];

        await svc.SyncAsync(user.Id);

        Assert.Null(Assert.Single(src.LanguageCalls).SentETag);
        var repo = await t.Db.GithubRepos.SingleAsync();
        Assert.Equal(FakeSource.ETagOf(src.Repos[0].Languages), repo.ETag);
    }

    [Fact]
    public async Task Not_modified_keeps_the_stored_languages_and_still_refreshes_repo_data()
    {
        var (svc, t, src, clock, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "a", stars: 1, languages: new() { ["C#"] = 1000, ["CSS"] = 50 })];
        await svc.SyncAsync(user.Id);
        var before = (await t.Db.GithubRepos.AsNoTracking().SingleAsync()).LanguagesJson;

        clock.Advance(GitHubSyncService.MinInterval + TimeSpan.FromMinutes(1));
        src.Repos = [FakeSource.Repo(1, "a", stars: 7, languages: new() { ["C#"] = 1000, ["CSS"] = 50 })];
        await svc.SyncAsync(user.Id);

        var second = src.LanguageCalls[1];
        Assert.Equal(FakeSource.ETagOf(src.Repos[0].Languages), second.SentETag);
        Assert.True(second.NotModified); // 304: no body, no rate-limit cost
        t.Db.ChangeTracker.Clear();
        var repo = await t.Db.GithubRepos.SingleAsync();
        Assert.Equal(before, repo.LanguagesJson);
        Assert.Equal(7, repo.Stars); // the list data is still fresh
    }

    [Fact]
    public async Task Changed_languages_get_a_new_ETag_and_new_data()
    {
        var (svc, t, src, clock, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "a", languages: new() { ["C#"] = 1000 })];
        await svc.SyncAsync(user.Id);

        clock.Advance(GitHubSyncService.MinInterval + TimeSpan.FromMinutes(1));
        src.Repos = [FakeSource.Repo(1, "a", languages: new() { ["C#"] = 1000, ["TypeScript"] = 400 })];
        await svc.SyncAsync(user.Id);

        Assert.False(src.LanguageCalls[1].NotModified);
        t.Db.ChangeTracker.Clear();
        var repo = await t.Db.GithubRepos.SingleAsync();
        Assert.Equal(FakeSource.ETagOf(src.Repos[0].Languages), repo.ETag);
        Assert.Contains("TypeScript", repo.LanguagesJson);
    }

    [Fact]
    public async Task Sync_is_throttled_within_the_minimum_interval()
    {
        var (svc, t, src, clock, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1)];
        await svc.SyncAsync(user.Id);

        clock.Advance(TimeSpan.FromMinutes(5));
        var added = (await svc.SyncAsync(user.Id)).Added;

        Assert.Equal(0, added);
        Assert.Equal(1, src.Calls); // GitHub was not called again
        Assert.Single(src.LanguageCalls);
    }
}
