import json
import pathlib
import shutil
import subprocess
import sys
import tempfile
import unittest

COMPARE = pathlib.Path(__file__).resolve().parent / "compare.py"


def write_run(folder, launches_by_name, recorder=None):
    folder.mkdir(parents=True)
    benchmarks = [
        {"name": name, "launches": [{"allocatedBytesPerOp": b, "operations": 32} for b in launches]}
        for name, launches in launches_by_name.items()
    ]
    doc = {"versions": {"marten": "9.51.0", "npgsql": "9.0.4"}, "benchmarks": benchmarks}
    (folder / "bench-launches.json").write_text(json.dumps(doc))
    if recorder is not None:
        (folder / "recorder.txt").write_text(recorder)


def compare(a, b):
    done = subprocess.run(
        [sys.executable, "-I", str(COMPARE), str(a), str(b)],
        capture_output=True, text=True, check=True,
    )
    return done.stdout


def row(output, name):
    lines = [line for line in output.splitlines() if line.startswith(name + " ")]
    if len(lines) != 1:
        raise AssertionError(f"expected one row for {name!r} in:\n{output}")
    return lines[0].split()


class CompareTests(unittest.TestCase):
    def setUp(self):
        self.tmp = pathlib.Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.tmp)

    def test_delta_inside_spread_is_not_a_result(self):
        write_run(self.tmp / "a", {"Append(K=1)": [100, 110, 105]})
        write_run(self.tmp / "b", {"Append(K=1)": [104, 106, 108]})

        cells = row(compare(self.tmp / "a", self.tmp / "b"), "Append(K=1)")

        # name, A median, A spread, A n, B median, B spread, B n, delta, verdict...
        self.assertEqual(cells[1:8], ["105", "10", "3", "106", "4", "3", "+1"])
        self.assertEqual(" ".join(cells[8:]), "not a result")

    def test_delta_outside_spread_is_reported(self):
        write_run(self.tmp / "a", {"Append(K=1)": [100, 104, 102, 101, 103]})
        write_run(self.tmp / "b", {"Append(K=1)": [50, 51, 49, 50, 50]})

        cells = row(compare(self.tmp / "a", self.tmp / "b"), "Append(K=1)")

        self.assertEqual(cells[1:8], ["102", "4", "5", "50", "2", "5", "-52"])
        self.assertEqual(" ".join(cells[8:]), "result")

    def test_delta_outside_spread_with_under_five_launches_is_not_a_result(self):
        write_run(self.tmp / "a", {"Append(K=1)": [100, 104, 102, 101, 103]})
        write_run(self.tmp / "b", {"Append(K=1)": [50, 51]})

        cells = row(compare(self.tmp / "a", self.tmp / "b"), "Append(K=1)")

        self.assertEqual(" ".join(cells[8:]), "not a result (under 5 launches)")

    def test_equal_runs_with_no_spread_are_not_a_result(self):
        write_run(self.tmp / "a", {"Upsert(DocumentBytes=2048)": [700, 700]})
        write_run(self.tmp / "b", {"Upsert(DocumentBytes=2048)": [700, 700]})

        cells = row(compare(self.tmp / "a", self.tmp / "b"), "Upsert(DocumentBytes=2048)")

        self.assertEqual(cells[7], "+0")
        self.assertEqual(" ".join(cells[8:]), "not a result")

    def test_benchmark_on_one_side_only_is_named(self):
        write_run(self.tmp / "a", {"Append(K=1)": [100], "Aggregate(N=10)": [900]})
        write_run(self.tmp / "b", {"Append(K=1)": [100]})

        output = compare(self.tmp / "a", self.tmp / "b")

        self.assertIn("Aggregate(N=10) only in A", output)

    def test_benchmark_whose_launches_all_failed_is_named(self):
        write_run(self.tmp / "a", {"Append(K=1)": [100, 101], "Aggregate(N=10)": [900, 901]})
        write_run(self.tmp / "b", {"Append(K=1)": [100, 101], "Aggregate(N=10)": []})

        output = compare(self.tmp / "a", self.tmp / "b")

        self.assertIn("Aggregate(N=10) has no successful launch in B", output)
        self.assertEqual(row(output, "Append(K=1)")[8:], ["not", "a", "result"])

    def test_recorder_files_are_compared(self):
        write_run(self.tmp / "a", {"Append(K=1)": [100]}, recorder="P select 1\nB $1 int4 1\n")
        write_run(self.tmp / "b", {"Append(K=1)": [100]}, recorder="P select 1\nB $1 int4 2\n")
        write_run(self.tmp / "c", {"Append(K=1)": [100]}, recorder="P select 1\nB $1 int4 1\n")

        self.assertIn("recorder: differs at line 2", compare(self.tmp / "a", self.tmp / "b"))
        self.assertIn("recorder: identical", compare(self.tmp / "a", self.tmp / "c"))


if __name__ == "__main__":
    unittest.main()
