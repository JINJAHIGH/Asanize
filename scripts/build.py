"""Asanize の開発用 EXE、版別 EXE と配布ランチャーを作る。"""
import argparse
from contextlib import contextmanager, ExitStack
from datetime import datetime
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
from asanize.runtime import DEVELOPMENT_HOST
from scripts import prepare_webview2
from scripts.build_console import Console, ERROR, terminal_colors
from scripts.build_log import BuildReport


STAGING = 'build/staging'

# PyInstaller reports these milestones on the INFO stream. Hooks can repeat or be absent.
FREEZE_STAGES = (
    (36, r'Running Analysis ', '依存モジュールの調査'),
    (40, r'Analyzing modules for base_library', '標準ライブラリの解析'),
    (44, r'hook-encodings\.py', '文字コード関連の解析'),
    (49, r'hook-pickle\.py', 'pickle モジュールの解析'),
    (54, r'Analyzing .*[/\\]asanize\.py$', 'Asanize 本体の解析'),
    (57, r'Processing module hooks', '追加フックの処理'),
    (60, r'Looking for ctypes DLLs', 'ctypes DLL の調査'),
    (63, r'Analyzing run-time hooks', '実行時フックの解析'),
    (65, r'Creating base_library\.zip', '標準ライブラリの圧縮'),
    (68, r'Looking for dynamic libraries', 'DLL の収集'),
    (74, r'Building PYZ ', 'Python モジュールの圧縮'),
    (78, r'Building PKG ', 'パッケージの作成'),
    (80, r'Building EXE |Copying bootloader', 'EXE への組み込み'),
    (84, r'Building COLLECT ', '配布ファイルの収集'),
)


def run(args, *, temporary=None, report=None, stages=()):
    env = {**os.environ, **build_environment(ROOT), 'ASANIZE_BUILD_VERSION': __version__,
           'PYTHONUTF8': '1', 'PYTHONIOENCODING': 'utf-8', 'PYTHONUNBUFFERED': '1'}
    if temporary is not None:
        env.update(TEMP=str(temporary), TMP=str(temporary), TMPDIR=str(temporary))
    (report or BuildReport()).command([str(arg) for arg in args], cwd=ROOT, env=env, stages=stages)


def installed_version(name):
    try:
        return metadata.version(name)
    except metadata.PackageNotFoundError:
        return None


def ensure_build_dependencies(report):
    requirements = ROOT / 'requirements-build.txt'
    pending = []
    count = 0
    for number, line in enumerate(requirements.read_text(encoding='utf-8-sig').splitlines(), 1):
        pin = line.partition('#')[0].strip()
        if not pin:
            continue
        match = re.fullmatch(r'([A-Za-z0-9][A-Za-z0-9._-]*)\s*==\s*([0-9][A-Za-z0-9._+!-]*)', pin)
        if not match:
            raise ValueError(f'{requirements.name} の {number} 行目は「ライブラリ名==バージョン」の形式で指定してください。')
        name, required = match.groups()
        current = installed_version(name)
        count += 1
        report.record(f'{name}  指定 {required}  現在 {current or "未導入"}')
        if current != required:
            pending.append((name, required, current))
    report.finish(f'版確認 {count}件')
    if not pending:
        return
    for name, required, current in pending:
        report.warning(f'{name}  指定 {required}  現在 {current or "未導入"}')
    answer = input(f'\n  上記の対象 {len(pending)} 件をまとめてインストールしますか？ [y/N] > ')
    if answer.strip().lower() not in ('y', 'yes'):
        raise KeyboardInterrupt('ライブラリの導入を見送りました。')
    # Install exactly the pins shown to the user, including pinned dependencies.
    report.start(9, '指定ライブラリの導入')
    pins = [f'{name}=={required}' for name, required, _ in pending]
    run([sys.executable, '-m', 'pip', 'install', '--disable-pip-version-check', '--no-deps', *pins], report=report)
    report.start(11, '導入した版の検証')
    # A non-admin install may have just created the user site directory.
    if site.ENABLE_USER_SITE and site.getusersitepackages() not in sys.path:
        sys.path.append(site.getusersitepackages())
    for name, required, _ in pending:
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


def build_native(stage, config, oauth, *, report=None):
    native = stage / 'native'
    write_host_inputs(native / 'paths.public.json', config)
    command = ['powershell', '-NoProfile', '-File', ROOT / 'scripts/build-webview2-prototype.ps1',
               '-OutputDirectory', native, '-Prepared']
    private = native / 'oauth-client.json'
    if oauth:
        private.write_text(json.dumps(oauth), encoding='utf-8')
        command.append('-EmbedOAuth')
    try:
        run(command, report=report)
    finally:
        private.unlink(missing_ok=True)


