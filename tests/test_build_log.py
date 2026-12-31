import contextlib
import io
import os
from pathlib import Path
import re
import sys
import tempfile
import unittest
from unittest.mock import patch

from asanize import runtime
from scripts import build
from scripts.build_log import BuildReport, duration


class BuildLogTests(unittest.TestCase):
    def setUp(self):
        self.output = self.enterContext(contextlib.redirect_stdout(io.StringIO()))
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.path = self.root / 'test.log'
        stream = self.enterContext(self.path.open('w', encoding='utf-8', buffering=1))
        self.report = BuildReport(log=stream)

    def test_durations(self):
        self.assertEqual(duration(0.0999), '0.1秒未満')
        self.assertEqual(duration(0.1), '0.1秒')
        self.assertEqual(duration(59.99), '1分 0.0秒')
        self.assertEqual(duration(72.345), '1分 12.3秒')

    def test_oauth_configuration_does_not_warn_on_success(self):
        self.report.secrets = ('test-client', 'test-secret')
        self.report.start(97, '成果物の配置')
        self.report.result(self.root, 0, 1.2, {})
        for text in (self.output.getvalue(), self.path.read_text(encoding='utf-8')):
            self.assertIn('ビルド完了', text)
            self.assertNotIn('警告', text)
            self.assertNotIn('OAuth', text)

    def test_streams_keep_order_without_repeating_or_leaking(self):
        child = self.root / 'fixture.py'
        child.write_text(r'''
import sys
print('1 INFO: Analyzing modules for base_library.zip')
print('2 INFO: Analyzing modules for base_library.zip')
print('3 INFO: Looking for dynamic libraries')
print('4 INFO: Analyzing modules for base_library.zip')
print('\033[33mWARNING: test warning\033[0m', file=sys.stderr)
print('Authorization: Bearer abc-123')
print('https://user:pass@localhost/file?token=sample')
print('raw: ' + sys.argv[1])
print('x' * 100000, file=sys.stderr)
print('日本語出力')
''', encoding='utf-8')
        self.report.secrets = ('secret-value',)
        self.report.command([sys.executable, '-u', str(child), 'secret-value'], cwd=self.root,
                            env=dict(os.environ, PYTHONIOENCODING='utf-8'), stages=build.FREEZE_STAGES)
        self.report.finish()
        screen = self.output.getvalue()
        log = self.path.read_text(encoding='utf-8')
        self.assertEqual(re.findall(r'(\d+)%', screen), ['40', '68'])
        self.assertIn('警告', screen)
        self.assertIn('日本語出力', log)
        self.assertNotIn('日本語出力', screen)
        self.assertIn('x' * 100000, log)
        self.assertIn('実行  ', log)
        self.assertIn('DLL の収集', log)
        self.assertIn('秒', log)
        for needle in ('secret-value', 'user:pass', 'abc-123', 'sample', '\033'):
            self.assertNotIn(needle, log + screen)

    def test_failed_command_names_the_stage_and_cause(self):
        def fail(mode, report):
            report.start(15, 'ホストの生成')
            report.command([sys.executable, '-c', "raise ValueError('compiler stopped')"], cwd=self.root, env=os.environ)

        with patch.object(build, 'build', fail):
            self.assertEqual(build.execute('release', self.report), 1)
        for text in (self.output.getvalue(), self.path.read_text(encoding='utf-8')):
            self.assertIn('ビルド失敗', text)
            self.assertIn('ホストの生成', text)
            self.assertIn('compiler stopped', text)
            self.assertNotIn('100%', text)

    def test_cancellation_never_completes_or_displays_stale_artifacts(self):
        with patch.object(build, 'choose_mode', side_effect=KeyboardInterrupt):
            self.assertEqual(build.execute(None, self.report), 130)
        text = self.output.getvalue()
        self.assertIn('ビルド中止', text)
        self.assertNotIn('100%', text)
        self.assertNotIn('Asanize.exe', text)

    def test_corrupt_payload_stops_before_installation(self):
        with patch.object(build, 'ROOT', self.root), \
                patch.object(build, 'build_settings', return_value=({}, None)), \
                patch.object(build, 'ensure_build_dependencies'), \
                patch.object(build, 'build_native'), patch.object(build, 'freeze'), \
                patch.object(build, 'assemble'), patch.object(build, 'install_package') as install:
            self.assertEqual(build.execute('development', self.report), 1)
        install.assert_not_called()
        self.assertFalse((self.root / build.STAGING).exists())
        self.assertIn('EXE の起動と同梱物の検証', self.output.getvalue())

    def test_frozen_check_does_not_launch_a_window(self):
        internal = self.root / f'Asanize_v{build.__version__}'
        host = internal / 'native/Asanize.exe'
        host.parent.mkdir(parents=True)
        with patch.object(sys, 'frozen', True, create=True), patch.object(sys, '_MEIPASS', str(internal), create=True), \
                patch.object(sys, 'executable', str(self.root / 'Asanize.exe')), \
                patch.object(sys, 'argv', ['Asanize.exe', '--check-build']), patch('subprocess.Popen') as launch:
            self.assertEqual(runtime.main(), 1)
            host.touch()
            self.assertEqual(runtime.main(), 0)
            launch.assert_not_called()
