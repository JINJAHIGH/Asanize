using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: AssemblyTitle("Asanize")]
[assembly: AssemblyProduct("Asanize")]
[assembly: AssemblyDescription("非公式Asana専用クライアント")]
// Add-Type otherwise selects legacy .NET network compatibility settings.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class Program
{
    internal static string PayloadDirectory;
    internal static string TestLog;
    internal static bool TestMode;
    static bool updateRequested;
    static Func<Task<bool>> finishIntro;
    internal static bool Hosted { get { return finishIntro != null; } }
    internal static EventWaitHandle ShowEvent;
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [STAThread]
    static void Main(string[] args)
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch (EntryPointNotFoundException) { }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // Opening the versioned EXE directly must use the same taskbar owner.
        if (ReleaseFiles.ParseVersion(Path.GetFileName(Application.ExecutablePath)) != null) {
            try {
                string launcher = StoragePaths.DistributionLauncher();
                var start = new System.Diagnostics.ProcessStartInfo(launcher,
                    Array.IndexOf(args, "--test-mode") >= 0 ? "--test-mode" : "") {
                    WorkingDirectory = Path.GetDirectoryName(launcher), UseShellExecute = false
                };
                System.Diagnostics.Process.Start(start).Dispose();
            } catch (Exception error) {
                MessageBox.Show("配布先の Asanize.exe を起動できません。\n" + error.Message, "Asanize",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.ExitCode = 1;
            }
            return;
        }
        if (RunApp(args)) {
            if (Environment.GetEnvironmentVariable("ASANIZE_PAYLOAD_DIR") == null)
                Application.Restart(); // Standalone development host.
            else
                Environment.ExitCode = updateRequested ? 0x415742 : 0x415741; // RESTART_EXIT_CODE in runtime.py
        }
    }

    // Stable entry point for the distribution launcher. Returning true requests
    // a fresh launcher process after all windows and the mutex are gone.
    public static bool RunInLauncher(string[] args, Func<Task<bool>> ready)
    {
        finishIntro = ready;
        return RunApp(args);
    }

    internal static Task<bool> FinishIntro()
    {
        return Hosted ? finishIntro() : Task.FromResult(true);
    }

    static bool RunApp(string[] args)
    {
        TestMode = Array.IndexOf(args, "--test-mode") >= 0;
        if (TestMode) TestLog = Environment.GetEnvironmentVariable("ASANIZE_TEST_LOG");
        bool first, restart = false;
        string scope = TestMode ? "Test" : "Main";
        using (var instance = new Mutex(true, "Local\\Asanize-" + scope, out first))
        using (ShowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\Asanize-Show-" + scope))
        {
        if (!first) { ShowEvent.Set(); Signal(false); return false; }
        try
        {
            PayloadDirectory = AppDomain.CurrentDomain.BaseDirectory;
            if (TestMode) {
                PayloadDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Asanize", "Tests", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(PayloadDirectory);
                Extract("tabs.html");
            }
            // The host (LoadFrom) and WinForms (embedded) can both request
            // Core. Reuse one assembly so their CoreWebView2 types match.
            var webViewLibraries = new Dictionary<string, Assembly>();
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e)
            {
                string name = new AssemblyName(e.Name).Name;
                if (name != "Microsoft.Web.WebView2.Core" && name != "Microsoft.Web.WebView2.WinForms") return null;
                lock (webViewLibraries) {
                    Assembly library;
                    if (webViewLibraries.TryGetValue(name, out library)) return library;
                    using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name + ".dll"))
                    using (var buffer = new MemoryStream()) {
                        stream.CopyTo(buffer);
                        return webViewLibraries[name] = Assembly.Load(buffer.ToArray());
                    }
                }
            };
            restart = Run();
        }
        catch (Exception e)
        {
            FinishIntro().GetAwaiter().GetResult();
            Signal(true);
            MessageBox.Show("起動できませんでした。WebView2 Runtimeの有無と実行許可を確認してください。\nエラー: " + e.GetType().Name,
                "Asanize", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = 1;
        }
        finally
        {
            Log("app-exit");
            // Never remove browser-owned profiles or terminate browser processes.
            if (TestMode && PayloadDirectory != AppDomain.CurrentDomain.BaseDirectory)
                try { Directory.Delete(PayloadDirectory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            instance.ReleaseMutex();
        }
        }
        return restart;
    }

    internal static void Extract(string name, string directory = null)
    {
        using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        using (var buffer = new MemoryStream())
        {
            source.CopyTo(buffer);
            byte[] bytes = buffer.ToArray();
            string path = Path.Combine(directory ?? PayloadDirectory, name);
            if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes)) return;
            string stage = path + "." + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(stage, bytes);
            try { if (File.Exists(path)) File.Replace(stage, path, null); else File.Move(stage, path); }
            catch (IOException) { if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(bytes)) throw; }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Run()
    {
        var assembly = Assembly.GetExecutingAssembly();
        string loader = Hosted ? Path.ChangeExtension(assembly.Location, null) : AppDomain.CurrentDomain.BaseDirectory;
        CoreWebView2Environment.SetLoaderDllFolderPath(loader);
        Log("host " + assembly.GetName().Version.ToString(3) + (Hosted ? " launcher" : " standalone"));
        string version = CoreWebView2Environment.GetAvailableBrowserVersionString();
        Version parsed;
        if (!Version.TryParse(version, out parsed)) throw new InvalidOperationException("WebView2 Runtimeが必要です");
        Log("runtime " + version);
        using (var app = new AppSession()) {
            Application.Run(app);
            updateRequested = app.Updates.Available;
            return app.RestartRequested;
        }
    }

    internal static void Signal(bool failed)
    {
        string name = Environment.GetEnvironmentVariable("ASANIZE_READY_EVENT");
        if (String.IsNullOrEmpty(name)) return;
        try { using (var signal = EventWaitHandle.OpenExisting(name + (failed ? "-Failed" : ""))) signal.Set(); }
        catch (WaitHandleCannotBeOpenedException) { }
    }

    internal static void Log(string message)
    {
        // Only synthetic test mode logs structural state, never page text, URLs or cookies.
        if (TestLog != null) try { File.AppendAllText(TestLog, DateTime.UtcNow.ToString("O") + " " + message + Environment.NewLine); } catch (IOException) { }
    }
}

