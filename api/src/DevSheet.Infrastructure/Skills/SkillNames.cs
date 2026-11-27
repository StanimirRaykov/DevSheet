using DevSheet.Application.Skills;
using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevSheet.Infrastructure.Skills;

/// <summary>Turns a typed or imported skill name into a Skill row: the catalog one, an existing custom one, or a new one.</summary>
public static class SkillNames
{
    public const int MaxLength = 60;

    /// <summary>Spaces squeezed and trimmed. Throws when empty or longer than <see cref="MaxLength"/>.</summary>
    public static string Clean(string? name)
    {
        var display = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (display.Length == 0) throw new ArgumentException("Skill name is required.", nameof(name));
        if (display.Length > MaxLength) throw new ArgumentException($"Skill name is longer than {MaxLength} characters.", nameof(name));
        return display;
    }

    /// <summary>
    /// Resolves aliases ("ReactJS" -> React) and existing skills case-insensitively; adds a new custom skill (not yet
    /// saved) only when nothing matches. <paramref name="display"/> must already be <see cref="Clean"/>ed.
    /// </summary>
    public static async Task<Skill> FindOrAddAsync(AppDbContext db, string display, CancellationToken ct = default)
    {
        var normalized = SkillCatalog.Normalize(display);
        var skill = await db.SkillAliases.Where(a => a.Alias == normalized).Select(a => a.Skill!).FirstOrDefaultAsync(ct)
                    ?? await db.Skills.FirstOrDefaultAsync(s => s.Name.ToLower() == normalized, ct)
                    // Added earlier in the same unit of work, not saved yet.
                    ?? db.Skills.Local.FirstOrDefault(s => SkillCatalog.Normalize(s.Name) == normalized);
        if (skill is null)
        {
            skill = new Skill { Name = display };
            db.Skills.Add(skill);
        }
        return skill;
    }
}
