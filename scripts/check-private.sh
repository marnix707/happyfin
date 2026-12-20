#!/usr/bin/env bash
# Checks that nothing identifiable or secret is in the repo. Run this BEFORE every commit/push.
#
# 1. Personal list: put one regex per line in ./.private-denylist (it is in .gitignore, so NOT in the repo):
#    your domains, public/internal IPs, hostnames, usernames. Whoever commits that list publishes it.
#    Other path: PRIVATE_DENYLIST=/path/to/file scripts/check-private.sh
# 2. Generic patterns (also in CI): private keys, GitHub/AWS/Slack tokens, e-mail addresses.
# 3. Git authors: commits may only contain a noreply address (otherwise your e-mail is public in the history).
set -uo pipefail
cd "$(dirname "$0")/.."
fail=0
if git rev-parse --git-dir >/dev/null 2>&1; then
  files=$(git ls-files --cached --others --exclude-standard)
else
  files=$(find . -type f -not -path './.git/*' -not -path '*/bin/*' -not -path '*/obj/*' -not -path './artifacts/*' -not -name .private-denylist | sed 's|^\./||')
fi

DENY="${PRIVATE_DENYLIST:-.private-denylist}"
if [ -f "$DENY" ]; then
  pats=$(grep -vE '^\s*(#|$)' "$DENY")
  if [ -n "$pats" ] && echo "$files" | xargs -d '\n' grep -nIiE -f <(echo "$pats") 2>/dev/null; then
    echo "!! Personal denylist matches above." >&2; fail=1
  fi
else
  echo "(no personal denylist found; create .private-denylist, see the top of this script)"
fi

generic='-----BEGIN [A-Z ]*PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|AKIA[0-9A-Z]{16}|xox[baprs]-[A-Za-z0-9-]{10,}|[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+\.[A-Za-z]{2,}'
if echo "$files" | xargs -d '\n' grep -nIE "$generic" 2>/dev/null | grep -vE 'noreply@|@users\.noreply\.github\.com'; then
  echo "!! Possible secret or e-mail address above." >&2; fail=1
fi

if git rev-parse --git-dir >/dev/null 2>&1 && git rev-parse HEAD >/dev/null 2>&1; then
  bad=$(git log --all --format='%ae%n%ce' | sort -u | grep -viE 'noreply' || true)
  if [ -n "$bad" ]; then echo "!! Git history contains non-noreply e-mail address(es):"; echo "$bad"; fail=1; fi
fi

[ $fail -eq 0 ] && echo "OK: nothing identifiable or secret found." || { echo "FAILED." >&2; exit 1; }
