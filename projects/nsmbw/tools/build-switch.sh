#!/usr/bin/env bash
# Build New Super Mario Bros. Wii as a Nintendo Switch homebrew program (.nro) with devkitPro's
# devkitA64 toolchain: CMake + Ninja with Switch.cmake, then elf2nro. The translated code in
# generated/ is the same as for the Linux build (run build-linux.sh, or its translator steps, first).
#
# Needs: devkitPro (devkitA64, libnx, deko3d, switch-mesa, switch-tools) and a Dawn + uam built for
# Switch with aurora-main/cmake/patches/dawn-nintendo-switch-platform.patch (see --dawn-src / --uam),
# from build-switch-deps.sh or as its prebuilt archive (--deps).
# The game data is never part of the package: copy your own extracted disc to sdmc:/switch/nsmbw/game/
# (game-newer/ for Newer: --game-id SMNE03 after translating projects/nsmbw/recomp-newer.yml).
set -euo pipefail

usage() {
    cat <<'EOF'
Usage: build-switch.sh --dawn-src DIR --dawn-build DIR --uam LIB [--build DIR] [--jobs N] [--stage DIR]
                       [--game-id ID] [--cmake-arg ARG]...
       build-switch.sh --deps ARCHIVE|URL [--deps-sha256 HEX] [--build DIR] ...

  --deps ARCHIVE|URL  prebuilt Dawn + uam from build-switch-deps.sh --pack, a file or an http(s) URL,
                    instead of the three options below. It must match the SHA-256 pinned in this
                    script (or --deps-sha256); it is unpacked into BUILD/prebuilt-deps/ and each file
                    checked against the archive's SHA256SUMS.
  --deps-sha256 HEX accept an archive with this SHA-256 instead of the pinned one
  --dawn-src DIR    patched Dawn source tree (AURORA_SWITCH_DAWN_SOURCE_DIR)
  --dawn-build DIR  its devkitA64 build tree with src/dawn/native/libwebgpu_dawn.a
  --uam LIB         uam static library for Switch (libuam.a / libuamcore.a)
  --build DIR       CMake build directory (default ../build-wb-switch, outside the Git tree: git apply
                    and FetchContent patches misbehave inside another work tree)
  --jobs N          parallel jobs
  --translated-jobs N  how many translated shards compile at once (default: from the free memory,
                    about 1.4 GiB each with GCC, at most --jobs; at least 1)
  --game-id ID      SMNE01 (default, nsmbw.nro) or SMNE03 (Newer v1.30, newer.nro); must match the
                    translation in generated/ (recomp.yml or recomp-newer.yml). Use a --build
                    folder per game ID, or a switch recompiles nearly everything.
  --stage DIR       also lay out an SD-card folder there: DIR/switch/nsmbw/{nsmbw.nro,dsp_coef.bin,...}
                    (newer.nro goes to DIR/switch/newer/, its data stays in DIR/switch/nsmbw/)
                    (adds to what is there, so both programs can be staged into one folder)
  --cmake-arg ARG   extra configure argument, repeatable (e.g. --cmake-arg -DMKW_SWITCH_PIE_OBJECTS=ON)
EOF
}

repo=$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)
build=$repo/../build-wb-switch
jobs=4
translated_jobs=""
dawn_src=""
dawn_build=""
uam=""
stage=""
deps=""
deps_sha256=""
cmake_args=()
game_id=SMNE01
# SHA-256 of the archive build-switch-deps.sh --pack makes from its pins with the toolchain of
# devkitpro/devkita64:20260219 (reproducible: the same pins give the same bytes).
pinned_deps_sha256=483308448983b70a6277d86e042c56b54c4f9032f680bbf548a4a938975ef244
while [[ $# -gt 0 ]]; do
    case "$1" in
        --dawn-src) dawn_src=$2; shift 2 ;;
        --dawn-build) dawn_build=$2; shift 2 ;;
        --uam) uam=$2; shift 2 ;;
        --deps) deps=$2; shift 2 ;;
        --deps-sha256) deps_sha256=$2; shift 2 ;;
        --build) build=$2; shift 2 ;;
        --jobs) jobs=$2; shift 2 ;;
        --translated-jobs) translated_jobs=$2; shift 2 ;;
        --stage) stage=$2; shift 2 ;;
        --cmake-arg) cmake_args+=("$2"); shift 2 ;;
        --game-id) game_id=$2; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) usage; echo "build-switch.sh: unknown argument: $1" >&2; exit 1 ;;
    esac
done

fail() {
    echo "build-switch.sh: error: $*" >&2
    exit 1
}
case "$game_id" in
    SMNE01) nro_name=nsmbw; game_folder=game ;;
    SMNE03) nro_name=newer; game_folder=game-newer ;;
    *) fail "--game-id must be SMNE01 or SMNE03, not $game_id" ;;
esac

