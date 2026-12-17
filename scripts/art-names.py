#!/usr/bin/env python3
"""Make one box-art name list for Couchbox from a libretro-thumbnails git tree.

The launcher ships one list per system (src/Couchbox.Apps.RetroGames/Engine/ArtNames/<system>.txt.gz) so it can pick the
right art name without guessing. To regenerate the lists:

  gh api 'repos/libretro-thumbnails/Nintendo_-_Nintendo_Entertainment_System/git/trees/HEAD?recursive=1' \\
    | python3 scripts/art-names.py src/Couchbox.Apps.RetroGames/Engine/ArtNames/nes.txt.gz
  gh api 'repos/libretro-thumbnails/Nintendo_-_Super_Nintendo_Entertainment_System/git/trees/HEAD?recursive=1' \\
    | python3 scripts/art-names.py src/Couchbox.Apps.RetroGames/Engine/ArtNames/snes.txt.gz
  gh api 'repos/libretro-thumbnails/Nintendo_-_Nintendo_64/git/trees/HEAD?recursive=1' \\
    | python3 scripts/art-names.py src/Couchbox.Apps.RetroGames/Engine/ArtNames/n64.txt.gz
  gh api 'repos/libretro-thumbnails/Nintendo_-_GameCube/git/trees/HEAD?recursive=1' \\
    | python3 scripts/art-names.py src/Couchbox.Apps.RetroGames/Engine/ArtNames/gc.txt.gz

Input (stdin): the JSON tree. Output: gzip of UTF-8 text, one Named_Boxarts name per line WITHOUT ".png",
sorted, unique. Git symlinks are included (the launcher follows them). The gzip header has no time and no
file name, so the same tree always gives the same bytes.
"""
import gzip
import json
import sys

PREFIX = "Named_Boxarts/"
SUFFIX = ".png"


def names(tree):
    if tree.get("truncated"):
        raise ValueError("the git tree is truncated; the list would be incomplete")
    found = set()
    for item in tree.get("tree", []):
        path = item.get("path", "")
        if item.get("type") != "blob" or not path.startswith(PREFIX) or not path.endswith(SUFFIX):
            continue
        name = path[len(PREFIX):-len(SUFFIX)]
        if name and "/" not in name and "\n" not in name:
            found.add(name)
    return sorted(found)


def pack(lines):
    text = "".join(line + "\n" for line in lines).encode("utf-8")
    return gzip.compress(text, compresslevel=9, mtime=0)


def main(argv):
    if len(argv) != 2:
        sys.stderr.write("usage: gh api .../git/trees/HEAD?recursive=1 | art-names.py OUT.txt.gz\n")
        return 2
    try:
        lines = names(json.load(sys.stdin))
    except ValueError as e:  # json.JSONDecodeError is a ValueError too
        sys.stderr.write("art-names: %s\n" % e)
        return 1
    if not lines:
        sys.stderr.write("art-names: no Named_Boxarts files in the tree\n")
        return 1
    with open(argv[1], "wb") as out:
        out.write(pack(lines))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
