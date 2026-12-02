import shutil
import subprocess
import sys
import unittest

from gitrepo import ENV, FAKE_TOKEN, LEAK, TOOLS, Repo, RepoTest, user_config


def person(name, when):
    return {f"GIT_{role}_{field}": value for role, who in [("AUTHOR", name), ("COMMITTER", f"{name} C")]
            for field, value in [("NAME", who), ("EMAIL", f"{name.lower()}@example.invalid"), ("DATE", when)]}


class ImportCase(RepoTest):
    tools = TOOLS

    def setUp(self):
        super().setUp()
        self.scratch = self.tmp / "scratch dir"
        self.scratch.mkdir()
        self.mono = Repo(self.tmp / "mono")
        self.mono.commit("start", {"README.md": "mono\n"})

    def run_import(self, source, prefix="projects/demo", branch="main", mono=None, repo="octo/demo", cwd=None,
                   env=None):
        env = {"TMPDIR": str(self.scratch)} | ({"REPO": repo} if repo else {}) | (env or {})
        return self.run_tool(["bash", self.tools / "import.sh", getattr(source, "path", source), prefix, branch],
                             cwd or (mono or self.mono).path, env)

    def import_ok(self, *args, **kwargs):
        done = self.run_import(*args, **kwargs)
        self.assertEqual(done.returncode, 0, done.stdout + done.stderr)
        self.assertEqual(list(self.scratch.iterdir()), [], "temporary clones must not stay behind")
        return done

    def assert_refused(self, *args, mentions=(), mono=None, **kwargs):
        mono = mono or self.mono
        before = mono.git("rev-parse", "HEAD"), mono.git("status", "--porcelain"), mono.git("for-each-ref")
        done = self.run_import(*args, mono=mono, **kwargs)
        self.assertNotEqual(done.returncode, 0, done.stdout)
        self.assertEqual(
            (mono.git("rev-parse", "HEAD"), mono.git("status", "--porcelain"), mono.git("for-each-ref")), before)
        for mention in mentions:
            self.assertIn(mention, done.stderr)
        self.assertEqual(list(self.scratch.iterdir()), [])
        return done

    def simple_source(self, name="source"):
        source = Repo(self.tmp / name)
        source.commit("first (#1)", {"a.txt": f"{name}\n"})
        return source

    def rich_source(self):
        """Merges, an unmerged branch, an empty commit, a tag and every kind of tree entry."""
        source = Repo(self.tmp / "rich")
        source.commit("start", {"README.md": "one\n"}, person("Ada", "1700000000 +0530"))
        source.git("checkout", "-q", "-b", "topic")
        source.commit("topic, closes #4", {"dir with space/naïve 日本語.txt": "x\n"},
                      person("Bo", "1700000100 -0800"))
        source.git("checkout", "-q", "main")
        source.git("merge", "-q", "--no-ff", "-m", "Merge pull request #7 from octo/topic", "topic",
                   env=person("Cy", "1700000200 +0000"))
        source.git("checkout", "-q", "-b", "parallel", "HEAD~1")
        source.commit("parallel", {"parallel.txt": "x\n"}, person("Di", "1700000300 +0100"))
        source.git("checkout", "-q", "main")
        source.git("merge", "-q", "--no-ff", "-m", "Merge parallel", "parallel",
                   env=person("Cy", "1700000400 +0000"))
        source.commit("empty commit", env=person("Ada", "1700000500 +0530"))
        source.write("run.sh", "#!/bin/sh\n")
        (source.path / "run.sh").chmod(0o755)
        (source.path / "link").symlink_to("dir with space/missing")
        source.git("add", "run.sh", "link")
        source.git("update-index", "--add", "--cacheinfo", f"160000,{'1' * 40},vendor/sub")
        source.commit("modes", env=person("Ada", "1700000600 +0530"))
        source.git("tag", "-a", "v1.0.0", "-m", "release")
        source.git("checkout", "-q", "-b", "wip/unmerged")
        source.commit("unfinished #9", {"wip.txt": "x\n"}, person("Ed", "1700000700 -0330"))
        source.git("checkout", "-q", "main")
        return source


