import { PUBLIC_API } from "@/lib/api";
import type { FieldErrors } from "@/lib/client";

/**
 * Import from a file (a LinkedIn data export for now): upload it for a review, tick the rows to keep, then apply.
 * Nothing is saved before apply, and the file is not kept. The types match ImportProposal in the API, which is
 * built for other sources too.
 */

export const MAX_UPLOAD_MB = 10;

export type ProposalAction = "New" | "Replace" | "Same";

export interface ProposedRow<T> {
  action: ProposalAction;
  item: T;
  /** What DevSheet has now, for Replace and Same. */
  current: string | null;
}

export interface ProposedField {
  field: string;
  label: string;
  action: ProposalAction;
  proposed: string;
  current: string;
}

export interface ExperienceImport {
  company: string | null; title: string | null; startDate: string | null; endDate: string | null;
  description: string | null; location: string | null;
}
export interface EducationImport {
  institution: string | null; degree: string | null; startDate: string | null; endDate: string | null; fieldOfStudy: string | null;
}
export interface CertificationImport { name: string | null; issuer: string | null; issueDate: string | null; url: string | null }
export interface LanguageImport {
  name: string | null; isoCode: string | null; isMotherTongue: boolean;
  listening: number | null; reading: number | null; spokenInteraction: number | null;
  spokenProduction: number | null; writing: number | null;
}
export interface ProjectImport { title: string | null; description: string | null; url: string | null }

export interface ImportProposal {
  source: string;
  filesRead: string[];
  profile: ProposedField[];
  experience: ProposedRow<ExperienceImport>[];
  education: ProposedRow<EducationImport>[];
  certifications: ProposedRow<CertificationImport>[];
  languages: ProposedRow<LanguageImport>[];
  projects: ProposedRow<ProjectImport>[];
  skills: ProposedRow<string>[];
  /** Rows that cannot be imported as they are, with the reason. */
  skipped: string[];
}

export type ListSection = "experience" | "education" | "certifications" | "languages" | "projects" | "skills";
export type Section = "profile" | ListSection;
export const LIST_SECTIONS: readonly ListSection[] = ["experience", "education", "certifications", "languages", "projects", "skills"];

export interface ImportApply {
  profile: Record<string, string>;
  experience: ExperienceImport[];
  education: EducationImport[];
  certifications: CertificationImport[];
  languages: LanguageImport[];
  projects: ProjectImport[];
  skills: string[];
}

export interface ImportResult {
  profile: number; experience: number; education: number; certifications: number;
  languages: number; projects: number; skills: number;
}

/** A row's key in the selection: "experience:2", or "profile:headline" for a profile field. */
export const rowKey = (section: Section, id: number | string) => `${section}:${id}`;

const rowsOf = (p: ImportProposal, s: ListSection): ProposedRow<unknown>[] => p[s] as ProposedRow<unknown>[];

/** Contact details are personal: offered, but the person ticks them. */
const ASK_FIRST = new Set(["email", "phone"]);

/**
 * New rows start ticked. Rows that would replace what the person wrote start unticked, and so do contact details.
 * "Same" rows have nothing to do and cannot be ticked.
 */
export function initialSelection(p: ImportProposal): Set<string> {
  const keys = new Set<string>();
  for (const f of p.profile) if (f.action === "New" && !ASK_FIRST.has(f.field)) keys.add(rowKey("profile", f.field));
  for (const s of LIST_SECTIONS) rowsOf(p, s).forEach((r, i) => r.action === "New" && keys.add(rowKey(s, i)));
  return keys;
}

/** The rows that can be ticked in a section, as keys. */
export function selectableKeys(p: ImportProposal, section: Section): string[] {
  if (section === "profile") return p.profile.filter((f) => f.action !== "Same").map((f) => rowKey("profile", f.field));
  return rowsOf(p, section).flatMap((r, i) => (r.action === "Same" ? [] : [rowKey(section, i)]));
}

export interface BuiltApply {
  body: ImportApply;
  /** For an error key like "experience[1].title": the review row it belongs to ("experience:3"). */
  rowOf: (errorKey: string) => string | null;
  count: number;
}

