#!/usr/bin/env bash
# Controleert of er iets identificeerbaars of geheims in de repo staat. Draai dit VOOR elke commit/push.
#
# 1. Persoonlijke lijst: zet in ./.private-denylist (staat in .gitignore, dus NIET in de repo) één regex per
#    regel: je domeinen, publieke/interne IP's, hostnamen, gebruikersnamen. Wie de lijst in de repo zet, publiceert hem.
#    Ander pad: PRIVATE_DENYLIST=/pad/naar/bestand scripts/check-private.sh
# 2. Algemene patronen (ook in CI): private keys, GitHub/AWS/Slack-tokens, e-mailadressen.
# 3. Git-auteurs: commits mogen alleen een noreply-adres bevatten (anders staat je e-mail publiek in de historie).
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
    echo "!! Persoonlijke denylist-treffers hierboven." >&2; fail=1
  fi
else
  echo "(geen persoonlijke denylist gevonden; maak .private-denylist aan, zie bovenaan dit script)"
fi

generic='-----BEGIN [A-Z ]*PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|AKIA[0-9A-Z]{16}|xox[baprs]-[A-Za-z0-9-]{10,}|[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+\.[A-Za-z]{2,}'
if echo "$files" | xargs -d '\n' grep -nIE "$generic" 2>/dev/null | grep -vE 'noreply@|@users\.noreply\.github\.com'; then
  echo "!! Mogelijk geheim of e-mailadres hierboven." >&2; fail=1
fi

if git rev-parse --git-dir >/dev/null 2>&1 && git rev-parse HEAD >/dev/null 2>&1; then
  bad=$(git log --all --format='%ae%n%ce' | sort -u | grep -viE 'noreply' || true)
  if [ -n "$bad" ]; then echo "!! Git-historie bevat niet-noreply e-mailadres(sen):"; echo "$bad"; fail=1; fi
fi

[ $fail -eq 0 ] && echo "OK: niets identificeerbaars of geheims gevonden." || { echo "GEFAALD." >&2; exit 1; }
