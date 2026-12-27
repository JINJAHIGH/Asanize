import tempfile
import unittest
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

    def install(self):
        error = PermissionError('busy')
        error.winerror = 5
        with patch.object(Path, 'rename', side_effect=error):
            install_package(self.package, self.dist, self.previous)

    def test_busy_directory(self):
        self.install()
        self.assertEqual((self.dist / 'b.exe').read_text(), 'next')
        self.assertEqual((self.previous / 'b.exe').read_text(), 'old')

    def test_unexpected_files_untouched(self):
        (self.dist / 'other').write_text('preserve')
        with self.assertRaises(PermissionError):
            self.install()
        self.assertEqual((self.dist / 'other').read_text(), 'preserve')
        self.assertEqual((self.dist / 'a.cmd').read_text(), 'old')

    def test_busy_executable_rolls_back(self):
        replace = Path.replace

        def locked(path, target):
            if path == self.package / 'b.exe':
                raise PermissionError('exe in use')
            return replace(path, target)

        with patch.object(Path, 'replace', locked), self.assertRaises(PermissionError):
            self.install()
        self.assertEqual([p.read_text() for p in self.dist.iterdir()], ['old'] * 3)
