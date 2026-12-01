import { NextRequest } from "next/server";
import { describe, expect, it } from "vitest";
import { proxy } from "./proxy";

const request = (headers: Record<string, string> = {}) =>
  new NextRequest("http://localhost:3000/settings?tab=delete", { method: headers["next-action"] ? "POST" : "GET", headers });

describe("proxy", () => {
  it("sends a page request without the login cookie to /login", () => {
    const r = proxy(request());
    expect(r.status).toBe(307);
    expect(r.headers.get("location")).toContain("/login?next=%2Fsettings%3Ftab%3Ddelete");
  });

  it("lets a server action through without the cookie (it posts to the page URL)", () => {
    const r = proxy(request({ "next-action": "abc123" }));
    expect(r.status).toBe(200);
    expect(r.headers.get("location")).toBeNull();
  });

  it("passes the path on when signed in", () => {
    const r = proxy(request({ cookie: "devsheet.auth=x" }));
    expect(r.status).toBe(200);
    expect(r.headers.get("x-middleware-request-x-devsheet-path")).toBe("/settings?tab=delete");
  });
});
