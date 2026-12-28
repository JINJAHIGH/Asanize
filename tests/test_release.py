from asanize import __version__
import tempfile
import unittest
from pathlib import Path
from asanize.release import ROOT, launcher_text, write_launcher


class LauncherTests(unittest.TestCase):
    def test_distribution_launcher_calls_published_exe_directly(self):
        folder = ROOT / 'リリース & %TEMP% !'
        cmd = launcher_text(release_folder=folder)
        target = str(folder / f'Asanize_v{__version__}.exe').replace('%', '%%')
        self.assertEqual(cmd.splitlines(), ['@echo off', 'setlocal DisableDelayedExpansion',
                                            'chcp 65001 >nul', f'start "" "{target}"'])

    def test_portable_package_and_notice(self):
        with tempfile.TemporaryDirectory(prefix='Asanize 試験 ') as root:
            folder = Path(root) / '日本語 空白 & % !'
            write_launcher(folder, 'D:/data')
            cmd = (folder / 'Asanize_START.cmd').read_bytes()
            self.assertIn(b'%~dp0Asanize.exe', cmd)
            self.assertNotIn(str(folder).encode('utf-8'), cmd)
            self.assertNotIn(b'\r\r\n', cmd)
            output = folder / 'Asanize_START.NOTICE.txt'
            if not (ROOT / 'licenses/animation-NOTICE.txt').is_file():
                self.assertFalse(output.exists())
                return
            notice = output.read_text(encoding='utf-8')
            self.assertIn('Apache License', notice)
            self.assertIn('MIT License', notice)
            self.assertIn('OpenAI', notice)

    def test_legacy_preview_is_separate(self):
        production, preview = launcher_text(user_data_root=''), launcher_text(True)
        self.assertNotIn('powershell', production.lower())
        self.assertIn('if (!preview)', preview)
        self.assertIn('Asanizeを起動しています...', preview)
        self.assertIn(r'Local\\Asanize-Launching', preview)

    def test_no_policy_or_profile_override(self):
        cmd = launcher_text(user_data_root='D:/data').lower()
        for forbidden in ('executionpolicy', 'bypass', 'user-data-dir', 'remote-debugging', 'notifyicon', 'resident('):
            self.assertNotIn(forbidden, cmd)


if __name__ == '__main__':
    unittest.main()