def freeze(stage, report):
    number = (*map(int, __version__.split('.')), 0)
    version = stage / 'version.txt'
    version.write_text(f"""VSVersionInfo(
  ffi=FixedFileInfo(filevers={number}, prodvers={number}, mask=0x3f, flags=0,
                    OS=0x40004, fileType=1, subtype=0, date=(0,0)),
  kids=[StringFileInfo([StringTable('041104B0', [
    StringStruct('FileDescription','Asanize'), StringStruct('ProductName','Asanize'),
    StringStruct('FileVersion','{__version__}'), StringStruct('ProductVersion','{__version__}')])]),
    VarFileInfo([VarStruct('Translation',[1041,1200])])])""", encoding='utf-8')
    run([sys.executable, '-m', 'PyInstaller', '--noconfirm', '--log-level', 'INFO',
         '--distpath', stage / 'package', '--workpath', stage / 'pyinstaller', ROOT / 'scripts/Asanize.spec'],
        report=report, stages=FREEZE_STAGES)


def build_launcher(stage, release_folder, *, report=None):
    """The fixed launcher knows only where to look for completed releases."""
    if not release_folder.is_absolute():
        raise ValueError('配布用ランチャーにはリリースフォルダーの絶対パスが必要です。')
    folder = stage / 'launcher'
    folder.mkdir()
    (folder / 'release.txt').write_text(str(release_folder), encoding='utf-8')
    write_version(folder)
    run(['powershell', '-NoProfile', '-File', ROOT / 'scripts/build-launcher.ps1', '-OutputDirectory', folder],
        temporary=folder, report=report)
    return folder / 'AsanizeLauncher.exe'


def assemble(package, mode):
    exe = package / 'Asanize.exe'
    native = package / f'Asanize_v{__version__}' / 'native'
    info = {'version': __version__, 'mode': mode, 'webview2_sdk': prepare_webview2.VERSION, 'architecture': 'x64',
            'runtime': 'installed Evergreen only', 'exe_bytes': exe.stat().st_size,
            'exe_sha256': hashlib.sha256(exe.read_bytes()).hexdigest()}
    if mode == 'release':
        host = native / 'Asanize.exe'
        info.update(release_exe_bytes=host.stat().st_size, release_exe_sha256=hashlib.sha256(host.read_bytes()).hexdigest())
    else:
        # Test mode keeps using the versioned payload. Normal dev launches and
        # taskbar shortcuts must always see the same executable and loader paths.
        host = package / DEVELOPMENT_HOST
        host.parent.mkdir()
        for name in (host.name, 'WebView2Loader.dll'):
            shutil.copyfile(native / name, host.parent / name)
    (package / 'build-info.json').write_text(json.dumps(info, indent=2) + '\n', encoding='utf-8')


def release_state(versioned):
    """Detect another publisher changing either file while we build."""
    resources = versioned.with_suffix('')
    loader = resources / 'WebView2Loader.dll'
    for path in (versioned, resources, loader):
        if path.is_symlink() or path.is_junction():
            raise OSError(f'リリース先にリンクがあります。 {path}')
    if resources.exists() and not resources.is_dir():
        raise NotADirectoryError(resources)
    state = []
    for path in (versioned, loader):
        if path.is_dir():
            raise IsADirectoryError(f'ファイルと同名のフォルダーがあります。 {path}')
        try:
            info = path.stat()
        except FileNotFoundError:
            state.append(None)
        else:
            state.append((info.st_ino, info.st_size, info.st_mtime_ns))
    return state


class ReleasePaths:
    def __init__(self, versioned, distribution):
        self.versioned = versioned
        self.distribution = distribution
        self.expected = release_state(versioned)

    def __iter__(self):
        return iter((self.versioned, self.distribution))


def release_paths(config, dist):
    """Resolve relative settings once, before the EXE moves out of dist."""
    folders = []
    for key in ('releaseFolder', 'distributionFolder'):
        path = Path(config[key])
        if '..' in path.parts or (path.anchor and not path.is_absolute()):
            raise ValueError(f'asanize_config.py の {key} には絶対パスまたは dist 内の相対パスを指定してください。')
        folders.append((dist / path).resolve())
    releases, distribution = folders
    check_dev_folder(dist, distribution)
    local_package = (dist / f'Asanize_v{__version__}').resolve()
    if releases == distribution or dist.resolve() in folders or any(p.is_relative_to(local_package) for p in folders):
        raise ValueError('リリース先、配布先、dist には別々のフォルダーを指定してください。')
    versioned = releases / f'Asanize_v{__version__}.exe'
    return ReleasePaths(versioned, distribution)


