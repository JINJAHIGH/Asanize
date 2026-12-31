"""Asanize build terminal. Adapted from JINJAHIGH/DIVE 7de9d28 (MIT, see LICENSE)."""

import math
import os
from pathlib import Path
import re
import shutil
import sys
import time
import unicodedata
from contextlib import contextmanager
from datetime import datetime

from asanize import __version__

ACCENT = (247, 56, 71)  # #F73847, most frequent EXE icon color at alpha >= 250
BRIGHT = (255, 143, 151)
LIGHT = (255, 227, 229)
DARK = (101, 26, 40)
WHITE = (255, 255, 255)
GRAY = (139, 147, 158)
WARNING = (246, 187, 87)
ERROR = (255, 119, 119)
RESET = '\033[0m'
ESCAPES = re.compile(r'\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|(?:\x1b\[|\x9b)[0-?]*[ -/]*[@-~]')


def plain(text):
    return ESCAPES.sub('', text)


def width(text):
    return sum(2 if unicodedata.east_asian_width(c) in 'WF' else 1
               for c in plain(text) if not unicodedata.combining(c))


def pad(text, columns):
    return text + ' ' * (columns - width(text))


def mix(start, end, amount):
    return tuple(round(a + (b - a) * amount) for a, b in zip(start, end))


def rgb(color):
    return '\033[38;2;%d;%d;%dm' % color


def logo(columns, rows):
    if rows >= 16:
        normal, small = Path(__file__).with_name('title.txt').read_text(encoding='utf-8').strip('\n').split('\n\n')
        for art in ([normal, small] if rows >= 28 else [small]):
            lines = art.splitlines()
            if max(map(len, lines)) <= columns:
                return lines
    return ['Asanize'[:columns]]


def gradient(lines, glow=0):
    columns = max(map(len, lines))
    output = []
    for y, line in enumerate(lines):
        previous = None
        parts = []
        for x, char in enumerate(line):
            if char != ' ':
                level = min(1, round(20 * x / columns + 4 * y / len(lines)) / 19)
                color = mix(BRIGHT, ACCENT, level)
                if char == '▒':
                    color = mix(color, DARK, 0.48)
                if color != previous:
                    parts.append(rgb(mix(color, WHITE, glow)))
                    previous = color
            parts.append(char)
        output.append(''.join(parts) + RESET)
    return output


@contextmanager
def terminal_colors():
    if not sys.stdout.isatty() or 'NO_COLOR' in os.environ or os.environ.get('TERM') == 'dumb':
        yield False
        return
    if os.name != 'nt':
        yield True
        return
    import ctypes
    import msvcrt

    kernel = ctypes.WinDLL('kernel32', use_last_error=True)
    mode = ctypes.c_uint32()
    try:
        handle = ctypes.c_void_p(msvcrt.get_osfhandle(sys.stdout.fileno()))
        enabled = (kernel.GetConsoleMode(handle, ctypes.byref(mode))
                   and kernel.SetConsoleMode(handle, mode.value | 0x0004))
    except (OSError, ValueError, AttributeError):
        enabled = False
    try:
        yield bool(enabled)
    finally:
        if enabled:
            kernel.SetConsoleMode(handle, mode.value)


class Console:
    def __init__(self, ansi=False):
        self.ansi = ansi
        self.updating = False

    def tint(self, text, color):
        return rgb(color) + text + RESET if self.ansi else text

    def banner(self):
        if sys.stdout.isatty():
            columns, rows = shutil.get_terminal_size()
            lines = logo(max(1, columns - 1), rows)
            print('\n'.join(gradient(lines) if self.ansi else lines), flush=True)

    def title(self, mode):
        tty = sys.stdout.isatty()
        title = 'Windows EXE Builder' if tty else 'Asanize Windows EXE Builder'
        items = [self.tint(title, BRIGHT), self.tint('開発用' if mode == 'development' else 'リリース用', WHITE),
                 self.tint(f'v{__version__}', BRIGHT)]
        divider = self.tint('  ·  ', GRAY)
        if tty and width(divider.join(items)) + 2 >= shutil.get_terminal_size().columns:
            print('  ' + items.pop(0))
        print('  ' + divider.join(items) + '\n', flush=True)

    def line(self, mark, body, color=BRIGHT, *, updating=False):
        stamp = datetime.now().strftime('%H:%M:%S')
        text = self.tint(f'  {stamp}  ·  ', GRAY) + self.tint(mark, color) + '  ' + body
        # Never repaint a wrapped line or write cursor controls to a pipe.
        if updating and (not self.ansi or width(text) >= shutil.get_terminal_size().columns):
            return
        print(('\r\033[2K' if self.updating else '') + text, end='' if updating else '\n', flush=True)
        self.updating = updating

    def progress(self, percent, label, detail='', *, updating=False):
        body = self.tint(label, WHITE)
        if detail:
            # Shorten the environment summary on compact displays. The log keeps the full value.
            if sys.stdout.isatty() and 54 + width(detail) >= shutil.get_terminal_size().columns:
                detail = detail.partition(' / ')[0]
            color = {'失敗': ERROR, '中止': WARNING}.get(detail, WHITE if updating else GRAY)
            body = pad(body, 28) + self.tint('  ·  ', GRAY) + self.tint(detail, color)
        self.line(f'{percent:3}%', body, updating=updating)

    def close(self):
        if not (sys.stdin.isatty() and sys.stdout.isatty()):
            return
        print(self.tint('\n  キーを押すと閉じます', GRAY), end='', flush=True)
        if os.name == 'nt':
            import msvcrt
            if msvcrt.getwch() in ('\x00', '\xe0'):
                msvcrt.getwch()
        else:
            sys.stdin.read(1)
        print()
        columns, rows = shutil.get_terminal_size()
        if self.ansi and columns >= 22 and rows >= 8:
            try:
                # Draw on the alternate screen so the results remain in scrollback.
                print('\033[?1049h\033[?25l\033[2J', end='')
                shutdown(columns - 1, rows)
            finally:
                print(RESET + '\033[?2026l\033[?25h\033[?1049l', end='', flush=True)


