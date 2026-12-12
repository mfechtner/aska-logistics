#!/usr/bin/env bash
# Builds a release zip (BepInEx + mod, no debug server) into dist/.
# Bump Version in src/AskaLogistics/Plugin.cs first: an existing zip for that version is never overwritten.
# Usage: ./release.sh <bepinex.zip> [--publish]   (BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793, see INSTALL.md)
#   --publish: also tag v<version>, push the tag and create the GitHub release with the zip (needs gh).
set -euo pipefail
cd "$(dirname "$0")"
bepinex=${1:?path to BepInEx zip}
publish=${2:-}
version=$(grep -oP 'Version = "\K[^"]+' src/AskaLogistics/Plugin.cs)
zip="$PWD/dist/AskaLogistics-$version-win.zip"
[[ -e $zip ]] && { echo "$zip exists – bump Version in Plugin.cs"; exit 1; }
tmp=$(mktemp -d); trap 'rm -rf "$tmp"' EXIT
dotnet build src/AskaLogistics -c Release -p:AskaGameDir="${AskaGameDir:-$PWD/.game}" -o "$tmp/build" -v q -nologo
mkdir -p "$tmp/pkg/BepInEx/plugins" dist
unzip -q "$bepinex" -d "$tmp/pkg"
cp "$tmp/build/AskaLogistics.dll" "$tmp/pkg/BepInEx/plugins/"
cp INSTALL.md LICENSE.md "$tmp/pkg/"
cp third_party/BepInEx-LICENSE.txt "$tmp/pkg/BepInEx/LICENSE-BepInEx.txt" # LGPL-2.1, source: github.com/BepInEx/BepInEx
(cd "$tmp/pkg" && zip -qr "$zip" .)
echo "$zip"
if [[ $publish == --publish ]]; then
  [[ -z $(git status --porcelain) ]] || { echo "commit your changes first"; exit 1; }
  git tag -a "v$version" -m "AskaLogistics $version"
  git push origin "v$version"
  gh release create "v$version" "$zip" --title "AskaLogistics $version" --generate-notes
fi
