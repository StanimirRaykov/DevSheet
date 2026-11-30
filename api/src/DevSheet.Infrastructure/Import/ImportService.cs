using DevSheet.Application.Career;
using DevSheet.Application.Import;
using DevSheet.Application.Skills;
using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.Career;
using DevSheet.Infrastructure.Persistence;
using DevSheet.Infrastructure.Skills;
using Microsoft.EntityFrameworkCore;

namespace DevSheet.Infrastructure.Import;

/// <summary>
/// Turns an import into a review (nothing saved), then saves the rows the person kept. Saving checks every row again
/// and skips what is already there, so applying the same rows twice adds nothing. All or nothing: one transaction.
/// </summary>
public class ImportService(AppDbContext db, AccountSkillService accountSkills, TimeProvider? clock = null)
{
    public const int MaxRows = 300;

    private static readonly (string Field, string Label)[] ProfileFields =
        [("fullName", "Full name"), ("headline", "Headline"), ("summary", "About"), ("location", "Location"), ("website", "Website"), ("email", "Email")];

    private DateOnly Today => DateOnly.FromDateTime((clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);

    // ---------------- review ----------------

    public async Task<ImportProposal> ProposeLinkedInAsync(Guid userId, LinkedInExport x, CancellationToken ct = default)
    {
        var have = await Existing.LoadAsync(db, userId, ct);
        var skipped = new List<string>();

        var profile = new List<ProposedField>();
        if (x.Profile is { } p)
        {
            var values = new Dictionary<string, string>
            {
                ["fullName"] = p.FullName, ["headline"] = p.Headline, ["summary"] = p.Summary,
                ["location"] = p.Location, ["website"] = p.Website, ["email"] = p.Email,
            };
            foreach (var (field, label) in ProfileFields)
            {
                var proposed = Fit(values[field], field == "summary" ? CareerValidator.LongMax : CareerValidator.ShortMax);
                if (proposed.Length == 0) continue;
                var current = have.Profile(field);
                if (field == "email" && !CareerValidator.IsEmail(proposed)) continue;
                profile.Add(new ProposedField(field, label,
                    current.Length == 0 ? ProposalAction.New : Same(current, proposed) ? ProposalAction.Same : ProposalAction.Replace,
                    proposed, current));
            }
        }

        var experience = new List<ProposedRow<ExperienceInput>>();
        foreach (var r in x.Positions)
        {
            var input = new ExperienceInput(Fit(r.Company), Fit(r.Title), r.Start, r.End, Fit(r.Description, CareerValidator.LongMax), Fit(r.Location));
            if (!Valid(CareerValidator.Validate(input), Name(r.Title, r.Company), skipped)) continue;
            experience.Add(Row(input, have.HasExperience(input)));
        }

        var education = new List<ProposedRow<EducationInput>>();
        foreach (var r in x.Education)
        {
            var input = new EducationInput(Fit(r.School), Fit(r.Degree), r.Start, r.End, Fit(r.FieldOfStudy));
            if (!Valid(CareerValidator.Validate(input), r.School, skipped)) continue;
            education.Add(Row(input, have.HasEducation(input)));
        }

        var certifications = new List<ProposedRow<CertificationInput>>();
        foreach (var r in x.Certifications)
        {
            var input = new CertificationInput(Fit(r.Name), Fit(r.Authority), r.Date, r.Url.Length is > 0 and <= CareerValidator.UrlMax ? r.Url : null);
            if (!Valid(CareerValidator.Validate(input, Today), r.Name, skipped)) continue;
            certifications.Add(Row(input, have.HasCertification(input)));
        }

        var languages = new List<ProposedRow<LanguageInput>>();
        foreach (var r in x.Languages)
        {
            var l = r.Level;
            var input = new LanguageInput(Fit(r.Name), null, r.IsNative, l, l, l, l, l);
            if (!Valid(CareerValidator.Validate(input), r.Name, skipped)) continue;
            languages.Add(have.Language(input) is { } current
                ? new ProposedRow<LanguageInput>(LanguagesEqual(current, input) ? ProposalAction.Same : ProposalAction.Replace, input, Describe(current))
                : new ProposedRow<LanguageInput>(ProposalAction.New, input));
        }

        var projects = x.Projects
            .Select(r => new ProjectImport(Fit(r.Title), Fit(r.Description, CareerValidator.LongMax), r.Url.Length is > 0 and <= CareerValidator.UrlMax ? r.Url : null))
            .Select(i => Row(i, have.HasProject(i.Title!)))
            .ToList();

        var skills = x.Skills.Where(s => s.Trim().Length is > 0 and <= SkillNames.MaxLength)
            .Select(s => have.Skill(s) is { } status
                ? new ProposedRow<string>(ProposalAction.Same, s, status == LinkStatus.Rejected ? "Rejected before" : status == LinkStatus.Suggested ? "Waiting in suggestions" : "Confirmed")
                : new ProposedRow<string>(ProposalAction.New, s))
            .ToList();
        skipped.AddRange(x.Skills.Where(s => s.Trim().Length > SkillNames.MaxLength).Select(s => $"{s[..30]}…: the skill name is too long"));

        return new ImportProposal("linkedin", x.FilesRead, profile, experience, education, certifications, languages, projects, skills, skipped);
    }

    // ---------------- apply ----------------

    /// <summary>Invalid when any row fails its checks; the keys say which row ("experience[2].title").</summary>
    public async Task<Result<ImportResult>> ApplyAsync(Guid userId, ImportApply a, string source, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string[]>();
        void Check<T>(string list, List<T>? rows, Func<T, Dictionary<string, string[]>> validate)
        {
            if (rows is null) return;
            if (rows.Count > MaxRows) { errors[list] = [$"At most {MaxRows} at a time."]; return; }
            for (var i = 0; i < rows.Count; i++)
                foreach (var (field, messages) in validate(rows[i])) errors[$"{list}[{i}].{field}"] = messages;
        }

        Check("experience", a.Experience, CareerValidator.Validate);
        Check("education", a.Education, CareerValidator.Validate);
        Check("certifications", a.Certifications, c => CareerValidator.Validate(c, Today));
        Check("languages", a.Languages, CareerValidator.Validate);
        Check("projects", a.Projects, ValidateProject);
        Check("skills", a.Skills, s => s?.Trim().Length is > 0 and <= SkillNames.MaxLength
            ? [] : new() { ["name"] = [$"Must be 1 to {SkillNames.MaxLength} characters."] });

        var profile = await db.Profiles.FirstOrDefaultAsync(p => p.UserId == userId, ct);
        var unknown = (a.Profile ?? []).Keys.Except(ProfileFields.Select(f => f.Field)).ToList();
        if (unknown.Count > 0) errors["profile"] = [$"Unknown fields: {string.Join(", ", unknown)}."];
        ProfileInput? merged = null;
        if (a.Profile is { Count: > 0 } && unknown.Count == 0)
        {
            string V(string field, string? now) => a.Profile.TryGetValue(field, out var v) ? v : now ?? "";
            merged = new ProfileInput(V("fullName", profile?.FullName), V("headline", profile?.Headline), V("summary", profile?.Summary),
                V("location", profile?.Location), V("email", profile?.Email), profile?.ShowEmailPublicly ?? false,
                profile?.ShowLocationPublicly ?? false, V("website", profile?.Website), profile?.Phone, profile?.CountryCode,
                profile?.ShowPhonePublicly ?? false);
            foreach (var (field, messages) in CareerValidator.Validate(merged)) errors[$"profile.{field}"] = messages;
        }
        if (errors.Count > 0) return Result<ImportResult>.Invalid(errors);

        var have = await Existing.LoadAsync(db, userId, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var profileCount = 0;
        if (merged is not null)
        {
            if (profile is null) db.Profiles.Add(profile = new Profile { UserId = userId });
            foreach (var (field, value) in a.Profile!)
            {
                var v = value.Trim();
                if (Same(have.Profile(field), v)) continue;
                profileCount++;
                switch (field)
                {
                    case "fullName": profile.FullName = v; break;
                    case "headline": profile.Headline = v; break;
                    case "summary": profile.Summary = v; break;
                    case "location": profile.Location = v; break;
                    case "website": profile.Website = v; break;
                    case "email": profile.Email = v; break;
                }
            }
        }

        var experience = 0;
        foreach (var i in a.Experience ?? [])
        {
            if (!have.AddExperience(i)) continue;
            var w = new WorkExperience { UserId = userId };
            CareerService.Apply(w, i);
            db.WorkExperiences.Add(w);
            experience++;
        }

        var education = 0;
        foreach (var i in a.Education ?? [])
        {
            if (!have.AddEducation(i)) continue;
            var e = new Education { UserId = userId };
            CareerService.Apply(e, i);
            db.Educations.Add(e);
            education++;
        }

        var certifications = 0;
        foreach (var i in a.Certifications ?? [])
        {
            if (!have.AddCertification(i)) continue;
            var c = new Certification { UserId = userId };
            CareerService.Apply(c, i);
            db.Certifications.Add(c);
            certifications++;
        }

        var languages = 0;
        if (a.Languages is { Count: > 0 })
        {
            var mine = await db.Languages.Where(l => l.UserId == userId).ToListAsync(ct);
            foreach (var i in a.Languages)
            {
                var l = mine.FirstOrDefault(m => Same(m.Name, i.Name!));
                if (l is not null && LanguagesEqual(l, i)) continue;
                if (l is null)
                {
                    db.Languages.Add(l = new Language { UserId = userId });
                    mine.Add(l);
                }
                var iso = l.IsoCode; // a code the person chose stays
                CareerService.Apply(l, i);
                l.IsoCode ??= iso;
                languages++;
            }
        }

        var projects = 0;
        if (a.Projects is { Count: > 0 })
        {
            var order = await db.Projects.Where(p => p.UserId == userId).Select(p => (int?)p.DisplayOrder).MaxAsync(ct) ?? -1;
            foreach (var i in a.Projects)
            {
                if (!have.AddProject(i.Title!)) continue;
                db.Projects.Add(new Project
                {
                    UserId = userId, TitleOverride = i.Title!.Trim(), DescriptionOverride = i.Description?.Trim() ?? "",
                    Url = string.IsNullOrWhiteSpace(i.Url) ? null : i.Url.Trim(), Status = ProjectStatus.Pending, DisplayOrder = ++order,
                });
                projects++;
            }
        }

        await db.SaveChangesAsync(ct);
        // A skill the person already has anywhere (on a project too) is not suggested again.
        var newSkills = (a.Skills ?? []).Where(s => have.Skill(s) is null).ToList();
        var skills = newSkills.Count > 0 ? (await accountSkills.SuggestAsync(userId, newSkills, source, ct)).Count : 0;
        await tx.CommitAsync(ct);

        return Result<ImportResult>.Ok(new ImportResult(profileCount, experience, education, certifications, languages, projects, skills));
    }

    private static Dictionary<string, string[]> ValidateProject(ProjectImport p)
    {
        var e = new Dictionary<string, string[]>();
        var title = p.Title?.Trim() ?? "";
        if (title.Length == 0) e["title"] = ["This field is required."];
        else if (title.Length > CareerValidator.ShortMax) e["title"] = [$"Must be at most {CareerValidator.ShortMax} characters."];
        if ((p.Description?.Trim().Length ?? 0) > CareerValidator.LongMax) e["description"] = [$"Must be at most {CareerValidator.LongMax} characters."];
        var url = p.Url?.Trim() ?? "";
        if (url.Length > 0 && (url.Length > CareerValidator.UrlMax || !Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)))
            e["url"] = ["Must be a full http:// or https:// address."];
        return e;
    }

    // ---------------- helpers ----------------

    /// <summary>Trimmed and cut to the field's limit, so a long LinkedIn text still fits (the review shows the cut text).</summary>
    private static string Fit(string? value, int max = CareerValidator.ShortMax)
    {
        var v = value?.Trim() ?? "";
        return v.Length <= max ? v : v[..(max - 1)].TrimEnd() + "…";
    }

    private static bool Valid(Dictionary<string, string[]> errors, string name, List<string> skipped)
    {
        if (errors.Count == 0) return true;
        skipped.Add($"{(name.Length > 0 ? name : "A row")}: {Reason(errors)}");
        return false;
    }

    private static string Reason(Dictionary<string, string[]> errors) => errors.Keys.First() switch
    {
        "startDate" => "no start date in the export",
        "endDate" => "it ends before it starts",
        "issueDate" => "its date is in the future",
        var field => $"{field} is missing or not valid",
    };

    private static string Name(string title, string company) => string.Join(", ", new[] { title, company }.Where(s => s.Length > 0));

    private static ProposedRow<T> Row<T>(T item, bool exists) => new(exists ? ProposalAction.Same : ProposalAction.New, item);

    internal static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool LanguagesEqual(Language l, LanguageInput i) =>
        l.IsMotherTongue == i.IsMotherTongue && l.Listening == i.Listening && l.Reading == i.Reading
        && l.SpokenInteraction == i.SpokenInteraction && l.SpokenProduction == i.SpokenProduction && l.Writing == i.Writing;

    private static string Describe(Language l)
    {
        if (l.IsMotherTongue) return "Mother tongue";
        var levels = new[] { l.Listening, l.Reading, l.SpokenInteraction, l.SpokenProduction, l.Writing }.Where(x => x is not null).Distinct().ToList();
        return levels.Count == 0 ? "No levels" : string.Join(" / ", levels);
    }

    /// <summary>What the person has now, with the keys that make two rows "the same".</summary>
    private sealed class Existing
    {
        private Profile? _profile;
        private readonly HashSet<string> _experience = [], _education = [], _certifications = [], _projects = [];
        private List<Language> _languages = [];
        private Dictionary<string, LinkStatus> _skills = [];
        private Dictionary<string, string> _aliases = [];

        public static async Task<Existing> LoadAsync(AppDbContext db, Guid userId, CancellationToken ct)
        {
            var e = new Existing { _profile = await db.Profiles.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == userId, ct) };
            foreach (var w in await db.WorkExperiences.Where(w => w.UserId == userId).Select(w => new { w.Company, w.Title, w.StartDate }).ToListAsync(ct))
                e._experience.Add(ExperienceKey(w.Company, w.Title, w.StartDate));
            foreach (var d in await db.Educations.Where(d => d.UserId == userId).Select(d => new { d.Institution, d.Degree }).ToListAsync(ct))
                e._education.Add(Key(d.Institution, d.Degree));
            foreach (var c in await db.Certifications.Where(c => c.UserId == userId).Select(c => new { c.Name, c.Issuer }).ToListAsync(ct))
                e._certifications.Add(Key(c.Name, c.Issuer));
            foreach (var t in await db.Projects.Where(p => p.UserId == userId).Select(p => p.TitleOverride ?? p.GithubRepo!.Name).ToListAsync(ct))
                e._projects.Add(Key(t ?? ""));
            e._languages = await db.Languages.AsNoTracking().Where(l => l.UserId == userId).ToListAsync(ct);

            // The best status a skill has anywhere: confirmed beats waiting beats rejected.
            var statuses = await db.AccountSkills.Where(a => a.UserId == userId).Select(a => new { a.Skill!.Name, a.Status })
                .Concat(db.ProjectSkills.Where(l => l.Project!.UserId == userId).Select(l => new { l.Skill!.Name, l.Status }))
                .ToListAsync(ct);
            int Rank(LinkStatus s) => s switch { LinkStatus.Confirmed => 2, LinkStatus.Suggested => 1, _ => 0 };
            e._skills = statuses.GroupBy(s => SkillCatalog.Normalize(s.Name)).ToDictionary(g => g.Key, g => g.MaxBy(s => Rank(s.Status))!.Status);
            e._aliases = await db.SkillAliases.Select(a => new { a.Alias, a.Skill!.Name })
                .ToDictionaryAsync(a => a.Alias, a => SkillCatalog.Normalize(a.Name), ct);
            return e;
        }

        private static string Key(params string?[] parts) => string.Join("\u001f", parts.Select(p => (p ?? "").Trim().ToLowerInvariant()));
        private static string ExperienceKey(string? company, string? title, DateOnly? start) => Key(company, title, start?.ToString("yyyy-MM"));

        public string Profile(string field) => _profile is null ? "" : field switch
        {
            "fullName" => _profile.FullName, "headline" => _profile.Headline, "summary" => _profile.Summary,
            "location" => _profile.Location, "website" => _profile.Website, "email" => _profile.Email, _ => "",
        };

        public bool HasExperience(ExperienceInput i) => _experience.Contains(ExperienceKey(i.Company, i.Title, i.StartDate));
        public bool HasEducation(EducationInput i) => _education.Contains(Key(i.Institution, i.Degree));
        public bool HasCertification(CertificationInput i) => _certifications.Contains(Key(i.Name, i.Issuer));
        public bool HasProject(string title) => _projects.Contains(Key(title));
        public Language? Language(LanguageInput i) => _languages.FirstOrDefault(l => Same(l.Name, i.Name!));
        /// <summary>The status of this skill anywhere ("reactjs" finds React), or null when the person does not have it.</summary>
        public LinkStatus? Skill(string name)
        {
            var key = SkillCatalog.Normalize(name);
            if (_aliases.TryGetValue(key, out var canonical)) key = canonical;
            return _skills.TryGetValue(key, out var s) ? s : null;
        }

        /// <summary>False when it is already there (also when added earlier in the same import).</summary>
        public bool AddExperience(ExperienceInput i) => _experience.Add(ExperienceKey(i.Company, i.Title, i.StartDate));
        public bool AddEducation(EducationInput i) => _education.Add(Key(i.Institution, i.Degree));
        public bool AddCertification(CertificationInput i) => _certifications.Add(Key(i.Name, i.Issuer));
        public bool AddProject(string title) => _projects.Add(Key(title));
    }
}
