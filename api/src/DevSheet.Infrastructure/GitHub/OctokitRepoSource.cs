using DevSheet.Application.Abstractions;
using Octokit;

namespace DevSheet.Infrastructure.GitHub;

public class OctokitRepoSource : IGitHubRepoSource
{
    private static GitHubClient Client(string token) =>
        new(new ProductHeaderValue("DevSheet")) { Credentials = new Credentials(token) };

    public async Task<IReadOnlyList<RemoteRepo>> GetPublicReposAsync(string login, string token, int max, CancellationToken ct = default)
    {
        var repos = await Client(token).Repository.GetAllForUser(login);
        return repos
            .Where(r => !r.Private)
            .OrderByDescending(r => r.PushedAt)
            .Take(max)
            .Select(r => new RemoteRepo(
                r.Id, r.Owner.Login, r.Name, r.Description, r.HtmlUrl, r.StargazersCount, r.Fork, r.PushedAt?.UtcDateTime))
            .ToList();
    }

    // Octokit cannot send If-None-Match, so this always fetches; it still keeps GitHub's ETag for later.
    // TODO(#10 step 3): conditional request over HttpClient.
    public async Task<RemoteLanguages> GetLanguagesAsync(string token, RemoteRepo repo, string? etag, CancellationToken ct = default)
    {
        var client = Client(token);
        var langs = await client.Repository.GetAllLanguages(repo.Owner, repo.Name);
        return RemoteLanguages.Changed(
            langs.ToDictionary(l => l.Name, l => l.NumberOfBytes), client.GetLastApiInfo()?.Etag);
    }
}
