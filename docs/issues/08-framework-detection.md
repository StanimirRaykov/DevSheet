title: Detect frameworks and tools from manifest files
labels: feature
milestone: M2 Later
---
**Branch:** `08-framework-detection`  |  **Depends on:** 01

## Context
Languages are not skills. Manifests reveal frameworks (React, Next.js, ASP.NET Core, Express, Django) and tools (Docker, GitHub Actions).

## Scope
Parse via the GitHub contents API (root + one level deep, capped): `package.json` (dependencies/devDependencies), `*.csproj` (PackageReference / TargetFramework / SDK), `requirements.txt` / `pyproject.toml`, `pom.xml` / `build.gradle`, `Dockerfile`, `docker-compose.yml`, `.github/workflows/*`.
Map dependency names to canonical skills through the alias table. Produce `Suggested` links only.

## Design notes
- Extend `IGitHubRepoSource` with a method returning manifest file contents so the logic stays testable without network calls.
- Cost control: one extra request per manifest per repo; respect ETags (issue 10) and the existing sync cap.

## Tests
Fixture manifests per ecosystem; dependency-to-skill mapping; unknown packages ignored; malformed manifest does not fail the whole sync.

## As built
- Pure logic in `api/src/DevSheet.Application/Skills/`:
  - `ManifestFiles.ToFetch(paths)` picks the files to read: root plus one folder down, at most 10, root first.
    `NamesFromPaths(paths)` gives "docker" for a Dockerfile or compose file and "github actions" for
    `.github/workflows/*.yml`: their presence is enough, so they are never downloaded.
  - `ManifestParser.Names(path, content)` reads `package.json` (dependencies and devDependencies), `*.csproj`
    (`Sdk`, `PackageReference`), `requirements.txt`, `pyproject.toml` (project and Poetry), `pom.xml` and Gradle files.
    Families fold into one name (`Microsoft.AspNetCore.*` is "aspnetcore", `org.springframework.boot` is "spring boot").
    A malformed or oversized (> 512 KB) file gives no names and never throws. XML with a DTD is refused.
  - `ManifestDetector.Detect(names, aliases)` maps names to skill ids through the alias table; unknown names are ignored.
- Catalog: new skills FastAPI, NestJS and Svelte; new aliases for package names (`pg`, `npgsql`, `psycopg*`,
  `mongoose`, `pymongo`, `ioredis`, `next`, `@angular/core`, `@nestjs/core`, `@sveltejs/kit`).
- Seam: `IGitHubRepoSource.GetManifestsAsync(token, repo)` answers `RemoteManifests`: every file path in the repo,
  the content of the picked files, and the quota left. `RemoteRepo` gained `DefaultBranch`.
- `OctokitRepoSource`: one `git/trees/{default branch}?recursive=1` call (counts against the quota), then the picked
  files from `raw.githubusercontent.com` in parallel (these do not). Files over 512 KB are skipped from the tree's sizes.
  A file that cannot be read is left out; an empty repo (409) or a repo with no default branch gives nothing.
- `GitHubSyncService`: after the languages call, a non-fork repo is scanned when `PushedAt` differs from the new
  `GithubRepos.ManifestsScannedPushedAt`, which is then set to `PushedAt`. Same quota floor (`MinRemaining`, 100) and
  same stop on `GitHubRateLimitException`. Any other error on one repo is logged and skipped, with no mark, so a later
  sync tries it again. Found skills are added as `Suggested` only; existing links keep their state.
- Migration `ManifestsScannedPushedAt` adds the column (`docs/schema.sql`, `docs/DATABASE.md`).
- Tests: `ManifestDetectionTests` (fixtures in `tests/DevSheet.Tests/Fixtures/Manifests/`), `ManifestSyncTests`,
  `OctokitRepoSourceManifestsTests` (fake HTTP handler). The e2e stub repos have manifests, and the journey checks
  that ASP.NET Core is suggested for `ledger-api`.
- Differences from the plan above:
  - Git tree plus raw files instead of the contents API: one counted call per repo, not one per folder and file.
  - No ETags for manifests: a repo is not scanned at all until it gets a new push, which saves more than a 304 would.
  - `TargetFramework` is not read: it names a runtime (`net8.0`), not a skill, and C# already comes from languages.
