# #9 ESCO Taxonomy Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every canonical skill carries a checked ESCO concept URI or an explicit "no ESCO equivalent", and `Skill.EscoUri` is filled in every database.

**Architecture:** The URI lives on `SkillSeed` in `SkillCatalog` (one required argument per entry). `SkillSeeder` copies it into `Skill.EscoUri` on startup, as it already does for names and aliases. No migration: the column exists.

**Tech Stack:** .NET 8, EF Core (SQLite in tests, PostgreSQL in the app), xUnit; Next.js page and Playwright for the credit line.

**Spec:** `docs/superpowers/specs/2026-12-08-esco-taxonomy-design.md`

## Global Constraints

- Exact matches only. A broad ESCO group is "no ESCO equivalent".
- URI form: `http://data.europa.eu/esco/skill/<uuid>`.
- ESCO version recorded: v1.2.1 (December 2025), checked with the ESCO search API on 2026-12-08.
- Credit text, verbatim: `This service uses the ESCO classification of the European Commission.`
- The Europass XML export does not change.
- The user runs all git. Each task ends with the commit command for the user, no attribution lines.

## Review Focus

1. An existing database seeded before this change (all `EscoUri` null) gets the URIs on the next start. Test in Task 1.
2. Running the seeder twice changes nothing. Existing test plus the new assertion in Task 1.
3. A skill a user added by hand (not in the catalog) keeps `EscoUri` null. Test in Task 1.
4. Two catalog entries with the same URI (copy-paste slip). Test in Task 1.
5. A typo in a UUID. Test in Task 1 checks the exact URI of three known skills, and the form of all.

---

### Task 1: ESCO URIs in the catalog and the seeder

**Files:**
- Modify: `api/src/DevSheet.Application/Skills/SkillCatalog.cs`
- Modify: `api/src/DevSheet.Infrastructure/Persistence/SkillSeeder.cs`
- Test: `api/tests/DevSheet.Tests/SkillSeederTests.cs`
- Add (already written): `docs/superpowers/specs/2026-12-08-esco-taxonomy-design.md`, this plan

**Interfaces:**
- Produces: `public record SkillSeed(string Name, string? EscoUri, params string[] Aliases);`
  `SkillCatalog.NoEsco` (`const string? = null`, used as the explicit mark), `SkillCatalog.EscoBase = "http://data.europa.eu/esco/skill/"`.

- [ ] **Step 1: Write the failing tests** in `SkillSeederTests.cs`

```csharp
[Fact]
public void Esco_uris_are_well_formed_and_unique()
{
    var uris = SkillCatalog.Entries.Where(e => e.EscoUri is not null).Select(e => e.EscoUri!).ToList();
    Assert.Equal(14, uris.Count);
    Assert.Equal(uris.Count, uris.Distinct().Count());
    Assert.All(uris, u => Assert.Matches("^http://data\\.europa\\.eu/esco/skill/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", u));
}

[Theory]
[InlineData("C#", "4c016b68-4116-468c-9dc6-42710c239e4a")]
[InlineData("Python", "ccd0a1d9-afda-43d9-b901-96344886e14d")]
[InlineData("PostgreSQL", "a8d07b5a-c1a1-42c6-9d53-db9c7a2ca996")]
public void Known_skills_have_their_esco_uri(string name, string id) =>
    Assert.Equal(SkillCatalog.EscoBase + id, SkillCatalog.Entries.Single(e => e.Name == name).EscoUri);

[Fact]
public void Skills_without_an_exact_esco_concept_are_marked_none() =>
    Assert.All(new[] { "React", "Docker", "Go", "HTML" },
        n => Assert.Null(SkillCatalog.Entries.Single(e => e.Name == n).EscoUri));

[Fact]
public async Task Seeder_fills_esco_uris_on_a_database_seeded_before()
{
    using var t = new TestDb();
    t.SeedSkills();
    await t.Db.Skills.ExecuteUpdateAsync(s => s.SetProperty(x => x.EscoUri, (string?)null));
    t.Db.Skills.Add(new Skill { Name = "Elm" }); // added by hand, not in the catalog
    await t.Db.SaveChangesAsync();
    t.Db.ChangeTracker.Clear();

    t.SeedSkills();

    t.Db.ChangeTracker.Clear();
    Assert.Equal(SkillCatalog.EscoBase + "4c016b68-4116-468c-9dc6-42710c239e4a", (await t.Db.Skills.SingleAsync(s => s.Name == "C#")).EscoUri);
    Assert.Equal(14, await t.Db.Skills.CountAsync(s => s.EscoUri != null));
    Assert.Null((await t.Db.Skills.SingleAsync(s => s.Name == "Elm")).EscoUri);
}
```

