"""Asanize の開発用 EXE、版別 EXE と配布ランチャーを作る。"""
import argparse
from contextlib import contextmanager, ExitStack
import errno
import hashlib
from importlib import metadata
import json
import os
from pathlib import Path
import re
import shutil
import site
import subprocess
import sys
from time import perf_counter
import uuid

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from asanize import __version__
from asanize.release import build_settings, write_host_inputs, write_version
from scripts import prepare_webview2


BANNER = '    A S A N I Z E    /    WINDOWS BUILD    x64'
STAGING = 'build/staging'

COLOR = sys.stdout.isatty() and ('WT_SESSION' in os.environ or 'TERM' in os.environ)


def paint(text, color):
    return f'\033[1;{color}m{text}\033[0m' if COLOR else text


def progress(percent, label):
    done = percent // 5
    bar = paint('#' * done, 96) + '.' * (20 - done)
    print(f'  [{bar}] {percent:3}%   {label}', flush=True)


def run(args, *, temporary=None):
    env = {**os.environ, **build_environment(ROOT), 'ASANIZE_BUILD_VERSION': __version__}
    if temporary is not None:
        env.update(TEMP=str(temporary), TMP=str(temporary), TMPDIR=str(temporary))
    subprocess.run([str(arg) for arg in args], cwd=ROOT, env=env, check=True)


def installed_version(name):
    try:
        return metadata.version(name)
    except metadata.PackageNotFoundError:
        return None


def ensure_build_dependencies():
    requirements = ROOT / 'requirements-build.txt'
    pending = []
    print(f'  Python   {sys.executable}')
    for number, line in enumerate(requirements.read_text(encoding='utf-8-sig').splitlines(), 1):
        pin = line.partition('#')[0].strip()
        if not pin:
            continue
        match = re.fullmatch(r'([A-Za-z0-9][A-Za-z0-9._-]*)\s*==\s*([0-9][A-Za-z0-9._+!-]*)', pin)
        if not match:
            raise ValueError(f'{requirements.name} の {number} 行目は「ライブラリ名==バージョン」の形式で指定してください。')
        name, required = match.groups()
        current = installed_version(name)
        action = ''
        if current != required:
            pending.append((name, required))
            action = '  [インストール]' if current is None else '  [版を変更]'
        print(f'  {name:26} 指定 {required:12} 現在 {current or "未導入"}{action}')
    if not pending:
        return
    answer = input(f'\n  上記の対象 {len(pending)} 件をまとめてインストールしますか？ [y/N] > ')
    if answer.strip().lower() not in ('y', 'yes'):
        raise KeyboardInterrupt
    # Install exactly the pins shown to the user, including pinned dependencies.
    pins = [f'{name}=={required}' for name, required in pending]
    run([sys.executable, '-m', 'pip', 'install', '--disable-pip-version-check', '--no-deps', *pins])
    # A non-admin install may have just created the user site directory.
    if site.ENABLE_USER_SITE and site.getusersitepackages() not in sys.path:
        sys.path.append(site.getusersitepackages())
    for name, required in pending:
        if installed_version(name) != required:
            raise RuntimeError(f'{name} の指定版 {required} をインストール後に確認できませんでした。')


def build_environment(root):
    work = root / 'build'
    temporary = str(root / STAGING)
    return {
        'TEMP': temporary, 'TMP': temporary, 'TMPDIR': temporary,
        'PYINSTALLER_CONFIG_DIR': str(work / 'cache'),
        'PIP_CACHE_DIR': str(work / 'pip-cache'),
    }


def build_native(stage, config, oauth):
    native = stage / 'native'
    write_host_inputs(native / 'paths.public.json', config)
    command = ['powershell', '-NoProfile', '-File', ROOT / 'scripts/build-webview2-prototype.ps1',
               '-OutputDirectory', native, '-Prepared']
    private = native / 'oauth-client.json'
    if oauth:
        private.write_text(json.dumps(oauth), encoding='utf-8')
        command.append('-EmbedOAuth')
    try:
        run(command)
    finally:
        private.unlink(missing_ok=True)


def freeze(stage):
    number = (*map(int, __version__.split('.')), 0)
    version = stage / 'version.txt'
    version.write_text(f"""VSVersionInfo(
  ffi=FixedFileInfo(filevers={number}, prodvers={number}, mask=0x3f, flags=0,
                    OS=0x40004, fileType=1, subtype=0, date=(0,0)),
  kids=[StringFileInfo([StringTable('041104B0', [
    StringStruct('FileDescription','Asanize'), StringStruct('ProductName','Asanize'),
    StringStruct('FileVersion','{__version__}'), StringStruct('ProductVersion','{__version__}')])]),
    VarFileInfo([VarStruct('Translation',[1041,1200])])])""", encoding='utf-8')
    run([sys.executable, '-m', 'PyInstaller', '--noconfirm', '--log-level', 'WARN',
         '--distpath', stage / 'package', '--workpath', stage / 'pyinstaller', ROOT / 'scripts/Asanize.spec'])


