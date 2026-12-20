#!/usr/bin/env bash
# Bouwt de plugin en maakt in ./artifacts:
#   Jellyfin.Plugin.NepHub.dll        <- dit bestand moet in de plugin-map op de server
#   NepHub_<versie>.zip               <- hetzelfde, als zip
#   *.sha256                          <- controlesom
#
# Draait overal waar de .NET 10 SDK staat (je eigen pc, of in CI). Niet op je Jellyfin-server nodig.
set -euo pipefail
cd "$(dirname "$0")/.."

PROJECT="Jellyfin.Plugin.NepHub/Jellyfin.Plugin.NepHub.csproj"
NAME="NepHub"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$PROJECT" | head -n1)"
[ -n "$VERSION" ] || { echo "Kon <Version> niet vinden in $PROJECT" >&2; exit 1; }

OUT="artifacts"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT
rm -rf "$OUT" && mkdir -p "$OUT"

dotnet publish "$PROJECT" -c Release --nologo -o "$STAGE"

# Alleen de plugin-DLL: de Jellyfin-DLL's levert de server zelf (anders versie-conflicten).
DLL="Jellyfin.Plugin.${NAME}.dll"
[ -f "$STAGE/$DLL" ] || { echo "Verwachte $DLL niet in de publish-uitvoer" >&2; exit 1; }
cp "$STAGE/$DLL" "$OUT/$DLL"

(cd "$OUT" && python3 -m zipfile -c "${NAME}_${VERSION}.zip" "$DLL")
(cd "$OUT" && sha256sum "$DLL" "${NAME}_${VERSION}.zip" > "SHA256SUMS")

echo
echo "Klaar: $OUT/"
ls -la "$OUT"
echo
echo "Plugin-map op de server: .../plugins/${NAME}_${VERSION}/"
