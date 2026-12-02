import { describe, expect, it } from "vitest";
import { caseStudyEyebrow, getPublished } from "./content";

const entries = [
  {
    id: "draft",
    data: {
      draft: true,
      featuredOrder: 1,
      publishedAt: new Date("2026-01-01"),
    },
  },
  {
    id: "second",
    data: {
      draft: false,
      featuredOrder: 2,
      publishedAt: new Date("2026-03-01"),
    },
  },
  {
    id: "first",
    data: {
      draft: false,
      featuredOrder: 1,
      publishedAt: new Date("2026-02-01"),
    },
  },
  {
    id: "unfeatured",
    data: { draft: false, publishedAt: new Date("2026-04-01") },
  },
];

describe("content selectors", () => {
  it("removes drafts and sorts newest first", () => {
    expect(getPublished(entries).map((entry) => entry.id)).toEqual([
      "unfeatured",
      "second",
      "first",
    ]);
  });
});

describe("caseStudyEyebrow", () => {
  it("names the employer and dates when there are some", () => {
    expect(caseStudyEyebrow({ company: "Visa", dateRange: "2020–2022" })).toBe("Visa · 2020–2022");
    expect(caseStudyEyebrow({ company: "Visa" })).toBe("Visa");
  });

  it("labels work with no employer as an independent project", () => {
    expect(caseStudyEyebrow({})).toBe("Independent project");
  });
});
