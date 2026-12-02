#!/usr/bin/env bash
# Builds the release image for the build GUI from a commit of this repository (ADR-013).
#
# Usage: docker/make-release-image.sh [--commit REV] [--tag NAME] [--deps FILE|URL]
#   --commit REV  the sources to bake in (default: HEAD; uncommitted changes are never included)
#   --tag NAME    image name (default: nsmbw-switch-build-release:<version>, version from git describe)
#   --deps F|U    prebuilt Dawn + libuam (default: the release switch-deps-1), checked against the
#                 SHA-256 pinned in projects/nsmbw/tools/build-switch.sh
# Publishing the image (docker push) is a separate step and needs a release decision.
set -euo pipefail

repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
commit=HEAD
tag=""
deps=https://github.com/schuler-ph/nsmbw-switch/releases/download/switch-deps-1/nsmbw-switch-deps.tar.xz
while [[ $# -gt 0 ]]; do
    case "$1" in
        --commit) commit=$2; shift 2 ;;
        --tag) tag=$2; shift 2 ;;
        --deps) deps=$2; shift 2 ;;
        *) sed -n '2,10p' "$0"; exit 1 ;;
    esac
done
cd "$repo"
rev=$(git rev-parse --verify "$commit^{commit}")
version=$(git describe --tags --always "$rev")
tag=${tag:-nsmbw-switch-build-release:$version}

ctx=$(mktemp -d)
trap 'rm -rf "$ctx"' EXIT
mkdir -p "$ctx/src" "$ctx/deps"
git archive "$rev" | tar -x -C "$ctx/src"
echo "$version ($rev)" > "$ctx/src/.release-version"
case "$deps" in
    http://*|https://*) curl -fsSL --retry 3 -o "$ctx/deps/nsmbw-switch-deps.tar.xz" "$deps" ;;
    *) cp "$deps" "$ctx/deps/nsmbw-switch-deps.tar.xz" ;;
esac
want=$(grep -oE "^pinned_deps_sha256=[0-9a-f]{64}" projects/nsmbw/tools/build-switch.sh | cut -d= -f2)
if [[ -n "$want" ]]; then
    echo "$want  $ctx/deps/nsmbw-switch-deps.tar.xz" | sha256sum -c - >/dev/null \
        || { echo "make-release-image.sh: the deps archive does not match the pinned SHA-256" >&2; exit 1; }
fi
cp docker/Dockerfile.release docker/release-entry.sh "$ctx/"

docker build -q -t nsmbw-switch-build docker >/dev/null
docker build -t "$tag" -f "$ctx/Dockerfile.release" "$ctx"
echo "Image: $tag (sources $version)"