internal sealed partial class BrowserTab
{
    internal int Id;
    internal WebView2 View;
    internal TabButton Header;
    internal TabButton CloseButton;
    internal BrowserForm Owner;
    internal bool Closed;
    internal bool ClosePending;
    internal Label Error;
    internal bool Crashed;
}

internal sealed partial class BrowserForm : Form
{
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
    readonly List<BrowserTab> tabs = new List<BrowserTab>();
    readonly TabStrip strip = new TabStrip();
    readonly Panel content = new Panel();
    readonly TabCommand plus = new TabCommand(TabCommand.Symbol.New);
    // Dock a stable spacer behind the floating header. Only the spacer lays out WebView2.
    readonly Panel tabSpace = new Panel { BackColor = TabButton.Band };
    readonly Panel header = new Panel();
    bool arranging;
    CoreWebView2Environment environment;
    BrowserTab selected;
    bool closing;
    bool windowClosePending;
    bool fatal;
    readonly ToolTip titles = new ToolTip();
    readonly ContextMenuStrip appMenu = new ContextMenuStrip();
    readonly AppSession session;
    readonly bool detached;
    BrowserTab dragging;
    Point dragStart;
    bool dragMoved;
    int insertion = -1;
    bool exitRequested;
    string testHome;

    internal BrowserForm(AppSession session, bool detached)
    {
        this.session = session; this.detached = detached; Icon = session.Icon;
        Text = "Asanize";
        Size = new Size(1150, 820); MinimumSize = new Size(640, 420);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        content.Dock = DockStyle.Fill;
        InstallTabBar();
        Controls.Add(header); Controls.Add(content); Controls.Add(apiBanner); Controls.Add(tabSpace);
        InstallWindowBar();
        InstallApiBanner();
        waitingForIntro = !detached && Program.Hosted;
        if (!waitingForIntro) Shown += delegate { InitializeBrowser(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e)
        {
            if (!closing && !exitRequested && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (OAuthVisible) oauth.Cancel();
                HideToTray();
                return;
            }
            if (!closing && tabs.Count > 0)
            {
                e.Cancel = true;
                if (!windowClosePending) BeginInvoke(new Action(async delegate {
                    windowClosePending = true;
                    try { foreach (var tab in tabs.ToArray()) if (!await CloseTab(tab)) break; }
                    finally { windowClosePending = false; if (!closing) exitRequested = false; }
                }));
                return;
            }
            closing = true;
            foreach (BrowserTab tab in tabs.ToArray()) DisposeTab(tab);
            titles.Dispose();
            appMenu.Dispose();
            Program.Log("window-closed");
        };
        InstallFeatures();
    }

    bool waitingForIntro;
    bool backgroundStart;
    protected override bool ShowWithoutActivation { get { return backgroundStart; } }

    internal void StartMainWindow()
    {
        if (!waitingForIntro) { Show(); return; }
        // Give WebView2 a real parent HWND and a message loop without showing
        // an empty browser or a second taskbar button during initialization.
        if (!IsHandleCreated) CreateHandle();
        BeginInvoke(new Action(InitializeBrowser));
    }

    async void InitializeBrowser()
    {
        try {
            if (!detached && !Program.Hosted && !Program.TestMode && UiTheme.Animations) PlayOpening();
            environment = await session.EnvironmentAsync();
            if (closing) return;
            testHome = "https://tests.asanize.invalid/tabs.html";
            if (!detached && Program.TestMode && Environment.GetEnvironmentVariable("ASANIZE_TEST_NOTIFICATIONS") == "1") {
                session.Notifications.TestWindowsNotification();
                testHome += "#notifications";
            }
            if (!detached) {
                session.Notifications.StartApi(environment, session.OpenNotice, session.CurrentWindow);
                await OpenStartupPages();
            }
            if (!closing) {
                plus.Enabled = true;
                await CompleteStartup();
            }
        } catch (Exception e) { StartupFailure(e); }
    }

    async Task CompleteStartup()
    {
        if (waitingForIntro) {
            bool activate = await Program.FinishIntro();
            if (closing || IsDisposed) return;
            waitingForIntro = false;
            // A full turn leaves the flower at its initial angle. Continue
            // from that same pose over the live browser for the circular reveal.
            PlayOpening(true);
            var revealed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            opening.Disposed += delegate { revealed.TrySetResult(true); };
            if (activate) Reveal();
            else {
                // The user switched away while the splash was visible.
                backgroundStart = true;
                Show();
                Program.Log("window-shown-background");
            }
            // In particular, do not put the restore prompt over the opening.
            await revealed.Task;
            if (closing || IsDisposed) return;
        }
        Program.Signal(false);
    }

    internal void Reveal()
    {
        if (closing || waitingForIntro) return;
        Show(); if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, 9); // SW_RESTORE
        Activate();
        if (OAuthVisible) oauth.Focus();
        else if (selected != null && !selected.Closed) selected.View.Focus();
        Program.Log("window-shown");
    }

