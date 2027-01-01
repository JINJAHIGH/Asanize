using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

// One router per application. No page text, URLs, account identifiers or Web tags
// are written to disk by the router. Windows owns the actual notification history.
internal sealed class NotificationBridge : IDisposable
{
    sealed class Item
    {
        internal readonly string Id = Guid.NewGuid().ToString("N").Substring(0, 16);
        internal readonly DateTime Created = DateTime.UtcNow;
        internal BrowserTab Tab;
        internal string Workspace;
        internal string Story, StoryPath, ApiUrl;
        internal CoreWebView2Notification Web;
        internal string Tag;
        internal EventHandler<object> CloseHandler;
        internal bool Shown;
        internal bool Unread { get { return Tab != null && Web == null && Story == null; } }
    }

    readonly WindowsToasts windows;
    readonly Action<BrowserTab> reveal;
    readonly Dictionary<string, Item> active = new Dictionary<string, Item>();
    readonly Timer expiry = new Timer { Interval = 60000 };
    sealed class Inbox
    {
        internal readonly HashSet<BrowserTab> Marked = new HashSet<BrowserTab>();
        internal DateTime LastWeb;
        internal DateTime LastStory;
        internal InboxReader Reader;
        internal DateTime? Pending;
        internal bool RecentWeb { get { return (DateTime.UtcNow - LastWeb).TotalSeconds < 6; } }
    }
    readonly Timer debounce = new Timer { Interval = 250 };
    readonly Dictionary<BrowserTab, DateTime> loaded = new Dictionary<BrowserTab, DateTime>();
    readonly Dictionary<BrowserTab, string> workspaces = new Dictionary<BrowserTab, string>();
    readonly Dictionary<string, Inbox> inboxes = new Dictionary<string, Inbox>();
    bool unreadEnabled, storiesEnabled, readerEnabled;
    readonly string option, storiesOption, storiesDisabled, readerOption;
    readonly StoragePaths paths;
    CoreWebView2Environment apiEnvironment;
    Func<BrowserForm> apiOwner;
    Action<string> openNotice;
    ApiNotifications api;
    bool disconnected;
    internal event Action ApiConnectionChanged;
    internal event Action<int?> UnreadCountChanged;
    internal bool NeedsReconnect { get { return api != null && api.NeedsReconnect; } }
    internal bool Reconnecting { get { return api != null && api.Reconnecting; } }
    internal string ApiStatus { get { return api == null ? (Program.TestMode ? "試験モード・外部通信なし" : "準備中") : api.Status; } }
    internal string ApiState { get { return api == null ? "pending" : api.State; } }
    internal string ReadError { get { return api == null || !MarkReadOnClick ? null : api.ReadError; } }

    internal void StartApi(CoreWebView2Environment environment, Action<string> open, Func<BrowserForm> owner)
    {
        if (Program.TestMode || api != null) return;
        apiEnvironment = environment;
        apiOwner = owner;
        openNotice = open;
        AttachApi(ApiNotifications.Create(environment, DeliverApi, owner));
        if (storiesEnabled) ConnectApi(false);
    }

    void ConnectApi(bool manual)
    {
        if (api == null || disconnected) {
            if (apiEnvironment == null) return;
            AttachApi(ApiNotifications.Create(apiEnvironment, DeliverApi, apiOwner));
        }
        if (api.RateLimited || api.Reconnecting) return;
        api.Start(storiesEnabled, manual);
    }

    internal void AttachApi(ApiNotifications service)
    {
        if (api != null) {
            api.ConnectionChanged -= ReportApiConnection;
            api.UnreadCountChanged -= ReportUnreadCount;
            api.Dispose();
        }
        api = service;
        disconnected = false;
        if (api != null) {
            api.WorkspaceId = paths.NotificationWorkspaceId;
            api.PollSeconds = pollSeconds;
            api.ConnectionChanged += ReportApiConnection;
            api.UnreadCountChanged += ReportUnreadCount;
        }
        ReportUnreadCount(api == null ? null : api.UnreadCount);
        ReportApiConnection();
    }

