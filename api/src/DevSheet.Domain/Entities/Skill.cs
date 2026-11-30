namespace DevSheet.Domain.Entities;

public enum LinkStatus { Suggested = 0, Confirmed = 1, Rejected = 2 }

public class Skill
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    /// <summary>Optional ESCO concept URI for canonical mapping (Europass alignment).</summary>
    public string? EscoUri { get; set; }
}

/// <summary>Skill-to-project link. Rejected rows are kept so dismissed suggestions are not re-proposed.</summary>
public class ProjectSkill
{
    public Guid ProjectId { get; set; }
    public Project? Project { get; set; }
    public Guid SkillId { get; set; }
    public Skill? Skill { get; set; }
    public LinkStatus Status { get; set; } = LinkStatus.Suggested;
}

/// <summary>
/// A skill that belongs to the account rather than to a project, for example one listed on LinkedIn. Works like a
/// project link: imported ones arrive Suggested, only Confirmed ones are shown, and Rejected rows are kept so the same
/// skill is not suggested again by the next import.
/// </summary>
public class AccountSkill
{
    public Guid UserId { get; set; }
    public Guid SkillId { get; set; }
    public Skill? Skill { get; set; }
    public LinkStatus Status { get; set; } = LinkStatus.Suggested;
    /// <summary>Where it came from: <see cref="SkillSources"/>.</summary>
    public string Source { get; set; } = SkillSources.Manual;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public static class SkillSources
{
    public const string Manual = "manual";
    public const string LinkedIn = "linkedin";
}

/// <summary>Alternative spelling of a canonical skill. Alias is stored normalized (trimmed, lower-case).</summary>
public class SkillAlias
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SkillId { get; set; }
    public Skill? Skill { get; set; }
    public string Alias { get; set; } = "";
}
