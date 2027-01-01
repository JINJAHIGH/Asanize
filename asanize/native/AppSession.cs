using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

// One UI thread, environment, tray icon and message loop for every detached window.
internal sealed partial class AppSession : ApplicationContext
{
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
    internal readonly List<BrowserForm> Windows = new List<BrowserForm>();
    internal readonly Icon Icon;
    internal readonly NotificationBridge Notifications;
    internal readonly LocalData Data;
    internal readonly ReleaseChecks Updates;
    internal readonly Dictionary<string, long> GuardUntil = new Dictionary<string, long>();
    internal readonly HashSet<string> AllowedTitles = new HashSet<string>();
    internal readonly StartupLink Startup;
    internal bool DashIconVisible { get; private set; }
    internal bool CommentIconVisible { get; private set; }
    internal uint ClipboardSequence;
    internal bool Exiting;
    internal bool RestartRequested { get; private set; }
    // Keep the first and only NotifyIcon for the entire launcher lifetime.
    // The existing Windows pin uses the launcher path and WinForms icon ID 1.
    readonly NotifyIcon tray = new NotifyIcon();
    Icon unreadIcon;
    int badgeCount;
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly Timer activation = new Timer();
    Task<CoreWebView2Environment> initialization;
    BrowserForm recent;
    int nextTab;

    internal static Icon LoadAppIcon()
    {
        // The distribution launcher stays at the same path across host updates.
        var owner = Program.Hosted ? Assembly.GetEntryAssembly() : Assembly.GetExecutingAssembly();
        using (var stream = owner.GetManifestResourceStream("app.ico"))
        using (var source = new Icon(stream)) return (Icon)source.Clone();
    }