def check_dev_folder(dist, distribution):
    if (dist / distribution).resolve() == (dist / DEVELOPMENT_HOST.parent).resolve():
        raise ValueError('配布先には開発用ホストと別のフォルダーを指定してください。')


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
def install_files(package, destination, previous, *, publish_last=None):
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
        if publish_last is not None:
            files.remove(publish_last)
            files.append(publish_last)
        try:
            for name in files:
                source, target, backup = package / name, destination / name, previous / name
                replacing = target.exists()
                if replacing:
                    # A running client may still have this identical DLL open.
                    if (name.name == 'WebView2Loader.dll' and source.stat().st_size == target.stat().st_size
                            and source.read_bytes() == target.read_bytes()):
                        continue
                    backup.parent.mkdir(parents=True, exist_ok=True)
                if publish_last is None:
                    if replacing:
                        target.replace(backup)
                    installed.append((target, backup))
                    source.replace(target)
                else:
                    if replacing:
                        # Keep the shared EXE visible until the atomic replacement succeeds.
                        shutil.copyfile(target, backup)
                        source.replace(target)
                    else:
                        # Windows rename refuses to overwrite a concurrent first publication.
                        source.rename(target)
                    installed.append((target, backup))
            yield files
        except BaseException:
            failure = None
            for target, backup in reversed(installed):
                try:
                    if backup.exists():
                        backup.replace(target)
                    else:
                        target.unlink(missing_ok=True)
                except OSError as error:
                    failure = error
            if failure:
                if not previous.exists():
                    raise failure
                recovery = previous.parent.parent / ('recovery-' + uuid.uuid4().hex)
                previous.rename(recovery)
                raise RuntimeError(f'元のファイルを復元できません。退避先  {recovery}') from failure
            raise
        directories.pop_all()


def launcher_exists(path):
    if path.is_symlink() or path.is_junction():
        raise OSError(f'ランチャーの出力先にリンクがあります。 {path}')
    if path.is_dir():
        raise IsADirectoryError(f'ランチャーと同名のフォルダーがあります。 {path}')
    return path.is_file()


def publish(dist, publication, launcher):
    """Stage on each destination volume. The EXE's final name makes it discoverable."""
    versioned, distribution = publication
    resources = versioned.with_suffix('')
    # An exclusive directory serializes publishers of this version on a shared drive.
    release_stage = versioned.parent / ('.' + resources.name + '.publishing')
    package = release_stage / 'package'
    staged_resources = package / resources.name
    # Inherit the share's permissions. TemporaryDirectory is private on Windows 3.13+.
    target = distribution / 'Asanize.exe'
    staged_launcher = distribution / ('.asanize-' + uuid.uuid4().hex)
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
        staged_resources.mkdir(parents=True)
        shutil.copyfile(native / 'WebView2Loader.dll', staged_resources / 'WebView2Loader.dll')
        shutil.copyfile(native / 'Asanize.exe', package / versioned.name)
        if isinstance(publication, ReleasePaths) and release_state(versioned) != publication.expected:
            raise FileExistsError(f'ビルド中にリリース先が変更されました。 {versioned}')
        with install_files(package, versioned.parent, release_stage / 'previous', publish_last=Path(versioned.name)):
            if staged_launcher:
                # Windows rename fails if a concurrent build already installed a launcher.
                try:
                    staged_launcher.rename(target)
                except FileExistsError:
                    if not launcher_exists(target):
                        raise
        directories.pop_all()


def install_package(package, dist, stage, publication=None, *, report=None):
    launcher = None
    if not publication and (package / DEVELOPMENT_HOST).is_file():
        # Never replace an existing distribution launcher from a previous configuration.
        host = dist / DEVELOPMENT_HOST
        if host.exists() and not host.with_name('WebView2Loader.dll').is_file():
            raise FileExistsError(f'開発用ホストの出力先に別の EXE があります。 {host}')
    if publication:
        versioned, distribution = publication
        if report:
            report.start(94, '配布用ランチャーの準備')
        if not launcher_exists(distribution / 'Asanize.exe'):
            launcher = build_launcher(stage, versioned.parent, report=report)
        elif report:
            report.finish('既存のファイルを使用')
    if report:
        report.start(97, '成果物の配置')
    with install_files(package, dist, stage / 'previous'):
        if publication:
            publish(dist, publication, launcher)


