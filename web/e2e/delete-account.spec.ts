import { expect, test } from "@playwright/test";
import { API, freshLogin, signIn } from "./support";

// Deleting the account leaves the app: the page goes home, signed out, and the account is gone.
test("deleting the account goes home signed out", async ({ page }) => {
  const login = freshLogin("e2e-delete");
  const slug = await signIn(page, login);

  await page.goto("/settings?tab=delete");
  await page.getByRole("button", { name: "Delete account…" }).click();
  const dialog = page.getByRole("dialog", { name: "Delete your DevSheet?" });
  await dialog.getByRole("textbox").fill(slug);
  await dialog.getByRole("button", { name: "Delete my account" }).click();

  await expect(page).toHaveURL(/\/$/, { timeout: 10_000 });
  const me = await page.request.get(`${API}/api/me`);
  expect(me.status()).toBe(401);
});
