import hashlib
import subprocess
import unittest

from gitrepo import ENV, TOOLS, Repo, RepoTest

# Built at run time so that scanning this repository does not flag its own tests.
FAKE_TOKEN = "ghp_" + hashlib.sha256(b"not a real token").hexdigest()[:36]


def person(name, when):
    return {f"GIT_{role}_{field}": value for role, who in [("AUTHOR", name), ("COMMITTER", f"{name} C")]
            for field, value in [("NAME", who), ("EMAIL", f"{name.lower()}@example.invalid"), ("DATE", when)]}


class ImportCase(RepoTest):
    def setUp(self):
        super().setUp()
        self.scratch = self.tmp / "scratch dir"
        self.scratch.mkdir()
        self.mono = Repo(self.tmp / "mono")
        self.mono.commit("start", {"README.md": "mono\n"})

    def run_import(self, source, prefix="projects/demo", branch="main", mono=None, repo="octo/demo", cwd=None):
        env = {"TMPDIR": str(self.scratch)} | ({"REPO": repo} if repo else {})
        return self.run_tool(["bash", TOOLS / "import.sh", getattr(source, "path", source), prefix, branch],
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

    def test_stops_when_rewriting_would_change_an_author(self):
        # filter-branch drops the encoding header and reads the bytes as Latin-1.
        source = self.simple_source()
        tree = source.git("rev-parse", "HEAD^{tree}").encode()
        self.raw_commit(source, b"tree " + tree + b"\nauthor \xc1\xcc\xc1 <r@example.invalid> 1700000000 +0000\n"
                        b"committer R <r@example.invalid> 1700000000 +0000\nencoding KOI8-R\n\ncyrillic\n", "main")
        self.assert_refused(source, mentions=["author"])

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

    def test_stops_on_a_secret_added_while_resolving_a_merge(self):
        source = self.simple_source()
        source.git("checkout", "-q", "-b", "topic")
        source.commit("topic", {"a.txt": "topic\n"})
        source.git("checkout", "-q", "main")
        source.commit("main", {"a.txt": "main\n"})
        with self.assertRaises(subprocess.CalledProcessError):
            source.git("merge", "-q", "topic")
        source.commit("resolve", {"a.txt": f'token = "{FAKE_TOKEN}"\n'})
        source.commit("remove it", {"a.txt": "clean\n"})
        self.assert_secret_refused(source)

    def test_fingerprint_in_the_root_ignore_file_allows_it_from_any_directory(self):
        source = self.simple_source()
        leak = self.leak(source) + "^"
        output = self.assert_secret_refused(source)
        fingerprint = f"{source.git('rev-parse', leak)}:config.txt:github-pat:1"
        self.assertIn(fingerprint, output)
        self.mono.commit("accept", {".gitleaksignore": fingerprint + "\n", "docs/a.md": "a\n"})
        self.import_ok(source, cwd=self.mono.path / "docs")


class ScanTest(RepoTest):
    def setUp(self):
        super().setUp()
        self.repo = Repo(self.tmp / "repo")
        self.leak = self.repo.commit("leak", {"config.txt": f'token = "{FAKE_TOKEN}"\n'})
        self.clean = self.repo.commit("clean", {"config.txt": "clean\n"})

    def scan(self, *args):
        return self.run_tool(["bash", TOOLS / "scan.sh", *args], self.repo.path)

    def test_scans_only_commits_after_a_known_base(self):
        self.repo.commit("more", {"b.txt": "b\n"})
        done = self.scan(".", self.clean)
        self.assertEqual(done.returncode, 0, done.stderr)
        self.repo.commit("again", {"b.txt": f'token = "{FAKE_TOKEN}"\n'})
        self.assertNotEqual(self.scan(".", self.clean).returncode, 0)

    def test_missing_zero_or_unknown_base_scans_everything(self):
        for base in [[], [""], ["0" * 40], ["1234567890" * 4]]:
            with self.subTest(base):
                done = self.scan(".", *base)
                self.assertNotEqual(done.returncode, 0)
                self.assertIn("github-pat", done.stdout)

    def test_unreadable_history_is_not_a_clean_scan(self):
        (self.repo.path / ".git" / "objects" / self.clean[:2] / self.clean[2:]).unlink()
        done = self.scan(".")
        self.assertNotEqual(done.returncode, 0)
        self.assertNotIn("github-pat", done.stdout)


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
