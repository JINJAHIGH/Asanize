"""Asanize の開発用 EXE、版別 EXE と配布ランチャーを作る。"""
import argparse
from contextlib import contextmanager
import hashlib
from importlib import metadata
import json
import os
from pathlib import Path
import shutil
import site
import subprocess
import sys
import tempfile
from time import perf_counter
import uuid

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from asanize import __version__
from asanize.release import build_settings, write_host_inputs, write_launcher, launcher_text
from scripts import prepare_webview2


BANNER = '    A S A N I Z E    /    WINDOWS BUILD    x64'

COLOR = sys.stdout.isatty() and ('WT_SESSION' in os.environ or 'TERM' in os.environ)


def paint(text, color):
    return f'\033[1;{color}m{text}\033[0m' if COLOR else text


def progress(percent, label):
    done = percent // 5
    bar = paint('#' * done, 96) + '.' * (20 - done)
    print(f'  [{bar}] {percent:3}%   {label}', flush=True)


def run(args):
    subprocess.run([str(arg) for arg in args], cwd=ROOT, check=True)


def pyinstaller_license():
    """Use the current Python. Only invoke pip on a new build machine."""
    try:
        files = metadata.files('pyinstaller')
    except metadata.PackageNotFoundError:
        print('  PyInstaller を初回インストールしています。', flush=True)
        run([sys.executable, '-m', 'pip', 'install', '--disable-pip-version-check',
             '-r', ROOT / 'requirements-build.txt'])
        # A non-admin install may have just created the user site directory.
        if site.ENABLE_USER_SITE and site.getusersitepackages() not in sys.path:
            sys.path.append(site.getusersitepackages())
        files = metadata.files('pyinstaller')
    for file in files or ():
        if file.name == 'COPYING.txt':
            return file.locate()
    return None


def compiler_folder(root):
    # resolve() also expands the drive temporarily mapped by the BAT's pushd.
    if root.drive.startswith('\\\\'):
        key = hashlib.sha256(str(root).casefold().encode('utf-8')).hexdigest()[:16]
        return Path(os.environ['LOCALAPPDATA']) / 'Asanize/Build' / key
    return root / 'build'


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


def freeze(stage, package):
    number = (*map(int, __version__.split('.')), 0)
    version = stage / 'version.txt'
    version.write_text(f"""VSVersionInfo(
  ffi=FixedFileInfo(filevers={number}, prodvers={number}, mask=0x3f, flags=0,
                    OS=0x40004, fileType=1, subtype=0, date=(0,0)),
  kids=[StringFileInfo([StringTable('041104B0', [
    StringStruct('FileDescription','Asanize'), StringStruct('ProductName','Asanize'),
    StringStruct('FileVersion','{__version__}'), StringStruct('ProductVersion','{__version__}')])]),
    VarFileInfo([VarStruct('Translation',[1041,1200])])])""", encoding='utf-8')
    os.environ['ASANIZE_BUILD_VERSION'] = __version__
    run([sys.executable, '-m', 'PyInstaller', '--noconfirm', '--log-level', 'WARN',
         '--distpath', package, '--workpath', stage.parent / 'pyinstaller', ROOT / 'scripts/Asanize.spec'])


def assemble(package, user_data_root, license_file, mode):
    write_launcher(package, user_data_root)
    shutil.copy2(ROOT / 'README.md', package / 'README.md')
    shutil.copytree(ROOT / 'docs', package / 'docs')
    (package / 'assets').mkdir()
    shutil.copy2(ROOT / 'assets/README.md', package / 'assets/README.md')
    # The verified SDK includes its own copy of the WebView2 license.
    licenses = {
        'LICENSE': ROOT / 'LICENSE',
        'licenses/animation-NOTICE.txt': ROOT / 'licenses/animation-NOTICE.txt',
        'licenses/Font-Awesome-Free-LICENSE.txt': ROOT / 'licenses/Font-Awesome-Free-LICENSE.txt',
        'licenses/WebView2-LICENSE.txt': ROOT / 'licenses/WebView2-LICENSE.txt',
        'licenses/WebView2-NOTICE.txt': ROOT / 'licenses/WebView2-NOTICE.txt',
        'licenses/Python-LICENSE.txt': Path(sys.base_prefix) / 'LICENSE.txt',
        'licenses/PyInstaller-COPYING.txt': license_file,
    }
    (package / 'licenses').mkdir()
    missing = []
    for name, source in licenses.items():
        if source and source.is_file():
            shutil.copy2(source, package / name)
        else:
            missing.append(name)
    exe = package / 'Asanize.exe'
    info = {'version': __version__, 'mode': mode, 'webview2_sdk': prepare_webview2.VERSION, 'architecture': 'x64',
            'runtime': 'installed Evergreen only', 'exe_bytes': exe.stat().st_size,
            'exe_sha256': hashlib.sha256(exe.read_bytes()).hexdigest()}
    (package / 'build-info.json').write_text(json.dumps(info, indent=2) + '\n', encoding='utf-8')
    return missing


def release_paths(config, dist):
    """Resolve relative settings once, before the EXE moves out of dist."""
    folders = []
    for key in ('releaseFolder', 'distributionFolder'):
        path = Path(config[key])
        if '..' in path.parts or (path.anchor and not path.is_absolute()):
            raise ValueError(f'asanize_config.py の {key} には絶対パスまたは dist 内の相対パスを指定してください。')
        folders.append((dist / path).resolve())
    releases, distribution = folders
    if releases == distribution or dist.resolve() in folders:
        raise ValueError('リリース先、配布先、dist には別々のフォルダーを指定してください。')
    versioned = releases / f'Asanize_v{__version__}.exe'
    if versioned.exists():
        raise FileExistsError(f'{versioned.name} はリリース済みです。版番号を上げてください。\n  {versioned}\n  同じ版での確認には開発モードを使えます。')
    return versioned, distribution


