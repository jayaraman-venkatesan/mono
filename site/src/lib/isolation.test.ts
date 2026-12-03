import { describe, expect, it } from "vitest";
import {
  allows,
  findCycles,
  histories,
  run,
  view,
  type Edge,
  type History,
} from "./isolation";

const edgeNames = (edges: readonly Edge[]) =>
  edges.map((e) => `${e.type} ${e.from}->${e.to} ${e.key}`).sort();

describe("lost update", () => {
  const result = run(histories.lost);

  it("labels every operation with the version it reads or installs", () => {
    expect(result.steps.map((s) => s.label)).toEqual([
      "r(x₀) = 100",
      "r(x₀) = 100",
      "w(x₁, 150)",
      "commit",
      "w(x₂, 130)",
      "commit",
    ]);
  });

  it("derives one ww and one rw edge from the history", () => {
    expect(edgeNames(result.edges)).toEqual(["rw T2->T1 x", "ww T1->T2 x"]);
  });

  it("is a G-single cycle that only read committed allows", () => {
    const cycles = findCycles(result.edges);
    expect(cycles.map((c) => c.anomaly)).toEqual(["G-single"]);
    expect(allows("rc", cycles)).toBe(true);
    expect(allows("si", cycles)).toBe(false);
    expect(allows("ser", cycles)).toBe(false);
  });

  it("loses a deposit", () => {
    const end = view("lost", "ser", histories.lost.ops.length);
    expect(end.invariant).toEqual({
      name: "Every deposit is counted",
      state: "bad",
      text: "Violated. Expected 100 + 50 + 30 = 180. Committed balance is 130.",
    });
  });
});

describe("write skew", () => {
  const result = run(histories.skew);

  it("derives two rw edges and no ww or wr edges", () => {
    expect(edgeNames(result.edges)).toEqual(["rw T1->T2 y", "rw T2->T1 x"]);
  });

  it("is a G2-item cycle that read committed and snapshot isolation allow", () => {
    const cycles = findCycles(result.edges);
    expect(cycles.map((c) => c.anomaly)).toEqual(["G2-item"]);
    expect(allows("rc", cycles)).toBe(true);
    expect(allows("si", cycles)).toBe(true);
    expect(allows("ser", cycles)).toBe(false);
  });

  it("breaks x + y >= 0", () => {
    const end = view("skew", "si", histories.skew.ops.length);
    expect(end.invariant.state).toBe("bad");
    expect(end.invariant.text).toBe("Violated. x + y = -40 + -40 = -80.");
  });
});

describe("serial history", () => {
  const serial: History = {
    setup: "",
    init: { x: 0 },
    ops: [
      ["T1", "r", "x"],
      ["T1", "w", "x", 1],
      ["T1", "c"],
      ["T2", "r", "x"],
      ["T2", "w", "x", 1],
      ["T2", "c"],
    ],
    invariantName: "x = 2",
    invariant: (s) => ({ ok: s.x === 2, text: `x = ${s.x}` }),
  };

  it("has edges in one direction only and no cycle", () => {
    const { edges } = run(serial);
    expect(edgeNames(edges)).toEqual(["wr T1->T2 x", "ww T1->T2 x"]);
    const cycles = findCycles(edges);
    expect(cycles).toEqual([]);
    expect(allows("rc", cycles) && allows("si", cycles) && allows("ser", cycles)).toBe(true);
  });
});

describe("cycle classification", () => {
  const edge = (from: "T1" | "T2", to: "T1" | "T2", type: Edge["type"]): Edge => ({
    from,
    to,
    type,
    key: "x",
    at: 1,
    why: "",
  });

  it("calls a cycle of write dependencies G0", () => {
    const cycles = findCycles([edge("T1", "T2", "ww"), edge("T2", "T1", "ww")]);
    expect(cycles.map((c) => c.anomaly)).toEqual(["G0"]);
    expect(allows("rc", cycles)).toBe(false);
  });

  it("calls a cycle with a read dependency and no anti-dependency G1c", () => {
    const cycles = findCycles([edge("T1", "T2", "ww"), edge("T2", "T1", "wr")]);
    expect(cycles.map((c) => c.anomaly)).toEqual(["G1c"]);
    expect(allows("rc", cycles)).toBe(false);
  });
});

describe("view", () => {
  it("shows no edges and no verdict before the first step", () => {
    const start = view("lost", "ser", 0);
    expect(start.count).toBe("0 / 6");
    expect(start.edges).toEqual([]);
    expect(start.verdict.tone).toBe("pending");
    expect(start.matrix.map((m) => m.state)).toEqual(["pending", "pending", "pending"]);
  });

  it("adds the rw edge when T1 commits the next version of x", () => {
    expect(view("lost", "ser", 3).edges).toEqual([]);
    const afterCommit = view("lost", "ser", 4);
    expect(afterCommit.edges.map((e) => e.label)).toEqual(["rw x"]);
    expect(afterCommit.explain).toContain("T2 → T1");
  });

  it("gives a verdict for each model once the history is complete", () => {
    const end = view("lost", "rc", 6);
    expect(end.matrix).toEqual([
      { id: "rc", name: "Read committed", state: "allowed", current: true },
      { id: "si", name: "Snapshot isolation", state: "violated", current: false },
      { id: "ser", name: "Serializable", state: "violated", current: false },
    ]);
    expect(end.verdict.tone).toBe("good");
    expect(end.verdict.html).toContain("Allowed by read committed.");
    expect(end.verdict.html).toContain("G-single");
  });

  it("clamps the step to the history", () => {
    expect(view("skew", "ser", 99).count).toBe("8 / 8");
    expect(view("skew", "ser", -3).count).toBe("0 / 8");
  });
});
