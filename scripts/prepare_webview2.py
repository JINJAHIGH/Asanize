"""Verify and stage only the WinForms x64 SDK files. No network or Runtime install."""
import hashlib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
VERSION = '1.0.4402.50'
FILES = {
    'Microsoft.Web.WebView2.Core.dll': 'e0d7ce1a7cd11f5ba3ca15986eef8fee405b40b72aa69d0fa98030baa910b9e7',
    'Microsoft.Web.WebView2.WinForms.dll': '8427511721a4cb7ada8d0e4466a46ef34106a20f9dfdf51f3ff0b12d969ec494',
    'WebView2Loader.dll': 'aab9cedc175f7c4173a864e4d8b5708ccde7a2bd5fd07ea7365e85944e6aaff3',
}


def prepare(folder):
    folder.mkdir(parents=True, exist_ok=True)
    for name, expected in FILES.items():
        source = ROOT / 'vendor/webview2' / name
        if not source.is_file():
            raise FileNotFoundError(f'{name} がありません。リポジトリの vendor\\webview2 フォルダーを丸ごと配置してください。')
        data = source.read_bytes()
        if hashlib.sha256(data).hexdigest() != expected:
            raise ValueError(f'{name} が WebView2 SDK {VERSION} と一致しません。vendor\\webview2 を復元してください。')
        (folder / name).write_bytes(data)


if __name__ == '__main__':
    prepare(ROOT / 'build/webview2-sdk')
