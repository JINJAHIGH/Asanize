import tempfile
import unittest
from pathlib import Path
from petal.release import ROOT, launcher_text, write_launcher


class LauncherTests(unittest.TestCase):
    def test_portable_package_and_notice(self):
        with tempfile.TemporaryDirectory(prefix='Petal 試験 ') as root:
            folder = Path(root) / '日本語 空白 & % !'
            write_launcher(folder, 'D:/data')
            cmd = (folder / 'Petal_START.cmd').read_bytes()
            self.assertIn(b'%~dp0Petal.exe', cmd)
            self.assertNotIn(str(folder).encode('utf-8'), cmd)
            self.assertNotIn(b'\r\r\n', cmd)
            output = folder / 'Petal_START.NOTICE.txt'
            if not (ROOT / 'licenses/animation-NOTICE.txt').is_file():
                self.assertFalse(output.exists())
                return
            notice = output.read_text(encoding='utf-8')
            self.assertIn('Apache License', notice)
            self.assertIn('MIT License', notice)
            self.assertIn('OpenAI', notice)

    def test_preview_uses_production_renderer(self):
        production, preview = launcher_text(user_data_root=''), launcher_text(True)
        self.assertEqual(production.replace('$false)', '$true)'), preview)
        self.assertIn('if (!preview)', preview)
        self.assertIn('Petalを起動しています...', preview)
        self.assertIn(r'Local\\Petal-Launching', preview)

    def test_no_policy_or_profile_override(self):
        cmd = launcher_text(user_data_root='D:/data').lower()
        for forbidden in ('executionpolicy', 'bypass', 'user-data-dir', 'remote-debugging', 'notifyicon', 'resident('):
            self.assertNotIn(forbidden, cmd)


if __name__ == '__main__':
    unittest.main()
