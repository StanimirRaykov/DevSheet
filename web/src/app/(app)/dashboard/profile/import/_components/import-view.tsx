"use client";

import { FileArchive, Upload } from "lucide-react";
import Link from "next/link";
import { useEffect, useRef, useState, type DragEvent, type ReactNode } from "react";
import { useMe } from "@/components/me-provider";
import { Badge, Button, Panel, buttonClasses, cn, useToast } from "@/components/ui";
import { send } from "@/lib/client";
import { summarizeLevels } from "@/lib/cefr";
import { formatMonth, formatRange } from "@/lib/dates";
import {
  MAX_UPLOAD_MB, buildApply, checkFile, errorsByRow, initialSelection, resultSummary, rowKey, selectableKeys, uploadLinkedIn,
  type ImportProposal, type ImportResult, type ProposalAction, type ProposedRow, type Section,
} from "@/lib/import";
import { refreshPublicPages } from "../../../../settings/actions";

type Stage =
  | { name: "pick"; error: string | null }
  | { name: "reading"; fileName: string }
  | { name: "review"; proposal: ImportProposal }
  | { name: "done"; result: ImportResult };

/**
 * Import from a LinkedIn data export: choose the ZIP, review what it holds, keep the rows you want, save.
 * The file is read once on the server to build the review and is not kept; nothing is saved before "Import".
 */
export function ImportView() {
  const [stage, setStage] = useState<Stage>({ name: "pick", error: null });
  const heading = useRef<HTMLHeadingElement>(null);

  // Each stage swaps most of the page: move focus to the heading so screen readers hear the change.
  useEffect(() => { if (stage.name !== "reading") heading.current?.focus(); }, [stage.name]);

  async function read(file: File) {
    const refused = checkFile(file);
    if (refused) return setStage({ name: "pick", error: refused });
    setStage({ name: "reading", fileName: file.name });
    const answer = await uploadLinkedIn(file);
    setStage(answer.ok ? { name: "review", proposal: answer.proposal } : { name: "pick", error: answer.error });
  }

  const title = stage.name === "review" ? "Review your LinkedIn data" : stage.name === "done" ? "Import finished" : "Import from LinkedIn";

  return (
    <div className="flex flex-col gap-8">
      <header className="flex max-w-prose flex-col gap-2">
        <Link href="/dashboard/profile" className="text-sm text-graphite hover:text-ink hover:underline">Profile</Link>
        <h1 ref={heading} tabIndex={-1} className="font-serif text-title font-semibold text-ink outline-none">{title}</h1>
      </header>

      {(stage.name === "pick" || stage.name === "reading") && (
        <PickFile error={stage.name === "pick" ? stage.error : null} reading={stage.name === "reading" ? stage.fileName : null} onFile={read} />
      )}
      {stage.name === "review" && (
        <Review
          proposal={stage.proposal}
          onCancel={() => setStage({ name: "pick", error: null })}
          onDone={(result) => setStage({ name: "done", result })}
        />
      )}
      {stage.name === "done" && <Done result={stage.result} onAgain={() => setStage({ name: "pick", error: null })} />}
    </div>
  );
}

// ---------------- 1. choose the file ----------------

