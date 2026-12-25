#!/usr/bin/env python3
"""Refresh the morph-name catalog and the "New" template embedded in app/ui/index.html (for maintainers, after a game
update; rebuild the app afterwards).

Reads every preset JSON in the given folders and rewrites the /*KNOWN*/ and /*TEMPLATE*/ blocks. Use the game's
install folder, which holds its built-in presets:

    python3 tools/build-data.py ".../steamapps/common/Wicked Island/WickedIsland"
"""
import glob
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))   # the repository
MORPH_SETS = ("currentMorphs", "longTermMorphs")


def load(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f)


def main():
    dirs = sys.argv[1:]
    if not dirs:
        sys.exit(__doc__)
    presets = {}
    for d in dirs:
        for p in sorted(glob.glob(os.path.join(d, "*.json"))):
            try:
                data = load(p)
            except (OSError, ValueError) as e:
                print(f"skip {p}: {e}", file=sys.stderr)
                continue
            if isinstance(data, dict) and any(k in data for k in MORPH_SETS):
                presets[p] = data
    if not presets:
        sys.exit("no presets found")

    names = sorted({n for d in presets.values() for k in MORPH_SETS for n in (d.get(k) or {})},
                   key=str.lower)

    # Template: the bundled preset with the most fields, morphs cleared.
    template = dict(max(presets.values(), key=len))
    for k in MORPH_SETS:
        template[k] = {}

    html_path = os.path.join(HERE, "app", "ui", "index.html")
    with open(html_path, encoding="utf-8") as f:
        html = f.read()
    html = re.sub(r"/\*KNOWN\*/.*?/\*END\*/", lambda _: "/*KNOWN*/" + json.dumps(names, ensure_ascii=False) + "/*END*/",
                  html, count=1, flags=re.S)
    html = re.sub(r"/\*TEMPLATE\*/.*?/\*END\*/", lambda _: "/*TEMPLATE*/" + json.dumps(template, ensure_ascii=False) + "/*END*/",
                  html, count=1, flags=re.S)
    with open(html_path, "w", encoding="utf-8") as f:
        f.write(html)
    print(f"{len(presets)} presets read, {len(names)} morph names, template has {len(template)} fields")


if __name__ == "__main__":
    main()
