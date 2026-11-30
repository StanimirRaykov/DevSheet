using System.Text.Json.Serialization;
using DevSheet.Application.Career;

namespace DevSheet.Application.Import;

/// <summary>What happens to a row if the person keeps it ticked. Sent as "New", "Replace" or "Same".</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProposalAction>))]
public enum ProposalAction
{
    /// <summary>Not in DevSheet yet: it is added.</summary>
    New,
    /// <summary>DevSheet has a different value: it is replaced (Current shows what is there now).</summary>
    Replace,
    /// <summary>Already in DevSheet: nothing to do, shown so the person sees it was recognised.</summary>
    Same,
}

/// <param name="Current">What DevSheet has now, for Replace and Same; null for New.</param>
public record ProposedRow<T>(ProposalAction Action, T Item, string? Current = null);

/// <summary>One profile field from the import. Field is the ProfileInput name: fullName, headline, summary, location, website, email.</summary>
public record ProposedField(string Field, string Label, ProposalAction Action, string Proposed, string Current);

/// <summary>A project without a GitHub repo. It arrives Pending, like a synced one.</summary>
public record ProjectImport(string? Title, string? Description, string? Url);

/// <summary>
/// The review of an import. Nothing is saved when it is made, and the file is not kept: the rows the person keeps
/// come back in <see cref="ImportApply"/>. Built to be reused by other sources than LinkedIn.
/// </summary>
public record ImportProposal(
    string Source,
    IReadOnlyList<string> FilesRead,
    IReadOnlyList<ProposedField> Profile,
    IReadOnlyList<ProposedRow<ExperienceInput>> Experience,
    IReadOnlyList<ProposedRow<EducationInput>> Education,
    IReadOnlyList<ProposedRow<CertificationInput>> Certifications,
    IReadOnlyList<ProposedRow<LanguageInput>> Languages,
    IReadOnlyList<ProposedRow<ProjectImport>> Projects,
    IReadOnlyList<ProposedRow<string>> Skills,
    /// <summary>Rows that cannot be imported as they are, with the reason ("Rila Freight: no start date").</summary>
    IReadOnlyList<string> Skipped);

/// <summary>The rows the person kept. Profile maps a ProposedField.Field to its value.</summary>
public record ImportApply(
    Dictionary<string, string>? Profile,
    List<ExperienceInput>? Experience,
    List<EducationInput>? Education,
    List<CertificationInput>? Certifications,
    List<LanguageInput>? Languages,
    List<ProjectImport>? Projects,
    List<string>? Skills);

/// <summary>How many rows of each kind were saved; rows already in DevSheet are not counted.</summary>
public record ImportResult(int Profile, int Experience, int Education, int Certifications, int Languages, int Projects, int Skills);
