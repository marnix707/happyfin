#!/usr/bin/env bash
# Hernoemt de plugin overal (namespace, mappen, bestanden, tekst).
# De plugin-GUID blijft ONGEWIJZIGD, zodat Jellyfin het nog steeds als dezelfde plugin ziet.
#
# Gebruik (vanuit de projectmap):   scripts/rename.sh MijnNaam
set -euo pipefail
cd "$(dirname "$0")/.."

OLD="NepHub"
NEW="${1:-}"

if [[ ! "$NEW" =~ ^[A-Za-z][A-Za-z0-9]*$ ]]; then
  echo "Gebruik: scripts/rename.sh <NieuweNaam>   (alleen letters en cijfers, begint met een letter)" >&2
  exit 1
fi
if [[ "$NEW" == "$OLD" ]]; then echo "Naam is al $OLD."; exit 0; fi
if ! grep -rqI "$OLD" --exclude-dir={bin,obj,.git,artifacts} . ; then
  echo "Geen '$OLD' meer gevonden; al hernoemd?" >&2; exit 1
fi

# 1. inhoud van tekstbestanden
grep -rlI "$OLD" --exclude-dir={bin,obj,.git,artifacts} . | while read -r f; do
  sed -i "s/${OLD}/${NEW}/g" "$f"
done

# 2. namen van bestanden en mappen (diepste eerst, zodat paden blijven kloppen)
find . -depth \( -name bin -o -name obj -o -name .git -o -name artifacts \) -prune -o -name "*${OLD}*" -print |
while read -r p; do
  d="$(dirname "$p")"; b="$(basename "$p")"
  mv "$p" "$d/${b//$OLD/$NEW}"
done

echo "Hernoemd: $OLD -> $NEW  (GUID ongewijzigd)."
echo "Controle:  dotnet build && dotnet test"
