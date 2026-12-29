using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

// Startup is per PC. It is deliberately not part of portable preferences.
internal sealed class StartupLink
{
    readonly string link, tool, launcher;
    internal StartupLink(string folder, string directory, string settings, string distribution = null)
    {
        tool = String.IsNullOrEmpty(distribution) ? directory : distribution;
        launcher = Path.Combine(tool, "Asanize.exe");
        if (!String.IsNullOrWhiteSpace(folder)) link = Path.Combine(folder, "Asanize.lnk");
    }
    internal bool Enabled { get { return File.Exists(link); } }

    internal void Set(bool enable)
    {
        if (link == null) throw new InvalidOperationException("スタートアップフォルダーが見つかりません。");
        if (enable && !File.Exists(launcher))
            throw new InvalidOperationException("Asanize.exe が見つかりません。起動先の場所とアクセス権を確認してください。");
        string stage = link + "." + Guid.NewGuid().ToString("N") + ".lnk";
        try {
            if (!enable) {
                if (Enabled) File.Delete(link);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(link));
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            try {
                dynamic shortcut = shell.CreateShortcut(stage);
                try {
                    shortcut.TargetPath = launcher;
                    shortcut.WorkingDirectory = tool;
                    shortcut.IconLocation = launcher + ",0";
                    shortcut.Description = "Asanize";
                    shortcut.Save();
                } finally { Marshal.ReleaseComObject(shortcut); }
            } finally { Marshal.ReleaseComObject(shell); }
            if (Enabled) File.Replace(stage, link, null);
            else File.Move(stage, link);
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
    internal bool Available { get; private set; }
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

    internal static Version Latest(string directory)
    {
        var file = ReleaseFiles.Latest(directory);
        return file == null ? null : ReleaseFiles.ParseVersion(file.Name);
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
            bool available = Available = latest != null && latest > Assembly.GetExecutingAssembly().GetName().Version;
            Result = latest == null ? "リリース情報が見つかりません。" :
                available ? "バージョン " + latest + " が利用できます。" : "最新バージョンを使用しています。";
            if (available && timer.Enabled && notified != latest.ToString()) {
                notify(latest.ToString());
                notified = latest.ToString();
            }
        } catch (Exception) { Available = false; Result = "リリースフォルダーを確認できません。接続先とアクセス権をご確認ください。"; }
        Result += "　" + DateTime.Now.ToString("MM/dd HH:mm");
    }
    public void Dispose() { disposed = true; timer.Dispose(); }
}