def build_launcher(stage, release_folder):
    """The fixed launcher knows only where to look for completed releases."""
    if not release_folder.is_absolute():
        raise ValueError('配布用ランチャーにはリリースフォルダーの絶対パスが必要です。')
    folder = stage / 'launcher'
    folder.mkdir()
    (folder / 'release.txt').write_text(str(release_folder), encoding='utf-8')
    write_version(folder)
    run(['powershell', '-NoProfile', '-File', ROOT / 'scripts/build-launcher.ps1', '-OutputDirectory', folder],
        temporary=folder)
    return folder / 'AsanizeLauncher.exe'


def assemble(package, mode):
    exe = package / 'Asanize.exe'
    info = {'version': __version__, 'mode': mode, 'webview2_sdk': prepare_webview2.VERSION, 'architecture': 'x64',
            'runtime': 'installed Evergreen only', 'exe_bytes': exe.stat().st_size,
            'exe_sha256': hashlib.sha256(exe.read_bytes()).hexdigest()}
    if mode == 'release':
        host = package / f'Asanize_v{__version__}' / 'native/Asanize.exe'
        info.update(release_exe_bytes=host.stat().st_size, release_exe_sha256=hashlib.sha256(host.read_bytes()).hexdigest())
    (package / 'build-info.json').write_text(json.dumps(info, indent=2) + '\n', encoding='utf-8')


def release_paths(config, dist):
    """Resolve relative settings once, before the EXE moves out of dist."""
    folders = []
    for key in ('releaseFolder', 'distributionFolder'):
        path = Path(config[key])
        if '..' in path.parts or (path.anchor and not path.is_absolute()):
            raise ValueError(f'asanize_config.py の {key} には絶対パスまたは dist 内の相対パスを指定してください。')
        folders.append((dist / path).resolve())
    releases, distribution = folders
    local_package = (dist / f'Asanize_v{__version__}').resolve()
    if releases == distribution or dist.resolve() in folders or any(p.is_relative_to(local_package) for p in folders):
        raise ValueError('リリース先、配布先、dist には別々のフォルダーを指定してください。')
    versioned = releases / f'Asanize_v{__version__}.exe'
    if versioned.exists():
        raise FileExistsError(f'{versioned.name} はリリース済みです。版番号を上げてください。\n  {versioned}\n  同じ版での確認には開発モードを使えます。')
    return versioned, distribution


def remove_empty_directory(folder):
    try:
        folder.rmdir()
    except OSError as error:
        # A concurrent release may now be using this directory.
        if error.errno not in (errno.ENOENT, errno.ENOTEMPTY):
            raise


def ensure_directory(folder, rollback):
    if folder.is_dir():
        return
    if folder.exists():
        raise NotADirectoryError(folder)
    if folder.parent != folder:
        ensure_directory(folder.parent, rollback)
    folder.mkdir()
    rollback.callback(remove_empty_directory, folder)


@contextmanager
def install_files(package, destination, previous):
    """Roll back only the files changed by this build if a later step fails."""
    files = []
    installed = []
    with ExitStack() as directories:
        for path in [package, *sorted(package.rglob('*'))]:
            name = path.relative_to(package)
            target = destination / name
            if target.is_symlink() or target.is_junction():
                raise OSError(f'出力先にリンクがあります。 {target}')
            if path.is_dir():
                ensure_directory(target, directories)
            elif target.is_dir():
                raise IsADirectoryError(f'ファイルと同名のフォルダーがあります。 {target}')
            else:
                files.append(name)
        try:
            for name in files:
                target, backup = destination / name, previous / name
                if target.exists():
                    backup.parent.mkdir(parents=True, exist_ok=True)
                    target.replace(backup)
                installed.append((target, backup))
                (package / name).replace(target)
            yield files
        except BaseException:
            try:
                for target, backup in reversed(installed):
                    if backup.exists():
                        backup.replace(target)
                    else:
                        target.unlink(missing_ok=True)
            except OSError as error:
                recovery = previous.parent.parent / ('recovery-' + uuid.uuid4().hex)
                previous.rename(recovery)
                raise RuntimeError(f'元のファイルを復元できません。退避先  {recovery}') from error
            raise
        directories.pop_all()


def launcher_exists(path):
    if path.is_symlink() or path.is_junction():
        raise OSError(f'ランチャーの出力先にリンクがあります。 {path}')
    if path.is_dir():
        raise IsADirectoryError(f'ランチャーと同名のフォルダーがあります。 {path}')
    return path.is_file()


