"""Prints the licenses of everything in the packaged build: Rust crates, NuGet packages, the .NET runtime, three.js, ACL.
Run by package.sh after both programs are built."""
import json, pathlib, re, subprocess, sys
import xml.etree.ElementTree as ET

root = pathlib.Path(__file__).resolve().parent.parent
is_license = re.compile(r"^(licen[cs]e|copying|notice|unlicense|third-party-notices)", re.I)
components, texts = [], {}      # (name, version, license, url, copyright); license text -> names


def add(name, version, license, url, copyright, folder):
    components.append((name, version, license or "see its text or website", url or "", copyright or ""))
    files = [f for f in sorted(folder.iterdir()) if f.is_file() and is_license.match(f.name)] if folder else []
    for f in files:
        text = f.read_text("utf-8", "replace").replace("\r\n", "\n").strip()
        texts.setdefault(text, []).append(name)


meta = json.loads(subprocess.check_output(
    ["cargo", "metadata", "--format-version", "1", "--locked", "--filter-platform", "x86_64-unknown-linux-gnu"], cwd=root / "app"))
used = {n["id"] for n in meta["resolve"]["nodes"]}
for p in meta["packages"]:
    if p["id"] in used and p["source"]:
        add(p["name"], p["version"], p["license"], p["repository"], ", ".join(p["authors"]), pathlib.Path(p["manifest_path"]).parent)

assets = json.loads((root / "tools/wi-export/obj/project.assets.json").read_text())
folders = [pathlib.Path(f) for f in assets["packageFolders"]]
target = next(v for k, v in assets["targets"].items() if k.endswith("/linux-x64"))
nuget = [k for k, v in target.items() if v.get("runtime") or v.get("native")]
runtime = [f"{d['name']}/{d['version'].strip('[]').split(',')[0]}"
           for fw in assets["project"]["frameworks"].values() for d in fw.get("downloadDependencies", []) if "Runtime.linux-x64" in d["name"]]
for key in sorted(nuget) + runtime:
    name, version = key.split("/")
    folder = next((f / name.lower() / version.lower() for f in folders if (f / name.lower() / version.lower()).is_dir()), None)
    if folder is None:
        sys.exit(f"{key}: package folder not found")
    m = next(e for e in ET.parse(next(folder.glob("*.nuspec"))).getroot() if e.tag.endswith("metadata"))
    get = lambda tag: next((e for e in m if e.tag.endswith("}" + tag)), None)
    text = lambda tag: (get(tag).text or "").strip() if get(tag) is not None else ""
    lic = get("license")
    license = lic.text if lic is not None and lic.get("type") == "expression" else text("licenseUrl")
    if lic is not None and lic.get("type") == "file" and not is_license.match(pathlib.Path(lic.text).name):
        texts.setdefault((folder / lic.text.replace("\\", "/")).read_text("utf-8", "replace").strip(), []).append(name)
    repo = get("repository")
    add(name, version, license, text("projectUrl") or (repo.get("url") if repo is not None else ""), text("copyright") or text("authors"), folder)

vendor = root / "app/ui/vendor"
add("three.js", "r160", "MIT", "https://threejs.org", "three.js authors", None)
texts.setdefault((vendor / "LICENSE-three.txt").read_text().strip(), []).append("three.js")
acl = root / "tools/CUE4Parse-src/CUE4Parse-Natives/ACL/external/acl"
add("ACL", "", "MIT", "https://github.com/nfrechette/acl", "Nicholas Frechette & Animation Compression Library contributors", acl)
add("RTM", "", "MIT", "https://github.com/nfrechette/rtm", "Nicholas Frechette & Realtime Math contributors", acl / "external/rtm")

MIT = """Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE."""
with_text = {n for names in texts.values() for n in names}
bare = [c for c in components if c[0] not in with_text]
if any("MIT" in c[2] for c in bare):
    texts[MIT] = [f"{c[0]} (copyright: {c[4]})" for c in bare if "MIT" in c[2]]

line = "=" * 100
print("WI Preset Editor itself is under the MIT license (see LICENSE). It includes the following components.\n")
for name, version, license, url, copyright in components:
    print(f"- {name} {version}: {license}" + (f" | {url}" if url else "") + (f" | {copyright}" if copyright else ""))
for text, names in texts.items():
    print(f"\n{line}\n{', '.join(sorted(set(names)))}\n{line}\n{text}")
