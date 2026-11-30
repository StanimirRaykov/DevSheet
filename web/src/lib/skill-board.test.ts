import { describe, expect, it } from "vitest";
import type { LinkStatus, ProjectStatus, SkillSummary } from "@/lib/api";
import { groupByStatus, linksOf, skillBoard, statusesOf, suggestionsByProject, withLinkStatuses } from "@/lib/skills";

const link = (projectId: string, status: LinkStatus, projectStatus: ProjectStatus = 1) =>
  ({ projectId, projectTitle: projectId, projectStatus, status });
const skill = (name: string, category: string, projects: ReturnType<typeof link>[]): SkillSummary =>
  ({ skillId: name, name, category, projects });

const skills = [
  skill("C#", "Languages", [link("api", 1), link("cli", 1), link("draft", 1, 0)]),
  skill("Docker", "Tools", [link("api", 0), link("cli", 0)]),
  skill("Go", "Languages", [link("cli", 2)]),
  skill("PostgreSQL", "Databases", [link("api", 1), link("old", 0, 2)]),
  skill("React", "Frameworks and platforms", [link("web", 1, 2)]),
  skill("Rust", "Languages", [link("api", 2), link("cli", 1)]),
];

describe("skillBoard", () => {
  const board = skillBoard(skills);

  it("queues skills with links still suggested, with only those projects", () => {
    expect(board.suggestions.map((s) => [s.name, s.projects.map((p) => p.title), s.alreadyConfirmed])).toEqual([
      ["Docker", ["api", "cli"], false],
      ["PostgreSQL", ["old"], true],
    ]);
  });

  it("groups confirmed skills by category in page order, most projects on the page first", () => {
    expect(board.confirmed.map((g) => [g.category, g.skills.map((s) => s.name)])).toEqual([
      ["Languages", ["C#", "Rust"]],
      ["Frameworks and platforms", ["React"]],
      ["Databases", ["PostgreSQL"]],
    ]);
  });

  it("counts only visible projects as on the page, like the public page", () => {
    const csharp = board.confirmed[0].skills[0];
    expect(csharp.onPage).toEqual(["api", "cli"]);
    expect(csharp.offPage).toEqual(["draft"]);
    expect(board.confirmed[1].skills[0]).toMatchObject({ onPage: [], offPage: ["web"] });
  });

  it("lists a skill as rejected only when it was rejected everywhere", () => {
    expect(board.rejected.map((r) => r.name)).toEqual(["Go"]);
  });

  it("handles no skills", () => expect(skillBoard([])).toEqual({ suggestions: [], confirmed: [], rejected: [] }));
});

describe("suggestionsByProject", () => {
  it("lists projects with waiting suggestions, most first", () => {
    const byProject = suggestionsByProject(skillBoard(skills).suggestions);
    expect(byProject.map((p) => [p.title, p.links.length])).toEqual([["api", 1], ["cli", 1], ["old", 1]]);
    expect(byProject[0].links).toEqual([{ projectId: "api", skillId: "Docker" }]);
  });
});

describe("statuses for undo", () => {
  it("changes links and puts them back exactly", () => {
    const links = [...linksOf(skillBoard(skills).suggestions[0]), { projectId: "cli", skillId: "Go" }];
    const before = statusesOf(skills, links);
    expect([...before.values()]).toEqual([0, 0, 2]);

    const changed = withLinkStatuses(skills, new Map(links.map((l) => [`${l.projectId}:${l.skillId}`, 1 as LinkStatus])));
    expect(skillBoard(changed).suggestions.map((s) => s.name)).toEqual(["PostgreSQL"]);
    expect(withLinkStatuses(changed, before)).toEqual(skills);
  });

  it("groups changes into one request per status", () => {
    const groups = groupByStatus(new Map<string, LinkStatus>([["api:Docker", 0], ["cli:Go", 2], ["cli:Docker", 0]]));
    expect(groups).toEqual([
      [0, [{ projectId: "api", skillId: "Docker" }, { projectId: "cli", skillId: "Docker" }]],
      [2, [{ projectId: "cli", skillId: "Go" }]],
    ]);
  });
});

describe("account skills", () => {
  const withAccount = (name: string, status: LinkStatus, projects: ReturnType<typeof link>[] = []): SkillSummary =>
    ({ ...skill(name, "Other", projects), account: { status, source: "linkedin" } });
  const list = [
    withAccount("Team leadership", 0),
    withAccount("Kubernetes", 1),
    withAccount("Go", 0, [link("cli", 1)]),
    withAccount("COBOL", 2),
    withAccount("Docker", 2, [link("api", 0)]),
  ];
  const board = skillBoard(list);

  it("queues an imported suggestion with its source and its account link", () => {
    const leadership = board.suggestions.find((s) => s.name === "Team leadership")!;
    expect(leadership).toMatchObject({ fromAccount: "linkedin", projects: [], alreadyConfirmed: false });
    expect(linksOf(leadership)).toEqual([{ projectId: null, skillId: "Team leadership" }]);
    expect(board.suggestions.find((s) => s.name === "Go")).toMatchObject({ alreadyConfirmed: true });
  });

  it("shows a confirmed account skill as general, with no projects needed", () => {
    expect(board.confirmed[0].skills.find((s) => s.name === "Kubernetes")).toMatchObject({
      general: true, onPage: [], links: [{ projectId: null, skillId: "Kubernetes" }],
    });
  });

  it("lists as rejected only what is rejected everywhere, account included", () => {
    expect(board.rejected.map((r) => [r.name, r.links])).toEqual([["COBOL", [{ projectId: null, skillId: "COBOL" }]]]);
    // Docker is rejected on the account but still suggested on a project.
    expect(board.suggestions.map((s) => s.name)).toContain("Docker");
  });

  it("changes the account link and puts it back for undo", () => {
    const links = linksOf(board.suggestions.find((s) => s.name === "Team leadership")!);
    const before = statusesOf(list, links);
    expect([...before]).toEqual([["account:Team leadership", 0]]);
    const changed = withLinkStatuses(list, new Map([["account:Team leadership", 1 as LinkStatus]]));
    expect(changed[0].account?.status).toBe(1);
    expect(withLinkStatuses(changed, before)).toEqual(list);
    expect(groupByStatus(before)).toEqual([[0, [{ projectId: null, skillId: "Team leadership" }]]]);
  });
});
