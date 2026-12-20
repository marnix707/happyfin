#!/usr/bin/env python3
"""Voegt een versie toe aan manifest.json (het Jellyfin plugin-repository-manifest).

Gebruik: update-manifest.py <zip> <repo owner/naam> <tag>
Metadata (naam, GUID, versie, targetAbi, ...) komt uit build.yaml, de checksum (MD5, zo eist Jellyfin het)
wordt uit de zip berekend. Draait in de release-workflow; lokaal te proberen op een kopie.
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
entry = {
    "version": version,
    "changelog": meta.get("changelog", "").strip() or f"Release {tag}",
    "targetAbi": meta["targetAbi"],
    "sourceUrl": f"https://github.com/{repo}/releases/download/{tag}/{os.path.basename(zip_path)}",
    "checksum": md5,
    "timestamp": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
}

manifest = json.load(open("manifest.json")) if os.path.exists("manifest.json") else []
plugin = next((p for p in manifest if p["guid"] == meta["guid"]), None)
if plugin is None:
    plugin = {"guid": meta["guid"], "name": meta["name"], "description": meta.get("description", ""),
              "overview": meta.get("overview", ""), "owner": meta.get("owner", ""),
              "category": meta.get("category", "General"), "versions": []}
    manifest.append(plugin)
plugin["versions"] = [v for v in plugin["versions"] if v["version"] != version]
plugin["versions"].insert(0, entry)   # nieuwste bovenaan
json.dump(manifest, open("manifest.json", "w", encoding="utf-8"), indent=2, ensure_ascii=False)
open("manifest.json", "a").write("\n")
print(f"manifest.json: {meta['name']} {version} (md5 {md5})")
