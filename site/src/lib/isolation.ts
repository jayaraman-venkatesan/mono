// Serializability checker for two-transaction histories, using Adya's phenomena.
// Reads see the latest committed version; writes install a version at commit, so version order is commit order.

export type TxId = "T1" | "T2";
type Writer = TxId | "T0";
type Key = string;
type State = Record<Key, number>;

export type Op =
  | readonly [tx: TxId, kind: "r", key: Key]
  | readonly [tx: TxId, kind: "w", key: Key, delta: number]
  | readonly [tx: TxId, kind: "c"];

export type History = {
  setup: string;
  init: State;
  ops: readonly Op[];
  invariantName: string;
  invariant: (committed: State) => { ok: boolean; text: string };
};

export type EdgeType = "ww" | "wr" | "rw";
export type Edge = { from: TxId; to: TxId; type: EdgeType; key: Key; at: number; why: string };
export type Anomaly = "G0" | "G1c" | "G-single" | "G2-item";
export type Cycle = { edges: number[]; anomaly: Anomaly };

type Version = { w: Writer; v: number; step: number };
type TxState = { local: State; writes: State; done: boolean };
type Step = { t: TxId; kind: Op[1]; label: string; committed: Record<Key, Version>; tx: Partial<Record<TxId, TxState>> };

export const histories = {
  lost: {
    setup:
      "One account with balance <code>x = 100</code>. T1 deposits 50 and T2 deposits 30, each by reading the balance and writing back <code>balance + amount</code>.",
    init: { x: 100 },
    ops: [["T1", "r", "x"], ["T2", "r", "x"], ["T1", "w", "x", 50], ["T1", "c"], ["T2", "w", "x", 30], ["T2", "c"]],
    invariantName: "Every deposit is counted",
    invariant: (s) => ({ ok: s.x === 180, text: `Expected 100 + 50 + 30 = 180. Committed balance is ${s.x}.` }),
  },
  skew: {
    setup:
      "Two joint accounts, <code>x = 50</code> and <code>y = 50</code>. Either may go negative as long as <code>x + y ≥ 0</code>. T1 withdraws 90 from x and T2 withdraws 90 from y, each after checking that <code>x + y ≥ 90</code>.",
    init: { x: 50, y: 50 },
    ops: [
      ["T1", "r", "x"], ["T1", "r", "y"], ["T2", "r", "x"], ["T2", "r", "y"],
      ["T1", "w", "x", -90], ["T1", "c"], ["T2", "w", "y", -90], ["T2", "c"],
    ],
    invariantName: "x + y ≥ 0",
    invariant: (s) => ({ ok: s.x + s.y >= 0, text: `x + y = ${s.x} + ${s.y} = ${s.x + s.y}.` }),
  },
} satisfies Record<string, History>;

export type HistoryId = keyof typeof histories;

export const models = {
  rc: { name: "Read committed", forbids: ["G0", "G1c"] },
  si: { name: "Snapshot isolation", forbids: ["G0", "G1c", "G-single"] },
  ser: { name: "Serializable", forbids: ["G0", "G1c", "G-single", "G2-item"] },
} satisfies Record<string, { name: string; forbids: readonly Anomaly[] }>;

export type ModelId = keyof typeof models;

const SUB = "₀₁₂₃₄₅₆₇₈₉";
const sub = (n: number) => String(n).split("").map((d) => SUB[+d]).join("");

