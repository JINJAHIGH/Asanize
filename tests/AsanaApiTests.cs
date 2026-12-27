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
        internal void NotificationPage(string rows)
        {
            steps.Enqueue((r, content) => {
                Check(r.Method == HttpMethod.Get && r.RequestUri.AbsoluteUri.StartsWith(
                    "https://app.asana.com/api/1.0/users/me/notifications?workspace=789&") &&
                    r.Headers.Authorization.Parameter == "access-one", "poll destination and token");
                Polls++;
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new StringContent("{\"data\":[" + rows + "]}")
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

    internal static async Task Run()
    {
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
                reuse.Profile("access-one", 429, "private-data", 120);
                var limited = await Failure(api.Me(None), 429);
                Check(limited.Delay == 120 && api.RetryAfter > DateTime.UtcNow, "Retry-After");
                await Failure(api.Me(None), 429); // No additional HTTP request during cooldown.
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
            var tick = new Stub();
            var received = new List<ApiNotice>();
            using (var notify = new ApiNotifications(store, new AsanaApi(store, NoPrompt, tick), received.Add)) {
                notify.Start(false, false);
                await notify.Poll();
                Check(tick.Polls == 0 && notify.Status.Contains("オフ"), "poll disabled");
                tick.Profile("access-one");
                Check((await notify.TestAccountAsync()).Contains("demo@example.invalid"), "account test while disabled");
                tick.Profile("access-one");
                const string row = "{\"gid\":\"42\",\"is_read\":false,\"created_at\":\"2026-01-01T00:00:00Z\"}";
                tick.NotificationPage("");
                tick.NotificationPage(row);
                tick.NotificationPage(row);
                notify.SetEnabled(true);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (tick.Polls < 3 && clock.ElapsedMilliseconds < 6000) await Task.Delay(50);
                Check(tick.Polls == 3 && clock.ElapsedMilliseconds >= 2700 && received.Single().Id == "42" &&
                    notify.Status.Contains("受信中"), "one-second poll, first run, deduplication and status");
                notify.SetEnabled(false);
                await notify.Poll();
                tick.Complete();
                notify.Disconnect();
                Check(store.Disconnected && !File.Exists(file), "disconnect controller");
            }
        } finally {
            Directory.Delete(dir, true);
        }
    }
}
