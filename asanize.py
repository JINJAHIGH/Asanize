"""PyInstaller onefileエントリーポイント。UIは同梱C#ホストが所有する。"""
from asanize.runtime import main

if __name__ == '__main__':
    raise SystemExit(main())
