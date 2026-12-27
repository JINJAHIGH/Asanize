using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

internal sealed partial class BrowserTab
{
    internal string TaskCaption, TaskPage, LastVisit;
    internal int ReadVersion;
}

internal sealed partial class BrowserForm
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
    static readonly string Mark = "data:image/png;base64," + Convert.ToBase64String(ResourceBytes("app.notification-color.png"));
    static readonly Lazy<string> CelebrationSheet = new Lazy<string>(() =>
        "data:image/png;base64," + Convert.ToBase64String(ResourceBytes("celebrations.png")));
    static readonly string FeatureScript = ResourceText("features.js").Replace("/*__EFFECTS__*/", ResourceText("effects.js"))
        .Replace("/*__GUARDS__*/", ResourceText("guards.js"))
        .Replace("__ICON__", Mark)
        .Replace("__ORIGIN__", Program.TestMode ? "https://tests.petal.invalid" : "https://app.asana.com");
    static byte[] ResourceBytes(string name)
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        using (var bytes = new MemoryStream()) { stream.CopyTo(bytes); return bytes.ToArray(); }
    }
    static string ResourceText(string name)
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
    }

    void InstallFeatures()
    {
        ApplyTabLayout(session.Data.Settings.vertical, session.Data.Settings.compact);
        Activated += delegate {
            if (closing || IsDisposed) return;
            BeginInvoke(new Action(delegate {
                if (closing || IsDisposed || !Visible || hubView != null || OAuthVisible) return;
                if (selected != null) RecordVisit(selected);
                CheckClipboard();
            }));
        };
        FormClosed += delegate { CloseHub(); };
    }

    // Dock above the page, below the tab strip. Each window observes the same OAuth attempt.
    readonly Panel apiBanner = new Panel { Dock = DockStyle.Top, Visible = false, Height = 46,
        Padding = new Padding(14, 7, 10, 7), AccessibleName = "Asana APIの接続状況" };
    readonly Label apiMessage = new Label { Dock = DockStyle.Fill, AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft, AccessibleRole = AccessibleRole.Alert };
    readonly Button reconnect = new Button { Dock = DockStyle.Right, Width = 112,
        FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(40, 87, 181), ForeColor = Color.White };

    void InstallApiBanner()
    {
        var font = new Font("Yu Gothic UI", 10);
        apiBanner.Font = font;
        apiBanner.Controls.Add(apiMessage);
        apiBanner.Controls.Add(reconnect);
        reconnect.FlatAppearance.BorderSize = 0;
        reconnect.Click += delegate { session.Notifications.RetryApi(); };
        session.Notifications.ApiConnectionChanged += SyncApiBanner;
        Disposed += delegate {
            session.Notifications.ApiConnectionChanged -= SyncApiBanner;
            font.Dispose();
        };
        SyncApiBanner();
    }

    void SyncApiBanner()
    {
        if (closing || IsDisposed) return;
        var notifications = session.Notifications;
        bool pending = notifications.Reconnecting;
        apiBanner.BackColor = UiTheme.Dark ? Color.FromArgb(68, 50, 28) : Color.FromArgb(255, 244, 212);
        apiMessage.ForeColor = UiTheme.Dark ? Color.FromArgb(255, 227, 166) : Color.FromArgb(99, 57, 6);
        apiMessage.Text = pending ? "ポップアップでAsanaへのアクセスを許可してください。" :
            "Asana APIの認証が必要です。";
        reconnect.Text = pending ? "接続中…" : "再接続";
        reconnect.Enabled = !pending;
        apiBanner.Visible = notifications.NeedsReconnect;
    }

    internal void ChangeLayout(bool vertical, bool compact)
    {
        var next = session.Data.Settings.Copy();
        next.vertical = vertical;
        next.compact = !vertical || compact;
        try { SaveSettings(next); }
        catch (InvalidOperationException error) { MessageBox.Show(this, error.Message, "Petal"); }
    }

    void SaveSettings(Options options)
    {
        var previous = session.Data.Settings;
        session.Data.Update(options);
        if (options.dashIcon && !previous.dashIcon) session.Data.SaveTemplateIcon(false,DateTime.MinValue);
        if (options.commentIcon && !previous.commentIcon) session.Data.SaveTemplateIcon(true,DateTime.MinValue);
        ApplySettings(options);
    }

    void ApplySettings(Options options)
    {
        session.SettingsChanged();
        session.Updates.Enable(options.autoUpdate);
        session.Notifications.Privacy = options.privacy;
        session.Notifications.MarkReadOnClick = options.markReadOnClick;
        foreach (var form in session.Windows.ToArray()) {
            if (form.closing || form.IsDisposed) continue;
            if (form.verticalTabs != options.vertical || form.autoCollapse != (options.compact && options.vertical))
                form.ApplyTabLayout(options.vertical, options.compact);
            if (!options.clipboard) form.HideClipboard();
            foreach (var tab in form.tabs) {
                form.RefreshTabName(tab);
                InstallPageTools(tab);
            }
        }
    }

    static bool Live(BrowserTab tab)
    {
        return !tab.Closed && !tab.ClosePending && !tab.Crashed && !tab.Owner.closing && !tab.Owner.IsDisposed &&
            !tab.View.IsDisposed && tab.View.CoreWebView2 != null;
    }

    void AttachFeatures(BrowserTab tab)
    {
        var core = tab.View.CoreWebView2;
        core.DOMContentLoaded += delegate { InstallPageTools(tab); };
        core.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs args) {
            if (args.IsSuccess) InstallPageTools(tab);
        };
        core.SourceChanged += delegate(object sender, CoreWebView2SourceChangedEventArgs args) {
            if (!Live(tab)) return;
            tab.ReadVersion++;
            tab.TaskCaption = tab.TaskPage = null;
            tab.Owner.RefreshTabName(tab);
            if (!args.IsNewDocument) ReadTask(tab);
        };
        core.WebMessageReceived += async delegate(object sender, CoreWebView2WebMessageReceivedEventArgs args) {
            try {
                if (!Live(tab) || !NotificationBridge.Trusted(core.Source) || !NotificationBridge.Trusted(args.Source)) return;
                string signal = args.WebMessageAsJson;
                if (signal == "\"petal.task\"") { ReadTask(tab); return; }
                // Only send the sprite sheet when a task is first completed in this document.
                if (signal == "\"petal.celebrations\"") {
                    await core.ExecuteScriptAsync("window.__petalPageTools?.loadCelebrations('" + CelebrationSheet.Value + "')");
                    return;
                }
                var owner = tab.Owner;
                if (owner.selected != tab || !owner.Visible || owner.hubView != null) return;
                if (signal == "\"petal.settings\"") {
                    owner.DismissTemplateMenu();
                    owner.ShowHub("settings");
                    return;
                }
                if (signal == "\"petal.dismissTemplateMenu\"") { owner.DismissTemplateMenu(); return; }
                bool comments, context = false, quick = false;
                switch (signal) {
                    case "\"petal.templates\"": comments = false; break;
                    case "\"petal.dashMenu\"": comments = false; context = true; break;
                    case "\"petal.dashQuick\"": comments = false; quick = true; break;
                    case "\"petal.comments\"": comments = true; break;
                    case "\"petal.quick\"": comments = true; quick = true; break;
                    case "\"petal.commentMenu\"": comments = true; context = true; break;
                    default: return;
                }
                // Switching buttons sends a dismissal first. A repeated click
                // cancels either the visible popup or its pending editor check.
                if (owner.quickMenu != null || owner.templateRequest != null) {
                    owner.DismissTemplateMenu();
                    if (quick || context) return;
                }
                var request = owner.templateRequest = new object();
                var anchor = Cursor.Position;
                string page = core.Source;
                string check = comments ? "window.__petalPageTools?.hasTarget(true)" : "window.__petalPageTools?.hasTarget(false)";
                try {
                    if (await core.ExecuteScriptAsync(check) != "true" || request != owner.templateRequest ||
                        !Live(tab) || core.Source != page || owner != tab.Owner || !owner.Visible || owner.selected != tab) return;
                } finally {
                    if (request == owner.templateRequest) owner.templateRequest = null;
                }
                if (!(comments ? owner.session.CommentIconVisible : owner.session.DashIconVisible)) return;
                if (context || quick) owner.ShowTemplateMenu(tab, anchor, comments, context);
                else owner.ShowHub(comments ? "comments" : "templates", tab);
            } catch (Exception e) { Program.Log("page-tools " + e.GetType().Name); }
        };
    }

    static async void InstallPageTools(BrowserTab tab)
    {
        if (!Live(tab)) return;
        try {
            var core = tab.View.CoreWebView2;
            if (!NotificationBridge.Trusted(core.Source)) return;
            var session = tab.Owner.session;
            var options = session.Data.Settings;
            // Never expose saved URLs, private settings or template data to the page.
            var guards = new {
                options.confirmComplete, options.confirmComment, options.confirmDeleteTask, options.confirmCreateTask,
                options.confirmRemoveMember, options.confirmRename, options.confirmInvite, options.confirmDash,
                options.confirmDeleteComment, options.detailCompletionOnly
            };
            await core.ExecuteScriptAsync(FeatureScript.Replace("__SHOW_COMMENTS__", session.CommentIconVisible ? "true" : "false")
                .Replace("__GUARD_OPTIONS__", Json.Serialize(guards))
                .Replace("__CELEBRATION_COUNT__", options.celebrationCount.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("__SHOW_DASH__", session.DashIconVisible ? "true" : "false")
                .Replace("__ANIMATIONS__", session.Data.Settings.animations ? "true" : "false")
                .Replace("__TRIPLE__", session.Data.Settings.tripleCelebration ? "true" : "false")
                .Replace("__ROCKET__", session.Data.Settings.rocket ? "true" : "false"));
        } catch (Exception e) { Program.Log("page-setup " + e.GetType().Name); }
    }

    void DetachFeatures(BrowserTab tab)
    {
        tab.ReadVersion++;
        if (hubTarget == tab) CloseHub();
    }

    static async void ReadTask(BrowserTab tab)
    {
        int read = ++tab.ReadVersion;
        await Task.Delay(260);
        try {
            if (!Live(tab) || read != tab.ReadVersion) return;
            var core = tab.View.CoreWebView2;
            string page = core.Source;
            if (!NotificationBridge.Trusted(page)) return;
            string raw = await core.ExecuteScriptAsync("window.__petalPageTools?.taskName() || ''");
            if (!Live(tab) || read != tab.ReadVersion || core.Source != page || raw.Length > 4096) return;
            var text = Json.Deserialize<string>(raw);
            tab.TaskCaption = String.IsNullOrWhiteSpace(text) ? null : text.Trim();
            tab.TaskPage = page;
            tab.Owner.RefreshTabName(tab);
            tab.Owner.RecordVisit(tab);
        } catch (Exception e) { Program.Log("task-read " + e.GetType().Name); }
    }

    internal static string ShortTitle(string raw, string task, bool auto)
    {
        raw = raw ?? "";
        if (!auto) return raw;
        var prefix = raw.StartsWith("●", StringComparison.Ordinal) ? "● " : "";
        if (!String.IsNullOrWhiteSpace(task)) return prefix + task;
        var m = Regex.Match(raw, @"(?:受信トレイ|Inbox)\s+[-–]\s+(.+)\s+[-–]\s+Asana\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return m.Success ? prefix + m.Groups[1].Value.Trim() : raw;
    }

    internal void RefreshTabName(BrowserTab tab)
    {
        if (!Live(tab)) return;
        var core = tab.View.CoreWebView2;
        var raw = core.DocumentTitle;
        string text = ShortTitle(raw, core.Source == tab.TaskPage ? tab.TaskCaption : null,
            session.Data.Settings.autoName && NotificationBridge.Trusted(core.Source));
        if (String.IsNullOrWhiteSpace(text)) return;
        tab.Header.Text = text;
        if (tab == selected) UpdatePageCaption();
        tab.Header.AccessibleName = text;
        titles.SetToolTip(tab.Header, text);
    }

    BrowserTab visited;
    internal void OnTabSelected(BrowserTab tab)
    {
        if (visited != tab) {
            DismissTemplateMenu();
            visited = tab;
            tab.LastVisit = null;
        }
        RecordVisit(tab);
    }

    void RecordVisit(BrowserTab tab)
    {
        if (!session.Data.Settings.history || tab != selected || !Visible || !Live(tab) || String.IsNullOrEmpty(tab.TaskCaption)) return;
        if (tab.TaskPage != tab.View.CoreWebView2.Source || !IsTaskPage(tab.TaskPage)) return;
        string key = tab.TaskPage + "\n" + tab.TaskCaption;
        if (tab.LastVisit == key) return;
        try {
            session.Data.Record(tab.TaskCaption, tab.TaskPage);
            tab.LastVisit = key;
        } catch (InvalidOperationException e) { historyWarning = e.Message; }
    }

    internal static bool IsTaskPage(string page)
    {
        string url = AsanaLink(page);
        if (url == null) return false;
        string path = new Uri(url).AbsolutePath;
        return Regex.IsMatch(path, @"\A/1/[0-9]+/(?:[^/]+/)*(?:task|item)/[0-9]+(?:/|$)|\A/0/[0-9]+/[0-9]+(?:/|$)");
    }

    internal static string AsanaLink(string value)
    {
        if (String.IsNullOrWhiteSpace(value) || value.Length > 4096) return null;
        string text = value.Trim();
        if (!Regex.IsMatch(text, @"\Ahttps://app\.asana\.com(?::443)?(?:/|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
            text.Contains("\\") || text.Any(c => Char.IsControl(c) || Char.IsWhiteSpace(c))) return null;
        Uri url;
        if (!Uri.TryCreate(text, UriKind.Absolute, out url) || !url.IsDefaultPort ||
            url.Host != "app.asana.com" || !String.IsNullOrEmpty(url.UserInfo)) return null;
        return url.AbsoluteUri;
    }

    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    Panel clipboardBar;
    string offered;
    void CheckClipboard()
    {
        if (Program.TestMode || !session.Data.Settings.clipboard) return;
        uint sequence = GetClipboardSequenceNumber();
        if (session.ClipboardSequence == sequence && sequence != 0) return;
        foreach (var form in session.Windows.ToArray()) form.HideClipboard();
        try {
            if (!Clipboard.ContainsText(TextDataFormat.UnicodeText)) return;
            var link = AsanaLink(Clipboard.GetText(TextDataFormat.UnicodeText));
            if (link == null || sequence != GetClipboardSequenceNumber()) return;
            session.ClipboardSequence = sequence;
            OfferLink(link);
        } catch (ExternalException) { }
    }

    void HideClipboard()
    {
        offered = null;
        if (clipboardBar != null) { clipboardBar.Dispose(); clipboardBar = null; }
    }

    internal void OfferLink(string link)
    {
        HideClipboard();
        if ((offered = AsanaLink(link)) == null) return;
        var bar = clipboardBar = new Panel { Dock = DockStyle.Top, Height = TabPx(45), BackColor = UiTheme.ClipboardBackground,
            Padding = new Padding(TabPx(12),TabPx(6),TabPx(8),TabPx(6)) };
        var prompt = new Label { Dock = DockStyle.Fill, Font = new Font("Yu Gothic UI", 10), AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft, ForeColor = UiTheme.ClipboardText, Text = "クリップボードの Asana リンクを開きますか？" };
        var open = new Button { Text = "開く", Dock = DockStyle.Right, Width = TabPx(76), FlatStyle = FlatStyle.Flat,
            ForeColor = Color.White, BackColor = Color.FromArgb(42,102,218), Font = new Font("Yu Gothic UI", 10) };
        var dismiss = new Button { Text = "×", AccessibleName = "リンクの提案を閉じる", Dock = DockStyle.Right,
            Width = TabPx(36), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 13) };
        dismiss.ForeColor = UiTheme.ClipboardText;
        open.FlatAppearance.BorderSize = dismiss.FlatAppearance.BorderSize = 0;
        open.Click += async delegate { string url = offered; HideClipboard(); await OpenLink(url); };
        dismiss.Click += delegate { HideClipboard(); };
        bar.Controls.Add(prompt); bar.Controls.Add(open); bar.Controls.Add(dismiss);
        Controls.Add(bar); Controls.SetChildIndex(bar, Controls.GetChildIndex(content) + 1);
    }

    internal const string ConnectivityUrl = "https://connectivity-test.asana.com/";

    internal Task OpenConnectivityTest()
    {
        // Only this fixed destination bypasses the app.asana.com link validator.
        return OpenNewTab(Program.TestMode ? "https://tests.petal.invalid/tabs.html?connectivity-test" : ConnectivityUrl);
    }

    Task OpenLink(string url) { return OpenNewTab(AsanaLink(url)); }

    async Task OpenNewTab(string url)
    {
        if (url == null || closing || windowClosePending || session.Exiting || environment == null) return;
        try {
            var tab = await NavigationTarget();
            if (tab != null && Live(tab)) tab.View.CoreWebView2.Navigate(url);
        } catch (Exception) {
            if (!IsDisposed && !closing) MessageBox.Show(this, "リンクを開けませんでした。", "Petal");
        }
    }
}
