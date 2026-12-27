import base64
import shutil
import struct
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from asana_webapp import release

ROOT = Path(__file__).resolve().parents[1]


class IconTests(unittest.TestCase):
    def test_celebration_sheet_matches_canvas_coordinates(self):
        sheet = (ROOT / 'assets/celebrations.png').read_bytes()
        self.assertTrue(sheet.startswith(b'\x89PNG\r\n\x1a\n'))
        self.assertEqual(struct.unpack_from('>II', sheet, 16), (1588, 994))

    def test_clean_preview_generates_and_embeds_multiresolution_ico(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(release, 'ROOT', Path(folder)):
            for name in ('assets/asana.png', 'scripts/build-icons.ps1', 'asana_webapp/native/Launcher.cs',
                         'sample.build-config.json'):
                destination = Path(folder) / name
                destination.parent.mkdir(exist_ok=True, parents=True)
                shutil.copyfile(ROOT / name, destination)
            preview = release.launcher_text(preview=True)
            data = (Path(folder) / 'assets/asana.ico').read_bytes()
            self.assertIn(base64.b64encode(data).decode('ascii'), preview)
        self.assertEqual(struct.unpack_from('<HHH', data), (0, 1, 7))
        dimensions = []
        for i in range(7):
            w, h, colors, reserved, planes, bits, length, offset = struct.unpack_from('<BBBBHHII', data, 6 + i * 16)
            w, h = w or 256, h or 256
            dimensions.append(w)
            self.assertEqual((h, planes, bits), (w, 1, 32))
            frame = data[offset:offset + length]
            self.assertEqual(len(frame), length)
            self.assertTrue(frame.startswith(b'\x89PNG\r\n\x1a\n'))
            self.assertEqual(struct.unpack_from('>II', frame, 16), (w, h))
            self.assertEqual(frame[25], 6)  # RGBA: preserve transparency.
        self.assertEqual(dimensions, [16, 24, 32, 48, 64, 128, 256])
