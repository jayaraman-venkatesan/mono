"""Compare two harness result folders. Run with: python3 -I compare.py <folder A> <folder B>

For each benchmark it prints the median allocated bytes per operation, the spread
(max - min) across launches, the launch count, and the delta B - A. A delta no larger
than the bigger of the two spreads is "not a result". So is any delta when a side has
fewer than 5 launches, the proof standard's minimum.
"""
import json
import pathlib
import statistics
import sys

PROOF_LAUNCHES = 5


def load(folder):
    doc = json.loads((folder / "bench-launches.json").read_text())
    runs = {
        b["name"]: [l["allocatedBytesPerOp"] for l in b["launches"] if l.get("allocatedBytesPerOp") is not None]
        for b in doc["benchmarks"]
    }
    return doc.get("versions", {}), runs


def number(value, sign=False):
    text = f"{value:+.1f}" if sign else f"{value:.1f}"
    return text[:-2] if text.endswith(".0") else text


def recorder_line(a, b):
    paths = [a / "recorder.txt", b / "recorder.txt"]
    missing = [side for side, path in zip("AB", paths) if not path.exists()]
    if missing:
        return f"recorder: missing in {' and '.join(missing)}"
    lines_a = paths[0].read_bytes().split(b"\n")
    lines_b = paths[1].read_bytes().split(b"\n")
    if lines_a == lines_b:
        return f"recorder: identical ({len(lines_a)} lines)"
    first = next((i for i, (x, y) in enumerate(zip(lines_a, lines_b)) if x != y), min(len(lines_a), len(lines_b)))
    return f"recorder: differs at line {first + 1}"


def main(argv):
    if len(argv) != 3:
        print(__doc__.strip(), file=sys.stderr)
        return 2
    a, b = pathlib.Path(argv[1]), pathlib.Path(argv[2])
    versions_a, runs_a = load(a)
    versions_b, runs_b = load(b)
    print(f"A: {a}  {versions_a}")
    print(f"B: {b}  {versions_b}")

    header = ["benchmark", "A-median", "A-spread", "A-n", "B-median", "B-spread", "B-n", "delta", "verdict"]
    rows, notes = [], []
    for name in sorted(runs_a.keys() | runs_b.keys()):
        if name not in runs_b or name not in runs_a:
            notes.append(f"{name} only in {'A' if name in runs_a else 'B'}")
            continue
        xs, ys = runs_a[name], runs_b[name]
        empty = [side for side, values in (("A", xs), ("B", ys)) if not values]
        if empty:
            notes.append(f"{name} has no successful launch in {' and '.join(empty)}")
            continue
        median_a, median_b = statistics.median(xs), statistics.median(ys)
        spread_a, spread_b = max(xs) - min(xs), max(ys) - min(ys)
        delta = median_b - median_a
        if abs(delta) <= max(spread_a, spread_b):
            verdict = "not a result"
        elif min(len(xs), len(ys)) < PROOF_LAUNCHES:
            verdict = f"not a result (under {PROOF_LAUNCHES} launches)"
        else:
            verdict = "result"
        rows.append([name, number(median_a), number(spread_a), str(len(xs)),
                     number(median_b), number(spread_b), str(len(ys)), number(delta, sign=True), verdict])

    widths = [max(len(r[i]) for r in [header] + rows) for i in range(len(header) - 1)]
    for r in [header] + rows:
        cells = [r[0].ljust(widths[0])] + [c.rjust(w) for c, w in zip(r[1:-1], widths[1:])] + [r[-1]]
        print("  ".join(cells))
    for note in notes:
        print(note)
    fewest = min([len(v) for v in runs_a.values()] + [len(v) for v in runs_b.values()], default=0)
    if fewest < PROOF_LAUNCHES:
        print(f"note: a side has {fewest} launch(es); the proof standard needs {PROOF_LAUNCHES}")
    print(recorder_line(a, b))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