    void ReportUnreadCount(int? count)
    {
        // Windows banner preferences do not affect the Asana Inbox count.
        var changed = UnreadCountChanged;
        if (changed != null) changed(storiesEnabled ? count : null);
    }

    void ReportApiConnection()
    {
        var changed = ApiConnectionChanged;
        if (changed != null) changed();
    }

    internal void RetryApi() { ConnectApi(true); }
    internal Task<string> TestAccountAsync()
    {
        if (disconnected) RetryApi();
        return api == null ? Task.FromResult(ApiStatus) : api.TestAccountAsync();
    }

    internal void DisconnectApi()
    {
        if (api != null) api.Disconnect();
        disconnected = true;
        if (storiesEnabled) SetInboxOption("stories", false, null);
    }

    internal void DeliverApi(ApiNotice notice)
    {
        if (!IncludesWorkspace(notice.Workspace) || (!storiesEnabled && !Program.TestMode) || active.Values.Any(i => i.Story == notice.Id)) return;
        Inbox inbox;
        if (inboxes.TryGetValue(notice.Workspace, out inbox)) {
            CancelUnread(notice.Workspace);
            inbox.LastStory = DateTime.UtcNow;
        }
        Submit(new Item { Story = notice.Id, Workspace = notice.Workspace, ApiUrl = notice.Url },
            notice.Title, notice.Body, false, false, false);
    }

    internal int Received { get; private set; }
    internal int Submitted { get; private set; }
    internal int QuietUpdates { get; private set; }
    internal int UnreadSubmitted { get; private set; }
    internal int StorySubmitted { get; private set; }
    internal int Failures { get; private set; }
    internal int Clicks { get; private set; }
    internal int MarkChanges { get; private set; }
    internal int ActiveCount { get { return active.Count; } }
    internal string LastId { get; private set; }
    internal bool Privacy { get; set; }
    int pollSeconds = Options.DefaultPollSeconds;
    internal int PollSeconds
    {
        get { return pollSeconds; }
        set {
            pollSeconds = value;
            if (api != null) api.PollSeconds = value;
        }
    }
    internal bool MarkReadOnClick { get; set; }
    internal Func<bool> AllowDelivery;
    internal void UpdateAvailable(string version)
    {
        Submit(new Item(), "Asanize " + version, "新しいバージョンがあります。設定の「Asanize について」をご確認ください。", true, false, false);
    }
    // Keep the saved preference intact while API notifications take priority.
    internal bool ReaderActive { get { return readerEnabled && !storiesEnabled; } }
    internal bool UnreadActive { get { return unreadEnabled && !storiesEnabled && !readerEnabled; } }
    internal bool UnreadEnabled
    {
        get { return unreadEnabled; }
        set {
            unreadEnabled = value;
            if (!value) StopUnread();
        }
    }

    internal NotificationBridge(StoragePaths paths, Action<BrowserTab> show)
    {
        this.paths = paths;
        option = Path.Combine(paths.Settings, "notify-unread.enabled");
        storiesOption = Path.Combine(paths.Settings, "notify-stories.enabled");
        storiesDisabled = Path.Combine(paths.Settings, "notify-stories.disabled");
        reveal = show;
        windows = new WindowsToasts(Clicked, id => Finish(id, true), Failed);
        unreadEnabled = !paths.Unavailable && File.Exists(option);
        readerOption = Path.Combine(paths.Settings, "notify-reader.enabled");
        readerEnabled = !paths.Unavailable && File.Exists(readerOption);
        storiesEnabled = !paths.Unavailable && !File.Exists(storiesDisabled);
        MarkReadOnClick = true;
        debounce.Tick += delegate {
            debounce.Stop();
            foreach (var pair in inboxes.ToArray()) {
                var inbox = pair.Value;
                if (!inbox.Pending.HasValue) continue;
                if (inbox.Pending.Value > DateTime.UtcNow) { debounce.Start(); continue; }
                inbox.Pending = null;
                var source = inbox.Marked.FirstOrDefault(IsLive);
                if (source != null && UnreadActive && !inbox.RecentWeb)
                    Submit(new Item { Tab = source, Workspace = pair.Key }, "Asana の受信トレイ",
                        "新着マークが付きました。クリックして受信トレイを確認してください。", false, false, false);
            }
        };
        expiry.Tick += delegate {
            var limit = DateTime.UtcNow.AddHours(-72);
            foreach (var item in active.Values.Where(i => i.Created < limit).ToArray()) Finish(item.Id, true);
        };
        expiry.Start();
    }

