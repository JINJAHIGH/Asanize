using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

internal sealed partial class LocalData
{
    // Preserve files left by previous versions until the user explicitly erases all data.
    const string LegacyHistoryFile = "task-history.json";

    internal void ResetSettings(string target)
    {
        RequireStorage();
        if (preferencesWarning != null && target != "all")
            throw new InvalidOperationException("現在の設定を読み込めないため、一部だけをリセットできません。");

        var defaults = new Options();
        var next = Settings.Copy();
        switch (target) {
            case "all":
                next = defaults;
                SaveTemplateIcon(true, DateTime.MinValue);
                SaveTemplateIcon(false, DateTime.MinValue);
                Write(quickFile, "[]");
                quickOrder.Clear();
                break;
            case "startup":
                next.autoUpdate = defaults.autoUpdate;
                next.homepage = defaults.homepage;
                next.startupMode = defaults.startupMode;
                next.startupPages = defaults.startupPages;
                break;
            case "confirmations":
                next.confirmComplete = defaults.confirmComplete;
                next.confirmComment = defaults.confirmComment;
                next.confirmDeleteTask = defaults.confirmDeleteTask;
                next.confirmCreateTask = defaults.confirmCreateTask;
                next.confirmRemoveMember = defaults.confirmRemoveMember;
                next.confirmDueUpdate = defaults.confirmDueUpdate;
                next.confirmDueClear = defaults.confirmDueClear;
                next.confirmRename = defaults.confirmRename;
                next.confirmInvite = defaults.confirmInvite;
                next.confirmDash = defaults.confirmDash;
                next.confirmDeleteComment = defaults.confirmDeleteComment;
                break;
            case "appearance":
                next.theme = defaults.theme;
                next.animations = defaults.animations;
                next.detailCompletionOnly = defaults.detailCompletionOnly;
                next.rocket = defaults.rocket;
                break;
            case "tabs":
                next.tabs = defaults.tabs;
                next.vertical = defaults.vertical;
                next.compact = defaults.compact;
                next.autoName = defaults.autoName;
                break;
            case "dash":
            case "comments":
                bool comments = target == "comments";
                if (comments) next.commentIcon = defaults.commentIcon;
                else next.dashIcon = defaults.dashIcon;
                SaveTemplateIcon(comments, DateTime.MinValue);
                SetQuickOrder(comments, new string[0]);
                break;
            case "notifications":
                next.windowsNotifications = defaults.windowsNotifications;
                next.backgroundNotifications = defaults.backgroundNotifications;
                next.apiPollSeconds = defaults.apiPollSeconds;
                next.markReadOnClick = defaults.markReadOnClick;
                next.privacy = defaults.privacy;
                break;
            case "privacy":
                next.clipboard = defaults.clipboard;
                break;
            default:
                throw new InvalidOperationException("リセットする項目を選んでください。");
        }
        Update(next);
    }

    // Only the browser tree belongs exclusively to WebView2. The settings root
    // can be a network share with other users, backups and shared templates.
    static void CheckDirectory(string folder)
    {
        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
            if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("保存先にリンクがあるため削除できません。");
    }

