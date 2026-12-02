#!/usr/bin/env bash
# Runs inside the image from docker/Dockerfile; started by ../build.sh, which mounts:
#   /nsmbw/repo (this repository), /game (the extracted disc, read-only), /out (the output folder),
#   /nsmbw/work and /nsmbw/switch-deps (volumes).
# Calls the repository's own scripts in order and lays out /out/switch/nsmbw/ (data, nsmbw.nro) and,
# for Newer, /out/switch/newer/newer.nro.
# Environment:
#   JOBS            parallel jobs (default: from the free memory)
#   GAME_ARG        the game path inside the container
#   DEPS_ARG        prebuilt Dawn + libuam archive (path or URL), empty: build them
#   VARIANT         what to build: nsmbw, newer or all
#   NEWER_ARG       Newer's release zip (or that zip unpacked) inside the container; newer and all
#   ICON_NSMBW      256x256 JPEG inside the container for nsmbw.nro (empty: libnx's default icon)
#   ICON_NEWER      the same for newer.nro
#   PROGRESS_JSON   1: also print one JSON object per line to stdout for frontends (see progress())
#   HOST_OUT        the output folder as the host sees it, for the paths in the JSON result line
set -euo pipefail

repo=${REPO_DIR:-/nsmbw/repo}
work=/nsmbw/work
deps=/nsmbw/switch-deps
variant=${VARIANT:-nsmbw}
progress_json=${PROGRESS_JSON:-0}
host_out=${HOST_OUT:-/out}
newer_zip=${NEWER_ARG:-}

fail() {
    echo "build.sh: error: $*" >&2
    exit 1
}

case "$variant" in
    nsmbw) variants=(nsmbw) ;;
    newer) variants=(newer) ;;
    all) variants=(nsmbw newer) ;;
    *) fail "unknown variant: $variant (available: nsmbw, newer, all)" ;;
esac
if [[ " ${variants[*]} " == *" newer "* ]]; then
    [[ -n "$newer_zip" && -e "$newer_zip" ]] || fail "the variant newer needs Newer's zip (--newer)"
fi
# Per variant: its translator project, its game folder on the SD, its icon, where its .nro lands.
project_of() { [[ $1 == newer ]] && echo projects/nsmbw/recomp-newer.yml || echo projects/nsmbw/recomp.yml; }
game_id_of() { [[ $1 == newer ]] && echo SMNE03 || echo SMNE01; }
icon_of() { [[ $1 == newer ]] && echo "${ICON_NEWER:-}" || echo "${ICON_NSMBW:-}"; }
if [[ -n "${JOBS:-}" ]]; then
    jobs=$JOBS
else
    # About 1 GiB per job: a translated shard needs that while compiling (build-switch.sh runs at
    # most four of them at once), Dawn files less; 3 GiB stay free for linking and the system.
    mem_gib=$(awk '/MemAvailable/ {print int($2 / 1048576)}' /proc/meminfo)
    jobs=$(( mem_gib - 3 < $(nproc) ? mem_gib - 3 : $(nproc) ))
    (( jobs >= 1 )) || jobs=1
    echo "Jobs: $jobs ($mem_gib GiB free, $(nproc) CPUs; override with --jobs N)"
fi
game=${GAME_ARG:-/game}
times=/out/build-times.txt

# Like /etc/profile.d/devkitpro.sh of a devkitPro install (devkita64.sh would also set CC/CXX to devkitA64,
# which breaks host tools in the dependency builds).
export DEVKITA64=$DEVKITPRO/devkitA64
export PATH=$DEVKITPRO/tools/bin:$DEVKITA64/bin:$PATH
mkdir -p "$HOME" "$work/game" "$work/game-newer"
cd "$repo"

