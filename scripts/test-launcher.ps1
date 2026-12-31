# ランチャー内で模擬本体を読み込む。WebView2や業務ページは開かない。
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$folder=Join-Path $root ('build/launcher-test-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($folder) | Out-Null
$env:TEMP = $env:TMP = $folder
$target=Join-Path $folder 'ReadyFixture.exe'
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
public static class Program {
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    public static void Main() { Environment.ExitCode = 1; }
    public static bool RunInLauncher(string[] args, Func<Task<bool>> ready) {
        string path = Assembly.GetExecutingAssembly().Location;
        string folder = Path.GetDirectoryName(path);
        bool first = Path.GetFileName(path) == "Asanize_v1.10.0.exe";
        if (first) {
            Thread.Sleep(3900); // Older host signals during the fall, before the reverse turn.
            ready().GetAwaiter().GetResult();
        } else {
            var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var domain = AppDomain.CurrentDomain;
            domain.SetData("Asanize.BrowserShown", shown.Task);
            IntPtr splash;
            try {
                if (!ready().Wait(10000)) return false;
                splash = (IntPtr)(domain.GetData("Asanize.OpeningWindow") ?? IntPtr.Zero);
                if (!IsWindowVisible(splash)) return false;
            } finally {
                shown.TrySetResult(true);
            }
            if (!SpinWait.SpinUntil(() => !IsWindowVisible(splash), 3000)) return false;
        }
        File.WriteAllText(path+".ok", Assembly.GetEntryAssembly().Location);
        if (first) File.Move(Path.Combine(folder,"new.tmp"),Path.Combine(folder,"Asanize_v1.10.1.exe"));
        return first;
    }
}
'@ -OutputAssembly $target -OutputType WindowsApplication
$OutputEncoding=[Text.UTF8Encoding]::new($false)
Push-Location $root
try {
    @'
from pathlib import Path
import shutil, subprocess, sys, time
from scripts.build import build_launcher

base = Path(sys.argv[1])
releases = base / '日本語 空白 & %TEMP% !'
releases.mkdir()
for name in ('Asanize_v1.9.9.exe', 'Asanize_v1.10.0.exe', 'new.tmp'):
    shutil.copyfile(base / 'ReadyFixture.exe', releases / name)
launcher = build_launcher(base, releases).rename(base / 'Asanize.exe')
subprocess.run([str(launcher), '--test-mode'], cwd=base, check=True, timeout=15)
for _ in range(200):
    if (releases / 'Asanize_v1.10.1.exe.ok').exists():
        break
    time.sleep(.05)
for version in ('1.10.0', '1.10.1'):
    marker = releases / f'Asanize_v{version}.exe.ok'
    if Path(marker.read_text(encoding='utf-8')) != launcher:
        raise RuntimeError(marker)
'@ | & .venv-build/Scripts/python.exe - $folder
    if ($LASTEXITCODE) { throw '模擬EXEの起動に失敗しました' }
    Write-Output '最新版の読み込み、再起動後の版切り替え、本体の表示通知までの起動画面の維持に成功（模擬EXE）'
} finally {
    Pop-Location
}
