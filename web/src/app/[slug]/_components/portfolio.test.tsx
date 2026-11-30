import { render, screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import type { PublicPortfolio } from "@/lib/api";
import { Portfolio } from "./portfolio";

const base: PublicPortfolio = {
  displayName: "ana",
  avatarUrl: null,
  githubLogin: "ana-gh",
  slug: "ana-petrova",
  cvDownload: false,
  profile: { fullName: "Ana Petrova", headline: "Backend developer", summary: "I build APIs.", location: null, email: null, website: null, phone: null },
  projects: [
    { title: "ledger-api", description: "Bookkeeping API", url: "https://github.com/ana/ledger-api", stars: 14, languagesJson: '{"C#":90,"PLpgSQL":10}', skills: ["C#"] },
    { title: "trail-maps", description: null, url: "https://github.com/ana/trail-maps", stars: 0, languagesJson: '{"TypeScript":1}', skills: ["TypeScript"] },
  ],
  skills: [
    { name: "C#", category: "Languages", projects: ["ledger-api"] },
    { name: "TypeScript", category: "Languages", projects: ["trail-maps"] },
  ],
  experience: [{ company: "Rila Freight", title: "Backend developer", location: "", startDate: "2024-03-01", endDate: null, description: "" }],
  education: [],
  languages: [{ name: "English", isMotherTongue: false, listening: 5, reading: 5, spokenInteraction: 5, spokenProduction: 5, writing: 5 }],
  certifications: [],
};

describe("Portfolio", () => {
  it("shows no email or location when the API leaves them out", () => {
    render(<Portfolio data={base} />);
    expect(screen.getByRole("heading", { level: 1, name: "Ana Petrova" })).toBeVisible();
    expect(screen.queryByRole("link", { name: /@/ })).toBeNull();
    expect(screen.getByRole("link", { name: "github.com/ana-gh" })).toHaveAttribute("href", "https://github.com/ana-gh");
  });

  it("shows email, location and website when the owner allows them", () => {
    render(<Portfolio data={{ ...base, profile: { ...base.profile!, email: "ana@example.com", location: "Plovdiv", website: "https://www.ana.dev/" } }} />);
    expect(screen.getByRole("link", { name: "ana@example.com" })).toHaveAttribute("href", "mailto:ana@example.com");
    expect(screen.getByText("Plovdiv")).toBeVisible();
    expect(screen.getByRole("link", { name: "ana.dev" })).toHaveAttribute("href", "https://www.ana.dev/");
  });

  it("links the phone for calling when the owner shows it", () => {
    render(<Portfolio data={{ ...base, profile: { ...base.profile!, phone: "+359 88 123 4567" } }} />);
    expect(screen.getByRole("link", { name: "+359 88 123 4567" })).toHaveAttribute("href", "tel:+359881234567");
  });

  it("offers the CV only when the owner turned the download on", () => {
    const { unmount } = render(<Portfolio data={base} />);
    expect(screen.queryByRole("link", { name: "Download CV" })).toBeNull();
    unmount();

    render(<Portfolio data={{ ...base, cvDownload: true }} />);
    expect(screen.getByRole("link", { name: "Download CV" })).toHaveAttribute("href", expect.stringContaining("/api/public/ana-petrova/cv.pdf"));
  });

  it("shows an imported project without a link as plain text", () => {
    const thesis = { title: "Thesis tracker", description: "Kept on a USB stick", url: "", stars: 0, languagesJson: "{}", skills: [] };
    render(<Portfolio data={{ ...base, projects: [...base.projects, thesis] }} />);
    expect(screen.getByText("Thesis tracker")).toBeVisible();
    expect(screen.queryByRole("link", { name: "Thesis tracker" })).toBeNull();
    expect(screen.getByRole("link", { name: "ledger-api" })).toHaveAttribute("href", "https://github.com/ana/ledger-api");
  });

  it("names the projects each skill was used in, for screen readers", () => {
    render(<Portfolio data={base} />);
    const skills = screen.getByRole("region", { name: "Skills" });
    expect(within(skills).getByText(/used in ledger-api/)).toBeInTheDocument();
  });

  it("shows where a job was and what was studied", () => {
    render(<Portfolio data={{
      ...base,
      experience: [{ ...base.experience[0], location: "Plovdiv" }],
      education: [{ institution: "Technical University of Sofia", degree: "BSc", fieldOfStudy: "Computer Science", startDate: null, endDate: null }],
    }} />);
    expect(within(screen.getByRole("region", { name: "Experience" })).getByText(/^Plovdiv, /)).toBeVisible();
    expect(within(screen.getByRole("region", { name: "Education" })).getByRole("heading", { name: "BSc, Computer Science, Technical University of Sofia" })).toBeVisible();
  });

  it("lists a general skill with no project behind it", () => {
    render(<Portfolio data={{ ...base, skills: [...base.skills, { name: "Team leadership", category: "Other", projects: [] }] }} />);
    const row = within(screen.getByRole("region", { name: "Skills" })).getByText("Team leadership").closest("li")!;
    expect(row).not.toHaveAttribute("title");
    expect(row).not.toHaveTextContent("used in");
  });

  it("leaves out sections with nothing in them and shows CEFR levels", () => {
    render(<Portfolio data={base} />);
    expect(screen.queryByRole("region", { name: "Education" })).toBeNull();
    expect(within(screen.getByRole("region", { name: "Languages" })).getByText("C1")).toBeVisible();
  });
});
