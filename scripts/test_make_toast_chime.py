#!/usr/bin/env python3
"""Checks that the committed notification chime is what make_toast_chime.py writes, and that it is soft and short."""
import math
import struct
import sys
import tempfile
import unittest
import wave
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import make_toast_chime  # noqa: E402


class ToastChimeTests(unittest.TestCase):
    def test_committed_file_is_byte_identical_to_a_fresh_one(self):
        with tempfile.TemporaryDirectory() as d:
            fresh = Path(d) / "toast-chime.wav"
            make_toast_chime.write(fresh)
            self.assertEqual(fresh.read_bytes(), make_toast_chime.DEFAULT_OUT.read_bytes())

    def test_format_length_and_level(self):
        with wave.open(str(make_toast_chime.DEFAULT_OUT), "rb") as w:
            self.assertEqual(w.getframerate(), 48000)
            self.assertEqual(w.getsampwidth(), 2)
            self.assertEqual(w.getnchannels(), 2, "the shared dmix output is stereo")
            seconds = w.getnframes() / w.getframerate()
            data = struct.unpack("<%dh" % (w.getnframes() * 2), w.readframes(w.getnframes()))
        self.assertGreater(seconds, 0.2)
        self.assertLess(seconds, 1.0, "a toast chime is short")
        peak_dbfs = 20 * math.log10(max(abs(s) for s in data) / 32768)
        self.assertLessEqual(peak_dbfs, -14.0, "subtle: quieter than the status chime")
        self.assertGreater(peak_dbfs, -24.0, "still audible")
        self.assertLess(abs(data[-1]), 50, "the file should end in silence")


if __name__ == "__main__":
    unittest.main()
