#!/usr/bin/env python3
"""Newer Super Mario Bros. Wii v1.30 from its Riivolution release, without Riivolution or Dolphin.

Usage: newer_from_riivolution.py NEWER_ZIP_OR_DIR CLEAN_GAME OUT

NEWER_ZIP_OR_DIR  the Newer team's release (Newer_W_1.30.zip from newerteam.com/wii), or that zip
                  unpacked: riivolution/NewerSMBW.xml and NewerSMBW/
CLEAN_GAME        the player's extracted New Super Mario Bros. Wii for the USA, revision 1 (SMNE01),
                  with files/ and sys/ (unpack_game.py --extract-to makes it from a disc image)
OUT               where the Newer game is written: files/ and sys/ as Dolphin's "Extract Entire Disc"
                  makes them from a Newer SMNE03 disc, ready for newer_prelink.py

Applies riivolution/NewerSMBW.xml the way Riivolution does on a Wii, but to the files instead of
the running game:
- <folder external=... disc=... create=...>: files of the release replace the disc's files of the
  same path (recursively); with create="true" new files are added. Without disc=, a file replaces
  every disc file of the same name.
- <memory offset=... value=... original=...>: written into sys/main.dol where `original` matches
  (the XML lists one line per region; only the USA ones match an SMNE01 main.dol).
- <memory offset="0x80001800" valuefile="Loader.bin"> and the boot phase that jumps to it: on a
  Newer disc the loader sits in main.dol's .data at 0x803482C0 instead (newer_prelink.py LOADER).
  It is copied there with the addresses of its own tables and strings moved along
  (relocate_loader), and the phase slot points to it.
- sys/boot.bin gets the ID SMNE03, which the Newer build (NSMBW_GAME_ID=SMNE03) accepts.

Nothing of the release or the game is ever part of the repository.
"""
import hashlib
import shutil
import struct
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

LOADER_RIIVOLUTION = 0x80001800
LOADER_DISC = 0x803482C0  # newer_prelink.py LOADER[0]
PHASE_SLOT = 0x80328130  # newer_prelink.py PHASE_SLOT (USA)
REGION = "E"  # {$__region} for the USA disc
VERSION_FILE = ("NewerRes", "DLCodeUS_1.bin", 463252)  # runtime/src/product/base_product.cpp
CLEAN_MAIN_DOL_SHA256 = {  # projects/nsmbw/variants/variants.toml [E1]
    "6d755ec24c395fee600a856a85785e0e99c0b7ecb680d573a6cdd1aa6f7beee7",
    "166eb6b7cca21418e316a6cfbf1bfbf0a213eb8f6396d42126a1482bb764a955",
}


def fail(msg: str) -> None:
    sys.exit(f"newer_from_riivolution.py: {msg}")


class Dol:
    def __init__(self, data: bytes):
        self.data = bytearray(data)
        offs = struct.unpack(">18I", data[0x00:0x48])
        addrs = struct.unpack(">18I", data[0x48:0x90])
        sizes = struct.unpack(">18I", data[0x90:0xD8])
        self.sections = [(offs[i], addrs[i], sizes[i]) for i in range(18) if sizes[i]]

    def offset(self, addr: int, length: int) -> int:
        for off, a, size in self.sections:
            if a <= addr and addr + length <= a + size:
                return off + addr - a
        fail(f"0x{addr:08X}..+0x{length:X} is not inside one section of main.dol")


def release_root(src: Path, tmp: Path) -> Path:
    if src.is_file():
        with zipfile.ZipFile(src) as z:
            z.extractall(tmp)
        src = tmp
    for xml in src.rglob("NewerSMBW.xml"):
        if xml.parent.name.lower() == "riivolution":
            return xml.parent.parent
    fail(f"{src}: no riivolution/NewerSMBW.xml - is this Newer Super Mario Bros. Wii's release?")


def disc_files(files: Path) -> dict:
    by_name = {}
    for p in files.rglob("*"):
        if p.is_file():
            by_name.setdefault(p.name.lower(), []).append(p)
    return by_name


def resolve_ci(base: Path, rel: str) -> Path:
    """`rel` under base, matching existing names case-insensitively (as the disc's FST and
    Riivolution do); parts that don't exist keep the given spelling."""
    cur = base
    for part in [p for p in rel.split("/") if p]:
        match = None
        if cur.is_dir():
            match = next((c for c in cur.iterdir() if c.name.lower() == part.lower()), None)
        cur = match if match is not None else cur / part
    return cur


def apply_folder(el, ext_root: Path, files: Path, stats: dict) -> None:
    external = el.get("external").replace("{$__region}", REGION)
    src = resolve_ci(ext_root, external)
    if not src.is_dir():
        fail(f"the release has no folder {external}")
    create = el.get("create", "false").lower() == "true"
    recursive = el.get("recursive", "true").lower() == "true"
    items = [i for i in (src.rglob("*") if recursive else src.iterdir()) if i.is_file()]
    disc = el.get("disc")
    if disc is None:
        by_name = disc_files(files)
        for f in items:
            for target in by_name.get(f.name.lower(), []):
                shutil.copyfile(f, target)
                stats["replaced"] += 1
        return
    for f in items:
        target = resolve_ci(files, disc.strip("/") + "/" + f.relative_to(src).as_posix())
        if target.is_file():
            stats["replaced"] += 1
        elif create:
            target.parent.mkdir(parents=True, exist_ok=True)
            stats["added"] += 1
        else:
            continue
        shutil.copyfile(f, target)


