# #12 Slug Rules, Renaming and Redirects Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Old public addresses redirect to the owner's current one, and a released address is held from other users for 90 days.

**Architecture:** A new `SlugHistory` table (one row per released address, pointing at the user who released it). `AccountSettingsService` writes rows on rename and delete and refuses held addresses; `PublicController` answers an old address with 308 + `Location`; the web loader turns that into `permanentRedirect`.

**Tech Stack:** .NET 8, EF Core (SQLite in tests, PostgreSQL in the app), xUnit; Next.js 16 (`"use cache"`), vitest, Playwright.

**Spec:** `docs/superpowers/specs/2026-12-08-slug-rules-design.md`

## Global Constraints

- Cooldown: `SlugHistory.Cooldown = TimeSpan.FromDays(90)`.
- `Held` message, verbatim: `That address was in use recently. It frees up 90 days after it was released.`
- Settings toast after a move, verbatim: `Your page is now at /{slug}. Old links keep working.`
- An address a user holds now never falls back to history (unpublished owner → 404).
- Redirect only when the old owner's page is published; otherwise 404.
- Test data fictional (`example.test`, names like "Vera Testova").
- The user runs all git. Each task ends with the commit command for the user, no attribution lines.

## Review Focus

1. Expired history row for slug X, a new user takes X but is unpublished: `/api/public/x` must be 404, not a redirect to the old owner. Test in Task 1.
2. A→B→C rename chain: A goes straight to C (one hop). Test in Task 1.
3. Owner renames A→B then back to A: allowed, page served at A, B now redirects to A. Test in Task 1.
4. Sign-up must not get a held slug from `FreeSlugAsync`. Test in Task 1.
5. Mixed case in the old address (`/api/public/Old-Address`) still redirects. Test in Task 1.

---

### Task 1: API — history table, cooldown, redirects

**Files:**
- Create: `api/src/DevSheet.Domain/Entities/SlugHistory.cs`
- Modify: `api/src/DevSheet.Infrastructure/Persistence/AppDbContext.cs` (DbSet `SlugHistory`, unique index on `Slug`, `Slug` max length 30, FK `UserId` → Users `OnDelete(SetNull)`)
- Create: migration `SlugHistory` (`dotnet ef migrations add SlugHistory ...`)
- Modify: `api/src/DevSheet.Infrastructure/Accounts/AccountSettingsService.cs`
- Modify: `api/src/DevSheet.Infrastructure/Accounts/AccountService.cs` (`FreeSlugAsync`)
- Modify: `api/src/DevSheet.Api/Controllers/AccountController.cs` (`Held` → 409)
- Modify: `api/src/DevSheet.Api/Controllers/PublicController.cs`
- Modify: `docs/schema.sql` (`UPDATE_SCHEMA=1 dotnet test --filter SchemaScriptTests`), `docs/DATABASE.md`
- Test: `api/tests/DevSheet.Tests/AccountSettingsApiTests.cs`, `AccountServiceTests.cs`, new `SlugRedirectTests.cs`
- Add (already written): the spec and this plan

**Interfaces:**
- Produces: `public class SlugHistory { Guid Id; string Slug; Guid? UserId; User? User; DateTime ReleasedAt; public static readonly TimeSpan Cooldown; }`
- Produces: `SlugStatus.Held` (string `"Held"` in JSON, appended after `Taken`).
- Produces: `GET /api/public/{old}` → 308, `Location: /api/public/{current}`; `GET /api/public/{old}/cv.pdf` → 308, `Location: /api/public/{current}/cv.pdf`.

- [ ] **Step 1: Write the failing tests**

In `AccountSettingsApiTests.cs`:
- Rename `Changing_the_slug_moves_the_public_page_and_frees_the_old_address` → `Changing_the_slug_moves_the_page_and_holds_the_old_address`: old address now 308 to `/api/public/new-address`; another user's check of `old-address` is `Held` with the verbatim message and `available` false; their `PATCH` is 409.
- `The_owner_can_take_a_released_address_back`: A→B→A is 200 each time; `/api/public/a…` serves the page; old B redirects to A.
- `A_held_address_frees_up_after_90_days`: set the row's `ReleasedAt` to now − 91 days; another user's check is `Available`; their `PATCH` is 200.
- Rewrite `A_deleted_account_can_sign_up_again_as_a_new_account_and_its_slug_is_free` → `A_deleted_accounts_address_is_held_and_does_not_redirect`: check is `Held`; `/api/public/comes-back` is 404.

