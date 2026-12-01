import json
import sys
import tempfile
import unittest
from pathlib import Path

import affected
from affected import Project
from gitrepo import TOOLS, Repo, RepoTest

PROJECTS = {
    p.id: p
    for p in [
        Project("lib", "mise", ()),
        Project("app", "workflow", ("lib",)),
        Project("quiet", "none", ("app",)),
        Project("top", "mise", ("quiet",)),
        Project("lone", "mise", ()),
        Project("essay", "none", ()),
        Project("sinkhorn", "mise", ()),
        Project("sinkhorn-lab", "mise", ()),
    ]
}
EVERY = ["app", "lib", "lone", "sinkhorn", "sinkhorn-lab", "top"]


class SelectTest(unittest.TestCase):
    def assert_selects(self, path, expected):
        with self.subTest(path):
            self.assertEqual(affected.select(PROJECTS, [path]).all, expected)

    def test_project_file_selects_project_and_transitive_dependents(self):
        self.assert_selects("projects/lib/src/a.cs", ["app", "lib", "top"])
        self.assert_selects("projects/app/a", ["app", "top"])
        self.assert_selects("projects/lone/a", ["lone"])

    def test_mise_holds_only_the_selected_mise_projects(self):
        self.assertEqual(affected.select(PROJECTS, ["projects/lib/a"]).mise, ["lib", "top"])
        self.assertEqual(affected.select(PROJECTS, ["projects/app/a"]).mise, ["top"])
        self.assertEqual(affected.select(PROJECTS, ["README.md"]).mise, [])

    def test_unchecked_project_is_not_selected_but_passes_changes_on(self):
        self.assert_selects("projects/quiet/a", ["top"])
        self.assert_selects("projects/essay/page.md", [])
        self.assert_selects("projects/essay/a", [])

    def test_page_and_media_select_nothing(self):
        self.assert_selects("projects/lib/page.md", [])
        self.assert_selects("projects/lib/media/shot.png", [])
        self.assert_selects("projects/lib/media/deep/shot.png", [])

    def test_only_the_projects_own_page_and_media_are_exempt(self):
        for path in ["docs/page.md", "docs/media/a.png", "page.md.bak", "media.txt", "media",
                     "project.toml", "Page.md"]:
            self.assert_selects(f"projects/lone/{path}", ["lone"])

    def test_workflow_selects_its_project_without_dependents(self):
        self.assert_selects(".github/workflows/project-lib.yml", ["lib"])
        self.assert_selects(".github/workflows/lib-release.yml", ["lib"])
        self.assert_selects(".github/workflows/project-sinkhorn-lab.yml", ["sinkhorn-lab"])
        self.assert_selects(".github/workflows/sinkhorn-e2e.yml", ["sinkhorn"])
        self.assert_selects(".github/workflows/project-quiet.yml", [])

    def test_workflow_prefix_shared_by_two_ids_selects_both(self):
        self.assert_selects(".github/workflows/sinkhorn-lab-e2e.yml", ["sinkhorn", "sinkhorn-lab"])

    def test_shared_files_select_everything(self):
        for path in [".github/workflows/ci.yml", "tools/affected.py", "tools/deep/file"]:
            self.assert_selects(path, EVERY)

    def test_other_files_select_nothing(self):
        for path in ["README.md", "site/src/a.ts", "docs/architecture.md", "projects/README.md",
                     "projects/unknown/a", "toolsmith/a", "tools", "projects/lone",
                     ".github/workflows/site-deploy.yml", ".github/workflows/lib.yml",
                     ".github/workflows/library-x.yml", ".github/workflows/project-lib-x.yml",
                     ".github/workflows/lib-x.txt", ".github/workflows/deep/ci.yml",
                     "x/projects/lib/a", "x/tools/a"]:
            self.assert_selects(path, [])

    def test_unknown_change_set_selects_everything(self):
        selection = affected.select(PROJECTS, None)
        self.assertEqual(selection.all, EVERY)
        self.assertEqual(selection.mise, ["lib", "lone", "sinkhorn", "sinkhorn-lab", "top"])

    def test_changes_combine_sorted_without_duplicates(self):
        changed = ["projects/top/a", "projects/lone/a", "projects/lib/a", "projects/lib/b"]
        self.assertEqual(affected.select(PROJECTS, changed).all, ["app", "lib", "lone", "top"])

    def test_long_chain_and_many_files(self):
        size = 5000
        chain = {f"p{i}": Project(f"p{i}", "mise", (f"p{i - 1}",) if i else ()) for i in range(size)}
        changed = [f"projects/p0/{i}" for i in range(50_000)]
        self.assertEqual(len(affected.select(chain, changed).all), size)


