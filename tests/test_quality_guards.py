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

    def test_requires_no_gc_window_in_unit_tests(self) -> None:
        errors: list[str] = []
        bad_test = b"long b = GC.GetAllocatedBytesForCurrentThread();"
        guard.check_text_content("tests/Engine.Core.Tests/SampleTests.cs", bad_test, errors)
        self.assertEqual(len(errors), 1)
        self.assertIn("NoGcAllocationWindow", errors[0])

        ok_test = b"using NoGcAllocationWindow w = new(); long b = GC.GetAllocatedBytesForCurrentThread();"
        errors.clear()
        guard.check_text_content("tests/Engine.Core.Tests/SampleTests.cs", ok_test, errors)
        self.assertEqual(errors, [])

        errors.clear()
        guard.check_text_content("tests/Benchmarks/Program.cs", bad_test, errors)
        self.assertEqual(errors, [])

    def test_commit_msg_rules(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            msg = Path(td) / "COMMIT_EDITMSG"

            msg.write_text("Fix CI stability and git hooks\n# comment with \u2014 dash\n", encoding="utf-8")
            self.assertEqual(guard.check_commit_msg(msg), [])

            msg.write_text("Fix CI \u2014 bad dash\n", encoding="utf-8")
            errs = guard.check_commit_msg(msg)
            self.assertEqual(len(errs), 1)
            self.assertIn("em-dash", errs[0])

            msg.write_text("Fix CI\n\nCo-Authored-By: Bot <bot@example.com>\n", encoding="utf-8")
            errs = guard.check_commit_msg(msg)
            self.assertEqual(len(errs), 1)
            self.assertIn("Co-Authored-By", errs[0])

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
