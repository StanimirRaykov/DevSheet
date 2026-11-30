import { readFileSync, readdirSync } from "node:fs";
import path from "node:path";
import { expect, test, type Page } from "@playwright/test";
import { expectAccessible, freshLogin, signIn, zipOf } from "./support";

/**
 * Import from a LinkedIn data export, through the real page and API on PostgreSQL. The export is the API's CSV
 * fixtures (fictional Vera Testova) zipped on the fly, including Connections.csv, which must never be read.
 */
const FIXTURES = path.join(__dirname, "../../api/tests/DevSheet.Tests/Fixtures/LinkedIn");
const exportZip = () =>
  zipOf(Object.fromEntries(readdirSync(FIXTURES).map((name) => [name, readFileSync(path.join(FIXTURES, name))])));

/** Opens the import page and waits until it is live: the heading takes focus only once React has hydrated. */
async function openImport(page: Page) {
  await page.goto("/dashboard/profile/import");
  await expect(page.getByRole("heading", { level: 1, name: "Import from LinkedIn" })).toBeFocused();
}

async function upload(page: Page, name: string, buffer: Buffer) {
  await page.getByLabel("LinkedIn export ZIP").setInputFiles({ name, mimeType: "application/zip", buffer });
}

test("import a LinkedIn export: review, keep some rows, and a second import adds nothing", async ({ page }) => {
  await signIn(page, freshLogin("e2e-import"));

  await page.goto("/dashboard/profile");
  await page.getByRole("link", { name: "Import from LinkedIn" }).click();
  await expect(page.getByRole("heading", { level: 1, name: "Import from LinkedIn" })).toBeVisible();
  await expect(page.getByText(/DevSheet does not keep it/)).toBeVisible();
  await expectAccessible(page, "/dashboard/profile/import");

  // Review: what was read, what is new, what cannot be imported. Connections are never read.
  await upload(page, "Basic_LinkedInDataExport.zip", exportZip());
  await expect(page.getByRole("heading", { level: 1, name: "Review your LinkedIn data" })).toBeVisible();
  await expect(page.getByText(/Read from .*Positions\.csv/)).toBeVisible();
  await expect(page.getByText(/Connections\.csv/)).toHaveCount(0);
  await expect(page.getByRole("checkbox", { name: "Import Backend developer, Rila Freight" })).toBeChecked();
  await expectAccessible(page, "import review");

  // Keep everything but German.
  await page.getByRole("checkbox", { name: "Import German" }).uncheck();
  await page.getByRole("button", { name: /^Import \d+ rows$/ }).click();
  await expect(page.getByRole("heading", { level: 1, name: "Import finished" })).toBeVisible();
  await expect(page.getByRole("main").getByText(/Saved .*2 jobs/)).toBeVisible();

  // It landed where it belongs.
  await page.goto("/dashboard/profile?tab=experience");
  await expect(page.getByText("Rila Freight")).toBeVisible();
  await page.goto("/dashboard/profile?tab=languages");
  await expect(page.getByText("English")).toBeVisible();
  await expect(page.getByText("German")).toHaveCount(0);

  await page.goto("/dashboard/projects");
  await expect(page.getByRole("button", { name: "Approve Trail maps" })).toBeVisible(); // Pending, waiting for approval
  await expect(page.getByText("Imported, not on GitHub")).toBeVisible();

  await page.goto("/dashboard/skills");
  await expect(page.getByRole("button", { name: "Confirm Team leadership" })).toBeVisible();

  // The same file again: everything kept is recognised; only the unticked German is still new.
  await openImport(page);
  await upload(page, "Basic_LinkedInDataExport.zip", exportZip());
  await expect(page.getByRole("checkbox", { name: "Import Backend developer, Rila Freight" })).toBeDisabled();
  await expect(page.getByRole("checkbox", { name: "Import German" })).toBeChecked();
  await expect(page.getByRole("button", { name: "Import 1 row" })).toBeVisible();
});

test("a ZIP that is not a LinkedIn export is refused with the reason", async ({ page }) => {
  await signIn(page, freshLogin("e2e-import-bad"));
  await openImport(page);

  await upload(page, "holiday-photos.zip", zipOf({ "notes.txt": "not a LinkedIn export" }));
  await expect(page.getByRole("alert").filter({ hasText: /\w/ })).toContainText("none of the files of a LinkedIn export");

  await upload(page, "broken.zip", Buffer.from("this is not a zip at all"));
  await expect(page.getByRole("alert").filter({ hasText: /\w/ })).toContainText("This is not a ZIP file");
});
