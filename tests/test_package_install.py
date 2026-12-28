import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from scripts.build import __version__, install_package, release_paths


class PackageInstallTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        root = Path(folder.name).resolve()
        self.package, self.dist, self.previous = (root / p for p in ('new', 'dist', 'previous'))
        for base, content in [(self.package, 'next'), (self.dist, 'old')]:
            base.mkdir()
            for name in ('Petal_START.cmd', 'Petal.exe', 'LICENSE'):
                (base / name).write_text(content)
        self.paths = {'releaseFolder': 'releases', 'distributionFolder': str(self.dist.parent / '配布 用')}
        self.publication = release_paths(self.paths, self.dist)
        self.versioned, self.delivery = self.publication

    def publish(self):
        install_package(self.package, self.dist, self.previous, self.publication, 'D:/data')

    def test_development_preserves_release_history(self):
        history = self.dist / 'releases'
        history.mkdir()
        (history / 'old.zip').write_bytes(b'keep')
        install_package(self.package, self.dist, self.previous)
        self.assertEqual((self.dist / 'Petal.exe').read_text(), 'next')
        self.assertEqual((self.previous / 'Petal.exe').read_text(), 'old')
        self.assertEqual((history / 'old.zip').read_bytes(), b'keep')
        self.assertFalse(self.delivery.exists())

    def test_release_keeps_history_and_replaces_only_distribution_files(self):
        history = self.dist / 'releases'
        history.mkdir()
        previous = history / 'Petal_v0.0.1.exe'
        previous.write_text('keep')
        self.delivery.mkdir()
        (self.delivery / 'other').write_text('preserve')
        self.publish()
        self.assertEqual(self.versioned, history / f'Petal_v{__version__}.exe')
        self.assertEqual(set(history.iterdir()), {previous, self.versioned})
        self.assertEqual(self.versioned.read_text(), 'next')
        self.assertEqual(previous.read_text(), 'keep')
        self.assertTrue((self.delivery / 'Petal_START.cmd').is_file())
        self.assertEqual({p.name for p in self.delivery.iterdir()}, {'other', 'Petal_START.cmd'})
        launcher = (self.delivery / 'Petal_START.cmd').read_text(encoding='utf-8')
        self.assertIn('MIT License', launcher)
        self.assertIn('Apache License', launcher)
        self.assertEqual((self.delivery / 'other').read_text(), 'preserve')
        self.assertFalse(list(self.delivery.glob('*.exe')))
        with self.assertRaisesRegex(FileExistsError, 'リリース済み'):
            release_paths(self.paths, self.dist)

    def test_competing_release_is_preserved_and_launcher_rolled_back(self):
        self.delivery.mkdir()
        launcher = self.delivery / 'Petal_START.cmd'
        launcher.write_text('old launcher')
        # Another build wins after this one has checked for duplicates.
        self.versioned.parent.mkdir()
        self.versioned.write_text('other build')
        with self.assertRaises(FileExistsError):
            self.publish()
        self.assertEqual(self.versioned.read_text(), 'other build')
        self.assertEqual(list(self.versioned.parent.iterdir()), [self.versioned])
        self.assertEqual((self.dist / 'Petal.exe').read_text(), 'old')
        self.assertEqual(list(self.delivery.iterdir()), [launcher])
        self.assertEqual(launcher.read_text(), 'old launcher')

    def test_busy_executable_rolls_back(self):
        replace = Path.replace

        def locked(path, target):
            if path == self.package / 'Petal.exe':
                raise PermissionError('exe in use')
            return replace(path, target)

        with patch.object(Path, 'replace', locked), self.assertRaises(PermissionError):
            self.publish()
        self.assertEqual([p.read_text() for p in self.dist.iterdir()], ['old'] * 3)
        self.assertFalse(self.versioned.exists())
        self.assertFalse(self.delivery.exists())
