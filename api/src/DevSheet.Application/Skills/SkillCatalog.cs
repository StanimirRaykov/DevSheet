namespace DevSheet.Application.Skills;

/// <summary>A canonical skill: its name, its ESCO concept URI (or <see cref="SkillCatalog.NoEsco"/>), and its aliases.</summary>
public record SkillSeed(string Name, string? EscoUri, params string[] Aliases);

/// <summary>Headings for the public skills matrix. Skills added by hand that are not in the catalog fall under Other.</summary>
public static class SkillCategories
{
    public const string Languages = "Languages", Data = "Databases", Frameworks = "Frameworks and platforms", Tools = "Tools", Other = "Other";

    /// <summary>The order the public page shows them in.</summary>
    public static readonly IReadOnlyList<string> Order = [Languages, Frameworks, Data, Tools, Other];
}

/// <summary>
/// Canonical skill list with aliases. The skill's own name is always an alias too.
/// GitHub language names (e.g. "Dockerfile", "PLpgSQL", "TSQL") are included as aliases.
/// Every entry names its ESCO concept, or <see cref="NoEsco"/> when ESCO has no exact match (most frameworks and tools).
/// Source: ESCO v1.2.1, looked up with the ESCO search API on 2026-12-08. Exact matches only: a broad ESCO group
/// (HTML as "use markup languages") counts as no match.
/// </summary>
public static class SkillCatalog
{
    public const string EscoBase = "http://data.europa.eu/esco/skill/";

    /// <summary>The explicit mark for "ESCO has no exact concept for this skill".</summary>
    public const string? NoEsco = null;

    private static string Esco(string id) => EscoBase + id;

    private static readonly SkillSeed[] Languages =
    [
        new("C#", Esco("4c016b68-4116-468c-9dc6-42710c239e4a"), "csharp"),
        new("TypeScript", Esco("867137fb-ff1b-4ca3-99f3-cb6969aa2c68"), "ts"),
        new("JavaScript", Esco("3cd569a2-4f88-4c1e-9995-8dce8c5e51a7"), "js"),
        new("Python", Esco("ccd0a1d9-afda-43d9-b901-96344886e14d")),
        new("Java", Esco("19a8293b-8e95-4de3-983f-77484079c389")),
        new("Go", NoEsco, "golang"),
        new("Rust", NoEsco),
        new("C++", Esco("b633eb55-8f1f-4ae6-ab4c-2022ffe2cb7f"), "cpp"),
        new("C", NoEsco),
        new("Kotlin", NoEsco),
        new("Swift", Esco("be80acfc-b6f2-4411-9b8d-b19d9cd2556a")),
        new("PHP", Esco("4350c38d-0fe9-4ca7-bab9-40ed7f72b04f")),
        new("Ruby", Esco("0ccdfe98-f845-4598-84a1-3dca66e9d9a3")),
        new("Dart", NoEsco),
        new("Scala", Esco("ffddfc7c-a9dd-449f-9e96-882dc447c8b6")),
        new("SQL", Esco("598de5b0-5b58-4ea7-8058-a4bc4d18c742")),
        new("HTML", NoEsco),
        new("CSS", Esco("e5d1f825-60ed-4bdd-872a-e748c387f777"), "scss", "sass", "less"),
        new("Shell", NoEsco, "bash", "zsh"),
        new("PowerShell", NoEsco),
    ];

    private static readonly SkillSeed[] Data =
    [
        new("PostgreSQL", Esco("a8d07b5a-c1a1-42c6-9d53-db9c7a2ca996"), "postgres", "plpgsql", "pg", "npgsql", "psycopg", "psycopg2", "psycopg2-binary"),
        new("SQL Server", Esco("c062bab3-3ea0-4291-9220-a2d8fef4bead"), "mssql", "tsql", "t-sql"),
        new("MongoDB", NoEsco, "mongo", "mongoose", "pymongo"),
        new("Redis", NoEsco, "ioredis"),
    ];

    // Aliases are used by manifest detection too: package names (npm "next", "@angular/core") map here.
    private static readonly SkillSeed[] Frameworks =
    [
        new("React", NoEsco, "react.js", "reactjs"),
        new("Next.js", NoEsco, "nextjs", "next"),
        new("Vue", NoEsco, "vue.js", "vuejs"),
        new("Angular", NoEsco, "angularjs", "@angular/core"),
        new("Node.js", NoEsco, "nodejs", "node"),
        new("Express", NoEsco, "express.js", "expressjs"),
        new("ASP.NET Core", NoEsco, "aspnetcore", ".net core", "asp.net"),
        new("Entity Framework Core", NoEsco, "ef core", "efcore", "entity framework"),
        new("NestJS", NoEsco, "nest.js", "@nestjs/core"),
        new("Svelte", NoEsco, "sveltekit", "@sveltejs/kit"),
        new("Django", NoEsco),
        new("Flask", NoEsco),
        new("FastAPI", NoEsco),
        new("Spring Boot", NoEsco, "springboot"),
        new("Tailwind CSS", NoEsco, "tailwind", "tailwindcss"),
    ];

    private static readonly SkillSeed[] Tools =
    [
        new("Docker", NoEsco, "dockerfile"),
        new("Kubernetes", NoEsco, "k8s"),
        new("Git", NoEsco),
        new("GitHub Actions", NoEsco),
    ];

    public static readonly IReadOnlyList<SkillSeed> Entries = [.. Languages, .. Data, .. Frameworks, .. Tools];

    private static readonly Dictionary<string, string> Categories = new[]
        {
            (Languages, SkillCategories.Languages), (Data, SkillCategories.Data),
            (Frameworks, SkillCategories.Frameworks), (Tools, SkillCategories.Tools),
        }
        .SelectMany(g => g.Item1.Select(seed => (seed.Name, Category: g.Item2)))
        .ToDictionary(x => x.Name, x => x.Category, StringComparer.OrdinalIgnoreCase);

    /// <summary>The catalog category of a skill name, or Other for skills added by hand.</summary>
    public static string CategoryOf(string skill) => Categories.GetValueOrDefault(skill.Trim(), SkillCategories.Other);

    public static string Normalize(string value) => value.Trim().ToLowerInvariant();
}
