"""Packages the plugin zip and adds the new version to manifest.json.

Usage: release.py <version 4-part> <tag> <owner/repo>
Expects the published plugin in ./out and build.yaml / meta.json in the repo.
"""
import hashlib
import json
import os
import sys
import zipfile
from datetime import datetime, timezone

import yaml

version, tag, repo = sys.argv[1:4]
project = "Jellyfin.Plugin.LunarMusic"

with open("build.yaml", encoding="utf-8") as f:
    build = yaml.safe_load(f)

# meta.json inside the zip must carry the released version.
with open(f"{project}/meta.json", encoding="utf-8") as f:
    meta = json.load(f)
now = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
meta["version"] = version
meta["timestamp"] = now

os.makedirs("dist", exist_ok=True)
zip_name = f"LunarMusicServerPlugin_{version}.zip"
zip_path = os.path.join("dist", zip_name)
with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED) as z:
    for artifact in build["artifacts"]:
        z.write(os.path.join("out", artifact), artifact)
    z.writestr("meta.json", json.dumps(meta, indent=2))
    thumb = f"{project}/thumb.png"
    if os.path.exists(thumb):
        z.write(thumb, "thumb.png")

with open(zip_path, "rb") as f:
    checksum = hashlib.md5(f.read()).hexdigest().upper()

entry = {
    "version": version,
    "changelog": build["changelog"].strip(),
    "targetAbi": build["targetAbi"],
    "sourceUrl": f"https://github.com/{repo}/releases/download/{tag}/{zip_name}",
    "checksum": checksum,
    "timestamp": now,
}

try:
    with open("manifest.json", encoding="utf-8") as f:
        manifest = json.load(f)
    if not isinstance(manifest, list):
        manifest = []
except (FileNotFoundError, json.JSONDecodeError):
    manifest = []

plugin = next((p for p in manifest if p.get("guid", "").lower() == build["guid"].lower()), None)
if plugin is None:
    plugin = {"guid": build["guid"], "versions": []}
    manifest.append(plugin)

for key in ("name", "description", "overview", "owner", "category", "imageUrl"):
    plugin[key] = build[key]
plugin["versions"] = [v for v in plugin.get("versions", []) if v.get("version") != version]
plugin["versions"].insert(0, entry)

with open("manifest.json", "w", encoding="utf-8") as f:
    json.dump(manifest, f, indent=2)
    f.write("\n")

with open("release-notes.md", "w", encoding="utf-8") as f:
    f.write(build["changelog"].strip() + "\n")

print(f"Built {zip_path} md5={checksum}")
