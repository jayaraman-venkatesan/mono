import { expect, test } from "@playwright/test";

test("renders recruiter-first shell and primary navigation", async ({ page }) => {
  await page.goto("/");
  await expect(
    page.getByRole("heading", {
      level: 1,
      name: "I engineer complex systems into clear outcomes.",
    }),
  ).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Primary" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Skip to content" })).toHaveAttribute(
    "href",
    "#main-content",
  );
  await expect(page.getByRole("link", { name: "View résumé" })).toHaveAttribute(
    "href",
    "/resume.pdf",
  );
});

test("orders the homepage for recruiter scanning", async ({ page }) => {
  await page.goto("/");
  const mainText = (await page.locator("main").textContent()) ?? "";
  expect(mainText.indexOf("Selected work")).toBeLessThan(
    mainText.indexOf("Experience"),
  );
  expect(mainText.indexOf("Experience")).toBeLessThan(
    mainText.indexOf("Open source"),
  );
  expect(mainText.indexOf("Open source")).toBeLessThan(
    mainText.indexOf("Writing"),
  );
  await expect(page.locator("#work article")).toHaveCount(4);
  await expect(page.getByText("Payment infrastructure")).toBeVisible();
  await expect(page.getByText("United Wholesale Mortgage")).toBeVisible();
  await expect(page.getByText("Northeastern University", { exact: true }).first()).toBeVisible();
});

test("shows reviewed upstream work without an activity dashboard", async ({ page }) => {
  await page.goto("/");
  const section = page.locator("#open-source");
  await expect(section.getByText("Model Context Protocol C# SDK")).toBeVisible();
  await expect(section.getByText("gqlgen", { exact: true })).toBeVisible();
  await expect(section.getByText("WireMock.Net", { exact: true })).toBeVisible();
  await expect(section.getByText("Research-to-Repo", { exact: true })).toBeVisible();
  await expect(section.getByText("EGOS-2k+", { exact: true })).toBeVisible();
  await expect(
    section.locator(
      'a[href="https://github.com/modelcontextprotocol/csharp-sdk/pull/1568"]',
    ),
  ).toHaveCount(1);
  await expect(
    section.locator(
      "[data-contribution-count], [data-github-stars], [data-language-chart]",
    ),
  ).toHaveCount(0);
});

test("keeps metrics as supporting copy", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByText(/4–5K transactions per day/)).toBeVisible();
  await expect(page.locator("[data-counter]")).toHaveCount(0);
});
