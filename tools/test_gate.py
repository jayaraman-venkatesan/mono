import json
import re
import sys
import unittest

import gate
from gitrepo import TOOLS, RepoTest

CI = TOOLS.parent / ".github" / "workflows" / "ci.yml"


def needs(workflow=(), matrix=(), **results):
    """The `needs` context for a run that selected these projects. None removes a job."""
    results = {"select": "success", "tools": "success", "secrets": "success", "site": "success",
               "mise": "success" if matrix else "skipped"} | results
    context = {job.replace("_", "-"): {"result": result, "outputs": {}}
               for job, result in results.items() if result}
    if results["select"] == "success":
        context["select"]["outputs"] = {
            "all": json.dumps(sorted([*workflow, *matrix])), "mise": json.dumps(sorted(matrix))}
    return context


class GateTest(unittest.TestCase):
    def assert_passes(self, context):
        self.assertEqual(gate.problems(context), [])

    def assert_fails(self, context, *mentions):
        found = gate.problems(context)
        self.assertEqual(len(found), 1, found)
        for mention in mentions:
            self.assertIn(mention, found[0])

    def test_nothing_selected(self):
        self.assert_passes(needs())
        self.assert_passes(needs(project_app="skipped"))

    def test_unselected_project_skips_pass(self):
        self.assert_passes(needs(workflow=["lib"], project_lib="success", project_app="skipped"))

    def test_selected_projects_succeed(self):
        self.assert_passes(needs(workflow=["app"], project_app="success"))
        self.assert_passes(needs(matrix=["lib"]))
        self.assert_passes(needs(workflow=["app"], matrix=["lib"], project_app="success"))

    def test_any_failed_or_cancelled_job(self):
        for result in ["failure", "cancelled"]:
            with self.subTest(result):
                self.assert_fails(needs(project_app=result), "project-app", result)
                self.assert_fails(needs(site=result), "site", result)
                self.assert_fails(needs(mise=result), "mise", result)

    def test_unknown_result_is_not_a_pass(self):
        self.assert_fails(needs(project_app="neutral"), "project-app", "neutral")

    def test_required_jobs_must_succeed(self):
        for job in ["select", "tools", "secrets", "site"]:
            for result in ["failure", "cancelled", "skipped", None]:
                with self.subTest(job=job, result=result):
                    self.assert_fails(needs(**{job: result}), job, result or "absent")

    def test_selected_project_whose_job_did_not_succeed(self):
        for result in ["skipped", "failure", "cancelled", None]:
            with self.subTest(result):
                self.assert_fails(needs(workflow=["app"], project_app=result),
                                  "project-app", result or "absent")

    def test_mise_success_does_not_cover_a_workflow_project(self):
        self.assert_fails(needs(workflow=["app"], matrix=["lib"], project_app="skipped"),
                          "project-app", "skipped")

    def test_mise_matrix_that_did_not_succeed(self):
        for result in ["skipped", "failure", "cancelled", None]:
            with self.subTest(result):
                self.assert_fails(needs(matrix=["lib"], mise=result), "mise", result or "absent")

    def test_unreadable_selection(self):
        for outputs in [{}, {"all": "", "mise": ""}, {"all": "[]"}, {"all": "[", "mise": "[]"}]:
            with self.subTest(outputs):
                context = needs()
                context["select"]["outputs"] = outputs
                self.assert_fails(context, "select")

    def test_every_problem_is_reported(self):
        found = gate.problems(needs(workflow=["app"], secrets="failure", project_app="skipped"))
        self.assertEqual(len(found), 2, found)


class CommandTest(RepoTest):
    def gate(self, context):
        return self.run_tool([sys.executable, TOOLS / "gate.py"], self.tmp, {"NEEDS": context})

    def test_green(self):
        done = self.gate(json.dumps(needs()))
        self.assertEqual(done.returncode, 0, done.stderr)

    def test_red_prints_why(self):
        done = self.gate(json.dumps(needs(workflow=["app"], project_app="skipped")))
        self.assertNotEqual(done.returncode, 0)
        self.assertIn("project-app", done.stdout + done.stderr)
        self.assertIn("app was selected", done.stdout + done.stderr)

    def test_unreadable_needs_is_red(self):
        for context in ["", "{}", "not json"]:
            with self.subTest(context):
                self.assertNotEqual(self.gate(context).returncode, 0)


class WorkflowTest(unittest.TestCase):
    def test_gate_needs_every_other_job(self):
        jobs_block = CI.read_text().split("\njobs:\n")[1]
        jobs = re.split(r"^  ([\w-]+):\n", jobs_block, flags=re.M)[1:]
        bodies = dict(zip(jobs[::2], jobs[1::2]))
        listed = re.search(r"^    needs: \[(.*)\]$", bodies.pop("gate"), flags=re.M)[1].split(", ")
        self.assertEqual(sorted(listed), sorted(bodies))
        self.assertLessEqual(set(gate.REQUIRED), set(bodies))
