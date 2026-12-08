using DevSheet.Application.Skills;

namespace DevSheet.Tests;

/// <summary>Frameworks and tools from manifest files: which files, what each yields, and the skills that makes.</summary>
public class ManifestDetectionTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Manifests", name));

    /// <summary>The alias table as the seeder builds it, without a database.</summary>
    private static readonly (Dictionary<string, Guid> Aliases, Dictionary<Guid, string> Names) Catalog = BuildCatalog();
    private static Dictionary<string, Guid> Aliases => Catalog.Aliases;
    private static Dictionary<Guid, string> SkillNames => Catalog.Names;

    private static (Dictionary<string, Guid>, Dictionary<Guid, string>) BuildCatalog()
    {
        var aliases = new Dictionary<string, Guid>();
        var names = new Dictionary<Guid, string>();
        foreach (var entry in SkillCatalog.Entries)
        {
            var id = Guid.NewGuid();
            names[id] = entry.Name;
            foreach (var alias in entry.Aliases.Append(entry.Name).Select(SkillCatalog.Normalize)) aliases.TryAdd(alias, id);
        }
        return (aliases, names);
    }

    private static string[] Skills(string path, string content) =>
        ManifestDetector.Detect(ManifestParser.Names(path, content), Aliases).Select(id => SkillNames[id]).Order().ToArray();

    // ---- Which files ----

    [Fact]
    public void Picks_manifests_at_the_root_and_one_level_down()
    {
        var picked = ManifestFiles.ToFetch([
            "README.md", "package.json", "web/package.json", "web/src/package.json", "api/Ledger.Api.csproj",
            "requirements.txt", "svc/pyproject.toml", "pom.xml", "build.gradle", "app/build.gradle.kts",
            "Dockerfile", ".github/workflows/ci.yml",
        ]);

        Assert.Equal(
            ["build.gradle", "package.json", "pom.xml", "requirements.txt",
             "api/Ledger.Api.csproj", "app/build.gradle.kts", "svc/pyproject.toml", "web/package.json"],
            picked);
    }

    [Fact]
    public void Fetches_at_most_the_cap_root_first()
    {
        var paths = Enumerable.Range(0, 20).Select(i => $"pkg{i:00}/package.json").Append("package.json").ToList();

        var picked = ManifestFiles.ToFetch(paths);

        Assert.Equal(ManifestFiles.MaxFiles, picked.Count);
        Assert.Equal("package.json", picked[0]);
    }

    [Fact]
    public void Docker_and_GitHub_Actions_come_from_the_file_names_alone()
    {
        Assert.Equal(["docker", "github actions"],
            ManifestFiles.NamesFromPaths(["Dockerfile", ".github/workflows/ci.yml", "src/app.ts"]).Order());
        Assert.Equal(["docker"], ManifestFiles.NamesFromPaths(["deploy/docker-compose.yml"]));
        Assert.Equal(["docker"], ManifestFiles.NamesFromPaths(["compose.yaml"]));
        Assert.Empty(ManifestFiles.NamesFromPaths(["docs/notes/Dockerfile", ".github/workflows/readme.md", ".github/ci.yml"]));
    }

    // ---- What each ecosystem yields ----

    [Fact]
    public void Package_json_dependencies_and_dev_dependencies() =>
        Assert.Equal(["Next.js", "PostgreSQL", "React", "Tailwind CSS", "TypeScript"], Skills("web/package.json", Fixture("package.json")));

    [Fact]
    public void Csproj_sdk_and_package_references() =>
        Assert.Equal(["ASP.NET Core", "Entity Framework Core", "PostgreSQL"],
            Skills("api/Ledger.Api.csproj", Fixture("Ledger.Api.csproj.fixture")));

    [Fact]
    public void Requirements_txt_ignores_comments_options_versions_and_extras() =>
        Assert.Equal(["Django", "Flask", "PostgreSQL", "Redis"], Skills("requirements.txt", Fixture("requirements.txt")));

    [Fact]
    public void Pyproject_reads_project_and_poetry_dependencies_but_not_python()
    {
        var names = ManifestParser.Names("pyproject.toml", Fixture("pyproject.toml"));

        Assert.Equal(["fastapi", "flask", "pytest", "uvicorn"], names.Order());
    }

    [Fact]
    public void Pyproject_maps_to_FastAPI_and_Flask() =>
        Assert.Equal(["FastAPI", "Flask"], Skills("pyproject.toml", Fixture("pyproject.toml")));

    [Theory]
    [InlineData("@nestjs/core", "NestJS")]
    [InlineData("svelte", "Svelte")]
    [InlineData("@sveltejs/kit", "Svelte")]
    public void Newer_js_frameworks_are_known(string package, string skill) =>
        Assert.Equal([skill], Skills("package.json", $$$"""{"dependencies":{"{{{package}}}":"1.0.0"}}"""));

    [Fact]
    public void Pom_xml_parent_and_dependencies() =>
        Assert.Equal(["PostgreSQL", "Spring Boot"], Skills("pom.xml", Fixture("pom.xml")));

    [Fact]
    public void Gradle_plugins_and_dependency_strings() =>
        Assert.Equal(["PostgreSQL", "Spring Boot"], Skills("build.gradle", Fixture("build.gradle")));

    [Fact]
    public void Unknown_packages_make_no_skills() =>
        Assert.Empty(Skills("package.json", """{"dependencies":{"left-pad-deluxe":"1.0.0","made-up":"2.0.0"}}"""));

    // ---- Bad input never throws ----

    [Theory]
    [InlineData("package.json", "{ not json")]
    [InlineData("package.json", "[1, 2, 3]")]
    [InlineData("package.json", """{"dependencies": "react"}""")]
    [InlineData("App.csproj", "<Project><ItemGroup>")]
    [InlineData("pom.xml", "not xml at all")]
    [InlineData("pyproject.toml", "[project\ndependencies = [")]
    [InlineData("build.gradle", "")]
    [InlineData("notes.txt", "react")]
    public void Malformed_or_unknown_files_give_nothing(string path, string content) =>
        Assert.Empty(ManifestParser.Names(path, content));

    [Fact]
    public void Xml_with_a_DTD_is_refused_not_expanded()
    {
        const string xxe = """
            <?xml version="1.0"?>
            <!DOCTYPE p [<!ENTITY x SYSTEM "file:///etc/passwd">]>
            <Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><PackageReference Include="&x;" /></ItemGroup></Project>
            """;

        Assert.Empty(ManifestParser.Names("App.csproj", xxe));
    }

    [Fact]
    public void Oversized_file_gives_nothing() =>
        Assert.Empty(ManifestParser.Names("requirements.txt", "django\n" + new string('#', ManifestFiles.MaxBytes)));
}
