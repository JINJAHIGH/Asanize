using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed partial class BrowserForm
{
    WebView2 hubView;
    BrowserTab hubTarget;
    string hubPage, backdrop;
    bool inserting;

    // Only this isolated, in-memory document has a settings bridge. No host
    // objects or template lists are exposed to a normal Asana document.
    sealed class Request
    {
        public string action { get; set; }
        public bool comments { get; set; }
        public bool enabled { get; set; }
        public TransferScope scope { get; set; }
        public Options settings { get; set; }
        public string id { get; set; }
        public string[] order { get; set; }
        public string title { get; set; }
        public string category { get; set; }
        public string body { get; set; }
    }

    async Task<string> BackgroundAsync()
    {
        var tab = selected;
        if (tab == null || !Live(tab)) return null;
        try {
            using (var buffer = new MemoryStream()) {
                await tab.View.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, buffer);
                if (buffer.Length == 0 || buffer.Length > 1600000) return null;
                return "data:image/jpeg;base64," + Convert.ToBase64String(buffer.ToArray());
            }
        } catch (Exception) { return null; }
    }

    internal async void ShowHub(string page, BrowserTab target = null)
    {
        if (OAuthVisible || hubView != null || closing || session.Exiting || environment == null) return;
        hubPage = page;
        hubTarget = target;
        var view = hubView = new WebView2 { Visible = false, Anchor = AnchorStyles.Top | AnchorStyles.Bottom |
            AnchorStyles.Left | AnchorStyles.Right, Bounds = OverlayBounds, DefaultBackgroundColor = UiTheme.Dark ? Color.FromArgb(31,32,36) : Color.FromArgb(235,238,244) };
        try {
            var image = await BackgroundAsync();
            if (hubView != view || closing || IsDisposed) return;
            backdrop = image;
            Controls.Add(view);
            view.BringToFront();
            await view.EnsureCoreWebView2Async(environment);
            if (hubView != view || closing || view.IsDisposed) return;
            var core = view.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.NewWindowRequested += delegate(object s, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; };
            bool opening = true;
            core.NavigationStarting += delegate(object s, CoreWebView2NavigationStartingEventArgs e) {
                // Permit the single NavigateToString request. Links and dropped files
                // must never replace the local document that owns the settings bridge.
                if (!opening || (e.Uri != "about:blank" && !e.Uri.StartsWith("data:text/html", StringComparison.Ordinal)))
                    e.Cancel = true;
                opening = false;
            };
            core.PermissionRequested += delegate(object s, CoreWebView2PermissionRequestedEventArgs e) {
                e.State = CoreWebView2PermissionState.Deny; e.SavesInProfile = false;
            };
            core.WebMessageReceived += HubMessage;
            core.ProcessFailed += delegate { if (hubView == view && !closing) BeginInvoke(new Action(CloseHub)); };
            core.NavigateToString(ResourceText("hub.html").Replace("__FONT_AWESOME_JSON__", FontIcons.Json));
            await Task.Delay(10000);
            if (hubView == view && !view.Visible && Visible) throw new TimeoutException();
        } catch (Exception e) {
            if (view != hubView || IsDisposed || closing) return;
            Program.Log("hub-open " + e.GetType().Name);
            CloseHub();
            MessageBox.Show(this, "設定画面を開けませんでした。もう一度お試しください。", "Asanize");
        }
    }

    void HubMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var view = hubView;
        if (closing || view == null || view.IsDisposed || view.CoreWebView2 != sender ||
            e.Source != "about:blank" || view.CoreWebView2.Source != "about:blank") return;
        var raw = e.WebMessageAsJson;
        if (raw.Length > 1024 * 1024) return;
        BeginInvoke(new Action(async delegate {
            if (hubView != view || view.IsDisposed || closing || inserting || session.Exiting) return;
            try {
                var request = Json.Deserialize<Request>(raw);
                if (request == null) return;
                var data = session.Data;
                string saved = null, error = null, notice = null;
                switch (request.action) {
                    case "ready":
                        try { data.ReloadTemplates(); } catch (InvalidOperationException ex) { error = ex.Message; }
                        error = error ?? data.Warning;
                        appIcon.Enabled = header.Enabled = content.Enabled = false;
                        if (clipboardBar != null) clipboardBar.Enabled = false;
                        view.Bounds = OverlayBounds;
                        view.Visible = true;
                        if (OAuthVisible) { view.Enabled = false; oauth.BringToFront(); }
                        else { view.BringToFront(); view.Focus(); }
                        break;
                    case "startup": session.Startup.Set(request.enabled); break;
                    case "opening":
                        if (data.Settings.developer) PlayOpening();
                        break;
                    case "restartUpdate":
                        await session.Updates.Check();
                        if (session.Updates.Available && hubView == view && !closing)
                            await session.ExitApplication(true);
                        if (closing || view.IsDisposed) return;
                        break;
                    case "check": CheckRelease(view); return;
                    case "export":
                    case "import":
                        notice = TransferPreferences(request.action == "import", request.scope);
                        if (hubView != view) return;
                        break;
                    case "inbox":
                        session.Notifications.SetInboxOption(request.id, request.enabled, this);
                        if (hubView == view) SyncInboxSettings(true);
                        return;
                    case "apiStatus":
                    case "testAccount":
                    case "retryApi":
                    case "disconnectApi":
                        await ApiSettingsAsync(view, request);
                        return;
                    case "showTemplateIcon":
                        session.SetTemplateIcon(request.comments, DateTime.MinValue);
                        break;
                    case "settings": SaveSettings(request.settings); break;
                    case "resetSettings":
                        data.ResetSettings(request.id);
                        ApplySettings(data.Settings);
                        if (request.id == "all" || request.id == "notifications")
                            session.Notifications.ResetInboxOptions();
                        if ((request.id == "all" || request.id == "startup") && !Program.TestMode && session.Startup.Enabled)
                            session.Startup.Set(false);
                        notice = request.id == "all" ? "すべての設定を初期値に戻しました。" : "選んだ設定を初期値に戻しました。";
                        break;
                    case "eraseData":
                        if (request.body != "削除") throw new InvalidOperationException("確認のため「削除」と入力してください。");
                        if (await session.EraseAndExit()) return;
                        if (hubView != view || view.IsDisposed) return;
                        error = "終了をキャンセルしたため、データは削除していません。";
                        break;
                    case "testNotification":
                        notice = session.Notifications.TestWindowsNotification()
                            ? "Windows にテスト通知を送りました。通知センターで表示を確認してください。"
                            : session.Notifications.Status();
                        break;
                    case "aboutNotifications":
                        var profile = view.CoreWebView2.Profile;
                        if (request.id == "allowWeb" || request.id == "blockWeb")
                            await NotificationBridge.SetWebPermission(profile, request.id == "allowWeb");
                        notice = await session.Notifications.StatusAsync(profile);
                        if (hubView != view || view.IsDisposed || closing) return;
                        break;
                    case "quickOrder": data.SetQuickOrder(request.comments, request.order); break;
                    case "favorite": data.Favorite(request.id); break;
                    case "save": saved = data.Save(request.id, request.title, request.category, request.body, request.comments); break;
                    case "delete": data.Delete(request.id); break;
                    case "insert": InsertPrompt(view, request.id); return;
                    case "close": CloseHub(); return;
                    default: return;
                }
                SendState(error, saved, notice);
            } catch (InvalidOperationException ex) { SendState(ex.Message, null); }
              catch (Exception) { SendState("操作に失敗しました。入力内容を確認してください。", null); }
        }));
    }

    // Status updates and account checks don't replace an editor draft, acknowledge
    // unrelated pending settings, or include account data in the shared hub state.
    async Task ApiSettingsAsync(WebView2 view, Request request)
    {
        var notifications = session.Notifications;
        string result = null;
        try {
            switch (request.action) {
                case "testAccount": result = await notifications.TestAccountAsync(); break;
                case "retryApi": notifications.RetryApi(); break;
                case "disconnectApi": notifications.DisconnectApi(); break;
            }
        } catch (Exception) { result = "API の操作を完了できませんでした。接続状況をご確認ください。"; }
        if (hubView != view || view.IsDisposed || closing) return;
        try {
            var core = view.CoreWebView2;
            if (core != null && core.Source == "about:blank")
                core.PostWebMessageAsJson(Json.Serialize(new {
                    type = "api", id = request.id, status = notifications.ApiStatus, state = notifications.ApiState,
                    readError = notifications.ReadError, result = result
                }));
        } catch (Exception error) { Program.Log("hub-api " + error.GetType().Name); }
    }

    static void DismissHub(WebView2 view)
    {
        view.CoreWebView2.PostWebMessageAsJson("{\"type\":\"dismiss\"}");
    }

    async void CheckRelease(WebView2 view)
    {
        await session.Updates.Check();
        if (hubView == view) SendState(null, null);
    }

    string TransferPreferences(bool import, TransferScope scope)
    {
        if (scope == null) return null;
        using (FileDialog dialog = import ? (FileDialog)new OpenFileDialog() : new SaveFileDialog {
            FileName = "Asanize-" + DateTime.Now.ToString("yyyyMMdd") + ".json", OverwritePrompt = true }) {
            dialog.Title = import ? "個人設定をインポート" : "個人設定をエクスポート";
            dialog.RestoreDirectory = true;
            dialog.Filter = "Asanize (*.json)|*.json";
            dialog.DefaultExt = "json";
            if (dialog.ShowDialog(this) != DialogResult.OK) return null;
            if (import) {
                session.Data.Import(dialog.FileName, scope);
                ApplySettings(session.Data.Settings);
                return "選択した項目をインポートしました。";
            }
            session.Data.Export(dialog.FileName, scope);
            return "選択した項目をエクスポートしました。";
        }
    }

    // A change in another window must not replace an editor draft, reset a search or acknowledge
    // a different pending request. Only send the two current switch values.
    internal void SyncInboxSettings(bool acknowledge = false)
    {
        if (hubView == null || closing || hubView.IsDisposed) return;
        try {
            var core = hubView.CoreWebView2;
            if (core != null && core.Source == "about:blank")
                core.PostWebMessageAsJson(Json.Serialize(new {
                    type = "inbox", inbox = session.Notifications.InboxSettings, acknowledge = acknowledge
                }));
        } catch (Exception error) { Program.Log("hub-inbox " + error.GetType().Name); }
    }

    internal void SyncTemplateIcons()
    {
        if (closing || IsDisposed) return;
        foreach (var tab in tabs.ToArray()) InstallPageTools(tab);
        // A timer or another window may change visibility while a draft is open.
        if (hubView == null || hubView.IsDisposed) return;
        try {
            var core = hubView.CoreWebView2;
            if (core != null && core.Source == "about:blank")
                core.PostWebMessageAsJson(Json.Serialize(new {
                    type = "templateIcons", commentIconVisible = session.CommentIconVisible, dashIconVisible = session.DashIconVisible
                }));
        } catch (Exception e) { Program.Log("template-icon-sync " + e.GetType().Name); }
    }

    void SendState(string error, string saved, string notice = null)
    {
        if (hubView == null || closing || hubView.IsDisposed) return;
        var data = session.Data;
        try {
            hubView.CoreWebView2.PostWebMessageAsJson(Json.Serialize(new {
                type = "state", page = hubPage, canInsert = hubTarget != null,
                startup = session.Startup.Enabled, version = ReleaseChecks.Current, result = session.Updates.Result, updateAvailable = session.Updates.Available,
                pollIntervals = Options.PollIntervals,
                inbox = session.Notifications.InboxSettings, settings = data.Settings, templates = data.Templates,
                commentIconVisible = session.CommentIconVisible, dashIconVisible = session.DashIconVisible,
                quickDash = data.QuickTemplates(false).Select(t => t.id).ToArray(), quickComments = data.QuickTemplates(true).Select(t => t.id).ToArray(),
                manualDash = data.HasQuickOrder(false), manualComments = data.HasQuickOrder(true),
                comments = data.Comments, recentDash = data.Recent(false).ToArray(), recentComments = data.Recent(true).ToArray(),
                icon = Mark, backdrop = backdrop, error = error, savedId = saved, notice = notice
            }));
            backdrop = null;
        } catch (Exception e) { Program.Log("hub-state " + e.GetType().Name); CloseHub(); }
    }

    internal static string InsertScript(string body, bool comments = false)
    {
        string origin = Program.TestMode ? "https://tests.asanize.invalid" : "https://app.asana.com";
        return "location.origin===" + Json.Serialize(origin) + " && window.__asanizePageTools?.insert(" +
            Json.Serialize(body).Replace("\u2028","\\u2028").Replace("\u2029","\\u2029") + (comments ? ",true)" : ",false)");
    }

    async Task<string> PasteTemplate(BrowserTab target, PromptTemplate template, bool comments)
    {
        if (inserting || target == null || target != selected || target.Owner != this || !Live(target) ||
            !Visible || template == null || !NotificationBridge.Trusted(target.View.CoreWebView2.Source))
            return "挿入先または定型文が変わりました。もう一度開いてください。";
        inserting = true;
        try {
            content.Enabled = true;
            string result = await target.View.CoreWebView2.ExecuteScriptAsync(InsertScript(template.body, comments));
            if (result == "true") {
                session.Data.RecordInsertion(template.id);
                return null;
            }
            foreach (string key in new[] { "タスク名", "担当者", "タスクURL" })
                if (result == Json.Serialize(key)) return key + "を取得できませんでした。タスク詳細を確認してください。";
        } catch (Exception e) { Program.Log("template-insert " + e.GetType().Name); }
        finally {
            inserting = false;
            if (hubView != null && !closing) content.Enabled = false;
        }
        return comments ? "コメント欄を確認できませんでした。もう一度「感謝」の横から開いてください。" :
            "Dash の入力欄を確認できませんでした。もう一度 @ の横から開いてください。";
    }

    async void InsertPrompt(WebView2 view, string id)
    {
        bool comments = hubPage == "comments";
        var template = session.Data.Library(comments).FirstOrDefault(t => t.id == id);
        string error = await PasteTemplate(hubTarget, template, comments);
        if (hubView != view) return;
        if (error == null) DismissHub(view);
        else SendState(error, null);
    }

    // Keep titles in a native menu. The page receives only the selected text.
    ContextMenuStrip quickMenu;
    object templateRequest;

    void DismissTemplateMenu()
    {
        // An outside press can arrive while the editor check is still in flight.
        templateRequest = null;
        if (quickMenu != null) quickMenu.Close();
    }

    void ShowTemplateMenu(BrowserTab target, Point anchor, bool comments, bool context)
    {
        if (quickMenu != null || hubView != null || inserting || closing) return;
        var menu = quickMenu = new ContextMenuStrip();
        if (context) {
            var hide = new ToolStripMenuItem("非表示") { Tag = "square-minus" };
            AddHideDuration(hide, comments, "1分", 1);
            AddHideDuration(hide, comments, "1時間", 60);
            AddHideDuration(hide, comments, "無期限", null);
            menu.Items.Add(hide);
        } else AddQuickTemplates(menu, target, comments);
        string label = comments ? "コメント定型文を表示" : "Dashテンプレートを表示";
        string all = comments ? "すべての定型文  ▼" : "すべてのテンプレート  ▼";
        var more = new ToolStripMenuItem(context ? label : all) {
            Tag = !context ? "more" : comments ? "comment" : "layer-group"
        };
        more.Click += delegate {
            if (target == selected && target.Owner == this && Live(target)) ShowHub(comments ? "comments" : "templates", target);
        };
        menu.Items.Add(more);
        ModernMenu.Apply(menu);
        menu.Closed += delegate {
            quickMenu = null;
            if (!closing && IsHandleCreated) BeginInvoke(new Action(menu.Dispose));
            else menu.Dispose();
        };
        // Keep the trigger clickable even when the menu opens near a screen edge.
        int gap = TabPx(32);
        int width = menu.GetPreferredSize(Size.Empty).Width;
        bool left = anchor.X + gap + width > Screen.FromPoint(anchor).WorkingArea.Right;
        anchor.X += left ? -gap : gap;
        menu.Show(anchor, left ? ToolStripDropDownDirection.BelowLeft : ToolStripDropDownDirection.BelowRight);
    }

    void AddHideDuration(ToolStripMenuItem hide, bool comments, string label, int? minutes)
    {
        var choice = new ToolStripMenuItem(label) { Tag = minutes.HasValue ? "history" : "square-minus" };
        choice.Click += delegate {
            try { session.SetTemplateIcon(comments, minutes.HasValue ? DateTime.UtcNow.AddMinutes(minutes.Value) : DateTime.MaxValue); }
            catch (InvalidOperationException error) { MessageBox.Show(this, error.Message, comments ? "コメント定型文" : "Dashテンプレート"); }
        };
        hide.DropDownItems.Add(choice);
    }

    void AddQuickTemplates(ContextMenuStrip menu, BrowserTab target, bool comments)
    {
        foreach (var item in session.Data.QuickTemplates(comments)) {
            string title = item.title.Length > 32 ? item.title.Substring(0, Char.IsHighSurrogate(item.title[31]) ? 31 : 32) + "…" : item.title;
            var row = new ToolStripMenuItem(title.Replace("&", "&&")) { Tag = item.favorite ? "starFilled" : comments ? "comment" : "layer-group", AccessibleName = item.title };
            row.Click += async delegate {
                if (hubView != null || closing || IsDisposed) return;
                var current = session.Data.Library(comments).FirstOrDefault(t => t.id == item.id && t.body == item.body);
                string error = await PasteTemplate(target, current, comments);
                if (error != null && !closing && !IsDisposed) MessageBox.Show(this, error, comments ? "コメント定型文" : "Dashテンプレート");
            };
            menu.Items.Add(row);
        }
    }

    void CloseHub()
    {
        var current = hubView;
        if (current == null) return;
        hubView = null; hubTarget = null; backdrop = null;
        if (!closing && !IsDisposed && !OAuthVisible) {
            appIcon.Enabled = header.Enabled = content.Enabled = true;
            if (clipboardBar != null) clipboardBar.Enabled = true;
        }
        if (!current.IsDisposed) current.Dispose();
        if (!closing && !IsDisposed && selected != null && Live(selected)) selected.View.Focus();
    }
}
