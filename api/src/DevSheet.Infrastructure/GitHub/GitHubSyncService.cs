using System.Text.Json;
using DevSheet.Application.Abstractions;
using DevSheet.Application.Skills;
using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DevSheet.Infrastructure.GitHub;

public class GitHubSyncService(
    AppDbContext db, ITokenProtector tokens, IGitHubRepoSource source, TimeProvider clock,
    ILogger<GitHubSyncService>? log = null) : IGitHubSyncService
{
    private readonly ILogger _log = log ?? NullLogger<GitHubSyncService>.Instance;

    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(15);
    private const int MaxRepos = 30; // demo cap: one languages call per repo
    /// <summary>Stop the languages calls when GitHub's quota left drops under this: leave room for the user's other syncs.</summary>
    public const int MinRemaining = 100;

    public async Task<SyncResult> SyncAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await db.Users.Include(u => u.Repos).Include(u => u.GithubConnection).FirstAsync(u => u.Id == userId, ct);
        var github = user.GithubConnection;
        if (github is null) return new SyncResult(0);
        var now = clock.GetUtcNow().UtcDateTime;
        if (github.LastSyncedAt is { } last && now - last < MinInterval) return new SyncResult(0);
        // Set before any GitHub call: a sync stopped by the rate limit still waits MinInterval before the next.
        github.LastSyncedAt = now;

        var token = tokens.Unprotect(github.EncryptedToken);
        RemoteRepoList remote;
        try
        {
            remote = await source.GetPublicReposAsync(github.Login, token, MaxRepos, ct);
        }
        catch (GitHubRateLimitException e)
        {
            // No list, so nothing is known about the repos: change nothing (and flag nothing as gone).
            await db.SaveChangesAsync(ct);
            return new SyncResult(0, RateLimited: true, e.ResetsAt);
        }
        var rate = remote.Rate;
        var rateLimited = false;
        DateTime? resetsAt = null;

        var aliasToSkillId = await db.SkillAliases.ToDictionaryAsync(a => a.Alias, a => a.SkillId, ct);
        var projectsByRepo = (await db.Projects.Include(p => p.Skills)
                .Where(p => p.UserId == user.Id && p.GithubRepoId != null).ToListAsync(ct))
            .ToDictionary(p => p.GithubRepoId!.Value);

        var seen = new HashSet<long>();
        var added = 0;
        foreach (var r in remote.Repos)
        {
            seen.Add(r.Id);
            var repo = user.Repos.FirstOrDefault(x => x.GithubRepoId == r.Id);
            if (repo is null)
            {
                repo = new GithubRepo { UserId = user.Id, GithubRepoId = r.Id };
                db.GithubRepos.Add(repo);
                // New repos arrive Pending: never public until the user approves.
                var created = new Project { UserId = user.Id, GithubRepoId = repo.Id, Status = ProjectStatus.Pending };
                db.Projects.Add(created);
                projectsByRepo[repo.Id] = created;
                added++;
            }
            // Only the synced layer is written here; Project (user layer) is never touched on re-sync.
            repo.Name = r.Name;
            repo.Description = r.Description;
            repo.HtmlUrl = r.HtmlUrl;
            repo.Stars = r.Stars;
            repo.IsFork = r.IsFork;
            repo.PushedAt = r.PushedAt;
            repo.SourceMissing = false;

            // Quota low: this repo keeps its old languages (a new one stays empty, with no ETag) until a later sync.
            if (!rateLimited && rate is { } known && known.Remaining < MinRemaining)
                (rateLimited, resetsAt) = (true, known.ResetsAt);
            if (rateLimited) continue;

            RemoteLanguages answer;
            try
            {
                answer = await source.GetLanguagesAsync(token, r, repo.ETag, ct);
            }
            catch (GitHubRateLimitException e)
            {
                (rateLimited, resetsAt) = (true, e.ResetsAt);
                continue;
            }
            rate = answer.Rate ?? rate;
            var languages = StoreLanguages(repo, answer);

            // Suggest skills. Forks are skipped: their languages and manifests are not the user's work.
            if (r.IsFork || !projectsByRepo.TryGetValue(repo.Id, out var project)) continue;
            SuggestSkills(project, SkillDetector.Detect(languages, aliasToSkillId));

            // Manifests: read once per push. Same quota floor as the languages call.
            if (repo.ManifestsScannedPushedAt == repo.PushedAt) continue;
            if (rate is { } left && left.Remaining < MinRemaining)
            {
                (rateLimited, resetsAt) = (true, left.ResetsAt);
                continue;
            }
            RemoteManifests manifests;
            try
            {
                manifests = await source.GetManifestsAsync(token, r, ct);
            }
            catch (GitHubRateLimitException e)
            {
                (rateLimited, resetsAt) = (true, e.ResetsAt);
                continue;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // One repo's bad answer must not fail the sync. No mark, so a later sync tries again.
                _log.LogWarning(e, "Manifest scan failed for repo {RepoId}", r.Id);
                continue;
            }
            rate = manifests.Rate ?? rate;
            SuggestSkills(project, ManifestDetector.Detect(ManifestNames(manifests), aliasToSkillId));
            repo.ManifestsScannedPushedAt = repo.PushedAt;
        }

        // Repos that vanished keep their Project; just flag the source.
        foreach (var gone in user.Repos.Where(x => !seen.Contains(x.GithubRepoId)))
            gone.SourceMissing = true;

        await db.SaveChangesAsync(ct);
        return new SyncResult(added, rateLimited, resetsAt);
    }

    /// <summary>
    /// Applies a languages answer. On 304 the stored languages stand (and the call cost no quota); otherwise
    /// the new languages and ETag are stored. Returns the current languages.
    /// </summary>
    private static IReadOnlyDictionary<string, long> StoreLanguages(GithubRepo repo, RemoteLanguages answer)
    {
        if (answer.IsNotModified)
            return JsonSerializer.Deserialize<Dictionary<string, long>>(repo.LanguagesJson) ?? new();
        repo.LanguagesJson = JsonSerializer.Serialize(answer.Languages);
        repo.ETag = answer.ETag;
        return answer.Languages;
    }

    /// <summary>Names from file presence (Dockerfile, workflows) plus names each manifest declares.</summary>
    private static IEnumerable<string> ManifestNames(RemoteManifests manifests) =>
        ManifestFiles.NamesFromPaths(manifests.Paths)
            .Concat(manifests.Files.SelectMany(f => ManifestParser.Names(f.Path, f.Content)));

    /// <summary>
    /// Idempotent by (project, skill): an existing link of any status (Suggested / Confirmed / Rejected)
    /// is left untouched, so re-sync never resets the user's decisions and never removes a link.
    /// </summary>
    private static void SuggestSkills(Project project, IEnumerable<Guid> skillIds)
    {
        foreach (var skillId in skillIds)
        {
            if (project.Skills.Any(ps => ps.SkillId == skillId)) continue;
            project.Skills.Add(new ProjectSkill { ProjectId = project.Id, SkillId = skillId, Status = LinkStatus.Suggested });
        }
    }
}