[[ -n "${DEVKITPRO:-}" ]] || fail "DEVKITPRO is not set (source /etc/profile.d/devkitpro.sh)"
if [[ -n "$deps" ]]; then
    [[ -z "$dawn_src$dawn_build$uam" ]] || fail "--deps replaces --dawn-src, --dawn-build and --uam"
    expect=${deps_sha256:-$pinned_deps_sha256}
    [[ "$expect" =~ ^[0-9a-f]{64}$ ]] || fail "no SHA-256 to check $deps against: pass --deps-sha256"
    prebuilt=$build/prebuilt-deps
    mkdir -p "$prebuilt"
    case "$deps" in
        http://*|https://*)
            file=$prebuilt/$(basename "${deps%%[?#]*}")
            if ! [[ -f "$file" && "$(sha256sum "$file" | cut -d' ' -f1)" == "$expect" ]]; then
                command -v curl >/dev/null || fail "curl not found"
                echo "Downloading $deps"
                curl -fL --retry 3 -o "$file.part" "$deps" || fail "download failed: $deps"
                mv "$file.part" "$file"
            fi ;;
        *) file=$deps; [[ -f "$file" ]] || fail "no such file: $file" ;;
    esac
    have=$(sha256sum "$file" | cut -d' ' -f1)
    [[ "$have" == "$expect" ]] ||
        fail "$file has SHA-256 $have, expected $expect (another archive needs --deps-sha256)"
    unpacked=$prebuilt/$have
    if [[ ! -f "$unpacked/.checked" ]]; then
        find "$prebuilt" -mindepth 1 -maxdepth 1 -type d -exec rm -rf {} +
        mkdir -p "$unpacked"
        tar -xJf "$file" -C "$unpacked" --no-same-owner
        (cd "$unpacked/nsmbw-switch-deps" && sha256sum -c --quiet SHA256SUMS) ||
            fail "files in $file do not match its SHA256SUMS"
        touch "$unpacked/.checked"
    fi
    root=$unpacked/nsmbw-switch-deps
    echo "Prebuilt dependencies: $file (SHA-256 $have)"
    sed -n 's/^\(dawn\|libuam\|toolchain_image\)=/  \1: /p' "$root/MANIFEST"
    dawn_src=$root/dawn
    dawn_build=$root/dawn-build-switch
    uam=$root/uam/libuam.a
fi
[[ -n "$dawn_src" && -n "$dawn_build" && -n "$uam" ]] ||
    { usage; fail "--deps, or --dawn-src, --dawn-build and --uam, are required"; }
[[ -f "$repo/generated/build_shards/shards.cmake" ]] ||
    fail "no translated code in generated/: run build-linux.sh (or its translator steps) first"

# Translated shards are the big compiles (about 1.4 GiB each with GCC); everything else is small. Run as
# many at once as the free memory allows, keeping 2 GiB for the rest of the build and the system: a
# fixed 4 left most cores idle (16 cores, 16 GiB: 990 s with 4, 513 s with 12 for newer.nro).
if [[ -z "$translated_jobs" ]]; then
    avail_mib=$(awk '/MemAvailable/ {print int($2 / 1024)}' /proc/meminfo)
    translated_jobs=$(( (avail_mib - 2048) / 1434 ))
    (( translated_jobs > jobs )) && translated_jobs=$jobs
    (( translated_jobs < 1 )) && translated_jobs=1
fi
echo "Translated shards: $translated_jobs at once (of $jobs jobs)"

cmake -S "$repo/runtime" -B "$build" -G Ninja -DCMAKE_BUILD_TYPE=Release \
    -DCMAKE_TOOLCHAIN_FILE="$DEVKITPRO/cmake/Switch.cmake" \
    -DMKW_TRANSLATED_COMPILE_JOBS="$translated_jobs" -DNSMBW_GAME_ID="$game_id" -DMKW_SWITCH_NRO_NAME="$nro_name" \
    -DAURORA_SWITCH_DAWN_SOURCE_DIR="$dawn_src" -DAURORA_SWITCH_DAWN_BUILD_DIR="$dawn_build" \
    -DAURORA_SWITCH_UAM_LIB="$uam" -DSDL_PTHREADS=ON "${cmake_args[@]}"
# SDL_PTHREADS=ON up front: the SDL patch only forces it after SDL has chosen its semaphores, so a
# first configure would get SDL's generic semaphores and only a second one the pthread ones.
cmake --build "$build" --target nsmbw_nro --parallel "$jobs"
echo "Done: $build/$nro_name.nro (symbols: $build/WiiCompiled.elf)"

if [[ -n "$stage" ]]; then
    sd=$stage/switch/nsmbw
    mkdir -p "$sd"
    cp -f "$build/dsp_coef.bin" "$build/initial_pipeline_cache.db" "$sd/"
    # hbmenu lists one program per folder: newer.nro gets switch/newer/ of its own. Its data (game,
    # saves, logs, wii_bootstrap) stays in switch/nsmbw/ with nsmbw.nro's (SwitchPlatform::kDataDirectory).
    nro_dir=$stage/switch/$nro_name
    mkdir -p "$nro_dir"
    cp -f "$build/$nro_name.nro" "$nro_dir/"
    cp -rf "$build/wii_bootstrap" "$sd/"
    echo "SD layout: $sd (add your extracted disc as $sd/$game_folder/)"
fi
