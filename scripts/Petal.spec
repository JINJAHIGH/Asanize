"""Windows onefile build. Keep Python analysis independent of the C# rebuild."""
from pathlib import Path

root = Path(SPECPATH).parent
stage = Path(DISTPATH).parent
app = Analysis([str(root / 'petal.py')])
host = ('native/Petal.exe', str(stage / 'native/Petal.exe'), 'DATA')
paths = ('native/paths.public.json', str(stage / 'native/paths.public.json'), 'DATA')
exe = EXE(
    PYZ(app.pure), app.scripts, app.binaries, app.datas, [host, paths],
    name='Petal', console=False, upx=False,
    icon=str(root / 'assets/petal.ico'), version=str(stage / 'version.txt'),
)
