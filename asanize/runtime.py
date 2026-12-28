"""自分で起動したUIホストだけを待機し、終了コードに従って再起動する。"""
import ctypes
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys


UPDATE_EXIT_CODE = 0x415742
RESTART_EXIT_CODE = 0x415741  # Explicitly requested by the native host after a clean exit.


def host_path():
    if getattr(sys, 'frozen', False):
        return Path(sys._MEIPASS) / 'native/Asanize.exe'
    return Path(__file__).resolve().parents[1] / 'build/webview2-prototype/Asanize.exe'


def failure(message):
    name = os.environ.get('ASANIZE_READY_EVENT')
    if name:
        kernel = ctypes.WinDLL('kernel32', use_last_error=True)
        kernel.OpenEventW.argtypes = [ctypes.c_uint32, ctypes.c_bool, ctypes.c_wchar_p]
        kernel.OpenEventW.restype = ctypes.c_void_p
        kernel.SetEvent.argtypes = [ctypes.c_void_p]
        kernel.CloseHandle.argtypes = [ctypes.c_void_p]
        handle = kernel.OpenEventW(2, False, name + '-Failed')
        if handle:
            kernel.SetEvent(handle)
            kernel.CloseHandle(handle)
    ctypes.windll.user32.MessageBoxW(None, message, 'Asanize', 16)


def report_error(stage, error):
    code = getattr(error, 'winerror', None)
    label = f'WinError {code}' if code is not None else f'errno {error.errno}'
    hint = {
        2: '必要なファイルが見つかりません。展開先や隔離履歴を確認してください。',
        3: 'フォルダーが見つかりません。配布フォルダーと起動元を確認してください。',
        5: 'アクセスが拒否されました。実行権限やセキュリティ製品の履歴を確認してください。',
        32: 'ファイルが使用中です。少し待ってから再試行してください。',
        112: '配布フォルダーのあるドライブの空き容量を確認してください。',
        1260: '組織のポリシーにより実行が拒否されました。管理担当者にお問い合わせください。',
    }.get(code, '配布フォルダーの権限と空き容量、実行制限を確認してください。')
    failure(f'{stage}に失敗しました（{label}）。\n{hint}')


def latest_release(folder):
    candidates = {}
    for path in folder.iterdir():
        match = re.fullmatch(r'Asanize_v([0-9]+)\.([0-9]+)\.([0-9]+)\.exe', path.name, re.I | re.ASCII)
        if not match or not path.is_file():
            continue
        if path.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            continue
        version = tuple(map(int, match.groups()))
        if max(version) <= 2147483647:
            candidates[version] = path
    return candidates[max(candidates)] if candidates else None


def main():
    stage = 'UIホストの起動'
    try:
        root = Path(sys.executable).parent if getattr(sys, 'frozen', False) else Path(__file__).resolve().parents[1]
        host = host_path()
        environment = dict(os.environ, ASANIZE_PAYLOAD_DIR=str(host.parent), ASANIZE_APP_DIR=str(root))
        if getattr(sys, 'frozen', False):
            environment['ASANIZE_APP_EXE'] = sys.executable
        with subprocess.Popen([str(host), *sys.argv[1:]], env=environment, cwd=host.parent,
                              creationflags=subprocess.CREATE_NO_WINDOW) as process:
            stage = 'UIホストの終了待ち'
            status = process.wait()
        if status not in (RESTART_EXIT_CODE, UPDATE_EXIT_CODE):
            return status

        # The host has released its mutex. Start a fresh supervisor.
        os.environ['PYINSTALLER_RESET_ENVIRONMENT'] = '1'
        os.environ.pop('ASANIZE_READY_EVENT', None)
        stage = '再起動設定の読み込み'
        args = sys.argv[1:] if getattr(sys, 'frozen', False) else sys.argv
        if getattr(sys, 'frozen', False) and '--test-mode' not in args:
            paths = host_path().with_name('paths.public.json')
            settings = json.loads(paths.read_text(encoding='utf-8'))
            distribution = settings['distributionFolder']
            if not distribution and status == UPDATE_EXIT_CODE:
                stage = '更新版の起動'
                target = latest_release(root / settings['releaseFolder'])
                if target is None:
                    failure('リリースフォルダーに Asanize_vX.Y.Z.exe が見つかりません。')
                    return 1
                subprocess.Popen([str(target)], env=dict(os.environ), creationflags=subprocess.CREATE_NO_WINDOW)
                return 0
            if distribution:
                launcher = Path(distribution) / 'Asanize_START.cmd'
                try:
                    os.startfile(launcher, cwd=os.environ['SystemRoot'], show_cmd=0)
                except OSError:
                    failure(f'再起動できません。配布ランチャーの場所とアクセス権を確認してください。\n{launcher}')
                    return 1
                return 0
        stage = '本体の再起動'
        subprocess.Popen([sys.executable, *args], env=dict(os.environ), creationflags=subprocess.CREATE_NO_WINDOW)
        return 0
    except OSError as error:
        report_error(stage, error)
        return 1