/** The ticked rows as the apply body. The API numbers errors by position in that body, so keep the way back. */
export function buildApply(p: ImportProposal, selected: ReadonlySet<string>): BuiltApply {
  const profile: Record<string, string> = {};
  for (const f of p.profile) if (f.action !== "Same" && selected.has(rowKey("profile", f.field))) profile[f.field] = f.proposed;

  const back: Partial<Record<ListSection, number[]>> = {};
  const pick = <T,>(s: ListSection, rows: ProposedRow<T>[]): T[] => {
    const kept: T[] = [];
    back[s] = [];
    rows.forEach((r, i) => {
      if (r.action !== "Same" && selected.has(rowKey(s, i))) {
        kept.push(r.item);
        back[s]!.push(i);
      }
    });
    return kept;
  };

  const body: ImportApply = {
    profile,
    experience: pick("experience", p.experience),
    education: pick("education", p.education),
    certifications: pick("certifications", p.certifications),
    languages: pick("languages", p.languages),
    projects: pick("projects", p.projects),
    skills: pick("skills", p.skills),
  };

  const rowOf = (errorKey: string): string | null => {
    const list = /^(\w+)\[(\d+)\]/.exec(errorKey);
    if (list && (LIST_SECTIONS as readonly string[]).includes(list[1])) {
      const index = back[list[1] as ListSection]?.[Number(list[2])];
      return index === undefined ? null : rowKey(list[1] as ListSection, index);
    }
    const field = /^profile\.(\w+)$/.exec(errorKey);
    return field ? rowKey("profile", field[1]) : null;
  };

  const count = Object.keys(profile).length + LIST_SECTIONS.reduce((n, s) => n + (body[s] as unknown[]).length, 0);
  return { body, rowOf, count };
}

/** Errors from the apply call, grouped under the review row they belong to. Others go under "form". */
export function errorsByRow(errors: FieldErrors, rowOf: (key: string) => string | null): Record<string, string[]> {
  const out: Record<string, string[]> = {};
  for (const [key, messages] of Object.entries(errors)) {
    const row = rowOf(key) ?? "form";
    (out[row] ??= []).push(...messages);
  }
  return out;
}

/** What the result says: "Added 3 jobs, 1 language and 12 skills." Rows already in DevSheet are not counted. */
export function resultSummary(r: ImportResult): string {
  const parts = [
    plural(r.profile, "profile field"), plural(r.experience, "job"), plural(r.education, "education entry", "education entries"),
    plural(r.certifications, "certification"), plural(r.languages, "language"), plural(r.projects, "project"),
    plural(r.skills, "skill suggestion"),
  ].filter(Boolean) as string[];
  if (parts.length === 0) return "Nothing new was added. Everything you kept was already in DevSheet.";
  const list = parts.length === 1 ? parts[0] : `${parts.slice(0, -1).join(", ")} and ${parts.at(-1)}`;
  return `Saved ${list}.`;
}

function plural(n: number, one: string, many = `${one}s`): string | null {
  return n === 0 ? null : `${n} ${n === 1 ? one : many}`;
}

/** A readable reason to refuse a file before uploading it, or null when it looks fine. */
export function checkFile(file: File): string | null {
  if (!/\.zip$/i.test(file.name)) return "Choose the .zip file LinkedIn sent you, not a single CSV file.";
  if (file.size === 0) return "That file is empty.";
  if (file.size > MAX_UPLOAD_MB * 1024 * 1024) return `The file is larger than ${MAX_UPLOAD_MB} MB. A LinkedIn export is much smaller.`;
  return null;
}

export type UploadAnswer = { ok: true; proposal: ImportProposal } | { ok: false; error: string };

/** Sends the ZIP for a review. Nothing is saved, and the API does not keep the file. */
export async function uploadLinkedIn(file: File): Promise<UploadAnswer> {
  const form = new FormData();
  form.append("file", file);
  let r: Response;
  try {
    r = await fetch(`${PUBLIC_API}/api/me/import/linkedin`, { method: "POST", credentials: "include", body: form });
  } catch {
    return { ok: false, error: "DevSheet could not be reached. Check your connection and try again." };
  }
  let json: unknown = null;
  try { json = await r.json(); } catch { /* empty body */ }
  if (r.ok && json) return { ok: true, proposal: json as ImportProposal };
  if (r.status === 413) return { ok: false, error: `The file is larger than ${MAX_UPLOAD_MB} MB. A LinkedIn export is much smaller.` };
  const error = json && typeof json === "object" && "error" in json && typeof json.error === "string" ? json.error : null;
  return { ok: false, error: error ?? "The file could not be read. Try again in a moment." };
}
