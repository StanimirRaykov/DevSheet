using DevSheet.Application.Abstractions;
using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.GitHub;
using Microsoft.EntityFrameworkCore;

namespace DevSheet.Tests;

/// <summary>Sync watches GitHub's quota: it stops the languages calls when little is left, and keeps what it has.</summary>
public class GitHubRateLimitSyncTests
{
    private const int Floor = GitHubSyncService.MinRemaining;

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

    [Fact]
    public async Task Plenty_of_quota_is_a_normal_sync()
    {
        var (svc, t, src, _, user) = Setup();
        using var _ = t;
        src.Remaining = 5000;
        src.Repos = [FakeSource.Repo(1, "a"), FakeSource.Repo(2, "b")];

        var result = await svc.SyncAsync(user.Id);

        Assert.Equal(new SyncResult(2, false, null), result);
        Assert.Equal(2, src.LanguageCalls.Count);
    }

    [Fact]
    public async Task Low_quota_after_the_list_skips_every_languages_call_but_keeps_the_list_data()
    {
        var (svc, t, src, clock, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "a", stars: 1)];
        await svc.SyncAsync(user.Id); // full sync, no quota info

        NextSyncWindow(clock);
        src.Remaining = Floor; // the list call takes it under the floor
        src.Repos = [FakeSource.Repo(1, "a", stars: 5, languages: new() { ["Python"] = 1 }), FakeSource.Repo(2, "new")];
        var result = await svc.SyncAsync(user.Id);

        Assert.Equal(new SyncResult(1, true, src.ResetsAt), result);
        Assert.Single(src.LanguageCalls); // only the first sync's
        t.Db.ChangeTracker.Clear();
        var a = await t.Db.GithubRepos.SingleAsync(r => r.GithubRepoId == 1);
        Assert.Equal(5, a.Stars);
        Assert.DoesNotContain("Python", a.LanguagesJson); // old languages kept until a later sync
        var fresh = await t.Db.GithubRepos.SingleAsync(r => r.GithubRepoId == 2);
        Assert.Equal("{}", fresh.LanguagesJson);
        Assert.Null(fresh.ETag); // so the next sync fetches it
        Assert.False(await t.Db.GithubRepos.AnyAsync(r => r.SourceMissing));
        Assert.Equal(2, await t.Db.Projects.CountAsync(p => p.Status == ProjectStatus.Pending));
    }

    [Fact]
    public async Task Quota_running_low_mid_sync_stops_the_rest()
    {
        var (svc, t, src, _, user) = Setup();
        using var _ = t;
        src.Remaining = Floor + 1; // list -> Floor, a -> Floor-1, then stop
        src.Repos = [FakeSource.Repo(1, "a"), FakeSource.Repo(2, "b"), FakeSource.Repo(3, "c")];

        var result = await svc.SyncAsync(user.Id);

        Assert.True(result.RateLimited);
        Assert.Equal(["a"], src.LanguageCalls.Select(c => c.Name));
        Assert.Equal(3, await t.Db.Projects.CountAsync());
        Assert.Equal(1, await t.Db.ProjectSkills.CountAsync()); // only "a" got its languages, so its suggestion
    }

    [Fact]
    public async Task Not_modified_answers_cost_no_quota_so_an_unchanged_resync_finishes()
    {
        var (svc, t, src, clock, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "a"), FakeSource.Repo(2, "b"), FakeSource.Repo(3, "c")];
        await svc.SyncAsync(user.Id);

        NextSyncWindow(clock);
        src.Remaining = Floor + 1; // the list call costs one; every languages call is a 304
        var result = await svc.SyncAsync(user.Id);

        Assert.False(result.RateLimited);
        Assert.Equal(6, src.LanguageCalls.Count);
        Assert.All(src.LanguageCalls.Skip(3), c => Assert.True(c.NotModified));
    }

    [Fact]
    public async Task Rate_limited_list_changes_nothing_and_reports_when_it_resets()
    {
        var (svc, t, src, clock, user) = Setup();
        using var _ = t;
        src.Repos = [FakeSource.Repo(1, "a")];
        await svc.SyncAsync(user.Id);

        NextSyncWindow(clock);
        src.ListRateLimited = true;
        var result = await svc.SyncAsync(user.Id);

        Assert.Equal(new SyncResult(0, true, src.ResetsAt), result);
        Assert.Single(src.LanguageCalls);
        Assert.False(await t.Db.GithubRepos.AnyAsync(r => r.SourceMissing)); // an empty answer is not "all repos gone"
    }

    [Fact]
    public async Task Rate_limited_languages_call_keeps_what_was_synced_so_far()
    {
        var (svc, t, src, _, user) = Setup();
        using var _ = t;
        src.LanguagesRateLimitedAfter = 1;
        src.Repos = [FakeSource.Repo(1, "a"), FakeSource.Repo(2, "b")];

        var result = await svc.SyncAsync(user.Id);

        Assert.Equal(new SyncResult(2, true, src.ResetsAt), result);
        t.Db.ChangeTracker.Clear();
        Assert.Equal(2, await t.Db.Projects.CountAsync());
        Assert.NotNull((await t.Db.GithubRepos.SingleAsync(r => r.GithubRepoId == 1)).ETag);
        Assert.Null((await t.Db.GithubRepos.SingleAsync(r => r.GithubRepoId == 2)).ETag);
    }

    [Fact]
    public async Task A_rate_limited_sync_still_starts_the_wait_before_the_next_one()
    {
        var (svc, t, src, clock, user) = Setup();
        using var _ = t;
        src.ListRateLimited = true;
        await svc.SyncAsync(user.Id);

        clock.Advance(TimeSpan.FromMinutes(5));
        await svc.SyncAsync(user.Id);

        Assert.Equal(1, src.Calls);
    }
}
