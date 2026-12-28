import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from scripts import build
from petal import release


class OAuthBuildTests(unittest.TestCase):
    paths = {'releaseFolder': 'releases', 'distributionFolder': 'distribution', 'userDataRoot': 'D:/data', 'notificationWorkspaceId': ''}
    sample = dict(paths, clientId='0000000000000000', clientSecret='YOUR_ASANA_CLIENT_SECRET')
    merged = dict(paths, clientId='12345678900001', clientSecret='OnlyATestSecret')

    @staticmethod
    def source(values):
        return ''.join(f'{key} = {value!r}\n' for key, value in values.items())

    def test_configuration_requires_rename_in_both_modes(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(build, 'ROOT', Path(folder)):
            sample = build.ROOT / 'sanple_petal_config.py'
            sample.write_text(self.source(self.sample), encoding='utf-8')
            (build.ROOT / 'build-config.json').write_text(json.dumps(self.merged))
            for mode in ('development', 'release'):
                with self.assertRaisesRegex(ValueError, 'sanple_petal_config.py .*petal_config.py .*名前変更'):
                    build.build(mode)
            self.assertFalse((build.ROOT / 'build').exists())
            sample.rename(build.ROOT / 'petal_config.py')
            self.assertEqual(build.build_settings(build.ROOT), (self.paths, None))
            (build.ROOT / 'petal_config.py').write_text(self.source({'releaseFolder': 'releases', 'userDataRoot': 'D:/data'}))
            self.assertEqual(build.build_settings(build.ROOT), (self.paths, None))

    def test_notification_workspace_is_an_optional_numeric_string(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            path = root / 'petal_config.py'
            for value in ('1234567890123456789', '', '0', ' 123', '１２３', '12/34', '1' * 65):
                path.write_text(self.source(dict(self.paths, notificationWorkspaceId=value)), encoding='utf-8')
                if value in ('1234567890123456789', ''):
                    self.assertEqual(build.build_settings(root)[0]['notificationWorkspaceId'], value)
                else:
                    with self.assertRaisesRegex(ValueError, 'notificationWorkspaceId'):
                        build.build_settings(root)

    def test_configuration_does_not_execute_code_or_echo_values(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'petal_config.py'
            marker = Path(folder) / 'bad'
            for invalid in [f'open({str(marker)!r}, "w")', 'clientId = "123"', 'clientSecret = "OnlyATestSecret',
                            'oauth = "OnlyATestSecret"', 'releaseFolder = "duplicate"']:
                path.write_text(self.source(self.paths) + invalid, encoding='utf-8')
                with self.assertRaises(ValueError) as error:
                    build.build_settings(path.parent)
                self.assertNotIn('OnlyATestSecret', str(error.exception))
                self.assertFalse(marker.exists())

    def test_public_resource_and_launcher_exclude_credentials(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / 'petal/native').mkdir(parents=True)
            script = root / 'petal/release.py'
            shutil.copyfile(release.__file__, script)
            shutil.copyfile(Path(release.__file__).with_name('__init__.py'), script.with_name('__init__.py'))
            (root / 'petal/native/Launcher.cs').write_text('fixture')
            path = root / 'petal_config.py'
            output = root / 'paths.public.json'
            path.write_text(self.source(self.merged), encoding='utf-8-sig')
            cmd = [sys.executable, script, '--public-config', output]
            subprocess.run(cmd, check=True)
            self.assertEqual(json.loads(output.read_text(encoding='utf-8')), dict(self.paths, distributionFolder=''))
            with patch.object(release, 'ROOT', root):
                text = release.launcher_text()
                self.assertNotIn(self.merged['clientSecret'], text)
                self.assertNotIn(self.merged['clientId'], text)
            output.unlink()
            path.write_text('clientSecret = "OnlyATestSecret', encoding='utf-8')
            result = subprocess.run(cmd, capture_output=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertNotIn(b'OnlyATestSecret', result.stdout + result.stderr)
            self.assertFalse(output.exists())

    def test_private_resource_is_separate_and_deleted_even_on_failure(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            native = root / 'native'
            native.mkdir()
            path = root / 'petal_config.py'
            private = native / 'oauth-client.json'
            for config in [self.sample, self.paths, dict(self.paths, clientId='', clientSecret='')]:
                path.write_text(self.source(config))
                with patch.object(build, 'run') as run:
                    build.build_native(root, *build.build_settings(root))
                    self.assertNotIn('-EmbedOAuth', run.call_args.args[0])
                self.assertFalse(private.exists())

            def failed_compiler(args):
                self.assertIn('-EmbedOAuth', args)
                self.assertNotIn('OnlyATestSecret', str(args))
                self.assertEqual(json.loads((native / 'paths.public.json').read_text()), self.paths)
                self.assertEqual(json.loads(private.read_text()), {k: self.merged[k] for k in ('clientId', 'clientSecret')})
                raise OSError('simulated compile failure')

            path.write_text(self.source(self.merged))
            with patch.object(build, 'run', failed_compiler), self.assertRaises(OSError):
                build.build_native(root, *build.build_settings(root))
            self.assertFalse(private.exists())

    @unittest.skipUnless(os.name == 'nt', 'Windows DPAPI')
    def test_current_user_dpapi_rotation_and_failure_does_not_leak_or_overwrite(self):
        script = Path(__file__).resolve().parents[1] / 'scripts/provision-oauth.ps1'
        with tempfile.TemporaryDirectory(prefix='Petal 試験 ') as folder:
            local = Path(folder)
            path = local / 'petal_config.py'
            target = local / 'Petal/OAuth/client.bin'
            env = dict(os.environ, LOCALAPPDATA=folder)

            def register(config, success):
                data = self.source({**self.paths, **config})
                path.write_text(data, encoding='utf-8-sig')
                result = subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-File',
                                         script, '-ConfigPath', path], env=env, capture_output=True)
                self.assertNotIn(b'OnlyATestSecret', result.stdout + result.stderr)
                self.assertEqual(result.returncode == 0, success, result.stderr)

            for value in ['OnlyATestSecret', 'OnlyATestSecret+new']:
                config = {'clientId': '123456', 'clientSecret': value}
                register(config, True)
                encrypted = target.read_bytes()
                self.assertNotIn(value.encode(), encrypted)
                read = subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-Command', """
                    $ErrorActionPreference = 'Stop'
                    Add-Type -AssemblyName System.Security
                    $bytes = [IO.File]::ReadAllBytes((Join-Path $env:LOCALAPPDATA 'Petal/OAuth/client.bin'))
                    $plain = [Security.Cryptography.ProtectedData]::Unprotect($bytes, $null, 'CurrentUser')
                    [Text.Encoding]::UTF8.GetString($plain)
                """], env=env, capture_output=True, check=True)
                self.assertEqual(json.loads(read.stdout), config)

            for invalid in [self.sample, {'clientSecret': 'OnlyATestSecret'},
                            {'clientId': 'abc', 'clientSecret': 'OnlyATestSecret'},
                            {'clientId': '123', 'clientSecret': ''}]:
                register(invalid, False)
                self.assertEqual(target.read_bytes(), encrypted)
            self.assertEqual(list(target.parent.iterdir()), [target])
