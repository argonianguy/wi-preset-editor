#!/bin/bash
# Builds everything and packs it for people who don't want to build it: dist/wi-preset-editor-<version>-linux-x64.tar.gz
# with the editor, the exporter (including the .NET runtime), the UE4SS mod and the licenses. No game files.
# Used by .github/workflows/linux.yml. Uses the tools of the system it runs on; for a package that also runs on older
# distributions, run it on an old one.
set -euo pipefail
cd "$(dirname "$0")/.."
version=$(sed -n 's/^version = "\(.*\)"/\1/p' app/Cargo.toml | head -1)
name="wi-preset-editor-$version-linux-x64"
out="dist/$name"
rm -rf dist
mkdir -p "$out"

tools/wi-export/build-natives.sh
(cd app && cargo build --release --locked)
# InvariantGlobalization: works without the ICU libraries
dotnet publish tools/wi-export/wi-export.csproj -c Release -r linux-x64 --self-contained \
  -p:InvariantGlobalization=true -p:DebugType=none -o "$out/exporter"

install -m755 app/target/release/wi-preset-editor app/install.sh "$out/"
install -m644 app/icons/icon.png README.md LICENSE screenshot.png "$out/"
cp -r tools/AutoDumpUSMAP "$out/"
python3 tools/licenses.py > "$out/THIRD-PARTY-LICENSES.txt"

# never ship game files or the proprietary Oodle library (the exporter downloads that one itself)
if find "$out" \( -iname '*.usmap' -o -iname '*oodle-data*' -o -iname 'oo2core*' -o -iname '*.glb' -o -name catalog.json \) | grep .; then
  echo "these files must not be in the package" >&2; exit 1
fi
for f in wi-preset-editor exporter/wi-export exporter/CUE4Parse-Natives.so; do test -s "$out/$f"; done

tar -C dist --owner=0 --group=0 -czf "dist/$name.tar.gz" "$name"
(cd dist && sha256sum "$name.tar.gz" > "$name.tar.gz.sha256")
echo "built dist/$name.tar.gz"
