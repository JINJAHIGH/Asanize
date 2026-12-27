using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// Startup is per PC. It is deliberately not part of portable preferences.
internal sealed class StartupLink
{
    readonly string link, tool, marker;
    internal string Warning { get; private set; }
    internal StartupLink(string folder, string directory, string settings)
    {
        tool = directory;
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
            if (link != null && !Enabled) {
                string old = Path.Combine(Path.GetDirectoryName(link), "Asana WebApp.lnk");
                if (File.Exists(old) && IsOldLauncher(old)) {
                    Set(true);
                    File.Delete(old);
                    return;
                }
            }
            // Once initialized, respect a missing shortcut, including one removed in Explorer.
            if (File.Exists(marker)) return;
            if (Enabled) Remember();
            else Set(true);
        } catch (Exception ex) {
            Warning = ex is InvalidOperationException ? ex.Message : "スタートアップの初期設定を保存できませんでした。";
        }
    }

    static bool IsOldLauncher(string path)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        try {
            dynamic shortcut = shell.CreateShortcut(path);
            try {
                return String.Equals(Path.GetFileName((string)shortcut.TargetPath),
                    "Asana-WebApp_START.cmd", StringComparison.OrdinalIgnoreCase);
            } finally { Marshal.ReleaseComObject(shortcut); }
        } finally { Marshal.ReleaseComObject(shell); }
    }

    internal void Set(bool enable)
    {
        if (link == null) throw new InvalidOperationException("スタートアップフォルダーが見つかりません。");
        string launcher = Path.Combine(tool, "Petal_START.cmd");
        if (enable && !File.Exists(launcher)) throw new InvalidOperationException("EXE と同じ場所に Petal_START.cmd が必要です。");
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
                    shortcut.WorkingDirectory = tool;
                    shortcut.IconLocation = Path.Combine(tool, "Petal.exe") + ",0";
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

    // Read metadata or filenames only. Never load binaries from a release share.
    internal static Version Latest(string directory)
    {
        Version latest = null;
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)) {
            string name = Path.GetFileName(file);
            string candidate;
            if (String.Equals(name, "build-info.json", StringComparison.OrdinalIgnoreCase)) {
                var info = new FileInfo(file);
                if (info.Length > 65536 || (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var metadata = new JavaScriptSerializer().Deserialize<Build>(File.ReadAllText(file));
                candidate = metadata == null ? null : metadata.version;
            } else {
                var m = Regex.Match(name, @"\APetal[-_ ]v?([0-9]+\.[0-9]+\.[0-9]+)\.(exe|zip)\z", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                candidate = m.Groups[1].Value;
            }
            Version version;
            if (Version.TryParse(candidate, out version) && version.Build >= 0 && (latest == null || version > latest))
                latest = version;
        }
        return latest;
    }
    sealed class Build { public string version { get; set; } }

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