def verify_package(package, stage, report, mode):
    """Check the payload before touching dist. Do not open the UI or connect to Asana."""
    native = package / f'Asanize_v{__version__}' / 'native'
    for name in ('Asanize.exe', 'WebView2Loader.dll', 'paths.public.json'):
        data = (native / name).read_bytes()
        if not data or data != (stage / 'native' / name).read_bytes():
            raise RuntimeError(f'配布ファイル {name} が生成元と一致しません。')
        if mode == 'development' and name != 'paths.public.json':
            if (package / DEVELOPMENT_HOST.parent / name).read_bytes() != data:
                raise RuntimeError(f'開発用ホストの {name} が生成元と一致しません。')
    run([package / 'Asanize.exe', '--check-build'], report=report)


def build(mode, report=None):
    report = report or BuildReport()
    report.start(2, 'Python 環境の確認')
    if sys.version_info < (3, 12) or sys.maxsize <= 2**32:
        raise RuntimeError('Python 3.12 以降の64ビット版が必要です。')
    report.record(f'Python  {sys.executable}')
    report.finish(f'{sys.version.split()[0]} / 64 bit / {sys.platform}')
    report.start(4, 'ビルド設定の確認')
    config, oauth = build_settings(ROOT)
    if oauth:
        report.secrets = tuple(oauth.values())
    dist = ROOT / 'dist'
    artifacts = {'本体': dist / 'Asanize.exe'}
    publication = None
    if mode == 'release':
        report.start(5, 'リリース先と配布先の確認')
        publication = release_paths(config, dist)
        versioned, distribution = publication
        config.update(releaseFolder=str(versioned.parent), distributionFolder=str(distribution))
        artifacts.update({'リリース先': versioned, '配布用ランチャー': distribution / 'Asanize.exe'})
        if versioned.exists():
            report.finish('同じ版を上書き')
    else:
        check_dev_folder(dist, config.get('distributionFolder', 'distribution'))
        config['distributionFolder'] = ''

    # Only clean up a staging directory created by this invocation.
    stage = ROOT / STAGING
    stage.mkdir(parents=True)
    try:
        report.start(7, '依存ライブラリの確認')
        ensure_build_dependencies(report)
        report.start(12, 'WebView2 SDK の検証と配置')
        prepare_webview2.prepare(stage / 'native')
        report.start(15, 'C# ホストの生成')
        build_native(stage, config, oauth, report=report)
        report.start(30, 'PyInstaller の準備')
        freeze(stage, report)
        report.start(88, 'ビルド情報の作成')
        package = stage / 'package/Asanize'
        assemble(package, mode)
        report.start(91, 'EXE の起動と同梱物の検証')
        verify_package(package, stage, report, mode)
        install_package(package, dist, stage, publication, report=report)
    finally:
        shutil.rmtree(stage)
    return artifacts


def choose_mode():
    answer = input('  [0] リリース（Enter）    [1] 開発    [Q] 中止  > ').strip()
    if not sys.stdin.isatty():
        print()
    if answer.lower() == 'q':
        raise KeyboardInterrupt
    if answer not in ('', '0', '1'):
        raise ValueError('0 または 1 を選んでください。')
    return 'development' if answer == '1' else 'release'


def execute(mode, report):
    artifacts = {}
    start = perf_counter()
    try:
        mode = mode or choose_mode()
        report.console.banner()
        report.console.title(mode)
        report.record(f'Asanize Windows EXE Builder  {mode}  v{__version__}')
        start = perf_counter()
        artifacts = build(mode, report)
        code, reason = 0, ''
    except (KeyboardInterrupt, EOFError) as error:
        code, reason = 130, str(error)
    except (OSError, ValueError, RuntimeError, subprocess.SubprocessError) as error:
        code, reason = 1, error
    report.result(ROOT, code, perf_counter() - start, artifacts, reason)
    return code


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--mode', type=str.lower, choices=('development', 'release'))
    parser.add_argument('--pause', action=argparse.BooleanOptionalAction, default=True,
                        help='対話端末で終了時にキー入力を待つ')
    args = parser.parse_args()
    if not sys.stdout.isatty() and hasattr(sys.stdout, 'reconfigure'):
        sys.stdout.reconfigure(encoding='utf-8')
    with terminal_colors() as ansi:
        console = Console(ansi)
        try:
            folder = ROOT / 'build/logs'
            folder.mkdir(parents=True, exist_ok=True)
            path = folder / f'build_{datetime.now():%Y%m%d_%H%M%S}_{uuid.uuid4().hex[:8]}.log'
            with path.open('x', encoding='utf-8', newline='\n', buffering=1) as log:
                code = execute(args.mode, BuildReport(console, log))
        except OSError as error:
            console.line('ビルド失敗', f'詳細ログに書き込めません。{error}', ERROR)
            code = 1
        if args.pause:
            try:
                console.close()
            except (KeyboardInterrupt, OSError, ValueError):
                # Closing effects cannot change the status of a completed build.
                pass
        return code


if __name__ == '__main__':
    raise SystemExit(main())
