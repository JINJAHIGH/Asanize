import os
import subprocess
import tempfile
import unittest
from pathlib import Path
from asanize.release import ROOT, launcher_text, write_launcher


class LauncherTests(unittest.TestCase):
    @unittest.skipUnless(os.name == 'nt', 'Windows PowerShell が必要です')
    def test_distribution_launcher_selects_highest_release_at_startup(self):
        with tempfile.TemporaryDirectory(prefix='Asanize 配布 ') as root:
            releases = Path(root) / 'リリース & % ! [abc] $'
            releases.mkdir()
            cmd = launcher_text(user_data_root='', release_folder=releases)
            self.assertNotIn('%~dp0Asanize.exe', cmd)
            self.assertNotIn(str(releases), cmd)
            self.assertNotIn('Add-Type -ReferencedAssemblies', cmd)
            for name in ('Asanize_v1.9.99.exe', 'Asanize_v1.10.4.exe', 'Asanize_v9.0.0.zip',
                         'Asanize_v8.0.0.old.exe', 'Other_v7.0.0.exe', 'Asanize_v999999999999.1.5.exe'):
                (releases / name).touch()
            (releases / 'Asanize_v6.0.0.exe').mkdir()
            # 生成したスクリプトの選択部分だけを実行し、設定の読み込みやEXE起動は行わない。
            script = cmd[cmd.index('$releases = '):cmd.index('[void][Diagnostics.Process]')]
            script += '[IO.Path]::GetFileName($env:ASANIZE_TARGET); $latest.ToString()'
            result = subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-Command', script],
                                    capture_output=True, check=True, timeout=10)
            self.assertEqual(result.stdout.splitlines(), [b'Asanize_v1.10.4.exe', b'1.10.4'])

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
