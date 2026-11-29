using System.Globalization;
using System.Text.RegularExpressions;
using DevSheet.Domain.Entities;

namespace DevSheet.Application.Import;

public record LinkedInProfile(string FullName, string Headline, string Summary, string Location, string Website, string Email);
public record LinkedInPosition(string Company, string Title, string Location, DateOnly? Start, DateOnly? End, string Description);
public record LinkedInEducation(string School, string Degree, string FieldOfStudy, DateOnly? Start, DateOnly? End);
public record LinkedInCertification(string Name, string Authority, DateOnly? Date, string Url);
/// <param name="Level">The CEFR level that LinkedIn's proficiency is closest to; null for a native language or none given.</param>
public record LinkedInLanguage(string Name, string Proficiency, bool IsNative, CefrLevel? Level);
public record LinkedInProject(string Title, string Description, string Url, DateOnly? Start, DateOnly? End);

/// <summary>What a LinkedIn data export holds that DevSheet can use. Empty fields are "", never null.</summary>
public record LinkedInExport(
    LinkedInProfile? Profile,
    IReadOnlyList<LinkedInPosition> Positions,
    IReadOnlyList<LinkedInEducation> Education,
    IReadOnlyList<string> Skills,
    IReadOnlyList<LinkedInCertification> Certifications,
    IReadOnlyList<LinkedInLanguage> Languages,
    IReadOnlyList<LinkedInProject> Projects,
    /// <summary>The files that were found and read, A to Z: what the review page lists.</summary>
    IReadOnlyList<string> FilesRead);

/// <summary>
/// Reads the ZIP from LinkedIn's "Get a copy of your data" (Settings, Data privacy). Only the files below are opened;
/// connections, messages and everything else in the archive are skipped unread. Pure: no database, no disk.
/// </summary>
public static partial class LinkedInExportReader
{
    public const string ProfileFile = "Profile.csv", PositionsFile = "Positions.csv", EducationFile = "Education.csv",
        SkillsFile = "Skills.csv", CertificationsFile = "Certifications.csv", LanguagesFile = "Languages.csv",
        ProjectsFile = "Projects.csv", EmailsFile = "Email Addresses.csv";

    public static readonly IReadOnlySet<string> Files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ProfileFile, PositionsFile, EducationFile, SkillsFile, CertificationsFile, LanguagesFile, ProjectsFile, EmailsFile };

    public static LinkedInExport Read(Stream zip)
    {
        var files = ImportFiles.ReadCsvFiles(zip, Files);
        if (files.Count == 0)
            throw new ImportFileException("This ZIP has none of the files of a LinkedIn export (such as Positions.csv or Profile.csv).");

        List<Dictionary<string, string>> Rows(string file, string mustHave) =>
            files.TryGetValue(file, out var text) ? Csv.Records(text, mustHave) : [];

        var positions = Rows(PositionsFile, "Company Name")
            .Select(r => new LinkedInPosition(Get(r, "Company Name"), Get(r, "Title"), Get(r, "Location"),
                Date(Get(r, "Started On")), Date(Get(r, "Finished On")), Get(r, "Description")))
            .Where(p => p.Company.Length > 0 || p.Title.Length > 0).ToList();

        var education = Rows(EducationFile, "School Name")
            .Select(r => new LinkedInEducation(Get(r, "School Name"), Get(r, "Degree Name"), Get(r, "Field Of Study"),
                Date(Get(r, "Start Date")), Date(Get(r, "End Date"))))
            .Where(e => e.School.Length > 0).ToList();

        var skills = Rows(SkillsFile, "Name").Select(r => Get(r, "Name")).Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var certifications = Rows(CertificationsFile, "Name")
            .Select(r => new LinkedInCertification(Get(r, "Name"), Get(r, "Authority"), Date(Get(r, "Started On")), Url(Get(r, "Url"))))
            .Where(c => c.Name.Length > 0).ToList();

        var languages = Rows(LanguagesFile, "Name")
            .Select(r => Language(Get(r, "Name"), Get(r, "Proficiency")))
            .Where(l => l.Name.Length > 0).ToList();

        var projects = Rows(ProjectsFile, "Title")
            .Select(r => new LinkedInProject(Get(r, "Title"), Get(r, "Description"), Url(Get(r, "Url")),
                Date(Get(r, "Started On")), Date(Get(r, "Finished On"))))
            .Where(p => p.Title.Length > 0).ToList();

        return new LinkedInExport(Profile(Rows(ProfileFile, "First Name").FirstOrDefault(), Rows(EmailsFile, "Email Address")),
            positions, education, skills, certifications, languages, projects,
            files.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static LinkedInProfile? Profile(Dictionary<string, string>? r, List<Dictionary<string, string>> emails)
    {
        var email = emails.FirstOrDefault(e => Get(e, "Primary").Equals("Yes", StringComparison.OrdinalIgnoreCase)) ?? emails.FirstOrDefault();
        if (r is null && email is null) return null;
        var name = r is null ? "" : string.Join(' ', new[] { Get(r, "First Name"), Get(r, "Last Name") }.Where(s => s.Length > 0));
        return new LinkedInProfile(name, r is null ? "" : Get(r, "Headline"), r is null ? "" : Get(r, "Summary"),
            r is null ? "" : Get(r, "Geo Location"), r is null ? "" : FirstUrl(Get(r, "Websites")),
            email is null ? "" : Get(email, "Email Address"));
    }

    /// <summary>LinkedIn's five proficiency names. The CEFR level is the nearest match, for the person to check.</summary>
    private static LinkedInLanguage Language(string name, string proficiency)
    {
        var p = proficiency.ToLowerInvariant();
        if (p.Contains("native") || p.Contains("bilingual")) return new(name, proficiency, true, null);
        CefrLevel? level = p.Contains("full professional") ? CefrLevel.C1
            : p.Contains("professional working") ? CefrLevel.B2
            : p.Contains("limited working") ? CefrLevel.B1
            : p.Contains("elementary") ? CefrLevel.A2
            : null;
        return new(name, proficiency, false, level);
    }

    private static string Get(Dictionary<string, string> row, string column) => row.TryGetValue(column, out var v) ? v : "";

    private static readonly string[] DateFormats =
        ["MMM yyyy", "MMMM yyyy", "MMM d, yyyy", "MMMM d, yyyy", "d MMM yyyy", "d MMMM yyyy", "yyyy-MM-dd", "yyyy-MM", "M/d/yyyy", "M/yyyy", "yyyy"];

    /// <summary>
    /// The dates LinkedIn writes: "Mar 2021", "Mar 4, 2021", "4 Mar 2021", "2021". A month without a day is the 1st,
    /// a year alone is 1 January. Anything else (or empty, or "Present") is no date.
    /// </summary>
    public static DateOnly? Date(string value)
    {
        var v = value.Trim();
        if (v.Length == 0) return null;
        return DateTime.TryParseExact(v, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d)
            ? DateOnly.FromDateTime(d) : null;
    }

    /// <summary>An http(s) address or "". "example.dev" without a scheme gets https://.</summary>
    private static string Url(string value)
    {
        var v = value.Trim();
        if (v.Length == 0) return "";
        if (!v.Contains("://")) v = "https://" + v;
        return Uri.TryCreate(v, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? v : "";
    }

    /// <summary>Profile.csv lists websites as "[PERSONAL:https://a.dev,COMPANY:https://b.com]"; the first address wins.</summary>
    private static string FirstUrl(string value) => UrlPattern().Match(value) is { Success: true } m ? m.Value : "";

    [GeneratedRegex(@"https?://[^\s,\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();
}
