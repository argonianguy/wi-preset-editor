#!/bin/sh
# Builds CUE4Parse's native helper with ACL only (decompresses the game's ACL animation clips: blinks, breathing) into
# tools/.cache/CUE4Parse-Natives.so; the exporter's build copies it next to wi-export.dll. Needs git and g++; compiles
# on this system, or in a distrobox named "wi-build" if there is one.
set -e
cd "$(dirname "$0")/.."
src=CUE4Parse-src
rev=7f08cea33f8f1457702a91552a07b4d9a5ca7eed   # the source this was tested with
if [ ! -d "$src" ]; then
  git init -q "$src"
  git -C "$src" fetch -q --depth 1 https://github.com/FabianFG/CUE4Parse.git $rev
  git -C "$src" checkout -q FETCH_HEAD
fi
git -C "$src" submodule update --init --depth 1 CUE4Parse-Natives/ACL/external/acl
git -C "$src/CUE4Parse-Natives/ACL/external/acl" submodule update --init --depth 1 external/rtm
mkdir -p .cache
n="$PWD/$src/CUE4Parse-Natives"
build="cd '$n' && g++ -std=c++14 -O2 -fPIC -shared -DWITH_ACL -IACL/external/acl/includes \
  -IACL/external/acl/external/rtm/includes -Icommon -I. ACL/ACL.cpp Features.cpp -o '$PWD/.cache/CUE4Parse-Natives.so'"
if command -v distrobox >/dev/null && distrobox list 2>/dev/null | grep -qw wi-build; then
  distrobox enter wi-build -- sh -c "$build"
else
  sh -c "$build"
fi
echo "built tools/.cache/CUE4Parse-Natives.so (now build wi-export, which copies it)"
