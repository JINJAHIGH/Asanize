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
from asanize import release


class OAuthBuildTests(unittest.TestCase):
    paths = {'releaseFolder': 'releases', 'distributionFolder': 'distribution', 'userDataRoot': 'D:/data', 'notificationWorkspaceId': ''}
    sample = dict(paths, clientId='0000000000000000', clientSecret='YOUR_ASANA_CLIENT_SECRET')
    merged = dict(paths, clientId='12345678900001', clientSecret='OnlyATestSecret')

    @staticmethod
    def source(values):
        return ''.join(f'{key} = {value!r}\n' for key, value in values.items())

    def test_configuration_requires_rename_in_both_modes(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(build, 'ROOT', Path(folder)):
            sample = build.ROOT / 'sample_asanize_config.py'
            sample.write_text(self.source(self.sample), encoding='utf-8')
            (build.ROOT / 'build-config.json').write_text(json.dumps(self.merged))
            for mode in ('development', 'release'):
                with self.assertRaisesRegex(ValueError, 'sample_asanize_config.py .*asanize_config.py .*名前変更'):
                    build.build(mode)
            self.assertFalse((build.ROOT / 'build').exists())
            sample.rename(build.ROOT / 'asanize_config.py')
            self.assertEqual(build.build_settings(build.ROOT), (self.paths, None))
            (build.ROOT / 'asanize_config.py').write_text(self.source({'releaseFolder': 'releases', 'userDataRoot': 'D:/data'}))
            self.assertEqual(build.build_settings(build.ROOT), (self.paths, None))

    def test_notification_workspace_is_an_optional_numeric_string(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            path = root / 'asanize_config.py'
            for value in ('1234567890123456789', '', '0', ' 123', '１２３', '12/34', '1' * 65):
                path.write_text(self.source(dict(self.paths, notificationWorkspaceId=value)), encoding='utf-8')
                if value in ('1234567890123456789', ''):
                    self.assertEqual(build.build_settings(root)[0]['notificationWorkspaceId'], value)
                else:
                    with self.assertRaisesRegex(ValueError, 'notificationWorkspaceId'):
                        build.build_settings(root)

    def test_configuration_does_not_execute_code_or_echo_values(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'asanize_config.py'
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
            (root / 'asanize/native').mkdir(parents=True)
            script = root / 'asanize/release.py'
            shutil.copyfile(release.__file__, script)
            shutil.copyfile(Path(release.__file__).with_name('__init__.py'), script.with_name('__init__.py'))
            path = root / 'asanize_config.py'
            output = root / 'paths.public.json'
            path.write_text(self.source(self.merged), encoding='utf-8-sig')
            cmd = [sys.executable, script, '--public-config', output]
            subprocess.run(cmd, check=True)
            self.assertEqual(json.loads(output.read_text(encoding='utf-8')), dict(self.paths, distributionFolder=''))
            with patch.object(build, 'run') as run:
                launcher = build.build_launcher(root, root / self.paths['releaseFolder'])
                inputs = str(run.call_args) + ''.join(p.read_text(encoding='utf-8') for p in launcher.parent.iterdir())
                self.assertNotIn(self.merged['clientSecret'], inputs)
                self.assertNotIn(self.merged['clientId'], inputs)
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
            path = root / 'asanize_config.py'
            private = native / 'oauth-client.json'
            for config in [self.sample, self.paths, dict(self.paths, clientId='', clientSecret='')]:
                path.write_text(self.source(config))
                with patch.object(build, 'run') as run:
                    build.build_native(root, *build.build_settings(root))
                    self.assertNotIn('-EmbedOAuth', run.call_args.args[0])
                self.assertFalse(private.exists())

            def failed_compiler(args, *, report=None):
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
    def test_provision_encrypted_rotation_without_plaintext_output(self):
        script = Path(__file__).resolve().parents[1] / 'scripts/provision-oauth.ps1'
        with tempfile.TemporaryDirectory(prefix='Asanize 試験 ') as folder:
            local = Path(folder)
            path = local / 'asanize_config.py'
            target = local / 'Asanize/OAuth/client.bin'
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
                self.assertGreater(len(encrypted), 0)
                if value.endswith('+new'):
                    self.assertNotEqual(previous, encrypted)
                previous = encrypted

            for invalid in [self.sample, {'clientSecret': 'OnlyATestSecret'},
                            {'clientId': 'abc', 'clientSecret': 'OnlyATestSecret'},
                            {'clientId': '123', 'clientSecret': ''}]:
                register(invalid, False)
                self.assertEqual(target.read_bytes(), encrypted)
            self.assertEqual(list(target.parent.iterdir()), [target])
