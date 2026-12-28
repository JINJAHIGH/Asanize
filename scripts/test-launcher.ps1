# 本体とEdgeを起動しない、固定名CMDの起動試験。
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$folder=Join-Path $root ('build/launcher-test-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($folder) | Out-Null
$target=Join-Path $folder 'ReadyFixture.exe'
Add-Type -TypeDefinition @'
using System;
using System.IO;
public static class Fixture {
    public static void Main() {
        File.WriteAllText(Environment.GetCommandLineArgs()[0]+".ok", "ok");
    }
}
'@ -OutputAssembly $target -OutputType WindowsApplication
$OutputEncoding=[Text.UTF8Encoding]::new($false)
Push-Location $root
try {
    @'
from pathlib import Path
import shutil, subprocess, sys, time
from asanize.release import write_launcher, __version__

base = Path(sys.argv[1])
releases = base / '日本語 空白 & %TEMP% !'
releases.mkdir()
for folder, target, source in [
    (base, base / 'Asanize.exe', None),
    (base / 'distribution', releases / f'Asanize_v{__version__}.exe', releases),
]:
    shutil.copyfile(base / 'ReadyFixture.exe', target)
    write_launcher(folder, release_folder=source)
    subprocess.run(['cmd.exe', '/d', '/c', 'Asanize_START.cmd'], cwd=folder, check=True, timeout=10)
    for _ in range(100):
        if target.with_suffix('.exe.ok').exists():
            break
        time.sleep(.05)
    else:
        raise RuntimeError(target)
'@ | & .venv-build/Scripts/python.exe - $folder
    if ($LASTEXITCODE) { throw '模擬EXEの起動に失敗しました' }
    Write-Output '開発用・配布用CMDからの直接起動に成功（模擬EXE）'
} finally {
    Pop-Location
}
