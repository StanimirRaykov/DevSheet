import { render, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { MeProvider } from "@/components/me-provider";
import { ToastProvider } from "@/components/ui";
import type { Me } from "@/lib/api";
import type { SendResult } from "@/lib/client";
import type { ImportProposal } from "@/lib/import";
import { ImportView } from "./import-view";

vi.mock("../../../../settings/actions", () => ({ refreshPublicPages: async () => {} }));

const applied: unknown[] = [];
let applyAnswer: () => SendResult<unknown> = () => ok({ profile: 1, experience: 1, education: 0, certifications: 0, languages: 0, projects: 0, skills: 1 });
const ok = <T,>(data: T): SendResult<T> => ({ ok: true, status: 200, data, errors: {}, body: data });

vi.mock("@/lib/client", () => ({
  send: async (_path: string, _method: string, body: unknown) => { applied.push(body); return applyAnswer(); },
}));

const proposal: ImportProposal = {
  source: "linkedin",
  filesRead: ["Profile.csv", "Positions.csv", "Skills.csv"],
  profile: [{ field: "headline", label: "Headline", action: "Replace", proposed: "Backend developer", current: "Student" }],
  experience: [
    { action: "New", item: { company: "Rila Freight", title: "Backend developer", startDate: "2023-02-01", endDate: null, description: null, location: "Sofia" }, current: null },
    { action: "Same", item: { company: "Acme", title: "Intern", startDate: "2021-06-01", endDate: "2021-09-01", description: null, location: null }, current: null },
  ],
  education: [], certifications: [], languages: [], projects: [],
  skills: [{ action: "New", item: "Docker", current: null }, { action: "Same", item: "C#", current: "Confirmed" }],
  skipped: ["Vitosha Labs: no start date in the export"],
};

let uploadReply: () => Response = () => new Response(JSON.stringify(proposal), { status: 200, headers: { "Content-Type": "application/json" } });
const uploads: FormData[] = [];

beforeEach(() => {
  applied.length = 0;
  uploads.length = 0;
  vi.stubGlobal("fetch", async (_url: string, init: RequestInit) => { uploads.push(init.body as FormData); return uploadReply(); });
});
afterEach(() => vi.unstubAllGlobals());

const me: Me = { id: "u1", displayName: "Vera", avatarUrl: null, slug: "vera", isPublished: false, github: null };
const renderView = () => render(<MeProvider me={me}><ToastProvider><ImportView /></ToastProvider></MeProvider>);
const zip = () => new File(["PK"], "Basic_LinkedInDataExport.zip", { type: "application/zip" });

async function review() {
  renderView();
  await userEvent.upload(screen.getByLabelText("LinkedIn export ZIP"), zip());
  await screen.findByRole("heading", { level: 1, name: "Review your LinkedIn data" });
}

describe("ImportView", () => {
  it("says the file is not kept before anything is chosen", () => {
    renderView();
    expect(screen.getByText(/DevSheet does not keep it/)).toBeVisible();
  });

  it("refuses a CSV without uploading it", async () => {
    renderView();
    await userEvent.upload(screen.getByLabelText("LinkedIn export ZIP"), new File(["a,b"], "Positions.csv"), { applyAccept: false });
    expect(await screen.findByRole("alert")).toHaveTextContent(".zip");
    expect(uploads).toHaveLength(0);
  });

  it("shows the API's reason when the file cannot be read", async () => {
    uploadReply = () => new Response(JSON.stringify({ error: "This ZIP has no LinkedIn files in it." }), { status: 400 });
    renderView();
    await userEvent.upload(screen.getByLabelText("LinkedIn export ZIP"), zip());
    expect(await screen.findByRole("alert")).toHaveTextContent("no LinkedIn files");
    uploadReply = () => new Response(JSON.stringify(proposal), { status: 200 });
  });

  it("reviews the export: files read, what changes, what is already there, what was skipped", async () => {
    await review();
    expect(uploads[0].get("file")).toBeInstanceOf(File);
    expect(screen.getByText(/Profile.csv, Positions.csv, Skills.csv/)).toBeVisible();

    expect(screen.getByRole("checkbox", { name: "Import Headline" })).not.toBeChecked(); // replacing is opt-in
    expect(screen.getByText("Student")).toBeVisible(); // what it replaces
    expect(screen.getByRole("checkbox", { name: "Import Backend developer, Rila Freight" })).toBeChecked();
    expect(screen.getByRole("checkbox", { name: "Import Intern, Acme" })).toBeDisabled();
    expect(screen.getByRole("checkbox", { name: "Import C#: Confirmed" })).toBeDisabled();
    expect(screen.getByText("Vitosha Labs: no start date in the export")).toBeVisible();
    expect(screen.getByRole("button", { name: "Import 2 rows" })).toBeEnabled();
  });

  it("imports only the ticked rows and shows what was saved", async () => {
    await review();
    await userEvent.click(screen.getByRole("checkbox", { name: "Import Docker" }));
    await userEvent.click(screen.getByRole("checkbox", { name: "Import Headline" }));
    await userEvent.click(screen.getByRole("button", { name: "Import 2 rows" }));

    expect(applied).toEqual([{
      profile: { headline: "Backend developer" },
      experience: [proposal.experience[0].item],
      education: [], certifications: [], languages: [], projects: [], skills: [],
    }]);
    expect(await screen.findByRole("heading", { level: 1, name: "Import finished" })).toBeVisible();
    expect(screen.getByRole("link", { name: /Skills/ })).toHaveAttribute("href", "/dashboard/skills");
  });

  it("puts a refused row's error on that row and saves nothing", async () => {
    applyAnswer = () => ({ ok: false, status: 400, data: null, errors: { "experience[0].title": ["Must be at most 200 characters."] }, body: null });
    await review();
    await userEvent.click(screen.getByRole("button", { name: "Import 2 rows" }));

    const row = screen.getByRole("checkbox", { name: "Import Backend developer, Rila Freight" }).closest("li")!;
    expect(await within(row).findByText("Must be at most 200 characters.")).toBeVisible();
    expect(screen.getByText(/Nothing was saved/)).toBeVisible();
    expect(screen.getByRole("heading", { level: 1, name: "Review your LinkedIn data" })).toBeVisible();
  });

  it("goes back to choosing a file", async () => {
    await review();
    await userEvent.click(screen.getByRole("button", { name: "Choose another file" }));
    expect(screen.getByRole("heading", { level: 1, name: "Import from LinkedIn" })).toBeVisible();
  });
});
