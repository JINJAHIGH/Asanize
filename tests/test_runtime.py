import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch, MagicMock

from asanize import runtime


class RuntimeTests(unittest.TestCase):
    def test_waits_for_own_host_without_temp_extraction(self):
        child = MagicMock()
        child.__enter__.return_value = child
        payloads = []

        def spawn(command, **kwargs):
            payloads.append(Path(kwargs['env']['ASANIZE_PAYLOAD_DIR']))
            self.assertTrue(payloads[0].is_dir())
            self.assertEqual(command[0], 'own-host.exe')
            self.assertNotIn('shell', kwargs)
            self.assertEqual(kwargs['cwd'], payloads[0])
            child.wait.return_value = 7
            return child

        with patch.object(runtime, 'host_path', return_value=Path('own-host.exe')), patch.object(runtime.subprocess, 'Popen', side_effect=spawn):
            self.assertEqual(runtime.main(), 7)
        child.wait.assert_called_once()
        self.assertEqual(payloads, [Path('.')])

    def test_restart_runs_fresh_executable_only_after_host_exit(self):
        child = MagicMock()
        child.__enter__.return_value = child
        child.wait.return_value = runtime.RESTART_EXIT_CODE
        with patch.object(runtime.sys, 'frozen', True, create=True), \
             patch.object(runtime.sys, 'argv', ['Asanize.exe', '--test-mode']), \
             patch.object(runtime, 'host_path', return_value=Path('own-host.exe')), \
             patch.dict(os.environ, ASANIZE_READY_EVENT='old-ready'), \
             patch.object(runtime.subprocess, 'Popen', side_effect=[child, MagicMock()]) as spawn:
            self.assertEqual(runtime.main(), 0)
        child.wait.assert_called_once()
        host, restart = spawn.call_args_list
        self.assertEqual(host.kwargs['env']['ASANIZE_PAYLOAD_DIR'], '.')
        self.assertEqual(restart.args[0], [runtime.sys.executable, '--test-mode'])
        self.assertEqual(restart.kwargs['env']['PYINSTALLER_RESET_ENVIRONMENT'], '1')
        self.assertNotIn('ASANIZE_READY_EVENT', restart.kwargs['env'])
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

    def test_release_uses_published_launcher_without_another_ui_host(self):
        with tempfile.TemporaryDirectory() as directory, \
             patch.object(runtime.sys, 'frozen', True, create=True), \
             patch.object(runtime.sys, '_MEIPASS', directory, create=True), \
             patch.object(runtime.sys, 'argv', ['Asanize.exe']), \
             patch.object(runtime.subprocess, 'Popen') as spawn:
            paths = runtime.host_path().with_name('paths.public.json')
            paths.parent.mkdir()
            destination = Path(directory) / '配布 用'
            paths.write_text(json.dumps({'distributionFolder': str(destination)}))
            self.assertEqual(runtime.main(), 0)
            spawn.assert_called_once_with([str(destination / 'Asanize.exe')], cwd=destination,
                                          creationflags=runtime.subprocess.CREATE_NO_WINDOW)

    def test_development_update_uses_version_selector(self):
        child = MagicMock()
        child.__enter__.return_value = child
        child.wait.return_value = runtime.UPDATE_EXIT_CODE
        with tempfile.TemporaryDirectory() as directory, \
             patch.object(runtime.sys, 'frozen', True, create=True), \
             patch.object(runtime.sys, '_MEIPASS', directory, create=True), \
             patch.object(runtime.sys, 'argv', ['Asanize.exe']), \
             patch.dict(os.environ), \
             patch.object(runtime.subprocess, 'Popen', return_value=child) as spawn:
            paths = runtime.host_path().with_name('paths.public.json')
            paths.parent.mkdir()
            folder = Path(directory)
            paths.write_text(json.dumps({'distributionFolder': '', 'releaseFolder': directory}))
            for name in ('1.9.99', '1.10.4', '8.0.0.old', '999999999999.1.5'):
                (folder / f'Asanize_v{name}.exe').touch()
            (folder / 'Asanize_v6.0.0.exe').mkdir()
            self.assertEqual(runtime.main(), 0)
            child.wait.assert_called_once()
            self.assertEqual(spawn.call_args.args[0], [str(folder / 'Asanize_v1.10.4.exe')])

    def test_version_change_preserves_the_window_owners_for_each_build_mode(self):
        with tempfile.TemporaryDirectory() as directory, \
             patch.object(runtime.sys, 'frozen', True, create=True), \
             patch.object(runtime.sys, 'argv', ['Asanize.exe']), \
             patch.object(runtime.subprocess, 'Popen') as spawn:
            root = Path(directory).resolve()
            spawn.return_value.__enter__.return_value.wait.return_value = 0
            launcher = root / 'distribution' / 'Asanize.exe'
            for version in ('0.6.30', '0.6.31'):
                payload = root / f'Asanize_v{version}'
                with patch.object(runtime.sys, 'executable', str(root / 'Asanize.exe')), \
                     patch.object(runtime.sys, '_MEIPASS', str(payload), create=True):
                    paths = runtime.host_path().with_name('paths.public.json')
                    paths.parent.mkdir(parents=True)
                    for folder, expected in [('', root / 'Asanize.dev/Asanize.exe'), (str(launcher.parent), launcher)]:
                        paths.write_text(json.dumps({'distributionFolder': folder}))
                        self.assertEqual(runtime.main(), 0)
                        self.assertEqual(spawn.call_args.args[0], [str(expected)])
                        self.assertEqual(spawn.call_args.kwargs['cwd'], expected.parent)

    def test_frozen_host_path_does_not_depend_on_current_directory(self):
        with patch.object(runtime.sys, 'frozen', True, create=True), patch.object(runtime.sys, '_MEIPASS', 'C:/bundle', create=True):
            self.assertEqual(runtime.host_path(), Path('C:/bundle/native/Asanize.exe'))
