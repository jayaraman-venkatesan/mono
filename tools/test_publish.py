import json
import subprocess
import unittest

from gitrepo import ENV, TOOLS, Repo, RepoTest


class PublishTest(RepoTest):
    def setUp(self):
        super().setUp()
        source = Repo(self.tmp / "pages-source")
        source.commit("old site", {"index.html": "old\n", ".github/workflows/pages.yml": "on: push\n",
                                    "stale/page.html": "stale\n"})
        self.target = self.tmp / "pages.git"
        subprocess.run(["git", "clone", "-q", "--bare", source.path, self.target], env=ENV, check=True)
        self.dist = self.tmp / "dist dir"
        (self.dist / "work").mkdir(parents=True)
        (self.dist / "index.html").write_text("new\n")
        (self.dist / "work" / "index.html").write_text("work\n")

    def publish(self, sha="a" * 40):
        return self.run_tool(["bash", TOOLS / "publish-site.sh", self.dist, f"file://{self.target}", sha],
                             self.tmp, {"TMPDIR": str(self.tmp)})

    def _clone(self):
        path = self.tmp / f"check-{len(list(self.tmp.glob('check-*')))}"
        subprocess.run(["git", "clone", "-q", self.target, path], env=ENV, check=True)
        return path

    def files(self):
        repo = Repo(self._clone())
        return repo, sorted(repo.lines("ls-files"))

    def test_replaces_the_whole_site(self):
        done = self.publish()
        self.assertEqual(done.returncode, 0, done.stdout + done.stderr)
        repo, files = self.files()
        self.assertEqual(files, [".nojekyll", "build.json", "index.html", "work/index.html"])
        self.assertEqual(json.loads((repo.path / "build.json").read_text()), {"sha": "a" * 40})
        self.assertIn("a" * 40, repo.git("log", "-1", "--format=%s"))

    def test_a_relative_build_path(self):
        done = self.run_tool(["bash", TOOLS / "publish-site.sh", self.dist.name, f"file://{self.target}", "a" * 40],
                             self.tmp, {"TMPDIR": str(self.tmp)})
        self.assertEqual(done.returncode, 0, done.stdout + done.stderr)
        _, files = self.files()
        self.assertIn("work/index.html", files)

    def test_an_unchanged_site_makes_no_commit(self):
        self.assertEqual(self.publish().returncode, 0)
        before = Repo(self._clone()).git("rev-parse", "HEAD")
        done = self.publish()
        self.assertEqual(done.returncode, 0, done.stderr)
        self.assertEqual(Repo(self._clone()).git("rev-parse", "HEAD"), before)

    def test_a_new_source_commit_is_a_new_publish(self):
        self.assertEqual(self.publish().returncode, 0)
        self.assertEqual(self.publish("b" * 40).returncode, 0)
        repo, _ = self.files()
        self.assertEqual(json.loads((repo.path / "build.json").read_text()), {"sha": "b" * 40})

    def test_refuses_a_site_without_a_home_page(self):
        (self.dist / "index.html").unlink()
        done = self.publish()
        self.assertNotEqual(done.returncode, 0)
        self.assertIn("index.html", done.stderr)
        _, files = self.files()
        self.assertIn(".github/workflows/pages.yml", files)

    def test_refuses_a_malformed_sha(self):
        done = self.publish("main")
        self.assertNotEqual(done.returncode, 0)
        _, files = self.files()
        self.assertIn("stale/page.html", files)


if __name__ == "__main__":
    unittest.main()
