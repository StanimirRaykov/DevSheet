namespace DevSheet.Application.Skills;

/// <summary>
/// Which files in a repo say something about its frameworks and tools. Pure logic over the repo's file paths.
/// Only the root and one folder down are looked at (plus <c>.github/workflows</c>), and only a few files are
/// fetched, to keep the GitHub calls per repo small.
/// </summary>
public static class ManifestFiles
{
    /// <summary>At most this many files are fetched per repo.</summary>
    public const int MaxFiles = 10;

    /// <summary>A manifest larger than this is not read.</summary>
    public const int MaxBytes = 512 * 1024;

    private static readonly HashSet<string> ContentNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "package.json", "requirements.txt", "pyproject.toml", "pom.xml", "build.gradle", "build.gradle.kts",
    };

    private static readonly HashSet<string> ComposeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "docker-compose.yml", "docker-compose.yaml", "compose.yml", "compose.yaml",
    };

    /// <summary>The manifests whose content is needed: root first, then one folder down, at most <see cref="MaxFiles"/>.</summary>
    public static IReadOnlyList<string> ToFetch(IEnumerable<string> paths) =>
        paths
            .Where(p => Depth(p) <= 2 && NeedsContent(FileName(p)))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(Depth).ThenBy(p => p, StringComparer.Ordinal)
            .Take(MaxFiles)
            .ToList();

    /// <summary>Skills a file's presence is enough for: a Dockerfile or compose file (Docker), a workflow (GitHub Actions).</summary>
    public static IReadOnlyCollection<string> NamesFromPaths(IEnumerable<string> paths)
    {
        var names = new HashSet<string>();
        foreach (var path in paths)
        {
            var name = FileName(path);
            if (Depth(path) <= 2 && (IsDockerfile(name) || ComposeNames.Contains(name))) names.Add("docker");
            if (IsWorkflow(path)) names.Add("github actions");
        }
        return names;
    }

    private static bool NeedsContent(string name) =>
        ContentNames.Contains(name) || name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);

    private static bool IsDockerfile(string name) =>
        name.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Dockerfile.", StringComparison.OrdinalIgnoreCase);

    private static bool IsWorkflow(string path)
    {
        var parts = path.Split('/');
        return parts.Length == 3 && parts[0] == ".github" && parts[1] == "workflows"
            && (parts[2].EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || parts[2].EndsWith(".yaml", StringComparison.OrdinalIgnoreCase));
    }

    private static int Depth(string path) => path.Count(c => c == '/') + 1;

    internal static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];
}