class ImportTest(ImportCase):
    def test_first_import_keeps_the_whole_history(self):
        source = self.rich_source()
        start = self.mono.git("rev-parse", "HEAD")
        self.mono.git("config", "merge.ff", "only")
        done = self.import_ok(source)
        mono = self.mono

        self.assertEqual(mono.git("rev-parse", "HEAD:projects/demo"), source.git("rev-parse", "main^{tree}"))
        self.assertEqual(mono.lines("ls-tree", "--name-only", "HEAD"), ["README.md", "projects"])
        self.assertEqual(mono.git("rev-parse", "HEAD^1"), start)
        self.assertEqual(mono.git("rev-parse", "HEAD^2"), mono.git("rev-parse", "refs/import/demo/main"))
        self.assertEqual(mono.git("status", "--porcelain"), "")
        self.assertIn(source.git("rev-parse", "main"), done.stdout)
        self.assertIn(source.git("rev-parse", "main"), mono.git("log", "-1", "--format=%B"))

        entries = mono.git("ls-tree", "-r", "-z", "HEAD", "projects/demo/")
        for mode, name in [("100755", "run.sh"), ("120000", "link"), ("160000", "vendor/sub"),
                           ("100644", "dir with space/naïve 日本語.txt")]:
            self.assertRegex(entries, rf"{mode} \w+ \w+\tprojects/demo/{name}\0")

        imported = "--glob=refs/import/demo"
        graph = "--format=%an|%ae|%ad|%cn|%ce|%cd|%s"
        original = sorted(source.lines("log", "--branches", "--date=raw", graph))
        rewritten = sorted(mono.lines("log", imported, "--date=raw", graph))
        self.assertEqual(rewritten, [line.replace("#", "octo/demo#") for line in original])
        self.assertEqual(len(original), 8)

        def parent_counts(repo, refs):
            return sorted(len(line.split()) for line in repo.lines("log", refs, "--format=%P"))
        self.assertEqual(parent_counts(mono, imported), parent_counts(source, "--branches"))

        def trees(repo, refs, inside):
            return sorted(repo.git("rev-parse", commit + inside) for commit in repo.lines("rev-list", refs))
        self.assertEqual(trees(mono, imported, ":projects/demo"), trees(source, "--branches", "^{tree}"))

        self.assertEqual(mono.git("log", "--format=%s", "-1", "--", "projects/demo/README.md"), "start")
        self.assertEqual(mono.lines("for-each-ref", "--format=%(refname)", "refs/import"), [
            "refs/import/demo/main", "refs/import/demo/parallel", "refs/import/demo/topic",
            "refs/import/demo/wip/unmerged"])
        self.assertEqual(mono.git("tag"), "")

    def test_rerun_is_a_no_op(self):
        source = self.rich_source()
        self.import_ok(source)
        refs = self.mono.git("for-each-ref")
        done = self.import_ok(source)
        self.assertIn("no-op", done.stdout)
        self.assertEqual(self.mono.git("for-each-ref"), refs)

    def test_rerun_in_a_fresh_clone_is_a_no_op(self):
        source = self.rich_source()
        self.import_ok(source)
        clone = self.mono.clone(self.tmp / "clone")
        before = clone.git("rev-parse", "HEAD")
        self.assertIn("no-op", self.import_ok(source, mono=clone).stdout)
        self.assertEqual(clone.git("rev-parse", "HEAD"), before)

    def test_new_source_commits_merge_onto_the_earlier_import(self):
        source = self.simple_source()
        self.import_ok(source)
        first = self.mono.git("rev-parse", "refs/import/demo/main")
        self.mono.commit("local edit", {"projects/demo/local.txt": "kept\n"})
        source.commit("second", {"b.txt": "b\n"})
        self.import_ok(source)
        self.assertEqual(self.mono.git("rev-parse", "refs/import/demo/main^"), first)
        self.assertEqual(sorted(self.mono.lines("ls-tree", "--name-only", "HEAD", "projects/demo/")),
                         ["projects/demo/a.txt", "projects/demo/b.txt", "projects/demo/local.txt"])

    def test_source_branch_removed_later_leaves_no_stale_ref(self):
        source = self.simple_source()
        source.git("branch", "old")
        self.import_ok(source)
        source.git("branch", "-D", "old")
        self.import_ok(source)
        self.assertEqual(self.mono.lines("for-each-ref", "--format=%(refname)", "refs/import"),
                         ["refs/import/demo/main"])

    def test_site_prefix_and_other_default_branch(self):
        source = self.simple_source()
        source.git("branch", "-m", "main", "trunk")
        self.import_ok(source, prefix="site", branch="trunk")
        self.assertEqual(self.mono.git("rev-parse", "HEAD:site"), source.git("rev-parse", "trunk^{tree}"))
        self.mono.git("rev-parse", "--verify", "refs/import/site/trunk")

    def test_two_projects_with_the_same_empty_first_commit(self):
        for name in ["one", "two"]:
            source = Repo(self.tmp / name)
            source.commit("init", env=person("Ada", "1700000000 +0000"))
            source.git("tag", "v0")
            source.commit("content", {"a.txt": f"{name}\n"})
            self.import_ok(source, prefix=f"projects/{name}")
            self.assertEqual(self.mono.git("tag"), "")
            self.assertEqual(self.mono.git("rev-parse", f"HEAD:projects/{name}"),
                             source.git("rev-parse", "main^{tree}"))

    def record(self, commit="HEAD"):
        return self.mono.lines("log", "-1", "--format=%(trailers:only)", commit)

    def test_records_the_import(self):
        source = self.simple_source()
        self.import_ok(source)
        self.assertEqual(self.record(), [
            "Import-Repo: octo/demo", "Import-Prefix: projects/demo",
            f"Import-Source: {source.git('rev-parse', 'main')}", f"Import-Tip: {self.mono.git('rev-parse', 'HEAD^2')}"])

    def test_updates_after_a_pull_request_merge(self):
        source = self.simple_source()
        self.mono.git("checkout", "-q", "-b", "feature/import")
        self.import_ok(source)
        self.mono.git("checkout", "-q", "main")
        self.mono.commit("meanwhile", {"other.txt": "x\n"})
        self.mono.git("merge", "-q", "--no-ff", "-m", "Merge pull request #1", "feature/import")
        source.commit("second", {"b.txt": "b\n"})
        self.import_ok(source)
        self.assertEqual(self.mono.git("rev-parse", "HEAD:projects/demo"), source.git("rev-parse", "main^{tree}"))

    def test_refuses_a_source_whose_history_was_rewritten(self):
        source = self.simple_source()
        source.commit("second", {"old.txt": "old\n"})
        self.import_ok(source)
        source.git("reset", "-q", "--hard", "HEAD~1")
        self.assert_refused(source, mentions=["projects/demo", "rewritten"])
        source.commit("second again", {"new.txt": "new\n"})
        self.assert_refused(source, mentions=["projects/demo", "rewritten"])

    def test_refuses_another_repository_for_a_recorded_prefix(self):
        source = Repo(self.tmp / "source")
        source.commit("first", {"a.txt": "a\n"})
        fork = source.clone(self.tmp / "fork")
        self.import_ok(source)
        fork.commit("fork", {"fork.txt": "fork\n"})
        self.assert_refused(fork, repo="someone/fork", mentions=["projects/demo", "octo/demo"])

    def test_refuses_to_continue_a_reverted_import(self):
        source = self.simple_source()
        self.import_ok(source)
        self.mono.git("revert", "-m", "1", "--no-edit", "HEAD")
        self.assert_refused(source, mentions=["projects/demo", "removed"])
        source.commit("second", {"b.txt": "b\n"})
        self.assert_refused(source, mentions=["projects/demo", "removed"])
        self.mono.git("revert", "--no-edit", "HEAD")
        self.import_ok(source)
        self.assertEqual(self.mono.git("rev-parse", "HEAD:projects/demo"), source.git("rev-parse", "main^{tree}"))

    def test_only_an_import_merge_is_a_record(self):
        source = self.simple_source()
        self.import_ok(source, prefix="projects/first")
        tip = self.mono.git("rev-parse", "HEAD^2")
        trailers = f"Import-Repo: octo/demo\nImport-Prefix: projects/demo\nImport-Source: {tip}\nImport-Tip: {tip}"
        fake = self.simple_source("fake")
        fake.git("checkout", "-q", "-b", "side")
        fake.commit("side", {"side.txt": "x\n"})
        fake.git("checkout", "-q", "main")
        fake.git("merge", "-q", "--no-ff", "-m", f"merge\n\n{trailers}", "side")
        self.import_ok(fake, prefix="projects/fake", repo="octo/fake")
        self.mono.commit(f"by hand\n\n{trailers}", {"projects/demo/mine.txt": "mine\n"})
        self.assert_refused(source, mentions=["projects/demo"])

    def test_an_update_never_changes_another_project(self):
        license_text = "".join(f"line {i} of a shared license\n" for i in range(20))
        one, two = Repo(self.tmp / "one"), Repo(self.tmp / "two")
        one.commit("init", {"LICENSE": license_text, "a.txt": "one\n"})
        two.commit("init", {"LICENSE": license_text, "b.txt": "two\n"})
        self.import_ok(one, prefix="projects/one", repo="octo/one")
        self.import_ok(two, prefix="projects/two", repo="octo/two")
        self.mono.git("rm", "-q", "projects/one/LICENSE")
        self.mono.commit("drop one's LICENSE")
        one.commit("edit", {"LICENSE": license_text + "only for one\n"})
        done = self.run_import(one, prefix="projects/one", repo="octo/one")
        self.assertIn("conflicts with local changes to\nprojects/one/LICENSE\n", done.stderr)
        self.assertEqual(self.mono.git("status", "--porcelain", "projects/two"), "")

    def test_an_update_stays_in_a_folder_whose_files_moved_away(self):
        source = Repo(self.tmp / "source")
        source.commit("init", {"a.txt": "a\n"} | {f"workflows/{i}.yml": f"unique {i}\n" * 9 for i in range(4)})
        self.import_ok(source)
        (self.mono.path / ".github").mkdir()
        self.mono.git("mv", "projects/demo/workflows", ".github/workflows")
        self.mono.commit("move the workflows")
        source.commit("another", {"workflows/new.yml": "new\n"})
        self.import_ok(source)
        self.assertEqual(self.mono.lines("diff", "--name-only", "HEAD^1", "HEAD"), ["projects/demo/workflows/new.yml"])

    def test_refuses_a_file_in_the_way(self):
        for name, put in [("file", lambda path: path.write_text("file\n")),
                          ("link", lambda path: path.symlink_to("elsewhere"))]:
            with self.subTest(name):
                put(self.mono.path / "projects")
                self.mono.git("add", "projects")
                self.mono.commit("in the way")
                self.assert_refused(self.simple_source(name), mentions=["projects is not a folder"])
                self.mono.git("rm", "-q", "projects")
                self.mono.commit("out of the way")

    def test_a_git_that_detects_renames_anyway_changes_no_other_folder(self):
        source = Repo(self.tmp / "source")
        text = "".join(f"line {i}\n" for i in range(20))
        source.commit("init", {"a.txt": "a\n", "moved.txt": text})
        self.import_ok(source)
        (self.mono.path / "projects/other").mkdir()
        self.mono.git("mv", "projects/demo/moved.txt", "projects/other/moved.txt")
        self.mono.commit("move")
        source.commit("edit", {"moved.txt": text + "more\n"})
        env = self.shim("git", 'for a; do shift; case $a in recursive) a=ort;; no-renames) a=find-renames;; esac; '
                               'set -- "$@" "$a"; done; exec "$real" "$@"')
        self.assert_refused(source, mentions=["outside projects/demo"], env=env)

    def conflict(self):
        source = self.simple_source()
        self.import_ok(source)
        self.mono.commit("local", {"projects/demo/a.txt": "local\n"})
        source.commit("second", {"a.txt": "upstream\n"})
        done = self.run_import(source)
        self.assertNotEqual(done.returncode, 0)
        for mention in ["projects/demo/a.txt", "git merge --abort", "git commit"]:
            self.assertIn(mention, done.stderr)
        self.assertEqual(list(self.scratch.iterdir()), [])
        return source

    def test_a_conflict_can_be_undone(self):
        self.conflict()
        self.mono.git("merge", "--abort")
        self.assertEqual(self.mono.git("status", "--porcelain"), "")
        self.assertEqual((self.mono.path / "projects/demo/a.txt").read_text(), "local\n")

    def test_a_resolved_conflict_is_a_recorded_import(self):
        source = self.conflict()
        self.mono.write("projects/demo/a.txt", "both\n")
        self.mono.git("add", "projects/demo/a.txt")
        self.mono.git("commit", "-q", "--no-edit")
        self.assertIn("no-op", self.import_ok(source).stdout)
        source.commit("third", {"b.txt": "b\n"})
        self.import_ok(source)
        self.assertEqual(self.mono.lines("ls-tree", "--name-only", "HEAD", "projects/demo/"),
                         ["projects/demo/a.txt", "projects/demo/b.txt"])

    def pre_commit(self, script):
        hook = self.mono.path / ".git/hooks/pre-commit"
        hook.parent.mkdir(exist_ok=True)
        hook.write_text("#!/bin/sh\nfor f in $(git diff --cached --name-only); do echo fixed >> \"$f\"; done\n" + script)
        hook.chmod(0o755)

    def test_a_hook_cannot_change_what_is_imported(self):
        for number, script in enumerate(["exit 1\n", "git add -A\n"]):
            with self.subTest(script):
                self.pre_commit(script)
                source = Repo(self.tmp / f"hooked{number}")
                source.commit("first", {"a.txt": "source\n"})
                prefix = f"projects/hooked{number}"
                self.assertEqual(self.run_import(source, prefix).returncode, 0)
                self.assertEqual(self.mono.git("rev-parse", f"HEAD:{prefix}"), source.git("rev-parse", "HEAD^{tree}"))
                self.assertEqual(self.mono.git("status", "--porcelain"), "")

    def test_refuses_a_shallow_source(self):
        source = self.simple_source()
        source.commit("second", {"b.txt": "b\n"})
        shallow = self.tmp / "shallow"
        subprocess.run(["git", "clone", "-q", "--depth", "1", f"file://{source.path}", shallow], env=ENV, check=True)
        for url in [shallow, f"file://{shallow}"]:
            with self.subTest(url):
                self.assert_refused(url, mentions=["shallow"])

    def test_refuses_when_git_status_fails(self):
        source = self.simple_source()
        self.mono.write("untracked.txt")
        self.mono.git("config", "status.showUntrackedFiles", "bogus")
        done = self.run_import(source)
        self.assertNotEqual(done.returncode, 0, done.stdout)
        self.assertIn("git status", done.stderr)

    def test_user_configuration_does_not_reach_the_worktree_check(self):
        self.mono.write("untracked.txt")
        self.assert_refused(self.simple_source(), mentions=["dirty"],
                            env=user_config("status.showUntrackedFiles", "bogus"))

    def test_user_configuration_does_not_reach_the_merge(self):
        self.import_ok(self.simple_source(), env=user_config("merge.verifySignatures", "true"))

    def test_user_configuration_still_clones_and_names_the_committer(self):
        source = self.simple_source()
        config = self.tmp / "gitconfig"
        config.write_text(f'[url "{source.path}"]\n\tinsteadOf = https://github.com/octo/demo.git\n'
                          "[user]\n\tname = Global Person\n\temail = global@example.invalid\n")
        self.mono.git("config", "--unset", "user.name")
        self.mono.git("config", "--unset", "user.email")
        self.import_ok("octo/demo", repo=None, env={"GIT_CONFIG_GLOBAL": str(config)})
        person = "Global Person <global@example.invalid>"
        self.assertEqual(self.mono.git("log", "-1", "--format=%an <%ae>|%cn <%ce>"), f"{person}|{person}")

    def test_refuses_a_dirty_worktree(self):
        source = self.simple_source()
        self.mono.write("untracked.txt")
        self.assert_refused(source, mentions=["dirty"])
        (self.mono.path / "untracked.txt").unlink()
        self.mono.write("README.md", "modified\n")
        self.assert_refused(source, mentions=["dirty"])

    def test_refuses_other_prefixes(self):
        source = self.simple_source()
        for prefix in ["", ".", "tools", "projects", "projects/", "projects/a/b", "projects/../x", "site/a",
                       "/site", "projects/Upper", "projects/a b", "projects/-a", "projects/a.b",
                       "projects/a/", "projects/a\nprojects/b", "projects/site"]:
            with self.subTest(prefix):
                self.assert_refused(source, prefix=prefix, mentions=["prefix"])

    def test_refuses_a_prefix_that_was_written_by_hand(self):
        self.mono.commit("by hand", {"projects/demo/mine.txt": "mine\n"})
        self.assert_refused(self.simple_source(), mentions=["projects/demo"])

    def test_refuses_a_prefix_that_exists_only_as_ignored_files(self):
        self.mono.commit("ignore", {".gitignore": "build/\n"})
        self.mono.write("projects/demo/build/a.txt", "mine\n")
        self.assert_refused(self.simple_source(), mentions=["projects/demo"])

    def test_refuses_a_prefix_imported_from_another_source(self):
        self.import_ok(self.simple_source("one"))
        self.assert_refused(self.simple_source("two"), mentions=["projects/demo"])

    def test_refuses_a_handwritten_prefix_despite_a_shared_empty_first_commit(self):
        source = Repo(self.tmp / "source")
        source.commit("init", env=person("Ada", "1700000000 +0000"))
        source.commit("content", {"a.txt": "a\n"})
        self.import_ok(source, prefix="projects/first")
        self.mono.commit("by hand", {"projects/demo/mine.txt": "mine\n"})
        self.assert_refused(source, mentions=["projects/demo"])

    def test_refuses_a_missing_branch_or_source(self):
        self.assert_refused(self.simple_source(), branch="absent", mentions=["absent"])
        self.assert_refused(self.tmp / "nowhere")

    def test_refuses_a_path_source_without_its_repository_name(self):
        source = self.simple_source()
        self.assert_refused(source, repo=None, mentions=["REPO"])
        self.assert_refused(source, repo="not a repo", mentions=["REPO"])

    def raw_commit(self, source, raw: bytes, branch):
        done = subprocess.run(["git", "hash-object", "-t", "commit", "-w", "--stdin"], cwd=source.path, env=ENV,
                              input=raw, check=True, capture_output=True)
        source.git("update-ref", f"refs/heads/{branch}", done.stdout.decode().strip())

    def test_refuses_an_encoding_that_rewriting_would_drop(self):
        for name, author, message in [("author", "Ада", "ascii"), ("message", "Ada", "Привет")]:
            with self.subTest(name):
                source = self.simple_source(name)
                tree = source.git("rev-parse", "HEAD^{tree}")
                raw = (f"tree {tree}\nauthor {author} <r@example.invalid> 1700000000 +0000\n"
                       f"committer R <r@example.invalid> 1700000000 +0000\nencoding KOI8-R\n\n{message}\n")
                self.raw_commit(source, raw.encode("koi8-r"), "main")
                self.assert_refused(source, mentions=["encoding"])

    def test_stops_when_rewriting_would_merge_two_commits_into_one(self):
        # They differ only in a signature, which rewriting drops.
        source = self.simple_source()
        header, message = source.git("cat-file", "commit", "HEAD").split("\n\n", 1)
        self.raw_commit(source, f"{header}\ngpgsig not a real signature\n\n{message}\n".encode(), "signed")
        self.assert_refused(source, mentions=["commit count"])


