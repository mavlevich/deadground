#!/usr/bin/env python3
"""Repository quality guards shared by git hooks and CI.

Checks:
1. No forbidden Unicode en-dash (U+2013) or em-dash (U+2014) in text files, diffs, or commit messages.
2. Every GC.GetAllocatedBytesForCurrentThread call in xUnit tests under tests/ (outside
   tests/Benchmarks/) must be lexically inside an active NoGcAllocationWindow using scope.
3. No whitespace/conflict-marker errors when running in staged or diff-base mode.
4. No AI attribution or Co-Authored-By trailers in commit messages.
5. No accidental hint_depth_texture or hint_screen_texture reads in .gdshader files (causes Metal TBDR
   MSAA resolve flushes on Apple Silicon) unless opted in with 'perf-guard: allow-screen-read'.
"""

from __future__ import annotations

import argparse
import re
import subprocess
import sys
from pathlib import Path

FORBIDDEN_DASHES = ("\u2013", "\u2014")
ALLOC_CALL_RE = re.compile(r"\bGC\s*\.\s*GetAllocatedBytesForCurrentThread\b")
SHADER_TBDR_FLUSH_RE = re.compile(r"\b(?:hint_depth_texture|hint_screen_texture)\b")
SHADER_ALLOW_MARKER = "perf-guard: allow-screen-read"
USING_DECL_RE = re.compile(
    r"\busing\s+(?:var|NoGcAllocationWindow\??)\s+\w+\s*=\s*[^;]*(?:new\s+NoGcAllocationWindow\s*\(|new\s*\()"
)
USING_BLOCK_RE = re.compile(
    r"\busing\s*\(.*(?:new\s+NoGcAllocationWindow\s*\(|\bNoGcAllocationWindow\??\s+\w+\s*=\s*new\s*\()",
    re.DOTALL,
)
SCOPE_TOKEN_RE = re.compile(r"\{|\}|;|\bGC\s*\.\s*GetAllocatedBytesForCurrentThread\b")

