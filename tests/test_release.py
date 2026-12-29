import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from asanize.release import ROOT, preview_text
from scripts.build import build_launcher, install_package


class LauncherTests(unittest.TestCase):
    def test_release_path_is_a_literal_utf8_resource(self):
        with tempfile.TemporaryDirectory() as stage, patch('scripts.build.run') as run:
            folder = ROOT / 'リリース & %TEMP% !'
            launcher = build_launcher(Path(stage), folder)
            self.assertEqual(launcher.name, 'AsanizeLauncher.exe')
            self.assertEqual(launcher.with_name('release.txt').read_bytes(), str(folder).encode('utf-8'))
            self.assertNotIn(str(folder), str(run.call_args))

    def test_existing_launcher_is_neither_rebuilt_nor_replaced(self):
        with tempfile.TemporaryDirectory(prefix='Asanize 試験 ') as root:
            stage = Path(root)
            delivery = stage / '日本語 空白 & % !'
            delivery.mkdir()
            launcher = delivery / 'Asanize.exe'
            launcher.write_bytes(b'keep')
            before = launcher.stat().st_mtime_ns
            versioned = stage / 'releases/Asanize_v1.2.3.exe'
            package = stage / 'new'
            native = package / versioned.stem / 'native'
            native.mkdir(parents=True)
            (native / 'Asanize.exe').write_bytes(b'app')
            (native / 'WebView2Loader.dll').write_bytes(b'loader')
            with patch('scripts.build.build_launcher') as compile_launcher:
                install_package(package, stage / 'dist', stage, (versioned, delivery))
                compile_launcher.assert_not_called()
            self.assertEqual(versioned.read_bytes(), b'app')
            self.assertEqual(launcher.read_bytes(), b'keep')
            self.assertEqual(launcher.stat().st_mtime_ns, before)
            self.assertEqual(list(delivery.iterdir()), [launcher])

    def test_legacy_preview_is_separate(self):
        preview = preview_text()
        self.assertIn('if (!preview)', preview)
        self.assertIn('Asanizeを起動しています...', preview)
        self.assertIn(r'Local\\Asanize-Launching', preview)

    def test_no_policy_or_profile_override(self):
        source = (ROOT / 'asanize/launcher/Program.cs').read_text(encoding='utf-8').lower()
        for forbidden in ('powershell', 'executionpolicy', 'bypass', 'user-data-dir', 'remote-debugging', 'notifyicon'):
            self.assertNotIn(forbidden, source)


if __name__ == '__main__':
    unittest.main()