    internal static bool Trusted(string url)
    {
        Uri uri;
        return Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
            uri.Host == (Program.TestMode ? "tests.asanize.invalid" : "app.asana.com");
    }

    static bool IsLive(BrowserTab tab)
    {
        return !tab.Closed && !tab.Crashed && !tab.Owner.IsDisposed && tab.View.CoreWebView2 != null &&
            Trusted(tab.View.CoreWebView2.Source);
    }

    internal event Action InboxSettingsChanged;
    internal object InboxSettings { get { return new { stories = storiesEnabled, reader = readerEnabled, unread = UnreadEnabled }; } }

    internal Func<IWin32Window, string, bool> ConfirmEnable = (owner, message) =>
        MessageBox.Show(owner, message, "Asanize", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    // All settings windows commit through the same confirmation, storage and reader lifecycle.
    internal void SetInboxOption(string id, bool enable, IWin32Window owner)
    {
        bool stories = id == "stories";
        bool reader = id == "reader";
        if (!stories && !reader && id != "unread") throw new InvalidOperationException("通知の種類を確認してください。");
        if (!stories && (storiesEnabled || (!reader && readerEnabled))) return;
        if ((stories ? storiesEnabled : reader ? readerEnabled : UnreadEnabled) == enable) return;
        if (enable) {
            string prompt = stories
                ? "OAuthで接続した本人の通知対象ワークスペースを確認し、新しい未読通知を表示します。\n" +
                  "API経由の通知取得がオンの間は、受信トレイの読み取りと新着マーク通知を休止します。\n" +
                  "Web版からログアウトしても通知は続きます。アカウントを変更する前に「接続を解除」を使ってください。"
                : reader ? "開いているワークスペースの受信トレイをバックグラウンドで読み取り、新着の件名と本文を通知します。新着マークだけの通知は休止します。"
                : "Asana のタイトルに新着マーク（●）が付いたときに、本文を含まない通知を出します。\n" +
                  "マークが残っている間の追加通知はありません。";
            if (!ConfirmEnable(owner, prompt + "\nAsana の「Asanize通知」の種類別設定とは独立して動作します。有効にしますか？")) return;
        }
        SaveOption(stories ? storiesOption : reader ? readerOption : option, enable);
        if (stories) SetStoriesEnabled(enable);
        else if (reader) SetReaderEnabled(enable);
        else UnreadEnabled = enable;
        var changed = InboxSettingsChanged;
        if (changed != null) changed();
    }

    internal void ResetInboxOptions()
    {
        SaveOption(option, false);
        UnreadEnabled = false;
        SaveOption(readerOption, false);
        if (readerEnabled) SetReaderEnabled(false);
        SaveOption(storiesOption, true);
        if (!storiesEnabled) SetStoriesEnabled(true, false);
        var changed = InboxSettingsChanged;
        if (changed != null) changed();
    }

    void SaveOption(string path, bool enable)
    {
        if (paths.Unavailable) throw new InvalidOperationException(paths.Warning);
        try {
            if (enable || path == storiesOption) Directory.CreateDirectory(paths.Settings);
            if (path == storiesOption) {
                string previous = enable ? storiesDisabled : storiesOption;
                string current = enable ? storiesOption : storiesDisabled;
                if (File.Exists(current)) File.Delete(previous);
                else if (File.Exists(previous)) File.Move(previous, current);
                else File.WriteAllText(current, "1");
            } else if (enable) File.WriteAllText(path, "1");
            else File.Delete(path);
            return;
        } catch (IOException) { }
          catch (UnauthorizedAccessException) { }
        throw new InvalidOperationException("通知設定を保存できませんでした。");
    }

    void SetReaderEnabled(bool enable)
    {
        readerEnabled = enable;
        if (ReaderActive) StopUnread();
        SyncReaders();
    }

    void SetStoriesEnabled(bool enable, bool manual = true)
    {
        storiesEnabled = enable;
        if (enable) StopUnread();
        if (enable) ConnectApi(manual);
        else if (api != null) api.SetEnabled(false);
        SyncReaders();
    }

    void SyncReaders()
    {
        foreach (var key in inboxes.Keys.ToArray()) {
            var inbox = inboxes[key];
            if (ReaderActive) StartReader(key, inbox);
            else if (inbox.Reader != null) { inbox.Reader.Dispose(); inbox.Reader = null; }
        }
        foreach (var item in active.Values.Where(i => i.Story != null &&
            (i.Tab == null ? !storiesEnabled : !ReaderActive)).ToArray()) Finish(item.Id, false);
    }

    internal BrowserTab FindTab(string key)
    {
        // The first registered tab can lag behind the tab that signalled a new
        // message. Prefer a live marked peer for the reader's 12-second mute gate.
        BrowserTab fallback = null;
        foreach (var pair in workspaces) {
            var tab = pair.Key;
            if (pair.Value != key || !IsLive(tab) || Workspace(tab.View.CoreWebView2.Source) != key) continue;
            if (inboxes[key].Marked.Contains(tab)) return tab;
            if (fallback == null) fallback = tab;
        }
        return fallback;
    }

    void StartReader(string key, Inbox inbox)
    {
        if (!ReaderActive || key == "" || inbox.Reader != null) return;
        inbox.Reader = new InboxReader(() => FindTab(key), DeliverStory);
    }

    internal void DeliverStory(BrowserTab tab, string url, InboxMessage message)
    {
        if ((!ReaderActive && !Program.TestMode) || !IsLive(tab) ||
            message.Key == null || Workspace(tab.View.CoreWebView2.Source) != Workspace(url)) return;
        if (message.Path == null) {
            if (message.CompactInbox != url || !InboxReader.ValidInbox(url)) return;
        } else if (!InboxReader.ValidStory(url, message.Path)) return;
        string key;
        var inbox = Track(tab, out key);
        if (inbox == null) return;
        CancelUnread(key);
        if (active.Values.Any(item => item.Story == message.Key)) return;
        // A different browser notification in the same workspace must not
        // suppress an entire burst of inbox stories.
        if (inbox.RecentWeb && active.Values.Any(item => item.Web != null && item.Workspace == key &&
            (DateTime.UtcNow - item.Created).TotalSeconds < 6 && Matches(item.Web, message))) return;
        inbox.LastStory = DateTime.UtcNow;
        Submit(new Item { Tab = tab, Story = message.Key, StoryPath = message.Path, Workspace = key }, message.Title, message.Body, false, false, false);
    }

    static bool Matches(CoreWebView2Notification web, InboxMessage message)
    {
        try { return web.Title == message.Title && web.Body == message.Body; }
        catch (InvalidOperationException) { return false; }
        catch (COMException) { return false; }
    }

    internal static Task SetWebPermission(CoreWebView2Profile profile, bool allow)
    {
        return profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Notifications,
            Program.TestMode ? "https://tests.asanize.invalid" : "https://app.asana.com",
            allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny);
    }