COMMIT_FORBIDDEN_PATTERNS = (
    (re.compile(r"^\s*co-authored-by\s*:", re.IGNORECASE), "Co-Authored-By trailer"),
    (
        re.compile(
            r"(?:\U0001F916\s*generated\s+(?:with|by)\b|\bgenerated\s+(?:with|by)\s+(?:claude|chatgpt|gpt|copilot|gemini|cursor|codex|antigravity|ai\b))",
            re.IGNORECASE,
        ),
        "AI attribution phrase",
    ),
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


def strip_csharp_comments_and_strings(src: str) -> str:
    """Replace C# comments and string/char literals while preserving line numbers."""
    out: list[str] = []
    i = 0
    n = len(src)
    while i < n:
        ch = src[i]
        if ch == "/" and i + 1 < n and src[i + 1] == "/":
            while i < n and src[i] != "\n":
                i += 1
        elif ch == "/" and i + 1 < n and src[i + 1] == "*":
            i += 2
            while i + 1 < n and not (src[i] == "*" and src[i + 1] == "/"):
                if src[i] == "\n":
                    out.append("\n")
                i += 1
            i += 2
        elif (
            (ch == "@" and i + 1 < n and src[i + 1] == '"')
            or (ch == "@" and i + 2 < n and src[i + 1] == "$" and src[i + 2] == '"')
            or (ch == "$" and i + 2 < n and src[i + 1] == "@" and src[i + 2] == '"')
        ):
            out.append('""')
            i += 2 if ch == "@" and src[i + 1] == '"' else 3
            while i < n:
                if src[i] == '"':
                    if i + 1 < n and src[i + 1] == '"':
                        i += 2
                        continue
                    i += 1
                    break
                if src[i] == "\n":
                    out.append("\n")
                i += 1
        elif ch == '"':
            out.append('""')
            i += 1
            while i < n:
                if src[i] == "\\":
                    i += 2
                    continue
                if src[i] == '"':
                    i += 1
                    break
                if src[i] == "\n":
                    out.append("\n")
                i += 1
        elif ch == "'":
            out.append("''")
            i += 1
            while i < n:
                if src[i] == "\\":
                    i += 2
                    continue
                if src[i] == "'":
                    i += 1
                    break
                i += 1
        else:
            out.append(ch)
            i += 1
    return "".join(out)


def find_unwrapped_alloc_calls(text: str) -> list[int]:
    """Return 1-based line numbers of GC.GetAllocatedBytesForCurrentThread calls outside NoGcAllocationWindow."""
    if not ALLOC_CALL_RE.search(text):
        return []
    clean = strip_csharp_comments_and_strings(text)
    if not ALLOC_CALL_RE.search(clean):
        return []

    scopes: list[bool] = [False]
    stmt_start = 0
    unwrapped_lines: list[int] = []

    for match in SCOPE_TOKEN_RE.finditer(clean):
        tok = match.group(0)
        if tok == "{":
            header = clean[stmt_start : match.start()]
            scopes.append(bool(USING_BLOCK_RE.search(header)))
            stmt_start = match.end()
        elif tok == "}":
            if len(scopes) > 1:
                scopes.pop()
            stmt_start = match.end()
        elif tok == ";":
            stmt = clean[stmt_start : match.end()]
            if USING_DECL_RE.search(stmt):
                scopes[-1] = True
            stmt_start = match.end()
        else:
            if not any(scopes):
                line_no = clean.count("\n", 0, match.start()) + 1
                unwrapped_lines.append(line_no)
    return unwrapped_lines


def find_forbidden_dashes(text: str) -> list[tuple[int, str]]:
    hits: list[tuple[int, str]] = []
    for line_no, line in enumerate(text.splitlines(), start=1):
        for ch in FORBIDDEN_DASHES:
            if ch in line:
                name = "en-dash (U+2013)" if ch == "\u2013" else "em-dash (U+2014)"
                hits.append((line_no, name))
                break
    return hits


def find_shader_tbdr_flushes(text: str) -> list[tuple[int, str]]:
    """Return 1-based lines in .gdshader files that read screen/depth textures without an explicit opt-in."""
    if not SHADER_TBDR_FLUSH_RE.search(text):
        return []
    hits: list[tuple[int, str]] = []
    in_block_comment = False
    for line_no, raw_line in enumerate(text.splitlines(), start=1):
        code_part = raw_line
        if in_block_comment:
            end_idx = code_part.find("*/")
            if end_idx == -1:
                continue
            code_part = code_part[end_idx + 2 :]
            in_block_comment = False
        while "/*" in code_part:
            start_idx = code_part.find("/*")
            end_idx = code_part.find("*/", start_idx + 2)
            if end_idx == -1:
                code_part = code_part[:start_idx]
                in_block_comment = True
                break
            code_part = code_part[:start_idx] + code_part[end_idx + 2 :]
        slash_idx = code_part.find("//")
        if slash_idx != -1:
            code_part = code_part[:slash_idx]
        match = SHADER_TBDR_FLUSH_RE.search(code_part)
        if match and SHADER_ALLOW_MARKER not in raw_line:
            hits.append((line_no, match.group(0)))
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
        for line_no in find_unwrapped_alloc_calls(text):
            errors.append(
                f"{rel_path}:{line_no}: calls GC.GetAllocatedBytesForCurrentThread outside an active NoGcAllocationWindow scope. "
                "Wrap each zero-allocation measurement in NoGcAllocationWindow to avoid parallel GC flakes."
            )
    normalized = rel_path.replace("\\", "/")
    if normalized.endswith(".gdshader"):
        for line_no, hint_name in find_shader_tbdr_flushes(text):
            errors.append(
                f"{rel_path}:{line_no}: uses {hint_name}, which triggers a full-screen Metal TBDR MSAA resolve flush. "
                "Prefer vertex-baked depth or alpha blending, or document why it is required with '// perf-guard: allow-screen-read'."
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