class LoadTest(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.projects = Path(directory.name)

    def manifest(self, project, text):
        (self.projects / project).mkdir()
        (self.projects / project / "project.toml").write_text(text)

    def assert_error(self, *mentions):
        with self.assertRaises(affected.ManifestError) as raised:
            affected.load(self.projects)
        for mention in mentions:
            self.assertIn(mention, str(raised.exception))

    def test_reads_every_kind(self):
        self.manifest("a", 'kind = "native"\nci = "mise"\n')
        self.manifest("b", 'kind = "imported"\nci = "workflow"\ndepends_on = ["a"]\n')
        self.manifest("c", 'kind = "snapshot"\nci = "none"\n')
        self.manifest("d", 'kind = "writeup"\n')
        self.assertEqual(affected.load(self.projects), {
            "a": Project("a", "mise", ()),
            "b": Project("b", "workflow", ("a",)),
            "c": Project("c", "none", ()),
            "d": Project("d", "none", ()),
        })

    def test_directory_without_manifest_is_not_a_project(self):
        (self.projects / "imported-first").mkdir()
        self.assertEqual(affected.load(self.projects), {})

    def test_missing_projects_directory_is_empty(self):
        self.assertEqual(affected.load(self.projects / "absent"), {})

    def test_unknown_dependency(self):
        self.manifest("a", 'kind = "native"\nci = "mise"\ndepends_on = ["ghost"]\n')
        self.assert_error("a", "ghost")

    def test_cycle(self):
        self.manifest("a", 'kind = "native"\nci = "mise"\ndepends_on = ["b"]\n')
        self.manifest("b", 'kind = "native"\nci = "none"\ndepends_on = ["a"]\n')
        self.assert_error("cycle", "a", "b")

    def test_self_dependency(self):
        self.manifest("a", 'kind = "native"\nci = "mise"\ndepends_on = ["a"]\n')
        self.assert_error("cycle", "a")

    def test_unknown_ci(self):
        self.manifest("a", 'kind = "native"\nci = "jenkins"\n')
        self.assert_error("a", "ci", "jenkins")

    def test_missing_ci(self):
        self.manifest("a", 'kind = "native"\n')
        self.assert_error("a", "ci")

    def test_missing_kind(self):
        self.manifest("a", 'ci = "mise"\n')
        self.assert_error("a", "kind")

    def test_unknown_kind(self):
        self.manifest("a", 'kind = "idea"\nci = "mise"\n')
        self.assert_error("a", "kind", "idea")

    def test_writeup_cannot_carry_code_fields(self):
        self.manifest("a", 'kind = "writeup"\nci = "mise"\n')
        self.assert_error("a", "ci")

    def test_depends_on_must_be_a_list_of_ids(self):
        self.manifest("b", 'kind = "native"\nci = "mise"\n')
        self.manifest("a", 'kind = "native"\nci = "mise"\ndepends_on = "b"\n')
        self.assert_error("projects/a/", "depends_on")
        (self.projects / "a" / "project.toml").write_text('kind = "native"\nci = "mise"\ndepends_on = [1]\n')
        self.assert_error("projects/a/", "depends_on")

    def test_invalid_toml(self):
        self.manifest("a", "kind = \n")
        self.assert_error("projects/a/project.toml")

    def test_id_unusable_as_a_job_name(self):
        self.manifest("Bad.Name", 'kind = "native"\nci = "mise"\n')
        self.assert_error("Bad.Name")


class CommandTest(RepoTest):
    def setUp(self):
        super().setUp()
        self.repo = Repo(self.tmp / "repo")
        self.repo.commit("start", {
            "projects/lib/project.toml": 'kind = "native"\nci = "mise"\n',
            "projects/lib/a.txt": "lib\n" * 20,
            "projects/app/project.toml": 'kind = "native"\nci = "workflow"\ndepends_on = ["lib"]\n',
            "projects/lone/project.toml": 'kind = "native"\nci = "mise"\n',
            "README.md": "readme\n",
        })
        self.base = self.repo.git("rev-parse", "HEAD")

    def affected(self, *args):
        return self.run_tool([sys.executable, TOOLS / "affected.py", *args], self.repo.path)

    def assert_output(self, all_ids, mise_ids, *args):
        done = self.affected(*args)
        self.assertEqual(done.returncode, 0, done.stderr)
        self.assertEqual(done.stdout, f"all={json.dumps(all_ids)}\nmise={json.dumps(mise_ids)}\n")

    def assert_everything(self, *args):
        self.assert_output(["app", "lib", "lone"], ["lib", "lone"], *args)

    def test_changed_file(self):
        self.repo.commit("change", {"projects/lib/b.txt": "b\n"})
        self.assert_output(["app", "lib"], ["lib"], self.base)

    def test_no_change(self):
        self.assert_output([], [], self.base)

    def test_deleted_file(self):
        self.repo.git("rm", "-q", "projects/lib/a.txt")
        self.repo.commit("delete")
        self.assert_output(["app", "lib"], ["lib"], self.base)

    def test_rename_counts_on_both_sides(self):
        self.repo.git("mv", "projects/lib/a.txt", "projects/lone/a.txt")
        self.repo.commit("rename")
        self.assert_output(["app", "lib", "lone"], ["lib", "lone"], self.base)

    def test_rename_out_of_a_project(self):
        self.repo.git("mv", "projects/lib/a.txt", "a.txt")
        self.repo.commit("rename")
        self.assert_output(["app", "lib"], ["lib"], self.base)

    def test_odd_file_names(self):
        self.repo.commit("odd", {'projects/lone/new\nline "quoted" 日本語.txt': "x\n"})
        self.assert_output(["lone"], ["lone"], self.base)

    def test_changes_that_are_only_on_the_base_side_do_not_count(self):
        self.repo.git("checkout", "-q", "-b", "topic")
        self.repo.commit("topic", {"projects/lone/b.txt": "b\n"})
        self.repo.git("checkout", "-q", "main")
        moved = self.repo.commit("main moves", {"projects/lib/b.txt": "b\n"})
        self.repo.git("checkout", "-q", "topic")
        self.assert_output(["lone"], ["lone"], moved)

    def test_uncommitted_changes_do_not_count(self):
        self.repo.write("projects/lone/a.txt")
        self.assert_output([], [], self.base)

    def test_submodule_bump_counts_even_when_gitmodules_hides_it(self):
        self.repo.commit("modules", {
            ".gitmodules": '[submodule "s"]\n\tpath = projects/lone/s\n\turl = ./s\n\tignore = all\n'})
        self.repo.git("update-index", "--add", "--cacheinfo", f"160000,{'1' * 40},projects/lone/s")
        base = self.repo.commit("pin")
        self.repo.git("update-index", "--cacheinfo", f"160000,{'2' * 40},projects/lone/s")
        self.repo.commit("bump")
        self.assert_output(["lone"], ["lone"], base)

    def test_missing_zero_or_unknown_base_selects_everything(self):
        self.repo.commit("docs", {"README.md": "changed\n"})
        self.assert_output([], [], self.base)
        self.assert_everything()
        self.assert_everything("")
        self.assert_everything("0" * 40)
        self.assert_everything("1234567890" * 4)
        self.assert_everything("no-such-branch")

    def test_base_with_unrelated_history_selects_everything(self):
        self.repo.git("checkout", "-q", "--orphan", "other")
        other = self.repo.commit("other")
        self.repo.git("checkout", "-q", "main")
        self.assert_everything(other)

    def test_without_projects_prints_empty_arrays(self):
        empty = Repo(self.tmp / "empty")
        empty.commit("start", {"tools/a": "a\n"})
        self.repo = empty
        self.assert_output([], [])

    def test_invalid_manifest_fails_with_a_message_and_no_output(self):
        self.repo.commit("break", {"projects/lone/project.toml": 'kind = "native"\nci = "nope"\n'})
        done = self.affected(self.base)
        self.assertNotEqual(done.returncode, 0)
        self.assertEqual(done.stdout, "")
        self.assertIn("lone", done.stderr)
        self.assertNotIn("Traceback", done.stderr)

    def test_deleting_a_project_that_others_need_fails(self):
        self.repo.git("rm", "-q", "-r", "projects/lib")
        self.repo.commit("delete lib")
        done = self.affected(self.base)
        self.assertNotEqual(done.returncode, 0)
        self.assertIn("lib", done.stderr)