# Machine-readable progress (PROGRESS_JSON=1), one JSON object per line on stdout between the
# human-readable lines, which stay as they are. A frontend reads the lines that start with '{':
#   {"event":"step","step":"translate","index":3,"total":6,"status":"start|done|error","elapsed_s":N}
#     elapsed_s: seconds of this step (0 at start); status error is followed by the result line.
#     The steps: check game, unpack game, newer game (Newer only), switch deps, then translate <v>
#     and switch build <v> for each variant v (nsmbw, newer), copy to output.
#   {"event":"result","status":"ok","variant":"all","sd_dir":"...","nro":[{"variant":"nsmbw",
#     "path":"...","size_bytes":N,"sha256":"..."},{"variant":"newer",...}],"elapsed_s":N}
#   {"event":"result","status":"error","variant":"nsmbw","exit_code":N,"elapsed_s":N}
# Paths are the host's (HOST_OUT). With docker run -t, lines end in \r\n.
steps=("check game" "unpack game")
[[ " ${variants[*]} " == *" newer "* ]] && steps+=("newer game")
steps+=("switch deps")
for v in "${variants[@]}"; do steps+=("translate $v" "switch build $v"); done
steps+=("copy to output")
json_str() { # a JSON string literal
    local s=$1
    s=${s//\\/\\\\}
    s=${s//\"/\\\"}
    s=${s//$'\t'/\\t}
    s=${s//$'\r'/\\r}
    s=${s//$'\n'/\\n}
    printf '"%s"' "$s"
}
progress() { # status [elapsed]: a step line for the current step
    (( progress_json )) || return 0
    local i index=0
    for i in "${!steps[@]}"; do
        [[ "${steps[$i]}" == "$step_name" ]] && index=$((i + 1))
    done
    printf '{"event":"step","step":%s,"index":%d,"total":%d,"status":"%s","elapsed_s":%d}\n' \
        "$(json_str "$step_name")" "$index" "${#steps[@]}" "$1" "${2:-0}"
}

t0=$EPOCHSECONDS
t_step=$t0
step_name=""
: > "$times"
step() {
    local now
    now=$EPOCHSECONDS
    if [[ -n "$step_name" ]]; then
        printf '%-26s %5d s\n' "$step_name" $((now - t_step)) >> "$times"
        progress done $((now - t_step))
    fi
    step_name=$1
    t_step=$now
    [[ -n "$step_name" ]] || return 0
    printf '\n==== [%s] %s\n' "$(date +%H:%M:%S)" "$1"
    progress start
}
on_exit() {
    local code=$?
    (( code != 0 && progress_json )) || return 0
    [[ -z "$step_name" ]] || progress error $(( $EPOCHSECONDS - t_step ))
    printf '{"event":"result","status":"error","variant":%s,"exit_code":%d,"elapsed_s":%d}\n' \
        "$(json_str "$variant")" "$code" $(( $EPOCHSECONDS - t0 ))
}
trap on_exit EXIT

step "check game"
for icon in "${ICON_NSMBW:-}" "${ICON_NEWER:-}"; do
    [[ -n "$icon" ]] || continue
    # The homebrew menu and forwarders show a 256x256 baseline or progressive JPEG.
    python3 - "$icon" <<'EOF'
import sys
data = open(sys.argv[1], "rb").read()
def bad(why):
    sys.exit(f"build.sh: error: the icon {why}; it needs to be a 256x256 JPEG")
if data[:3] != b"\xff\xd8\xff":
    bad("is not a JPEG file")
i = 2
while i + 9 < len(data):
    if data[i] != 0xFF:
        bad("is a damaged JPEG file")
    marker = data[i + 1]
    if marker in (0xC0, 0xC1, 0xC2):
        height, width = int.from_bytes(data[i + 5:i + 7], "big"), int.from_bytes(data[i + 7:i + 9], "big")
        if (width, height) != (256, 256):
            bad(f"is {width}x{height}")
        print(f"Icon: {width}x{height} JPEG")
        break
    i += 2 + int.from_bytes(data[i + 2:i + 4], "big")
else:
    bad("has no image size (no baseline or progressive frame)")
EOF
done
# The disc header names the game and its revision; unpack_game.py then checks main.dol byte for byte.
if [[ -d "$game" ]]; then
    python3 - "$game" <<'EOF'
import sys
from pathlib import Path
path = Path(sys.argv[1])
for root in (path, path / "DATA"):
    boot = root / "sys" / "boot.bin"
    if boot.is_file() and (root / "files").is_dir():
        break
else:
    sys.exit("build.sh: error: the game folder needs files/ and sys/ (Dolphin: Extract Entire Disc)")
header = boot.read_bytes()[:8]
game_id, revision = header[:6].decode("ascii", "replace"), header[7]
print(f"Game: {game_id} revision {revision}")
if (game_id, revision) != ("SMNE01", 1):
    sys.exit(f"build.sh: error: this is {game_id} revision {revision}; the port needs "
             "New Super Mario Bros. Wii SMNE01 (USA) revision 1")
EOF
else
    echo "Game: disc image $(basename "$game") (unpack_game.py checks it)"
fi

step "unpack game"
if [[ -f "$game" ]]; then
    # Extract straight into the SD folder: switch/nsmbw/game/ is where the port reads the game, and a
    # later run reuses it instead of extracting again.
    mkdir -p /out/switch/nsmbw
    python3 projects/nsmbw/tools/unpack_game.py "$game" --extract-to /out/switch/nsmbw/game
else
    python3 projects/nsmbw/tools/unpack_game.py "$game"
fi
python3 projects/nsmbw/tools/prelink_rels.py

if [[ " ${variants[*]} " == *" newer "* ]]; then
    step "newer game"
    # Newer from its release zip and the clean game: switch/nsmbw/game-newer/ on the SD card (what
    # newer.nro reads), then the prelinked main.dol and REL in work/game-newer for the translator.
    if [[ -f "$game" ]]; then
        clean=/out/switch/nsmbw/game
    else
        clean=$(python3 -c "import sys; sys.path.insert(0, 'projects/nsmbw/tools'); from unpack_game import find_root; from pathlib import Path; print(find_root(Path(sys.argv[1])))" "$game")
    fi
    mkdir -p /out/switch/nsmbw
    python3 projects/nsmbw/tools/newer_from_riivolution.py "$newer_zip" "$clean" /out/switch/nsmbw/game-newer
    python3 projects/nsmbw/tools/newer_prelink.py /out/switch/nsmbw/game-newer "$repo/../game" "$repo/../game-newer"
fi

step "switch deps"
deps_archive=${DEPS_ARG:-}
case "$deps_archive" in
    http://*|https://*)
        # Download here, so that a failed download falls back to building them.
        cached=$work/deps-archive/$(basename "${deps_archive%%[?#]*}")
        mkdir -p "$(dirname "$cached")"
        if [[ -f "$cached" ]]; then
            echo "Dawn and libuam: $(basename "$cached") already downloaded"
            deps_archive=$cached
        elif curl -fsSL --retry 3 -o "$cached.part" "$deps_archive"; then
            mv "$cached.part" "$cached"
            echo "Dawn and libuam: downloaded $deps_archive"
            deps_archive=$cached
        else
            rm -f "$cached.part"
            echo "Couldn't download $deps_archive: building Dawn and libuam here instead"
            deps_archive=""
        fi
        ;;
esac
if [[ -n "$deps_archive" ]]; then
    echo "Dawn and libuam: prebuilt archive $(basename "$deps_archive")"
    switch_deps=(--deps "$deps_archive")
else
    # The volume's name carries a hash of build-switch-deps.sh and its patches, so a finished volume
    # matches this checkout's recipe.
    if [[ -f "$deps/.build-docker-done" ]]; then
        echo "Dawn and libuam already built in this volume"
    else
        JOBS=$jobs projects/nsmbw/tools/build-switch-deps.sh "$deps"
        touch "$deps/.build-docker-done"
    fi
    switch_deps=(--dawn-src "$deps/dawn" --dawn-build "$deps/dawn-build-switch"
        --uam "$deps/uam/build-switch/libuam.a")
fi

logs=$work/logs
mkdir -p "$logs"
# The translator steps of build-linux.sh, without its Linux build (the Switch needs only generated/).
logged() { # name command...: output to $logs/name.log, its end on failure
    local name=$1
    shift
    if ! "$@" > "$logs/$name.log" 2>&1; then
        tail -25 "$logs/$name.log" >&2
        fail "$name failed; full log in the volume: $logs/$name.log"
    fi
}
logged translator-build dotnet build translator/Translator.sln -c Release -v quiet -nologo
translator=(dotnet translator/src/Translator.Cli/bin/Release/net8.0/Translator.Cli.dll)
stage=$work/stage
rm -rf "$stage"
for v in "${variants[@]}"; do
    step "translate $v"
    project=$(project_of "$v")
    # The generated sources are one set: each variant translates again (its build tree keeps
    # what did not change).
    logged translate "${translator[@]}" translate-recursive 0x80004050 --project "$project" \
        --outdir generated/functions --output-metadata generated/base_translation_output.json \
        --production-source-bundle generated/base_translation_sources.bin \
        --no-function-files --prune-stale --threads "$(nproc)"
    grep -E "Recursively translated|skipped" "$logs/translate.log" || true
    logged manifest "${translator[@]}" emit-base-manifest --project "$project" --out build/base \
        --functions-dir generated/functions --translation-output-metadata generated/base_translation_output.json \
        --region E
    logged data-init "${translator[@]}" generate-data-init --project "$project"
    logged shards "${translator[@]}" emit-build-shards --project "$project" \
        --base-metadata generated/base_translation_output.json --base-functions-dir generated/functions \
        --native-source-dir runtime/src --out generated/build_shards


    step "switch build $v"
    build=$work/build-switch-$v
    icon=$(icon_of "$v")
    if [[ -d $work/build-switch ]]; then
        # Build trees are per variant now (build-switch-<variant>); the old one is not used any more.
        echo "Deleting the old build tree build-switch in the work volume (now $(basename "$build"))"
        rm -rf "$work/build-switch"
    fi
    # Always pass the icon, also empty: the CMake cache would otherwise keep the one of an earlier run.
    # A copy named after its content makes a changed picture a changed path, which re-links the .nro.
    icon_arg=-DMKW_SWITCH_NRO_ICON=
    if [[ -n "$icon" ]]; then
        icon_copy=$work/icons/$v-$(sha256sum "$icon" | cut -c1-12).jpg
        mkdir -p "$work/icons"
        cp -f "$icon" "$icon_copy"
        icon_arg=-DMKW_SWITCH_NRO_ICON=$icon_copy
        echo "Icon: $(basename "$icon")"
    fi
    projects/nsmbw/tools/build-switch.sh "${switch_deps[@]}" --build "$build" --jobs "$jobs" --stage "$stage" \
        --game-id "$(game_id_of "$v")" --cmake-arg "$icon_arg"

done

step "copy to output"
# Replace only the programs and their data files: a game/ folder the user put there stays.
sd=/out/switch/nsmbw
mkdir -p "$sd"
rm -rf "$sd/wii_bootstrap"
cp -rf "$stage/switch/." /out/switch/
step ""
printf '%-26s %5d s\n' "total" $(( $EPOCHSECONDS - t0 )) >> "$times"

echo
cat "$times"
echo
nro_json=""
for v in "${variants[@]}"; do
    nro=/out/switch/$v/$v.nro
    echo "Done: switch/$v/$v.nro ($(du -m "$nro" | cut -f1) MiB, SHA-256 $(sha256sum "$nro" | cut -c1-16)...)"
    [[ -z "$nro_json" ]] || nro_json+=","
    nro_json+=$(printf '{"variant":%s,"path":%s,"size_bytes":%d,"sha256":"%s"}' "$(json_str "$v")" \
        "$(json_str "${host_out%/}/switch/$v/$v.nro")" "$(stat -c %s "$nro")" "$(sha256sum "$nro" | cut -d' ' -f1)")
done
folders="switch/nsmbw/"
[[ " ${variants[*]} " == *" newer "* ]] && folders="switch/nsmbw/ and switch/newer/"
if [[ -d "$sd/game/files" && -d "$sd/game/sys" ]]; then
    echo "Copy $folders to the root of your SD card; the game is already in it (switch/nsmbw/game/)."
else
    echo "Copy $folders to the root of your SD card and your extracted disc into"
    echo "switch/nsmbw/game/ (so that switch/nsmbw/game/files/ and switch/nsmbw/game/sys/ exist)."
fi
if (( progress_json )); then
    printf '{"event":"result","status":"ok","variant":%s,"sd_dir":%s,"nro":[%s],"elapsed_s":%d}\n' \
        "$(json_str "$variant")" "$(json_str "${host_out%/}/switch/nsmbw")" "$nro_json" $(( $EPOCHSECONDS - t0 ))
fi
