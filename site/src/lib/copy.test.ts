import { readdirSync, readFileSync, statSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, expect, it } from "vitest";

// The owner's voice rules for site copy. Writing entries are personal prose and stay as written.
const BANNED: [RegExp, string][] = [
  [/—/, "em dash"],
  [/pick a node/i, "narrates the page"],
  [/the map shows/i, "narrates the page"],
  [/keep(s)? (their|its) promises/i, "cute phrasing"],
  [/room to change/i, "cute phrasing"],
  [/a way out/i, "cute phrasing"],
  [/\b(leverag\w*|seamless\w*|cutting-edge|world-class|passionate|synerg\w*|innovative|dependable|thoughtful)\b/i, "buzzword"],
];

const src = fileURLToPath(new URL("..", import.meta.url));
const roots = ["data", "components", "layouts", "pages", "lib", "content/case-studies"];

function files(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return files(path);
    return /\.(ts|astro|md)$/.test(name) && !name.endsWith(".test.ts") ? [path] : [];
  });
}

describe("site copy", () => {
  const sources = roots.flatMap((root) => files(join(src, root)));

  it("scans the copy sources", () => {
    expect(sources.length).toBeGreaterThan(10);
  });

  it.each(BANNED)("has no %s (%s)", (pattern) => {
    const hits = sources.flatMap((path) =>
      readFileSync(path, "utf8")
        .split("\n")
        .flatMap((line, i) => (pattern.test(line) ? [`${path.slice(src.length)}:${i + 1}: ${line.trim()}`] : [])),
    );
    expect(hits).toEqual([]);
  });
});
