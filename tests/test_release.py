import os
import subprocess
import tempfile
import unittest
from pathlib import Path
from petal.release import ROOT, launcher_text, write_launcher


class LauncherTests(unittest.TestCase):
    @unittest.skipUnless(os.name == 'nt', 'Windows PowerShell が必要です')
    def test_distribution_launcher_selects_highest_release_at_startup(self):
        with tempfile.TemporaryDirectory(prefix='Petal 配布 ') as root:
            releases = Path(root) / 'リリース & % ! [abc] $'
            releases.mkdir()
            cmd = launcher_text(user_data_root='', release_folder=releases)
            self.assertNotIn('%~dp0Petal.exe', cmd)
            self.assertNotIn(str(releases), cmd)
            self.assertIn('[Launcher]::DisplayVersion = $latest.ToString()', cmd)
            for name in ('Petal_v1.9.99.exe', 'Petal_v1.10.4.exe', 'Petal_v9.0.0.zip',
                         'Petal_v8.0.0.old.exe', 'Other_v7.0.0.exe', 'Petal_v999999999999.1.5.exe'):
                (releases / name).touch()
            (releases / 'Petal_v6.0.0.exe').mkdir()
            # 生成したスクリプトの選択部分だけを実行し、設定の読み込みやEXE起動は行わない。
            script = cmd[cmd.index('$releases = '):cmd.index('$skipIntro = 0')]
            script += '[IO.Path]::GetFileName($env:PETAL_TARGET); $latest.ToString()'
            result = subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-Command', script],
                                    capture_output=True, check=True, timeout=10)
            self.assertEqual(result.stdout.splitlines(), [b'Petal_v1.10.4.exe', b'1.10.4'])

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