class SecretTest(ImportCase):
    def assert_secret_refused(self, source):
        done = self.assert_refused(source, mentions=["secret"])
        output = done.stdout + done.stderr
        self.assertNotIn(FAKE_TOKEN, output)
        self.assertIn("github-pat", output)
        return output

    def leak(self, source):
        source.commit("leak", {"config.txt": f'token = "{FAKE_TOKEN}"\n'})
        return source.commit("remove it", {"config.txt": "clean\n"})

    def test_stops_on_a_secret_removed_later(self):
        source = self.simple_source()
        self.leak(source)
        self.assert_secret_refused(source)

    def test_stops_on_a_secret_on_another_branch(self):
        source = self.simple_source()
        source.git("checkout", "-q", "-b", "other")
        self.leak(source)
        source.git("checkout", "-q", "main")
        self.assert_secret_refused(source)

    def test_stops_on_a_secret_reachable_only_from_a_tag_or_pull_request(self):
        for ref in ["refs/tags/old", "refs/pull/3/head"]:
            with self.subTest(ref):
                source = self.simple_source(ref.replace("/", "-"))
                start = source.git("rev-parse", "HEAD")
                source.git("update-ref", ref, self.leak(source))
                source.git("reset", "-q", "--hard", start)
                self.assert_secret_refused(source)

    def test_stops_on_a_secret_that_a_replace_ref_hides(self):
        source = self.simple_source()
        start = source.git("rev-parse", "HEAD")
        self.leak(source)
        leak = source.git("rev-parse", "HEAD^")
        dates = source.git("log", "-1", "--format=%ad", "--date=raw", leak)
        innocent = source.git("commit-tree", f"{start}^{{tree}}", "-p", start, "-m", "leak",
                              env={"GIT_AUTHOR_DATE": dates, "GIT_COMMITTER_DATE": dates})
        source.git("replace", leak, innocent)
        self.assert_secret_refused(source)

    def test_stops_on_a_secret_in_a_message(self):
        source = self.simple_source()
        source.commit(f"say it\n\n{LEAK}")
        self.assert_secret_refused(source)

    def test_one_accepted_entry_covers_the_source_and_the_import(self):
        source = self.simple_source()
        self.leak(source)
        source.commit(f"example for #12\n\nSee octo/other#3.\n{LEAK}")
        shutil.copytree(TOOLS, self.mono.path / "tools", ignore=shutil.ignore_patterns("__pycache__"))
        self.tools = self.mono.path / "tools"
        self.mono.git("add", "tools")
        self.mono.commit("tools", {"docs/a.md": "a\n"})
        found = [line.split()[0] for line in self.assert_secret_refused(source).splitlines() if ":github-pat:" in line]
        self.assertEqual(len(found), 2, "the file and the message")
        accepted = self.mono.path / "tools/accepted-findings.txt"
        base = self.mono.commit("accept", {"tools/accepted-findings.txt":
                                           accepted.read_text() + "".join(f"{entry}\n" for entry in found)})
        self.import_ok(source, cwd=self.mono.path / "docs")
        self.assertIn("octo/demo#12", self.mono.git("log", "--format=%B"))
        for args in [[], [base]]:
            done = self.run_tool([sys.executable, self.tools / "scan.py", self.mono.path, *args], self.tmp)
            self.assertEqual(done.returncode, 0, done.stdout + done.stderr)


class MessageFilterTest(unittest.TestCase):
    def test_qualifies_only_bare_issue_references(self):
        for message, expected in [
            ("fixes #12", "fixes octo/demo#12"),
            ("#1", "octo/demo#1"),
            ("Title (#34)\n\nSee #5, #6 and [#7].\n",
             "Title (octo/demo#34)\n\nSee octo/demo#5, octo/demo#6 and [octo/demo#7].\n"),
            ("other/repo#12", "other/repo#12"),
            ("demo#12", "demo#12"),
            ("&#39;quoted&#39;", "&#39;quoted&#39;"),
            ("https://example.invalid/page/#12", "https://example.invalid/page/#12"),
            ("color #123abc", "color #123abc"),
            ("C# 12 and # 12 and #x", "C# 12 and # 12 and #x"),
            ("no newline #8", "no newline octo/demo#8"),
            ("naïve 日本語 #9\n", "naïve 日本語 octo/demo#9\n"),
            ("", ""),
        ]:
            with self.subTest(message):
                done = subprocess.run(["perl", TOOLS / "msg_filter.pl"], env=ENV | {"REPO": "octo/demo"},
                                      input=message, check=True, capture_output=True, text=True)
                self.assertEqual(done.stdout, expected)
