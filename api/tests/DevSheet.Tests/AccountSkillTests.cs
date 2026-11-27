using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DevSheet.Api.Controllers;
using DevSheet.Domain.Entities;
using DevSheet.Infrastructure.Cv;
using DevSheet.Infrastructure.Skills;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace DevSheet.Tests;

/// <summary>Skills that belong to the person, not to a project: added by hand or suggested by an import.</summary>
public class AccountSkillServiceTests
{
    [Fact]
    public async Task Suggestions_resolve_aliases_skip_known_skills_and_never_bring_back_a_rejected_one()
    {
        using var t = new TestDb();
        t.SeedSkills();
        var u = t.AddUser("ana");
        t.Db.AccountSkills.Add(new AccountSkill { UserId = u.Id, SkillId = t.SkillId("Docker"), Status = LinkStatus.Rejected });
        t.Db.AccountSkills.Add(new AccountSkill { UserId = u.Id, SkillId = t.SkillId("C#"), Status = LinkStatus.Confirmed });
        t.Db.SaveChanges();
        var svc = new AccountSkillService(t.Db);

        var added = await svc.SuggestAsync(u.Id, ["reactjs", "Docker", "c#", "  Team   leadership ", "team leadership", "", new string('x', 61)], SkillSources.LinkedIn);

        Assert.Equal(["React", "Team leadership"], added);
        var rows = await t.Db.AccountSkills.Include(a => a.Skill).Where(a => a.UserId == u.Id).ToListAsync();
        Assert.Equal(LinkStatus.Rejected, rows.Single(r => r.Skill!.Name == "Docker").Status);
        Assert.Equal(LinkStatus.Confirmed, rows.Single(r => r.Skill!.Name == "C#").Status);
        Assert.All(rows.Where(r => r.Status == LinkStatus.Suggested), r => Assert.Equal(SkillSources.LinkedIn, r.Source));

        // A second import of the same file adds nothing.
        Assert.Empty(await svc.SuggestAsync(u.Id, ["React", "Team Leadership"], SkillSources.LinkedIn));
        Assert.Single(t.Db.Skills.Where(s => s.Name == "Team leadership"));
    }

    [Fact]
    public async Task Adding_by_hand_confirms_even_a_rejected_skill()
    {
        using var t = new TestDb();
        t.SeedSkills();
        var u = t.AddUser("bea");
        t.Db.AccountSkills.Add(new AccountSkill { UserId = u.Id, SkillId = t.SkillId("Docker"), Status = LinkStatus.Rejected });
        t.Db.SaveChanges();

        var result = await new AccountSkillService(t.Db).AddAsync(u.Id, "docker");

        Assert.Equal(("Docker", LinkStatus.Confirmed), (result.Name, result.Status));
        Assert.Equal(LinkStatus.Confirmed, t.Db.AccountSkills.Single().Status);
        await Assert.ThrowsAsync<ArgumentException>(() => new AccountSkillService(t.Db).AddAsync(u.Id, " "));
    }

    [Fact]
    public void Confirmed_account_skills_reach_the_public_page_and_the_cv_but_suggested_and_rejected_do_not()
    {
        using var t = new TestDb();
        t.SeedSkills();
        var u = t.AddUser("cvet", published: true);
        t.Link(t.AddProjectFor(u, "shown"), "C#", LinkStatus.Confirmed);
        t.Db.AccountSkills.AddRange(
            new AccountSkill { UserId = u.Id, SkillId = t.SkillId("C#"), Status = LinkStatus.Confirmed },
            new AccountSkill { UserId = u.Id, SkillId = t.SkillId("Docker"), Status = LinkStatus.Confirmed },
            new AccountSkill { UserId = u.Id, SkillId = t.SkillId("Python"), Status = LinkStatus.Suggested },
            new AccountSkill { UserId = u.Id, SkillId = t.SkillId("Go"), Status = LinkStatus.Rejected });
        t.Db.SaveChanges();

        var ok = Assert.IsType<OkObjectResult>(new PublicController(t.Db, new CvDataService(t.Db)).Get("cvet").GetAwaiter().GetResult());
        var skills = JsonSerializer.SerializeToElement(ok.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("skills");
        var cv = new CvDataService(t.Db).BuildAsync(u.Id, forVisitor: true).GetAwaiter().GetResult()!;

        Assert.Equal(["C#", "Docker"], skills.EnumerateArray().Select(s => s.GetProperty("name").GetString()));
        Assert.Equal(["shown"], skills[0].GetProperty("projects").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal(0, skills[1].GetProperty("projects").GetArrayLength());
        Assert.Equal(["C#", "Docker"], cv.Skills);
    }
}

public class AccountSkillApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>, IDisposable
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

    private async Task<LinkStatus> StatusOf(Guid userId, Guid skillId)
    {
        using var db = _api.Db();
        return (await db.AccountSkills.SingleAsync(a => a.UserId == userId && a.SkillId == skillId)).Status;
    }

    [Fact]
    public async Task Add_list_reject_and_put_back_an_account_skill()
    {
        var ana = await NewUser("acc-skill");
        var client = _api.Client(ana.Id);

        var added = await client.PostAsJsonAsync("/api/me/account-skills", new { name = "Kubernetes-acc" });
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var skillId = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("skillId").GetGuid();

        var list = await client.GetFromJsonAsync<JsonElement>("/api/me/skill-links");
        var entry = list.EnumerateArray().Single(s => s.GetProperty("skillId").GetGuid() == skillId);
        Assert.Equal(0, entry.GetProperty("projects").GetArrayLength());
        Assert.Equal(1, entry.GetProperty("account").GetProperty("status").GetInt32());
        Assert.Equal("manual", entry.GetProperty("account").GetProperty("source").GetString());

        var links = new[] { new { projectId = (Guid?)null, skillId } };
        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync("/api/me/skill-links", new { links, status = 2 })).StatusCode);
        Assert.Equal(LinkStatus.Rejected, await StatusOf(ana.Id, skillId));
        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync("/api/me/skill-links", new { links, status = 0 })).StatusCode);
        Assert.Equal(LinkStatus.Suggested, await StatusOf(ana.Id, skillId));

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/me/account-skills", new { name = "" })).StatusCode);
    }

    [Fact]
    public async Task Someone_elses_account_skill_cannot_be_changed()
    {
        var ana = await NewUser("acc-own");
        var bob = await NewUser("acc-other");
        var added = await _api.Client(bob.Id).PostAsJsonAsync("/api/me/account-skills", new { name = "Erlang-acc" });
        var skillId = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("skillId").GetGuid();

        var r = await _api.Client(ana.Id).PatchAsJsonAsync("/api/me/skill-links",
            new { links = new[] { new { projectId = (Guid?)null, skillId } }, status = 2 });

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal(LinkStatus.Confirmed, await StatusOf(bob.Id, skillId));
    }

    [Fact]
    public async Task The_overview_counts_account_skills_once()
    {
        var ana = await NewUser("acc-sum");
        var client = _api.Client(ana.Id);
        await client.PostAsJsonAsync("/api/me/account-skills", new { name = "Terraform-acc" });

        var summary = await client.GetFromJsonAsync<JsonElement>("/api/me/summary");

        Assert.Equal(1, summary.GetProperty("confirmedSkills").GetInt32());
    }

    public void Dispose() => _api.Dispose();
}