    void HideToTray()
    {
        Hide();
        if (!session.Exiting && !session.Restoring) session.SavePages(true);
        // Keep the loaded page and its network connections. Never suspend the notification source.
        Program.Log("window-hidden count=" + tabs.Count);
    }

    void StartupFailure(Exception e)
    {
        if (closing || fatal) return;
        fatal = true;
        Program.FinishIntro().GetAwaiter().GetResult();
        Program.Signal(true);
        Program.Log("error " + e.GetType().Name);
        MessageBox.Show(this, "WebView2を開始できません。Runtimeと保存先への書き込み権限を確認してください。\nエラー: " + e.GetType().Name,
            "Asanize", MessageBoxButtons.OK, MessageBoxIcon.Error);
        closing = true; Environment.ExitCode = 1; Close();
    }

    internal Task OpenHome()
    {
        string page = session.Data.Settings.homepage;
        return OpenPage(Program.TestMode && !IsFixturePage(page) ? testHome : page, true);
    }

    Task<BrowserTab> NavigationTarget()
    {
        if (UiTheme.Tabs || selected == null) return CreateTab(true);
        return Task.FromResult(selected.Closed || selected.ClosePending || selected.View.CoreWebView2 == null ? null : selected);
    }

    internal async Task OpenPage(string address, bool activate)
    {
        if (closing || windowClosePending || session.Exiting || environment == null) return;
        try
        {
            BrowserTab tab = activate ? await NavigationTarget() : await CreateTab(false);
            if (tab == null) return;
            var core = tab.View.CoreWebView2;
            if (!tab.Closed && !closing && !session.Exiting) core.Navigate(address);
        }
        catch (Exception e) { StartupFailure(e); }
    }

    // Use only the inbox link offered by the current workspace. Never synthesize an
    // account ID or navigate away from a tab with a pending edit.
    internal static string InboxLink(string json, string page)
    {
        if (!NotificationBridge.Trusted(page) || String.IsNullOrEmpty(json) || json.Length > 180 ||
            json.Length < 3 || json[0] != '"' || json[json.Length - 1] != '"') return null;
        string url = json.Substring(1, json.Length - 2);
        if (!NotificationBridge.Trusted(url)) return null;
        var source = new Uri(page);
        var target = new Uri(url);
        if (target.AbsoluteUri != url || target.Query.Length > 0 || target.Fragment.Length > 0 ||
            !System.Text.RegularExpressions.Regex.IsMatch(target.AbsolutePath, @"\A/1/[0-9]+/inbox/[0-9]+/?\z") ||
            !source.AbsolutePath.StartsWith("/1/" + target.Segments[2], StringComparison.Ordinal)) return null;
        return url;
    }

