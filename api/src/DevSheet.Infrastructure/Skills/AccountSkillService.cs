using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevSheet.Infrastructure.Skills;

/// <summary>
/// Skills that belong to the person rather than to a project: added by hand, or suggested by an import. Like project
/// links they are Suggested until confirmed, and a Rejected row stays so the same skill is never suggested again.
/// </summary>
public class AccountSkillService(AppDbContext db)
{
    /// <summary>Adds a skill by name as Confirmed (also when it was suggested or rejected before).</summary>
    public async Task<SkillLinkDto> AddAsync(Guid userId, string name, CancellationToken ct = default)
    {
        var skill = await SkillNames.FindOrAddAsync(db, SkillNames.Clean(name), ct);
        var row = await db.AccountSkills.FirstOrDefaultAsync(a => a.UserId == userId && a.SkillId == skill.Id, ct);
        if (row is null) db.AccountSkills.Add(row = new AccountSkill { UserId = userId, SkillId = skill.Id, Source = SkillSources.Manual });
        row.Status = LinkStatus.Confirmed; // the user explicitly added it
        await db.SaveChangesAsync(ct);
        return new SkillLinkDto(skill.Id, skill.Name, row.Status);
    }

    /// <summary>
    /// Suggests skills from an import. Names that are blank or too long are skipped, and so is any skill the person
    /// already has as an account skill in any status: confirmed stays confirmed, rejected is not proposed again.
    /// Returns the names that became new suggestions.
    /// </summary>
    public async Task<IReadOnlyList<string>> SuggestAsync(Guid userId, IEnumerable<string> names, string source, CancellationToken ct = default)
    {
        var existing = (await db.AccountSkills.Where(a => a.UserId == userId).Select(a => a.SkillId).ToListAsync(ct)).ToHashSet();
        var added = new List<string>();
        foreach (var name in names)
        {
            string display;
            try { display = SkillNames.Clean(name); }
            catch (ArgumentException) { continue; }

            var skill = await SkillNames.FindOrAddAsync(db, display, ct);
            if (!existing.Add(skill.Id)) continue;
            db.AccountSkills.Add(new AccountSkill { UserId = userId, SkillId = skill.Id, Status = LinkStatus.Suggested, Source = source });
            added.Add(skill.Name);
        }
        await db.SaveChangesAsync(ct);
        return added;
    }
}
