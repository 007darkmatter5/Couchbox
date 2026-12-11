#!/usr/bin/env python3
"""Writes the glyph atlas the Loading card draws its text from (0.6.34).

    python3 scripts/gen-loading-font.py [output-dir] [font.ttf]

Output (default: src/Couchbox.Launcher/Apps/LoadingCard/):
  font.png  8-bit grayscale atlas (white glyphs on black = coverage), Liberation Sans Bold at 64 px,
            U+0020..U+00FF (without the C1 controls U+007F..U+009F) and U+2026 (ellipsis)
  font.txt  the metrics, one line per glyph, in the same order as the atlas:
              size 64 / ascent A / descent D / line L          (pixels at 64 px)
              g CODEPOINT ADVANCE XOFF YTOP W H AX AY
            ADVANCE: pen step (float). XOFF: left edge of the bitmap from the pen. YTOP: top edge of the bitmap
            from the baseline (positive is down, so a tall letter is negative). W x H: bitmap size (0 for a blank glyph).
            AX, AY: where the bitmap's top-left corner is in font.png. Every bitmap has 3 px of black around it.

The font is Liberation Sans Bold (SIL Open Font License 1.1, see Apps/LoadingCard/OFL.txt). Python 3 and Pillow.
The same inputs always give the same files.
"""
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

SIZE = 64
GAP = 3
CANVAS = 256
OX, OY = 64, 160
ATLAS_WIDTH = 1024
DEFAULT_FONT = "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf"
DEFAULT_OUT = Path(__file__).resolve().parent.parent / "src/Couchbox.Launcher/Apps/LoadingCard"


def codepoints() -> list[int]:
    return [c for c in range(0x20, 0x100) if not 0x7F <= c <= 0x9F] + [0x2026]


def render(out_dir: Path, font_path: str = DEFAULT_FONT) -> None:
    font = ImageFont.truetype(font_path, SIZE)
    ascent, descent = font.getmetrics()
    glyphs = []
    for cp in codepoints():
        ch = chr(cp)
        # Draw on a roomy canvas with the pen at (OX, OY) and cut out the real ink, so no glyph is clipped or padded.
        canvas = Image.new("L", (CANVAS, CANVAS), 0)
        ImageDraw.Draw(canvas).text((OX, OY), ch, font=font, fill=255, anchor="ls")
        ink = canvas.getbbox()
        if ink is None:
            left = top = w = h = 0
            bitmap = None
        else:
            left, top, w, h = ink[0] - OX, ink[1] - OY, ink[2] - ink[0], ink[3] - ink[1]
            bitmap = canvas.crop(ink)
        glyphs.append((cp, font.getlength(ch), left, top, w, h, bitmap))

    placed = []
    x, y, row = GAP, GAP, 0
    for cp, adv, xoff, ytop, w, h, bitmap in glyphs:
        if x + w + GAP > ATLAS_WIDTH:
            x, y, row = GAP, y + row + GAP, 0
        placed.append((cp, adv, xoff, ytop, w, h, x, y, bitmap))
        x += w + GAP
        row = max(row, h)
    height = y + row + GAP
    atlas = Image.new("L", (ATLAS_WIDTH, height), 0)
    lines = [
        "# Liberation Sans Bold, 64 px. Made by scripts/gen-loading-font.py; do not edit.",
        f"size {SIZE}",
        f"ascent {ascent}",
        f"descent {descent}",
        f"line {ascent + descent}",
    ]
    for cp, adv, xoff, ytop, w, h, ax, ay, bitmap in placed:
        if bitmap is not None:
            atlas.paste(bitmap, (ax, ay))
        lines.append(f"g {cp} {adv:.3f} {xoff} {ytop} {w} {h} {ax} {ay}")

    out_dir.mkdir(parents=True, exist_ok=True)
    atlas.save(out_dir / "font.png", optimize=True)
    (out_dir / "font.txt").write_text("\n".join(lines) + "\n", encoding="ascii", newline="\n")


if __name__ == "__main__":
    render(Path(sys.argv[1]) if len(sys.argv) > 1 else DEFAULT_OUT, sys.argv[2] if len(sys.argv) > 2 else DEFAULT_FONT)
