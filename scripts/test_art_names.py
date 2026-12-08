import gzip
import importlib.util
import pathlib
import unittest

spec = importlib.util.spec_from_file_location("art_names", pathlib.Path(__file__).with_name("art-names.py"))
art = importlib.util.module_from_spec(spec)
spec.loader.exec_module(art)


class ArtNames(unittest.TestCase):
    def test_names_sorted_unique_without_extension(self):
        tree = {"truncated": False, "tree": [
            {"path": "Named_Boxarts/B (USA).png", "type": "blob"},
            {"path": "Named_Boxarts/A.png", "type": "blob"},
            {"path": "Named_Boxarts/A.png", "type": "blob"},
            {"path": "Named_Snaps/C.png", "type": "blob"},
            {"path": "Named_Boxarts", "type": "tree"},
            {"path": "Named_Boxarts/sub/D.png", "type": "blob"},
        ]}
        self.assertEqual(art.names(tree), ["A", "B (USA)"])

    def test_truncated_is_refused(self):
        with self.assertRaises(ValueError):
            art.names({"truncated": True, "tree": []})

    def test_output_is_reproducible_and_has_no_filename(self):
        a, b = art.pack(["A", "B"]), art.pack(["A", "B"])
        self.assertEqual(a, b)
        self.assertEqual(gzip.decompress(a), b"A\nB\n")
        self.assertEqual(a[4:8], b"\0\0\0\0")
        self.assertEqual(a[3] & 8, 0)


if __name__ == "__main__":
    unittest.main()