    internal AppSession()
    {
        var paths = StoragePaths.Open();
        Data = new LocalData(paths);
        UiTheme.Apply(Data.Settings);
        restoreEnabled = Data.Settings.startupMode == "restore";
        RefreshTemplateIcons();
        Icon = LoadAppIcon();
        tray.Icon = Icon;
        tray.Text = "Asanize.exe";
        tray.ContextMenuStrip = menu;
        tray.Visible = true;
        Notifications = new NotificationBridge(paths, delegate(BrowserTab tab) {
            if (tab == null) Reveal();
            else if (!tab.Closed) { tab.Owner.Reveal(); if (UiTheme.Tabs) tab.Owner.SelectTab(tab); }
        });
        Notifications.UnreadCountChanged += UpdateTrayBadge;
        menu.Items.Add("Asanizeを表示", null, delegate { Reveal(); });
        menu.Items.Add("Asanize 設定", null, delegate { var w = Reveal(); if (w != null) w.ShowHub("settings"); });
        menu.Items.Add("すべてのウィンドウを表示", null, delegate { foreach (var window in Windows.ToArray()) window.Reveal(); });
        var newPage = menu.Items.Add("新しいタブ", null, async delegate { var window = Reveal(); if (window != null) await window.OpenHome(); });
        menu.Opening += delegate { newPage.Text = UiTheme.Tabs ? "新しいタブ" : "ホームページ"; };
        Notifications.InboxSettingsChanged += delegate {
            foreach (var window in Windows.ToArray()) window.SyncInboxSettings();
        };
        menu.Items.Add(new ToolStripSeparator());
        AddApplicationCommands(menu, null);
        Notifications.Privacy = Data.Settings.privacy;
        Notifications.PollSeconds = Data.Settings.apiPollSeconds;
        Notifications.MarkReadOnClick = Data.Settings.markReadOnClick;
        Notifications.AllowDelivery = () => Data.Settings.windowsNotifications &&
            (Data.Settings.backgroundNotifications || Windows.Any(w => w.Visible && w.WindowState != FormWindowState.Minimized));
        Startup = new StartupLink(Program.TestMode ? paths.Settings :
            Environment.GetFolderPath(Environment.SpecialFolder.Startup), StoragePaths.Tool, paths.Settings, paths.Distribution);
        Updates = new ReleaseChecks(paths.Releases, version => Notifications.UpdateAvailable(version));
        Updates.Enable(Data.Settings.autoUpdate);
        ModernMenu.Apply(menu);
        tray.MouseClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Reveal(); };
        activation.Interval = 150;
        activation.Tick += delegate {
            if (Program.ShowEvent.WaitOne(0)) Reveal();
            // Check the absolute deadline so sleep and restart count towards the duration.
            if (!CommentIconVisible || !DashIconVisible) RefreshTemplateIcons();
        };
        activation.Start();
        maintenance.Interval = 1500;
        maintenance.Tick += delegate {
            if (Exiting) return;
            if (Data.Settings.theme == "system") UpdateTheme();
            if (restoreEnabled && !Restoring && ++saveTick >= 10) {
                saveTick = 0;
                SavePages(true);
            }
        };
        maintenance.Start();
        CreateWindow(false).StartMainWindow();
    }

    void UpdateTrayBadge(int? unread)
    {
        int count = Math.Min(100, Math.Max(0, unread.GetValueOrDefault()));
        if (count == badgeCount || !tray.Visible) return;
        // Only replace the image. Removing and re-adding the icon can move it.
        Icon next = null;
        try {
            if (count > 0) next = TrayBadge.Create(Icon, count, SystemInformation.SmallIconSize.Width);
            tray.Icon = next ?? Icon;
        } catch (Exception) {
            // A rendering failure must not interrupt API delivery or mark-read.
            if (next != null && tray.Icon != next) next.Dispose();
            Program.Log("tray-icon-update-failed");
            return;
        }
        var previous = unreadIcon;
        unreadIcon = next;
        badgeCount = count;
        if (previous != null) previous.Dispose();
    }

    internal void SetTemplateIcon(bool comments, DateTime until)
    {
        if (until == DateTime.MinValue && !(comments ? Data.Settings.commentIcon : Data.Settings.dashIcon)) {
            var next = Data.Settings.Copy();
            if (comments) next.commentIcon = true; else next.dashIcon = true;
            Data.Update(next);
        }
        Data.SaveTemplateIcon(comments, until);
        RefreshTemplateIcons();
    }

    void RefreshTemplateIcons()
    {
        var now = DateTime.UtcNow;
        bool comments = Data.Settings.commentIcon && Data.CommentIconHiddenUntil <= now;
        bool dash = Data.Settings.dashIcon && Data.DashIconHiddenUntil <= now;
        if (comments == CommentIconVisible && dash == DashIconVisible) return;
        CommentIconVisible = comments;
        DashIconVisible = dash;
        foreach (var window in Windows.ToArray()) window.SyncTemplateIcons();
    }

    internal int NextTabId() { return ++nextTab; }

    internal BrowserForm DropWindow(Point screenPoint)
    {
        if (Exiting) return null;
        // Hit-test the actual topmost window, not titles, process names, or covered rectangles.
        IntPtr root = GetAncestor(WindowFromPoint(screenPoint), 2); // GA_ROOT
        return Windows.FirstOrDefault(window => !window.IsDisposed && window.IsHandleCreated &&
            window.Handle == root && window.DropIndex(screenPoint) >= 0);
    }

    internal void ClearDropHints()
    {
        foreach (var window in Windows) window.ShowDropHint(-1);
    }
    internal async Task<CoreWebView2Environment> EnvironmentAsync()
    {
        if (initialization == null) {
            initialization = CoreWebView2Environment.CreateAsync(null, ProfileDirectory);
        }
        if (await Task.WhenAny(initialization, Task.Delay(45000)) != initialization) throw new TimeoutException();
        return await initialization;
    }

    internal BrowserForm CreateWindow(bool detached)
    {
        var window = new BrowserForm(this, detached);
        Windows.Add(window);
        window.Activated += delegate { recent = window; };
        window.FormClosed += delegate {
            Windows.Remove(window);
            if (recent == window) recent = Windows.LastOrDefault();
            Program.Log("windows count=" + Windows.Count);
            if (Windows.Count == 0 && !erasing) ExitThread();
        };
        Program.Log("windows count=" + Windows.Count);
        return window;
    }

    internal BrowserForm Reveal()
    {
        var window = CurrentWindow();
        if (window != null) window.Reveal();
        return window;
    }

    internal BrowserForm CurrentWindow()
    {
        return recent != null && !recent.IsDisposed ? recent : Windows.LastOrDefault();
    }

    internal async void OpenNotice(string url)
    {
        if (Exiting || Program.TestMode) return;
        var window = Reveal();
        if (window == null || url == null || !NotificationBridge.Trusted(url)) return;
        await window.OpenPage(url, true);
    }

    internal void AddApplicationCommands(ContextMenuStrip target, BrowserForm source)
    {
        target.Items.Add("Asana サーバー接続テスト", null, async delegate {
            if (Exiting) return;
            var window = source ?? Reveal();
            if (window != null) await window.OpenConnectivityTest();
        });
        target.Items.Add("再起動", null, async delegate { await ExitApplication(true); });
        target.Items.Add("終了", null, async delegate { await ExitApplication(); });
    }

    internal async Task ExitApplication(bool restart = false)
    {
        if (Exiting) return;
        Exiting = true;
        try {
            if (restoreEnabled && !Restoring) SavePages(restart, true);
            await pageWrite;
            foreach (var window in Windows.ToArray()) {
                window.Reveal();
                if (!await window.ExitWindow()) return;
            }
            // A cancelled beforeunload must never arm a later ordinary exit.
            RestartRequested = restart && Windows.Count == 0;
        } finally { Exiting = false; }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) {
            maintenance.Dispose(); Updates.Dispose(); activation.Dispose();
            Notifications.UnreadCountChanged -= UpdateTrayBadge;
            if (!notificationsDisposed) Notifications.Dispose();
            tray.Visible = false; tray.Dispose();
            if (unreadIcon != null) unreadIcon.Dispose();
            menu.Dispose(); Icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
