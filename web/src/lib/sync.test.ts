import { describe, expect, it } from "vitest";
import { rateLimitNote, syncedToast } from "@/lib/sync";

describe("rateLimitNote", () => {
  it("is null when the sync finished", () => {
    expect(rateLimitNote({ added: 2, rateLimited: false, resetsAt: null })).toBeNull();
  });

  it("is null for an answer without the field (older API)", () => {
    expect(rateLimitNote({ added: 2 })).toBeNull();
  });

  it("says when to sync again, in the reader's time", () => {
    expect(rateLimitNote({ added: 0, rateLimited: true, resetsAt: "2026-12-01T10:00:00Z" }, "UTC")).toBe(
      "GitHub's hourly limit was reached, so some repositories keep their old languages. Sync again after 10:00.",
    );
    expect(rateLimitNote({ added: 0, rateLimited: true, resetsAt: "2026-12-01T10:00:00Z" }, "Europe/Sofia")).toMatch(/after 12:00\.$/);
  });

  it("says later when GitHub gave no reset time", () => {
    expect(rateLimitNote({ added: 0, rateLimited: true, resetsAt: null })).toBe(
      "GitHub's hourly limit was reached, so some repositories keep their old languages. Sync again later.",
    );
  });
});

describe("syncedToast", () => {
  it("counts the new repositories", () => {
    expect(syncedToast({ added: 0 })).toEqual({ tone: "success", title: "No new repositories" });
    expect(syncedToast({ added: 1 })).toEqual({ tone: "success", title: "1 new repository in Pending" });
    expect(syncedToast({ added: 3, rateLimited: false, resetsAt: null })).toEqual({ tone: "success", title: "3 new repositories in Pending" });
  });

  it("is neutral and explains a sync GitHub's limit cut short", () => {
    const toast = syncedToast({ added: 2, rateLimited: true, resetsAt: null });
    expect(toast.tone).toBe("neutral");
    expect(toast.title).toBe("2 new repositories in Pending");
    expect(toast.description).toMatch(/hourly limit/);
  });
});
