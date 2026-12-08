using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DevSheet.Application.Abstractions;
using DevSheet.Application.Skills;
using Octokit;

namespace DevSheet.Infrastructure.GitHub;

/// <summary>
/// The real GitHub. The repo list goes through Octokit (it pages for us). The languages call goes over plain
/// HTTP, because Octokit cannot send If-None-Match: with it, an unchanged repo answers 304, which costs no quota.
/// The manifests call is plain HTTP too: one tree request, then raw files.
/// </summary>
public class OctokitRepoSource(HttpClient http, TimeProvider clock) : IGitHubRepoSource
{
    private const string UserAgent = "DevSheet";
    private static readonly Uri Api = new("https://api.github.com/");
    private static readonly Uri RawHost = new("https://raw.githubusercontent.com/");

    /// <summary>One client for the app's lifetime; connections are recycled so DNS changes are picked up.</summary>
    public static readonly HttpClient SharedHttp = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) });

    private static GitHubClient Client(string token) =>
        new(new Octokit.ProductHeaderValue(UserAgent)) { Credentials = new Credentials(token) };

    public async Task<RemoteRepoList> GetPublicReposAsync(string login, string token, int max, CancellationToken ct = default)
    {
        var client = Client(token);
        IReadOnlyList<Repository> repos;
        try
        {
            repos = await client.Repository.GetAllForUser(login);
        }
        catch (RateLimitExceededException e)
        {
            throw new GitHubRateLimitException(e.Reset.UtcDateTime);
        }
        catch (SecondaryRateLimitExceededException)
        {
            throw new GitHubRateLimitException(null);
        }
        var list = repos
            .Where(r => !r.Private)
            .OrderByDescending(r => r.PushedAt)
            .Take(max)
            .Select(r => new RemoteRepo(
                r.Id, r.Owner.Login, r.Name, r.Description, r.HtmlUrl, r.StargazersCount, r.Fork, r.PushedAt?.UtcDateTime,
                r.DefaultBranch))
            .ToList();
        var rate = client.GetLastApiInfo()?.RateLimit is { } l ? new GitHubRateLimit(l.Remaining, l.Reset.UtcDateTime) : null;
        return new RemoteRepoList(list, rate);
    }

    /// <summary>
    /// One tree call (counts against the quota), then the picked files from raw.githubusercontent.com in parallel
    /// (those do not). A file that cannot be read is left out; an empty repo gives no files.
    /// </summary>
    public async Task<RemoteManifests> GetManifestsAsync(string token, RemoteRepo repo, CancellationToken ct = default)
    {
        if (repo.DefaultBranch is not { } branch) return new RemoteManifests([], []);
        var owner = Uri.EscapeDataString(repo.Owner);
        var name = Uri.EscapeDataString(repo.Name);
        var refName = Uri.EscapeDataString(branch);

        using var request = Request(token, new Uri(Api, $"repos/{owner}/{name}/git/trees/{refName}?recursive=1"));
        using var response = await http.SendAsync(request, ct);
        var rate = RateOf(response);
        if (response.StatusCode == HttpStatusCode.Conflict) return new RemoteManifests([], [], rate); // no commits yet
        ThrowIfRateLimited(response, rate);
        response.EnsureSuccessStatusCode();

        var tree = await response.Content.ReadFromJsonAsync<GitTree>(ct);
        var blobs = (tree?.Tree ?? []).Where(e => e.Type == "blob" && e.Path is not null).ToList();
        var readable = blobs.Where(e => e.Size <= ManifestFiles.MaxBytes).Select(e => e.Path!);
        var picked = ManifestFiles.ToFetch(readable);

        var raw = new Uri(RawHost, $"{owner}/{name}/{refName}/");
        var files = await Task.WhenAll(picked.Select(path => RawFileAsync(token, raw, path, ct)));
        return new RemoteManifests(blobs.Select(e => e.Path!).ToList(), files.OfType<ManifestFile>().ToList(), rate);
    }

    private async Task<ManifestFile?> RawFileAsync(string token, Uri raw, string path, CancellationToken ct)
    {
        var escaped = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        using var request = Request(token, new Uri(raw, escaped));
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return null;
        return new ManifestFile(path, await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>A GET with the headers every GitHub call here sends.</summary>
    private static HttpRequestMessage Request(string token, Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue(UserAgent, "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return request;
    }

    private sealed record GitTree(List<GitTreeEntry>? Tree);
    private sealed record GitTreeEntry(string? Path, string? Type, long Size);

    public async Task<RemoteLanguages> GetLanguagesAsync(string token, RemoteRepo repo, string? etag, CancellationToken ct = default)
    {
        using var request = Request(token,
            new Uri(Api, $"repos/{Uri.EscapeDataString(repo.Owner)}/{Uri.EscapeDataString(repo.Name)}/languages"));
        // Sent as stored (weak W/"..." included), so GitHub can match it.
        if (etag is not null) request.Headers.TryAddWithoutValidation("If-None-Match", etag);

        using var response = await http.SendAsync(request, ct);
        var rate = RateOf(response);
        if (response.StatusCode == HttpStatusCode.NotModified) return RemoteLanguages.NotModified(rate);
        ThrowIfRateLimited(response, rate);
        response.EnsureSuccessStatusCode();

        var languages = await response.Content.ReadFromJsonAsync<Dictionary<string, long>>(ct) ?? new();
        var newETag = response.Headers.TryGetValues("ETag", out var values) ? values.FirstOrDefault() : null;
        return RemoteLanguages.Changed(languages, newETag, rate);
    }

    private static GitHubRateLimit? RateOf(HttpResponseMessage response) =>
        Header(response, "X-RateLimit-Remaining") is { } left && int.TryParse(left, CultureInfo.InvariantCulture, out var remaining)
        && Header(response, "X-RateLimit-Reset") is { } reset && long.TryParse(reset, CultureInfo.InvariantCulture, out var unix)
            ? new GitHubRateLimit(remaining, DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime)
            : null;

    /// <summary>
    /// GitHub's two refusals for rate limit (403 or 429): the quota is used up (remaining 0, wait for the reset),
    /// or the secondary limit (Retry-After seconds). Any other 403 is a real error.
    /// </summary>
    private void ThrowIfRateLimited(HttpResponseMessage response, GitHubRateLimit? rate)
    {
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)) return;
        if (rate is { Remaining: 0 }) throw new GitHubRateLimitException(rate.ResetsAt);
        if (response.Headers.RetryAfter?.Delta is { } wait)
            throw new GitHubRateLimitException(clock.GetUtcNow().UtcDateTime + wait);
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
}
