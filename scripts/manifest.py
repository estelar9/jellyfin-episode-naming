"""Crée dist/manifest.json, le catalogue que Jellyfin lit, à partir des ZIP compilés."""
import datetime
import hashlib
import json
import pathlib
import sys

base_url = sys.argv[1]
dist = pathlib.Path("dist")
# Version du plugin -> version minimale de Jellyfin. Jellyfin choisit la plus haute compatible.
builds = {"1.0.12.0": "12.0.0.0", "1.0.11.0": "10.11.0.0", "1.0.10.0": "10.10.0.0"}
now = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
versions = []
for version, abi in builds.items():
    name = f"episode-naming_{version}.zip"
    versions.append({
        "version": version,
        "changelog": "Première version",
        "targetAbi": abi,
        "sourceUrl": f"{base_url}/{name}",
        "checksum": hashlib.md5((dist / name).read_bytes()).hexdigest(),
        "timestamp": now,
    })
(dist / "manifest.json").write_text(json.dumps([{
    "guid": "6f0d3c52-2f5e-4b0c-9a43-9e1f7f5b8c21",
    "name": "Episode Naming",
    "overview": "Numérotation des épisodes téléchargés et ZIP par saison",
    "description": "Ajoute saison et épisode au nom des épisodes téléchargés, et propose des ZIP rangés par saison.",
    "owner": base_url.split("/")[3],
    "category": "General",
    "versions": versions,
}], ensure_ascii=False, indent=2), encoding="utf-8")
