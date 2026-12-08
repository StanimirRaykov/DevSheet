title: Public URL slug rules, renaming and redirects
labels: feature
milestone: M2 Later
---
**Branch:** `12-slug-rules`  |  **Depends on:** none

## Context
Identity is the GitHub numeric id; the slug is a separate, user-editable field defaulting to the lower-cased login. Publishing is already opt-in.

## Scope
Validation (lowercase letters, digits, hyphen; 3-30 chars; no leading/trailing hyphen); reserved-word blocklist (`api`, `admin`, `dashboard`, `login`, `auth`, `settings`, `_next`, ...); uniqueness with a friendly error; `SlugHistory` so old links redirect (301) after a change; protection against another user claiming a recently released slug (cooldown).

## Tests
Reserved and invalid slugs rejected; collision rejected; old slug redirects; renamed GitHub login does not change the slug or break the page.

## As built
- Validation, the reserved-word list, uniqueness and renaming in Settings were already in place (`SlugRules`,
  `ReservedSlugs`, `AccountSettingsService`). The slug is set at sign-up and changes only in Settings, so a renamed
  GitHub login never touches it.
- New `SlugHistory` table: one row per released address, with the user who released it and when.
- `/api/public/{old}` and `/api/public/{old}/cv.pdf` answer **308** with the current address while the owner's page is
  published; otherwise 404. An address someone holds now never falls back to its history. A chain of renames
  redirects in one hop. The web page turns the 308 into `permanentRedirect`, also a 308.
- Cooldown: for 90 days nobody else can take a released address (new status `Held`, 409 on save; sign-up skips it).
  The one who released it can take it back at any time. After that it is free, and the redirect ends once someone
  takes it.
- Deleting an account holds its addresses for 90 days, with no redirect.
- Settings: the toast after a move adds "Old links keep working."
- Tests: `SlugRedirectTests`, the slug tests in `AccountSettingsApiTests` and `AccountServiceTests`,
  `load-portfolio.test.ts`, `page.test.ts`, `public-page-tab.test.tsx`, and an e2e check in `e2e/public.spec.ts`.
- Differences from the plan above:
  - 308, not 301. Next.js `permanentRedirect` sends 308; both mean "moved for good", and 308 also keeps the method.
