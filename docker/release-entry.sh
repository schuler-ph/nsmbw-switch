#!/usr/bin/env bash
# Entry point of the release image (docker/Dockerfile.release), which the build GUI runs. The sources
# of the release are baked in at /nsmbw/src; they are copied once per version into the work volume, so
# generated sources and the build tree stay there between runs and only what changed is rebuilt.
# Mounts and environment as for build-in-container.sh (/out, /nsmbw/work, GAME_ARG, VARIANT, ...);
# the prebuilt Dawn and libuam come from the image unless DEPS_ARG names others.
set -euo pipefail

src=/nsmbw/src
repo=/nsmbw/work/repo
version=$(cat "$src/.release-version")
if [[ ! -f "$repo/.release-version" || "$(cat "$repo/.release-version")" != "$version" ]]; then
    echo "Sources of $version into the work volume"
    rm -rf "$repo"
    mkdir -p "$repo"
    cp -a "$src/." "$repo/"
fi
export REPO_DIR=$repo
export DEPS_ARG=${DEPS_ARG:-/nsmbw/deps/nsmbw-switch-deps.tar.xz}
exec bash "$repo/docker/build-in-container.sh"
