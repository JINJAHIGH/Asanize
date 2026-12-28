"""ビルド用の設定読み込みと自己完結型ランチャーの生成。"""
import ast
import base64
import json
from pathlib import Path
import subprocess
import sys
import warnings

ROOT = Path(__file__).resolve().parents[1]
if __name__ == '__main__':
    sys.path.insert(0, str(ROOT))
from asanize import __version__

PATH_KEYS = ('releaseFolder', 'distributionFolder', 'userDataRoot')
CONFIG_NAME = 'asanize_config.py'
SAMPLE_NAME = 'sample_asanize_config.py'


def read_config(path):
    """Accept string assignments only. Never execute a shared configuration."""
    if path.name != CONFIG_NAME or not path.is_file():
        raise ValueError(f'{SAMPLE_NAME} を {CONFIG_NAME} に名前変更してから、再度ビルドしてください。')
    try:
        with warnings.catch_warnings():
            warnings.simplefilter('error', SyntaxWarning)
            tree = ast.parse(path.read_text(encoding='utf-8-sig'))
    except (SyntaxError, ValueError, OSError):
        raise ValueError(f'{CONFIG_NAME} の文字コード（UTF-8）と引用符を確認してください。パスは r"..." で囲んでください。') from None
    values = {}
    for statement in tree.body:
        match statement:
            case ast.Assign(targets=[ast.Name(id=name)], value=ast.Constant(value=str(value))) if name not in values:
                values[name] = value
            case _:
                raise ValueError(f'{CONFIG_NAME} の {statement.lineno} 行目を確認してください。各項目に文字列を1回だけ代入できます。')
    # Keep existing 0.6.13 configurations usable without changing credentials.
    values.setdefault('distributionFolder', 'distribution')
    workspace = values.pop('notificationWorkspaceId', '')
    if workspace and not (workspace.isascii() and workspace.isdigit() and len(workspace) <= 64 and workspace[0] != '0'):
        raise ValueError(f'{CONFIG_NAME} の notificationWorkspaceId には半角数字のIDか空文字列を指定してください。')
    keys = set(PATH_KEYS)
    if values.keys() not in (keys, keys | {'clientId', 'clientSecret'}):
        raise ValueError(f'{CONFIG_NAME} の項目を {SAMPLE_NAME} に合わせてください。')
    paths = {key: values[key] for key in PATH_KEYS}
    if not all(path.strip() for path in paths.values()):
        raise ValueError('保存先にはフォルダーのパスを指定してください。')
    paths['notificationWorkspaceId'] = workspace
    client, secret = values.get('clientId', ''), values.get('clientSecret', '')
    if (client, secret) in (('', ''), ('0000000000000000', 'YOUR_ASANA_CLIENT_SECRET')):
        return paths, None
    if not (client.isascii() and client.isdigit() and len(client) <= 64 and client.strip('0') and
            secret != 'YOUR_ASANA_CLIENT_SECRET' and 1 <= len(secret) <= 1024 and
            all('!' <= c <= '~' for c in secret)):
        raise ValueError(f'{CONFIG_NAME} の clientId と clientSecret を両方設定してください。')
    return paths, {'clientId': client, 'clientSecret': secret}


def build_settings(root):
    return read_config(root / CONFIG_NAME)


def write_host_inputs(config_file, paths):
    config_file.write_text(json.dumps(paths, ensure_ascii=False), encoding='utf-8')
    config_file.with_name('Version.cs').write_text(
        f'[assembly: System.Reflection.AssemblyVersion("{__version__}.0")]\n'
        f'[assembly: System.Reflection.AssemblyFileVersion("{__version__}.0")]\n', encoding='utf-8')


def launcher_text(preview=False, preview_logo=None, user_data_root=None, release_folder=None):
    if not preview:
        header = '@echo off\r\nsetlocal DisableDelayedExpansion\r\n'
        target = '%~dp0Asanize.exe'
        if release_folder is not None:
            folder = Path(release_folder)
            if not folder.is_absolute() or any(c in str(folder) for c in '"\r\n'):
                raise ValueError('配布用ランチャーにはリリースフォルダーの絶対パスが必要です。')
            header += 'chcp 65001 >nul\r\n'
            target = str(folder / f'Asanize_v{__version__}.exe').replace('%', '%%')
        return header + f'start "" "{target}"\r\n'
    return preview_text(preview_logo)


