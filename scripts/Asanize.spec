"""Windows onedir build. Keep Python analysis independent of the C# rebuild."""
import os
from pathlib import Path

root = Path(SPECPATH).parent
stage = Path(DISTPATH).parent
app = Analysis([str(root / 'asanize.py')])
host = ('native/Asanize.exe', str(stage / 'native/Asanize.exe'), 'DATA')
paths = ('native/paths.public.json', str(stage / 'native/paths.public.json'), 'DATA')
version = os.environ['ASANIZE_BUILD_VERSION']
exe = EXE(
    PYZ(app.pure), app.scripts, [], exclude_binaries=True,
    contents_directory='Asanize_v' + version,
    name='Asanize', console=False, upx=False,
    icon=str(root / 'assets/asanize.ico'), version=str(stage / 'version.txt'),
)

loader = ('native/WebView2Loader.dll', str(stage / 'native/WebView2Loader.dll'), 'DATA')
bundle = COLLECT(exe, app.binaries, app.datas, [host, paths, loader], name='Asanize', upx=False)
