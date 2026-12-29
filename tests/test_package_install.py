import tempfile
import unittest
from pathlib import Path, PureWindowsPath
from unittest.mock import patch

from scripts.build import __version__, build_environment, install_package, release_paths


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
        install_package(self.package, self.dist, self.stage)
        self.assertEqual((self.dist / 'Asanize.exe').read_text(), 'next')
        self.assertEqual((self.previous / 'Asanize.exe').read_text(), 'old')
        self.assertEqual((history / 'old.zip').read_bytes(), b'keep')
        self.assertFalse(self.delivery.exists())

    def test_release_keeps_history_and_installs_launcher_once(self):
        history = self.dist / 'releases'
        history.mkdir()
        previous = history / 'Asanize_v0.0.1.exe'
        previous.write_text('keep')
        self.delivery.mkdir()
        (self.delivery / 'other').write_text('preserve')
        self.publish().assert_called_once_with(self.stage, history)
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
        with self.assertRaisesRegex(FileExistsError, 'リリース済み'):
            release_paths(self.paths, self.dist)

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
