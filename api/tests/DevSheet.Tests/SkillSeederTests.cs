using DevSheet.Application.Skills;
using DevSheet.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace DevSheet.Tests;

public class SkillSeederTests
{
    [Fact]
    public void Catalog_has_no_duplicate_names_or_aliases()
    {
        var names = SkillCatalog.Entries.Select(e => e.Name.ToLowerInvariant()).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());

        var aliases = SkillCatalog.Entries
            .SelectMany(e => e.Aliases.Append(e.Name)).Select(SkillCatalog.Normalize).ToList();
        Assert.Equal(aliases.Count, aliases.Distinct().Count());
    }

    [Fact]
    public async Task Seeding_twice_creates_no_duplicates()
    {
        using var t = new TestDb();
        t.SeedSkills();
        var skills = await t.Db.Skills.CountAsync();
        var aliases = await t.Db.SkillAliases.CountAsync();

        t.SeedSkills();

        Assert.Equal(skills, await t.Db.Skills.CountAsync());
        Assert.Equal(aliases, await t.Db.SkillAliases.CountAsync());
        Assert.Equal(SkillCatalog.Entries.Count, skills);
    }

    [Fact]
    public async Task Github_language_names_resolve_to_skills()
    {
        using var t = new TestDb();
        t.SeedSkills();
        var aliases = await t.Db.SkillAliases.ToDictionaryAsync(a => a.Alias, a => a.SkillId);

        Assert.Equal(t.SkillId("Docker"), aliases["dockerfile"]);
        Assert.Equal(t.SkillId("PostgreSQL"), aliases["plpgsql"]);
        Assert.Equal(t.SkillId("SQL Server"), aliases["tsql"]);
        Assert.Equal(t.SkillId("C#"), aliases["c#"]);
    }

    [Fact]
    public void Esco_uris_are_well_formed_and_unique()
    {
        var uris = SkillCatalog.Entries.Where(e => e.EscoUri is not null).Select(e => e.EscoUri!).ToList();
        Assert.Equal(14, uris.Count);
        Assert.Equal(uris.Count, uris.Distinct().Count());
        Assert.All(uris, u => Assert.Matches(
            "^http://data\\.europa\\.eu/esco/skill/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", u));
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
        Assert.Equal(SkillCatalog.EscoBase + "4c016b68-4116-468c-9dc6-42710c239e4a",
            (await t.Db.Skills.SingleAsync(s => s.Name == "C#")).EscoUri);
        Assert.Equal(14, await t.Db.Skills.CountAsync(s => s.EscoUri != null));
        Assert.Null((await t.Db.Skills.SingleAsync(s => s.Name == "Elm")).EscoUri);
    }
}
