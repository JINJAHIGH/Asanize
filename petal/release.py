"""Potion由来の自己完結CMD。実設定を参照せず描画コードを同梱する。"""
import base64
import json
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_PATHS = {'releaseFolder': 'releases', 'userDataRoot': r'D:\Petal\Users'}


def build_settings(root):
    """Return path settings and whether the release should embed the OAuth client."""
    path = root / 'build-config.json'
    sample = not path.exists()
    if sample:
        path = root / 'sample.build-config.json'
        if not path.exists():
            return DEFAULT_PATHS.copy(), False
    try:
        config = json.loads(path.read_text(encoding='utf-8-sig'))
    except (ValueError, OSError):
        raise ValueError(f'{path.name} をUTF-8形式のJSONファイルとして読み込めません。') from None
    # Older configurations specify a separate location for shared templates.
    if isinstance(config, dict):
        config.pop('sharedTemplates', None)
    keys = set(DEFAULT_PATHS)
    if not isinstance(config, dict) or config.keys() not in (keys, keys | {'clientId', 'clientSecret'}):
        raise ValueError(f'{path.name} の項目を sample.build-config.json に合わせてください。')
    if not all(isinstance(config[key], str) and config[key].strip() for key in DEFAULT_PATHS):
        raise ValueError('保存先にはフォルダーのパスを指定してください。')
    paths = {key: config[key] for key in DEFAULT_PATHS}
    if sample or 'clientId' not in config:
        return paths, False
    client, secret = config['clientId'], config['clientSecret']
    if (client, secret) in (('', ''), ('0000000000000000', 'YOUR_ASANA_CLIENT_SECRET')):
        return paths, False
    if not (isinstance(client, str) and isinstance(secret, str) and client.isascii() and
            client.isdigit() and len(client) <= 64 and client.strip('0') and
            secret != 'YOUR_ASANA_CLIENT_SECRET' and 1 <= len(secret) <= 1024 and
            all('!' <= c <= '~' for c in secret)):
        raise ValueError('build-config.json の clientId と clientSecret を両方設定してください。')
    return paths, True


def launcher_text(preview=False, preview_logo=None, user_data_root=None):
    source = (ROOT / 'petal/native/Launcher.cs').read_text(encoding='utf-8-sig')
    logo = Path(preview_logo) if preview and preview_logo else ROOT / 'assets/petal.png'
    png = base64.b64encode(logo.read_bytes()).decode('ascii') if logo.is_file() else ''
    # A preview or standalone launcher can be built before the first native build.
    artwork = ROOT / 'assets/petal.png'
    icon = ROOT / 'assets/petal.ico'
    generator = ROOT / 'scripts/build-icons.ps1'
    if artwork.is_file() and (not icon.is_file() or
                              icon.stat().st_mtime_ns < max(artwork.stat().st_mtime_ns, generator.stat().st_mtime_ns)):
        subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-File', generator], check=True)
    ico = base64.b64encode(icon.read_bytes()).decode('ascii') if icon.is_file() else ''
    # パスをPowerShellのコード文字列に展開しない。UNCでも作業フォルダ変更は不要。
    header = '''@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul
set "PETAL_LAUNCHER=%~f0"
set "PETAL_TARGET=%~dp0Petal.exe"
start "" "%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe" -NoLogo -NoProfile -NonInteractive -STA -WindowStyle Hidden -Command "try { $s=[IO.File]::ReadAllText($env:PETAL_LAUNCHER,[Text.Encoding]::UTF8); & ([scriptblock]::Create(($s -split '(?m)^# PETAL-SCRIPT\\r?$',2)[1])) } catch { Add-Type -AssemblyName System.Windows.Forms; [void][Windows.Forms.MessageBox]::Show('起動演出を開始できません。PowerShell・Add-Typeの利用可否を管理担当者に確認するか、EXEを直接起動してください。','Petal') }"
exit /b
# PETAL-SCRIPT
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type -ReferencedAssemblies System.Windows.Forms,System.Drawing,System.Core -TypeDefinition @'
'''
    if not preview and user_data_root is None:
        user_data_root = build_settings(ROOT)[0]['userDataRoot']
    root = base64.b64encode((user_data_root or '').encode('utf-8')).decode('ascii')
    # Preview never opens a settings file. Keep the configured path out of executable code.
    before = """$skipIntro = 0
if (-not (__PREVIEW__)) {
    try {
        $root = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__ROOT__'))
        $file = [IO.Path]::Combine($root, [Environment]::UserName, 'Settings', 'settings.json')
        if ([IO.File]::Exists($file)) {
            $settings = [IO.File]::ReadAllText($file, [Text.Encoding]::UTF8) | ConvertFrom-Json
            if ($settings.animations -is [bool] -and !$settings.animations) { $skipIntro = 1 }
        }
    } catch { }
}
if ($skipIntro) {
    [void][Diagnostics.Process]::Start($env:PETAL_TARGET)
    return
}
""".replace('__PREVIEW__', '$' + str(preview).lower()).replace('__ROOT__', root)
    header = header.replace('Add-Type -ReferencedAssemblies', before + 'Add-Type -ReferencedAssemblies')
    return (header + source + "\n'@\n" +
            f"[Launcher]::IconBytes=[Convert]::FromBase64String('{ico}')\n" +
            f"[Launcher]::Launch($env:PETAL_TARGET,[Convert]::FromBase64String('{png}'),${str(preview).lower()})\n").replace('\n', '\r\n')


def write_launcher(folder, user_data_root=None):
    folder.mkdir(parents=True, exist_ok=True)
    (folder / 'Petal_START.cmd').write_bytes(launcher_text(user_data_root=user_data_root).encode('utf-8'))
    notice = ROOT / 'licenses/animation-NOTICE.txt'
    if notice.is_file():
        (folder / 'Petal_START.NOTICE.txt').write_bytes(notice.read_bytes())


if __name__ == '__main__':
    import sys
    if sys.argv[1:2] == ['--public-config']:
        public, enabled = build_settings(ROOT)
        if '--require-oauth' in sys.argv and not enabled:
            raise SystemExit('OAuthクライアント情報が未設定です。')
        Path(sys.argv[2]).write_text(json.dumps(public, ensure_ascii=False), encoding='utf-8')
    elif '--preview' in sys.argv:
        folder = ROOT / 'build'
        folder.mkdir(exist_ok=True)
        (folder / 'Petal_PREVIEW.cmd').write_bytes(launcher_text(True).encode('utf-8'))
    else:
        write_launcher(ROOT / 'dist')