export function run(h: History) {
  const versions: Record<Key, Version[]> = {};
  for (const k in h.init) versions[k] = [{ w: "T0", v: h.init[k], step: 0 }];
  const tx: Partial<Record<TxId, TxState>> = {};
  const steps: Step[] = [];
  const reads: { t: TxId; key: Key; idx: number; step: number }[] = [];
  h.ops.forEach((op, i) => {
    const s = i + 1;
    const t = op[0];
    const T = (tx[t] ??= { local: {}, writes: {}, done: false });
    let label: string;
    if (op[1] === "r") {
      const key = op[2];
      const vs = versions[key], idx = vs.length - 1;
      T.local[key] = vs[idx].v;
      reads.push({ t, key, idx, step: s });
      label = `r(${key}${sub(idx)}) = ${vs[idx].v}`;
    } else if (op[1] === "w") {
      const key = op[2];
      const val = T.local[key] + op[3];
      T.writes[key] = val;
      T.local[key] = val;
      label = `w(${key}, ${val})`;
    } else {
      for (const k in T.writes) versions[k].push({ w: t, v: T.writes[k], step: s });
      T.done = true;
      label = "commit";
    }
    const committed: Record<Key, Version> = {};
    for (const k in versions) committed[k] = versions[k][versions[k].length - 1];
    steps.push({ t, kind: op[1], label, committed, tx: structuredClone(tx) });
  });
  // Label each write with the version index it ended up installing.
  h.ops.forEach((op, i) => {
    if (op[1] !== "w") return;
    const key = op[2];
    const idx = versions[key].findIndex((v) => v.w === op[0]);
    steps[i].label = `w(${key}${sub(idx)}, ${versions[key][idx].v})`;
  });
  const edges: Edge[] = [];
  for (const k in versions) {
    const vs = versions[k];
    for (let i = 1; i + 1 < vs.length; i++) {
      const [a, b] = [vs[i].w as TxId, vs[i + 1].w as TxId];
      if (a !== b) edges.push({ from: a, to: b, type: "ww", key: k, at: vs[i + 1].step, why: `${b} overwrote ${a}'s ${k}${sub(i)} with ${k}${sub(i + 1)}` });
    }
  }
  for (const r of reads) {
    const vs = versions[r.key], ver = vs[r.idx];
    if (ver.w !== "T0" && ver.w !== r.t) edges.push({ from: ver.w, to: r.t, type: "wr", key: r.key, at: r.step, why: `${r.t} read ${ver.w}'s ${r.key}${sub(r.idx)}` });
    const next = vs[r.idx + 1];
    if (next && next.w !== r.t) edges.push({ from: r.t, to: next.w as TxId, type: "rw", key: r.key, at: Math.max(r.step, next.step), why: `${r.t} read ${r.key}${sub(r.idx)}, and ${next.w} installed the next version ${r.key}${sub(r.idx + 1)}` });
  }
  return { steps, edges, versions };
}

// Simple cycles in the edge multigraph, each reported once by its lowest edge index.
export function findCycles(edges: readonly Edge[]): Cycle[] {
  const out: number[][] = [];
  const walk = (start: number, node: TxId, path: number[], seen: Set<TxId>) => {
    edges.forEach((e, i) => {
      if (e.from !== node || i < start) return;
      if (e.to === edges[start].from) { out.push([...path, i]); return; }
      if (seen.has(e.to)) return;
      seen.add(e.to); walk(start, e.to, [...path, i], seen); seen.delete(e.to);
    });
  };
  edges.forEach((e, i) => walk(i, e.to, [i], new Set([e.from, e.to])));
  return out.filter((c) => c[0] === Math.min(...c)).flatMap((c) => {
    if (edges[c[0]].from === edges[c[0]].to) return [];
    const rw = c.filter((i) => edges[i].type === "rw").length;
    const wr = c.some((i) => edges[i].type === "wr");
    const anomaly: Anomaly = rw === 0 ? (wr ? "G1c" : "G0") : rw === 1 ? "G-single" : "G2-item";
    return [{ edges: c, anomaly }];
  });
}

export const allows = (model: ModelId, cycles: readonly Cycle[]) =>
  !cycles.some((c) => (models[model].forbids as readonly Anomaly[]).includes(c.anomaly));

function arc(from: TxId, k: number) {
  const right = from === "T1";
  const x1 = right ? 104 : 236, x2 = right ? 236 : 104;
  const y0 = right ? 92 : 118;
  const bend = right ? -(46 + k * 34) : 46 + k * 34;
  const cy = 105 + bend * 1.25 + (right ? -13 : 13);
  return { d: `M${x1},${y0} Q170,${cy} ${x2},${y0}`, lx: 170, ly: (y0 + 2 * cy + y0) / 4 };
}

const runs = { lost: run(histories.lost), skew: run(histories.skew) };

