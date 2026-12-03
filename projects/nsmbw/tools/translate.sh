#!/usr/bin/env bash
# The translator steps shared by every build: build the translator, then translate-recursive /
# emit-base-manifest / generate-data-init / emit-build-shards into generated/. Both the Linux build
# (build-linux.sh) and the Switch build in the container (docker/build-in-container.sh) run this;
# the Switch needs nothing else from the Linux build. See projects/nsmbw/BUILDING.md.
set -euo pipefail

usage() {
    cat <<'EOF'
Usage: translate.sh --project YML --logs DIR [--jobs N] [--dotnet PATH]

  --project YML    projects/nsmbw/recomp.yml (the base game) or recomp-newer.yml (Newer)
  --logs DIR       one log per step: translator-build, translate, manifest, data-init, shards
  --jobs N         translator threads (default: CPU count)
  --dotnet PATH    the dotnet 8 SDK (default: dotnet on PATH)

Runs from the repository root, whatever the current folder is. The game must be prepared for the
project first (unpack_game.py + prelink_rels.py, or newer_prelink.py for Newer).
EOF
}

project=""
logs=""
jobs=$(nproc)
dotnet=dotnet
while [[ $# -gt 0 ]]; do
    case "$1" in
        --project) project=$2; shift 2 ;;
        --logs) logs=$2; shift 2 ;;
        --jobs) jobs=$2; shift 2 ;;
        --dotnet) dotnet=$2; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) usage >&2; echo "translate.sh: unknown argument: $1" >&2; exit 1 ;;
    esac
done
[[ -n "$project" && -n "$logs" ]] || { usage >&2; exit 1; }

cd "$(dirname "${BASH_SOURCE[0]}")/../../.."
mkdir -p "$logs"

# Runs a step with its output in $logs/<name>.log; on failure shows the end of it.
logged() {
    local name=$1
    shift
    if ! "$@" > "$logs/$name.log" 2>&1; then
        tail -25 "$logs/$name.log" >&2
        echo "translate.sh: error: $name failed; full log: $logs/$name.log" >&2
        exit 1
    fi
}

logged translator-build "$dotnet" build translator/Translator.sln -c Release -v quiet -nologo
translator=("$dotnet" translator/src/Translator.Cli/bin/Release/net8.0/Translator.Cli.dll)

logged translate "${translator[@]}" translate-recursive 0x80004050 --project "$project" \
    --outdir generated/functions --output-metadata generated/base_translation_output.json \
    --production-source-bundle generated/base_translation_sources.bin \
    --no-function-files --prune-stale --threads "$jobs"
grep -E "Recursively translated|skipped|warning" "$logs/translate.log" || true
logged manifest "${translator[@]}" emit-base-manifest --project "$project" --out build/base \
    --functions-dir generated/functions --translation-output-metadata generated/base_translation_output.json \
    --region E
logged data-init "${translator[@]}" generate-data-init --project "$project"
logged shards "${translator[@]}" emit-build-shards --project "$project" \
    --base-metadata generated/base_translation_output.json --base-functions-dir generated/functions \
    --native-source-dir runtime/src --out generated/build_shards
