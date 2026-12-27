import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from scripts import build


class OAuthBuildTests(unittest.TestCase):
    def test_public_configuration_rejects_oauth_fields_before_packaging(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(build, 'ROOT', Path(folder)):
            config = {'sharedTemplates': 'templates', 'releaseFolder': 'releases', 'userDataRoot': 'D:/data'}
            path = Path(folder) / 'build-config.json'
            path.write_text(json.dumps(config), encoding='utf-8-sig')
            self.assertEqual(build.public_config(), config)
            for extra in ['clientId', 'clientSecret', 'oauth']:
                path.write_text(json.dumps({**config, extra: 'not-for-release'}), encoding='utf-8')
                with self.assertRaises(ValueError) as error:
                    build.public_config()
                self.assertNotIn('not-for-release', str(error.exception))

    def test_registration_is_optional_and_never_passes_values_as_arguments(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(build, 'ROOT', Path(folder)), \
                patch.object(build, 'run') as run:
            build.provision_oauth()
            run.assert_not_called()
            (Path(folder) / 'build-config.local.json').write_text('private-fixture', encoding='utf-8')
            build.provision_oauth()
            run.assert_called_once_with(['powershell', '-NoProfile', '-NonInteractive', '-File',
                                         Path(folder) / 'scripts/provision-oauth.ps1'])

    @unittest.skipUnless(os.name == 'nt', 'Windows DPAPI')
    def test_current_user_dpapi_rotation_and_failure_does_not_leak_or_overwrite(self):
        script = Path(__file__).resolve().parents[1] / 'scripts/provision-oauth.ps1'
        with tempfile.TemporaryDirectory(prefix='Asana 試験 ') as folder:
            local = Path(folder)
            path = local / 'fixture.json'
            target = local / 'Asana-WA/OAuth/client.bin'
            env = dict(os.environ, LOCALAPPDATA=folder)

            def register(data, success):
                path.write_text(data, encoding='utf-8-sig')
                result = subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-File',
                                         script, '-ConfigPath', path], env=env, capture_output=True)
                self.assertNotIn(b'OnlyATestSecret', result.stdout + result.stderr)
                self.assertEqual(result.returncode == 0, success, result.stderr)

            for value in ['OnlyATestSecret', 'OnlyATestSecret+new']:
                config = {'clientId': '123456', 'clientSecret': value}
                register(json.dumps(config), True)
                encrypted = target.read_bytes()
                self.assertNotIn(value.encode(), encrypted)
                read = subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-Command', """
                    $ErrorActionPreference = 'Stop'
                    Add-Type -AssemblyName System.Security
                    $bytes = [IO.File]::ReadAllBytes((Join-Path $env:LOCALAPPDATA 'Asana-WA/OAuth/client.bin'))
                    $plain = [Security.Cryptography.ProtectedData]::Unprotect($bytes, $null, 'CurrentUser')
                    [Text.Encoding]::UTF8.GetString($plain)
                """], env=env, capture_output=True, check=True)
                self.assertEqual(json.loads(read.stdout), config)

            for invalid in ['{"clientSecret":"OnlyATestSecret"', '{"clientId":"abc","clientSecret":"OnlyATestSecret"}',
                            '{"clientId":"123","clientSecret":""}']:
                register(invalid, False)
                self.assertEqual(target.read_bytes(), encrypted)
            self.assertEqual(list(target.parent.iterdir()), [target])
