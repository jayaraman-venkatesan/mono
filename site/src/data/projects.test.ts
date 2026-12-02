import { existsSync } from "node:fs";
import { describe, expect, it } from "vitest";
import { figures } from "./figures";
import { caseStudyHref, hasPublicEvidence, layers, projects } from "./projects";

const PRIVATE_REPOS = ["nats-ui", "payment-witness-lab", "DatabaseTester", "research-to-repo"];

const caseStudyIds = [
  ...projects.flatMap((p) => p.proofs.flatMap((proof) => (proof.kind === "study" ? [proof.caseStudy] : []))),
  ...figures.flatMap((f) => (f.caseStudy ? [f.caseStudy] : [])),
];

const hrefs = projects.flatMap((p) =>
  p.proofs.flatMap((proof) => ("href" in proof && proof.href ? [proof.href] : [])),
);

describe("layers", () => {
  it("starts with databases, then data pipelines", () => {
    expect(layers.slice(0, 2).map((l) => l.name)).toEqual(["Databases", "Data pipelines"]);
  });

  it("puts SupplyTrace and the Kafka CDC project in data pipelines", () => {
    const inPipelines = projects.filter((p) => p.layers.includes("pipe")).map((p) => p.id);
    expect(inPipelines).toEqual(expect.arrayContaining(["supplytrace", "cdc"]));
  });

  it("leaves no layer empty", () => {
    for (const layer of layers) {
      expect(projects.some((p) => p.layers.includes(layer.id)), layer.name).toBe(true);
    }
  });
});

describe("evidence links", () => {
  it("points every case study at an existing /work/<id>/ page", () => {
    expect(caseStudyIds.length).toBeGreaterThan(0);
    for (const id of caseStudyIds) {
      expect(existsSync(new URL(`../content/case-studies/${id}.md`, import.meta.url)), id).toBe(true);
      expect(caseStudyHref(id)).toBe(`/work/${id}/`);
    }
  });

  it("never links a private repository", () => {
    for (const href of hrefs) {
      for (const repo of PRIVATE_REPOS) {
        expect(href.toLowerCase(), href).not.toContain(repo.toLowerCase());
      }
    }
  });

  it("names each private repository as text", () => {
    const text = projects.flatMap((p) => p.proofs.map((proof) => ("text" in proof ? proof.text : ""))).join("\n");
    for (const repo of PRIVATE_REPOS) expect(text, repo).toContain(repo);
  });

  it("marks a project public only when a visitor can open its evidence", () => {
    const publicIds = projects.filter(hasPublicEvidence).map((p) => p.id);
    expect(publicIds).toEqual(
      expect.arrayContaining(["mcp", "gqlgen", "wiremock", "sinkhorn", "cdc", "supplytrace", "egos", "net"]),
    );
    for (const id of ["natsdeck", "witness", "research", "uwm", "research-to-repo"]) {
      expect(publicIds, id).not.toContain(id);
    }
  });
});