    internal async Task<string> StatusAsync(CoreWebView2Profile profile)
    {
        string permission = "取得できませんでした";
        try {
            var settings = await profile.GetNonDefaultPermissionSettingsAsync();
            var site = settings.FirstOrDefault(s => s.PermissionKind == CoreWebView2PermissionKind.Notifications &&
                Trusted(s.PermissionOrigin));
            permission = site == null ? "未設定" :
                site.PermissionState == CoreWebView2PermissionState.Allow ? "許可" :
                site.PermissionState == CoreWebView2PermissionState.Deny ? "ブロック" : "未設定";
        } catch (NotImplementedException) { }
          catch (COMException) { }
          catch (InvalidOperationException) { }
        return Status(permission);
    }

    internal string Status(string permission = null)
    {
        string setting = windows.Setting;
        return "Windows 通知　" + (AllowDelivery != null && !AllowDelivery() ? "アプリで停止中" : setting == "Enabled" ? "有効" : setting) +
            (permission == null ? "" : "\nサイトの通知権限　" + permission) +
            "\nプライバシーモード　" + (Privacy ? "オン" : "オフ") +
            "\n今回の起動中の集計" + (Program.TestMode ? "（試験ページ）" : "") +
            "\n通知対象のワークスペース　" + (String.IsNullOrEmpty(paths.NotificationWorkspaceId) ? "すべて" : paths.NotificationWorkspaceId) +
            "\nAPI経由で通知取得　" + (!storiesEnabled ? "無効" : ApiStatus) +
            "\n受信トレイの読み取り　" + (ReaderActive ? "有効　" + String.Join("、", inboxes.Values
                .Where(i => i.Reader != null).Select(i => i.Reader.Status)) : readerEnabled ? "休止中" : "無効") +
            "\nAPI・受信トレイ合計　Windows 送信 " + StorySubmitted + " 件" +
            "\nWeb 通知　受信 " + Received + " 件　Windows 送信 " + Submitted + " 件" +
            (QuietUpdates == 0 ? "" : "（うちバナーなしの更新 " + QuietUpdates + " 件）") +
            "\n新着マーク　" + (storiesEnabled ? "休止中（API経由で通知取得がオン）" : ReaderActive ? "休止中（受信トレイの読み取りがオン）" : UnreadActive ? "有効" : "無効") +
            "　検出 " + MarkChanges + " 回　Windows 送信 " + UnreadSubmitted + " 件" +
            "\n通知クリック　" + Clicks + " 件" +
            "\n送信失敗　" + Failures + " 件（直接試験を含む）" +
            (windows.FailureReason == null ? "" : "\n失敗の理由　" + windows.FailureReason) +
            (ReadError == null ? "" : "\n既読の更新　" + ReadError) +
            "\n\n送信数は Windows への表示要求です。応答不可などでバナーが出ない場合があります。" +
            "\nWeb 通知にはサイトの許可と Asana 側の「Asanize通知」の設定が必要です。WebView2 は Web Push 非対応です。" +
            "\n画面を閉じても常駐します。完全終了中やスリープ中は受信できません。";
    }

