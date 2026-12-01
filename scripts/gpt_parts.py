#!/usr/bin/env python3
"""List GPT partitions in a raw disk image.

  python3 scripts/gpt_parts.py IMAGE
  python3 scripts/gpt_parts.py IMAGE --name var --field start
"""

from __future__ import annotations

import argparse
import struct
import sys
from pathlib import Path


def partitions(path: Path) -> list[dict[str, int | str]]:
    with path.open("rb") as handle:
        handle.seek(512)
        header = handle.read(92)
        if header[:8] != b"EFI PART":
            raise SystemExit(f"{path} is not a GPT disk")
        entry_lba = struct.unpack_from("<Q", header, 72)[0]
        count = struct.unpack_from("<I", header, 80)[0]
        entry_size = struct.unpack_from("<I", header, 84)[0]
        handle.seek(entry_lba * 512)
        blob = handle.read(count * entry_size)
    found: list[dict[str, int | str]] = []
    for index in range(count):
        entry = blob[index * entry_size : (index + 1) * entry_size]
        if entry[:16] == b"\x00" * 16:
            continue
        first = struct.unpack_from("<Q", entry, 32)[0]
        last = struct.unpack_from("<Q", entry, 40)[0]
        name = entry[56:128].decode("utf-16le", errors="replace").split("\x00", 1)[0]
        d1, d2, d3 = struct.unpack_from("<IHH", entry, 0)
        type_guid = f"{d1:08x}-{d2:04x}-{d3:04x}-{entry[8:10].hex()}-{entry[10:16].hex()}"
        found.append(
            {
                "index": index,
                "name": name,
                "type": type_guid,
                "start": first * 512,
                "end": (last + 1) * 512,
                "size": (last - first + 1) * 512,
            }
        )
    return found


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("image")
    parser.add_argument("--name")
    parser.add_argument("--field", choices=("start", "size", "end", "name"))
    args = parser.parse_args()
    found = partitions(Path(args.image))
    if args.name:
        matches = [part for part in found if part["name"] == args.name]
        if len(matches) != 1:
            names = ", ".join(str(part["name"]) for part in found) or "(none)"
            raise SystemExit(f"Expected one partition named {args.name}. Found: {names}")
        part = matches[0]
        if args.field:
            print(part[args.field])
        else:
            print(f"{part['name']}\t{part['start']}\t{part['size']}")
        return
    for part in found:
        print(f"{part['name']}\t{part['start']}\t{part['size']}")


if __name__ == "__main__":
    main()