def preview_text(preview_logo):
    source = (ROOT / 'asanize/native/Launcher.cs').read_text(encoding='utf-8-sig')
    logo = Path(preview_logo) if preview_logo else ROOT / 'assets/asanize.png'
    png = base64.b64encode(logo.read_bytes()).decode('ascii') if logo.is_file() else ''
    # A preview can be built before the first native build.
    artwork = ROOT / 'assets/asanize.png'
    icon = ROOT / 'assets/asanize.ico'
    generator = ROOT / 'scripts/build-icons.ps1'
    if artwork.is_file() and (not icon.is_file() or
                              icon.stat().st_mtime_ns < max(artwork.stat().st_mtime_ns, generator.stat().st_mtime_ns)):
        subprocess.run(['powershell', '-NoProfile', '-NonInteractive', '-File', generator], check=True)
    ico = base64.b64encode(icon.read_bytes()).decode('ascii') if icon.is_file() else ''
    # パスをPowerShellのコード文字列に展開しない。UNCでも作業フォルダ変更は不要。
    header = '''@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul
set "ASANIZE_LAUNCHER=%~f0"
start "" "%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe" -NoLogo -NoProfile -NonInteractive -STA -WindowStyle Hidden -Command "try { $s=[IO.File]::ReadAllText($env:ASANIZE_LAUNCHER,[Text.Encoding]::UTF8); & ([scriptblock]::Create(($s -split '(?m)^# ASANIZE-SCRIPT\\r?$',2)[1])) } catch { Add-Type -AssemblyName System.Windows.Forms; [void][Windows.Forms.MessageBox]::Show('起動できません。配布先のアクセス権とPowerShellの利用可否を管理担当者に確認してください。','Asanize') }"
exit /b
# ASANIZE-SCRIPT
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type -ReferencedAssemblies System.Windows.Forms,System.Drawing,System.Core -TypeDefinition @'
'''
    version = f"[Launcher]::DisplayVersion = '{__version__}'\n"
    return (header + source + "\n'@\n" + version +
            f"[Launcher]::IconBytes=[Convert]::FromBase64String('{ico}')\n" +
            f"[Launcher]::Launch($null,[Convert]::FromBase64String('{png}'),$true)\n").replace('\n', '\r\n')


def write_launcher(folder, user_data_root=None, release_folder=None):
    folder.mkdir(parents=True, exist_ok=True)
    cmd = launcher_text(user_data_root=user_data_root, release_folder=release_folder)
    notice = ROOT / 'licenses/animation-NOTICE.txt'
    (folder / 'Asanize_START.cmd').write_bytes(cmd.encode('utf-8'))
    if release_folder is None and notice.is_file():
        (folder / 'Asanize_START.NOTICE.txt').write_bytes(notice.read_bytes())


if __name__ == '__main__':
    if sys.argv[1:2] == ['--public-config']:
        public, _ = build_settings(ROOT)
        public['distributionFolder'] = ''  # Standalone development host.
        write_host_inputs(Path(sys.argv[2]), public)
    elif sys.argv[1:2] == ['--oauth-pipe']:
        import os
        import stat
        # Only return the two validated fields to the provisioning script's pipe.
        if not stat.S_ISFIFO(os.fstat(sys.stdout.fileno()).st_mode):
            raise SystemExit(1)
        _, client = read_config(Path(sys.argv[2]))
        if not client:
            raise SystemExit(1)
        print(json.dumps(client))
    elif '--preview' in sys.argv:
        folder = ROOT / 'build'
        folder.mkdir(exist_ok=True)
        (folder / 'Asanize_PREVIEW.cmd').write_bytes(launcher_text(True).encode('utf-8'))
    else:
        write_launcher(ROOT / 'dist')
