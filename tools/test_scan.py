import shutil
import subprocess
import sys
import unittest

from gitrepo import ENV, FAKE_TOKEN, LEAK, TOOLS, Repo, RepoTest, user_config


class ScanCase(RepoTest):
    tools = TOOLS

    def setUp(self):
        super().setUp()
        self.scratch = self.tmp / "scratch dir"
        self.scratch.mkdir()
        self.repo = Repo(self.tmp / "repo")
        self.base = self.repo.commit("base", {"a.txt": "a\n"})

    def scan(self, *base, repo=None, env=None):
        done = self.run_tool([sys.executable, self.tools / "scan.py", (repo or self.repo).path, *base], self.tmp,
                             {"TMPDIR": str(self.scratch)} | (env or {}))
        self.assertNotIn(FAKE_TOKEN, done.stdout + done.stderr)
        self.assertEqual(list(self.scratch.iterdir()), [], "nothing the scan wrote may stay behind")
        return done

    def assert_clean(self, *args, **kwargs):
        done = self.scan(*args, **kwargs)
        self.assertEqual(done.returncode, 0, done.stdout + done.stderr)

    def assert_found(self, *args, rule="github-pat", **kwargs):
        done = self.scan(*args, **kwargs)
        self.assertEqual(done.returncode, 1, done.stdout + done.stderr)
        self.assertIn(rule, done.stdout, done.stderr)
        return done

    def assert_failed(self, *args, **kwargs):
        """The scan could not be done, which is neither clean nor a finding."""
        done = self.scan(*args, **kwargs)
        self.assertNotEqual(done.returncode, 0, done.stdout)
        self.assertNotIn("github-pat", done.stdout)
        self.assertNotEqual(done.stderr, "")
        return done

    def assert_both_ranges_find(self, **kwargs):
        self.assert_found(self.base, **kwargs)
        self.assert_found(**kwargs)


class RangeTest(ScanCase):
    def setUp(self):
        super().setUp()
        self.repo.commit("leak", {"config.txt": LEAK})
        self.clean = self.repo.commit("remove it", {"config.txt": "clean\n"})

    def test_scans_only_what_is_new_after_a_known_base(self):
        self.assert_clean(self.clean)
        self.repo.commit("more", {"b.txt": "b\n"})
        self.assert_clean(self.clean)
        self.repo.commit("again", {"b.txt": "more\n" + LEAK})
        self.assert_found(self.clean)

    def test_missing_zero_or_unknown_base_scans_everything(self):
        for base in [[], [""], ["0" * 40], ["1234567890" * 4], ["--all"]]:
            with self.subTest(base):
                self.assert_found(*base)

    def test_scans_every_ref(self):
        for ref in ["refs/heads/other", "refs/tags/light", "refs/pull/3/head", "refs/notes/commits"]:
            with self.subTest(ref):
                repo = Repo(self.tmp / ref.replace("/", "-"))
                start = repo.commit("start", {"a.txt": "a\n"})
                repo.commit("leak", {"config.txt": LEAK})
                repo.git("update-ref", ref, repo.commit("remove it", {"config.txt": "clean\n"}))
                repo.git("reset", "-q", "--hard", start)
                self.assert_found(repo=repo)

    def test_scans_a_ref_to_a_blob(self):
        blob = self.repo.git("hash-object", "-w", "--stdin", stdin=LEAK)
        repo = Repo(self.tmp / "blob")
        repo.git("fetch", "-q", self.repo.path, f"{self.base}:refs/heads/main", "-u")
        repo.git("hash-object", "-w", "--stdin", stdin=LEAK)
        repo.git("update-ref", "refs/x/blob", blob)
        self.assert_found(repo=repo)

    def test_an_empty_repository_is_clean(self):
        self.assert_clean(repo=Repo(self.tmp / "empty"))

    def test_bare_repository(self):
        bare = self.tmp / "bare.git"
        subprocess.run(["git", "clone", "-q", "--mirror", self.repo.path, bare], env=ENV, check=True)
        done = self.run_tool([sys.executable, self.tools / "scan.py", bare], self.tmp)
        self.assertIn("github-pat", done.stdout)

    def test_the_environment_cannot_point_at_another_repository(self):
        other = Repo(self.tmp / "other")
        other.commit("clean", {"a.txt": "a\n"})
        self.assert_found(env={"GIT_DIR": str(other.path / ".git")})


