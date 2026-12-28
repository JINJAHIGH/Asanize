import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch, MagicMock

from petal import runtime


class RuntimeTests(unittest.TestCase):
    def test_waits_for_own_host_and_cleans_payload_after_exit(self):
        child = MagicMock()
        child.__enter__.return_value = child
        payloads = []

        def spawn(command, **kwargs):
            payloads.append(Path(kwargs['env']['PETAL_PAYLOAD_DIR']))
            self.assertTrue(payloads[0].is_dir())
            self.assertEqual(command[0], 'own-host.exe')
            self.assertNotIn('shell', kwargs)
            (payloads[0] / 'WebView2Loader.dll').write_bytes(b'fixture')
            child.wait.return_value = 7
            return child

        with patch.object(runtime, 'host_path', return_value=Path('own-host.exe')), patch.object(runtime.subprocess, 'Popen', side_effect=spawn):
            self.assertEqual(runtime.main(), 7)
        child.wait.assert_called_once()
        self.assertFalse(payloads[0].exists())

    def test_restart_runs_fresh_executable_only_after_host_exit(self):
        child = MagicMock()
        child.__enter__.return_value = child
        child.wait.return_value = runtime.RESTART_EXIT_CODE
        with patch.object(runtime.sys, 'frozen', True, create=True), \
             patch.object(runtime.sys, 'argv', ['Petal.exe', '--test-mode']), \
             patch.object(runtime, 'host_path', return_value=Path('own-host.exe')), \
             patch.dict(os.environ, PETAL_READY_EVENT='old-ready'), \
             patch.object(runtime.subprocess, 'Popen', side_effect=[child, MagicMock()]) as spawn:
            self.assertEqual(runtime.main(), 0)
        child.wait.assert_called_once()
        host, restart = spawn.call_args_list
        self.assertFalse(Path(host.kwargs['env']['PETAL_PAYLOAD_DIR']).exists())
        self.assertEqual(restart.args[0], [runtime.sys.executable, '--test-mode'])
        self.assertEqual(restart.kwargs['env']['PYINSTALLER_RESET_ENVIRONMENT'], '1')
        self.assertNotIn('PETAL_READY_EVENT', restart.kwargs['env'])
        self.assertNotIn('shell', restart.kwargs)

    def test_start_failure_reports_error_and_returns_failure(self):
        with patch.object(runtime.subprocess, 'Popen', side_effect=OSError), patch.object(runtime, 'failure') as notify:
            self.assertEqual(runtime.main(), 1)
            notify.assert_called_once()

    def test_host_failure_keeps_windows_error_code_without_private_path(self):
        for code in (5, 1260, 112, 2):
            error = OSError('private-path')
            error.winerror = code
            with patch.object(runtime.subprocess, 'Popen', side_effect=error), patch.object(runtime, 'failure') as notify:
                self.assertEqual(runtime.main(), 1)
                message = notify.call_args.args[0]
                self.assertIn(f'WinError {code}', message)
                self.assertIn('UIホスト', message)
                self.assertNotIn('private-path', message)

    def test_release_restart_uses_published_launcher_after_host_exit(self):
        child = MagicMock()
        child.__enter__.return_value = child
        child.wait.return_value = runtime.RESTART_EXIT_CODE
        with tempfile.TemporaryDirectory() as directory, \
             patch.object(runtime.sys, 'frozen', True, create=True), \
             patch.object(runtime.sys, '_MEIPASS', directory, create=True), \
             patch.object(runtime.sys, 'argv', ['Petal_v1.0.0.exe']), \
             patch.dict(os.environ, PETAL_READY_EVENT='old-ready'), \
             patch.object(os, 'startfile', create=True) as launch, \
             patch.object(runtime.subprocess, 'Popen', return_value=child) as spawn:
            paths = runtime.host_path().with_name('paths.public.json')
            paths.parent.mkdir()
            destination = Path(directory) / '配布 用'
            paths.write_text(json.dumps({'distributionFolder': str(destination)}))
            self.assertEqual(runtime.main(), 0)
            child.wait.assert_called_once()
            spawn.assert_called_once()
            launch.assert_called_once_with(destination / 'Petal_START.cmd', cwd=os.environ['SystemRoot'], show_cmd=0)
            self.assertEqual(os.environ['PYINSTALLER_RESET_ENVIRONMENT'], '1')
            self.assertNotIn('PETAL_READY_EVENT', os.environ)

    def test_frozen_host_path_does_not_depend_on_current_directory(self):
        with patch.object(runtime.sys, 'frozen', True, create=True), patch.object(runtime.sys, '_MEIPASS', 'C:/bundle', create=True):
            self.assertEqual(runtime.host_path(), Path('C:/bundle/native/Petal.exe'))