function PickFile({ error, reading, onFile }: { error: string | null; reading: string | null; onFile: (file: File) => void }) {
  const input = useRef<HTMLInputElement>(null);
  const [over, setOver] = useState(false);

  function drop(e: DragEvent) {
    e.preventDefault();
    setOver(false);
    const file = e.dataTransfer.files[0];
    if (file && !reading) onFile(file);
  }

  return (
    <div className="flex max-w-2xl flex-col gap-6">
      <p className="text-graphite">
        Bring in your jobs, education, certifications, languages, projects and skills from LinkedIn. You see everything
        first and choose what to keep. Nothing changes until you press Import.
      </p>

      <ol className="flex list-decimal flex-col gap-2 pl-5 text-sm text-ink marker:text-graphite">
        <li>
          On LinkedIn, open <strong className="font-medium">Settings &amp; Privacy</strong>, then{" "}
          <strong className="font-medium">Data privacy</strong>, then <strong className="font-medium">Get a copy of your data</strong>.
        </li>
        <li>Request the archive. LinkedIn emails you a link when it is ready, often within 10 minutes for a smaller one.</li>
        <li>Download the ZIP and choose it here. Don&apos;t unzip it.</li>
      </ol>

      <div
        onDragOver={(e) => { e.preventDefault(); setOver(true); }}
        onDragLeave={() => setOver(false)}
        onDrop={drop}
        className={cn(
          "flex flex-col items-start gap-4 rounded-panel border border-dashed px-6 py-8 transition-colors sm:flex-row sm:items-center",
          over ? "border-accent bg-accent-soft/40" : "border-rule-strong",
        )}
      >
        <FileArchive aria-hidden size={28} className="shrink-0 text-graphite" />
        <div className="flex flex-1 flex-col gap-0.5">
          <p className="font-medium text-ink">{reading ? `Reading ${reading}…` : "Drop the ZIP here, or choose it"}</p>
          <p className="text-sm text-graphite">At most {MAX_UPLOAD_MB} MB. Only the CSV files DevSheet needs are read.</p>
        </div>
        <input
          ref={input}
          type="file"
          accept=".zip,application/zip"
          aria-label="LinkedIn export ZIP"
          className="sr-only"
          onChange={(e) => { const f = e.target.files?.[0]; e.target.value = ""; if (f) onFile(f); }}
        />
        <Button icon={<Upload aria-hidden size={16} />} loading={reading !== null} onClick={() => input.current?.click()}>
          {reading ? "Reading" : "Choose ZIP"}
        </Button>
      </div>

      {error && <div role="alert" className="rounded-md border border-danger/30 bg-danger-soft px-3 py-2 text-sm text-ink">{error}</div>}

      <p className="text-sm text-graphite">
        The file is read once to build the review and is then thrown away. DevSheet does not keep it.
      </p>
    </div>
  );
}

// ---------------- 2. review and choose ----------------

interface ShownRow { key: string; action: ProposalAction; title: string; detail?: ReactNode; current?: string | null }

const SECTION_TITLES: Record<Section, string> = {
  profile: "About", experience: "Experience", education: "Education", certifications: "Certifications",
  languages: "Languages", projects: "Projects", skills: "Skills",
};

const SECTION_NOTES: Partial<Record<Section, string>> = {
  projects: "Arrive in Pending on the Projects page, so you choose which ones your page shows.",
  skills: "Arrive as suggestions on the Skills page. Skills you already have or rejected are not suggested again.",
};

const sameTitle = (r: ProposedRow<unknown>, text: string) => (r.current ? `${text}: ${r.current}` : text);

function rowsFor(p: ImportProposal): { section: Section; rows: ShownRow[] }[] {
  const list = <T,>(section: Exclude<Section, "profile">, rows: ProposedRow<T>[], show: (item: T, r: ProposedRow<T>) => Omit<ShownRow, "key" | "action">) =>
    ({ section, rows: rows.map((r, i) => ({ key: rowKey(section, i), action: r.action, ...show(r.item, r) })) });

  return [
    {
      section: "profile" as Section,
      rows: p.profile.map((f) => ({
        key: rowKey("profile", f.field), action: f.action, title: f.label,
        detail: <span className="line-clamp-3 whitespace-pre-line">{f.proposed}</span>,
        current: f.action === "Replace" && f.current ? f.current : null,
      })),
    },
    list("experience", p.experience, (x) => ({
      title: [x.title, x.company].filter(Boolean).join(", "),
      detail: [formatRange(x.startDate, x.endDate), x.location].filter(Boolean).join(". "),
    })),
    list("education", p.education, (x) => ({
      title: x.institution ?? "",
      detail: [[x.degree, x.fieldOfStudy].filter(Boolean).join(", "), formatRange(x.startDate, x.endDate)].filter(Boolean).join(". "),
    })),
    list("certifications", p.certifications, (x) => ({
      title: x.name ?? "",
      detail: [x.issuer, x.issueDate ? formatMonth(x.issueDate) : null].filter(Boolean).join(". "),
    })),
    list("languages", p.languages, (x, r) => ({
      title: x.name ?? "",
      detail: x.isMotherTongue ? "Mother tongue" : summarizeLevels(x) || "No level given",
      current: r.action === "Replace" ? r.current : null,
    })),
    list("projects", p.projects, (x) => ({ title: x.title ?? "", detail: x.url ?? x.description ?? undefined })),
    list("skills", p.skills, (name, r) => ({ title: r.action === "Same" ? sameTitle(r, name) : name })),
  ].filter((s) => s.rows.length > 0);
}

