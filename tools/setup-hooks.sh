#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "$0")/.." && pwd)"
chmod +x "$repo_root/tools/check-quality-guards.py"
chmod +x "$repo_root/tools/git-hooks/pre-commit" \
         "$repo_root/tools/git-hooks/commit-msg" \
         "$repo_root/tools/git-hooks/pre-push"

git -C "$repo_root" config core.hooksPath tools/git-hooks

echo "Configured git core.hooksPath=tools/git-hooks (applies to main repo and all worktrees)."