class HistoryShapeTest(ScanCase):
    def merge(self, *branches):
        for branch in branches:
            self.repo.git("checkout", "-q", "-b", branch, self.base)
            self.repo.commit(branch, {f"{branch}.txt": f"{branch}\n"})
        self.repo.git("checkout", "-q", "main")
        self.repo.commit("main", {"main.txt": "main\n"})
        self.repo.git("merge", "-q", "--no-commit", "--no-ff", *branches)
        self.repo.commit("merge", {"merged.txt": LEAK})
        self.assertEqual(len(self.repo.git("log", "-1", "--format=%P").split()), 1 + len(branches))

    def test_a_file_that_only_a_merge_commit_adds(self):
        self.merge("one")
        self.assert_both_ranges_find()

    def test_a_file_that_only_an_octopus_merge_adds(self):
        self.merge("one", "two")
        self.assert_both_ranges_find()

    def test_a_conflict_resolution(self):
        self.repo.git("checkout", "-q", "-b", "topic")
        self.repo.commit("topic", {"a.txt": "topic\n"})
        self.repo.git("checkout", "-q", "main")
        self.repo.commit("main", {"a.txt": "main\n"})
        with self.assertRaises(subprocess.CalledProcessError):
            self.repo.git("merge", "-q", "topic")
        self.repo.commit("resolve", {"a.txt": LEAK})
        self.assert_both_ranges_find()

    def test_a_symlink_that_becomes_a_file(self):
        (self.repo.path / "link").symlink_to("a.txt")
        self.repo.git("add", "link")
        self.base = self.repo.commit("link")
        (self.repo.path / "link").unlink()
        self.repo.commit("file", {"link": LEAK})
        self.assert_both_ranges_find()

    def test_a_symlink_target(self):
        (self.repo.path / "link").symlink_to(LEAK.strip())
        self.repo.git("add", "link")
        self.repo.commit("link")
        self.assert_both_ranges_find()

    def test_replace_refs_hide_nothing(self):
        leak = self.repo.commit("leak", {"config.txt": LEAK})
        leaked_blob = self.repo.git("rev-parse", "HEAD:config.txt")
        self.repo.commit("remove it", {"config.txt": "clean\n"})
        clean_blob = self.repo.git("rev-parse", "HEAD:config.txt")
        self.repo.git("checkout", "-q", "--detach", self.base)
        innocent = self.repo.commit("innocent", {"config.txt": "clean\n"})
        self.repo.git("checkout", "-q", "main")
        for name, real, fake in [("commit", leak, innocent), ("blob", leaked_blob, clean_blob)]:
            with self.subTest(name):
                self.repo.git("replace", real, fake)
                self.assert_both_ranges_find()
                self.repo.git("replace", "-d", real)

    def test_grafts_hide_nothing(self):
        self.repo.commit("leak", {"config.txt": LEAK})
        tip = self.repo.commit("remove it", {"config.txt": "clean\n"})
        self.repo.write(".git/info/grafts", f"{tip} {self.base}\n")
        self.assert_both_ranges_find()

    def test_a_shallow_repository_is_refused(self):
        self.repo.commit("leak", {"config.txt": LEAK})
        self.repo.commit("remove it", {"config.txt": "clean\n"})
        shallow = self.tmp / "shallow"
        subprocess.run(["git", "clone", "-q", "--depth", "1", f"file://{self.repo.path}", shallow],
                       env=ENV, check=True)
        self.assertIn("shallow", self.assert_failed(repo=Repo(shallow)).stderr)

    def test_commit_and_tag_messages(self):
        self.repo.commit(f"say it\n\n{LEAK}")
        self.assert_both_ranges_find()
        tagged = Repo(self.tmp / "tagged")
        tagged.commit("clean", {"a.txt": "a\n"})
        tagged.git("tag", "-a", "inner", "-m", f"say it\n\n{LEAK}")
        tagged.git("tag", "-a", "outer", "-m", "outer", "inner")
        tagged.git("tag", "-d", "inner")
        self.assert_found(repo=tagged)