    internal async void OpenInbox(BrowserTab source, string story = null)
    {
        if (Program.TestMode || source.Owner != this || source.Closed || closing || session.Exiting) return;
        BrowserTab child = null;
        try {
            var core = source.View.CoreWebView2;
            string page = core.Source;
            if (!NotificationBridge.Trusted(page)) return;
            string url = await InboxReader.LinkAsync(source);
            if (url == null || closing || source.Closed || session.Exiting || source.Owner != this || core.Source != page) return;
            if (story != null) {
                if (!InboxReader.ValidStory(url, story)) return;
                url = new Uri(url).GetLeftPart(UriPartial.Authority) + story;
            }
            if (UiTheme.Tabs) foreach (var window in session.Windows) {
                var existing = window.tabs.FirstOrDefault(t => !t.Closed && !t.Crashed && !t.ClosePending &&
                    t.View.CoreWebView2 != null && t.View.CoreWebView2.Source == url);
                if (existing != null) { window.Reveal(); window.SelectTab(existing); return; }
            }
            child = await NavigationTarget();
            if (child != null && !child.Closed && !closing && !session.Exiting) child.View.CoreWebView2.Navigate(url);
        } catch (Exception) {
            // The originating tab is already visible if the page changed or closed.
            if (child != null && !child.Closed) child.Error.Visible = true;
        }
    }

