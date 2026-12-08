using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DevSheet.Application.Abstractions;
using Octokit;

namespace DevSheet.Infrastructure.GitHub;

/// <summary>
/// The real GitHub. The repo list goes through Octokit (it pages for us). The languages call goes over plain
/// HTTP, because Octokit cannot send If-None-Match: with it, an unchanged repo answers 304, which costs no quota.
/// </summary>
public class OctokitRepoSource(HttpClient http, TimeProvider clock) : IGitHubRepoSource
{
    private const string UserAgent = "DevSheet";
    private static readonly Uri Api = new("https://api.github.com/");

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
                r.Id, r.Owner.Login, r.Name, r.Description, r.HtmlUrl, r.StargazersCount, r.Fork, r.PushedAt?.UtcDateTime))
            .ToList();
        var rate = client.GetLastApiInfo()?.RateLimit is { } l ? new GitHubRateLimit(l.Remaining, l.Reset.UtcDateTime) : null;
        return new RemoteRepoList(list, rate);
    }

    /// <summary>Not wired yet: the next step reads the git tree and the raw files. Sync skips the repo and retries later.</summary>
    public Task<RemoteManifests> GetManifestsAsync(string token, RemoteRepo repo, CancellationToken ct = default) =>
        throw new NotSupportedException("Manifest scan is not wired to GitHub yet.");

    public async Task<RemoteLanguages> GetLanguagesAsync(string token, RemoteRepo repo, string? etag, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(Api, $"repos/{Uri.EscapeDataString(repo.Owner)}/{Uri.EscapeDataString(repo.Name)}/languages"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue(UserAgent, "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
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
