#!/usr/bin/env bash
# Builds, verifies, and publishes the site under gh-pages:/docs.
# This commits, pushes main, and force-pushes gh-pages.
# Requires bash 3.2 or later, git, and npm.
set -euo pipefail

if [[ $# -gt 0 ]]; then
    printf '%s\n' 'Usage: publish.sh (takes no arguments)' >&2
    exit 2
fi

cd "$(dirname "${BASH_SOURCE[0]}")"

npm test

git add . ':(exclude).astro/data-store.json' ':(exclude).astro/settings.json'
if [[ -n "$(git status --porcelain)" ]]; then
    git commit -m "Publish documentation $(date '+%Y-%m-%d %H:%M:%S')"
fi

git pull --rebase --autostash origin main
git push origin main

deploy_worktree="$(mktemp -d "${TMPDIR:-/tmp}/fluent-spec-gh-pages.XXXXXX")"
remove_deploy_worktree() {
    git worktree remove --force "$deploy_worktree" 2>/dev/null || rm -rf "$deploy_worktree"
}
trap remove_deploy_worktree EXIT

git worktree add --detach "$deploy_worktree" origin/gh-pages
rm -rf "$deploy_worktree/docs"
mkdir -p "$deploy_worktree/docs"
cp -R docs/. "$deploy_worktree/docs/"
(
    cd "$deploy_worktree"
    git add -f -A docs
    if [[ -n "$(git status --porcelain)" ]]; then
        git commit -m "Deploy documentation $(date '+%Y-%m-%d %H:%M:%S')"
        git push origin HEAD:gh-pages --force
    fi
)

printf '%s\n' 'Documentation published to https://fluent-specifications.danmarshall.dev.'
