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
    paths = {'releaseFolder': 'releases', 'userDataRoot': 'D:/data'}
    sample = dict(paths, clientId='0000000000000000', clientSecret='YOUR_ASANA_CLIENT_SECRET')
    merged = dict(paths, clientId='12345678900001', clientSecret='OnlyATestSecret')

    def test_configuration_separates_private_settings_before_packaging(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'build-config.json'
            self.assertEqual(build.build_settings(path.parent), (release.DEFAULT_PATHS, False))
            path.write_text(json.dumps(dict(self.paths, sharedTemplates='old')), encoding='utf-8')
            self.assertEqual(build.build_settings(path.parent), (self.paths, False))
            path.write_text(json.dumps(self.merged), encoding='utf-8-sig')
            self.assertEqual(build.build_settings(path.parent), (self.paths, True))
            for extra in ['clientId', 'clientSecret', 'oauth']:
                path.write_text(json.dumps({**self.paths, extra: 'not-for-release'}), encoding='utf-8')
                with self.assertRaises(ValueError) as error:
                    build.build_settings(path.parent)
                self.assertNotIn('not-for-release', str(error.exception))

    def test_public_resource_and_launcher_exclude_credentials(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / 'petal/native').mkdir(parents=True)
            script = root / 'petal/release.py'
            shutil.copyfile(release.__file__, script)
            (root / 'petal/native/Launcher.cs').write_text('fixture')
            path = root / 'build-config.json'
            output = root / 'paths.public.json'
            path.write_text(json.dumps(self.merged), encoding='utf-8')
            cmd = [sys.executable, script, '--public-config', output]
            subprocess.run(cmd, check=True)
            self.assertEqual(json.loads(output.read_text(encoding='utf-8')), self.paths)
            with patch.object(release, 'ROOT', root):
                text = release.launcher_text()
                self.assertNotIn(self.merged['clientSecret'], text)
                self.assertNotIn(self.merged['clientId'], text)
            output.unlink()
            path.write_text('{"clientSecret":"OnlyATestSecret"', encoding='utf-8')
            result = subprocess.run(cmd, capture_output=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertNotIn(b'OnlyATestSecret', result.stdout + result.stderr)
            self.assertFalse(output.exists())

    def test_explicit_oauth_build_requires_real_values_even_with_a_sample_present(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / 'petal').mkdir()
            script = root / 'petal/release.py'
            shutil.copyfile(release.__file__, script)
            output = root / 'paths.public.json'
            (root / 'sample.build-config.json').write_text(json.dumps(self.sample))
            path = root / 'build-config.json'
            for config in [None, self.sample, self.paths, self.merged]:
                if config:
                    path.write_text(json.dumps(config))
                result = subprocess.run([sys.executable, script, '--public-config', output, '--require-oauth'],
                                        capture_output=True)
                self.assertNotIn(b'OnlyATestSecret', result.stdout + result.stderr)
                self.assertEqual(result.returncode == 0, config == self.merged)
                self.assertEqual(output.exists(), config == self.merged)
            self.assertEqual(json.loads(output.read_text(encoding='utf-8')), self.paths)

    def test_only_configured_release_embeds_client_without_passing_values_as_arguments(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(build, 'ROOT', Path(folder)), \
                patch.object(build, 'run') as run:
            (build.ROOT / 'sample.build-config.json').write_text(json.dumps(self.sample))
            path = build.ROOT / 'build-config.json'
            for index, config in enumerate([None, self.sample, self.paths, dict(self.paths, clientId='', clientSecret='')]):
                if config:
                    path.write_text(json.dumps(config))
                public, enabled = build.build_settings(build.ROOT)
                self.assertEqual(public, self.paths)
                stage = build.ROOT / str(index)
                stage.mkdir()
                build.build_native(stage, public, enabled)
                self.assertNotIn('-EmbedOAuth', run.call_args.args[0])
            path.write_text(json.dumps(self.merged))
            build.build_native(build.ROOT, *build.build_settings(build.ROOT))
            public = (build.ROOT / 'native/paths.public.json').read_text(encoding='utf-8')
            self.assertEqual(json.loads(public), self.paths)
            run.assert_called_with(['powershell', '-NoProfile', '-File',
                                    Path(folder) / 'scripts/build-webview2-prototype.ps1',
                                    '-OutputDirectory', Path(folder) / 'native', '-Prepared', '-EmbedOAuth'])

    @unittest.skipUnless(os.name == 'nt', 'Windows DPAPI')
    def test_current_user_dpapi_rotation_and_failure_does_not_leak_or_overwrite(self):
        script = Path(__file__).resolve().parents[1] / 'scripts/provision-oauth.ps1'
        with tempfile.TemporaryDirectory(prefix='Petal 試験 ') as folder:
            local = Path(folder)
            path = local / 'fixture.json'
            target = local / 'Petal/OAuth/client.bin'
            env = dict(os.environ, LOCALAPPDATA=folder)

            def register(data, success):
                path.write_text(data, encoding='utf-8-sig')
                result = subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-File',
                                         script, '-ConfigPath', path], env=env, capture_output=True)
                self.assertNotIn(b'OnlyATestSecret', result.stdout + result.stderr)
                self.assertEqual(result.returncode == 0, success, result.stderr)

            for value in ['OnlyATestSecret', 'OnlyATestSecret+new']:
                config = {'clientId': '123456', 'clientSecret': value}
                register(json.dumps({**self.paths, **config}), True)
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

            for invalid in [json.dumps(self.sample), '{"clientSecret":"OnlyATestSecret"', '{"clientId":"abc","clientSecret":"OnlyATestSecret"}',
                            '{"clientId":"123","clientSecret":""}']:
                register(invalid, False)
                self.assertEqual(target.read_bytes(), encrypted)
            self.assertEqual(list(target.parent.iterdir()), [target])