class ContentTest(ScanCase):
    def assert_leak_found(self, files, **kwargs):
        self.repo.git("checkout", "-q", "-B", "main", self.base)
        self.repo.commit("leak", files)
        self.assert_both_ranges_find(**kwargs)

    def test_files_that_git_treats_as_binary(self):
        for name, files in [("-diff", {".gitattributes": "*.json -diff\n", "a.json": LEAK}),
                            ("binary", {".gitattributes": "*.env binary\n", "a.env": LEAK}),
                            ("NUL", {"a.txt": b"\0\n" + LEAK.encode()})]:
            with self.subTest(name):
                self.assert_leak_found(files)

    def test_files_that_gitleaks_treats_as_binary(self):
        for name, magic in [("pdf", b"%PDF-1.4\n"), ("postscript", b"%!PS\n"), ("rtf", b"{\\rtf1\n"),
                            ("exe", b"MZ\n"), ("zip", b"PK\x03\x04\n"), ("sqlite", b"SQLite format 3\0\n"),
                            ("tar", b"a" * 257 + b"ustar\n"), ("iso", b"a\n" * 16384 + b"\0CD001\n"),
                            ("second chunk", b"x" * 125_000 + b"%PDF-1.4 ")]:
            with self.subTest(name):
                self.assert_leak_found({"a.txt": magic + LEAK.encode()})

    def test_text_encodings(self):
        for codec in ["utf-16", "utf-16-le", "utf-16-be", "utf-32", "utf-32-le", "utf-32-be"]:
            with self.subTest(codec):
                self.assert_leak_found({"a.ps1": LEAK.encode(codec)})
        for codec, mark in [("utf-16-be", b"\xfe\xff"), ("utf-32-be", b"\0\0\xfe\xff")]:
            with self.subTest(codec, mark=mark):
                self.assert_leak_found({"a.ps1": mark + ("中" + LEAK).encode(codec)})

    def test_a_password_in_a_url(self):
        password = FAKE_TOKEN[4:24]
        # Split so that scanning this repository does not flag its own tests.
        at = "@"
        urls = [f"mongodb+srv://admin:{password}{at}cluster0.ab1cd.mongodb.net/app",
                f"postgres://app:{password}{at}db.example.com:5432/app",
                f"redis://:{password}{at}cache.example.com:6379",
                f"https://u:{password}{at}git.example.com/x.git"]
        for number, url in enumerate(urls):
            with self.subTest(url.partition(":")[0]):
                repo = Repo(self.tmp / f"url{number}")
                repo.commit("leak", {"config.js": f"connect('{url}')\n"})
                done = self.assert_found(repo=repo, rule="url-password")
                self.assertNotIn(password, done.stdout + done.stderr)

    def test_a_placeholder_or_local_url_is_not_a_password(self):
        at = "@"
        self.repo.commit("docs", {"a.md": "\n".join([
            f"postgres://user:password{at}db.example.com/app",
            f"postgres://app:${{DB_PASSWORD}}{at}db.example.com/app",
            f"postgres://app:<password>{at}db.example.com/app",
            f"postgres://app:{FAKE_TOKEN[4:24]}{at}localhost:5432/app",
            f"postgres://app:{FAKE_TOKEN[4:24]}{at}127.0.0.1:5432/app",
            f"nats://u:{FAKE_TOKEN[4:24]}{at}[::1]:4222",
            "https://example.com:8443/a", f"https://example.com/{at}scope/pkg", ""])})
        self.assert_clean()

    def test_text_after_a_misaligned_byte_in_utf_16(self):
        self.repo.commit("leak", {"log.txt": b"\xff\xfe" + "start\r\n".encode("utf-16-le") + b"\n"
                                  + LEAK.encode("utf-16-le")})
        self.assert_found()

    def test_a_byte_order_mark_does_not_hide_plain_text(self):
        self.assert_leak_found({"a.txt": b"\xff\xfe" + LEAK.encode()})

    def test_paths_that_gitleaks_allows_by_default(self):
        for path in ["package-lock.json", "pnpm-lock.yaml", "node_modules/a/.env", "a.svg", "media/a.pdf", "go.sum",
                     "vendor/github.com/a/b.go", "dist/jquery.min.js", "gitleaks.toml", "a.zip", "a.tar.gz", ".git2"]:
            with self.subTest(path):
                self.assert_leak_found({path: LEAK})

    def test_the_temporary_directory_name_allows_nothing(self):
        self.scratch = self.tmp / "node_modules" / "a.zip"
        self.scratch.mkdir(parents=True)
        self.assert_leak_found({"a.txt": LEAK})

    def test_content_cannot_allow_itself(self):
        for name, files in [("comment", {"a.txt": LEAK.strip() + " # gitleaks:allow\n"}),
                            ("config", {"a.txt": LEAK, ".gitleaks.toml": 'title = "none"\n'}),
                            ("ignore", {"a.txt": LEAK, ".gitleaksignore": "a.txt:github-pat:1\n"})]:
            with self.subTest(name):
                self.assert_leak_found(files)

    def test_the_environment_cannot_replace_the_rules(self):
        (self.tmp / "none.toml").write_text('title = "none"\n')
        for env in [{"GITLEAKS_CONFIG": str(self.tmp / "none.toml")}, {"GITLEAKS_CONFIG_TOML": 'title = "none"'}]:
            with self.subTest(env):
                self.assert_leak_found({"a.txt": LEAK}, env=env)

    def test_user_configuration_hides_nothing(self):
        self.repo.commit("leak", {"a.txt": LEAK})
        root = Repo(self.tmp / "root")
        root.commit("leak in the first commit", {"a.txt": LEAK})
        for key, value in [("color.ui", "always"), ("color.diff", "always"), ("diff.noprefix", "true"),
                           ("format.pretty", "oneline"), ("log.showSignature", "true"), ("log.showRoot", "false")]:
            with self.subTest(key):
                self.assert_both_ranges_find(env=user_config(key, value))
                self.assert_found(repo=root, env=user_config(key, value))
                root.git("config", key, value)
                self.assert_found(repo=root)
                root.git("config", "--unset", key)

    def test_a_secret_at_any_offset_of_a_large_file(self):
        around = [n for edge in (99_000, 100_000, 125_000) for n in range(edge - 60, edge + 60, 9)]
        for filler in ["x" * 63 + " ", "x" * 63 + "\n"]:
            text = filler * 4_000
            for offset in around:
                self.repo.write("a.txt", f"{text[:offset]} {FAKE_TOKEN} {text[offset:]}")
                self.repo.git("add", "a.txt")
                self.repo.commit(f"at {offset}")
            done = self.assert_found(self.base)
            self.assertEqual(done.stdout.count("github-pat"), len(around), repr(filler[-1]))
            self.base = self.repo.git("rev-parse", "HEAD")

    def test_rules_that_gitleaks_limits_to_a_file_name(self):
        password = FAKE_TOKEN[4:20]
        for rule, path, content in [
            ("hashicorp-tf-password", "main.tf", f'administrator_login_password = "{password}"\n'),
            # In two parts, so that scanning this repository does not flag it.
            ("nuget-config-password", "nuget.config", '<add key="Clear' f'TextPassword" value="{password}" />\n'),
            ("kubernetes-secret-yaml", "secret.yaml", f"kind: Secret\ndata:\n  cert: {password}\n"),
            ("freemius-secret-key", "a.php", f"'secret_key' => 'sk_{FAKE_TOKEN[4:33]}'\n"),
            ("pkcs12-file", "key.p12", b"\x30\x82\x09\x01\x02\x01\x03\x30\x82" + bytes(range(256))),
        ]:
            with self.subTest(rule):
                self.assert_leak_found({path: content}, rule=rule)

    def test_a_password_in_a_test_is_not_a_terraform_password(self):
        self.repo.commit("test", {"login.test.ts": 'login({ user: "ada", password: "letmein-please" })\n'})
        self.assert_clean(self.base)


