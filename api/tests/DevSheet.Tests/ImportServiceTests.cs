using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DevSheet.Api.Controllers;
using DevSheet.Application.Career;
using DevSheet.Application.Import;
using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.Career;
using DevSheet.Infrastructure.Cv;
using DevSheet.Infrastructure.Import;
using DevSheet.Infrastructure.Skills;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace DevSheet.Tests;

public class ImportServiceTests
{
    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    private static LinkedInExport Fixture() => LinkedInExportReader.Read(LinkedInExportReaderTests.Zip());
    private static ImportService Service(TestDb t) => new(t.Db, new AccountSkillService(t.Db), Clock);

    /// <summary>Everything the review marks New, as the web page sends it back when nothing is unticked.</summary>
    private static ImportApply KeepAllNew(ImportProposal p) => new(
        p.Profile.Where(f => f.Action != ProposalAction.Same).ToDictionary(f => f.Field, f => f.Proposed),
        New(p.Experience), New(p.Education), New(p.Certifications),
        p.Languages.Where(r => r.Action != ProposalAction.Same).Select(r => r.Item).ToList(), New(p.Projects), New(p.Skills));

    private static List<T> New<T>(IEnumerable<ProposedRow<T>> rows) => rows.Where(r => r.Action == ProposalAction.New).Select(r => r.Item).ToList();

    [Fact]
    public async Task For_a_new_account_everything_is_new_and_nothing_is_saved_by_the_review()
    {
        using var t = new TestDb();
        t.SeedSkills();
        var u = t.AddUser("vera");

        var p = await Service(t).ProposeLinkedInAsync(u.Id, Fixture());

        Assert.Equal("linkedin", p.Source);
        Assert.Equal(["fullName", "headline", "summary", "location", "website", "email"], p.Profile.Select(f => f.Field));
        Assert.All(p.Profile, f => Assert.Equal(ProposalAction.New, f.Action));
        Assert.Equal(2, p.Experience.Count);
        Assert.Equal("Plovdiv, Bulgaria", p.Experience[0].Item.Location);
        Assert.Equal(2, p.Education.Count);
        Assert.Equal(2, p.Certifications.Count);
        Assert.Equal([CefrLevel.C1, CefrLevel.C1], new[] { p.Languages[1].Item.Listening, p.Languages[1].Item.Writing });
        Assert.True(p.Languages[0].Item.IsMotherTongue);
        Assert.Equal("Trail maps", p.Projects.Single().Item.Title);
        Assert.Equal(["C#", "reactjs", "Team leadership"], p.Skills.Select(s => s.Item));
        Assert.Empty(p.Skipped);

        Assert.Empty(t.Db.WorkExperiences);
        Assert.Empty(t.Db.Profiles);
        Assert.Empty(t.Db.AccountSkills);
    }

    [Fact]
    public async Task What_is_already_there_is_marked_same_or_replace()
    {
        using var t = new TestDb();
        t.SeedSkills();
        var u = t.AddUser("vera2");
        t.Db.Profiles.Add(new Profile { UserId = u.Id, FullName = "VERA TESTOVA", Headline = "Student" });
        t.Db.WorkExperiences.Add(new WorkExperience { UserId = u.Id, Company = "rila freight", Title = "Backend Developer", StartDate = new(2024, 3, 15) });
        t.Db.Languages.Add(new Language { UserId = u.Id, Name = "English", IsoCode = "en", Listening = CefrLevel.B2 });
        t.Db.AccountSkills.Add(new AccountSkill { UserId = u.Id, SkillId = t.SkillId("Docker"), Status = LinkStatus.Rejected });
        t.Link(t.AddProjectFor(u, "trail maps"), "React", LinkStatus.Confirmed);
        t.Db.SaveChanges();
        var export = Fixture() with { Skills = ["Docker", "reactjs", "Go"] };

        var p = await Service(t).ProposeLinkedInAsync(u.Id, export);

        Assert.Equal(ProposalAction.Same, p.Profile.Single(f => f.Field == "fullName").Action);
        var headline = p.Profile.Single(f => f.Field == "headline");
        Assert.Equal((ProposalAction.Replace, "Student"), (headline.Action, headline.Current));
        Assert.Equal([ProposalAction.Same, ProposalAction.New], p.Experience.Select(r => r.Action));
        var english = p.Languages.Single(r => r.Item.Name == "English");
        Assert.Equal((ProposalAction.Replace, "B2"), (english.Action, english.Current));
        Assert.Equal(ProposalAction.Same, p.Projects.Single().Action);
        Assert.Equal([("Docker", ProposalAction.Same, "Rejected before"), ("reactjs", ProposalAction.Same, "Confirmed"), ("Go", ProposalAction.New, null)],
            p.Skills.Select(s => (s.Item, s.Action, s.Current)));
    }

