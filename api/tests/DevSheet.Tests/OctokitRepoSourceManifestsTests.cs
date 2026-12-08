using System.Collections.Concurrent;
using System.Net;
using System.Text;
using DevSheet.Application.Abstractions;
using DevSheet.Application.Skills;
using DevSheet.Infrastructure.GitHub;

namespace DevSheet.Tests;

/// <summary>The real manifests call, against a fake GitHub: one tree call, then the picked files as raw text.</summary>
public class OctokitRepoSourceManifestsTests
{
    private static readonly RemoteRepo Repo = new(1, "vera-testova", "ledger-api", null,
        "https://github.com/vera-testova/ledger-api", 0, false, null, DefaultBranch: "main");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private const long ResetUnix = 1_796_119_200; // 2026-12-01 10:00 UTC
    private const string TreeUrl = "https://api.github.com/repos/vera-testova/ledger-api/git/trees/main?recursive=1";
    private const string RawBase = "https://raw.githubusercontent.com/vera-testova/ledger-api/main/";

    /// <summary>Answers by URL; anything not in the map is a 404. Records every request.</summary>
    private sealed class FakeGitHub(Dictionary<string, Func<HttpResponseMessage>> routes) : HttpMessageHandler
    {
        public ConcurrentQueue<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Enqueue(request);
            return Task.FromResult(routes.TryGetValue(request.RequestUri!.AbsoluteUri, out var respond)
                ? respond()
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static (OctokitRepoSource source, FakeGitHub github) With(Dictionary<string, Func<HttpResponseMessage>> routes)
    {
        var github = new FakeGitHub(routes);
        return (new OctokitRepoSource(new HttpClient(github), new FakeClock(Now)), github);
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string? body = null, int? remaining = null)
    {
        var r = new HttpResponseMessage(status);
        if (body is not null) r.Content = new StringContent(body, Encoding.UTF8);
        if (remaining is { } left)
        {
            r.Headers.Add("X-RateLimit-Remaining", left.ToString());
            r.Headers.Add("X-RateLimit-Reset", ResetUnix.ToString());
        }
        return r;
    }

    private static string Tree(params (string Path, string Type, long Size)[] entries) =>
        "{\"sha\":\"t1\",\"truncated\":false,\"tree\":[" + string.Join(",", entries.Select(e =>
            $"{{\"path\":\"{e.Path}\",\"type\":\"{e.Type}\",\"size\":{e.Size}}}")) + "]}";

    private static DateTime ResetsAt => DateTimeOffset.FromUnixTimeSeconds(ResetUnix).UtcDateTime;

    [Fact]
    public async Task Reads_the_tree_of_the_default_branch_then_the_picked_files()
    {
        var (source, github) = With(new()
        {
            [TreeUrl] = () => Response(HttpStatusCode.OK, Tree(
                ("Dockerfile", "blob", 40), ("src", "tree", 0), ("src/Api.csproj", "blob", 300),
                ("src/Program.cs", "blob", 900), ("README.md", "blob", 10)), remaining: 4998),
            [RawBase + "src/Api.csproj"] = () => Response(HttpStatusCode.OK, "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />"),
        });

        var answer = await source.GetManifestsAsync("tok-123", Repo);

        Assert.Equal(["Dockerfile", "src/Api.csproj", "src/Program.cs", "README.md"], answer.Paths); // blobs only
        var file = Assert.Single(answer.Files);
        Assert.Equal(new ManifestFile("src/Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />"), file);
        Assert.Equal(new GitHubRateLimit(4998, ResetsAt), answer.Rate);

        var requests = github.Requests.ToList();
        Assert.Equal([TreeUrl, RawBase + "src/Api.csproj"], requests.Select(r => r.RequestUri!.AbsoluteUri));
        Assert.All(requests, r =>
        {
            Assert.Equal("Bearer tok-123", r.Headers.Authorization!.ToString());
            Assert.Contains("DevSheet", r.Headers.UserAgent.ToString());
        });
    }

    [Fact]
    public async Task Fetches_at_most_MaxFiles_and_skips_files_over_MaxBytes()
    {
        var entries = Enumerable.Range(0, 15).Select(i => ($"p{i:D2}/package.json", "blob", 100L))
            .Append(("package.json", "blob", ManifestFiles.MaxBytes + 1L)).ToArray();
        var routes = new Dictionary<string, Func<HttpResponseMessage>> { [TreeUrl] = () => Response(HttpStatusCode.OK, Tree(entries)) };
        foreach (var (path, _, _) in entries) routes[RawBase + path] = () => Response(HttpStatusCode.OK, "{}");
        var (source, github) = With(routes);

        var answer = await source.GetManifestsAsync("tok-123", Repo);

        Assert.Equal(ManifestFiles.MaxFiles, answer.Files.Count);
        Assert.DoesNotContain(answer.Files, f => f.Path == "package.json");
        Assert.Equal(1 + ManifestFiles.MaxFiles, github.Requests.Count);
        Assert.Contains("package.json", answer.Paths); // still a path, just not read
    }

    [Fact]
    public async Task Path_segments_are_escaped_in_the_raw_url()
    {
        var (source, github) = With(new()
        {
            [TreeUrl] = () => Response(HttpStatusCode.OK, Tree(("my app/package.json", "blob", 10))),
            [RawBase + "my%20app/package.json"] = () => Response(HttpStatusCode.OK, "{}"),
        });

        var answer = await source.GetManifestsAsync("tok-123", Repo);

        Assert.Equal("my app/package.json", Assert.Single(answer.Files).Path);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_is_left_out()
    {
        var (source, _) = With(new()
        {
            [TreeUrl] = () => Response(HttpStatusCode.OK, Tree(("package.json", "blob", 10), ("pom.xml", "blob", 10))),
            [RawBase + "pom.xml"] = () => Response(HttpStatusCode.OK, "<project />"),
        });

        var answer = await source.GetManifestsAsync("tok-123", Repo);

        Assert.Equal("pom.xml", Assert.Single(answer.Files).Path);
    }

    [Fact]
    public async Task Repo_without_a_default_branch_makes_no_call()
    {
        var (source, github) = With(new());

        var answer = await source.GetManifestsAsync("tok-123", Repo with { DefaultBranch = null });

        Assert.Empty(github.Requests);
        Assert.Empty(answer.Paths);
        Assert.Empty(answer.Files);
    }

    [Fact]
    public async Task Empty_repo_gives_no_files()
    {
        var (source, _) = With(new() { [TreeUrl] = () => Response(HttpStatusCode.Conflict, """{"message":"Git Repository is empty."}""", 4000) });

        var answer = await source.GetManifestsAsync("tok-123", Repo);

        Assert.Empty(answer.Paths);
        Assert.Equal(new GitHubRateLimit(4000, ResetsAt), answer.Rate);
    }

    [Fact]
    public async Task Used_up_quota_on_the_tree_throws_with_the_reset_time()
    {
        var (source, _) = With(new() { [TreeUrl] = () => Response(HttpStatusCode.Forbidden, """{"message":"API rate limit exceeded"}""", 0) });

        var e = await Assert.ThrowsAsync<GitHubRateLimitException>(() => source.GetManifestsAsync("tok-123", Repo));

        Assert.Equal(ResetsAt, e.ResetsAt);
    }

    [Fact]
    public async Task Server_error_on_the_tree_throws()
    {
        var (source, _) = With(new() { [TreeUrl] = () => Response(HttpStatusCode.BadGateway) });

        await Assert.ThrowsAsync<HttpRequestException>(() => source.GetManifestsAsync("tok-123", Repo));
    }
}
