#!/usr/bin/env python3
"""Adds a version to manifest.json (the Jellyfin plugin repository manifest).

Usage: update-manifest.py <zip> <repo owner/naam> <tag>
Metadata (name, GUID, version, targetAbi, ...) comes from build.yaml; the checksum (MD5, as Jellyfin requires)
is computed from the zip. Runs in the release workflow; can be tried locally on a copy.
"""
import datetime, hashlib, json, os, re, sys

zip_path, repo, tag = sys.argv[1:4]
meta = {}
for line in open("build.yaml", encoding="utf-8"):
    m = re.match(r'^(\w+):\s*"?([^"#]*?)"?\s*(#.*)?$', line)
    if m and m.group(2):
        meta.setdefault(m.group(1), m.group(2).strip())

version = meta["version"]
md5 = hashlib.md5(open(zip_path, "rb").read()).hexdigest()
# CHANGELOG (environment, set by the release workflow) = the commit message; its first line is the changelog.
env_changelog = (os.environ.get("CHANGELOG") or "").strip().splitlines()
changelog = (env_changelog[0].strip()[:300] if env_changelog else "") or meta.get("changelog", "").strip() or f"Release {tag}"
entry = {
    "version": version,
    "changelog": changelog,
    "targetAbi": meta["targetAbi"],
    "sourceUrl": f"https://github.com/{repo}/releases/download/{tag}/{os.path.basename(zip_path)}",
    "checksum": md5,
    "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
}

manifest = json.load(open("manifest.json")) if os.path.exists("manifest.json") else []
plugin = next((p for p in manifest if p["guid"] == meta["guid"]), None)
if plugin is None:
    plugin = {"guid": meta["guid"], "versions": []}
    manifest.append(plugin)
# Refreshed every release, so the catalog does not keep showing an old description.
versions = plugin.pop("versions")
plugin.update({"name": meta["name"], "description": meta.get("description", ""), "overview": meta.get("overview", ""),
               "owner": meta.get("owner", ""), "category": meta.get("category", "General"), "versions": versions})
plugin["versions"] = [v for v in plugin["versions"] if v["version"] != version]
plugin["versions"].insert(0, entry)   # newest first
json.dump(manifest, open("manifest.json", "w", encoding="utf-8"), indent=2, ensure_ascii=False)
open("manifest.json", "a").write("\n")
print(f"manifest.json: {meta['name']} {version} (md5 {md5})")