    [Fact]
    public async Task Rows_that_cannot_be_valid_are_listed_as_skipped_with_the_reason()
    {
        using var t = new TestDb();
        var u = t.AddUser("vera3");
        var export = Fixture() with
        {
            Positions = [new LinkedInPosition("Acme", "Intern", "", null, null, "")],
            Certifications = [new LinkedInCertification("Future cert", "X", new DateOnly(2030, 1, 1), "")],
        };

        var p = await Service(t).ProposeLinkedInAsync(u.Id, export);

        Assert.Empty(p.Experience);
        Assert.Empty(p.Certifications);
        Assert.Equal(["Intern, Acme: no start date in the export", "Future cert: its date is in the future"], p.Skipped);
    }

    [Fact]
    public async Task Applying_saves_the_kept_rows_once_and_a_second_import_adds_nothing()
    {
        using var t = new TestDb();
        t.SeedSkills();
        var u = t.AddUser("vera4");
        var svc = Service(t);

        var first = await svc.ApplyAsync(u.Id, KeepAllNew(await svc.ProposeLinkedInAsync(u.Id, Fixture())), SkillSources.LinkedIn);

        Assert.Equal(Outcome.Ok, first.Outcome);
        Assert.Equal(new ImportResult(6, 2, 2, 2, 4, 1, 3), first.Value);
        var profile = t.Db.Profiles.Single();
        Assert.Equal(("Vera Testova", "vera@example.test", false), (profile.FullName, profile.Email, profile.ShowEmailPublicly));
        var project = t.Db.Projects.Single();
        Assert.Equal((ProjectStatus.Pending, "https://trails.example.test", (Guid?)null), (project.Status, project.Url, project.GithubRepoId));
        Assert.All(t.Db.AccountSkills, a => Assert.Equal((LinkStatus.Suggested, SkillSources.LinkedIn), (a.Status, a.Source)));
        Assert.Contains(t.Db.AccountSkills.Include(a => a.Skill), a => a.Skill!.Name == "React");

        // The same file again: the review marks everything as already there, and applying the old rows adds nothing.
        var again = await svc.ProposeLinkedInAsync(u.Id, Fixture());
        var actions = again.Profile.Select(f => f.Action)
            .Concat(again.Experience.Select(r => r.Action)).Concat(again.Education.Select(r => r.Action))
            .Concat(again.Certifications.Select(r => r.Action)).Concat(again.Languages.Select(r => r.Action))
            .Concat(again.Projects.Select(r => r.Action)).Concat(again.Skills.Select(r => r.Action));
        Assert.All(actions, a => Assert.Equal(ProposalAction.Same, a));
        Assert.Equal(new ImportResult(0, 0, 0, 0, 0, 0, 0), (await svc.ApplyAsync(u.Id, KeepAllNew(again), SkillSources.LinkedIn)).Value);

        // A stale review (made before the first apply, so it still says New) is checked again when applied.
        using var empty = new TestDb();
        empty.SeedSkills();
        var stale = await new ImportService(empty.Db, new AccountSkillService(empty.Db), Clock).ProposeLinkedInAsync(u.Id, Fixture());
        Assert.Equal(new ImportResult(0, 0, 0, 0, 0, 0, 0), (await svc.ApplyAsync(u.Id, KeepAllNew(stale), SkillSources.LinkedIn)).Value);
        Assert.Equal(2, t.Db.WorkExperiences.Count());
    }

    [Fact]
    public async Task One_bad_row_saves_nothing_and_says_which_row()
    {
        using var t = new TestDb();
        var u = t.AddUser("vera5");
        var rows = new ImportApply(
            new() { ["headline"] = "Backend developer" },
            [new ExperienceInput("Acme", "Dev", new(2020, 1, 1), null, ""), new ExperienceInput("Acme", "", null, null, "")],
            null, null, null, [new ProjectImport("x", "", "javascript:alert(1)")], ["C#"]);

        var r = await Service(t).ApplyAsync(u.Id, rows, SkillSources.LinkedIn);

        Assert.Equal(Outcome.Invalid, r.Outcome);
        Assert.Contains("experience[1].title", r.Errors!.Keys);
        Assert.Contains("experience[1].startDate", r.Errors.Keys);
        Assert.Contains("projects[0].url", r.Errors.Keys);
        Assert.Empty(t.Db.WorkExperiences);
        Assert.Empty(t.Db.Profiles);
        Assert.Empty(t.Db.AccountSkills);
    }

