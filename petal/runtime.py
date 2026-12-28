"""自分で起動したUIホストだけを待機し、終了後に展開物を片付ける。"""
import ctypes
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


RESTART_EXIT_CODE = 0x415741  # Explicitly requested by the native host after a clean exit.


def host_path():
    if getattr(sys, 'frozen', False):
        return Path(sys._MEIPASS) / 'native/Petal.exe'
    return Path(__file__).resolve().parents[1] / 'build/webview2-prototype/Petal.exe'


def failure(message):
    name = os.environ.get('PETAL_READY_EVENT')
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
    ctypes.windll.user32.MessageBoxW(None, message, 'Petal', 16)


def report_error(stage, error):
    code = getattr(error, 'winerror', None)
    label = f'WinError {code}' if code is not None else f'errno {error.errno}'
    hint = {
        2: '必要なファイルが見つかりません。展開先や隔離履歴を確認してください。',
        3: 'フォルダーが見つかりません。一時フォルダーと起動元を確認してください。',
        5: 'アクセスが拒否されました。実行権限やセキュリティ製品の履歴を確認してください。',
        32: 'ファイルが使用中です。少し待ってから再試行してください。',
        112: '一時フォルダーのあるドライブの空き容量を確認してください。',
        1260: '組織のポリシーにより実行が拒否されました。管理担当者にお問い合わせください。',
    }.get(code, '一時フォルダーの権限と空き容量、実行制限を確認してください。')
    failure(f'{stage}に失敗しました（{label}）。\n{hint}')


def main():
    stage = '一時フォルダーの作成'
    try:
        with tempfile.TemporaryDirectory(prefix='Petal-', ignore_cleanup_errors=True) as directory:
            root = Path(sys.executable).parent if getattr(sys, 'frozen', False) else Path(__file__).resolve().parents[1]
            environment = dict(os.environ, PETAL_PAYLOAD_DIR=directory, PETAL_APP_DIR=str(root))
            if getattr(sys, 'frozen', False):
                environment['PETAL_APP_EXE'] = sys.executable
            stage = 'UIホストの起動'
            # No shell, no Edge detection/termination, no global settings or profile copying.
            with subprocess.Popen([str(host_path()), *sys.argv[1:]], env=environment, cwd=directory,
                                  creationflags=subprocess.CREATE_NO_WINDOW) as process:
                stage = 'UIホストの終了待ち'
                status = process.wait()
                stage = '一時フォルダーの後片付け'
        if status != RESTART_EXIT_CODE:
            return status

        # The host has released its mutex. Give the next process a fresh extraction directory.
        os.environ['PYINSTALLER_RESET_ENVIRONMENT'] = '1'
        os.environ.pop('PETAL_READY_EVENT', None)
        stage = '再起動設定の読み込み'
        args = sys.argv[1:] if getattr(sys, 'frozen', False) else sys.argv
        if getattr(sys, 'frozen', False) and '--test-mode' not in args:
            paths = host_path().with_name('paths.public.json')
            distribution = json.loads(paths.read_text(encoding='utf-8'))['distributionFolder']
            if distribution:
                launcher = Path(distribution) / 'Petal_START.cmd'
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
