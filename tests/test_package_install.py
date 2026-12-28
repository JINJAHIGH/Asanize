import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

from scripts.build import install_package


class PackageInstallTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.package, self.dist, self.previous = (Path(folder.name) / p for p in ('new', 'dist', 'previous'))
        for base, content in [(self.package, 'next'), (self.dist, 'old')]:
            base.mkdir()
            for name in ('a.cmd', 'b.exe', 'c.md'):
                (base / name).write_text(content)

    def test_development_preserves_release_history(self):
        history = self.dist / 'releases'
        history.mkdir()
        (history / 'old.zip').write_bytes(b'keep')
        install_package(self.package, self.dist, self.previous)
        self.assertEqual((self.dist / 'b.exe').read_text(), 'next')
        self.assertEqual((self.previous / 'b.exe').read_text(), 'old')
        self.assertEqual((history / 'old.zip').read_bytes(), b'keep')

    def test_release_includes_only_new_package(self):
        (self.dist / 'other').write_text('preserve')
        release = self.dist.parent / '配布' / 'Petal-1.0.0.zip'
        install_package(self.package, self.dist, self.previous, release)
        with zipfile.ZipFile(release) as archive:
            self.assertEqual(archive.namelist(), ['a.cmd', 'b.exe', 'c.md'])
            self.assertEqual(archive.read('b.exe'), b'next')
        self.assertEqual((self.dist / 'other').read_text(), 'preserve')

    def test_busy_executable_rolls_back(self):
        replace = Path.replace

        def locked(path, target):
            if path == self.package / 'b.exe':
                raise PermissionError('exe in use')
            return replace(path, target)

        release = self.dist.parent / 'Petal-1.0.0.zip'
        with patch.object(Path, 'replace', locked), self.assertRaises(PermissionError):
            install_package(self.package, self.dist, self.previous, release)
        self.assertEqual([p.read_text() for p in self.dist.iterdir()], ['old'] * 3)
        self.assertFalse(release.exists())
        self.assertEqual(list(release.parent.glob('*.tmp')), [])
