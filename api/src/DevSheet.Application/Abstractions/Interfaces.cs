namespace DevSheet.Application.Abstractions;

public interface ITokenProtector
{
    string Protect(string plain);
    string Unprotect(string protectedValue);
}

public interface IGitHubSyncService
{
    /// <summary>Fetches public repos for the user and updates the synced layer. New repos become Pending projects.</summary>
    Task<int> SyncAsync(Guid userId, CancellationToken ct = default);
}

/// <summary>One repo from the GitHub repo list. Languages come from a separate call.</summary>
public record RemoteRepo(
    long Id, string Owner, string Name, string? Description, string HtmlUrl, int Stars,
    bool IsFork, DateTime? PushedAt);

/// <summary>
/// Answer to a languages request. <see cref="IsNotModified"/>: GitHub said 304 to our ETag, so the stored
/// languages are still right (and the call did not count against the rate limit). Otherwise new data and its ETag.
/// </summary>
public record RemoteLanguages(bool IsNotModified, IReadOnlyDictionary<string, long> Languages, string? ETag)
{
    public static readonly RemoteLanguages NotModified = new(true, new Dictionary<string, long>(), null);
    public static RemoteLanguages Changed(IReadOnlyDictionary<string, long> languages, string? etag) => new(false, languages, etag);
}

/// <summary>Seam over the GitHub API so sync logic can be tested without network calls.</summary>
public interface IGitHubRepoSource
{
    Task<IReadOnlyList<RemoteRepo>> GetPublicReposAsync(string login, string token, int max, CancellationToken ct = default);

    /// <summary>A repo's languages. Sends <paramref name="etag"/> as If-None-Match when there is one.</summary>
    Task<RemoteLanguages> GetLanguagesAsync(string token, RemoteRepo repo, string? etag, CancellationToken ct = default);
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
