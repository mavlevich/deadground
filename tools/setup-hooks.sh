#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "$0")/.." && pwd)"
chmod +x "$repo_root/tools/check-quality-guards.py"
chmod +x "$repo_root/tools/git-hooks/pre-commit" \
         "$repo_root/tools/git-hooks/commit-msg" \
         "$repo_root/tools/git-hooks/pre-push"

prev_hooks_path="$(git -C "$repo_root" config --local --get core.hooksPath 2>/dev/null || true)"
if [[ -n "$prev_hooks_path" && "$prev_hooks_path" != "tools/git-hooks" ]]; then
    echo "Note: replacing previous core.hooksPath='$prev_hooks_path' with 'tools/git-hooks'."
fi

git -C "$repo_root" config core.hooksPath tools/git-hooks

common_git_dir="$(git -C "$repo_root" rev-parse --git-common-dir)"
if [[ -f "$common_git_dir/hooks/pre-push" ]]; then
    echo "Note: legacy $common_git_dir/hooks/pre-push is now superseded by core.hooksPath=tools/git-hooks."
fi

echo "Configured git core.hooksPath=tools/git-hooks (applies to main repo and all worktrees)."
