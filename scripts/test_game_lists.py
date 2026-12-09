import gzip
import importlib.util
import io
import pathlib
import unittest

spec = importlib.util.spec_from_file_location("game_lists", pathlib.Path(__file__).with_name("game-lists.py"))
gl = importlib.util.module_from_spec(spec)
spec.loader.exec_module(gl)

DAT = '''
clrmamepro ( name "x" )
game (
	name "Chase (World) (v1.2)"
	rom ( name "Chase (World) (v1.2) (Aftermarket) (Unl).nes" size 24592 crc 59bc1f59 md5 AA sha1 BB )
)
game (
	name "Chase (World) (v1.2)"
	rom ( name "Chase (World) (v1.2) (Aftermarket) (Unl).unh" size 24576 crc 331BCC87 md5 AA sha1 BB )
)
game (
	name "Super Mario World (USA)"
	rom ( name "Super Mario World (USA).sfc" size 524288 crc B19ED489 md5 AA sha1 BB )
)
'''

XML = '''<?xml version="1.0"?>
<!DOCTYPE mame [
<!ELEMENT mame (game+)>
]>
<mame build="0.139">
 <game name="neogeo" isbios="yes"><description>Neo-Geo</description><rom name="a.rom" size="1" crc="00000001"/></game>
 <game name="aliens"><description>Aliens (World set 1)</description><rom name="a.bin" size="1" crc="00000002"/></game>
 <game name="aliensu" cloneof="aliens" romof="aliens"><description>Aliens (US)</description>
   <rom name="b.bin" size="1" crc="00000003"/><rom name="a.bin" merge="a.bin" size="1" crc="00000002"/></game>
 <game name="samsho" romof="neogeo"><description>Samurai  Shodown</description>
   <rom name="s.bin" size="1" crc="00000004"/><rom name="n.rom" merge="n.rom" bios="x" size="1" crc="00000001"/></game>
 <game name="altbeast"><description>Altered Beast</description><rom name="e.bin" size="1" crc="00000005"/></game>
 <game name="broken" runnable="no"><description>Not runnable</description></game>
 <game name="dev" isdevice="yes"><description>A device</description></game>
</mame>
'''


class GameLists(unittest.TestCase):
    def test_no_intro_keeps_both_nes_variants_and_names_without_extension(self):
        lines = gl.no_intro(DAT)
        self.assertIn("331BCC87\t24576\tu\tChase (World) (v1.2) (Aftermarket) (Unl)", lines)
        self.assertIn("59BC1F59\t24592\th\tChase (World) (v1.2) (Aftermarket) (Unl)", lines)
        self.assertIn("B19ED489\t524288\tp\tSuper Mario World (USA)", lines)
        self.assertEqual(lines, sorted(set(lines)))

    def test_arcade_needs_is_set_only_for_split_sets_and_bios_is_kept_and_marked(self):
        lines = gl.arcade(io.BytesIO(XML.encode()))
        self.assertEqual(lines, [
            "aliens\t-\t\tAliens (World set 1)",
            "aliensu\t-\taliens\tAliens (US)",
            "altbeast\t-\t\tAltered Beast",
            "neogeo\tb\t\tNeo-Geo",
            "samsho\t-\tneogeo\tSamurai Shodown",
        ])

    def test_output_is_reproducible_and_has_no_filename(self):
        a, b = gl.pack(["A", "B"]), gl.pack(["A", "B"])
        self.assertEqual(a, b)
        self.assertEqual(gzip.decompress(a), b"A\nB\n")
        self.assertEqual(a[4:8], b"\0\0\0\0")
        self.assertEqual(a[3] & 8, 0)


if __name__ == "__main__":
    unittest.main()