def publish(dist, versioned, distribution, launcher):
    """Stage on each destination volume. The EXE's final name makes it discoverable."""
    token = '.asanize-' + uuid.uuid4().hex
    resources = versioned.with_suffix('')
    release_stage = versioned.parent / token
    staged_resources = release_stage / resources.name
    pending = release_stage / versioned.name
    # Inherit the share's permissions. TemporaryDirectory is private on Windows 3.13+.
    target = distribution / 'Asanize.exe'
    staged_launcher = distribution / token
    with ExitStack() as directories, ExitStack() as cleanup:
        ensure_directory(versioned.parent, directories)
        release_stage.mkdir()
        cleanup.callback(shutil.rmtree, release_stage)
        if not launcher_exists(target):
            if launcher is None:
                raise FileNotFoundError(f'ビルド中にランチャーが移動されました。再度ビルドしてください。 {target}')
            ensure_directory(distribution, directories)
            with staged_launcher.open('xb') as output:
                cleanup.callback(staged_launcher.unlink, missing_ok=True)
                with launcher.open('rb') as source:
                    shutil.copyfileobj(source, output)
        else:
            staged_launcher = None
        # The distribution launcher loads the managed host in its own process.
        # The host embeds its managed WebView2 dependencies, but the native loader stays beside it.
        native = dist / resources.name / 'native'
        staged_resources.mkdir()
        shutil.copyfile(native / 'WebView2Loader.dll', staged_resources / 'WebView2Loader.dll')
        shutil.copyfile(native / 'Asanize.exe', pending)
        with ExitStack() as rollback:
            staged_resources.rename(resources)
            rollback.callback(resources.rename, staged_resources)
            pending.rename(versioned)
            rollback.callback(versioned.rename, pending)
            if staged_launcher:
                # Windows rename fails if a concurrent build already installed a launcher.
                try:
                    staged_launcher.rename(target)
                except FileExistsError:
                    if not launcher_exists(target):
                        raise
            rollback.pop_all()
        directories.pop_all()


def install_package(package, dist, stage, publication=None):
    launcher = None
    if publication:
        versioned, distribution = publication
        if not launcher_exists(distribution / 'Asanize.exe'):
            launcher = build_launcher(stage, versioned.parent)
        else:
            print(f'  既存のランチャーを維持します。 {distribution / "Asanize.exe"}')
    with install_files(package, dist, stage / 'previous'):
        if publication:
            publish(dist, *publication, launcher)


def build(mode):
    started = perf_counter()
    label = '開発' if mode == 'development' else 'リリース'
    print(f'\n  Asanize  {__version__}    /    {label}モード\n')
    progress(0, 'ビルド設定')
    if sys.version_info < (3, 12) or sys.maxsize <= 2**32:
        raise RuntimeError('Python 3.12 以降の64ビット版が必要です。')
    config, oauth = build_settings(ROOT)
    dist = ROOT / 'dist'
    publication = None
    if mode == 'release':
        publication = release_paths(config, dist)
        versioned, distribution = publication
        config.update(releaseFolder=str(versioned.parent), distributionFolder=str(distribution))
    else:
        config['distributionFolder'] = ''
    # Only clean up a staging directory created by this invocation.
    stage = ROOT / STAGING
    stage.mkdir(parents=True)
    try:
        progress(2, 'ビルド用ライブラリの確認')
        ensure_build_dependencies()
        progress(5, 'WebView2 SDK  /  同梱 DLL')
        prepare_webview2.prepare(stage / 'native')
        progress(15, 'C# ホスト')
        build_native(stage, config, oauth)
        progress(35, 'PyInstaller  /  Asanize.exe')
        freeze(stage)
        progress(85, 'ビルド情報')
        package = stage / 'package/Asanize'
        assemble(package, mode)
        progress(95, '版別 EXE と配布ランチャーを配置' if publication else 'dist を更新')
        install_package(package, dist, stage, publication)
    finally:
        shutil.rmtree(stage)
    progress(100, paint(f'ビルド完了  {perf_counter() - started:.1f} 秒', 92))
    print(f'\n  EXE   {dist / "Asanize.exe"}')
    if publication:
        print(f'  リリース   {versioned}')
        print(f'  配布用     {distribution / "Asanize.exe"}')
    if oauth:
        print('  OAuth クライアント情報を含みます。配布先を限定してください。')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--mode', type=str.lower, choices=('development', 'release'))
    mode = parser.parse_args().mode
    print(paint(BANNER, 91), flush=True)
    if not mode:
        answer = input('\n  [0] リリース（Enter）    [1] 開発    [Q] 中止  > ').strip()
        if answer.lower() == 'q':
            raise KeyboardInterrupt
        if answer not in ('', '0', '1'):
            raise ValueError('0 または 1 を選んでください。')
        mode = 'development' if answer == '1' else 'release'
    build(mode)


if __name__ == '__main__':
    try:
        main()
    except (KeyboardInterrupt, EOFError):
        print('\n  ビルドを中止しました。')
        raise SystemExit(130)
    except (OSError, ValueError, RuntimeError, subprocess.CalledProcessError) as error:
        print(paint(f'\n  ビルド失敗    {error}', 91), file=sys.stderr)
        raise SystemExit(1)
