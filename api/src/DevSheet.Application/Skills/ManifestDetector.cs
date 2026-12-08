namespace DevSheet.Application.Skills;

/// <summary>Turns names found in manifests into canonical skill ids through the alias table. Pure logic, no I/O.</summary>
public static class ManifestDetector
{
    public static IReadOnlyCollection<Guid> Detect(IEnumerable<string> names, IReadOnlyDictionary<string, Guid> aliasToSkillId)
    {
        var result = new HashSet<Guid>();
        foreach (var name in names)
            if (aliasToSkillId.TryGetValue(SkillCatalog.Normalize(name), out var skillId))
                result.Add(skillId); // unknown packages are ignored; skills are never created from raw manifest strings
        return result;
    }
}
