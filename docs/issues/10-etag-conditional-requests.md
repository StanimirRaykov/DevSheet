title: ETag handling for GitHub requests
labels: tech-debt
milestone: M2 Later
---
**Branch:** `10-etag-conditional-requests`  |  **Depends on:** none

## Context
`GithubRepo.ETag` exists but is unused. Conditional requests (`If-None-Match`) that return 304 do not count against the GitHub rate limit (5,000/hour per user token).

## Scope
Store the ETag per repo/endpoint, send it on the next sync, skip the languages call when 304. Add rate-limit awareness: read `X-RateLimit-Remaining`; stop early and report when low.

## Tests
With the fake source: 304 leaves data unchanged and makes no languages call; changed ETag updates data; low remaining quota aborts gracefully with a clear result.

## Acceptance criteria
- [x] A repo whose languages did not change answers 304; its stored languages stay and the call costs no quota.
- [x] Changed languages are stored with their new ETag.
- [x] When the quota runs low, sync stops early, keeps what it has, and the user is told when to sync again.

## As built
- Seam: `IGitHubRepoSource` has two calls, `GetPublicReposAsync` (the repo list plus the quota left) and
  `GetLanguagesAsync(token, repo, etag)`, which answers `RemoteLanguages` (not modified, or new languages and ETag).
  Both throw `GitHubRateLimitException` (with the reset time when known) when GitHub refuses for rate limit.
- `OctokitRepoSource`: the repo list stays on Octokit (it pages). The languages call goes over plain `HttpClient`,
  because Octokit cannot send `If-None-Match`. It sends the stored ETag exactly as stored (weak `W/"..."` included) and
  reads `ETag`, `X-RateLimit-Remaining` and `X-RateLimit-Reset`. A 403 or 429 with 0 left, or with `Retry-After`
  (secondary limit), is a rate limit; any other 403 is a normal error. One shared `HttpClient` for the app.
- `GitHubSyncService`: before each languages call it checks the quota left; under `MinRemaining` (100) it stops those
  calls. Skipped repos keep their old languages (a new repo stays `{}` with no ETag, so the next sync fetches it). A
  refused list call changes nothing and flags no repo as missing. `LastSyncedAt` is set before the first GitHub call,
  so a cut-short sync still waits 15 minutes before the next.
- `POST /api/me/sync` returns `{ added, rateLimited, resetsAt }`. The web shows "GitHub's hourly limit was reached ...
  Sync again after HH:MM" (`web/src/lib/sync.ts`) on the Overview, Projects, Settings and the onboarding first sync.
- Differences from the plan above:
  - Only the languages call is conditional, not the repo list: the list is paged and costs one call per 100 repos,
    while languages cost one call per repo.
  - "Makes no languages call" became "a conditional languages call that answers 304": GitHub needs the request to
    answer 304, and a 304 with a token costs no quota.
- No migration: the `GithubRepos.ETag` column already existed.
