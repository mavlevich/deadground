import importlib.util
import subprocess
import tempfile
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
GUARD_PATH = REPO_ROOT / "tools" / "check-quality-guards.py"
PRE_PUSH_PATH = REPO_ROOT / "tools" / "git-hooks" / "pre-push"

spec = importlib.util.spec_from_file_location("check_quality_guards", GUARD_PATH)
assert spec is not None and spec.loader is not None
guard = importlib.util.module_from_spec(spec)
spec.loader.exec_module(guard)


def _git(repo: Path, *args: str) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        ["git", *args],
        cwd=repo,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=True,
    )


class QualityGuardsTests(unittest.TestCase):
    def test_detects_forbidden_dashes_in_text(self) -> None:
        errors: list[str] = []
        guard.check_text_content("docs/sample.md", "ok\nbad \u2014 dash\n".encode("utf-8"), errors)
        self.assertEqual(len(errors), 1)
        self.assertIn("docs/sample.md:2", errors[0])

    def test_ignores_binary_files(self) -> None:
        errors: list[str] = []
        guard.check_text_content("assets/sample.bin", b"\x00\x01\xe2\x80\x94", errors)
        self.assertEqual(errors, [])

    def test_requires_no_gc_window_per_measurement_scope(self) -> None:
        errors: list[str] = []
        bad_test = b"class T { void M() { long b = GC.GetAllocatedBytesForCurrentThread(); } }"
        guard.check_text_content("tests/Engine.Core.Tests/SampleTests.cs", bad_test, errors)
        self.assertEqual(len(errors), 1)
        self.assertIn("SampleTests.cs:1", errors[0])

        # Second test in the same file missing a window must still fail
        mixed_file = (
            "class T {\n"
            "  void First() {\n"
            "    using NoGcAllocationWindow w = new();\n"
            "    long a = GC.GetAllocatedBytesForCurrentThread();\n"
            "  }\n"
            "  void Second() {\n"
            "    long b = GC.GetAllocatedBytesForCurrentThread();\n"
            "  }\n"
            "}\n"
        ).encode("utf-8")
        errors.clear()
        guard.check_text_content("tests/Engine.Core.Tests/SampleTests.cs", mixed_file, errors)
        self.assertEqual(len(errors), 1)
        self.assertIn("SampleTests.cs:7", errors[0])

        # Measurement after a closed using block in the same method must fail
        after_block = (
            "class T {\n"
            "  void M() {\n"
            "    using (NoGcAllocationWindow w = new()) {\n"
            "      long a = GC.GetAllocatedBytesForCurrentThread();\n"
            "    }\n"
            "    long b = GC.GetAllocatedBytesForCurrentThread();\n"
            "  }\n"
            "}\n"
        ).encode("utf-8")
        errors.clear()
        guard.check_text_content("tests/Engine.Core.Tests/SampleTests.cs", after_block, errors)
        self.assertEqual(len(errors), 1)
        self.assertIn("SampleTests.cs:6", errors[0])

        # Mentioning NoGcAllocationWindow only in comments must fail
        comment_only = (
            "class T {\n"
            "  void M() {\n"
            "    // using NoGcAllocationWindow w = new();\n"
            "    /* NoGcAllocationWindow */\n"
            "    long a = GC.GetAllocatedBytesForCurrentThread();\n"
            "  }\n"
            "}\n"
        ).encode("utf-8")
        errors.clear()
        guard.check_text_content("tests/Engine.Core.Tests/SampleTests.cs", comment_only, errors)
        self.assertEqual(len(errors), 1)
        self.assertIn("SampleTests.cs:5", errors[0])

        # Valid conditional block form and declaration form pass
        valid_forms = (
            "class T {\n"
            "  void A() {\n"
            "    using NoGcAllocationWindow w = new();\n"
            "    long a = GC.GetAllocatedBytesForCurrentThread();\n"
            "  }\n"
            "  void B(bool m) {\n"
            "    using (NoGcAllocationWindow? w = m ? new NoGcAllocationWindow() : null) {\n"
            "      long b = GC.GetAllocatedBytesForCurrentThread();\n"
            "    }\n"
            "  }\n"
            "}\n"
        ).encode("utf-8")
        errors.clear()
        guard.check_text_content("tests/Engine.Core.Tests/SampleTests.cs", valid_forms, errors)
        self.assertEqual(errors, [])

        # Benchmarks are excluded from the xUnit NoGcAllocationWindow guard
        errors.clear()
        guard.check_text_content("tests/Benchmarks/Program.cs", bad_test, errors)
        self.assertEqual(errors, [])

    def test_guards_shader_tbdr_screen_depth_reads(self) -> None:
        errors: list[str] = []
        bad_shader = (
            "shader_type spatial;\n"
            "uniform sampler2D depth_tex : hint_depth_texture, filter_linear;\n"
        ).encode("utf-8")
        guard.check_text_content("src/Game.Godot/Sample.gdshader", bad_shader, errors)
        self.assertEqual(len(errors), 1)
        self.assertIn("hint_depth_texture", errors[0])

        # Commented mentions and explicit opt-in marker pass cleanly
        allowed_shader = (
            "shader_type spatial;\n"
            "// No hint_depth_texture stall here\n"
            "uniform sampler2D scr : hint_screen_texture; // perf-guard: allow-screen-read\n"
        ).encode("utf-8")
        errors.clear()
        guard.check_text_content("src/Game.Godot/Sample.gdshader", allowed_shader, errors)
        self.assertEqual(errors, [])

    def test_commit_msg_rules(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            msg = Path(td) / "COMMIT_EDITMSG"

            msg.write_text(
                "Fix data generated by export pipeline\n# comment with \u2014 dash\n",
                encoding="utf-8",
            )
            self.assertEqual(guard.check_commit_msg(msg), [])

            msg.write_text("Fix CI \u2014 bad dash\n", encoding="utf-8")
            errs = guard.check_commit_msg(msg)
            self.assertEqual(len(errs), 1)
            self.assertIn("em-dash", errs[0])

            msg.write_text("Fix CI\n\nCo-Authored-By: Bot <bot@example.com>\n", encoding="utf-8")
            errs = guard.check_commit_msg(msg)
            self.assertEqual(len(errs), 1)
            self.assertIn("Co-Authored-By", errs[0])

            msg.write_text("Fix CI\n\nGenerated with Claude Code\n", encoding="utf-8")
            errs = guard.check_commit_msg(msg)
            self.assertEqual(len(errs), 1)
            self.assertIn("AI attribution", errs[0])

    def test_staged_and_diff_base_modes(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo = Path(td)
            _git(repo, "init", "-b", "main")
            _git(repo, "config", "user.email", "test@example.com")
            _git(repo, "config", "user.name", "Test User")

            (repo / "README.md").write_text("base\n", encoding="utf-8")
            _git(repo, "add", "README.md")
            _git(repo, "commit", "-m", "Initial commit")

            _git(repo, "checkout", "-b", "feat/test")
            bad_doc = repo / "docs.md"
            bad_doc.write_text("bad \u2013 dash\n", encoding="utf-8")
            _git(repo, "add", "docs.md")

            staged_errors = guard.check_staged(repo)
            self.assertEqual(len(staged_errors), 1)
            self.assertIn("docs.md:1", staged_errors[0])

            _git(repo, "commit", "-m", "Add doc")
            diff_errors = guard.check_diff_base(repo, "auto")
            self.assertEqual(len(diff_errors), 1)
            self.assertIn("docs.md:1", diff_errors[0])

            bad_doc.write_text("clean - hyphen\n", encoding="utf-8")
            _git(repo, "add", "docs.md")
            self.assertEqual(guard.check_staged(repo), [])
            _git(repo, "commit", "-m", "Fix doc")
            self.assertEqual(guard.check_diff_base(repo, "auto"), [])

    def test_pre_push_skips_remote_branch_deletion(self) -> None:
        zero = "0" * 40
        res = subprocess.run(
            ["bash", str(PRE_PUSH_PATH), "origin", "https://example.invalid/repo.git"],
            input=f"(delete) {zero} refs/heads/old-branch {'a' * 40}\n",
            text=True,
            cwd=REPO_ROOT,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            check=False,
        )
        self.assertEqual(res.returncode, 0, msg=res.stderr)
        self.assertIn("Skipping pre-push checks for remote branch deletion.", res.stdout)


if __name__ == "__main__":
    unittest.main()
