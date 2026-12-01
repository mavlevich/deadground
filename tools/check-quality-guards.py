#!/usr/bin/env python3
"""Repository quality guards shared by git hooks and CI.

Checks:
1. No forbidden Unicode en-dash (U+2013) or em-dash (U+2014) in text files, diffs, or commit messages.
2. Any xUnit test file under tests/ (outside tests/Benchmarks/) that calls
   GC.GetAllocatedBytesForCurrentThread must also use NoGcAllocationWindow.
3. No whitespace/conflict-marker errors when running in staged or diff-base mode.
4. No AI attribution or Co-Authored-By trailers in commit messages.
"""

from __future__ import annotations

import argparse
import re
import subprocess
import sys
from pathlib import Path

FORBIDDEN_DASHES = ("\u2013", "\u2014")
ALLOC_CALL = "GC.GetAllocatedBytesForCurrentThread"
NO_GC_WINDOW = "NoGcAllocationWindow"
COMMIT_FORBIDDEN_PATTERNS = (
    (re.compile(r"^\s*co-authored-by\s*:", re.IGNORECASE), "Co-Authored-By trailer"),
    (re.compile(r"\bgenerated\s+(?:with|by)\b", re.IGNORECASE), "AI attribution phrase"),
)


def run_git(args: list[str], repo_root: Path, check: bool = True) -> subprocess.CompletedProcess[bytes]:
    return subprocess.run(
        ["git", *args],
        cwd=repo_root,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=check,
    )


def is_binary(data: bytes) -> bool:
    return b"\x00" in data[:4096]


def is_guarded_test_file(rel_path: str) -> bool:
    normalized = rel_path.replace("\\", "/")
    if not normalized.startswith("tests/") or not normalized.endswith(".cs"):
        return False
    if normalized.startswith("tests/Benchmarks/"):
        return False
    if normalized.endswith("/NoGcAllocationWindow.cs"):
        return False
    return True


def find_forbidden_dashes(text: str) -> list[tuple[int, str]]:
    hits: list[tuple[int, str]] = []
    for line_no, line in enumerate(text.splitlines(), start=1):
        for ch in FORBIDDEN_DASHES:
            if ch in line:
                name = "en-dash (U+2013)" if ch == "\u2013" else "em-dash (U+2014)"
                hits.append((line_no, name))
                break
    return hits


def check_text_content(rel_path: str, data: bytes, errors: list[str]) -> None:
    if is_binary(data):
        return
    text = data.decode("utf-8", errors="replace")
    for line_no, dash_name in find_forbidden_dashes(text):
        errors.append(
            f"{rel_path}:{line_no}: forbidden {dash_name}. Use standard ASCII hyphen (-) instead."
        )
    if is_guarded_test_file(rel_path):
        if ALLOC_CALL in text and NO_GC_WINDOW not in text:
            errors.append(
                f"{rel_path}: calls {ALLOC_CALL} without {NO_GC_WINDOW}. "
                "Wrap zero-allocation measurements in NoGcAllocationWindow to avoid parallel GC flakes."
            )


def check_all(repo_root: Path) -> list[str]:
    errors: list[str] = []
    res = run_git(["ls-files", "-z"], repo_root)
    paths = [p.decode("utf-8", errors="surrogateescape") for p in res.stdout.split(b"\x00") if p]
    for rel_path in paths:
        full_path = repo_root / rel_path
        if not full_path.is_file():
            continue
        data = full_path.read_bytes()
        check_text_content(rel_path, data, errors)
    return errors


def check_staged(repo_root: Path) -> list[str]:
    errors: list[str] = []
    ws_res = run_git(["diff", "--cached", "--check"], repo_root, check=False)
    if ws_res.returncode != 0:
        msg = ws_res.stdout.decode("utf-8", errors="replace").strip()
        errors.append(f"Staged diff has whitespace or conflict-marker issues:\n{msg}")

    res = run_git(["diff", "--cached", "--name-only", "--diff-filter=ACMR", "-z"], repo_root)
    paths = [p.decode("utf-8", errors="surrogateescape") for p in res.stdout.split(b"\x00") if p]
    for rel_path in paths:
        blob = run_git(["show", f":{rel_path}"], repo_root, check=False)
        if blob.returncode != 0:
            continue
        check_text_content(rel_path, blob.stdout, errors)
    return errors


