import io
import os
import re
import unittest
from unittest.mock import patch

from asanize import __version__
from scripts import build_console as terminal


class BuildConsoleTests(unittest.TestCase):
    def setUp(self):
        self.out = self.enterContext(patch('sys.stdout', new_callable=io.StringIO))
        self.out.isatty = lambda: True
        self.size = self.enterContext(patch('shutil.get_terminal_size', return_value=os.terminal_size((80, 30))))

    def test_logo_fits_width_and_height(self):
        for columns, rows, lines in [(79, 30, 8), (79, 24, 4), (60, 30, 4), (30, 30, 1), (79, 10, 1)]:
            with self.subTest(columns=columns, rows=rows):
                art = terminal.logo(columns, rows)
                self.assertEqual(len(art), lines)
                self.assertLessEqual(max(map(terminal.width, art)), columns)
                if lines == 1:
                    self.assertEqual(art, ['Asanize'])
                else:
                    painted = '\n'.join(terminal.gradient(art))
                    self.assertIn(terminal.rgb(terminal.ACCENT), painted)
                    self.assertEqual(terminal.plain(painted), '\n'.join(art))

    def test_progress_updates_in_place_with_stable_columns(self):
        console = terminal.Console(ansi=True)
        for percent, label in [(2, 'Python 環境'), (43, 'Ｃ# ﾎｽﾄの作成'), (100, '成果物の配置')]:
            console.progress(percent, label, '処理中', updating=True)
            console.progress(percent, label, '0.3秒')
        output = self.out.getvalue()
        self.assertEqual(output.count('\n'), 3)
        self.assertEqual(output.count('\r\033[2K'), 3)
        self.assertEqual(terminal.width('Ｃ# ﾎｽﾄの作成'), 13)
        for row in terminal.plain(output).splitlines():
            self.assertRegex(row, r'^  \d\d:\d\d:\d\d  ·  [ 0-9]{3}%  ')
            left, detail = row.rsplit('  ·  ', 1)
            self.assertEqual(terminal.width(left), 21 + 28)
            self.assertIn(detail, ('処理中', '0.3秒'))
        console.progress(100, '完了')
        self.assertEqual(terminal.plain(self.out.getvalue()).splitlines()[-1].count('·'), 1)

    def test_narrow_window_skips_repainting(self):
        self.size.return_value = os.terminal_size((45, 20))
        console = terminal.Console(ansi=True)
        console.progress(20, 'DLL の収集', '処理中', updating=True)
        console.progress(20, 'DLL の収集', '0.1秒未満')
        self.assertNotIn('処理中', self.out.getvalue())
        self.assertIn('0.1秒未満', self.out.getvalue())

    def test_plain_output_for_no_color_and_redirect(self):
        for tty in (True, False):
            with self.subTest(tty=tty), patch.dict(os.environ):
                self.out.seek(0)
                self.out.truncate()
                self.out.isatty = lambda: tty
                if tty:
                    os.environ['NO_COLOR'] = '1'
                else:
                    os.environ.pop('NO_COLOR', None)
                with terminal.terminal_colors() as ansi:
                    console = terminal.Console(ansi)
                    console.banner()
                    console.title('release')
                    console.progress(2, '環境', '処理中', updating=True)
                    console.progress(2, '環境', '0.2秒')
                    if not tty:
                        console.close()
                output = self.out.getvalue()
                self.assertNotRegex(output, r'\x1b|\r|処理中|キーを押す')
                self.assertIn(f'Windows EXE Builder  ·  リリース用  ·  v{__version__}', output)
                self.assertIn('0.2秒', output)

    def test_shutdown_sequence(self):
        with patch.object(terminal, 'time') as clock:
            clock.monotonic.return_value = 0

            def advance(seconds):
                clock.monotonic.return_value += seconds

            clock.sleep.side_effect = advance
            terminal.shutdown(79, 30)
            self.assertAlmostEqual(clock.monotonic(), 3.0, delta=0.3)
        frames = self.out.getvalue().split('\033[?2026h')[1:]
        self.assertTrue(all(frame.endswith('\033[?2026l') for frame in frames))
        visible = [terminal.plain(frame) for frame in frames]
        self.assertIn('▔', visible[0])
        bars = [frame for frame in visible if 'CLOSING PROCESSES' in frame]
        values = [int(re.search(r'(\d+) %', frame)[1]) for frame in bars]
        self.assertEqual((values[0], values[-1]), (0, 100))
        self.assertEqual(values, sorted(values))
        self.assertIn('░', bars[0])
        self.assertIn('█' * 20, bars[values.index(100)])
        self.assertTrue(any('▀' * 79 in frame for frame in visible))
        spans = [frame.count('━') for frame in visible if '━' in frame]
        self.assertGreater(spans[0], spans[-1])
        self.assertEqual(spans, sorted(spans, reverse=True))
        self.assertTrue(any('●' in frame for frame in visible))
        self.assertRegex(visible[-1], r'[\u2801-\u28ff]')
        self.assertIn('·', visible[-1])

    def test_interrupted_shutdown_restores_cursor_and_screen(self):
        keys = self.enterContext(patch('sys.stdin', io.StringIO('x')))
        keys.isatty = lambda: True
        if os.name == 'nt':
            self.enterContext(patch('msvcrt.getwch', return_value='x'))
        with patch.object(terminal, 'shutdown', side_effect=KeyboardInterrupt), self.assertRaises(KeyboardInterrupt):
            terminal.Console(ansi=True).close()
        output = self.out.getvalue()
        for before, after in [('?25l', '?25h'), ('?1049h', '?1049l')]:
            self.assertLess(output.index(before), output.index(after))
