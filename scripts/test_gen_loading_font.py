#!/usr/bin/env python3
"""Checks that the committed Loading card font atlas is what gen-loading-font.py writes, and that it covers what the card needs.

Needs Pillow. The byte-for-byte check also needs Liberation Sans Bold (fonts-liberation) and is skipped without it;
the other checks read the committed files only.
"""
import importlib.util
import tempfile
import unittest
from pathlib import Path

from PIL import Image

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("gen_loading_font", HERE / "gen-loading-font.py")
gen = importlib.util.module_from_spec(spec)
spec.loader.exec_module(gen)

COMMITTED = gen.DEFAULT_OUT


def glyphs():
    rows = {}
    for line in (COMMITTED / "font.txt").read_text(encoding="ascii").splitlines():
        parts = line.split()
        if parts and parts[0] == "g":
            rows[int(parts[1])] = [float(parts[2])] + [int(p) for p in parts[3:]]
    return rows


class LoadingFontTests(unittest.TestCase):
    @unittest.skipUnless(Path(gen.DEFAULT_FONT).exists(), "Liberation Sans Bold is not installed")
    def test_committed_files_are_byte_identical_to_fresh_ones(self):
        with tempfile.TemporaryDirectory() as d:
            gen.render(Path(d))
            for name in ("font.png", "font.txt"):
                self.assertEqual((Path(d) / name).read_bytes(), (COMMITTED / name).read_bytes(), name)

    def test_covers_latin_1_and_the_ellipsis(self):
        rows = glyphs()
        for cp in list(range(0x20, 0x7F)) + list(range(0xA0, 0x100)) + [0x2026]:
            self.assertIn(cp, rows, hex(cp))
        self.assertNotIn(0x80, rows)
        self.assertNotIn(0x2014, rows)

    def test_metrics_point_inside_the_atlas_and_glyphs_do_not_touch(self):
        atlas = Image.open(COMMITTED / "font.png")
        self.assertEqual(atlas.mode, "L")
        boxes = []
        for cp, (adv, xoff, ytop, w, h, ax, ay) in glyphs().items():
            self.assertGreaterEqual(adv, 0, hex(cp))  # the soft hyphen has no width
            if w == 0 or h == 0:
                continue
            self.assertTrue(ax >= gen.GAP and ay >= gen.GAP, hex(cp))
            self.assertTrue(ax + w + gen.GAP <= atlas.width and ay + h + gen.GAP <= atlas.height, hex(cp))
            self.assertIsNotNone(atlas.crop((ax, ay, ax + w, ay + h)).getbbox(), hex(cp) + " is blank")
            boxes.append((ax, ay, ax + w, ay + h))
        for i, a in enumerate(boxes):
            for b in boxes[i + 1:]:
                apart = a[2] + gen.GAP <= b[0] or b[2] + gen.GAP <= a[0] or a[3] + gen.GAP <= b[1] or b[3] + gen.GAP <= a[1]
                self.assertTrue(apart, "glyph bitmaps are too close")

    def test_header_and_license(self):
        header = (COMMITTED / "font.txt").read_text(encoding="ascii").splitlines()
        self.assertIn("size 64", header)
        self.assertTrue((COMMITTED / "OFL.txt").read_text().count("SIL OPEN FONT LICENSE Version 1.1") == 1)


if __name__ == "__main__":
    unittest.main()
