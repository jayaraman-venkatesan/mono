import { expect, test, type Page } from "@playwright/test";
import AxeBuilder from "@axe-core/playwright";

const PRIVATE_REPOS = ["nats-ui", "payment-witness-lab", "DatabaseTester", "research-to-repo"];

const map = (page: Page) => page.getByRole("group", { name: "Projects by the layers they touch" });
const demo = (page: Page) => page.getByRole("region", { name: "Is this history serializable?" });

test("opens with the hero copy and résumé links", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("AI made engineering fun again.");
  const hero = page.getByRole("region", { name: "AI made engineering fun again." });
  await expect(
    hero.getByText(
      "I'm a backend engineer in Detroit. I like databases, data pipelines and AI engineering.",
      { exact: true },
    ),
  ).toBeVisible();
  await expect(hero.getByText(/United Wholesale Mortgage/)).toBeVisible();
  await expect(hero.getByRole("link", { name: /Résumé/ })).toHaveAttribute("href", "/resume.pdf");
  await expect(hero.getByRole("link", { name: "GitHub" })).toHaveAttribute(
    "href",
    "https://github.com/jayaraman-venkatesan",
  );
  await expect(hero.getByRole("link", { name: "LinkedIn" })).toHaveAttribute(
    "href",
    "https://www.linkedin.com/in/jayaraman-venkatesan/",
  );
  await expect(page.getByRole("navigation", { name: "Primary" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Skip to content" })).toHaveAttribute("href", "#main-content");
});

test("orders the homepage sections", async ({ page }) => {
  await page.goto("/");
  const ids = await page.locator("main > section[id]").evaluateAll((sections) => sections.map((s) => s.id));
  expect(ids).toEqual(["map", "isolation", "experience", "education"]);
});

test("every primary navigation anchor exists", async ({ page }) => {
  await page.goto("/");
  const hrefs = await page
    .getByRole("navigation", { name: "Primary" })
    .getByRole("link")
    .evaluateAll((links) => links.map((l) => l.getAttribute("href") ?? ""));
  for (const href of hrefs.filter((h) => h.startsWith("/#"))) {
    await expect(page.locator(href.slice(1)), href).toHaveCount(1);
  }
});

test("lists databases first and puts pipelines work in the pipelines layer", async ({ page }) => {
  await page.goto("/");
  const names = await map(page)
    .getByRole("button")
    .evaluateAll((buttons) => buttons.slice(0, 2).map((b) => b.getAttribute("aria-label")));
  expect(names).toEqual(["Databases", "Data pipelines"]);
  await expect(map(page).getByRole("button", { name: /^SupplyTrace: .*Data pipelines/ })).toHaveCount(1);
  await expect(map(page).getByRole("button", { name: /^CDC pipeline: .*Data pipelines/ })).toHaveCount(1);
});

test("pins a layer from the keyboard", async ({ page }) => {
  await page.goto("/");
  const layer = map(page).getByRole("button", { name: "Data pipelines", exact: true });
  await expect(layer).toHaveAttribute("aria-pressed", "false");
  await layer.focus();
  await page.keyboard.press("Enter");
  await expect(layer).toHaveAttribute("aria-pressed", "true");
  await page.keyboard.press("Space");
  await expect(layer).toHaveAttribute("aria-pressed", "false");
});

test("selecting a project shows its evidence", async ({ page }) => {
  await page.goto("/");
  const mcpTitle = page.getByRole("heading", { level: 3, name: "Model Context Protocol C# SDK: five merged pull requests" });
  await expect(mcpTitle).toBeVisible();
  await expect(page.locator('a[href="https://github.com/modelcontextprotocol/csharp-sdk/pull/1568"]')).toBeVisible();

  const supplytrace = map(page).getByRole("button", { name: /^SupplyTrace:/ });
  await supplytrace.focus();
  await page.keyboard.press("Enter");
  await expect(supplytrace).toHaveAttribute("aria-pressed", "true");
  await expect(mcpTitle).toBeHidden();
  const panel = page.locator("#panel-supplytrace");
  await expect(panel.getByRole("heading", { level: 3 })).toContainText("SupplyTrace");
  await expect(panel.getByRole("link", { name: /^Case study/ })).toHaveAttribute("href", "/work/supplytrace/");
});

test("every case-study link opens a real page", async ({ page, request }) => {
  await page.goto("/");
  await expect(page.locator('a[href="#"]')).toHaveCount(0);
  const hrefs = await page
    .locator('main a[href^="/work/"]')
    .evaluateAll((links) => [...new Set(links.map((l) => l.getAttribute("href") ?? ""))]);
  expect(hrefs.length).toBeGreaterThanOrEqual(6);
  for (const href of hrefs) {
    expect(href).toMatch(/^\/work\/[a-z0-9-]+\/$/);
    expect((await request.get(href)).ok(), href).toBe(true);
  }
});

test("shows private repositories as text, never as links", async ({ page }) => {
  await page.goto("/");
  const text = (await page.locator("main").textContent()) ?? "";
  for (const repo of PRIVATE_REPOS) {
    expect(text, repo).toContain(repo);
    await expect(page.locator(`a[href*="${repo}" i]`), repo).toHaveCount(0);
  }
});

test("steps the lost update to a G-single verdict", async ({ page }) => {
  await page.goto("/");
  const d = demo(page);
  await expect(d.getByRole("button", { name: "Lost update" })).toHaveAttribute("aria-pressed", "true");
  const step = d.getByRole("button", { name: "Step", exact: true });
  await step.focus();
  for (let i = 0; i < 6; i++) await page.keyboard.press("Enter");
  await expect(d.getByText("6 / 6")).toBeVisible();
  const matrix = d.getByRole("group", { name: "Verdict under each model" });
  await expect(matrix).toContainText("Read committed: allowed");
  await expect(matrix).toContainText("Snapshot isolation: violated");
  await expect(matrix).toContainText("Serializable: violated");
  await expect(d.locator("#verdict")).toContainText("Not serializable. Cycle T1 → T2 → T1 with 1 rw edge: G-single.");
  await expect(d.getByText(/Committed balance is 130\./)).toBeVisible();

  await d.getByRole("button", { name: "Read committed" }).click();
  await expect(d.locator("#verdict")).toContainText("Allowed by read committed.");
});

test("steps write skew with arrow keys to a G2-item verdict", async ({ page }) => {
  await page.goto("/");
  const d = demo(page);
  const skew = d.getByRole("button", { name: "Write skew" });
  await skew.focus();
  await page.keyboard.press("Enter");
  await expect(skew).toHaveAttribute("aria-pressed", "true");
  await d.getByRole("button", { name: "Play" }).focus();
  for (let i = 0; i < 8; i++) await page.keyboard.press("ArrowRight");
  await expect(d.getByText("8 / 8")).toBeVisible();
  const matrix = d.getByRole("group", { name: "Verdict under each model" });
  await expect(matrix).toContainText("Read committed: allowed");
  await expect(matrix).toContainText("Snapshot isolation: allowed");
  await expect(matrix).toContainText("Serializable: violated");
  await expect(d.locator("#verdict")).toContainText("Not serializable. Cycle T1 → T2 → T1 with 2 rw edges: G2-item.");
  await page.keyboard.press("ArrowLeft");
  await expect(d.getByText("7 / 8")).toBeVisible();
});

test("backs the demo with measured figures", async ({ page }) => {
  await page.goto("/");
  const section = page.locator("#isolation");
  await expect(section.getByText("10 / 10", { exact: true })).toBeVisible();
  await expect(section.getByText("> 1M", { exact: true })).toBeVisible();
  await expect(section.getByRole("link", { name: /Case study/ })).toHaveAttribute(
    "href",
    "/work/database-resilience/",
  );
});

test("lists experience and education from the résumé", async ({ page }) => {
  await page.goto("/");
  const experience = page.locator("#experience");
  for (const org of ["United Wholesale Mortgage", "Flagstar Bank", "Northeastern University", "Visa"]) {
    await expect(experience.getByText(org, { exact: true })).toBeVisible();
  }
  await expect(experience.getByText(/4–5K transactions a day/)).toBeVisible();
  const education = page.locator("#education");
  await expect(education.getByText(/Northeastern University/)).toBeVisible();
  await expect(education.getByText(/Madras Institute of Technology/)).toBeVisible();
});

test("keeps the contact links", async ({ page }) => {
  await page.goto("/");
  const contact = page.locator("#contact");
  await expect(contact.getByRole("link", { name: "Email" })).toHaveAttribute("href", /^mailto:.+@.+/);
  await expect(contact.getByRole("link", { name: "LinkedIn" })).toHaveAttribute(
    "href",
    "https://www.linkedin.com/in/jayaraman-venkatesan/",
  );
  await expect(contact.getByRole("link", { name: "GitHub" })).toHaveAttribute(
    "href",
    "https://github.com/jayaraman-venkatesan",
  );
  await expect(contact.getByRole("link", { name: "Résumé" })).toHaveAttribute("href", "/resume.pdf");
});

for (const colorScheme of ["light", "dark"] as const) {
  test(`has no detectable accessibility violations in ${colorScheme} mode`, async ({ page }) => {
    await page.emulateMedia({ colorScheme });
    await page.goto("/");
    expect((await new AxeBuilder({ page }).analyze()).violations).toEqual([]);

    const d = demo(page);
    await d.getByRole("button", { name: "Write skew" }).click();
    for (let i = 0; i < 8; i++) await d.getByRole("button", { name: "Step", exact: true }).click();
    await map(page).getByRole("button", { name: /^SupplyTrace:/ }).click();
    expect((await new AxeBuilder({ page }).analyze()).violations).toEqual([]);
  });
}

test("follows the system color scheme", async ({ page }) => {
  await page.emulateMedia({ colorScheme: "light" });
  await page.goto("/");
  const background = () => page.evaluate(() => getComputedStyle(document.body).backgroundColor);
  const light = await background();
  await page.emulateMedia({ colorScheme: "dark" });
  const dark = await background();
  expect(light).not.toBe(dark);
});

test("has no horizontal scroll at 400px", async ({ page }) => {
  await page.setViewportSize({ width: 400, height: 900 });
  await page.goto("/");
  const overflow = () =>
    page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(await overflow()).toBe(0);
  await map(page).getByRole("button", { name: /^MCP C# SDK:/ }).click();
  const d = demo(page);
  await d.getByRole("button", { name: "Write skew" }).click();
  for (let i = 0; i < 8; i++) await d.getByRole("button", { name: "Step", exact: true }).click();
  expect(await overflow()).toBe(0);
});

test("turns off transitions for reduced motion", async ({ page }) => {
  await page.emulateMedia({ reducedMotion: "reduce" });
  await page.goto("/");
  const animated = await page.evaluate(() =>
    [...document.querySelectorAll("*")].filter((el) =>
      getComputedStyle(el)
        .transitionDuration.split(",")
        .some((d) => parseFloat(d) > 0),
    ).length,
  );
  expect(animated).toBe(0);
  expect(await page.evaluate(() => getComputedStyle(document.documentElement).scrollBehavior)).toBe("auto");
});

test("supports keyboard navigation with visible focus", async ({ page, isMobile }) => {
  test.skip(Boolean(isMobile), "Touch browsers do not expose desktop tab-key behavior");
  await page.goto("/");
  await page.keyboard.press("Tab");
  await expect(page.getByRole("link", { name: "Skip to content" })).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(page.locator("#main-content")).toBeFocused();
});
