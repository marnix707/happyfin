#!/usr/bin/env bash
# Renames the plugin everywhere (namespace, folders, files, text).
# The plugin GUID stays UNCHANGED, so Jellyfin still sees it as the same plugin.
#
# Usage (from the project folder): scripts/rename.sh MijnNaam
set -euo pipefail
cd "$(dirname "$0")/.."

OLD="HappyFin"
NEW="${1:-}"

if [[ ! "$NEW" =~ ^[A-Za-z][A-Za-z0-9]*$ ]]; then
  echo "Usage: scripts/rename.sh <NewName>   (letters and digits only, starting with a letter)" >&2
  exit 1
fi
if [[ "$NEW" == "$OLD" ]]; then echo "Name is already $OLD."; exit 0; fi
if ! grep -rqI "$OLD" --exclude-dir={bin,obj,.git,artifacts} . ; then
  echo "No '$OLD' found anymore; already renamed?" >&2; exit 1
fi

# 1. contents of text files
grep -rlI "$OLD" --exclude-dir={bin,obj,.git,artifacts} . | while read -r f; do
  sed -i "s/${OLD}/${NEW}/g" "$f"
done

# 2. names of files and folders (deepest first, so paths stay valid)
find . -depth \( -name bin -o -name obj -o -name .git -o -name artifacts \) -prune -o -name "*${OLD}*" -print |
while read -r p; do
  d="$(dirname "$p")"; b="$(basename "$p")"
  mv "$p" "$d/${b//$OLD/$NEW}"
done

echo "Renamed: $OLD -> $NEW  (GUID unchanged)."
echo "Check:  dotnet build && dotnet test"
