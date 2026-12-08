using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DevSheet.Application.Skills;

/// <summary>
/// Reads the names a manifest declares (packages, SDKs, plugins), normalized for the alias table. Pure logic, no I/O.
/// A malformed, oversized or unknown file gives no names and never throws: one bad file must not fail a sync.
/// A few well-known families are folded into one name the catalog knows (Microsoft.AspNetCore.* is "aspnetcore",
/// any org.springframework.boot artifact is "spring boot"); everything else is passed on as is and, if no alias
/// matches, ignored.
/// </summary>
public static partial class ManifestParser
{
    public static IReadOnlyCollection<string> Names(string path, string content)
    {
        if (content.Length > ManifestFiles.MaxBytes) return [];
        var file = ManifestFiles.FileName(path).ToLowerInvariant();
        try
        {
            IEnumerable<string> found = file switch
            {
                "package.json" => PackageJson(content),
                "requirements.txt" => Requirements(content),
                "pyproject.toml" => Pyproject(content),
                "pom.xml" => Pom(content),
                "build.gradle" or "build.gradle.kts" => Gradle(content),
                _ when file.EndsWith(".csproj") => Csproj(content),
                _ => [],
            };
            return found.Select(SkillCatalog.Normalize).Where(n => n.Length > 0).ToHashSet();
        }
        catch (Exception e) when (e is JsonException or XmlException or InvalidOperationException)
        {
            return [];
        }
    }

    // ---- JavaScript ----

    private static List<string> PackageJson(string content)
    {
        using var doc = JsonDocument.Parse(content);
        var names = new List<string>();
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return names;
        foreach (var section in new[] { "dependencies", "devDependencies" })
            if (doc.RootElement.TryGetProperty(section, out var deps) && deps.ValueKind == JsonValueKind.Object)
                names.AddRange(deps.EnumerateObject().Select(p => p.Name));
        return names;
    }

    // ---- .NET ----

    private static IEnumerable<string> Csproj(string content)
    {
        var doc = LoadXml(content);
        var sdks = doc.Descendants().Where(e => e.Name.LocalName == "Sdk").Select(e => (string?)e.Attribute("Name"))
            .Append((string?)doc.Root?.Attribute("Sdk"));
        if (sdks.Any(s => s is not null && s.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase)))
            yield return "aspnetcore";
        foreach (var reference in doc.Descendants().Where(e => e.Name.LocalName == "PackageReference"))
        {
            var id = (string?)reference.Attribute("Include") ?? (string?)reference.Attribute("Update");
            if (id is null) continue;
            foreach (var name in NuGet(id)) yield return name;
        }
    }

    private static IEnumerable<string> NuGet(string id)
    {
        yield return id;
        var lower = id.ToLowerInvariant();
        if (lower.StartsWith("microsoft.aspnetcore.")) yield return "aspnetcore";
        if (lower.StartsWith("microsoft.entityframeworkcore")) yield return "efcore";
        if (lower.StartsWith("npgsql")) yield return "npgsql";
        if (lower.StartsWith("mongodb.driver")) yield return "mongodb";
        if (lower == "stackexchange.redis") yield return "redis";
    }

    // ---- Python ----

    private static IEnumerable<string> Requirements(string content)
    {
        foreach (var raw in content.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0 || line.StartsWith('-')) continue; // -r other.txt, -e ., --index-url ...
            if (PyRequirement(line) is { } name) yield return name;
        }
    }

    /// <summary>[project] dependencies, and the keys of [tool.poetry.dependencies] and poetry groups. A small reader, not full TOML.</summary>
    private static IEnumerable<string> Pyproject(string content)
    {
        string? section = null;
        var inProjectDeps = false;
        foreach (var raw in content.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            if (TomlHeader().Match(line) is { Success: true } header)
            {
                section = header.Groups[1].Value.Trim();
                inProjectDeps = false;
                continue;
            }
            if (section == "project" && (inProjectDeps || ProjectDeps().IsMatch(line)))
            {
                var list = inProjectDeps ? line : line[(line.IndexOf('[') + 1)..];
                foreach (Match quoted in Quoted().Matches(list))
                    if (PyRequirement(quoted.Groups[1].Value + quoted.Groups[2].Value) is { } name) yield return name;
                inProjectDeps = !list.Contains(']');
                continue;
            }
            if (section is not null && PoetrySection().IsMatch(section) && TomlKey().Match(line) is { Success: true } key)
            {
                var name = PyName(key.Groups[1].Value);
                if (name != "python") yield return name;
            }
        }
    }

    private static string? PyRequirement(string requirement) =>
        PyNameStart().Match(requirement.Trim()) is { Success: true } m ? PyName(m.Groups[1].Value) : null;

    /// <summary>PEP 503: case and runs of -, _ and . do not matter.</summary>
    private static string PyName(string name) => Separators().Replace(name.ToLowerInvariant(), "-");

    // ---- Java ----

    private static IEnumerable<string> Pom(string content)
    {
        var doc = LoadXml(content);
        foreach (var e in doc.Descendants().Where(e => e.Name.LocalName is "parent" or "dependency" or "plugin"))
        {
            var group = e.Elements().FirstOrDefault(c => c.Name.LocalName == "groupId")?.Value.Trim() ?? "";
            var artifact = e.Elements().FirstOrDefault(c => c.Name.LocalName == "artifactId")?.Value.Trim() ?? "";
            foreach (var name in Coordinates(group, artifact)) yield return name;
        }
    }

    private static IEnumerable<string> Gradle(string content)
    {
        foreach (Match plugin in GradlePlugin().Matches(content))
            if (plugin.Groups[1].Value == "org.springframework.boot") yield return "spring boot";
        foreach (Match dep in GradleCoordinates().Matches(content))
            foreach (var name in Coordinates(dep.Groups[1].Value, dep.Groups[2].Value)) yield return name;
    }

    private static IEnumerable<string> Coordinates(string group, string artifact)
    {
        if (artifact.Length > 0) yield return artifact;
        if (group == "org.springframework.boot") yield return "spring boot";
    }

    // ---- Shared ----

    /// <summary>DTDs are refused: a manifest is untrusted input, and entity expansion (XXE, billion laughs) must not run.</summary>
    private static XDocument LoadXml(string content)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(content), settings);
        return XDocument.Load(reader);
    }

    [GeneratedRegex(@"^\[([^\[\]]+)\]$")] private static partial Regex TomlHeader();
    [GeneratedRegex(@"^dependencies\s*=\s*\[")] private static partial Regex ProjectDeps();
    [GeneratedRegex(@"^tool\.poetry(\.group\.[^.]+)?\.(dev-)?dependencies$")] private static partial Regex PoetrySection();
    [GeneratedRegex(@"^([A-Za-z0-9][A-Za-z0-9._-]*)\s*=")] private static partial Regex TomlKey();
    [GeneratedRegex("\"([^\"]*)\"|'([^']*)'")] private static partial Regex Quoted();
    [GeneratedRegex(@"^([A-Za-z0-9][A-Za-z0-9._-]*)")] private static partial Regex PyNameStart();
    [GeneratedRegex(@"[-_.]+")] private static partial Regex Separators();
    [GeneratedRegex(@"\bid\s*\(?\s*[""']([A-Za-z0-9_.\-]+)[""']")] private static partial Regex GradlePlugin();
    [GeneratedRegex(@"[""']([A-Za-z0-9_.\-]+):([A-Za-z0-9_.\-]+)(?::[^""']*)?[""']")] private static partial Regex GradleCoordinates();
}
