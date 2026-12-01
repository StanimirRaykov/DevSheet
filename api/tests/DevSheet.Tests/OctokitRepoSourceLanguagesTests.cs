using System.Net;
using System.Text;
using DevSheet.Application.Abstractions;
using DevSheet.Infrastructure.GitHub;

namespace DevSheet.Tests;

/// <summary>The real languages call, against a fake GitHub: conditional request, ETag and rate-limit headers.</summary>
public class OctokitRepoSourceLanguagesTests
{
    private static readonly RemoteRepo Repo = new(1, "vera-testova", "trail-map", null, "https://github.com/vera-testova/trail-map", 0, false, null);
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private const long ResetUnix = 1_796_119_200; // 2026-12-01 10:00 UTC

    private sealed class FakeGitHub(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            return Task.FromResult(respond());
        }
    }

    private static (OctokitRepoSource source, FakeGitHub github) With(Func<HttpResponseMessage> respond)
    {
        var github = new FakeGitHub(respond);
        return (new OctokitRepoSource(new HttpClient(github), new FakeClock(Now)), github);
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string? json = null, string? etag = null,
        int? remaining = null, int? retryAfterSeconds = null)
    {
        var r = new HttpResponseMessage(status);
        if (json is not null) r.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (etag is not null) r.Headers.TryAddWithoutValidation("ETag", etag);
        if (remaining is { } left)
        {
            r.Headers.Add("X-RateLimit-Remaining", left.ToString());
            r.Headers.Add("X-RateLimit-Reset", ResetUnix.ToString());
        }
        if (retryAfterSeconds is { } s) r.Headers.Add("Retry-After", s.ToString());
        return r;
    }

    private static DateTime ResetsAt => DateTimeOffset.FromUnixTimeSeconds(ResetUnix).UtcDateTime;

    [Fact]
    public async Task Asks_for_the_repo_languages_with_the_token_and_no_ETag_the_first_time()
    {
        var (source, github) = With(() => Response(HttpStatusCode.OK, """{"TypeScript":50000,"CSS":6000}""", "W/\"abc\"", 4999));

        var answer = await source.GetLanguagesAsync("tok-123", Repo, etag: null);

        var request = github.Last!;
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.github.com/repos/vera-testova/trail-map/languages", request.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer tok-123", request.Headers.Authorization!.ToString());
        Assert.Contains("DevSheet", request.Headers.UserAgent.ToString());
        Assert.False(request.Headers.Contains("If-None-Match"));
        Assert.False(answer.IsNotModified);
        Assert.Equal(new Dictionary<string, long> { ["TypeScript"] = 50000, ["CSS"] = 6000 }, answer.Languages);
        Assert.Equal("W/\"abc\"", answer.ETag);
        Assert.Equal(new GitHubRateLimit(4999, ResetsAt), answer.Rate);
    }

    [Fact]
    public async Task Sends_the_stored_ETag_unchanged_and_reads_304_as_not_modified()
    {
        var (source, github) = With(() => Response(HttpStatusCode.NotModified, etag: "W/\"abc\"", remaining: 4999));

        var answer = await source.GetLanguagesAsync("tok-123", Repo, etag: "W/\"abc\"");

        Assert.Equal("W/\"abc\"", string.Join(",", github.Last!.Headers.GetValues("If-None-Match")));
        Assert.True(answer.IsNotModified);
        Assert.Equal(new GitHubRateLimit(4999, ResetsAt), answer.Rate);
    }

    [Fact]
    public async Task No_rate_limit_headers_means_no_rate()
    {
        var (source, _) = With(() => Response(HttpStatusCode.OK, "{}", "\"e\""));

        var answer = await source.GetLanguagesAsync("tok-123", Repo, etag: null);

        Assert.Null(answer.Rate);
        Assert.Empty(answer.Languages);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Used_up_quota_throws_with_the_reset_time(HttpStatusCode status)
    {
        var (source, _) = With(() => Response(status, """{"message":"API rate limit exceeded"}""", remaining: 0));

        var e = await Assert.ThrowsAsync<GitHubRateLimitException>(() => source.GetLanguagesAsync("tok-123", Repo, null));

        Assert.Equal(ResetsAt, e.ResetsAt);
    }

    [Fact]
    public async Task Secondary_limit_throws_with_retry_after_from_now()
    {
        var (source, _) = With(() => Response(HttpStatusCode.Forbidden, """{"message":"secondary rate limit"}""", retryAfterSeconds: 60));

        var e = await Assert.ThrowsAsync<GitHubRateLimitException>(() => source.GetLanguagesAsync("tok-123", Repo, null));

        Assert.Equal(Now.UtcDateTime.AddSeconds(60), e.ResetsAt);
    }

    [Fact]
    public async Task Forbidden_for_another_reason_is_not_a_rate_limit()
    {
        var (source, _) = With(() => Response(HttpStatusCode.Forbidden, """{"message":"Resource not accessible"}""", remaining: 4000));

        await Assert.ThrowsAsync<HttpRequestException>(() => source.GetLanguagesAsync("tok-123", Repo, null));
    }

    [Fact]
    public async Task Server_error_throws()
    {
        var (source, _) = With(() => Response(HttpStatusCode.BadGateway));

        await Assert.ThrowsAsync<HttpRequestException>(() => source.GetLanguagesAsync("tok-123", Repo, null));
    }
}
