// No requests leave this handler. DPAPI and the current-user grant store are real.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class AsanaApiTests
{
    const string Id = "100001";
    const string Secret = "fixture+secret&test";
    const string Code = "fixture+code/value";
    const string Me = "{\"data\":{\"gid\":\"123\",\"name\":\"テスト\",\"email\":\"demo@example.invalid\",\"workspaces\":[{\"gid\":\"789\"}]}}";
    const string Tokens = "{\"access_token\":\"access-one\",\"refresh_token\":\"refresh-one\",\"expires_in\":3600}";
    static readonly CancellationToken None = CancellationToken.None;

    static void Check(bool ok, string test)
    {
        if (!ok) throw new Exception("API test failed: " + test);
    }

    sealed class Stub : HttpMessageHandler
    {
        readonly Queue<Func<HttpRequestMessage, string, HttpResponseMessage>> steps =
            new Queue<Func<HttpRequestMessage, string, HttpResponseMessage>>();
        internal void Complete() { Check(steps.Count == 0, "expected request not sent"); }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync();
            Check(steps.Count != 0, "unexpected HTTP request");
            return steps.Dequeue()(request, body);
        }

        internal void Exchange(string refresh, string verifier, string json, int status = 200)
        {
            steps.Enqueue((r, body) => {
                Check(r.Method == HttpMethod.Post && r.RequestUri.AbsoluteUri == "https://app.asana.com/-/oauth_token" &&
                    r.Headers.Authorization == null && r.Content.Headers.ContentType.MediaType == "application/x-www-form-urlencoded",
                    "token request method, destination and encoding");
                var values = body.Split('&').Select(field => field.Split('='))
                    .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
                Check(values["client_id"] == Id && values["client_secret"] == Secret, "OAuth client config");
                if (refresh == null) {
                    Check(values["grant_type"] == "authorization_code" && values["code"] == Code &&
                        values["redirect_uri"] == OAuthRequest.Redirect && values["code_verifier"] == verifier &&
                        !String.IsNullOrEmpty(verifier) && !values.ContainsKey("refresh_token"), "code exchange with PKCE");
                } else {
                    Check(values["grant_type"] == "refresh_token" && values["refresh_token"] == refresh &&
                        !values.ContainsKey("code") && !values.ContainsKey("code_verifier"), "refresh exchange");
                }
                return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(json) };
            });
        }

        internal void Profile(string access, int status = 200, string body = Me, int retry = 0)
        {
            steps.Enqueue((r, content) => {
                Check(r.Method == HttpMethod.Get && r.RequestUri.GetLeftPart(UriPartial.Path) ==
                    "https://app.asana.com/api/1.0/users/me" && content == null &&
                    r.Headers.Authorization.Scheme == "Bearer" && r.Headers.Authorization.Parameter == access &&
                    !r.RequestUri.Query.Contains(access), "account request");
                var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
                if (retry != 0) response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(retry));
                return response;
            });
        }

        internal int Polls;
        internal int Writes;
        internal void MarkRead(int status = 200, string response = "{\"data\":{\"failed_gids\":[]}}")
        {
            steps.Enqueue((r, body) => {
                Check(r.Method == HttpMethod.Post && r.RequestUri.AbsoluteUri ==
                    "https://app.asana.com/api/1.0/users/me/notifications/markRead?opt_fields=failed_gids" &&
                    r.Headers.Authorization.Scheme == "Bearer" && r.Headers.Authorization.Parameter == "access-one" &&
                    r.Content.Headers.ContentType.MediaType == "application/json", "markRead destination, token and type");
                Check(body == "{\"data\":{\"workspace\":\"789\",\"notification_gids\":[\"42\"]}}",
                    "markRead must send only the workspace and clicked notification");
                Writes++;
                return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(response) };
            });
        }

        internal void NotificationPage(string rows, int status = 200, string next = null, string offset = null)
        {
            steps.Enqueue((r, content) => {
                Check(r.Method == HttpMethod.Get && r.RequestUri.AbsoluteUri.StartsWith(
                    "https://app.asana.com/api/1.0/users/me/notifications?workspace=789&") &&
                    r.Headers.Authorization.Parameter == "access-one", "poll destination and token");
                Check(offset == null ? !r.RequestUri.Query.Contains("&offset=") :
                    r.RequestUri.Query.EndsWith("&offset=" + offset) && !r.RequestUri.Query.Contains("story."),
                    "request only lightweight fields for badge history");
                Polls++;
                return new HttpResponseMessage((HttpStatusCode)status) {
                    Content = new StringContent("{\"data\":[" + rows + "],\"next_page\":" +
                        (next == null ? "null" : "{\"offset\":\"" + next + "\"}") + "}")
                };
            });
        }
    }

    static async Task<ApiFailure> Failure(Task task, int code)
    {
        try { await task; }
        catch (ApiFailure e) {
            Check(e.Code == code, "HTTP failure status " + code);
            Check(!new[] { Secret, Code, "access-one", "refresh-one", "private-data" }.Any(e.ToString().Contains),
                "sensitive error details");
            return e;
        }
        throw new Exception("API failure expected: " + code);
    }

    static Task<string> NoPrompt(OAuthRequest request, CancellationToken token)
    {
        throw new Exception("Unexpected OAuth prompt");
    }

    static async Task WaitUntil(Func<bool> ready)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!ready() && clock.ElapsedMilliseconds < 3000) await Task.Delay(20);
    }

    static async Task Reconnection(OAuthStore store, OAuthStore.Grant saved, AppSession session)
    {
        var window = session.Windows.Single();
        var page = TransferTests.Tabs(window).First().View.Parent;
        var original = page.Bounds;
        var banner = window.Controls.OfType<Panel>().Single(p => p.AccessibleName == "Asana APIの接続状況");
        var retry = banner.Controls.OfType<Button>().Single();
        Check(!banner.Visible, "banner hidden before revocation");
        var stub = new Stub();
        var decision = new TaskCompletionSource<string>();
        int prompts = 0;
        var updates = new List<string>();
        using (var notify = new ApiNotifications(store, new AsanaApi(store, (flow, cancel) => {
            if (++prompts == 1) return decision.Task;
            stub.Exchange(null, flow.Verifier, Tokens);
            return Task.FromResult(Code);
        }, stub), notice => { })) {
            session.Notifications.AttachApi(notify);
            notify.ConnectionChanged += delegate {
                updates.Add(notify.Reconnecting ? "connecting" : notify.NeedsReconnect ? "retry" : "clear");
            };
            notify.Start(true, false);
            stub.Profile("access-one");
            stub.NotificationPage("", 401);
            stub.Exchange("refresh-one", null, "private-data", 400);
            var pending = notify.Poll();
            await WaitUntil(() => prompts == 1);
            Check(!pending.IsCompleted && notify.NeedsReconnect && notify.Reconnecting &&
                store.Load(Id) == null && !store.Disconnected, "revocation pauses polling and starts reauthorization");
            Check(banner.Visible && !retry.Enabled && banner.Bottom == page.Top && banner.Top == original.Top,
                "reconnect banner reserves space above page while OAuth is pending");
            session.Notifications.RetryApi();
            await notify.Poll();
            decision.SetResult(null);
            await pending;
            await notify.Poll();
            Check(prompts == 1 && notify.NeedsReconnect && !notify.Reconnecting &&
                notify.State == "error" && notify.Status.Contains("キャンセル"), "shared prompt, cancellation leaves manual action");
            Check(banner.Visible && retry.Enabled && retry.Text == "再接続", "retry is available after cancellation");
            retry.PerformClick();
            await WaitUntil(() => prompts == 2 && !notify.Reconnecting);
            Check(prompts == 2 && !banner.Visible, "retry did not reconnect");
            Check(original == page.Bounds, "retry restores original page layout " + original + " vs " + page.Bounds);
            notify.SetEnabled(true);
            stub.Profile("access-one");
            stub.NotificationPage("");
            await notify.Poll();
            Check(prompts == 2 && !notify.NeedsReconnect && !notify.Reconnecting &&
                notify.State == "online" && notify.Status.Contains("オンライン") && store.Load(Id) != null &&
                updates.SequenceEqual(new[] { "connecting", "retry", "connecting", "clear" }),
                "manual retry clears banner and restarts polling");

            stub.NotificationPage("", 401);
            stub.Exchange("refresh-one", null, Tokens);
            stub.NotificationPage("", 401);
            await notify.Poll();
            Check(prompts == 3 && !notify.NeedsReconnect, "second 401 after refresh requires a fresh OAuth grant");
            stub.Profile("access-one");
            stub.NotificationPage("", 401);
            stub.Exchange("refresh-one", null, "private-data", 401);
            await notify.Poll();
            await notify.Poll();
            Check(prompts == 3 && notify.NeedsReconnect && !notify.Reconnecting,
                "a rejected fresh grant must not loop");
            notify.Disconnect();
            Check(!notify.NeedsReconnect && !notify.Reconnecting && store.Disconnected, "local opt-out clears banner");
            Check(!banner.Visible, "hidden after local disconnect");
            session.Notifications.AttachApi(null);
            Program.Log("verify-api-banner");
            stub.Complete();
        }

        using (var notify = new ApiNotifications(store, new AsanaApi(store, NoPrompt, new Stub()), n => { })) {
            notify.Start(true, false);
            await notify.Poll();
            Check(!notify.NeedsReconnect && notify.State == "off" && notify.Status.Contains("解除済み"), "local opt-out prevents prompt");
        }

        saved.Expires = DateTime.UtcNow.AddHours(1).Ticks;
        store.Save(saved);
        var account = new Stub();
        using (var notify = new ApiNotifications(store, new AsanaApi(store, (flow, cancel) => {
            prompts++;
            account.Exchange(null, flow.Verifier, Tokens);
            account.Profile("access-one");
            return Task.FromResult(Code);
        }, account), n => { })) {
            notify.Start(false, false);
            account.Profile("access-one", 401);
            account.Exchange("refresh-one", null, "", 401);
            Check((await notify.TestAccountAsync()).Contains("demo@example.invalid") &&
                prompts == 4 && !notify.NeedsReconnect && notify.Status.Contains("オフ"),
                "account test retries after reauthorization with polling disabled");
            foreach (int status in new[] { 403, 503, 429 }) {
                account.Profile("access-one", status);
                await notify.TestAccountAsync();
                Check(prompts == 4 && !notify.NeedsReconnect && store.Load(Id) != null,
                    "non-authentication error must not open OAuth");
            }
            account.Complete();
        }

        saved.Expires = 0;
        store.Save(saved);
        var startup = new Stub();
        startup.Exchange("refresh-one", null, "", 400);
        using (var notify = new ApiNotifications(store, new AsanaApi(store, (flow, cancel) => {
            prompts++;
            return Task.FromResult("");
        }, startup), n => { })) {
            notify.Start(true, false);
            await WaitUntil(() => notify.NeedsReconnect && !notify.Reconnecting);
            await notify.Poll();
            Check(prompts == 5 && notify.NeedsReconnect && !notify.Reconnecting && store.Load(Id) == null,
                "startup refresh rejection followed by cancellation");
            startup.Complete();
        }
    }

    static async Task VerifyReadOnClick(NotificationBridge bridge, ApiNotifications notify, Stub stub)
    {
        Check(Program.TestMode && bridge.MarkReadOnClick, "isolated notification defaults");
        bridge.AttachApi(notify);
        int before = stub.Writes;
        var notice = new ApiNotice { Id = "42", Workspace = "789", Title = "Asanize test", Body = "API click test" };
        bridge.MarkReadOnClick = false;
        bridge.DeliverApi(notice);
        bridge.Clicked(bridge.LastId);
        Check(stub.Writes == before && bridge.ActiveCount == 0 && notify.ReadError == null, "write when disabled");
        bridge.MarkReadOnClick = true;
        bridge.DeliverApi(notice);
        Check(stub.Writes == before && bridge.ActiveCount == 1, "delivery must not mark notifications as read");
        stub.MarkRead();
        var target = bridge.LastId;
        bridge.Clicked(target);
        bridge.Clicked(target);
        await WaitUntil(() => stub.Writes == before + 1);
        Check(stub.Writes == before + 1 && bridge.ActiveCount == 0 && notify.ReadError == null, "one write per toast");
        Program.Log("verify-api-notification-click-mark-read");
    }

    static async Task VerifyBadge(OAuthStore store, AppSession session)
    {
        var stub = new Stub();
        var counts = new List<int?>();
        var delivered = new List<ApiNotice>();
        const string head = "{\"gid\":\"42\",\"is_read\":false,\"created_at\":\"2026-01-01T00:00:03Z\"}";
        const string old = "{\"gid\":\"41\",\"is_read\":false,\"created_at\":\"2026-01-01T00:00:02Z\"}";
        var tray = (NotifyIcon)typeof(AppSession).GetField("tray",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(session);
        var menu = tray.ContextMenuStrip;
        using (var notify = new ApiNotifications(store, new AsanaApi(store, NoPrompt, stub), delivered.Add)) {
            session.Notifications.AttachApi(notify);
            notify.PollSeconds = 60;
            notify.UnreadCountChanged += counts.Add;
            notify.Start(true, false);
            stub.Profile("access-one");
            stub.NotificationPage(head, next: "page2");
            stub.NotificationPage(old, next: "page3", offset: "page2");
            await notify.Poll();
            Check(stub.Polls == 2 && counts.Count == 0 && tray.Icon == session.Icon, "at most one extra page per tick");
            stub.NotificationPage(head, next: "page2");
            stub.NotificationPage("", offset: "page3");
            await notify.Poll();
            Check(counts.Single() == 2 && delivered.Count == 0, "pre-existing unread count without replay");
            var two = tray.Icon;
            Check(two != session.Icon && tray.Visible && tray.Text == "Asanize.exe",
                "unread badge on existing tray icon before the first toast");
            stub.MarkRead(403);
            await notify.MarkReadAsync("789", "42");
            Check(notify.UnreadCount == 2 && tray.Icon == two, "failed read must not change the count");
            stub.MarkRead();
            await notify.MarkReadAsync("789", "42");
            Check(notify.UnreadCount == 1 && tray.Icon != two && tray.Icon != session.Icon,
                "confirm a read without waiting for the next poll");
            stub.NotificationPage("", 503);
            await notify.Poll();
            Check(notify.UnreadCount == 1, "retain confirmed count after transient failure");
            notify.SetEnabled(false);
            Check(notify.UnreadCount == null && tray.Icon == session.Icon, "turning off API clears count");
            notify.SetEnabled(true);
            stub.Profile("access-one");
            stub.NotificationPage(old);
            await notify.Poll();
            Check(notify.UnreadCount == 1, "fresh baseline on enable");
            stub.NotificationPage("");
            await notify.Poll();
            Check(notify.UnreadCount == 0 && tray.Icon == session.Icon && tray.Visible &&
                tray.ContextMenuStrip == menu, "zero removes only the badge");
            stub.Complete();
        }
        session.Notifications.AttachApi(null);
        Check(counts.SequenceEqual(new int?[] { 2, 1, null, 1, 0, null }), "only publish changes and clear on dispose");
    }

    internal static async Task Run(AppSession session)
    {
        Check(typeof(OAuthStore).Assembly.GetManifestResourceStream("oauth-client.json") == null,
            "test executable must never embed release OAuth credentials");
        string dir = Path.Combine(Path.GetTempPath(), "Asana-API-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            var store = new OAuthStore(dir);
            using (var missing = new AsanaApi(store, NoPrompt, new Stub()))
                await Failure(missing.Connect(true, None), 0);
            string client = "{\"clientId\":\"" + Id + "\",\"clientSecret\":\"" + Secret + "\"}";
            File.WriteAllBytes(Path.Combine(dir, "client.bin"), ProtectedData.Protect(
                Encoding.UTF8.GetBytes(client), null, DataProtectionScope.CurrentUser));

            using (var cancel = new CancellationTokenSource())
            using (var api = new AsanaApi(store, (request, token) => {
                cancel.Cancel();
                return Task.FromResult(Code);
            }, new Stub())) {
                try {
                    await api.Connect(true, cancel.Token);
                    throw new Exception("Cancellation ignored after OAuth prompt");
                } catch (OperationCanceledException) { }
                Check(store.Load(Id) == null, "cancelled authorization saved a grant");
            }
            using (var denied = new AsanaApi(store, (q, t) => Task.FromResult(""), new Stub()))
                await Failure(denied.Connect(true, None), 0);

            var first = new Stub();
            int prompts = 0;
            var decision = new TaskCompletionSource<string>();
            using (var api = new AsanaApi(store, (request, token) => {
                prompts++;
                first.Exchange(null, request.Verifier, Tokens);
                return decision.Task;
            }, first)) {
                await Failure(api.Connect(false, None), 401);
                var connect = api.Connect(true, None);
                var concurrent = api.Connect(true, None);
                decision.SetResult(Code);
                await Task.WhenAll(connect, concurrent);
                Check(prompts == 1, "simultaneous requests must share a single authorization");
                first.Complete();
            }
            string file = Path.Combine(dir, "grant.bin");
            string raw = Encoding.UTF8.GetString(File.ReadAllBytes(file));
            Check(!raw.Contains("access-one") && !raw.Contains("refresh-one"), "stored plaintext");
            var saved = store.Load(Id);
            Check(saved.Access == "access-one" && saved.Refresh == "refresh-one" &&
                saved.Expires > DateTime.UtcNow.Ticks && store.Load("222") == null, "stored grant and client binding");
            var reuse = new Stub();
            using (var api = new AsanaApi(store, NoPrompt, reuse)) {
                reuse.Profile("access-one");
                var me = await api.Me(None);
                Check(me.gid == "123" && me.name == "テスト" && me.email == "demo@example.invalid" &&
                    me.workspaces.Single().gid == "789", "users/me deserialization");
                reuse.Profile("access-one", 403, "private-data " + Secret + Code);
                await Failure(api.Me(None), 403);
                reuse.Profile("access-one", 200, "{\"data\":null}");
                await Failure(api.Me(None), 0);
                await Failure(api.MarkRead("789", "", None), 0);
                reuse.MarkRead(401);
                reuse.Exchange("refresh-one", null, Tokens);
                reuse.MarkRead();
                await api.MarkRead("789", "42", None);
                reuse.MarkRead(200, "{\"data\":{\"failed_gids\":[\"42\"]}}");
                await Failure(api.MarkRead("789", "42", None), 0);
                reuse.MarkRead(200, "{\"data\":{}}");
                await Failure(api.MarkRead("789", "42", None), 0);
                reuse.Profile("access-one", 429, "private-data", 120);
                var limited = await Failure(api.Me(None), 429);
                Check(limited.Delay == 120 && api.RetryAfter > DateTime.UtcNow, "Retry-After");
                await Failure(api.Me(None), 429); // No additional HTTP request during cooldown.
                await Failure(api.MarkRead("789", "42", None), 429);
                reuse.Complete();
            }

            saved.Expires = DateTime.UtcNow.AddSeconds(5).Ticks;
            store.Save(saved);
            var renew = new Stub();
            using (var api = new AsanaApi(store, NoPrompt, renew)) {
                renew.Exchange("refresh-one", null, "{\"access_token\":\"access-two\",\"expires_in\":3600}");
                await api.Connect(false, None);
                Check(store.Load(Id).Refresh == "refresh-one", "missing rotation must retain old refresh token");
                renew.Profile("access-two", 401);
                renew.Exchange("refresh-one", null, "{\"access_token\":\"access-three\",\"refresh_token\":\"refresh-three\",\"expires_in\":3600}");
                renew.Profile("access-three");
                await api.Me(None);
                Check(store.Load(Id).Refresh == "refresh-three", "401 must refresh, retry and persist rotation");
                renew.Profile("access-three", 401);
                renew.Exchange("refresh-three", null, Tokens);
                renew.Profile("access-one", 401);
                await Failure(api.Me(None), 401); // Do not retry indefinitely.
                renew.Complete();
            }
            saved.Expires = 0;
            store.Save(saved);
            var invalid = new Stub();
            using (var api = new AsanaApi(store, NoPrompt, invalid)) {
                invalid.Exchange("refresh-one", null, "private-data refresh-one", 400);
                await Failure(api.Connect(false, None), 401);
                invalid.Complete();
            }
            store.Disconnect();
            Check(store.Disconnected && !File.Exists(file) && store.Load(Id) == null, "disconnect");
            using (var api = new AsanaApi(store, NoPrompt, new Stub()))
                await Failure(api.Connect(false, None), 401);
            store.Save(saved);
            Check(!store.Disconnected && store.Load(Id) != null, "reconnect clears opt-out");
            saved.Expires = DateTime.UtcNow.AddHours(1).Ticks;
            store.Save(saved);
            await Reconnection(store, saved, session);
            saved.Expires = DateTime.UtcNow.AddHours(1).Ticks;
            store.Save(saved);
            await VerifyBadge(store, session);
            var tick = new Stub();
            var received = new List<ApiNotice>();
            using (var notify = new ApiNotifications(store, new AsanaApi(store, NoPrompt, tick), received.Add)) {
                notify.Start(false, false);
                await notify.Poll();
                Check(tick.Polls == 0 && notify.State == "off" && notify.Status.Contains("オフ"), "poll disabled");
                tick.Profile("access-one");
                Check((await notify.TestAccountAsync()).Contains("demo@example.invalid"), "account test while disabled");
                tick.Profile("access-one");
                const string row = "{\"gid\":\"42\",\"is_read\":false,\"created_at\":\"2026-01-01T00:00:00Z\"}";
                tick.NotificationPage("");
                tick.NotificationPage(row);
                tick.NotificationPage(row);
                notify.SetEnabled(true);
                Check(notify.State == "pending", "do not report online before a successful poll");
                Check(notify.PollSeconds == 1, "default API interval");
                notify.PollSeconds = 1;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (tick.Polls < 3 && clock.ElapsedMilliseconds < 6000) await Task.Delay(50);
                Check(tick.Polls == 3 && clock.ElapsedMilliseconds >= 2700 && received.Single().Id == "42" &&
                    notify.State == "online" && notify.Status.Contains("オンライン") && notify.Status.Contains("最終確認"),
                    "one-second poll, first run, deduplication and status");
                tick.MarkRead(403, "private-data");
                await notify.MarkReadAsync("789", "42");
                tick.NotificationPage(row);
                await notify.Poll();
                Check(notify.State == "online" && notify.ReadError.Contains("notifications:write") &&
                    !notify.ReadError.Contains("private-data"), "write error must survive polling without leaking response");
                tick.MarkRead();
                await notify.MarkReadAsync("789", "42");
                Check(notify.ReadError == null, "successful write clears previous error");
                bool toasts = Environment.GetEnvironmentVariable("ASANIZE_VERIFY_NOTIFICATIONS") == "1";
                if (toasts) await VerifyReadOnClick(session.Notifications, notify, tick);
                tick.NotificationPage("", 503);
                await notify.Poll();
                Check(notify.State == "error" && notify.Status.Contains("503"), "poll failure must not look online");
                notify.SetEnabled(false);
                await notify.Poll();
                await notify.MarkReadAsync("789", "42");
                Check(notify.ReadError == null, "writes disabled when polling is off");
                tick.Complete();
                notify.Disconnect();
                if (toasts) session.Notifications.AttachApi(null);
                Check(store.Disconnected && !File.Exists(file), "disconnect controller");
            }
        } finally {
            Directory.Delete(dir, true);
        }
    }
}
