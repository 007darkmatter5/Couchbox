#!/usr/bin/env python3
"""Draws the Nintendo 64 page of the Controller map: a plain generic pad (rounded panel, round and bar-shaped buttons, a cross and a
stick that are drawn but never set). No logo, no copied art: every shape is made here from circles, rectangles and text.

  python3 scripts/gen-n64-pad.py src/Couchbox.Launcher

writes wwwroot/img/pads/n64.svg (the picture) and Apps/ControllerPadArtN64.cs (each settable button, normal and focused).
The same input always gives the same bytes.
"""
import os
import sys

VIEW = "0 0 2050 1100"
FONT = 'font-family="Liberation Sans, Arial, sans-serif" font-weight="bold" fill="#b7c0d0"'
FOCUS = "#8eb6ff"

# id: (kind, cx, cy, w/h or r, fill, label, label size, label dy)
BUTTONS = [
    ("l", "bar", 400, 200, 460, 110, "#3a4258", "L", 80),
    ("r", "bar", 1650, 200, 460, 110, "#3a4258", "R", 80),
    ("z", "bar", 1025, 215, 360, 110, "#4c3d68", "Z", 80),
    ("start", "dot", 1025, 520, 70, 0, "#5e3340", "START", 44),
    ("b", "dot", 1440, 715, 96, 0, "#2f5340", "B", 110),
    ("a", "dot", 1690, 830, 96, 0, "#2f4270", "A", 110),
    ("cup", "dot", 1640, 400, 62, 0, "#5a5230", "C", 76),
    ("cdown", "dot", 1640, 620, 62, 0, "#5a5230", "C", 76),
    ("cleft", "dot", 1530, 510, 62, 0, "#5a5230", "C", 76),
    ("cright", "dot", 1750, 510, 62, 0, "#5a5230", "C", 76),
]

# Small marks that say which way a C button points (drawn on the button itself).
ARROWS = {
    "cup": "M {x} {y1} l -16 22 h 32 z",
    "cdown": "M {x} {y2} l -16 -22 h 32 z",
    "cleft": "M {x1} {y} l 22 -16 v 32 z",
    "cright": "M {x2} {y} l -22 -16 v 32 z",
}


def shape(b, focus):
    i, kind, cx, cy, a, h, fill, label, size = b
    parts = []
    if kind == "bar":
        x, y = cx - a / 2, cy - h / 2
        if focus:
            parts.append('<rect opacity="0.6" filter="url(#n64-glow)" x="%g" y="%g" width="%g" height="%g" rx="44" fill="none" stroke="%s" stroke-width="26"/>' % (x - 6, y - 6, a + 12, h + 12, FOCUS))
            parts.append('<rect x="%g" y="%g" width="%g" height="%g" rx="44" fill="none" stroke="%s" stroke-width="12"/>' % (x - 6, y - 6, a + 12, h + 12, FOCUS))
        parts.append('<rect x="%g" y="%g" width="%g" height="%g" rx="40" fill="%s"/>' % (x, y, a, h, fill))
        parts.append('<text x="%g" y="%g" text-anchor="middle" %s font-size="76">%s</text>' % (cx, cy + 26, FONT, label))
    else:
        r = a
        if focus:
            parts.append('<circle opacity="0.6" filter="url(#n64-glow)" cx="%g" cy="%g" r="%g" fill="none" stroke="%s" stroke-width="26"/>' % (cx, cy, r + 6, FOCUS))
            parts.append('<circle cx="%g" cy="%g" r="%g" fill="none" stroke="%s" stroke-width="12"/>' % (cx, cy, r + 6, FOCUS))
        parts.append('<circle cx="%g" cy="%g" r="%g" fill="%s"/>' % (cx, cy, r, fill))
        parts.append('<circle cx="%g" cy="%g" r="%g" fill="none" stroke="#ffffff" stroke-opacity="0.14" stroke-width="6"/>' % (cx, cy, r * 0.72))
        if i in ARROWS:
            tpl = ARROWS[i].format(x=cx, y=cy, y1=cy - 34, y2=cy + 34, x1=cx - 34, x2=cx + 34)
            parts.append('<path d="%s" fill="#b7c0d0"/>' % tpl)
        elif i == "start":
            parts.append('<text x="%g" y="%g" text-anchor="middle" %s font-size="%g">%s</text>' % (cx, cy + 112, FONT, size, label))
        else:
            parts.append('<text x="%g" y="%g" text-anchor="middle" %s font-size="%g">%s</text>' % (cx, cy + 38, FONT, size, label))
    return "".join(parts)


