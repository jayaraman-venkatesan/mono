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