function Review({ proposal, onCancel, onDone }: { proposal: ImportProposal; onCancel: () => void; onDone: (r: ImportResult) => void }) {
  const me = useMe();
  const toast = useToast();
  const [selected, setSelected] = useState(() => initialSelection(proposal));
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [saving, setSaving] = useState(false);

  const sections = rowsFor(proposal);
  const { count } = buildApply(proposal, selected);
  const nothingNew = sections.every((s) => s.rows.every((r) => r.action === "Same"));

  const toggle = (key: string) => setSelected((s) => {
    const next = new Set(s);
    if (!next.delete(key)) next.add(key);
    return next;
  });
  const toggleAll = (section: Section, on: boolean) => setSelected((s) => {
    const next = new Set(s);
    for (const k of selectableKeys(proposal, section)) if (on) next.add(k); else next.delete(k);
    return next;
  });

  async function save() {
    const built = buildApply(proposal, selected);
    setSaving(true);
    setErrors({});
    const r = await send<ImportResult>("/api/me/import/linkedin/apply", "POST", built.body).catch(() => null);
    setSaving(false);
    if (r?.data) {
      if (me.isPublished) refreshPublicPages([me.slug]);
      toast({ title: "Imported", description: resultSummary(r.data), tone: "success" });
      return onDone(r.data);
    }
    const byRow = r && Object.keys(r.errors).length > 0 ? errorsByRow(r.errors, built.rowOf) : { form: ["Nothing was saved. Try again in a moment."] };
    setErrors(byRow);
  }

  return (
    <div className="flex flex-col gap-6">
      <p className="max-w-prose text-graphite">
        Read from {proposal.filesRead.length === 0 ? "no known files" : proposal.filesRead.join(", ")}. The file is not
        kept. Untick anything you don&apos;t want; rows already in DevSheet are shown but not imported again.
      </p>

      {errors.form && (
        <div role="alert" className="max-w-2xl rounded-md border border-danger/30 bg-danger-soft px-3 py-2 text-sm text-ink">
          {errors.form.join(" ")}
        </div>
      )}
      {Object.keys(errors).some((k) => k !== "form") && (
        <div role="alert" className="max-w-2xl rounded-md border border-danger/30 bg-danger-soft px-3 py-2 text-sm text-ink">
          Nothing was saved. Fix or untick the rows marked below, then import again.
        </div>
      )}

      {nothingNew && (
        <div className="max-w-2xl rounded-panel border border-rule bg-sheet px-4 py-3 text-sm text-ink">
          Everything in this export is already in DevSheet. There is nothing to import.
        </div>
      )}

      {sections.map(({ section, rows }) => (
        <ReviewSection
          key={section}
          section={section}
          rows={rows}
          selected={selected}
          errors={errors}
          onToggle={toggle}
          onToggleAll={(on) => toggleAll(section, on)}
        />
      ))}

      {proposal.skipped.length > 0 && (
        <Panel className="flex max-w-3xl flex-col gap-2 px-5 py-4">
          <h2 className="font-medium text-ink">Not imported</h2>
          <p className="text-sm text-graphite">These rows are missing something DevSheet needs. Add them by hand on the Profile page.</p>
          <ul className="flex list-disc flex-col gap-1 pl-5 text-sm text-ink marker:text-graphite">
            {proposal.skipped.map((s, i) => <li key={i}>{s}</li>)}
          </ul>
        </Panel>
      )}

      <div className="sticky bottom-0 -mx-4 flex flex-wrap items-center justify-between gap-3 border-t border-rule bg-paper/95 px-4 py-4 backdrop-blur-sm sm:mx-0 sm:px-0">
        <Button variant="ghost" onClick={onCancel} disabled={saving}>Choose another file</Button>
        <div className="flex items-center gap-4">
          <span className="text-sm text-graphite tabular-nums" aria-live="polite">{count} selected</span>
          <Button onClick={save} loading={saving} disabled={count === 0}>Import {count === 1 ? "1 row" : `${count} rows`}</Button>
        </div>
      </div>
    </div>
  );
}