    internal bool TestWindowsNotification()
    {
        return Submit(new Item(), "Asanize 通知試験", "Windows への直接送信テストです。", false, false, false);
    }

    // Use the workspace route shared by Home, Inbox and task pages. Unknown
    // routes share a single fallback group and never supply a click destination.
    internal static string Workspace(string url)
    {
        Uri uri;
        if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return "";
        return System.Text.RegularExpressions.Regex.Match(uri.AbsolutePath, @"\A/1/([0-9]+)(?:/|\z)").Groups[1].Value;
    }

    bool IncludesWorkspace(string key)
    {
        return String.IsNullOrEmpty(paths.NotificationWorkspaceId) || paths.NotificationWorkspaceId == key;
    }

    Inbox Track(BrowserTab tab, out string key)
    {
        key = Workspace(tab.View.CoreWebView2.Source);
        string old;
        if (workspaces.TryGetValue(tab, out old) && old != key) Forget(tab);
        if (!IncludesWorkspace(key)) return null;
        workspaces[tab] = key;
        Inbox inbox;
        if (!inboxes.TryGetValue(key, out inbox)) inboxes.Add(key, inbox = new Inbox());
        StartReader(key, inbox);
        return inbox;
    }

    // A newly opened page can already contain unread items. Signal only a
    // clear -> marked transition across tabs displaying the same workspace.
    internal void ObserveTitle(BrowserTab tab, string title)
    {
        if (!IsLive(tab) || String.IsNullOrWhiteSpace(title)) return;
        string key;
        var inbox = Track(tab, out key);
        if (inbox == null) return;
        DateTime since;
        bool baseline = !loaded.TryGetValue(tab, out since);
        if (baseline) loaded[tab] = DateTime.UtcNow;
        if (!title.StartsWith("● ", StringComparison.Ordinal)) {
            Unmark(tab, key);
            return;
        }
        if (!inbox.Marked.Add(tab) || inbox.Marked.Count > 1 || baseline || (DateTime.UtcNow - since).TotalSeconds < 5) return;
        MarkChanges++;
        if (inbox.Reader != null && !inbox.RecentWeb && (DateTime.UtcNow - inbox.LastStory).TotalSeconds > 6)
            inbox.Reader.MarkArrived();
        if (UnreadActive && !inbox.RecentWeb) {
            inbox.Pending = DateTime.UtcNow.AddMilliseconds(2500);
            debounce.Start();
        }
    }

