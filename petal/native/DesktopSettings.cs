using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

// Startup is per PC. It is deliberately not part of portable preferences.
internal sealed class StartupLink
{
    readonly string link, tool, launcher, marker;
    readonly bool published;
    internal string Warning { get; private set; }
    internal StartupLink(string folder, string directory, string settings, string distribution = null)
    {
        published = !String.IsNullOrEmpty(distribution);
        tool = published ? distribution : directory;
        launcher = Path.Combine(tool, "Petal_START.cmd");
        // Settings may be shared across machines, but Startup is local to this PC.
        marker = Path.Combine(settings, ".startup-" + Environment.MachineName);
        if (!String.IsNullOrWhiteSpace(folder)) link = Path.Combine(folder, "Petal.lnk");
    }
    internal bool Enabled { get { return File.Exists(link); } }

    void Remember()
    {
        if (!File.Exists(marker))
            using (File.Open(marker, FileMode.CreateNew, FileAccess.Write)) { }
    }

    internal void Initialize()
    {
        try {
            if (Enabled) {
                if (published && NeedsMigration(link, false)) Set(true);
                else Remember();
                return;
            }
            // Never register again after an opt-out or manual removal.
            if (File.Exists(marker)) return;
            if (link != null) {
                string old = Path.Combine(Path.GetDirectoryName(link), "Asana WebApp.lnk");
                if (File.Exists(old) && NeedsMigration(old, true)) {
                    Set(true);
                    File.Delete(old);
                    return;
                }
            }
            Set(true);
        } catch (Exception ex) {
            Warning = ex is InvalidOperationException ? ex.Message : "スタートアップの初期設定を保存できませんでした。";
        }
    }

    bool NeedsMigration(string path, bool legacy)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        try {
            dynamic shortcut = shell.CreateShortcut(path);
            try {
                string target = shortcut.TargetPath;
                string name = Path.GetFileName(target);
                if (legacy) return String.Equals(name, "Asana-WebApp_START.cmd", StringComparison.OrdinalIgnoreCase);
                // Only retarget shortcuts created by Petal. A user can own another Petal.lnk.
                return (string)shortcut.Description == "Petal" &&
                    (!String.Equals(target, launcher, StringComparison.OrdinalIgnoreCase) ||
                     ((string)shortcut.IconLocation).IndexOf("Petal.ico", StringComparison.OrdinalIgnoreCase) >= 0) &&
                    (String.Equals(name, "Petal_START.cmd", StringComparison.OrdinalIgnoreCase) ||
                     String.Equals(name, "Petal.exe", StringComparison.OrdinalIgnoreCase) ||
                     ReleaseChecks.ParseVersion(name) != null);
            } finally { Marshal.ReleaseComObject(shortcut); }
        } finally { Marshal.ReleaseComObject(shell); }
    }

    internal void Set(bool enable)
    {
        if (link == null) throw new InvalidOperationException("スタートアップフォルダーが見つかりません。");
        if (enable && !File.Exists(launcher))
            throw new InvalidOperationException("Petal_START.cmd が見つかりません。ランチャーの場所とアクセス権を確認してください。");
        string stage = link + "." + Guid.NewGuid().ToString("N") + ".lnk";
        try {
            if (!enable) {
                Remember();
                if (Enabled) File.Delete(link);
                Warning = null;
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(link));
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            try {
                dynamic shortcut = shell.CreateShortcut(stage);
                try {
                    shortcut.TargetPath = launcher;
                    // cmd.exe needs a local working directory even when its target lives on a share.
                    shortcut.WorkingDirectory = published ? Environment.SystemDirectory : tool;
                    shortcut.IconLocation = (Environment.GetEnvironmentVariable("PETAL_APP_EXE") ??
                        Path.Combine(StoragePaths.Tool, "Petal.exe")) + ",0";
                    shortcut.Description = "Petal";
                    shortcut.Save();
                } finally { Marshal.ReleaseComObject(shortcut); }
            } finally { Marshal.ReleaseComObject(shell); }
            if (Enabled) File.Replace(stage, link, null);
            else File.Move(stage, link);
            Remember();
            Warning = null;
        } catch (Exception ex) {
            throw new InvalidOperationException("スタートアップのショートカットを変更できませんでした。アクセス権をご確認ください。", ex);
        } finally { if (File.Exists(stage)) File.Delete(stage); }
    }
}

internal sealed class ReleaseChecks : IDisposable
{
    internal static readonly string Current = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
    internal const int Hour = 60 * 60 * 1000;
    readonly Timer timer = new Timer { Interval = Hour };
    readonly string folder;
    readonly Action<string> notify;
    string notified;
    bool disposed;
    Task running;
    internal string Result { get; private set; }

    internal ReleaseChecks(string directory, Action<string> announce)
    {
        folder = directory;
        notify = announce;
        timer.Tick += async delegate { await Check(); };
    }

    internal void Enable(bool enabled)
    {
        if (timer.Enabled == enabled) return;
        timer.Enabled = enabled;
        if (enabled) BeginCheck();
    }

    async void BeginCheck() { await Check(); }

    internal static Version ParseVersion(string name)
    {
        var match = Regex.Match(name ?? "", @"\APetal_v([0-9]+\.[0-9]+\.[0-9]+)\.exe\z", RegexOptions.IgnoreCase);
        Version version;
        return match.Success && Version.TryParse(match.Groups[1].Value, out version) ? version : null;
    }

    // Read filenames only. Never load binaries from a release share.
    internal static Version Latest(string directory)
    {
        Version latest = null;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("Petal_v*.exe")) {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var version = ParseVersion(file.Name);
            if (version != null && (latest == null || version > latest)) latest = version;
        }
        return latest;
    }

    internal Task Check()
    {
        if (running == null || running.IsCompleted) running = Scan();
        return running;
    }

    async Task Scan()
    {
        try {
            Version latest = await Task.Run(() => Latest(folder));
            if (disposed) return;
            bool available = latest != null && latest > Assembly.GetExecutingAssembly().GetName().Version;
            Result = latest == null ? "リリース情報が見つかりません。" :
                available ? "バージョン " + latest + " が利用できます。" : "最新バージョンを使用しています。";
            if (available && timer.Enabled && notified != latest.ToString()) {
                notify(latest.ToString());
                notified = latest.ToString();
            }
        } catch (Exception) { Result = "リリースフォルダーを確認できません。接続先とアクセス権をご確認ください。"; }
        Result += "　" + DateTime.Now.ToString("MM/dd HH:mm");
    }
    public void Dispose() { disposed = true; timer.Dispose(); }
}
