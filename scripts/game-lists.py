#!/usr/bin/env python3
"""Make the game lists Couchbox ships, for "Tidy up my library" (0.6.28).

The launcher knows its games by content, not by file name, so tidy-up can tell which game a file is. It ships three
small lists (gzip of UTF-8 text, one entry per line, sorted):

  nes.txt.gz, snes.txt.gz, n64.txt.gz, gc.txt.gz   CRC32 <tab> size <tab> kind <tab> canonical name
      kind: h = with the 16-byte iNES header (.nes), u = without it (.unh), z = Nintendo 64 big-endian (.z64),
      v = Nintendo 64 byte-swapped (.v64), p = plain (everything else, and every GameCube disc).
      The canonical name is the No-Intro (or, for GameCube, Redump) file name without its extension, e.g. "Super Mario World (USA)".
      Nintendo 64 lists both the .z64 and the .v64 CRC of each game (the .n64 form is turned into .z64 by the launcher).
      GameCube discs are big, so the launcher knows them by name; the CRC32 and size of the .iso are kept for reference.
  arcade.txt.gz             set name <tab> flags <tab> needs <tab> description
      flags: b = a BIOS set (a zip like neogeo.zip, filed with the arcade games), - = a game.
      needs: the other set this zip cannot run without (its parent, or a BIOS), or empty. It is the set's romof
      when any of its roms has a merge attribute (the split set keeps only its own files).

Sources (not in the repo, they are big): the libretro-database No-Intro .dat files for NES, SNES and Nintendo 64, the Redump
GameCube .dat (metadat/redump/Nintendo - GameCube.dat), and the MAME 0.139
(MAME 2010) -listxml output. To regenerate:

  python3 scripts/game-lists.py DATA_DIR OUT_DIR

Then put nes, snes, n64 and gc (.txt.gz) in src/Couchbox.Apps.RetroGames/GameLists/ (they ship with the Retro Games app, so a Retro Games update can change
them) and arcade.txt.gz in src/Couchbox.Apps.RetroGames/Engine/GameLists/ (the library scan, now part of the Retro Games app, needs it).

DATA_DIR holds "Nintendo - Nintendo Entertainment System.dat", "Nintendo - Super Nintendo Entertainment System.dat",
"Nintendo - Nintendo 64.dat", "Nintendo - GameCube.dat" and mame2010.xml. The gzip header has no time and no file name, so the same input always gives the same bytes.
"""
import gzip
import os
import re
import sys
import xml.etree.ElementTree as ET

ROM = re.compile(r'rom\s*\(\s*name\s+"(.*?)"\s+size\s+(\d+)\s+crc\s+([0-9A-Fa-f]{8})')


def no_intro(text):
    """Lines "CRC\\tsize\\tkind\\tname", sorted and unique, from a clrmamepro .dat."""
    found = set()
    for m in ROM.finditer(text):
        file_name, size, crc = m.group(1), int(m.group(2)), m.group(3).upper()
        stem, dot, ext = file_name.rpartition(".")
        if not dot:
            stem, ext = file_name, ""
        kind = {"nes": "h", "unh": "u", "z64": "z", "v64": "v"}.get(ext.lower(), "p")
        if not stem or "\t" in stem or "\n" in stem:
            continue
        found.add("%s\t%d\t%s\t%s" % (crc, size, kind, stem))
    return sorted(found)


def clean(text):
    return " ".join((text or "").replace("\t", " ").split())


def arcade(source):
    """Lines "set\\tflags\\tneeds\\tdescription" from MAME -listxml (a path or a file object), sorted by set name."""
    sets = {}
    for _, game in ET.iterparse(source, events=("end",)):
        if game.tag != "game":
            continue
        name = game.get("name", "")
        if not name or game.get("isdevice") == "yes" or game.get("runnable") == "no":
            game.clear()
            continue
        bios = game.get("isbios") == "yes"
        needs = ""
        if not bios and any(r.get("merge") for r in game.iter("rom")):
            needs = game.get("romof") or ""
        sets[name] = "%s\t%s\t%s\t%s" % (name, "b" if bios else "-", needs, clean(game.findtext("description")))
        game.clear()
    return [sets[k] for k in sorted(sets)]


def pack(lines):
    text = "".join(line + "\n" for line in lines).encode("utf-8")
    return gzip.compress(text, compresslevel=9, mtime=0)


def main(argv):
    if len(argv) != 3:
        sys.stderr.write("usage: game-lists.py DATA_DIR OUT_DIR\n")
        return 2
    data, out = argv[1], argv[2]
    os.makedirs(out, exist_ok=True)
    jobs = [
        ("nes", "Nintendo - Nintendo Entertainment System.dat"),
        ("snes", "Nintendo - Super Nintendo Entertainment System.dat"),
        ("n64", "Nintendo - Nintendo 64.dat"),
        ("gc", "Nintendo - GameCube.dat"),
    ]
    for key, file_name in jobs:
        with open(os.path.join(data, file_name), encoding="utf-8", errors="replace") as f:
            lines = no_intro(f.read())
        if not lines:
            sys.stderr.write("game-lists: no games found in the %s list\n" % key)
            return 1
        with open(os.path.join(out, key + ".txt.gz"), "wb") as f:
            f.write(pack(lines))
        print(key, len(lines), "entries")
    lines = arcade(os.path.join(data, "mame2010.xml"))
    if not lines:
        sys.stderr.write("game-lists: no arcade sets found\n")
        return 1
    with open(os.path.join(out, "arcade.txt.gz"), "wb") as f:
        f.write(pack(lines))
    print("arcade", len(lines), "sets")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
