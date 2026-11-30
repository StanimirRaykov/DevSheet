using DevSheet.Application.Import;
using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.Career;
using DevSheet.Infrastructure.Import;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DevSheet.Api.Controllers;

/// <summary>
/// Import from a LinkedIn data export in two calls. The upload returns a review and saves nothing; the file is read in
/// memory and thrown away. The person then sends back the rows they kept, and only those are saved.
/// </summary>
[ApiController, Route("api/me/import"), Authorize]
public class ImportController(ImportService imports) : ControllerBase
{
    private Guid Uid => Guid.Parse(User.FindFirst(ExternalAuth.UserIdClaim)!.Value);

    /// <summary>Multipart form with one field, "file": the ZIP. 400 with a readable error when it cannot be used.</summary>
    [HttpPost("linkedin")]
    [RequestSizeLimit(ImportFiles.MaxUploadBytes + 64 * 1024)] // the file plus the form around it
    [RequestFormLimits(MultipartBodyLengthLimit = ImportFiles.MaxUploadBytes + 64 * 1024)]
    public async Task<IActionResult> ReviewLinkedIn(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return BadRequest(new { error = "Choose the ZIP file from LinkedIn." });
        if (file.Length > ImportFiles.MaxUploadBytes)
            return BadRequest(new { error = $"The file is larger than {ImportFiles.MaxUploadBytes / 1024 / 1024} MB. A LinkedIn export is much smaller." });

        using var memory = new MemoryStream();
        await file.CopyToAsync(memory, ct);
        memory.Position = 0;
        try
        {
            var export = LinkedInExportReader.Read(memory);
            return Ok(await imports.ProposeLinkedInAsync(Uid, export, ct));
        }
        catch (ImportFileException e)
        {
            return BadRequest(new { error = e.Message });
        }
    }

    /// <summary>Saves the kept rows. 400 with per-row errors ("experience[2].title") and nothing saved when any row fails.</summary>
    [HttpPost("linkedin/apply")]
    public async Task<IActionResult> ApplyLinkedIn(ImportApply rows, CancellationToken ct)
    {
        var result = await imports.ApplyAsync(Uid, rows, SkillSources.LinkedIn, ct);
        return result.Outcome == Outcome.Ok ? Ok(result.Value) : BadRequest(new { errors = result.Errors });
    }
}
