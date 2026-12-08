"""Add the just-released version to manifest.json (Jellyfin plugin catalog)."""
import hashlib, json, os, sys
from datetime import datetime, timezone

import yaml

zip_path, tag = sys.argv[1], sys.argv[2]
repo = os.environ["GITHUB_REPOSITORY"]

with open("build.yaml", encoding="utf-8") as f:
    build = yaml.safe_load(f)

with open(zip_path, "rb") as f:
    checksum = hashlib.md5(f.read()).hexdigest()

version = {
    "version": str(build["version"]),
    "changelog": str(build.get("changelog", "")).strip(),
    "targetAbi": str(build["targetAbi"]),
    "sourceUrl": f"https://github.com/{repo}/releases/download/{tag}/{os.path.basename(zip_path)}",
    "checksum": checksum,
    "timestamp": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
}

manifest = []
if os.path.exists("manifest.json"):
    with open("manifest.json", encoding="utf-8") as f:
        manifest = json.load(f)

entry = next((p for p in manifest if p.get("guid") == build["guid"]), None)
if entry is None:
    entry = {"guid": build["guid"], "versions": []}
    manifest.append(entry)

# Keep the descriptive fields in sync with build.yaml
for key in ("name", "description", "overview", "owner", "category", "imageUrl"):
    if key in build:
        entry[key] = build[key]

entry["versions"] = [v for v in entry.get("versions", []) if v["version"] != version["version"]]
entry["versions"].insert(0, version)

with open("manifest.json", "w", encoding="utf-8") as f:
    json.dump(manifest, f, indent=2)
    f.write("\n")
print(f"manifest.json updated: {version['version']} md5={checksum}")
