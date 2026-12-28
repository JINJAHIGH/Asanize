# WebView2 SDK 1.0.4402.50

ビルド用に [Microsoft.Web.WebView2 の公式 NuGet パッケージ](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4402.50) から次の3ファイルだけを無加工で収録しています。

- `lib/net462/Microsoft.Web.WebView2.Core.dll`
- `lib/net462/Microsoft.Web.WebView2.WinForms.dll`
- `runtimes/win-x64/native/WebView2Loader.dll`

取得元の nupkg の SHA-256 は `ce932a5fc2e49a050839434eec3d31f8ff0b7cb8e2ffcc79cb541b256f4b1f2b` です。更新時は3ファイル、`scripts/prepare_webview2.py` のバージョンとハッシュ、パッケージ直下の [LICENSE.txt](../../licenses/WebView2-LICENSE.txt) と [NOTICE.txt](../../licenses/WebView2-NOTICE.txt) を合わせて更新してください。

ビルド時に NuGet への接続は不要です。アプリはインストール済みの WebView2 Runtime を使います。