    void StopUnread()
    {
        debounce.Stop();
        foreach (string key in inboxes.Keys.ToArray()) CancelUnread(key);
    }

    void CancelUnread(string key)
    {
        inboxes[key].Pending = null;
        if (inboxes[key].Reader != null) inboxes[key].Reader.CancelRefresh();
        foreach (var item in active.Values.Where(i => i.Unread && i.Workspace == key).ToArray()) Finish(item.Id, false);
    }

    void Unmark(BrowserTab tab, string key)
    {
        var marked = inboxes[key].Marked;
        if (!marked.Remove(tab)) return;
        var alternate = marked.FirstOrDefault(IsLive);
        if (alternate == null) { CancelUnread(key); return; }
        foreach (var item in active.Values.Where(i => i.Unread && i.Tab == tab)) item.Tab = alternate;
    }

    internal void Forget(BrowserTab tab)
    {
        loaded.Remove(tab);
        string key;
        if (workspaces.TryGetValue(tab, out key)) {
            workspaces.Remove(tab);
            Unmark(tab, key);
            if (!workspaces.ContainsValue(key)) {
                if (inboxes[key].Reader != null) inboxes[key].Reader.Dispose();
                inboxes.Remove(key);
            }
        }
        foreach (var item in active.Values.Where(i => i.Tab == tab).ToArray()) {
            var alternate = item.Story == null ? null : FindTab(item.Workspace);
            if (alternate != null) item.Tab = alternate;
            else Finish(item.Id, false);
        }
    }

    internal void Receive(CoreWebView2NotificationReceivedEventArgs e, BrowserTab tab)
    {
        e.Handled = true;
        if (!Trusted(e.SenderOrigin) || !IsLive(tab)) return;
        string key;
        var inbox = Track(tab, out key);
        if (inbox == null) { Report(e.Notification.ReportClosed); return; }
        Received++;
        Program.Log("notification-received");
        inbox.LastWeb = DateTime.UtcNow;
        CancelUnread(key);
        var web = e.Notification;
        var item = new Item { Web = web, Tab = tab, Tag = web.Tag, Workspace = key };
        var replaced = String.IsNullOrEmpty(item.Tag) ? null : active.Values.FirstOrDefault(i => i.Tag == item.Tag && i.Workspace == key);
        bool quietUpdate = replaced != null && !web.ShouldRenotify;
        if (replaced != null) Finish(replaced.Id, true);
        item.CloseHandler = delegate { Finish(item.Id, false); };
        web.CloseRequested += item.CloseHandler;
        Submit(item, web.Title, web.Body, web.IsSilent || quietUpdate, web.RequiresInteraction, quietUpdate);
    }

