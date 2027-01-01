import tempfile
import unittest
from pathlib import Path, PureWindowsPath
from unittest.mock import patch

from scripts.build import __version__, assemble, build_environment, install_package, release_paths


class BuildFolderTests(unittest.TestCase):
    def test_local_and_unc_work_files_stay_in_project(self):
        for name in (r'D:\tools\Asanize', r'\\server\share\開発 用\Asanize'):
            root = PureWindowsPath(name)
            env = build_environment(root)
            for key in ('TEMP', 'TMP', 'TMPDIR', 'PYINSTALLER_CONFIG_DIR', 'PIP_CACHE_DIR'):
                self.assertTrue(PureWindowsPath(env[key]).is_relative_to(root / 'build'), key)


class PackageInstallTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        root = Path(folder.name).resolve()
        self.stage = root
        self.package, self.dist, self.previous = (root / p for p in ('new', 'dist', 'previous'))
        for base, content in [(self.package, 'next'), (self.dist, 'old')]:
            base.mkdir()
            for name in ('Asanize.exe', 'LICENSE'):
                (base / name).write_text(content)
        self.paths = {'releaseFolder': 'releases', 'distributionFolder': str(self.dist.parent / '配布 用')}
        self.publication = release_paths(self.paths, self.dist)
        self.versioned, self.delivery = self.publication
        native = self.package / self.versioned.stem / 'native'
        native.mkdir(parents=True)
        (native / 'Asanize.exe').write_text('host')
        (native / 'WebView2Loader.dll').write_text('loader')

    def publish(self):
        with patch('scripts.build.build_launcher') as compile_launcher:
            fixture = self.stage / 'fixture.exe'
            fixture.write_bytes(b'launcher')
            compile_launcher.return_value = fixture
            install_package(self.package, self.dist, self.stage, self.publication)
        return compile_launcher

    def test_development_preserves_release_history(self):
        history = self.dist / 'releases'
        history.mkdir()
        (history / 'old.zip').write_bytes(b'keep')
        assemble(self.package, 'development')
        install_package(self.package, self.dist, self.stage)
        self.assertEqual((self.dist / 'Asanize.dev/Asanize.exe').read_text(), 'host')
        self.assertEqual((self.dist / 'Asanize.dev/WebView2Loader.dll').read_text(), 'loader')
        self.assertEqual((self.dist / 'Asanize.exe').read_text(), 'next')
        self.assertEqual((self.previous / 'Asanize.exe').read_text(), 'old')
        self.assertEqual((history / 'old.zip').read_bytes(), b'keep')
        self.assertFalse(self.delivery.exists())

    def test_development_host_cannot_replace_a_distribution_launcher(self):
        self.paths['distributionFolder'] = 'Asanize.dev'
        with self.assertRaises(ValueError):
            release_paths(self.paths, self.dist)
        launcher = self.dist / 'Asanize.dev/Asanize.exe'
        launcher.parent.mkdir()
        launcher.write_bytes(b'old launcher')
        assemble(self.package, 'development')
        with self.assertRaises(FileExistsError):
            install_package(self.package, self.dist, self.stage)
        self.assertEqual(launcher.read_bytes(), b'old launcher')

    def test_release_keeps_history_and_installs_launcher_once(self):
        history = self.dist / 'releases'
        history.mkdir()
        previous = history / 'Asanize_v0.0.1.exe'
        previous.write_text('keep')
        self.delivery.mkdir()
        (self.delivery / 'other').write_text('preserve')
        self.publish().assert_called_once_with(self.stage, history, report=None)
        self.assertEqual(self.versioned, history / f'Asanize_v{__version__}.exe')
        self.assertEqual(set(history.iterdir()), {previous, self.versioned, self.versioned.with_suffix('')})
        loader = self.versioned.with_suffix('') / 'WebView2Loader.dll'
        self.assertEqual(list(loader.parent.iterdir()), [loader])
        self.assertEqual(loader.read_text(), 'loader')
        self.assertEqual(self.versioned.read_text(), 'host')
        self.assertEqual((self.dist / 'Asanize.exe').read_text(), 'next')
        self.assertEqual(previous.read_text(), 'keep')
        self.assertEqual({p.name for p in self.delivery.iterdir()}, {'other', 'Asanize.exe'})
        self.assertEqual((self.delivery / 'Asanize.exe').read_bytes(), b'launcher')
        self.assertEqual((self.delivery / 'other').read_text(), 'preserve')

    def existing_release(self):
        loader = self.versioned.with_suffix('') / 'WebView2Loader.dll'
        loader.parent.mkdir(parents=True)
        loader.write_text('old loader')
        self.versioned.write_text('old host')
        self.publication = release_paths(self.paths, self.dist)
        return loader

    def test_same_version_replaces_only_the_host_and_loader(self):
        loader = self.existing_release()
        settings = loader.with_name('settings.json')
        settings.write_text('preserve')
        self.delivery.mkdir()
        launcher = self.delivery / 'Asanize.exe'
        launcher.write_bytes(b'original')

        self.publish().assert_not_called()

        self.assertEqual(launcher.read_bytes(), b'original')
        self.assertEqual(self.versioned.read_text(), 'host')
        self.assertEqual(loader.read_text(), 'loader')
        self.assertEqual(settings.read_text(), 'preserve')
        self.assertEqual(set(self.versioned.parent.iterdir()), {self.versioned, loader.parent})

    def test_locked_release_preserves_host_and_rolls_back_loader_and_dist(self):
        loader = self.existing_release()
        replace = Path.replace

        def locked(path, target):
            if target == self.versioned:
                self.assertEqual(loader.read_text(), 'loader')
                self.assertEqual(self.versioned.read_text(), 'old host')
                raise PermissionError('host in use')
            return replace(path, target)

        with patch.object(Path, 'replace', locked), self.assertRaisesRegex(PermissionError, 'host in use'):
            self.publish()

        self.assertEqual(loader.read_text(), 'old loader')
        self.assertEqual(self.versioned.read_text(), 'old host')
        self.assertEqual((self.dist / 'Asanize.exe').read_text(), 'old')
        self.assertEqual(set(self.versioned.parent.iterdir()), {self.versioned, loader.parent})
        self.assertFalse(self.delivery.exists())

    def test_launcher_failure_restores_existing_release_and_dist(self):
        loader = self.existing_release()
        rename = Path.rename

        def locked(path, target):
            if target == self.delivery / 'Asanize.exe':
                self.assertEqual(self.versioned.read_text(), 'host')
                raise PermissionError('launcher denied')
            return rename(path, target)

        with patch.object(Path, 'rename', locked), self.assertRaisesRegex(PermissionError, 'launcher denied'):
            self.publish()

        self.assertEqual(loader.read_text(), 'old loader')
        self.assertEqual(self.versioned.read_text(), 'old host')
        self.assertEqual((self.dist / 'Asanize.exe').read_text(), 'old')
        self.assertFalse(self.delivery.exists())

    def test_changed_release_is_not_overwritten_during_build(self):
        loader = self.existing_release()
        loader.write_text('another version')
        with self.assertRaises(FileExistsError):
            self.publish()
        self.assertEqual(loader.read_text(), 'another version')
        self.assertEqual(self.versioned.read_text(), 'old host')
        self.assertEqual((self.dist / 'Asanize.exe').read_text(), 'old')

    def test_identical_loader_is_left_in_place(self):
        loader = self.existing_release()
        (self.package / self.versioned.stem / 'native/WebView2Loader.dll').write_text('old loader')
        before = loader.stat()
        self.publish()
        self.assertEqual(self.versioned.read_text(), 'host')
        self.assertEqual(loader.stat().st_ino, before.st_ino)
        self.assertEqual(loader.stat().st_mtime_ns, before.st_mtime_ns)

    def test_rollback_failure_keeps_previous_loader_outside_staging(self):
        loader = self.existing_release()
        replace = Path.replace

        def locked(path, target):
            if target == self.versioned or (target == loader and 'previous' in path.parts):
                raise PermissionError('busy')
            return replace(path, target)

        with patch.object(Path, 'replace', locked), self.assertRaisesRegex(RuntimeError, '退避先'):
            self.publish()
        recovery, = self.versioned.parent.glob('recovery-*')
        self.assertEqual((recovery / self.versioned.stem / loader.name).read_text(), 'old loader')
        self.assertEqual(self.versioned.read_text(), 'old host')
        self.assertEqual((self.dist / 'Asanize.exe').read_text(), 'old')

    def test_non_file_at_release_path_is_never_replaced(self):
        self.versioned.mkdir(parents=True)
        with self.assertRaises(IsADirectoryError):
            release_paths(self.paths, self.dist)
        self.assertTrue(self.versioned.is_dir())

    def test_competing_release_and_existing_launcher_are_preserved(self):
        self.delivery.mkdir()
        launcher = self.delivery / 'Asanize.exe'
        launcher.write_text('old launcher')
        # Another build wins after this one has checked for duplicates.
        self.versioned.parent.mkdir()
        self.versioned.write_text('other build')
        with self.assertRaises(FileExistsError):
            self.publish()
        self.assertEqual(self.versioned.read_text(), 'other build')
        self.assertEqual(list(self.versioned.parent.iterdir()), [self.versioned])
        self.assertEqual((self.dist / 'Asanize.exe').read_text(), 'old')
        self.assertEqual(list(self.delivery.iterdir()), [launcher])
        self.assertEqual(launcher.read_text(), 'old launcher')

    def test_busy_executable_rolls_back(self):
        replace = Path.replace

        def locked(path, target):
            if path == self.package / 'Asanize.exe':
                raise PermissionError('exe in use')
            return replace(path, target)

        with patch.object(Path, 'replace', locked), self.assertRaises(PermissionError):
            self.publish()
        self.assertEqual([p.read_text() for p in self.dist.iterdir()], ['old'] * 2)
        self.assertFalse(self.versioned.exists())
        self.assertFalse(self.delivery.exists())
