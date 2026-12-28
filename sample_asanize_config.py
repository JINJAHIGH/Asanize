# このファイルを asanize_config.py に名前変更してから編集してください。
# パスは r"..." で囲み、末尾のバックスラッシュを省きます。
# 次の2つは dist からの相対パス、絶対パス、または UNC を指定できます。
releaseFolder = r"releases"            # バージョン別の Asanize_vX.Y.Z.exe
distributionFolder = r"distribution"  # リリース時のランチャー Asanize_START.cmd の配布先
userDataRoot = r"D:\Asanize\Users"       # 例  r"\\server\share\Asanize\Users"
notificationWorkspaceId = ""          # 通知対象のワークスペースID。空欄ならすべて。例 "123456789"

# Asana の OAuth を使用する場合だけ両方を設定します。実設定は Git に登録しません。
clientId = ""
clientSecret = ""
