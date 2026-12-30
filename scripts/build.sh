#!/usr/bin/env bash
# Compile un ZIP par génération de Jellyfin. Arguments supplémentaires transmis à dotnet.
set -euo pipefail
mkdir -p dist
build() {
  local version=$1 jellyfin=$2 framework=$3; shift 3
  rm -rf src/bin src/obj "out/$version"
  dotnet publish src -c Release -o "out/$version" -p:Version="$version" -p:JellyfinVersion="$jellyfin" -p:JellyfinFramework="$framework" --nologo "$@"
  python3 -m zipfile -c "dist/episode-naming_$version.zip" "out/$version/Jellyfin.Plugin.EpisodeNaming.dll"
}
build 1.0.10.0 10.10.0 net8.0 "$@"
build 1.0.11.0 10.11.0 net9.0 "$@"
build 1.0.12.0 12.0.0 net10.0 "$@"
