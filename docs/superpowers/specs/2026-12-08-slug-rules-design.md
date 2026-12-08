# #12 Slug rules, renaming and redirects — design

## Why
A public page address (`/{slug}`) gets shared on CVs, LinkedIn and job forms. Today a rename breaks every old
link at once, and anyone can grab the old address and pose as the previous owner.

## Already built (no change)
- `SlugRules`: 3-30 chars, `a-z 0-9 -`, no hyphen at either end.
- `ReservedSlugs` blocklist; unique index on `User.Slug`; friendly messages from `CheckSlugAsync`.
- Rename in Settings (`PATCH /api/me/slug`). The slug is set at sign-up and changes only there, so a renamed
  GitHub login never touches it (pinned by a new test).

## Goals
- Old addresses keep working: they redirect to the owner's current address (page and `cv.pdf`).
- Nobody else can take a released address for 90 days. The owner can take it back any time.
- A deleted account's address is blocked for 90 days, with no redirect.

## Non-goals
- No admin tools, no history UI, no limit on how often a user renames.

## Approaches
1. **History table + HTTP redirect from the API (picked).** `SlugHistory` rows; the API answers an old
   address with 308 + `Location`, the web page turns that into `permanentRedirect`. One rule, used by page
   and PDF alike.
2. History table, API returns `{ movedTo }` in a 200 body. Works for the page, but the `cv.pdf` link
   (straight to the API) would need its own handling.
3. Keep old slugs on the user row (array column). No unique index across them, so collisions need code;
   deleted accounts lose their block. Rejected.

## Decisions
- **Table `SlugHistory`:** `Id` (Guid), `Slug` (text, unique, like `User.Slug`), `UserId` (Guid?, FK Users, set null on
  delete), `ReleasedAt` (timestamptz). One row per address: a later release of the same address updates the row.
- **Rename A → B:** upsert row A (`UserId` = me, `ReleasedAt` = now). Rows are never deleted on claim.
- **Cooldown:** `SlugCooldown = 90 days`. `CheckSlugAsync` order: Current, Reserved, Invalid, Taken, then
  **new status `Held`** when a row exists for the slug with `UserId` ≠ me (or null) and `ReleasedAt` within 90
  days. Message: "That address was in use recently. It frees up 90 days after it was released."
  `PATCH /api/me/slug` answers `Held` with 409. Sign-up's `FreeSlugAsync` skips held slugs too.
- **Redirect rule (`/api/public/{slug}` and `/{slug}/cv.pdf`):** if a user has this slug → published ? page : 404
  (never falls back to history, so a new owner's unpublished page cannot leak the old owner). Else if a history
  row has a `UserId` whose user is published → **308** to `/api/public/{current}` (or `.../cv.pdf`). Else 404.
  No time limit on the redirect: it ends when someone else claims the address. Chains collapse: A→B→C sends A
  straight to C because the row points at the user, not at B.
- **Delete account:** in the same transaction, null `UserId` on the user's rows and upsert a row for the current
  slug with `UserId` null and `ReleasedAt` now.
- **Web:** `loadPortfolio` fetches with `redirect: "manual"`; a 308 yields `{ movedTo }`; the page and
  `generateMetadata` call `permanentRedirect("/" + movedTo)`. Next answers 308 rather than the 301 the issue
  names: both mean "moved for good", 308 also keeps the method. Settings already refreshes the old and new tags.
- **Settings copy:** after a move, the toast adds "Old links keep working." The `Held` message shows like other
  refusals.
- Clock: `DateTime.UtcNow`, like the entity defaults. Tests move time by writing `ReleasedAt` in the past.

## Left to the builder
Index names, the exact EF configuration, test helper shapes.