export function view(hid: HistoryId, mid: ModelId, requested: number) {
  const h: History = histories[hid], R = runs[hid], M = models[mid];
  const n = h.ops.length;
  const s = Math.max(0, Math.min(n, requested));
  const done = s === n;
  const cyc = done ? findCycles(R.edges) : [];
  const cycSet = new Set(cyc.flatMap((c) => c.edges.map((i) => R.edges[i])));
  const cycTx = new Set<TxId>();
  cycSet.forEach((e) => { cycTx.add(e.from); cycTx.add(e.to); });

  const rows = R.steps.map((st, i) => ({
    tx: st.t,
    label: st.label,
    commit: st.kind === "c",
    when: i + 1 > s ? "future" : i + 1 === s ? "now" : "past",
    involved: done && cycTx.has(st.t) && st.kind !== "c",
  }));

  const per: Record<string, number> = {};
  const edges = R.edges.filter((e) => e.at <= s).map((e) => {
    const k = (per[e.from + e.to] = (per[e.from + e.to] ?? -1) + 1);
    return { ...arc(e.from, k), label: `${e.type} ${e.key}`, tone: cycSet.has(e) ? "cyc" : e.at === s ? "new" : "" };
  });

  let explain: string;
  if (s === 0) explain = "Reads see the latest committed version; writes install a new version when their transaction commits.";
  else {
    const st = R.steps[s - 1];
    const fresh = R.edges.filter((e) => e.at === s);
    explain = `<b>${st.t}: ${st.label}.</b> `;
    if (st.kind === "c") explain += `${st.t}'s writes become committed versions. `;
    if (fresh.length) explain += fresh.map((e) => `${e.why}, so <b>${e.from} → ${e.to}</b> (${e.type}): ${e.from} must come first in any serial order.`).join(" ");
    else if (st.kind === "r" && R.edges.some((e) => e.type === "rw" && e.from === st.t && e.at > s)) explain += "This read becomes an anti-dependency once a later version of the key commits.";
    else if (st.kind === "r") explain += "It reads the initial version, so no edge yet.";
    else if (st.kind === "w") explain += "Not visible to anyone until commit.";
    if (done && hid === "lost") explain += " T1 read x₀ too, but the next version is T1's own, so there is no T1 → T2 rw edge.";
  }

  const last = R.steps[s - 1];
  const committed = last ? last.committed : Object.fromEntries(Object.entries(R.versions).map(([k, vs]) => [k, vs[0]]));
  const database = Object.entries(committed).map(([k, v]) => ({ key: `${k}${sub(R.versions[k].indexOf(v))}`, value: v.v, by: v.w }));
  const seen = (["T1", "T2"] as const).flatMap((t) => {
    const tx = last?.tx[t];
    if (!tx) return [];
    const loc = Object.entries(tx.local).map(([k, v]) => `${k}=${v}`).join(", ");
    return [{ tx: t, text: tx.done ? "committed" : loc || "–" }];
  });

  const finals = Object.fromEntries(Object.entries(committed).map(([k, v]) => [k, v.v]));
  const inv = done ? h.invariant(finals) : undefined;
  const invariant = {
    name: h.invariantName,
    state: !inv ? "pending" : inv.ok ? "ok" : "bad",
    text: !inv ? "Checked after the last commit." : `${inv.ok ? "Holds. " : "Violated. "}${inv.text}`,
  };

  let verdict: { tone: "pending" | "good" | "bad"; html: string };
  if (!done) verdict = { tone: "pending", html: `The checker runs on the complete history. <b>${n - s}</b> step${n - s === 1 ? "" : "s"} to go.` };
  else if (!cyc.length) verdict = { tone: "good", html: "<b>No cycle.</b> The history is serializable." };
  else {
    const c = cyc[0];
    const path = c.edges.map((i) => R.edges[i]);
    const ring = path.map((e) => e.from).concat(path[0].from).join(" → ");
    const rw = path.filter((e) => e.type === "rw").length;
    const desc = `Cycle ${ring} with ${rw} rw edge${rw === 1 ? "" : "s"}: <code>${c.anomaly}</code>.`;
    verdict = allows(mid, cyc)
      ? { tone: "good", html: `<b>Allowed by ${M.name.toLowerCase()}.</b> ${desc} This model does not forbid <code>${c.anomaly}</code>, so the anomaly commits.` }
      : { tone: "bad", html: `<b>Not ${M.name.toLowerCase()}.</b> ${desc} No serial order puts each transaction before the other.` };
  }

  const matrix = (Object.keys(models) as ModelId[]).map((id) => ({
    id,
    name: models[id].name,
    state: !done ? "pending" : allows(id, cyc) ? "allowed" : "violated",
    current: id === mid,
  }));

  return { setup: h.setup, count: `${s} / ${n}`, done, rows, edges, explain, database, seen, invariant, verdict, matrix };
}