- [ ] **Step 2: Run, expect a build failure** (`EscoUri`, `EscoBase` not defined)

Run: `cd api && dotnet test --filter SkillSeederTests`

- [ ] **Step 3: Add `EscoUri` to `SkillSeed` and fill every entry**

`Esco(string id) => EscoBase + id` helper. The 14 exact matches (ESCO skill UUIDs):

| Skill | UUID |
|---|---|
| C# | 4c016b68-4116-468c-9dc6-42710c239e4a |
| TypeScript | 867137fb-ff1b-4ca3-99f3-cb6969aa2c68 |
| JavaScript | 3cd569a2-4f88-4c1e-9995-8dce8c5e51a7 |
| Python | ccd0a1d9-afda-43d9-b901-96344886e14d |
| Java | 19a8293b-8e95-4de3-983f-77484079c389 |
| C++ | b633eb55-8f1f-4ae6-ab4c-2022ffe2cb7f |
| Swift | be80acfc-b6f2-4411-9b8d-b19d9cd2556a |
| PHP | 4350c38d-0fe9-4ca7-bab9-40ed7f72b04f |
| Ruby | 0ccdfe98-f845-4598-84a1-3dca66e9d9a3 |
| Scala | ffddfc7c-a9dd-449f-9e96-882dc447c8b6 |
| SQL | 598de5b0-5b58-4ea7-8058-a4bc4d18c742 |
| CSS | e5d1f825-60ed-4bdd-872a-e748c387f777 |
| PostgreSQL | a8d07b5a-c1a1-42c6-9d53-db9c7a2ca996 |
| SQL Server | c062bab3-3ea0-4291-9220-a2d8fef4bead |

Every other entry passes `NoEsco`. The class comment names the source: ESCO v1.2.1, checked 2026-12-08, exact matches only.

- [ ] **Step 4: Seeder writes the URI.** In `SkillSeeder.SeedAsync`, for each catalog entry set `skill.EscoUri = entry.EscoUri` when they differ. Update its summary: still never removes rows or renames; it keeps `EscoUri` in step with the catalog.

- [ ] **Step 5: Run all API tests, expect PASS** (`cd api && dotnet test`; was 510, now 516).

- [ ] **Step 6: Commit (user runs)**

```bash
cd /Users/admin/Documents/FinalProjectTU && git add -A api docs/superpowers && git commit -m "#9 ESCO URIs for canonical skills, filled by the seeder"
```

### Task 2: Credit, docs, checks, PR

**Files:**
- Modify: `web/src/app/(marketing)/about/page.tsx` (a "How it is built" item: skill list mapped to ESCO where an exact match exists, plus the credit text)
- Modify: `web/e2e/public.spec.ts` (the landing-links test or a new one: `/about` shows the credit text)
- Modify: `README.md` (credit text and a "Skill taxonomy" note; Status line), `docs/DATABASE.md` (`EscoUri` comment: ESCO concept URI, exact matches only), `docs/issues/09-esco-taxonomy.md` (As built), `docs/TESTING.md` (public.spec row mentions the credit)

- [ ] **Step 1: Failing e2e assertion**

```ts
test("the about page credits ESCO", async ({ page }) => {
  await page.goto("/about");
  await expect(page.getByText("This service uses the ESCO classification of the European Commission.")).toBeVisible();
});
```

- [ ] **Step 2: Add the credit to the About page and the README; update the docs listed above.**
- [ ] **Step 3: Full checks:** `cd api && dotnet test`; in `web`: `npx vitest run`, `npx tsc --noEmit -p .`, `npx eslint <changed files>`, `npm run build`, `npx playwright test`. All pass.
- [ ] **Step 4: Commit, push and PR (user runs).** PR body says `Closes #9`, lists the 14 matches, the "exact only" rule, and that the Europass XML is unchanged.
