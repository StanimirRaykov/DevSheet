using DevSheet.Application.Abstractions;
using DevSheet.Application.Skills;
using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DevSheet.Tests;

/// <summary>Real relational behaviour (SQLite in-memory) without needing Postgres in CI.</summary>
public sealed class TestDb : IDisposable
{
    private readonly SqliteConnection _conn = new("DataSource=:memory:");
    public AppDbContext Db { get; }

    public TestDb()
    {
        _conn.Open();
        Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        Db.Database.EnsureCreated();
    }

    public User AddUser(string login = "alice", bool published = false)
    {
        var u = new User { DisplayName = login, Slug = login, IsPublished = published };
        u.GithubConnection = new GithubConnection
        {
            UserId = u.Id, GithubId = Random.Shared.NextInt64(1, long.MaxValue), Login = login, EncryptedToken = "enc"
        };
        Db.Users.Add(u);
        Db.SaveChanges();
        return u;
    }

    /// <summary>Seeds the canonical skills and aliases (same seeder the app runs at startup).</summary>
    public void SeedSkills() => DevSheet.Infrastructure.Persistence.SkillSeeder.SeedAsync(Db).GetAwaiter().GetResult();

    public Project AddProjectFor(User u, string name, ProjectStatus status = ProjectStatus.Visible)
    {
        var repo = new GithubRepo { UserId = u.Id, GithubRepoId = Random.Shared.NextInt64(), Name = name, HtmlUrl = "https://x/" + name };
        var project = new Project { UserId = u.Id, GithubRepoId = repo.Id, Status = status };
        Db.GithubRepos.Add(repo);
        Db.Projects.Add(project);
        Db.SaveChanges();
        return project;
    }

    public void Link(Project p, string skillName, LinkStatus status)
    {
        Db.ProjectSkills.Add(new ProjectSkill { ProjectId = p.Id, SkillId = SkillId(skillName), Status = status });
        Db.SaveChanges();
    }

    public Guid SkillId(string name) => Db.Skills.Single(s => s.Name == name).Id;

    public void Dispose() { Db.Dispose(); _conn.Dispose(); }
}

public class FakeClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>A repo as the fake GitHub holds it: the list data, its languages and its files (path -> content).</summary>
public record FakeRepo(RemoteRepo Meta, IReadOnlyDictionary<string, long> Languages)
{
    public IReadOnlyDictionary<string, string> Files { get; init; } = new Dictionary<string, string>();
}

/// <summary>A languages request the fake received: which repo, the ETag sent, and whether it answered 304.</summary>
public record LanguagesCall(string Name, string? SentETag, bool NotModified);

/// <summary>
/// Fake GitHub. Like the real one, the languages ETag follows the content: same languages, same ETag,
/// and a request whose If-None-Match matches gets 304 (no body).
/// </summary>
public class FakeSource : IGitHubRepoSource
{
    public List<FakeRepo> Repos { get; set; } = new();
    public int Calls { get; private set; }
    public List<LanguagesCall> LanguageCalls { get; } = new();

    /// <summary>Quota left. Null: no rate-limit headers. Each list call and each 200 costs one; a 304 costs nothing.</summary>
    public int? Remaining { get; set; }
    public DateTime ResetsAt { get; set; } = new(2026, 11, 16, 10, 0, 0, DateTimeKind.Utc);
    /// <summary>The list call answers "rate limit exceeded".</summary>
    public bool ListRateLimited { get; set; }
    /// <summary>Languages calls after this many answer "rate limit exceeded".</summary>
    public int? LanguagesRateLimitedAfter { get; set; }
    /// <summary>Repos (by name) whose manifests call fails with a plain error.</summary>
    public HashSet<string> ManifestsFailFor { get; } = new();
    /// <summary>Manifests calls after this many answer "rate limit exceeded".</summary>
    public int? ManifestsRateLimitedAfter { get; set; }
    /// <summary>Repo names the manifests call was made for, in order.</summary>
    public List<string> ManifestCalls { get; } = new();

    private GitHubRateLimit? Rate => Remaining is { } r ? new GitHubRateLimit(r, ResetsAt) : null;

    public Task<RemoteRepoList> GetPublicReposAsync(string login, string token, int max, CancellationToken ct = default)
    {
        Calls++;
        if (ListRateLimited) throw new GitHubRateLimitException(ResetsAt);
        Remaining--;
        return Task.FromResult(new RemoteRepoList(Repos.Select(r => r.Meta).ToList(), Rate));
    }

    public Task<RemoteLanguages> GetLanguagesAsync(string token, RemoteRepo repo, string? etag, CancellationToken ct = default)
    {
        if (LanguageCalls.Count >= LanguagesRateLimitedAfter) throw new GitHubRateLimitException(ResetsAt);
        var held = Repos.Single(r => r.Meta.Id == repo.Id);
        var current = ETagOf(held.Languages);
        var notModified = etag == current;
        LanguageCalls.Add(new LanguagesCall(repo.Name, etag, notModified));
        if (!notModified) Remaining--;
        return Task.FromResult(notModified ? RemoteLanguages.NotModified(Rate) : RemoteLanguages.Changed(held.Languages, current, Rate));
    }

    /// <summary>Every path, plus the content of the files <see cref="ManifestFiles.ToFetch"/> picks. Costs one call.</summary>
    public Task<RemoteManifests> GetManifestsAsync(string token, RemoteRepo repo, CancellationToken ct = default)
    {
        if (ManifestCalls.Count >= ManifestsRateLimitedAfter) throw new GitHubRateLimitException(ResetsAt);
        ManifestCalls.Add(repo.Name);
        if (ManifestsFailFor.Contains(repo.Name)) throw new HttpRequestException("boom");
        Remaining--;
        var files = Repos.Single(r => r.Meta.Id == repo.Id).Files;
        var fetched = ManifestFiles.ToFetch(files.Keys).Select(p => new ManifestFile(p, files[p])).ToList();
        return Task.FromResult(new RemoteManifests(files.Keys.ToList(), fetched, Rate));
    }

    public static string ETagOf(IReadOnlyDictionary<string, long> languages) =>
        "W/\"" + string.Join(",", languages.OrderBy(l => l.Key, StringComparer.Ordinal).Select(l => $"{l.Key}={l.Value}")) + "\"";

    public static FakeRepo Repo(long id, string name = "repo", int stars = 0,
        Dictionary<string, long>? languages = null, bool isFork = false,
        Dictionary<string, string>? files = null, DateTime? pushedAt = null) =>
        new(new RemoteRepo(id, "alice", name, "desc", $"https://github.com/alice/{name}", stars, isFork, pushedAt ?? Pushed),
            languages ?? new Dictionary<string, long> { ["C#"] = 1000 })
        { Files = files ?? new Dictionary<string, string>() };

    /// <summary>Default PushedAt: fixed, so a re-sync of the same repo sees "no new push".</summary>
    public static readonly DateTime Pushed = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);
}

public class PassthroughProtector : ITokenProtector
{
    public string Protect(string plain) => plain;
    public string Unprotect(string protectedValue) => protectedValue;
}
