"""隔離venvで試験し、新規生成物だけをdistへ配置する。"""
import json
import hashlib
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from asana_webapp.release import write_launcher


def run(args):
    subprocess.run([str(arg) for arg in args], cwd=ROOT, check=True)


def public_config():
    config = json.loads((ROOT / 'build-config.json').read_text(encoding='utf-8-sig'))
    if not isinstance(config, dict) or config.keys() != {'sharedTemplates', 'releaseFolder', 'userDataRoot'}:
        raise ValueError('build-config.json は配布用のフォルダー設定専用です。OAuth設定は build-config.local.json に記載してください。')
    return config


def provision_oauth():
    if (ROOT / 'build-config.local.json').is_file():
        run(['powershell', '-NoProfile', '-NonInteractive', '-File', ROOT / 'scripts/provision-oauth.ps1'])


def install_package(package, dist, previous):
    if not dist.exists():
        package.rename(dist)
        return
    try:
        dist.rename(previous)
    except OSError as error:
        # Windows Explorer or a shell can hold the directory open after the
        # app exits. Only replace an identical file layout, keeping a rollback.
        if getattr(error, 'winerror', None) not in (5, 32) or previous.exists():
            raise
        def layout(folder):
            entries = [folder, *folder.rglob('*')]
            if any(p.is_symlink() or p.is_junction() for p in entries):
                raise ValueError('配布フォルダー内にリンクがあります。')
            return {p.relative_to(folder) for p in entries if p.is_file()}

        files = layout(package)
        if files != layout(dist):
            raise
        shutil.copytree(dist, previous)
        installed = []
        try:
            for name in sorted(files):
                if (package / name).read_bytes() == (dist / name).read_bytes():
                    continue
                (package / name).replace(dist / name)
                installed.append(name)
        except OSError:
            for name in reversed(installed):
                (previous / name).replace(dist / name)
            raise
        return
    try:
        package.rename(dist)
    except OSError:
        previous.rename(dist)
        raise


def build():
    if sys.version_info < (3, 12) or struct.calcsize('P') != 8:
        raise RuntimeError('ビルドにはPython 3.12以降の64bit版が必要です。')
    config = public_config()
    python = ROOT / '.venv-build/Scripts/python.exe'
    if not python.is_file():
        run([sys.executable, '-m', 'venv', ROOT / '.venv-build'])
    run([python, '-m', 'pip', 'install', '--disable-pip-version-check', '-r', ROOT / 'requirements-build.txt'])
    run([python, '-m', 'unittest', 'discover', '-s', 'tests', '-v'])
    stage = ROOT / 'build' / ('release-' + uuid.uuid4().hex)
    stage.mkdir(parents=True)
    run(['powershell', '-NoProfile', '-File', ROOT / 'scripts/build-webview2-prototype.ps1', '-OutputDirectory', stage / 'native', '-Python', python])
    version = stage / 'version.txt'
    version.write_text("VSVersionInfo(ffi=FixedFileInfo(filevers=(0,6,0,0),prodvers=(0,6,0,0),mask=0x3f,flags=0,OS=0x40004,fileType=1,subtype=0,date=(0,0)),kids=[StringFileInfo([StringTable('041104B0',[StringStruct('FileDescription','Asana WebApp'),StringStruct('ProductName','Asana WebApp'),StringStruct('FileVersion','0.6.0'),StringStruct('ProductVersion','0.6.0')])]),VarFileInfo([VarStruct('Translation',[1041,1200])])])", encoding='utf-8')
    run([python, '-m', 'PyInstaller', '--noconfirm', '--onefile', '--windowed', '--noupx', '--name', 'Asana-WebApp',
         '--distpath', stage / 'package', '--workpath', stage / 'pyinstaller', '--specpath', stage,
         '--version-file', version, '--add-data', str(stage / 'native/Asana-WebApp.exe') + ';native',
         '--icon', ROOT / 'assets/asana.ico', ROOT / 'asana_webapp.py'])
    package = stage / 'package'
    write_launcher(package)
    for name in ['LICENSE', 'README.md']:
        shutil.copy2(ROOT / name, package / name)
    shutil.copytree(ROOT / 'licenses', package / 'licenses')
    shutil.copy2(Path(sys.base_prefix) / 'LICENSE.txt', package / 'licenses/Python-LICENSE.txt')
    pyinstaller_license = next((ROOT / '.venv-build/Lib/site-packages').glob('pyinstaller-*.dist-info/licenses/COPYING.txt'))
    shutil.copy2(pyinstaller_license, package / 'licenses/PyInstaller-COPYING.txt')
    shutil.copytree(ROOT / 'docs', package / 'docs')
    shared = Path(config['sharedTemplates'])
    # An absolute folder is managed outside the release. Never copy its contents into Git.
    if not shared.is_absolute():
        if shared.anchor or not shared.parts or '..' in shared.parts:
            raise ValueError('sharedTemplates には配布フォルダー内の相対パスか絶対パスを指定してください。')
        shutil.copytree(ROOT / 'templates', package / shared)
    (package / 'assets').mkdir()
    shutil.copy2(ROOT / 'assets/README.md', package / 'assets/README.md')
    metadata = {'version': '0.6.0', 'webview2_sdk': '1.0.4402.50', 'architecture': 'x64',
                'runtime': 'installed Evergreen only', 'unit_tests': 'passed',
                'interactive_tests': 'see docs/verification.md; not run by build', 'icon': 'user-supplied mark; see assets/README.md',
                'exe_bytes': (package / 'Asana-WebApp.exe').stat().st_size,
                'exe_sha256': hashlib.sha256((package / 'Asana-WebApp.exe').read_bytes()).hexdigest()}
    (package / 'build-info.json').write_text(json.dumps(metadata, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    if config['releaseFolder'] == 'releases':
        (package / 'releases').mkdir(exist_ok=True)
        shutil.copy2(package / 'build-info.json', package / 'releases/build-info.json')
    # This per-user credential is never staged in the package or passed to PyInstaller.
    provision_oauth()
    # All compilation/tests precede replacement. Never report old dist as a successful build.
    dist = ROOT / 'dist'
    install_package(package, dist, stage / 'previous-dist')
    print(f'ビルド成功: {dist / "Asana-WebApp.exe"} ({(dist / "Asana-WebApp.exe").stat().st_size:,} bytes)')


if __name__ == '__main__':
    try:
        build()
    except Exception as error:
        print(f'ビルド失敗: {error}\n既存のdistは今回の成功物ではありません。', file=sys.stderr)
        raise SystemExit(1)