New `SlugRedirectTests.cs` (anonymous client against `/api/public/...`, `HttpClient` with `AllowAutoRedirect = false`):
- `An_old_address_redirects_permanently_to_the_current_one` (308, exact `Location`).
- `The_cv_link_at_an_old_address_redirects_too`.
- `Mixed_case_old_address_redirects` (`/api/public/Old-Address`).
- `A_chain_of_renames_redirects_in_one_hop` (A→B→C: A and B both point at C).
- `No_redirect_when_the_owner_is_unpublished` (404).
- `A_new_owner_of_an_expired_address_is_never_redirected_away` (expired row for X from user 1, user 2 takes X unpublished → 404; published → 200 with user 2's page).
- `A_renamed_GitHub_login_keeps_the_slug_and_the_page` (`ConnectGithubAsync` again with a new `Login`; `Slug` unchanged; `/api/public/{slug}` 200 with the new `githubLogin`).

In `AccountServiceTests.cs`:
- `Sign_up_skips_a_held_slug` (history row `maria-p` released now → new "Maria P" gets `maria-p-2`; with `ReleasedAt` 91 days ago → `maria-p`).

- [ ] **Step 2: Run them, expect failures**

Run: `cd api && dotnet test --filter "AccountSettingsApiTests|SlugRedirectTests|AccountServiceTests"`
Expected: compile errors (`SlugHistory`, `SlugStatus.Held` missing).

- [ ] **Step 3: Entity, DbContext, migration**

Run migration add, then `UPDATE_SCHEMA=1 dotnet test --filter SchemaScriptTests`. Add a `SlugHistory` table section to `docs/DATABASE.md` (columns, unique slug, set-null FK, the 90-day rule).

- [ ] **Step 4: Service changes in `AccountSettingsService`**

- `CheckSlugAsync`: after `Taken`, `Held` when `db.SlugHistory.Any(h => h.Slug == slug && h.UserId != userId && h.ReleasedAt > DateTime.UtcNow - SlugHistory.Cooldown)` (a null `UserId` counts as "not me").
- `ChangeSlugAsync`: before saving, upsert the row for the old slug (`UserId` = me, `ReleasedAt` = now). Update the doc comment.
- `DeleteAsync`: inside the transaction, `ExecuteUpdate` the user's rows to `UserId = null`, then upsert the current slug's row with `UserId` null, before deleting the user.
- `FreeSlugAsync`: also skip a slug with a history row inside the cooldown.
- `AccountController.ChangeSlug`: `SlugStatus.Taken or SlugStatus.Held => Conflict(check)`.

- [ ] **Step 5: Redirect in `PublicController`**

Replace `PublishedUser` with a lookup that returns either the published user, a moved-to slug, or nothing:
user with this slug exists → published ? user : nothing; else history row with a user who is published → moved-to that user's slug; else nothing. Both `Get` and `Cv` answer moved-to with `RedirectPermanentPreserveMethod("/api/public/{slug}")` (plus `/cv.pdf` for `Cv`). Update the class doc comment.

- [ ] **Step 6: Run all API tests**

Run: `cd api && dotnet test`
Expected: all pass (516 + new).

- [ ] **Step 7: Commit (user runs)**

```bash
git add -A && git commit -m "#12 Slug history: old addresses redirect, 90-day hold on released ones"
```

### Task 2: Web — redirect page, Settings copy, docs

**Files:**
- Modify: `web/src/app/[slug]/load-portfolio.ts`
- Modify: `web/src/app/[slug]/page.tsx`
- Modify: `web/src/app/(app)/settings/_components/public-page-tab.tsx` (toast copy)
- Test: `web/src/app/[slug]/page.test.ts`, `web/src/app/(app)/settings/_components/public-page-tab.test.tsx`, `web/e2e/public.spec.ts`
- Modify: `README.md` (Status line), `docs/TESTING.md`, `docs/issues/12-slug-rules.md` (As built)

**Interfaces:**
- Consumes: the 308 from Task 1.
- Produces: `loadPortfolio(slug): Promise<PublicPortfolio | { movedTo: string } | null>`; export `isMoved(x): x is { movedTo: string }`.

- [ ] **Step 1: Write the failing tests**

- `page.test.ts`: `"sends an old address to the current one for good"` — mock `loadPortfolio` to `{ movedTo: "vera-testova" }`, mock `permanentRedirect` to throw `"NEXT_REDIRECT:/vera-testova"`; `generateMetadata(params("old-vera"))` rejects with that.
- `public-page-tab.test.tsx`: after a successful move the toast description is `Your page is now at /new-one. Old links keep working.`
- `public.spec.ts`: `"an old address redirects to the new one after a rename"` — sign up Vera Testova, publish, rename via Settings, `page.goto("/<old>")` ends at `/<new>` with her name visible; `request.get` the API `cv.pdf` at the old address with `maxRedirects: 0` is 308 (when CV download is on).

- [ ] **Step 2: Run, expect failures**

Run: `cd web && npx vitest run src/app/\[slug\] src/app/\(app\)/settings`
Expected: FAIL (no `permanentRedirect` call, old toast copy).

- [ ] **Step 3: Implement**

`loadPortfolio`: `fetch(..., { redirect: "manual" })`; on 308 read the last path segment of `Location` and return `{ movedTo }`. `page.tsx`: in `generateMetadata` and `PortfolioPage`, `if (isMoved(data)) permanentRedirect("/" + data.movedTo)`. Toast copy per Global Constraints.

- [ ] **Step 4: Verify everything**

Run in `web`: `npx vitest run`, `npx tsc --noEmit -p .`, `npx eslint src e2e`, `npm run build`, `npx playwright test`; in `api`: `dotnet test`.
Expected: all green.

- [ ] **Step 5: Docs, then commit and PR (user runs)**

```bash
git add -A && git commit -m "#12 Web: old addresses redirect, Settings copy, docs"
```
```bash
git push -u origin 12-slug-rules && gh pr create --base main --title "#12 Slug rules, renaming and redirects" --body "Closes #12"
```
