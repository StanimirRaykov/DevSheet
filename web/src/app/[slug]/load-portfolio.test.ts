import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("next/cache", () => ({ cacheLife: () => {}, cacheTag: () => {} }));
const { loadPortfolio } = await import("./load-portfolio");

function answer(status: number, headers: Record<string, string> = {}, body = "{}") {
  vi.stubGlobal("fetch", vi.fn(async () => new Response(status === 308 ? null : body, { status, headers })));
}

afterEach(() => vi.unstubAllGlobals());

describe("loadPortfolio", () => {
  it("reads an old address's 308 as the address the page moved to, without following it", async () => {
    answer(308, { location: "/api/public/vera-testova" });

    expect(await loadPortfolio("old-vera")).toEqual({ movedTo: "vera-testova" });
    expect(vi.mocked(fetch).mock.calls[0][1]).toMatchObject({ redirect: "manual" });
  });

  it("is null for an unknown or unpublished address", async () => {
    answer(404);
    expect(await loadPortfolio("nobody")).toBeNull();
  });
});
