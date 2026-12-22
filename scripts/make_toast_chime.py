#!/usr/bin/env python3
"""Writes the notification chime: image/mkosi.extra/usr/share/couchbox/toast-chime.wav.

A short, soft two-note "ding" (E6 then B6, a perfect fifth) with a quick attack and a smooth ring-out, 0.45 seconds. 48000 Hz,
16-bit, STEREO (the shared dmix output Plex plays on takes stereo), peak about -17 dBFS: it plays over a movie soundtrack, so it is
quiet. Deterministic: python3 standard library only, so the committed file is exactly what this script writes
(scripts/test_make_toast_chime.py checks that).

    python3 scripts/make_toast_chime.py [output.wav]
"""
import math
import struct
import sys
import wave
from pathlib import Path

RATE = 48000
SECONDS = 0.45
PEAK_DBFS = -17.0
NOTES = [(1318.51, 0.00, 1.0), (1975.53, 0.11, 0.8)]  # E6, B6: frequency, start (s), relative level
ATTACK = 0.006
DECAY = 0.085  # time constant of each note's ring-out, seconds
END_FADE = 0.06  # the file always ends in silence
DEFAULT_OUT = Path(__file__).resolve().parent.parent / "image/mkosi.extra/usr/share/couchbox/toast-chime.wav"


def samples() -> list[int]:
    n = int(RATE * SECONDS)
    mix = [0.0] * n
    for freq, start, level in NOTES:
        first = int(start * RATE)
        for i in range(first, n):
            t = (i - first) / RATE
            env = min(1.0, t / ATTACK) * math.exp(-t / DECAY)
            tone = math.sin(2 * math.pi * freq * t) + 0.18 * math.sin(2 * math.pi * freq * 2 * t)
            mix[i] += level * env * tone
    peak = max(abs(v) for v in mix) or 1.0
    gain = (10 ** (PEAK_DBFS / 20)) / peak
    fade = int(END_FADE * RATE)
    out = []
    for i, v in enumerate(mix):
        if i >= n - fade:
            v *= (n - i) / fade
        out.append(int(round(max(-1.0, min(1.0, v * gain)) * 32767)))
    return out


def write(path: Path) -> None:
    data = samples()
    path.parent.mkdir(parents=True, exist_ok=True)
    with wave.open(str(path), "wb") as w:
        w.setnchannels(2)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(b"".join(struct.pack("<hh", s, s) for s in data))


if __name__ == "__main__":
    write(Path(sys.argv[1]) if len(sys.argv) > 1 else DEFAULT_OUT)