    [Fact]
    public async Task Unknown_profile_fields_and_too_many_rows_are_refused()
    {
        using var t = new TestDb();
        var u = t.AddUser("vera6");
        var rows = new ImportApply(new() { ["isPublished"] = "true" }, null, null, null, null, null,
            Enumerable.Range(0, ImportService.MaxRows + 1).Select(i => $"Skill {i}").ToList());

        var r = await Service(t).ApplyAsync(u.Id, rows, SkillSources.LinkedIn);

        Assert.Equal(["profile", "skills"], r.Errors!.Keys.Order());
    }

    [Fact]
    public async Task An_imported_project_made_visible_shows_on_the_public_page_and_cv_without_a_repo()
    {
        using var t = new TestDb();
        var u = t.AddUser("vera7", published: true);
        await Service(t).ApplyAsync(u.Id, new ImportApply(null, null, null, null, null,
            [new ProjectImport("Trail maps", "Offline maps", null)], null), SkillSources.LinkedIn);
        t.Db.Projects.Single().Status = ProjectStatus.Visible;
        t.Db.SaveChanges();

        var ok = Assert.IsType<OkObjectResult>(await new PublicController(t.Db, new CvDataService(t.Db)).Get("vera7"));
        var project = JsonSerializer.SerializeToElement(ok.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("projects")[0];
        var cv = (await new CvDataService(t.Db).BuildAsync(u.Id))!;

        Assert.Equal(("Trail maps", "", 0, "{}"), (project.GetProperty("title").GetString(), project.GetProperty("url").GetString(),
            project.GetProperty("stars").GetInt32(), project.GetProperty("languagesJson").GetString()));
        Assert.Equal("", cv.Projects.Single().Url);
        Assert.NotEmpty(DevSheet.Infrastructure.Cv.ModernCvRenderer.Render(cv));
        Assert.NotEmpty(DevSheet.Infrastructure.Cv.EuropassStyleCvRenderer.Render(cv));
    }
}

public class ImportApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>, IDisposable
{
    private readonly ApiHost _api = new(factory);

    private async Task<User> NewUser(string slug)
    {
        using var db = _api.Db();
        var user = new User { DisplayName = slug, Slug = slug };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private static MultipartFormDataContent Form(Stream file, string name = "Basic_LinkedInDataExport.zip")
    {
        var content = new StreamContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        return new MultipartFormDataContent { { content, "file", name } };
    }

    [Fact]
    public async Task Upload_returns_a_review_then_apply_saves_the_kept_rows()
    {
        var vera = await NewUser("imp-api");
        var client = _api.Client(vera.Id);

        var review = await client.PostAsync("/api/me/import/linkedin", Form(LinkedInExportReaderTests.Zip()));
        Assert.Equal(HttpStatusCode.OK, review.StatusCode);
        var json = await review.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(8, json.GetProperty("filesRead").GetArrayLength());
        Assert.Equal("new", json.GetProperty("experience")[0].GetProperty("action").GetString(), ignoreCase: true);
        using (var db = _api.Db()) Assert.False(await db.WorkExperiences.AnyAsync(w => w.UserId == vera.Id));

        var apply = await client.PostAsJsonAsync("/api/me/import/linkedin/apply", new
        {
            experience = new[] { json.GetProperty("experience")[0].GetProperty("item") },
            skills = new[] { "Team leadership" },
        });
        Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
        var saved = await apply.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((1, 1), (saved.GetProperty("experience").GetInt32(), saved.GetProperty("skills").GetInt32()));
        using (var db = _api.Db()) Assert.Equal("Rila Freight", (await db.WorkExperiences.SingleAsync(w => w.UserId == vera.Id)).Company);
    }

    [Fact]
    public async Task A_bad_file_gets_a_readable_400()
    {
        var client = _api.Client((await NewUser("imp-bad")).Id);

        var notZip = await client.PostAsync("/api/me/import/linkedin", Form(new MemoryStream("hello"u8.ToArray()), "notes.txt"));
        Assert.Equal(HttpStatusCode.BadRequest, notZip.StatusCode);
        Assert.Contains("not a ZIP", (await notZip.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var noFile = await client.PostAsync("/api/me/import/linkedin", new MultipartFormDataContent());
        Assert.Equal(HttpStatusCode.BadRequest, noFile.StatusCode);
    }

    [Fact]
    public async Task Apply_errors_name_the_row()
    {
        var client = _api.Client((await NewUser("imp-err")).Id);

        var r = await client.PostAsJsonAsync("/api/me/import/linkedin/apply", new { education = new[] { new { institution = "" } } });

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("education[0].institution", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Signed_out_is_refused()
    {
        var r = await _api.Client().PostAsync("/api/me/import/linkedin", Form(LinkedInExportReaderTests.Zip()));
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    public void Dispose() => _api.Dispose();
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