@contextmanager
def install_files(package, destination, previous, *, public=False):
    """Roll back only the files changed by this build if a later step fails."""
    created = []
    files = []
    for path in [package, *sorted(package.rglob('*'))]:
        name = path.relative_to(package)
        target = destination / name
        if target.is_symlink() or target.is_junction():
            raise OSError(f'出力先にリンクがあります。 {target}')
        if path.is_dir():
            if not target.exists():
                target.mkdir()
                created.append(target)
            elif not target.is_dir():
                raise NotADirectoryError(target)
        elif target.is_dir():
            raise IsADirectoryError(f'ファイルと同名のフォルダーがあります。 {target}')
        else:
            files.append(name)
    installed = []
    try:
        for name in files:
            target, backup = destination / name, previous / name
            if target.exists():
                backup.parent.mkdir(parents=True, exist_ok=True)
                if public:
                    # Keep the old launcher usable right up to atomic replacement.
                    shutil.copyfile(target, backup)
                else:
                    target.replace(backup)
            if not public:
                installed.append((target, backup))
            (package / name).replace(target)
            if public:
                installed.append((target, backup))
        yield files
    except BaseException:
        try:
            for target, backup in reversed(installed):
                if backup.exists():
                    backup.replace(target)
                else:
                    target.unlink(missing_ok=True)
            for directory in reversed(created):
                directory.rmdir()
        except OSError as error:
            recovery = previous.parent.parent / ('recovery-' + uuid.uuid4().hex)
            previous.rename(recovery)
            raise RuntimeError(f'元のファイルを復元できません。退避先  {recovery}') from error
        raise


def publish(dist, versioned, distribution, user_data_root):
    """Stage on each destination volume. The EXE's final name makes it discoverable."""
    versioned.parent.mkdir(parents=True, exist_ok=True)
    distribution.mkdir(parents=True, exist_ok=True)
    token = uuid.uuid4().hex
    resources = versioned.with_suffix('')
    staged_resources = resources.parent / ('.asanize-' + token)
    pending = versioned.with_suffix(f'.{token}.tmp')
    # Inherit the share's permissions. TemporaryDirectory is private on Windows 3.13+.
    stage = distribution / f'.asanize-{token}'
    stage.mkdir()
    try:
        delivery = stage / 'new'
        write_launcher(delivery, user_data_root, release_folder=versioned.parent)
        shutil.copytree(dist / resources.name, staged_resources)
        shutil.copyfile(dist / 'Asanize.exe', pending)
        with install_files(delivery, distribution, stage / 'previous', public=True):
            # Windows rename refuses to overwrite a competing publisher's EXE.
            staged_resources.rename(resources)
            try:
                pending.rename(versioned)
            except OSError:
                resources.rename(staged_resources)
                raise
    finally:
        if staged_resources.exists():
            shutil.rmtree(staged_resources)
        pending.unlink(missing_ok=True)
        shutil.rmtree(stage)


def install_package(package, dist, previous, publication=None, user_data_root=None):
    with install_files(package, dist, previous):
        if publication:
            publish(dist, *publication, user_data_root)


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
    work = compiler_folder(ROOT)
    work.mkdir(parents=True, exist_ok=True)
    for key in ('TMP', 'TEMP', 'TMPDIR'):
        os.environ[key] = str(work)
    license_file = pyinstaller_license()
    progress(2, '単体試験')
    run([sys.executable, '-m', 'unittest', 'discover', '-s', 'tests', '-v'])
    # Keep the publication staging area on the same volume as dist for rollback.
    stage = ROOT / 'build/staging'
    stage.mkdir(parents=True)
    try:
        package = stage / 'package'
        with tempfile.TemporaryDirectory(dir=work, prefix='compile-') as folder:
            scratch = Path(folder)
            progress(5, 'WebView2 SDK  /  同梱 DLL')
            prepare_webview2.prepare(scratch / 'native')
            progress(15, 'C# ホスト')
            build_native(scratch, config, oauth)
            progress(35, 'PyInstaller  /  Asanize.exe')
            freeze(scratch, scratch / 'package')
            shutil.move(scratch / 'package/Asanize', package)
        progress(85, 'ランチャーとライセンス')
        missing = assemble(package, config['userDataRoot'], license_file, mode)
        if not publication:
            releases = (dist / config['releaseFolder']).resolve()
            update = launcher_text(user_data_root=config['userDataRoot'], release_folder=releases)
            (package / 'Asanize_UPDATE.cmd').write_bytes(update.encode('utf-8'))
        progress(95, '版別 EXE と配布ランチャーを配置' if publication else 'dist を更新')
        install_package(package, dist, stage / 'previous', publication, config['userDataRoot'])
    finally:
        shutil.rmtree(stage)
    progress(100, paint(f'ビルド完了  {perf_counter() - started:.1f} 秒', 92))
    print(f'\n  EXE   {dist / "Asanize.exe"}')
    if publication:
        print(f'  リリース   {versioned}')
        print(f'  配布用     {distribution / "Asanize_START.cmd"}')
    if missing:
        print(paint('  配布前に不足しているライセンス・NOTICEを補ってください。', 93))
        print('  ' + '、'.join(missing))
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
    except (OSError, ValueError, RuntimeError, metadata.PackageNotFoundError, subprocess.CalledProcessError) as error:
        print(paint(f'\n  ビルド失敗    {error}', 91), file=sys.stderr)
        raise SystemExit(1)
