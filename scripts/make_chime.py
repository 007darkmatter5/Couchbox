#!/usr/bin/env python3
"""Writes the Status > "Play test sound" chime: image/mkosi.extra/usr/share/couchbox/chime.wav.

A gentle, rising three-note chime (C5, E5, G5) with a soft attack and a long fade. 48000 Hz, 16-bit,
mono, 2.5 seconds, peak about -12 dBFS (it plays on a living-room TV, so it is not loud).
Deterministic: python3 standard library only, no random numbers, so the committed file is exactly
what this script writes (scripts/test_make_chime.py checks that).

    python3 scripts/make_chime.py [output.wav]
"""
import math
import struct
import sys
import wave
from pathlib import Path

RATE = 48000
SECONDS = 2.5
PEAK_DBFS = -12.0
NOTES = [(523.25, 0.00), (659.25, 0.45), (783.99, 0.90)]  # C5, E5, G5 and when each starts (s)
ATTACK = 0.03  # soft attack, seconds
DECAY = 0.9  # time constant of each note's ring-out, seconds (the long fade)
END_FADE = 0.4  # the file always ends in silence
DEFAULT_OUT = Path(__file__).resolve().parent.parent / "image/mkosi.extra/usr/share/couchbox/chime.wav"


def samples() -> list[int]:
    n = int(RATE * SECONDS)
    mix = [0.0] * n
    for freq, start in NOTES:
        first = int(start * RATE)
        for i in range(first, n):
            t = (i - first) / RATE
            rise = min(1.0, t / ATTACK)
            rise = 0.5 - 0.5 * math.cos(math.pi * rise)  # smooth rise
            env = rise * math.exp(-t / DECAY)
            # a soft bell: the note, a quiet octave above and a very quiet twelfth
            tone = (
                math.sin(2 * math.pi * freq * t)
                + 0.25 * math.sin(2 * math.pi * 2 * freq * t)
                + 0.08 * math.sin(2 * math.pi * 3 * freq * t)
            )
            mix[i] += env * tone
    fade = int(END_FADE * RATE)
    for i in range(n - fade, n):
        mix[i] *= (n - i) / fade
    peak = max(abs(v) for v in mix)
    gain = (10 ** (PEAK_DBFS / 20)) / peak
    return [int(round(v * gain * 32767)) for v in mix]


def render(path: Path) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    data = samples()
    with wave.open(str(path), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(struct.pack("<%dh" % len(data), *data))


if __name__ == "__main__":
    render(Path(sys.argv[1]) if len(sys.argv) > 1 else DEFAULT_OUT)