def resolve_diff_base(repo_root: Path, requested_base: str) -> str | None:
    candidates = [requested_base]
    if requested_base == "auto":
        candidates = ["@{u}", "origin/main", "main", "HEAD~1"]

    for ref in candidates:
        probe = run_git(["rev-parse", "--verify", "--quiet", ref], repo_root, check=False)
        if probe.returncode == 0:
            mb = run_git(["merge-base", ref, "HEAD"], repo_root, check=False)
            if mb.returncode == 0:
                return mb.stdout.decode("utf-8").strip()
            return probe.stdout.decode("utf-8").strip()
    return None


def check_diff_base(repo_root: Path, requested_base: str) -> list[str]:
    base_sha = resolve_diff_base(repo_root, requested_base)
    if not base_sha:
        return check_all(repo_root)

    errors: list[str] = []
    ws_res = run_git(["diff", "--check", f"{base_sha}...HEAD"], repo_root, check=False)
    if ws_res.returncode != 0:
        msg = ws_res.stdout.decode("utf-8", errors="replace").strip()
        errors.append(f"Diff against {base_sha[:8]} has whitespace or conflict-marker issues:\n{msg}")

    res = run_git(["diff", "--name-only", "--diff-filter=ACMR", "-z", f"{base_sha}...HEAD"], repo_root)
    paths = [p.decode("utf-8", errors="surrogateescape") for p in res.stdout.split(b"\x00") if p]
    for rel_path in paths:
        blob = run_git(["show", f"HEAD:{rel_path}"], repo_root, check=False)
        if blob.returncode != 0:
            continue
        check_text_content(rel_path, blob.stdout, errors)
    return errors


def check_commit_msg(msg_path: Path) -> list[str]:
    errors: list[str] = []
    raw = msg_path.read_text(encoding="utf-8", errors="replace")
    kept_lines: list[tuple[int, str]] = []
    for line_no, line in enumerate(raw.splitlines(), start=1):
        if line.startswith("# ------------------------ >8 ------------------------"):
            break
        if line.startswith("#"):
            continue
        kept_lines.append((line_no, line))

    for line_no, line in kept_lines:
        for ch in FORBIDDEN_DASHES:
            if ch in line:
                name = "en-dash (U+2013)" if ch == "\u2013" else "em-dash (U+2014)"
                errors.append(
                    f"commit message line {line_no}: forbidden {name}. Use standard ASCII hyphen (-) instead."
                )
                break
        for pattern, label in COMMIT_FORBIDDEN_PATTERNS:
            if pattern.search(line):
                errors.append(
                    f"commit message line {line_no}: forbidden {label}. Keep commits free of AI attribution and co-author trailers."
                )
    return errors


def main() -> int:
    parser = argparse.ArgumentParser(description="Dead Ground repository quality guards.")
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--all", action="store_true", help="Check all tracked files in the repository.")
    group.add_argument("--staged", action="store_true", help="Check staged files for pre-commit.")
    group.add_argument(
        "--diff-base",
        metavar="REF",
        help="Check files changed since REF (or 'auto' to pick upstream / origin/main / HEAD~1).",
    )
    group.add_argument("--commit-msg", metavar="FILE", help="Validate a commit message file.")
    args = parser.parse_args()

    if args.commit_msg:
        errors = check_commit_msg(Path(args.commit_msg))
    else:
        repo_root = Path(
            subprocess.check_output(["git", "rev-parse", "--show-toplevel"]).decode("utf-8").strip()
        )
        if args.all:
            errors = check_all(repo_root)
        elif args.staged:
            errors = check_staged(repo_root)
        else:
            errors = check_diff_base(repo_root, args.diff_base)

    if errors:
        print("Quality guard check failed:", file=sys.stderr)
        for err in errors:
            print(f"  - {err}", file=sys.stderr)
        return 1

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
