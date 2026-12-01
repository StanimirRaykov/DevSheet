"use server";

import { updateTag } from "next/cache";
import { redirect } from "next/navigation";
import { publicPageTag } from "@/lib/public-page-tag";

/**
 * Drops the cached public pages at these addresses, so a move, an unpublish or a deleted account shows at once
 * instead of after the cache minute. It only empties a cache (the next visit reads the API again), so it is
 * harmless whoever calls it; the input is still checked.
 */
export async function refreshPublicPages(slugs: string[]): Promise<void> {
  if (!Array.isArray(slugs)) return;
  for (const slug of slugs.slice(0, 4)) {
    if (typeof slug === "string" && /^[a-z0-9-]{1,30}$/i.test(slug)) updateTag(publicPageTag(slug));
  }
}

/**
 * After the account is deleted: drops its cached public page, then sends the browser home. The redirect matters:
 * after an action that changes the cache, Next.js renders the current page again, and a settings page with no
 * account behind it redirects to /login, which leaves the action's promise unsettled (the delete button spun forever).
 */
export async function leaveDeletedAccount(slug: string): Promise<void> {
  await refreshPublicPages([slug]);
  redirect("/");
}