    internal void CheckErasePaths(string profile, string oauth)
    {
        RequireStorage();
        foreach (string folder in new[] { paths.Settings, personalDir, commentDir, profile, oauth }) {
            CheckDirectory(folder);
            string prefix = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            if ((Path.GetFullPath(sharedDir).TrimEnd('\\') + "\\").StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("共用テンプレートと個人データの保存先が重なっています。");
        }
    }

    static void EmptyProfile(DirectoryInfo root)
    {
        if (!root.Exists) return;
        foreach (var item in root.EnumerateFileSystemInfos()) {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("リンクを検出しました。");
            var child = item as DirectoryInfo;
            if (child != null) EmptyProfile(child);
            item.Delete();
        }
        // Keep the empty root so legacy migration won't restore an older login.
    }

    internal void EraseUserData(string profile, string oauth)
    {
        CheckErasePaths(profile, oauth);
        EmptyProfile(new DirectoryInfo(profile));
        if (Directory.Exists(oauth))
            foreach (string file in Directory.EnumerateFiles(oauth))
                if (Regex.IsMatch(Path.GetFileName(file), @"\A(?:(?:grant|client)\.bin(?:\.[a-f0-9]{32})?|disconnected)\z"))
                    File.Delete(file);
        foreach (string folder in new[] { personalDir, commentDir })
            if (Directory.Exists(folder))
                foreach (string file in Directory.EnumerateFiles(folder))
                    if (Regex.IsMatch(Path.GetFileName(file), @"\A[a-f0-9]{32}\.md(?:\.[a-f0-9]{32}\.tmp)?\z"))
                        File.Delete(file);
        var names = new[] { "settings.json", LegacyHistoryFile, "favorites.json", "recent-templates.json",
            "quick-templates.json", "comment-icon.json", "dash-icon.json", "notify-unread.enabled",
            "notify-reader.enabled", "notify-stories.enabled", "notify-stories.disabled", ".startup-" + Environment.MachineName };
        foreach (string file in Directory.EnumerateFiles(paths.Settings)) {
            string name = Regex.Replace(Path.GetFileName(file), @"\.[a-f0-9]{32}\.tmp\z", "");
            if (names.Contains(name) || Regex.IsMatch(name, @"\Aopen-pages-[^\\/.]+\.json\z")) File.Delete(file);
        }
    }
}

internal sealed partial class AppSession
{
    bool erasing, notificationsDisposed;
    static readonly string LocalRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Asanize");
    static string ProfileDirectory {
        get {
#if TRANSFER_TESTS
            return Path.Combine(Program.PayloadDirectory, "profile");
#else
            return Path.Combine(LocalRoot, Program.TestMode ? "TestProfile" : "WebView2");
#endif
        }
    }

    // Called only from the local settings view after the explicit deletion prompt.
    // Keep the message pump alive until the last WebView releases the user data folder.
    internal async Task<bool> EraseAndExit()
    {
        if (Exiting || erasing || Restoring) return false;
        var environment = await EnvironmentAsync();
        string profile = ProfileDirectory;
        string oauth = Program.TestMode ? Path.Combine(Program.PayloadDirectory, "TestOAuth") : Path.Combine(LocalRoot, "OAuth");
        if (!String.Equals(Path.GetFullPath(environment.UserDataFolder).TrimEnd('\\'),
            Path.GetFullPath(profile).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("WebView2 の保存先が Asanize 専用フォルダーと異なるため削除できません。");
        Data.CheckErasePaths(profile, oauth);
        var released = new TaskCompletionSource<bool>();
        EventHandler<CoreWebView2BrowserProcessExitedEventArgs> exited = delegate { released.TrySetResult(true); };
        environment.BrowserProcessExited += exited;
        erasing = true;
        try {
            await ExitApplication();
            if (Windows.Count != 0) return false;
            Exiting = true;
            tray.Visible = false;
            activation.Stop();
            maintenance.Stop();
            Notifications.Dispose();
            notificationsDisposed = true;
            if (await Task.WhenAny(released.Task, Task.Delay(15000)) != released.Task)
                throw new TimeoutException();
            if (!Program.TestMode && Startup.Enabled) Startup.Set(false);
            await Task.Run(() => Data.EraseUserData(profile, oauth));
            if (!Program.TestMode) MessageBox.Show("Asanize の個人データを削除しました。", "Asanize");
            return true;
        } catch (Exception) {
            if (Program.TestMode || Windows.Count != 0) throw;
            MessageBox.Show("全データの削除を完了できませんでした。保存先とアクセス権を確認し、Asanize を起動し直して再度お試しください。",
                "Asanize", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        } finally {
            environment.BrowserProcessExited -= exited;
            erasing = false;
            if (Windows.Count == 0) ExitThread();
        }
    }
}
