import { expect, test } from "@playwright/test";

test("renders work and writing archives", async ({ page }) => {
  await page.goto("/work/");
  await expect(
    page.getByRole("heading", { level: 1, name: "Engineering work" }),
  ).toBeVisible();
  await expect(page.locator("main article")).toHaveCount(9);

  await page.goto("/writing/");
  await expect(page.getByRole("heading", { level: 1, name: "Writing" })).toBeVisible();
  await expect(page.locator("main article")).toHaveCount(7);
});

test("renders generated detail routes", async ({ page }) => {
  await page.goto("/work/payment-platform/");
  await expect(
    page.getByRole("heading", {
      level: 1,
      name: "Building a payment platform with room to change",
    }),
  ).toBeVisible();

  await page.goto("/writing/building-egos-2k-plus/");
  await expect(
    page.getByRole("heading", {
      level: 1,
      name: "Building an operating system in roughly 3,000 lines",
    }),
  ).toBeVisible();
});

for (const [legacy, target] of [
  ["/Blog/", "/writing/"],
  ["/education/", "/#about"],
  ["/work-experience/", "/#experience"],
  ["/academic-projects/", "/work/"],
]) {
  test(`keeps ${legacy} compatible`, async ({ page, request }) => {
    const response = await request.get(legacy);
    expect(response.ok()).toBe(true);
    const body = await response.text();
    const canonical = new URL(
      target,
      "https://jayaraman-venkatesan.github.io",
    ).toString();
    expect(body).toContain(`rel="canonical" href="${canonical}"`);
    expect(body).toContain(`href="${target}">Continue</a>`);

    await page.goto(legacy);
    await expect(page).toHaveURL(
      new URL(target, "http://127.0.0.1:4321").toString(),
    );
  });
}

test("renders a useful not-found page", async ({ page }) => {
  await page.goto("/404.html");
  await expect(
    page.getByRole("heading", { level: 1, name: "Page not found" }),
  ).toBeVisible();
  await expect(page.getByRole("link", { name: "View selected work" })).toBeVisible();
});
