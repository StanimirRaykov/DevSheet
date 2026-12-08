import { cacheLife, cacheTag } from "next/cache";
import { SERVER_API, type PublicPortfolio } from "@/lib/api";
import { publicPageTag } from "@/lib/public-page-tag";

/** The owner moved the page: this is its current address. */
export interface MovedPortfolio {
  movedTo: string;
}

export function isMoved(data: PublicPortfolio | MovedPortfolio | null): data is MovedPortfolio {
  return data !== null && "movedTo" in data;
}

// Public pages read only stored data from our API and never call GitHub.
// Cached for a minute and shared by the page and its metadata. null = no published page with this slug.
// An old address answers 308 with the current one (not followed here), so the page can redirect the browser.
// Settings refreshes the tag at once when the owner moves, unpublishes or deletes the page.
export async function loadPortfolio(slug: string): Promise<PublicPortfolio | MovedPortfolio | null> {
  "use cache";
  cacheLife("minutes");
  cacheTag(publicPageTag(slug));
  const res = await fetch(`${SERVER_API}/api/public/${encodeURIComponent(slug)}`, { redirect: "manual" });
  if (res.status === 404) return null;
  if (res.status === 308) {
    const movedTo = decodeURIComponent((res.headers.get("location") ?? "").split("/").pop() ?? "");
    if (movedTo) return { movedTo };
  }
  if (!res.ok) throw new Error(`GET /api/public/${slug} failed with ${res.status}`);
  return (await res.json()) as PublicPortfolio;
}
