#!/usr/bin/env bash
# Builds the plugin and creates in ./artifacts:
#   Jellyfin.Plugin.HappyFin.dll        <- this file goes into the plugin folder on the server
#   HappyFin_<versie>.zip               <- the same, zipped
#   *.sha256                          <- checksum
#
# Runs anywhere the .NET 10 SDK is installed (your PC or CI). Not needed on the Jellyfin server.
set -euo pipefail
cd "$(dirname "$0")/.."

PROJECT="Jellyfin.Plugin.HappyFin/Jellyfin.Plugin.HappyFin.csproj"
NAME="HappyFin"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$PROJECT" | head -n1)"
[ -n "$VERSION" ] || { echo "Could not find <Version> in $PROJECT" >&2; exit 1; }

OUT="artifacts"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT
rm -rf "$OUT" && mkdir -p "$OUT"

dotnet publish "$PROJECT" -c Release --nologo -o "$STAGE"

# Only the plugin DLL: the server provides the Jellyfin DLLs itself (otherwise version conflicts).
DLL="Jellyfin.Plugin.${NAME}.dll"
[ -f "$STAGE/$DLL" ] || { echo "Expected $DLL not found in the publish output" >&2; exit 1; }
cp "$STAGE/$DLL" "$OUT/$DLL"

(cd "$OUT" && python3 -m zipfile -c "${NAME}_${VERSION}.zip" "$DLL")
(cd "$OUT" && sha256sum "$DLL" "${NAME}_${VERSION}.zip" > "SHA256SUMS")

echo
echo "Done: $OUT/"
ls -la "$OUT"
echo
echo "Plugin folder on the server: .../plugins/${NAME}_${VERSION}/"
