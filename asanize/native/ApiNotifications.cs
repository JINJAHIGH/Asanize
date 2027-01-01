using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

// Owned by the application, not by any one tab. All continuations return to
// the UI thread. No overlapping polls or network retries inside a timer tick.
internal sealed class ApiNotifications : IDisposable
{
    readonly OAuthStore store;
    readonly AsanaApi api;
    readonly Action<ApiNotice> deliver;
    internal string WorkspaceId { get; set; }
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = Options.DefaultPollSeconds * 1000 };
    internal int PollSeconds
    {
        get { return timer.Interval / 1000; }
        set { timer.Interval = value * 1000; }
    }
    readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    CancellationTokenSource polling;
    ApiFeed feed;
    bool busy, enabled, connected, disposed, awaitingValidation;
    internal bool RateLimited { get { return api.RetryAfter > DateTime.UtcNow; } }
    Task<bool> connecting;
    int failures;
    DateTime resume;
    internal string Status { get; private set; }
    internal string State { get; private set; }
    internal string ReadError { get; private set; }
    internal bool NeedsReconnect { get; private set; }
    internal bool Reconnecting { get; private set; }
    internal event Action ConnectionChanged;
    internal int? UnreadCount { get; private set; }
    internal event Action<int?> UnreadCountChanged;

    internal ApiNotifications(OAuthStore vault, AsanaApi service, Action<ApiNotice> send)
    {
        store = vault;
        api = service;
        deliver = send;
        SetStatus("off", "未接続");
        timer.Tick += async delegate { await Poll(); };
    }

    void SetStatus(string state, string message)
    {
        State = state;
        Status = message;
    }

    void SetUnreadCount(int? count)
    {
        if (UnreadCount == count) return;
        UnreadCount = count;
        var changed = UnreadCountChanged;
        if (changed != null) changed(count);
    }

    internal static ApiNotifications Create(CoreWebView2Environment env, Action<ApiNotice> send, Func<BrowserForm> owner)
    {
        // The Add-Type executable has no targetFramework app.config.
        System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.SystemDefault;
        var store = new OAuthStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Asanize", "OAuth"));
        var api = new AsanaApi(store, (flow, token) => OAuthWindow.Prompt(owner(), env, flow, token),
            new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        return new ApiNotifications(store, api, send);
    }

    internal async void Start(bool poll, bool userAction)
    {
        if (disposed) return;
        if (store.Disconnected && !userAction) { SetStatus("off", "接続解除済み"); return; }
        SetEnabled(poll);
        await EnsureConnected();
    }

    internal void SetEnabled(bool value)
    {
        if (disposed || enabled == value) return;
        enabled = value;
        ResetPolling();
        if (!connected) return;
        Ready();
    }

    void Ready()
    {
        if (enabled) {
            SetStatus("pending", "受信準備中");
            timer.Start();
        } else SetStatus("off", "接続済み・通知取得はオフ");
    }

    void ResetPolling()
    {
        feed = null;
        SetUnreadCount(null);
        ReadError = null;
        failures = 0;
        resume = DateTime.MinValue;
        if (polling != null) { polling.Cancel(); polling.Dispose(); polling = null; }
        timer.Stop();
        if (enabled) polling = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
    }

    void ShowReconnect(bool needed, bool inProgress)
    {
        if (NeedsReconnect == needed && Reconnecting == inProgress) return;
        NeedsReconnect = needed;
        Reconnecting = inProgress;
        var changed = ConnectionChanged;
        if (changed != null) changed();
    }

    Task<bool> EnsureConnected()
    {
        if (connecting == null || connecting.IsCompleted) connecting = Connect();
        return connecting;
    }

    async Task<bool> Connect()
    {
        if (disposed) return false;
        bool prompting = false;
        try {
            if (!connected) SetStatus("pending", "認証中・必要な場合はポップアップでログインし、アクセスを許可してください");
            try {
                await api.Connect(false, lifetime.Token);
            } catch (ApiFailure failure) {
                if (failure.Code != 401 || disposed) throw;
                prompting = true;
            }
            if (prompting) {
                connected = false;
                ResetPolling();
                if (api.GrantRejected || NeedsReconnect) {
                    SetStatus("pending", "Asana APIに再接続中です。ポップアップでアクセスを許可してください");
                    ShowReconnect(true, true);
                }
                await api.Connect(true, lifetime.Token);
                awaitingValidation = true;
            }
            if (disposed) return false;
            if (!connected) Ready();
            connected = true;
            ShowReconnect(false, false);
            return true;
        } catch (Exception error) {
            if (!disposed) {
                SetStatus("error", Explain(error));
                if (prompting) ShowReconnect(true, false);
            }
            return false;
        }
    }

    async Task<bool> RecoverGrant(bool allowPrompt)
    {
        if (disposed || !api.GrantRejected) return false;
        if (!connected) return connecting != null && !connecting.IsCompleted && await connecting;
        // Never reopen the popup in a loop when even a new grant is rejected.
        if (!allowPrompt || awaitingValidation) {
            connected = false;
            ResetPolling();
            SetStatus("error", "認証を確認できません。Asana APIに再接続してください");
            ShowReconnect(true, false);
            return false;
        }
        return await EnsureConnected();
    }

    static string Explain(Exception error)
    {
        if (error is ApiFailure) return error.Message;
        if (error is OperationCanceledException) return "時間切れまたはキャンセル。再試行してください";
        if (error is HttpRequestException) return "Asanaに接続できません。ネットワークを確認してください";
        if (error is System.Runtime.InteropServices.COMException) return "認証画面を準備できません。接続を再試行してください";
        return "Asana APIと通信できません";
    }

    internal async Task<string> TestAccountAsync()
    {
        if (!await EnsureConnected()) return Status;
        for (int attempt = 0; ; attempt++) {
            try {
                var me = await api.Me(lifetime.Token);
                if (disposed) return "接続解除済み";
                if (!enabled) awaitingValidation = false;
                return "APIテスト成功　" + me.name + "\n" + me.email + "\nユーザーID　" + me.gid;
            } catch (Exception error) {
                var failure = error as ApiFailure;
                if (failure == null || failure.Code != 401) return Explain(error);
            }
            if (!await RecoverGrant(attempt == 0)) return Status;
        }
    }

    // A click targets one notification from this polling session. Do not queue
    // writes for a later sign-in or let a successful poll erase a write error.
    internal async Task MarkReadAsync(string workspace, string notification)
    {
        if (disposed || !connected || !enabled) return;
        var cancel = polling.Token;
        try {
            await api.MarkRead(workspace, notification, cancel);
            if (cancel.IsCancellationRequested) return;
            ReadError = null;
            if (feed != null) {
                feed.MarkRead(workspace, notification);
                SetUnreadCount(feed.UnreadCount);
            }
        } catch (Exception error) {
            if (cancel.IsCancellationRequested) return;
            var failure = error as ApiFailure;
            ReadError = "既読にできませんでした。" + (failure != null && failure.Code == 403
                ? "通知の更新権限（notifications:write）を確認し、「接続を解除」してから「API経由で通知取得」をオンに戻してください（403）。"
                : Explain(error));
        }
    }

    internal async Task Poll()
    {
        if (busy || disposed || !connected || !enabled || DateTime.UtcNow < resume) return;
        busy = true;
        bool rejected = false, counting = false;
        var cancel = polling.Token;
        try {
            if (feed == null) {
                var me = await api.Me(cancel);
                cancel.ThrowIfCancellationRequested();
                feed = new ApiFeed((me.workspaces ?? new AsanaApi.Space[0]).Where(s => s != null).Select(s => s.gid), WorkspaceId, me.gid);
            }
            string path = feed.NextPath();
            if (path == null) {
                feed = null;
                throw new ApiFailure(String.IsNullOrEmpty(WorkspaceId) ? "ワークスペースを取得できません" :
                    "指定された通知対象のワークスペースが見つかりません。アカウントと設定を確認してください", 0, 60);
            }
            string page = await api.Get(path, cancel);
            cancel.ThrowIfCancellationRequested();
            var notices = feed.Accept(page);
            awaitingValidation = false;
            failures = 0;
            SetStatus("online", "オンライン　最終確認 " + DateTime.Now.ToString("HH:mm:ss"));
            SetUnreadCount(feed.UnreadCount);
            foreach (var notice in notices) {
                if (cancel.IsCancellationRequested) return;
                try { deliver(notice); }
                catch (Exception) { SetStatus("error", "Windowsに通知を送れませんでした"); }
            }
            // Give new notifications priority. At most one additional page of
            // IDs and read states per tick, on the same cancellation and quota.
            if (cancel.IsCancellationRequested) return;
            string history = feed.NextUnreadPath();
            if (history != null) {
                counting = true;
                string older = await api.Get(history, cancel);
                cancel.ThrowIfCancellationRequested();
                feed.AcceptUnread(older);
                SetUnreadCount(feed.UnreadCount);
            }
        } catch (Exception error) {
            if (cancel.IsCancellationRequested) return;
            var failure = error as ApiFailure;
            rejected = failure != null && failure.Code == 401;
            if (!rejected) {
                if (failure == null || failure.Code != 429) {
                    if (counting) {
                        // A stale history cursor must not skip the next workspace's new notices.
                        feed.SkipUnread();
                        SetStatus("error", "未読件数の確認に失敗しました。" + Explain(error));
                        return;
                    }
                    if (feed != null) feed.Skip();
                }
                int wait = failure != null && failure.Delay > 0 ? failure.Delay : 1 << Math.Min(++failures, 6);
                resume = DateTime.UtcNow.AddSeconds(wait);
                SetStatus("error", Explain(error) + "　再試行 " + resume.ToLocalTime().ToString("HH:mm:ss"));
            }
        } finally { busy = false; }
        if (rejected) await RecoverGrant(true);
    }

    internal void Disconnect()
    {
        Dispose();
        try { store.Disconnect(); SetStatus("off", "接続解除済み"); }
        catch (Exception) { SetStatus("error", "停止中・このPCの接続情報を削除できませんでした"); }
        ShowReconnect(false, false);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        SetUnreadCount(null);
        ReadError = null;
        timer.Dispose();
        lifetime.Cancel();
        if (polling != null) polling.Dispose();
        lifetime.Dispose();
        api.Dispose();
    }
}
