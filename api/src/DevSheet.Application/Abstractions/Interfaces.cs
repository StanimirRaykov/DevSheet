namespace DevSheet.Application.Abstractions;

public interface ITokenProtector
{
    string Protect(string plain);
    string Unprotect(string protectedValue);
}

public interface IGitHubSyncService
{
    /// <summary>Fetches public repos for the user and updates the synced layer. New repos become Pending projects.</summary>
    Task<SyncResult> SyncAsync(Guid userId, CancellationToken ct = default);
}

/// <summary>
/// What a sync did. <see cref="RateLimited"/>: GitHub's quota ran low, so some repos kept their old languages;
/// they refresh on a later sync, after <see cref="ResetsAt"/> (UTC) when GitHub said.
/// </summary>
public record SyncResult(int Added, bool RateLimited = false, DateTime? ResetsAt = null);

/// <summary>GitHub's quota for this token, from the X-RateLimit-Remaining / X-RateLimit-Reset headers.</summary>
public record GitHubRateLimit(int Remaining, DateTime ResetsAt);

/// <summary>GitHub refused a call: the rate limit is used up.</summary>
public class GitHubRateLimitException(DateTime? resetsAt) : Exception("GitHub rate limit exceeded.")
{
    public DateTime? ResetsAt { get; } = resetsAt;
}

/// <summary>
/// One repo from the GitHub repo list. Languages and manifests come from separate calls.
/// <see cref="DefaultBranch"/> is null for a repo with no commits.
/// </summary>
public record RemoteRepo(
    long Id, string Owner, string Name, string? Description, string HtmlUrl, int Stars,
    bool IsFork, DateTime? PushedAt, string? DefaultBranch = null);

/// <summary>
/// Answer to a languages request. <see cref="IsNotModified"/>: GitHub said 304 to our ETag, so the stored
/// languages are still right (and the call did not count against the rate limit). Otherwise new data and its ETag.
/// </summary>
public record RemoteLanguages(
    bool IsNotModified, IReadOnlyDictionary<string, long> Languages, string? ETag, GitHubRateLimit? Rate = null)
{
    public static RemoteLanguages NotModified(GitHubRateLimit? rate = null) => new(true, new Dictionary<string, long>(), null, rate);
    public static RemoteLanguages Changed(IReadOnlyDictionary<string, long> languages, string? etag, GitHubRateLimit? rate = null) =>
        new(false, languages, etag, rate);
}

/// <summary>The repo list, with the quota left after the call (null when GitHub sent no rate-limit headers).</summary>
public record RemoteRepoList(IReadOnlyList<RemoteRepo> Repos, GitHubRateLimit? Rate);

/// <summary>One manifest file read from a repo: its path from the repo root and its text.</summary>
public record ManifestFile(string Path, string Content);

/// <summary>
/// A repo's manifests. <see cref="Paths"/>: every file path in the repo (a Dockerfile or workflow counts by its
/// presence alone). <see cref="Files"/>: the content of the few files picked by
/// <see cref="DevSheet.Application.Skills.ManifestFiles.ToFetch"/>. <see cref="Rate"/>: the quota left after the calls.
/// </summary>
public record RemoteManifests(IReadOnlyList<string> Paths, IReadOnlyList<ManifestFile> Files, GitHubRateLimit? Rate = null);

/// <summary>
/// Seam over the GitHub API so sync logic can be tested without network calls.
/// Every call throws <see cref="GitHubRateLimitException"/> when GitHub refuses for rate limit.
/// </summary>
public interface IGitHubRepoSource
{
    Task<RemoteRepoList> GetPublicReposAsync(string login, string token, int max, CancellationToken ct = default);

    /// <summary>A repo's languages. Sends <paramref name="etag"/> as If-None-Match when there is one.</summary>
    Task<RemoteLanguages> GetLanguagesAsync(string token, RemoteRepo repo, string? etag, CancellationToken ct = default);

    /// <summary>A repo's file paths and the content of its manifests (see <see cref="RemoteManifests"/>).</summary>
    Task<RemoteManifests> GetManifestsAsync(string token, RemoteRepo repo, CancellationToken ct = default);
}

/// <summary>An email to one person. <see cref="Text"/> is always sent; <see cref="Html"/> is the same content, formatted.</summary>
public record EmailMessage(string To, string Subject, string Text, string Html);

/// <summary>
/// Sends account emails (confirm address, reset password). SMTP in every environment: Mailpit in development,
/// a real provider once there is a domain. Tests replace it with a recorder.
/// </summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}
