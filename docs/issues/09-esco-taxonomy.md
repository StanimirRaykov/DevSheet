title: Map canonical skills to the ESCO taxonomy
labels: feature
milestone: M2 Later
---
**Branch:** `09-esco-taxonomy`  |  **Depends on:** 01, 05

## Context
ESCO is the EU skills classification used by Europass. Mapping our canonical list to ESCO concept URIs aligns the CV export with Europass and gives a defensible taxonomy for the thesis.

## Scope
Fill `Skill.EscoUri` for canonical skills (script or seed file with a documented source and version of the ESCO dataset); keep a developer-alias table for terms ESCO lacks (frameworks). Include the ESCO license/attribution in the README.

## Tests
Every seeded canonical skill either has a URI or is explicitly listed as "no ESCO equivalent"; URIs are unique where present.

## As built
- Design and plan: `docs/superpowers/specs/2026-12-08-esco-taxonomy-design.md`,
  `docs/superpowers/plans/2026-12-08-esco-taxonomy.md`.
- `SkillSeed(Name, EscoUri, Aliases)`: every entry in `SkillCatalog` passes an ESCO URI or `SkillCatalog.NoEsco`, so
  no skill can be left out silently. Source: ESCO v1.2.1, looked up with the ESCO search API on 2026-12-08.
- Exact matches only (14 of 43): C#, TypeScript, JavaScript, Python, Java, C++, Swift, PHP, Ruby, Scala, SQL, CSS,
  PostgreSQL, SQL Server. ESCO has no exact concept for the rest (Go, Rust, Kotlin, C, Dart, HTML, Shell, PowerShell,
  MongoDB, Redis, every framework, Docker, Kubernetes, Git, GitHub Actions); a broad group (HTML as "use markup
  languages") counts as no match.
- `SkillSeeder` keeps `Skill.EscoUri` in step with the catalog on every start, so existing databases get the URIs with
  no migration (the column already existed). Skills added by hand keep `EscoUri` null.
- Credit, as ESCO's terms ask: "This service uses the ESCO classification of the European Commission." on `/about` and
  in the README.
- Tests: `SkillSeederTests` (URIs unique and well formed, three known URIs, "no match" marks, an older database gets
  filled, a hand-added skill stays null); `e2e/public.spec.ts` checks the credit on `/about`.
- Differences from the plan above:
  - No separate developer-alias table for terms ESCO lacks: the existing alias table already covers them, and the
    "no match" mark sits on each catalog entry.
  - The Europass XML export still writes skill names, not ESCO URIs: putting URIs in it needs a new test in the live
    Europass editor.
