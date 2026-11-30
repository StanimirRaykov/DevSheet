import { describe, expect, it } from "vitest";
import { buildApply, checkFile, errorsByRow, initialSelection, resultSummary, rowKey, selectableKeys, type ImportProposal } from "./import";

const job = (company: string) => ({ company, title: "Developer", startDate: "2022-01-01", endDate: null, description: null, location: null });

const proposal: ImportProposal = {
  source: "linkedin",
  filesRead: ["Profile.csv", "Positions.csv", "Skills.csv"],
  profile: [
    { field: "headline", label: "Headline", action: "Replace", proposed: "Backend developer", current: "Student" },
    { field: "fullName", label: "Name", action: "Same", proposed: "Vera Testova", current: "Vera Testova" },
    { field: "email", label: "Email", action: "New", proposed: "vera@example.test", current: "" },
    { field: "summary", label: "Summary", action: "New", proposed: "I build APIs.", current: "" },
  ],
  experience: [
    { action: "Same", item: job("Rila Freight"), current: null },
    { action: "New", item: job("Acme"), current: null },
    { action: "New", item: job("Vitosha Labs"), current: null },
  ],
  education: [],
  certifications: [],
  languages: [],
  projects: [],
  skills: [
    { action: "New", item: "Docker", current: null },
    { action: "Same", item: "C#", current: "Confirmed" },
  ],
  skipped: ["Intern, Acme: no start date in the export"],
};

describe("import selection", () => {
  it("ticks new rows, but not replacements, contact details or Same rows", () => {
    expect([...initialSelection(proposal)].sort()).toEqual(
      ["experience:1", "experience:2", "profile:summary", "skills:0"].sort(),
    );
    expect(selectableKeys(proposal, "experience")).toEqual(["experience:1", "experience:2"]);
    expect(selectableKeys(proposal, "profile")).toEqual(["profile:headline", "profile:email", "profile:summary"]);
  });

  it("sends only the ticked rows, and leaves Same rows out even when ticked", () => {
    const { body, count } = buildApply(proposal, new Set([rowKey("experience", 0), rowKey("experience", 2), rowKey("profile", "headline")]));
    expect(body.profile).toEqual({ headline: "Backend developer" });
    expect(body.experience.map((x) => x.company)).toEqual(["Vitosha Labs"]);
    expect(body.skills).toEqual([]);
    expect(count).toBe(2);
  });

  it("maps an error back to the review row it came from", () => {
    const { rowOf } = buildApply(proposal, new Set(["experience:2", "skills:0"]));
    // experience[0] in the body is review row 2, because row 1 was not ticked.
    expect(rowOf("experience[0].title")).toBe("experience:2");
    expect(rowOf("skills[0].name")).toBe("skills:0");
    expect(rowOf("profile.website")).toBe("profile:website");
    expect(rowOf("experience[5].title")).toBeNull();

    expect(errorsByRow({ "experience[0].title": ["Too long."], profile: ["Unknown fields: x."] }, rowOf)).toEqual({
      "experience:2": ["Too long."],
      form: ["Unknown fields: x."],
    });
  });
});

describe("resultSummary", () => {
  it("lists what was saved in words", () => {
    expect(resultSummary({ profile: 0, experience: 2, education: 1, certifications: 0, languages: 1, projects: 0, skills: 12 }))
      .toBe("Saved 2 jobs, 1 education entry, 1 language and 12 skill suggestions.");
  });

  it("says so when nothing was new", () => {
    expect(resultSummary({ profile: 0, experience: 0, education: 0, certifications: 0, languages: 0, projects: 0, skills: 0 }))
      .toMatch(/Nothing new/);
  });
});

describe("checkFile", () => {
  const file = (name: string, size: number) => new File([new Uint8Array(size)], name);

  it("takes a ZIP up to 10 MB", () => expect(checkFile(file("Basic_LinkedInDataExport.zip", 2048))).toBeNull());
  it("refuses a single CSV", () => expect(checkFile(file("Positions.csv", 10))).toMatch(/\.zip/));
  it("refuses an empty file", () => expect(checkFile(file("export.zip", 0))).toMatch(/empty/));
  it("refuses a file over 10 MB", () => expect(checkFile(file("export.zip", 10 * 1024 * 1024 + 1))).toMatch(/10 MB/));
});