class ReportTest(ScanCase):
    def test_names_the_rule_object_path_and_line(self):
        self.repo.commit("leak", {"dir/naïve file.txt": "one\ntwo\n" + LEAK})
        blob = self.repo.git("rev-parse", "HEAD:dir/naïve file.txt")
        self.assertIn(f"{blob}:github-pat:3  dir/naïve file.txt", self.assert_found().stdout.splitlines())

    def test_unusual_paths(self):
        for path in ["a\rb.txt", "a\nb.txt", "a\tb.txt", " a ", "-a", "a\x1cb", "a\u2028b"]:
            with self.subTest(path):
                self.repo.git("checkout", "-q", "-B", "main", self.base)
                self.repo.commit("leak", {path: LEAK})
                self.assertIn(self.repo.git("rev-parse", "HEAD^{tree}:" + path), self.assert_found(self.base).stdout)

    def test_lines_are_counted_in_every_encoding_and_size(self):
        long = "x\n" * 300_000
        for name, content, line in [
            ("a", ("ઊ\n" + LEAK).encode("utf-16"), 2), ("b", b"\0\n\n" + LEAK.encode(), 3),
            ("c", (long + LEAK).encode(), 300_001), ("d", ("y" * 300_000 + "\n" + LEAK).encode(), 2),
        ]:
            with self.subTest(name):
                self.repo.git("checkout", "-q", "-B", "main", self.base)
                self.repo.commit("leak", {name: content})
                blob = self.repo.git("rev-parse", f"HEAD:{name}")
                self.assertEqual([l for l in self.assert_found(self.base).stdout.splitlines() if "github-pat" in l],
                                 [f"{blob}:github-pat:{line}  {name}"])

    def test_one_blob_is_reported_once(self):
        self.repo.commit("leak", {"one.txt": LEAK, "two.txt": LEAK})
        self.repo.commit("and again", {"three.txt": LEAK})
        self.assertEqual(self.assert_found().stdout.count("github-pat"), 1)

    def test_a_message_is_reported_with_its_commit(self):
        commit = self.repo.commit(f"say it\n\n{LEAK}")
        self.assertIn(commit, self.assert_found().stdout)


