#!/usr/bin/env python3
"""Draws the GameCube page of the Controller map (Retro Games 1.3): a plain generic pad made here from circles, rectangles and text
(no logo, no copied art). The main stick, the C-stick and the d-pad are drawn but never set; A, B, X, Y, Z, L, R and Start can be moved.

  python3 scripts/gen-gc-pad.py src/Couchbox.Apps.RetroGames

writes Engine/GameCube/GameCubePadArt.cs: the picture (as a data address, because a Retro Games update cannot add files to Couchbox's
wwwroot) and each settable button, normal and focused. The same input always gives the same bytes.
"""
import base64
import os
import sys

VIEW = "0 0 2050 1100"
FONT = 'font-family="Liberation Sans, Arial, sans-serif" font-weight="bold" fill="#b7c0d0"'
FOCUS = "#8eb6ff"

# id: (kind, cx, cy, w or r, h, fill, label, label size)
BUTTONS = [
    ("l", "bar", 400, 200, 460, 110, "#3a4258", "L", 76),
    ("z", "bar", 1025, 215, 360, 110, "#4c3d68", "Z", 76),
    ("r", "bar", 1650, 200, 460, 110, "#3a4258", "R", 76),
    ("start", "dot", 1025, 520, 70, 0, "#5e3340", "START", 44),
    ("a", "dot", 1560, 640, 112, 0, "#2f6b4a", "A", 120),
    ("b", "dot", 1340, 780, 72, 0, "#6b2f3a", "B", 84),
    ("x", "dot", 1800, 600, 64, 0, "#3a4258", "X", 70),
    ("y", "dot", 1570, 400, 64, 0, "#3a4258", "Y", 70),
]


def shape(b, focus):
    i, kind, cx, cy, a, h, fill, label, size = b
    parts = []
    if kind == "bar":
        x, y = cx - a / 2, cy - h / 2
        if focus:
            parts.append('<rect opacity="0.6" filter="url(#gc-glow)" x="%g" y="%g" width="%g" height="%g" rx="44" fill="none" stroke="%s" stroke-width="26"/>' % (x - 6, y - 6, a + 12, h + 12, FOCUS))
            parts.append('<rect x="%g" y="%g" width="%g" height="%g" rx="44" fill="none" stroke="%s" stroke-width="12"/>' % (x - 6, y - 6, a + 12, h + 12, FOCUS))
        parts.append('<rect x="%g" y="%g" width="%g" height="%g" rx="40" fill="%s"/>' % (x, y, a, h, fill))
        parts.append('<text x="%g" y="%g" text-anchor="middle" %s font-size="%g">%s</text>' % (cx, cy + 26, FONT, size, label))
    else:
        r = a
        if focus:
            parts.append('<circle opacity="0.6" filter="url(#gc-glow)" cx="%g" cy="%g" r="%g" fill="none" stroke="%s" stroke-width="26"/>' % (cx, cy, r + 6, FOCUS))
            parts.append('<circle cx="%g" cy="%g" r="%g" fill="none" stroke="%s" stroke-width="12"/>' % (cx, cy, r + 6, FOCUS))
        parts.append('<circle cx="%g" cy="%g" r="%g" fill="%s"/>' % (cx, cy, r, fill))
        parts.append('<circle cx="%g" cy="%g" r="%g" fill="none" stroke="#ffffff" stroke-opacity="0.14" stroke-width="6"/>' % (cx, cy, r * 0.72))
        if i == "start":
            parts.append('<text x="%g" y="%g" text-anchor="middle" %s font-size="%g">%s</text>' % (cx, cy + 112, FONT, size, label))
        else:
            parts.append('<text x="%g" y="%g" text-anchor="middle" %s font-size="%g">%s</text>' % (cx, cy + size * 0.35, FONT, size, label))
    return "".join(parts)


