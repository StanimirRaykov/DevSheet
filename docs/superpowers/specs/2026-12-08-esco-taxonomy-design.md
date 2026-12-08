# #9 ESCO taxonomy: design (short)

## Why
Issue #9: tie the canonical skill list to ESCO, the EU skills classification behind Europass, so the list rests on a
real standard (for the thesis) and lines up with Europass. The user approved this design on 2026-12-08.

## Goals
- Every canonical skill in `SkillCatalog` either has an ESCO concept URI or is marked "no ESCO equivalent".
- `Skill.EscoUri` is filled from that, on new and existing databases.
- The ESCO version used and the date checked are written down, and ESCO's required credit is published.

## Non-goals
- No change to the Europass XML export (it keeps writing skill names). Adding URIs there would need a new test in the
  live Europass editor, which only the user can do.
- No ESCO data for skills users add by hand. No UI showing ESCO.
- No download of the full ESCO dataset, and no automatic matching.

## Anti-goals
- A wrong or "close enough" link. A broad group (HTML -> "use markup languages") claims more than we know, so it
  counts as no match.

## Approaches
1. **Hand-checked links in `SkillCatalog`** (picked). Each seed carries its URI or an explicit "none". The seeder
   writes it. Small, reviewable in one file, easy to test.
2. A separate seed file (JSON or CSV) that the seeder reads. Same data, but one more file and loader, for 43 rows.
3. Download ESCO and match names by script. Name search gives junk (React -> "react calmly in stressful
   situations"), so it would need hand review anyway.

## Decided
- Exact matches only, found with the ESCO search API on 2026-12-08 (14 of 43):
  C#, TypeScript, JavaScript, Python, Java, C++, Swift, PHP, Ruby, Scala, SQL, CSS, PostgreSQL, SQL Server.
- All other skills are marked "no ESCO equivalent" in code.
- The seeder fills `EscoUri` on canonical skills: it sets the catalog value when the stored one differs. It still never
  removes rows or changes names.
- Credit: ESCO's terms (Commission Decision 2011/833/EU) ask services to publish "This service uses the ESCO
  classification of the European Commission." It goes in the README and on the public About page.
- Version: ESCO v1.2.1 (December 2025), the current release; the API does not echo its version, but ESCO URIs are
  persistent across versions.

## Tests
- Every catalog skill has a URI or the "none" mark (by construction), URIs are unique and look like
  `http://data.europa.eu/esco/skill/<uuid>`.
- The seeder fills `EscoUri` on a fresh database and on one seeded before (null), and a second run changes nothing.

## Left to the builder
- How the "none" mark looks in code, file layout of the docs notes.
