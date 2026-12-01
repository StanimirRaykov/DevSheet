/**
 * The answer of POST /api/me/sync. `rateLimited`: GitHub's quota ran low, so some repositories kept their old
 * languages; they refresh on a sync after `resetsAt` (UTC, null when GitHub did not say).
 */
export type SyncResult = { added: number; rateLimited?: boolean; resetsAt?: string | null };

/** The sentence to show when GitHub's limit cut a sync short; null when the sync finished. */
export function rateLimitNote(result: SyncResult, timeZone?: string): string | null {
  if (!result.rateLimited) return null;
  const when = result.resetsAt
    ? `after ${new Intl.DateTimeFormat("en-GB", { hour: "2-digit", minute: "2-digit", timeZone }).format(new Date(result.resetsAt))}`
    : "later";
  return `GitHub's hourly limit was reached, so some repositories keep their old languages. Sync again ${when}.`;
}

/** The toast after a sync from the dashboard: how many repositories came in, and the limit note when there is one. */
export function syncedToast(result: SyncResult): { tone: "success" | "neutral"; title: string; description?: string } {
  const { added } = result;
  const title = added === 0 ? "No new repositories" : `${added} new ${added === 1 ? "repository" : "repositories"} in Pending`;
  const note = rateLimitNote(result);
  return note ? { tone: "neutral", title, description: note } : { tone: "success", title };
}