function ReviewSection({ section, rows, selected, errors, onToggle, onToggleAll }: {
  section: Section;
  rows: ShownRow[];
  selected: ReadonlySet<string>;
  errors: Record<string, string[]>;
  onToggle: (key: string) => void;
  onToggleAll: (on: boolean) => void;
}) {
  const choosable = rows.filter((r) => r.action !== "Same");
  const ticked = choosable.filter((r) => selected.has(r.key)).length;
  const headingId = `import-${section}`;

  return (
    <Panel className="flex max-w-3xl flex-col" aria-labelledby={headingId} role="group">
      <div className="flex flex-wrap items-center justify-between gap-3 border-b border-rule px-5 py-3">
        <div className="flex flex-col gap-0.5">
          <h2 id={headingId} className="font-medium text-ink">
            {SECTION_TITLES[section]} <span className="font-normal text-graphite tabular-nums">({rows.length})</span>
          </h2>
          {SECTION_NOTES[section] && <p className="text-sm text-graphite">{SECTION_NOTES[section]}</p>}
        </div>
        {choosable.length > 1 && (
          <label className="flex items-center gap-2 text-sm text-graphite">
            <input
              type="checkbox"
              className="size-4 accent-accent"
              checked={ticked === choosable.length}
              ref={(el) => { if (el) el.indeterminate = ticked > 0 && ticked < choosable.length; }}
              onChange={(e) => onToggleAll(e.target.checked)}
            />
            Select all
          </label>
        )}
      </div>
      <ul className={cn("divide-y divide-rule", section === "skills" && "grid sm:grid-cols-2 sm:divide-y-0")}>
        {rows.map((r) => <ReviewRow key={r.key} row={r} checked={selected.has(r.key)} errors={errors[r.key]} onToggle={() => onToggle(r.key)} />)}
      </ul>
    </Panel>
  );
}

const ACTION_BADGE: Record<ProposalAction, { label: string; tone: "accent" | "warning" | "neutral" }> = {
  New: { label: "New", tone: "accent" },
  Replace: { label: "Replaces yours", tone: "warning" },
  Same: { label: "Already in DevSheet", tone: "neutral" },
};

function ReviewRow({ row, checked, errors, onToggle }: { row: ShownRow; checked: boolean; errors?: string[]; onToggle: () => void }) {
  const same = row.action === "Same";
  const badge = ACTION_BADGE[row.action];
  return (
    <li className={cn("flex items-start gap-3 px-5 py-3", same && "text-graphite", errors && "bg-danger-soft/60")}>
      <input
        type="checkbox"
        checked={!same && checked}
        disabled={same}
        onChange={onToggle}
        aria-label={`Import ${row.title}`}
        aria-invalid={errors ? true : undefined}
        className="mt-1 size-4 shrink-0 accent-accent disabled:opacity-40"
      />
      <div className="flex min-w-0 flex-1 flex-col gap-0.5">
        <div className="flex flex-wrap items-center gap-x-2 gap-y-1">
          <span className={cn("min-w-0 break-words", same ? "text-graphite" : "font-medium text-ink")}>{row.title}</span>
          <Badge tone={badge.tone}>{badge.label}</Badge>
        </div>
        {row.detail && <div className="min-w-0 text-sm break-words text-graphite">{row.detail}</div>}
        {row.current && <p className="text-sm text-graphite">Now: <span className="line-clamp-2 inline">{row.current}</span></p>}
        {errors?.map((e, i) => <p key={i} className="text-sm text-danger">{e}</p>)}
      </div>
    </li>
  );
}

// ---------------- 3. done ----------------

function Done({ result, onAgain }: { result: ImportResult; onAgain: () => void }) {
  const links = [
    (result.profile + result.experience + result.education + result.languages + result.certifications > 0) &&
      { href: "/dashboard/profile", title: "Profile", text: "Check the imported details and fill in what LinkedIn left out." },
    result.projects > 0 && { href: "/dashboard/projects", title: "Projects", text: "The imported projects wait in Pending. Choose which ones your page shows." },
    result.skills > 0 && { href: "/dashboard/skills", title: "Skills", text: "Confirm or reject the suggested skills." },
  ].filter(Boolean) as { href: string; title: string; text: string }[];

  return (
    <div className="flex max-w-2xl flex-col gap-6">
      <p className="text-graphite">{resultSummary(result)}</p>
      {links.length > 0 && (
        <ul className="flex flex-col gap-3">
          {links.map((l) => (
            <li key={l.href}>
              <Link href={l.href} className="flex flex-col gap-0.5 rounded-panel border border-rule bg-sheet px-4 py-3 transition-colors hover:border-rule-strong">
                <span className="font-medium text-ink">{l.title}</span>
                <span className="text-sm text-graphite">{l.text}</span>
              </Link>
            </li>
          ))}
        </ul>
      )}
      <div className="flex flex-wrap gap-3">
        <Link href="/dashboard/profile" className={buttonClasses("primary")}>Go to Profile</Link>
        <Button variant="secondary" onClick={onAgain}>Import another file</Button>
      </div>
    </div>
  );
}