def relocate_loader(loader: bytes, stats: dict) -> bytes:
    """Loader.bin is linked for 0x80001800: its branches are relative, but it builds the addresses
    of its own tables and strings as `lis rX,0x8000` + `ori rY,rX,lo`. Those pairs that point into
    the loader itself are moved to LOADER_DISC; everything else (game addresses, OS globals such as
    0x80000003, the bit mask at +0x8B0) stays as it is."""
    words = list(struct.unpack(f">{len(loader) // 4}I", loader[: len(loader) // 4 * 4]))
    end = LOADER_RIIVOLUTION + len(loader)
    moved = 0
    for i, w in enumerate(words):
        if w >> 26 != 15 or (w >> 16) & 31 != 0:  # lis rD,imm (addis rD,0,imm)
            continue
        rd, hi = (w >> 21) & 31, w & 0xFFFF
        for j in range(i + 1, min(i + 8, len(words))):
            u = words[j]
            if u >> 26 == 24 and (u >> 21) & 31 == rd:  # ori rA,rD,lo
                target = (hi << 16) | (u & 0xFFFF)
                if LOADER_RIIVOLUTION <= target < end:
                    new = target - LOADER_RIIVOLUTION + LOADER_DISC
                    words[i] = (w & 0xFFFF0000) | (new >> 16)
                    words[j] = (u & 0xFFFF0000) | (new & 0xFFFF)
                    moved += 1
                break
            if (u >> 21) & 31 == rd and u >> 26 not in (24,):  # rD overwritten before use
                break
    if not moved:
        fail("Loader.bin builds no addresses of its own: not the loader this script knows")
    stats["relocated"] = moved
    return struct.pack(f">{len(words)}I", *words) + loader[len(words) * 4:]


def apply_memory(el, ext_root: Path, dol: Dol, stats: dict) -> None:
    addr = int(el.get("offset"), 16)
    if el.get("valuefile"):
        if addr != LOADER_RIIVOLUTION:
            fail(f"unexpected valuefile patch at 0x{addr:08X}")
        loader = relocate_loader(resolve_ci(ext_root, el.get("valuefile")).read_bytes(), stats)
        off = dol.offset(LOADER_DISC, len(loader))
        dol.data[off:off + len(loader)] = loader
        stats["loader"] = len(loader)
        return
    value = bytes.fromhex(el.get("value"))
    original = el.get("original")
    off = dol.offset(addr, len(value))
    if original is not None and dol.data[off:off + len(value)] != bytes.fromhex(original):
        return  # another region's line
    if addr == PHASE_SLOT and int(el.get("value"), 16) == LOADER_RIIVOLUTION:
        value = struct.pack(">I", LOADER_DISC)
    dol.data[off:off + len(value)] = value
    stats["memory"] += 1


def main() -> None:
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    src, clean, out = (Path(a) for a in sys.argv[1:])
    if not (clean / "sys" / "main.dol").is_file() or not (clean / "files").is_dir():
        fail(f"{clean}: not an extracted game (files/ and sys/)")
    boot = (clean / "sys" / "boot.bin").read_bytes()
    if boot[:6] != b"SMNE01" or boot[7] != 1:
        fail(f"{clean}: Newer v1.30 needs New Super Mario Bros. Wii for the USA, revision 1 (SMNE01)")
    if hashlib.sha256((clean / "sys" / "main.dol").read_bytes()).hexdigest() not in CLEAN_MAIN_DOL_SHA256:
        fail(f"{clean}: sys/main.dol is not the clean USA revision 1 one")

    with tempfile.TemporaryDirectory() as tmp:
        root = release_root(src, Path(tmp))
        xml = ET.parse(root / "riivolution" / "NewerSMBW.xml").getroot()
        ext_root = resolve_ci(root, xml.get("root", "/").strip("/"))
        vfile = resolve_ci(ext_root, "/".join(VERSION_FILE[:2]))
        if not vfile.is_file() or vfile.stat().st_size != VERSION_FILE[2]:
            fail("this is not Newer Super Mario Bros. Wii v1.30 (NewerRes/DLCodeUS_1.bin)")

        partial = out.with_name(out.name + ".partial")
        if partial.exists():
            shutil.rmtree(partial)
        partial.mkdir(parents=True)
        for part in ("files", "sys"):
            shutil.copytree(clean / part, partial / part)
        files = partial / "files"
        dol = Dol((partial / "sys" / "main.dol").read_bytes())
        stats = {"replaced": 0, "added": 0, "memory": 0, "loader": 0, "relocated": 0}
        patch = next((p for p in xml.findall("patch") if p.get("id") == "newercore"), None)
        if patch is None:
            fail("the XML has no patch newercore")
        for el in patch:
            if el.tag == "folder":
                apply_folder(el, ext_root, files, stats)
            elif el.tag == "memory":
                apply_memory(el, ext_root, dol, stats)
            elif isinstance(el.tag, str):
                fail(f"unsupported Riivolution element <{el.tag}>")
        if not stats["loader"]:
            fail("the XML has no loader (valuefile) patch")
        (partial / "sys" / "main.dol").write_bytes(dol.data)
        boot2 = bytearray((partial / "sys" / "boot.bin").read_bytes())
        boot2[0:6] = b"SMNE03"
        (partial / "sys" / "boot.bin").write_bytes(boot2)
        if out.exists():
            shutil.rmtree(out)
        partial.rename(out)
    print(f"Newer v1.30 -> {out}: {stats['replaced']} files replaced, {stats['added']} added, "
          f"{stats['memory']} main.dol patches, loader {stats['loader']} B at 0x{LOADER_DISC:08X} "
          f"({stats['relocated']} addresses moved)")


if __name__ == "__main__":
    main()