def at(x, y, text):
    return f'\033[{y + 1};{x + 1}H{text}'


def ripple(columns, rows, progress):
    # Each Braille cell contains two columns by four rows of dots.
    radius = min(columns - 2, rows * 2 - 2) * (1 - (1 - progress) ** 2)
    dots = {}
    for i in range(math.ceil(radius * 10)):
        angle = i / radius * math.pi / 5
        x = columns + round(radius * math.cos(angle))
        y = rows // 2 * 4 + 2 + round(radius * math.sin(angle))
        cell = x // 2, y // 4
        if 0 <= y < rows * 4:
            bit = ((1, 2, 4, 64), (8, 16, 32, 128))[x % 2][y % 4]
            dots[cell] = dots.get(cell, 0) | bit
    color = rgb(mix(ACCENT, (0, 0, 0), progress))
    circle = ''.join(at(x, y, chr(0x2800 + value)) for (x, y), value in dots.items())
    center = at(columns // 2, rows // 2, '●' if progress < 0.5 else '·')
    return color + circle + rgb(mix(WHITE, DARK, progress)) + center


def shutdown(columns, rows):
    lines = logo(columns, rows)
    length = max(map(len, lines))
    left = (columns - length) // 2
    top = (rows - len(lines) - 4) // 2
    middle = rows // 2
    size = min(80, columns - 4)
    bar_y = top + len(lines) + 2

    def frame(content, seconds):
        print('\033[?2026h\033[2J' + content + RESET + '\033[?2026l', end='', flush=True)
        time.sleep(seconds)

    def bar(ratio, glow=0):
        title = 'CLOSING PROCESSES'
        cells = []
        for i in range(size):
            fill = min(8, max(0, int(ratio * size * 8) - i * 8))
            color = mix(ACCENT, LIGHT, i / size) if fill else DARK
            cells.append(rgb(mix(color, WHITE, glow)) + '░▏▎▍▌▋▊▉█'[fill])
        ink = rgb(mix(BRIGHT, WHITE, glow))
        return [
            (bar_y - 1, (columns - len(title)) // 2, ink + title),
            (bar_y, (columns - size) // 2, ''.join(cells)),
            (bar_y + 1, (columns - 5) // 2, ink + f'{int(ratio * 100):3} %'),
        ]

    def logo_rows(glow=0):
        return [(top + i, left, line) for i, line in enumerate(gradient(lines, glow))]

    def render(items):
        return ''.join(at(x, y, line) for y, x, line in items)

    background = ''
    for y, x, line in logo_rows():
        background += at(x, y, line)
        frame(background + at(x, y + 1, rgb(LIGHT) + '▔' * length), 0.025)
    start = time.monotonic()
    while True:
        ratio = min(1.0, time.monotonic() - start)
        frame(background + render(bar(ratio)), 0.02)
        if ratio == 1:
            break
    time.sleep(0.2)
    for glow in (0.8, 0.4, 0.0):
        frame(render(logo_rows(glow) + bar(1, glow)), 0.05)

    # CRT shutdown: collapse vertically, contract the bright line, fade the ripple.
    for i in range(1, 17):
        t = i / 16
        scale = 1 - t ** 2.2
        half = round(middle * scale)
        content = ''
        for y, x, line in logo_rows(t * t) + bar(1, t * t):
            content += at(x, middle + round((y - middle) * scale), line)
        edge = rgb(mix(DARK, WHITE, t))
        content += at(0, middle - half, edge + '▀' * columns)
        if middle + half < rows:
            content += at(0, middle + half, edge + '▄' * columns)
        frame(content, 0.025)
    for i in range(19):
        span = max(2, round(columns * (1 - i / 18) ** 2.2))
        line = ''.join(rgb(mix(WHITE, ACCENT, (2 * x / (span - 1) - 1) ** 2)) + '━' for x in range(span))
        glow = int(span * 0.8)
        content = at((columns - span) // 2, middle, line) + rgb(DARK)
        content += at((columns - glow) // 2, middle - 1, '▁' * glow)
        content += at((columns - glow) // 2, middle + 1, '▔' * glow)
        frame(content, 0.018)
    for i in range(1, 17):
        frame(ripple(columns, rows, i / 16), 0.035)