def svg():
    o = ['<svg xmlns="http://www.w3.org/2000/svg" viewBox="%s" width="2050" height="1100">' % VIEW]
    o.append('<defs><radialGradient id="recessGrad" cx="0.5" cy="0.45" r="0.6"><stop offset="0" stop-color="#12161f"/><stop offset="1" stop-color="#0b0e14"/></radialGradient></defs>')
    o.append('<rect x="20" y="20" width="2010" height="1060" rx="64" fill="url(#recessGrad)"/>')
    o.append('<rect x="40" y="40" width="1970" height="1020" rx="52" fill="#252d3e"/>')
    o.append('<rect x="90" y="90" width="1870" height="920" rx="30" fill="#1c2333"/>')
    # The cross (drawn, never set): left of the middle.
    o.append('<rect x="230" y="560" width="300" height="100" rx="20" fill="#0b0e14" opacity="0.85"/>')
    o.append('<rect x="330" y="460" width="100" height="300" rx="20" fill="#0b0e14" opacity="0.85"/>')
    o.append('<rect x="240" y="570" width="280" height="80" rx="16" fill="#343d55"/>')
    o.append('<rect x="340" y="470" width="80" height="280" rx="16" fill="#343d55"/>')
    # The stick (drawn, never set): under the middle.
    o.append('<circle cx="1025" cy="800" r="150" fill="#0b0e14" opacity="0.85"/>')
    o.append('<circle cx="1025" cy="790" r="140" fill="#2b3448"/>')
    o.append('<circle cx="1025" cy="790" r="90" fill="#141924"/>')
    o.append('<circle cx="1025" cy="790" r="64" fill="#343d55"/>')
    # Wells under the settable buttons.
    for i, kind, cx, cy, a, h, fill, label, size in BUTTONS:
        if kind == "bar":
            o.append('<rect x="%g" y="%g" width="%g" height="%g" rx="46" fill="#0b0e14" opacity="0.85"/>' % (cx - a / 2 - 6, cy - h / 2 - 2, a + 12, h + 12))
        else:
            o.append('<circle cx="%g" cy="%g" r="%g" fill="#0b0e14" opacity="0.85"/>' % (cx, cy + 6, a + 12))
    o.append("</svg>")
    return "\n".join(o) + "\n"


def cs():
    o = ["// <auto-generated> by scripts/gen-n64-pad.py (0.6.46): the Nintendo 64 page of the Controller map. Plain shapes only, no logo. </auto-generated>",
         "namespace Couchbox.Launcher.Apps;", "",
         "internal static class ControllerPadArtN64", "{",
         '    public const string ViewBox = "%s";' % VIEW,
         '    public const string Defs = """<filter id="n64-glow" x="-60%" y="-60%" width="220%" height="220%"> <feGaussianBlur stdDeviation="14"/> </filter>""";']
    names = {"l": "L", "r": "R", "z": "Z", "start": "Start", "b": "B", "a": "A", "cup": "CUp", "cdown": "CDown", "cleft": "CLeft", "cright": "CRight"}
    for b in BUTTONS:
        n = names[b[0]]
        o.append('    public const string %s = """%s""";' % (n, shape(b, False)))
        o.append('    public const string %sFocus = """%s""";' % (n, shape(b, True)))
    o.append("}")
    return "\n".join(o) + "\n"


def main(argv):
    if len(argv) != 2:
        sys.stderr.write("usage: gen-n64-pad.py src/Couchbox.Launcher\n")
        return 2
    root = argv[1]
    with open(os.path.join(root, "wwwroot/img/pads/n64.svg"), "w", newline="\n") as f:
        f.write(svg())
    with open(os.path.join(root, "Apps/ControllerPadArtN64.cs"), "w", newline="\n") as f:
        f.write(cs())
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