def svg():
    o = ['<svg xmlns="http://www.w3.org/2000/svg" viewBox="%s" width="2050" height="1100">' % VIEW]
    o.append('<defs><radialGradient id="recessGrad" cx="0.5" cy="0.45" r="0.6"><stop offset="0" stop-color="#12161f"/><stop offset="1" stop-color="#0b0e14"/></radialGradient></defs>')
    o.append('<rect x="20" y="20" width="2010" height="1060" rx="64" fill="url(#recessGrad)"/>')
    o.append('<rect x="40" y="40" width="1970" height="1020" rx="52" fill="#252d3e"/>')
    o.append('<rect x="90" y="90" width="1870" height="920" rx="30" fill="#1c2333"/>')
    # The main stick (drawn, never set): left.
    o.append('<circle cx="450" cy="560" r="170" fill="#0b0e14" opacity="0.85"/>')
    o.append('<circle cx="450" cy="550" r="160" fill="#2b3448"/>')
    o.append('<circle cx="450" cy="550" r="100" fill="#141924"/>')
    o.append('<circle cx="450" cy="550" r="70" fill="#343d55"/>')
    # The cross (drawn, never set): under the middle on the left.
    o.append('<rect x="650" y="770" width="260" height="90" rx="18" fill="#0b0e14" opacity="0.85"/>')
    o.append('<rect x="735" y="685" width="90" height="260" rx="18" fill="#0b0e14" opacity="0.85"/>')
    o.append('<rect x="660" y="780" width="240" height="70" rx="14" fill="#343d55"/>')
    o.append('<rect x="745" y="695" width="70" height="240" rx="14" fill="#343d55"/>')
    # The C-stick (drawn, never set): lower right.
    o.append('<circle cx="1790" cy="890" r="105" fill="#0b0e14" opacity="0.85"/>')
    o.append('<circle cx="1790" cy="884" r="98" fill="#5a5230"/>')
    o.append('<circle cx="1790" cy="884" r="58" fill="#3f3a22"/>')
    # Wells under the settable buttons.
    for i, kind, cx, cy, a, h, fill, label, size in BUTTONS:
        if kind == "bar":
            o.append('<rect x="%g" y="%g" width="%g" height="%g" rx="46" fill="#0b0e14" opacity="0.85"/>' % (cx - a / 2 - 6, cy - h / 2 - 2, a + 12, h + 12))
        else:
            o.append('<circle cx="%g" cy="%g" r="%g" fill="#0b0e14" opacity="0.85"/>' % (cx, cy + 6, a + 12))
    o.append("</svg>")
    return "\n".join(o) + "\n"


def cs():
    body = base64.b64encode(svg().encode("utf-8")).decode("ascii")
    o = ["// <auto-generated> by scripts/gen-gc-pad.py (Retro Games 1.3): the GameCube page of the Controller map. Plain shapes only, no logo. </auto-generated>",
         "namespace Couchbox.Launcher.Apps;", "",
         "internal static class GameCubePadArt", "{",
         '    public const string ViewBox = "%s";' % VIEW,
         '    public const string Defs = """<filter id="gc-glow" x="-60%" y="-60%" width="220%" height="220%"> <feGaussianBlur stdDeviation="14"/> </filter>""";',
         '    public const string Picture = "data:image/svg+xml;base64,%s";' % body]
    names = {"l": "L", "r": "R", "z": "Z", "start": "Start", "a": "A", "b": "B", "x": "X", "y": "Y"}
    for b in BUTTONS:
        n = names[b[0]]
        o.append('    public const string %s = """%s""";' % (n, shape(b, False)))
        o.append('    public const string %sFocus = """%s""";' % (n, shape(b, True)))
    o.append("}")
    return "\n".join(o) + "\n"


def main(argv):
    if len(argv) != 2:
        sys.stderr.write("usage: gen-gc-pad.py src/Couchbox.Apps.RetroGames\n")
        return 2
    with open(os.path.join(argv[1], "Engine/GameCube/GameCubePadArt.cs"), "w", newline="\n") as f:
        f.write(cs())
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
