import { expect, test } from "@playwright/test";
import AxeBuilder from "@axe-core/playwright";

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
  for (const [id, title] of [
    ["payment-platform", "A provider-neutral payment service"],
    ["enterprise-identity", "An edge authentication gateway and authorization SDK"],
    ["database-resilience", "Deterministic isolation testing across database engines"],
  ]) {
    await page.goto(`/work/${id}/`);
    await expect(page.getByRole("heading", { level: 1, name: title })).toBeVisible();
  }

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
  ["/education/", "/#education"],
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
  await expect(page.getByRole("main").getByRole("link", { name: "Case studies" })).toHaveAttribute("href", "/work/");
});

test("serves durable public assets", async ({ request }) => {
  for (const path of [
    "/resume.pdf",
    "/Team17_FinalThesis.pdf",
    "/images/my-pic.jpeg",
    "/og/home.svg",
    "/robots.txt",
    "/sitemap-index.xml",
  ]) {
    const response = await request.get(path);
    expect(response.ok(), `${path} should resolve`).toBe(true);
  }
});

test("uses unique canonical metadata", async ({ page }) => {
  await page.goto("/work/payment-platform/");
  await expect(page).toHaveTitle(
    "A provider-neutral payment service · Jayaraman Venkatesan",
  );
  await expect(page.locator('link[rel="canonical"]')).toHaveAttribute(
    "href",
    "https://jayaraman-venkatesan.github.io/work/payment-platform/",
  );
  await expect(page.locator('meta[property="og:description"]')).toHaveAttribute(
    "content",
    /provider-neutral payment service/,
  );
});

const PAGES = [
  "/work/",
  "/work/payment-platform/",
  "/work/supplytrace/",
  "/writing/",
  "/writing/building-egos-2k-plus/",
  "/404.html",
];

for (const colorScheme of ["light", "dark"] as const) {
  test(`inner pages have no detectable accessibility violations in ${colorScheme} mode`, async ({ page }) => {
    await page.emulateMedia({ colorScheme });
    for (const path of PAGES) {
      await page.goto(path);
      const { violations } = await new AxeBuilder({ page }).analyze();
      expect(violations, path).toEqual([]);
    }
  });
}

test("inner pages have no horizontal scroll at 400px", async ({ page }) => {
  await page.setViewportSize({ width: 400, height: 900 });
  for (const path of PAGES) {
    await page.goto(path);
    const overflow = await page.evaluate(
      () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
    );
    expect(overflow, path).toBe(0);
  }
});