    bool Submit(Item item, string title, string body, bool silent, bool requireInteraction, bool quietUpdate)
    {
        if (AllowDelivery != null && !AllowDelivery()) {
            if (item.Web != null) {
                item.Web.CloseRequested -= item.CloseHandler;
                Report(item.Web.ReportClosed);
            }
            return false;
        }
        if (Privacy) {
            title = "Asanize";
            body = "新しい通知があります。";
        }
        if (active.Count >= 64) Finish(active.Values.OrderBy(i => i.Created).First().Id, true);
        active.Add(item.Id, item);
        if (!windows.Show(item.Id, Clean(title, 256, "Asanize"), Clean(body, 2048, "新しい通知があります。"),
                          silent, requireInteraction, null, quietUpdate)) {
            Failed(item.Id);
            return false;
        }
        LastId = item.Id;
        if (item.Web != null) {
            Submitted++;
            if (quietUpdate) QuietUpdates++;
            // WinRT accepted the request. The OS may still suppress the banner.
            item.Shown = Report(item.Web.ReportShown);
            Program.Log("web-submitted");
        } else if (item.Story != null) {
            StorySubmitted++;
            Program.Log("story-submitted");
        } else if (item.Unread) {
            UnreadSubmitted++;
            Program.Log("unread-submitted");
        } else Program.Log("windows-submitted");
        return true;
    }

    static string Clean(string value, int limit, string fallback)
    {
        if (String.IsNullOrWhiteSpace(value)) return fallback;
        var result = new System.Text.StringBuilder();
        for (int i = 0; i < value.Length && result.Length < limit; ++i) {
            char c = value[i];
            if (Char.IsSurrogatePair(value, i)) { result.Append(c).Append(value[++i]); continue; }
            if (Char.IsSurrogate(c) || c >= '\ufffe' || (c < ' ' && c != '\n' && c != '\t' && c != '\r')) continue;
            result.Append(c);
        }
        return result.Length == 0 ? fallback : result.ToString();
    }

    static bool Report(Action action)
    {
        try { action(); return true; }
        catch (InvalidOperationException) { }
        catch (COMException) { }
        Program.Log("notification-report-unavailable");
        return false;
    }

    internal async void Clicked(string id)
    {
        Item item;
        if (!active.TryGetValue(id, out item)) return;
        Clicks++;
        Program.Log("notification-clicked");
        bool apiNotice = item.Tab == null && item.Story != null;
        if (apiNotice && openNotice != null) openNotice(item.ApiUrl);
        else if (item.Tab == null) reveal(null);
        else if (IsLive(item.Tab) && Workspace(item.Tab.View.CoreWebView2.Source) == item.Workspace) {
            reveal(item.Tab);
            if (item.Unread || item.Story != null) item.Tab.Owner.OpenInbox(item.Tab, item.StoryPath);
            if (item.Shown) Report(item.Web.ReportClicked);
        }
        // WebView2 considers the click terminal. Reporting dismissal again is invalid.
        Finish(id, false);
        // Web notifications, badge alerts and test toasts have no Inbox GID.
        // Never guess which entry matches them by URL or message text.
        if (apiNotice && MarkReadOnClick && storiesEnabled && api != null)
            await api.MarkReadAsync(item.Workspace, item.Story);
    }

    void Failed(string id)
    {
        if (!active.ContainsKey(id)) return;
        Failures++;
        Program.Log("notification-failed");
        Finish(id, true);
    }

    void Finish(string id, bool reportClose)
    {
        Item item;
        if (!active.TryGetValue(id, out item)) return;
        active.Remove(id);
        windows.Remove(id);
        if (item.Web == null) return;
        Report(delegate { item.Web.CloseRequested -= item.CloseHandler; });
        if (reportClose && item.Shown && !item.Tab.Closed) Report(item.Web.ReportClosed);
    }

    public void Dispose()
    {
        if (api != null) {
            api.ConnectionChanged -= ReportApiConnection;
            api.UnreadCountChanged -= ReportUnreadCount;
            api.Dispose();
        }
        expiry.Dispose();
        debounce.Dispose();
        foreach (var inbox in inboxes.Values) if (inbox.Reader != null) inbox.Reader.Dispose();
        foreach (var id in active.Keys.ToArray()) Finish(id, false);
        windows.Dispose();
    }
}