    async Task<BrowserTab> CreateTab(bool activate)
    {
        if (closing || windowClosePending) return null;
        var tab = new BrowserTab { Id = session.NextTabId(), Owner = this, View = new WebView2(), Header = new TabButton() };
        tab.Header.Size = new Size(210, 32); tab.Header.Margin = new Padding(1, 1, 1, 1);
        tab.Header.Text = "読み込み中…"; tab.Header.AccessibleName = "読み込み中";
        tab.CloseButton = new TabButton { CloseGlyph = true, Size = new Size(24, 24), Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(181, 4), AccessibleName = "タブを閉じる", TabStop = false };
        tab.Header.Controls.Add(tab.CloseButton);
        foreach (Control part in new Control[] { tab.Header, tab.CloseButton }) {
            part.MouseEnter += delegate { tab.Owner.TrackSidebar(); };
            part.MouseLeave += delegate { tab.Owner.TrackSidebar(); };
        }
        tab.Header.Click += delegate { tab.Owner.SelectTab(tab); };
        tab.Header.MouseDown += delegate(object sender, MouseEventArgs e) {
            tab.Owner.blankPress.Reset();
            tab.Owner.StartTabDrag(tab, e);
        };
        tab.CloseButton.MouseDown += delegate { tab.Owner.blankPress.Reset(); };
        tab.Header.MouseMove += delegate(object sender, MouseEventArgs e) { tab.Owner.MoveTabDrag(tab, e); };
        tab.Header.Release = delegate(MouseEventArgs e) { tab.Owner.EndTabDrag(tab, e); };
        tab.Header.MouseCaptureChanged += delegate {
            // WinForms releases capture while processing button-up, before MouseUp.
            // Defer cancellation so the release handler can finish the drop first.
            if (!tab.Header.Capture && !tab.Header.IsDisposed) tab.Header.BeginInvoke(new Action(delegate {
                if (Control.MouseButtons == MouseButtons.None && tab.Owner.dragging == tab) tab.Owner.CancelTabDrag();
            }));
        };
        tab.CloseButton.Click += async delegate { await tab.Owner.CloseTab(tab); };
        var tabMenu = MakeTabMenu(tab);
        tab.Header.ContextMenuStrip = tabMenu;
        tab.Header.Disposed += delegate { tabMenu.Dispose(); };
        tab.Error = new Label { Dock = DockStyle.Top, Height = 32, BackColor = UiTheme.ErrorBackground, ForeColor = UiTheme.ErrorText, Visible = false, Text = "ページを読み込めませんでした。接続を確認してF5で再試行してください。" };
        tab.View.Controls.Add(tab.Error);
        tab.View.Dock = DockStyle.Fill; tab.View.Visible = false;
        tab.View.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (tab.Owner.QueueShortcut(e.KeyData)) { e.Handled = true; e.SuppressKeyPress = true; }
        };
        StopTabMotion();
        int previousWidth = tabs.Count > 0 ? tabs[0].Header.Width : 0;
        tabs.Add(tab); content.Controls.Add(tab.View); strip.Controls.Add(tab.Header); ArrangeHeaders();
        if (activate || selected == null) SelectTab(tab);
        if (previousWidth > 0) AnimateTabSize(tab.Header, previousWidth, false);
        Trace("tab-added", tab);
        try {
            var initialization = tab.View.EnsureCoreWebView2Async(environment);
            if (await Task.WhenAny(initialization, Task.Delay(45000)) != initialization) throw new TimeoutException();
            await initialization;
        }
        catch { bool cancelled = closing || tab.Closed; if (!tab.Closed) DisposeTab(tab); if (cancelled) return null; throw; }
        if (closing || tab.Closed) return null;
        var core = tab.View.CoreWebView2;
        if (Program.TestMode) core.SetVirtualHostNameToFolderMapping("tests.asanize.invalid", Program.PayloadDirectory, CoreWebView2HostResourceAccessKind.DenyCors);
        core.PermissionRequested += delegate(object sender, CoreWebView2PermissionRequestedEventArgs e)
        {
            if (e.PermissionKind != CoreWebView2PermissionKind.Notifications) return;
            // Only an explicit choice in Asanize settings may grant Web notifications.
            // A page request must not open a dialog or change the stored permission.
            e.SavesInProfile = false;
            e.State = CoreWebView2PermissionState.Deny;
        };
        core.NotificationReceived += delegate(object sender, CoreWebView2NotificationReceivedEventArgs e) {
            session.Notifications.Receive(e, tab);
        };
        core.SourceChanged += delegate(object sender, CoreWebView2SourceChangedEventArgs e) {
            if (e.IsNewDocument) session.Notifications.Forget(tab);
            else if (!tab.Closed) session.Notifications.ObserveTitle(tab, core.DocumentTitle);
        };
        Program.Log("browser-pid " + core.BrowserProcessId);
        core.DocumentTitleChanged += delegate
        {
            if (tab.Closed) return;
            string title = core.DocumentTitle;
            session.Notifications.ObserveTitle(tab, title);
            if (Program.TestMode && (title == "test-show" || title == "test-error"))
                Program.Log(title);
            tab.Owner.RefreshTabName(tab);
        };
        core.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs e)
        { if (!tab.Closed && e.IsSuccess) { tab.Crashed = false; session.Notifications.ObserveTitle(tab, core.DocumentTitle); }
          if (!tab.Closed) tab.Error.Visible = !e.IsSuccess && !tab.ClosePending && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled;
          tab.Owner.Trace(e.IsSuccess ? "navigation-ok" : "navigation-failed", tab); };
        core.NewWindowRequested += async delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            bool foreground = (ModifierKeys & Keys.Shift) != 0;
            e.Handled = true;
            var deferral = e.GetDeferral();
            try
            {
                tab.Owner.Trace("new-window-request", tab);
                if (!UiTheme.Tabs) {
                    string url = e.Uri;
                    if (Options.ValidPage(url) && !tab.Closed && tab.Owner.selected == tab)
                        tab.Owner.BeginInvoke(new Action(delegate {
                            if (Live(tab) && tab.Owner.selected == tab) core.Navigate(url);
                        }));
                    return;
                }
                BrowserTab child = await tab.Owner.CreateTab(foreground);
                if (child != null && !child.Closed && !child.Owner.closing) e.NewWindow = child.View.CoreWebView2;
            }
            catch (Exception error) { tab.Owner.StartupFailure(error); }
            finally { try { deferral.Complete(); } catch (InvalidOperationException) { } }
        };
        core.WindowCloseRequested += delegate {
            if (!tab.Closed) tab.Owner.BeginInvoke(new Action(async delegate {
                if (UiTheme.Tabs || tab.Owner.selected == tab) await tab.Owner.CloseTab(tab);
            }));
        };
        core.ProcessFailed += delegate { if (!tab.Closed && !tab.Owner.closing) { session.Notifications.Forget(tab); tab.Crashed = true; tab.Error.Text = "ページの処理が停止しました。F5で再試行するか、タブを開き直してください。"; tab.Error.Visible = true; } };
        AttachFeatures(tab);
        ApplyWebTheme(core);
        return tab;
    }

    internal void SelectTab(BrowserTab tab, bool focus = true)
    {
        if (tab.Closed || closing) return;
        bool switching = selected != tab;
        RectangleF origin = switching ? SelectionBounds() : RectangleF.Empty;
        selected = tab;
        UpdatePageCaption();
        foreach (var item in tabs)
        {
            item.View.Visible = item == tab;
            item.Header.Selected = item == tab;
            item.CloseButton.Selected = item == tab;
            item.Header.Divider = tabs.IndexOf(item) + 1 != tabs.IndexOf(tab);
            item.Header.Invalidate(); item.CloseButton.Invalidate();
        }
        if (UiTheme.Tabs) strip.ScrollControlIntoView(tab.Header);
        if (switching) {
            DismissTemplateMenu();
            AnimateSelection(origin);
        }
        tab.View.BringToFront(); if (focus) tab.View.Focus(); Trace("tab-selected", tab);
    }

    void DisposeTab(BrowserTab tab)
    {
        StopTabMotion();
        tab.Closed = true;
        DetachFeatures(tab);
        session.Notifications.Forget(tab);
        tabs.Remove(tab); content.Controls.Remove(tab.View); strip.Controls.Remove(tab.Header);
        tab.View.Dispose(); tab.Header.Dispose(); ArrangeHeaders();
    }

    async Task<bool> CloseTab(BrowserTab tab)
    {
        if (tab.Closed) return true;
        if (closing || tab.ClosePending || tab.Owner != this) return false;
        if ((tabs.Count == 1 || !UiTheme.Tabs) && !exitRequested && !windowClosePending) { HideToTray(); return true; }
        tab.ClosePending = true;
        try { if (!await LeavePage(tab)) return false; }
        catch (Exception e) {
            Program.Log("close-error " + e.GetType().Name);
            if (!closing) MessageBox.Show(this, "タブを安全に閉じられませんでした。ページの応答を待って再試行してください。", "Asanize");
            return false;
        }
        finally { tab.ClosePending = false; }
        if (tab.Closed || closing) return true;
        StopTabMotion();
        int index = tabs.IndexOf(tab); bool active = selected == tab;
        var previous = tab.Header.Bounds;
        string caption = tab.Header.Text;
        DisposeTab(tab);
        if (tabs.Count == 0) { selected = null; Trace("last-tab-closed", tab); closing = true; Close(); return true; }
        if (active) SelectTab(tabs[Math.Min(index, tabs.Count - 1)]);
        if (CanAnimateTabs && !groupClosing) {
            var ghost = new TabButton { Text = caption, Enabled = false, TabStop = false,
                Vertical = verticalTabs, CompactNumber = compactTabs ? index+1 : 0, Selected = active,
                Margin = plus.Margin, Size = previous.Size };
            strip.Controls.Add(ghost);
            strip.Controls.SetChildIndex(ghost, index);
            if (active) AnimateSelection(previous);
            AnimateTabSize(ghost, previous.Width, true);
        }
        Trace("tab-closed", tab);
        return true;
    }

    async Task<bool> LeavePage(BrowserTab tab)
    {
        var core = tab.View.CoreWebView2;
        if (core == null || tab.Crashed || core.Source == "about:blank") return true;
        // Navigate normally to trigger the page's own beforeunload; Dispose alone bypasses it.
        // No script injection, DevTools connection, DOM access or content rewrite.
        var completion = new TaskCompletionSource<bool>();
        ulong navigation = 0;
        bool dialogOpen = false;
        EventHandler<CoreWebView2NavigationStartingEventArgs> start = delegate(object s, CoreWebView2NavigationStartingEventArgs e)
        { if (e.Uri == "about:blank") navigation = e.NavigationId; };
        EventHandler<CoreWebView2NavigationCompletedEventArgs> finish = delegate(object s, CoreWebView2NavigationCompletedEventArgs e)
        { if (navigation != 0 && navigation == e.NavigationId) completion.TrySetResult(e.IsSuccess && core.Source == "about:blank"); };
        EventHandler<CoreWebView2ScriptDialogOpeningEventArgs> dialog = delegate(object s, CoreWebView2ScriptDialogOpeningEventArgs e)
        {
            var defer = e.GetDeferral(); dialogOpen = true;
            BeginInvoke(new Action(delegate {
                try {
                    bool leave = e.Kind == CoreWebView2ScriptDialogKind.Beforeunload &&
                        MessageBox.Show(this, "このページは終了前の確認を求めています。未保存の内容が失われる可能性があります。\nこのタブを閉じますか？", "Asanize", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                    if (leave) e.Accept(); else completion.TrySetResult(false);
                } finally { defer.Complete(); dialogOpen = false; }
            }));
        };
        core.NavigationStarting += start; core.NavigationCompleted += finish; core.ScriptDialogOpening += dialog;
        bool defaultDialogs = core.Settings.AreDefaultScriptDialogsEnabled;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        try {
            core.Navigate("about:blank");
            while (!completion.Task.IsCompleted) {
                if (await Task.WhenAny(completion.Task, Task.Delay(10000)) == completion.Task) break;
                if (!dialogOpen) { core.Stop(); return false; }
            }
            return await completion.Task;
        } finally {
            core.Settings.AreDefaultScriptDialogsEnabled = defaultDialogs;
            core.NavigationStarting -= start; core.NavigationCompleted -= finish; core.ScriptDialogOpening -= dialog;
        }
    }

    internal async Task<bool> ExitWindow()
    {
        if (closing) return true;
        exitRequested = true; windowClosePending = true;
        try {
            if (tabs.Count == 0) { Close(); return true; }
            foreach (var tab in tabs.ToArray()) if (!await CloseTab(tab)) return false;
            return true;
        } finally { windowClosePending = false; if (!closing) exitRequested = false; }
    }

    void ReorderTab(BrowserTab tab, int index)
    {
        if (closing || session.Exiting || groupClosing || tab.ClosePending || tab.Closed) return;
        int old = tabs.IndexOf(tab);
        if (old < 0) return;
        index = Math.Max(0, Math.Min(index, tabs.Count-1));
        tabs.RemoveAt(old); tabs.Insert(index, tab); ArrangeHeaders();
        if (selected != null) SelectTab(selected);
        Program.Log("tab-order " + String.Join(",", tabs.Select(t => t.Id.ToString())));
    }

    int dragOrigin;
    void StartTabDrag(BrowserTab tab, MouseEventArgs e)
    {
        if (!UiTheme.Tabs) return;
        if (session.Exiting || groupClosing || tab.ClosePending) return;
        if (e.Button == MouseButtons.Middle) { BeginInvoke(new Action(async delegate { await CloseTab(tab); })); return; }
        if (e.Button != MouseButtons.Left) return;
        if (sizingTab != null) StopTabMotion();
        dragOrigin = tabs.IndexOf(tab);
        SelectTab(tab, false); dragging = tab; dragStart = tab.Header.PointToScreen(e.Location); dragMoved = false;
        tab.Header.Capture = true;
    }

    void MoveTabDrag(BrowserTab tab, MouseEventArgs e)
    {
        if (dragging != tab) return;
        Point point = tab.Header.PointToScreen(e.Location);
        if (Math.Abs(point.X-dragStart.X) > SystemInformation.DragSize.Width || Math.Abs(point.Y-dragStart.Y) > SystemInformation.DragSize.Height) dragMoved = true;
        if (!dragMoved) return;
        session.ClearDropHints();
        var target = session.DropWindow(point);
        if (target == this) {
            int old = tabs.IndexOf(tab), slot = DropIndex(point);
            if (slot >= 0 && old >= 0) {
                int index = slot > old ? slot-1 : slot;
                if (index != old) SlideReorder(tab, old, index);
            }
        } else if (target != null) target.ShowDropHint(target.DropIndex(point));
        tab.Header.Cursor = target == null ? Cursors.SizeAll : target.verticalTabs ? Cursors.SizeNS : Cursors.SizeWE;
    }

    void EndTabDrag(BrowserTab tab, MouseEventArgs e)
    {
        if (dragging != tab || e.Button != MouseButtons.Left) return;
        Point point = tab.Header.PointToScreen(e.Location);
        MoveTabDrag(tab, e);
        bool moved = dragMoved;
        var destination = session.DropWindow(point);
        int target = destination == null ? -1 : destination.DropIndex(point);
        var safe = header.RectangleToScreen(header.ClientRectangle);
        safe.Inflate(verticalTabs ? TabPx(28) : 0, verticalTabs ? 0 : TabPx(28));
        CancelTabDrag(false);
        if (!moved) return;
        if (destination == this) return;
        else if (destination != null) MoveTabTo(tab, destination, target);
        else if (!safe.Contains(point)) DetachTab(tab, point);
    }

    void CancelTabDrag(bool restore = true)
    {
        var tab = dragging; dragging = null; dragMoved = false;
        if (tab != null && !tab.Header.IsDisposed) { tab.Header.Cursor = Cursors.Default; tab.Header.Capture = false; }
        if (tab != null && restore && tabs.IndexOf(tab) != dragOrigin) ReorderTab(tab, dragOrigin);
        session.ClearDropHints();
    }

    internal int DropIndex(Point screenPoint)
    {
        if (!UiTheme.Tabs || OAuthVisible || hubView != null) return -1;
        if (closing || windowClosePending || groupClosing || session.Exiting || environment == null || !Visible || !Enabled || WindowState == FormWindowState.Minimized) return -1;
        if (!header.ClientRectangle.Contains(header.PointToClient(screenPoint))) return -1;
        Point point = strip.PointToClient(screenPoint);
        if (!strip.ClientRectangle.Contains(point)) return -1;
        if (verticalTabs) return tabs.TakeWhile(tab => point.Y > Slot(tab).Top + tab.Header.Height/2).Count();
        if (point.Y >= TabPx(38)) return -1;
        return tabs.TakeWhile(tab => point.X > Slot(tab).Left + tab.Header.Width/2).Count();
    }

    internal void ShowDropHint(int index)
    {
        if (insertion == index || IsDisposed) return;
        insertion = index; strip.Invalidate();
    }

    void DetachTab(BrowserTab tab, Point point)
    {
        if (!UiTheme.Tabs) return;
        if (closing || windowClosePending || groupClosing || session.Exiting || tab.Closed || tab.ClosePending || tab.View.CoreWebView2 == null) return;
        CancelTabDrag();
        // Keep the WebView control and its HWND alive. Moving the control does not navigate,
        // copy cookies, or create a new controller; its child browser remains attached to it.
        var target = session.CreateWindow(true);
        target.environment = environment; target.testHome = testHome;
        target.StartPosition = FormStartPosition.Manual;
        Rectangle area = Screen.FromPoint(point).WorkingArea;
        target.Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        target.Location = new Point(Math.Max(area.Left, Math.Min(point.X-100, area.Right-target.Width)),
            Math.Max(area.Top, Math.Min(point.Y-24, area.Bottom-target.Height)));
        target.Show();
        MoveTabTo(tab, target, 0);
    }

    void MoveTabTo(BrowserTab tab, BrowserForm target, int destinationIndex)
    {
        if (!UiTheme.Tabs) return;
        if (target == this || closing || windowClosePending || groupClosing || session.Exiting || tab.Closed || tab.ClosePending ||
            tab.Owner != this || target.closing || target.windowClosePending || target.groupClosing || target.IsDisposed ||
            target.environment != environment || tab.View.CoreWebView2 == null) return;
        CancelTabDrag();
        StopTabMotion(); target.StopTabMotion();
        int index = tabs.IndexOf(tab); bool active = selected == tab;
        titles.Hide(tab.Header); titles.SetToolTip(tab.Header, null);
        tabs.RemoveAt(index);
        tab.Owner = target; target.tabs.Insert(Math.Max(0, Math.Min(destinationIndex, target.tabs.Count)), tab);
        target.content.Controls.Add(tab.View); target.strip.Controls.Add(tab.Header);
        target.titles.SetToolTip(tab.Header, tab.Header.Text);
        ArrangeHeaders(); target.ArrangeHeaders(); target.SelectTab(tab);
        if (tabs.Count == 0) { selected = null; closing = true; Close(); }
        else if (active) SelectTab(tabs[Math.Min(index, tabs.Count-1)], false);
        target.Reveal();
        target.Trace("tab-transferred", tab);
        Program.Log("tab-order " + String.Join(",", target.tabs.Select(t => t.Id.ToString())));
    }

    bool QueueShortcut(Keys keys)
    {
        if (OAuthVisible || hubView != null) return false;
        Keys key = keys & Keys.KeyCode;
        bool ctrl = (keys & Keys.Control) != 0, shift = (keys & Keys.Shift) != 0;
        if (!UiTheme.Tabs && ctrl && (key == Keys.Tab || (key >= Keys.D1 && key <= Keys.D9))) return true;
        Action action = null;
        if (keys == (Keys.Control | Keys.T) || keys == (Keys.Control | Keys.N)) action = async delegate { await OpenHome(); };
        else if (keys == (Keys.Control | Keys.W)) action = async delegate { if (selected != null) await CloseTab(selected); };
        else if (ctrl && key == Keys.Tab) action = delegate
        {
            if (tabs.Count > 0) SelectTab(tabs[(tabs.IndexOf(selected) + (shift ? tabs.Count - 1 : 1)) % tabs.Count]);
        };
        else if (ctrl && !shift && key >= Keys.D1 && key <= Keys.D9) action = delegate
        {
            int index = key == Keys.D9 ? tabs.Count - 1 : (int)key - (int)Keys.D1;
            if (index >= 0 && index < tabs.Count) SelectTab(tabs[index]);
        };
        else if (keys == Keys.F5 || keys == (Keys.Control | Keys.R)) action = delegate { if (selected != null && selected.View.CoreWebView2 != null) selected.View.Reload(); };
        else if (keys == (Keys.Alt | Keys.Left)) action = delegate { if (selected != null && selected.View.CanGoBack) selected.View.GoBack(); };
        else if (keys == (Keys.Alt | Keys.Right)) action = delegate { if (selected != null && selected.View.CanGoForward) selected.View.GoForward(); };
        else if (keys == (Keys.Alt | Keys.F4)) action = delegate { Close(); };
        if (key == Keys.Escape && dragging != null) { CancelTabDrag(); return true; }
        if (action == null) return false;
        BeginInvoke(new Action(delegate { if (!closing) action(); })); return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (OAuthVisible && (keyData == Keys.Escape || keyData == (Keys.Control | Keys.W))) {
            oauth.Cancel();
            return true;
        }
        if (hubView != null) return base.ProcessCmdKey(ref msg, keyData);
        return QueueShortcut(keyData) || base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (!backgroundStart) ShowWindow(Handle, 5);
        backgroundStart = false;
    }

    void Trace(string action, BrowserTab tab)
    { Program.Log(action + " tab=" + tab.Id + " count=" + tabs.Count + " selected=" + (selected == null ? 0 : selected.Id)); }
}
