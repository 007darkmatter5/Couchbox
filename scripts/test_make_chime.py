#!/usr/bin/env python3
"""Checks that the committed chime is what make_chime.py writes, and that it is gentle."""
import math
import struct
import sys
import tempfile
import unittest
import wave
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import make_chime  # noqa: E402


class ChimeTests(unittest.TestCase):
    def test_committed_file_is_byte_identical_to_a_fresh_one(self):
        with tempfile.TemporaryDirectory() as d:
            fresh = Path(d) / "chime.wav"
            make_chime.render(fresh)
            self.assertEqual(fresh.read_bytes(), make_chime.DEFAULT_OUT.read_bytes())

    def test_format_length_and_level(self):
        with wave.open(str(make_chime.DEFAULT_OUT), "rb") as w:
            self.assertEqual(w.getframerate(), 48000)
            self.assertEqual(w.getsampwidth(), 2)
            self.assertEqual(w.getnchannels(), 1)
            seconds = w.getnframes() / w.getframerate()
            data = struct.unpack("<%dh" % w.getnframes(), w.readframes(w.getnframes()))
        self.assertGreaterEqual(seconds, 2.0)
        self.assertLessEqual(seconds, 3.0)
        peak_dbfs = 20 * math.log10(max(abs(s) for s in data) / 32768)
        self.assertLessEqual(peak_dbfs, -10.0)
        self.assertGreater(peak_dbfs, -20.0, "the chime should be audible")
        self.assertLess(abs(data[-1]), 50, "the file should end in silence")


if __name__ == "__main__":
    unittest.main()
