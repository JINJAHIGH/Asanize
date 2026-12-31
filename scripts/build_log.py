"""Build events shared by the terminal and the UTF-8 diagnostic log."""
from datetime import datetime
from pathlib import Path
import re
import subprocess
from time import perf_counter

from scripts.build_console import BRIGHT, Console, ERROR, GRAY, WARNING, pad, plain


def duration(seconds):
    if seconds < 0.1:
        return '0.1秒未満'
    minutes, rest = divmod(round(seconds * 10), 600)
    return (f'{minutes}分 ' if minutes else '') + f'{rest / 10:.1f}秒'


def display_path(path, root):
    return path.relative_to(root) if path.is_relative_to(root) else path


# Hide credentials in pip URLs, command options, HTTP headers and JSON diagnostics.
URL_AUTH = re.compile(r'(?i)(\b\w+://)[^/\s@]+@')
PRIVATE_FIELD = re.compile(
    r'''(?ix)(\b(?:client[_-]?(?:id|secret)|(?:access[_-]?|refresh[_-]?)?token|password|api[_-]?key|
           authorization|bearer)\b["']?\s*(?:[=:]\s*|\s+)(?:bearer\s+|basic\s+)?)
           (?:"(?:\\.|[^"\\])*"|'[^']*'|[^\s&,;]+)''')
ERROR_LINE = re.compile(r'\b(?:ERROR|FATAL|CRITICAL)\b|: error [A-Z]+\d+|^\w+(?:Error|Exception):|^エラー')
WARNING_LINE = re.compile(r'\bWARN(?:ING)?\b|\b\w+Warning:|: warning [A-Z]+\d+|^警告')


class BuildReport:
    def __init__(self, console=None, log=None):
        self.console = console or Console()
        self.log = log
        self.secrets = ()
        self.percent = 0
        self.label = ''
        self.started = None

    def clean(self, message):
        text = plain(str(message))
        for secret in self.secrets:
            text = text.replace(secret, '***')
        text = PRIVATE_FIELD.sub(r'\1***', URL_AUTH.sub(r'\1***@', text))
        return re.sub(r'[\x00-\x08\x0b-\x1f\x7f-\x9f]', '', text)

    def record(self, message):
        if self.log:
            for line in self.clean(message).split('\n'):
                self.log.write(f'{datetime.now():%Y-%m-%d %H:%M:%S}  {line}\n')

    def start(self, percent, label):
        if percent <= self.percent:
            return
        self.finish()
        self.label, self.percent = label, percent
        self.started = perf_counter()
        self.record(f'{percent:3}%  {label}  開始')
        self.console.progress(percent, label, '処理中', updating=True)

    def finish(self, detail=''):
        if self.started is None:
            return
        elapsed = duration(perf_counter() - self.started)
        self.started = None
        self.record(f'{self.percent:3}%  {self.label}  {elapsed}  {detail}'.rstrip())
        self.console.progress(self.percent, self.label, detail or elapsed)

    def warning(self, message):
        self.record(f'警告  {message}')
        self.console.line('警告', self.clean(message), WARNING)

    def command(self, args, *, cwd, env, stages=()):
        self.record('実行  ' + subprocess.list2cmdline(args))
        first = last = cause = ''
        # Isolate Windows PowerShell's UTF-8 output setting from the caller's console.
        powershell = Path(args[0]).stem.lower() == 'powershell'
        flags = subprocess.CREATE_NO_WINDOW if powershell else 0
        # Drain both streams through one pipe. No polling, reader thread or timer.
        with subprocess.Popen(args, cwd=cwd, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                              stderr=subprocess.STDOUT, encoding='utf-8', errors='replace', creationflags=flags) as child:
            try:
                for raw in child.stdout:
                    line = self.clean(raw.rstrip('\r\n'))
                    if 'INFO: ' in line:
                        for percent, pattern, label in stages:
                            if percent > self.percent and re.search(pattern, line):
                                self.start(percent, label)
                                break
                    self.record(line)
                    if not line.strip():
                        continue
                    first = first or line
                    last = line
                    if ERROR_LINE.search(line):
                        self.console.line('エラー', line, ERROR)
                        cause = line
                    elif WARNING_LINE.search(line):
                        self.console.line('警告', line, WARNING)
                    else:
                        continue
                    if self.started is not None:
                        self.console.progress(self.percent, self.label, '処理中', updating=True)
                code = child.wait()
            finally:
                if child.poll() is None:
                    child.kill()
        self.record(f'終了コード {code}')
        if code in (130, -1073741510, 0xC000013A):
            raise KeyboardInterrupt
        if code:
            reason = cause or (first if powershell else last) or f'{Path(args[0]).name} を実行できませんでした。'
            raise RuntimeError(f'{reason}（終了コード {code}）')

    def result(self, root, code, seconds, artifacts, error=''):
        status, color = {0: ('完了', BRIGHT), 1: ('失敗', ERROR), 130: ('中止', WARNING)}[code]
        if not code:
            self.percent = 100
        self.finish(status if code else '')
        if not code and self.secrets:
            self.warning('OAuth クライアント情報を含みます。配布先を限定してください。')
        total = f'所要時間 {duration(seconds)}'
        self.console.line('ビルド' + status, self.console.tint(total, GRAY), color)
        self.record(f'ビルド{status}  {total}')
        if code:
            reason = self.clean(error) or ('操作を中止しました。' if code == 130 else '原因を特定できません。')
            stage = self.label or 'モード選択'
            self.record(f'{stage}  {reason}')
            if isinstance(error, OSError) and error.filename and error.strerror:
                target = display_path(Path(error.filename2 or error.filename), root)
                reason = self.clean(f'{error.strerror}  {target}')
            for line in f'{stage}  {reason}'.splitlines():
                print('  ' + self.console.tint(line, color))
        print()
        paths = {} if code else dict(artifacts)
        if self.log:
            paths['詳細ログ'] = Path(self.log.name)
        for label, path in paths.items():
            if path.is_file():
                display = display_path(path, root)
                self.record(f'{label}  {display}')
                print('  ' + self.console.tint(pad(label, 20), GRAY) + self.clean(display), flush=True)