class FailureTest(ScanCase):
    def setUp(self):
        super().setUp()
        self.repo.commit("leak", {"config.txt": LEAK})
        self.repo.commit("remove it", {"config.txt": "clean\n"})

    def test_missing_objects(self):
        for what in ["HEAD", "HEAD~1", "HEAD~1^{tree}", "HEAD~1:config.txt"]:
            with self.subTest(what):
                repo = self.repo.clone(self.tmp / what.replace(":", "-").replace("/", "-"))
                name = repo.git("rev-parse", what)
                (repo.path / ".git" / "objects" / name[:2] / name[2:]).unlink()
                self.assert_failed(repo=repo)

    def test_git_killed_half_way(self):
        for command in [" log ", " rev-list ", " cat-file --batch", " rev-parse "]:
            with self.subTest(command):
                fired = self.tmp / "fired"
                env = self.shim("git", f'case " $* " in *"{command}"*) touch "{fired}"; "$real" "$@" | head -n 1; '
                                       'kill -9 $$;; esac\nexec "$real" "$@"')
                done = self.scan(env=env)
                if fired.exists():
                    self.assertNotEqual(done.returncode, 0, done.stdout + done.stderr)
                    fired.unlink()

    def test_gitleaks_killed_failing_or_not_scanning(self):
        for script in ["kill -9 $$", "exit 0", "exit 1", "exit 126", '"$real" "$@"; kill -9 $$',
                       'for last; do :; done; mkdir -p "$TMPDIR/e"; cd "$TMPDIR/e" && "$real" "$@"; s=$?; '
                       'cd / && rmdir "$TMPDIR/e"; exit $s']:
            with self.subTest(script):
                self.assert_failed(env=self.shim("gitleaks", script))


class AcceptTest(ScanCase):
    def setUp(self):
        super().setUp()
        self.tools = self.tmp / "this repository" / "tools"
        shutil.copytree(TOOLS, self.tools, ignore=shutil.ignore_patterns("__pycache__"))

    def accept(self, *lines):
        (self.tools / "accepted-findings.txt").write_text("".join(f"{line}\n" for line in lines))

    def fingerprints(self, *args, **kwargs):
        lines = self.assert_found(*args, **kwargs).stdout.splitlines()
        return [line.split()[0] for line in lines if ":github-pat:" in line]

    def test_accepts_by_blob_rule_and_line(self):
        self.repo.commit("leak", {"a.txt": LEAK})
        found = self.fingerprints()
        self.assertEqual(len(found), 1)
        self.accept("# reviewed", "", found[0] + "  # a made-up token")
        self.assert_clean()
        self.repo.commit("same content elsewhere", {"b.txt": LEAK})
        self.assert_clean()

    def test_accepts_nothing_else(self):
        self.repo.commit("leak", {"a.txt": LEAK})
        [found] = self.fingerprints()
        blob, rule, line = found.split(":")
        for near in [f"{blob}:{rule}:2", f"{blob}:other-rule:{line}", f"{'0' * 40}:{rule}:{line}"]:
            with self.subTest(near):
                self.accept(near)
                self.assert_found()
        self.accept(found)
        self.repo.commit("new content", {"a.txt": LEAK + "more\n"})
        self.assert_found()

    def test_a_malformed_entry_fails(self):
        for entry in ["a.txt", f"{'0' * 40}:rule", f"{'0' * 40}:rule:*", "*", f"{'0' * 39}:rule:1"]:
            with self.subTest(entry):
                self.accept(entry)
                self.assertIn("accepted-findings.txt", self.assert_failed().stderr)

    def test_the_scanned_repository_accepts_nothing_for_itself(self):
        self.repo.commit("leak", {"a.txt": LEAK})
        self.repo.commit("accept", {"tools/accepted-findings.txt": "".join(f"{f}\n" for f in self.fingerprints())})
        self.assert_found()
