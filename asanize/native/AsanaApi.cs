using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// Files here belong to the local Windows account, never to exported or roaming settings.
internal sealed class OAuthStore
{
    internal sealed class Client
    {
        public string clientId { get; set; }
        public string clientSecret { get; set; }
    }
    internal sealed class Grant
    {
        public string ClientId { get; set; }
        public string Access { get; set; }
        public string Refresh { get; set; }
        public long Expires { get; set; }
    }

    readonly string directory;
    internal OAuthStore(string path) { directory = path; }
    string Tokens { get { return Path.Combine(directory, "grant.bin"); } }
    string Marker { get { return Path.Combine(directory, "disconnected"); } }
    internal bool Disconnected { get { return File.Exists(Marker); } }

    static T Read<T>(string path)
    {
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        return new JavaScriptSerializer().Deserialize<T>(Encoding.UTF8.GetString(bytes));
    }

    internal Client ReadClient()
    {
        Client config;
        // An embedded client takes precedence over older per-user registrations.
        using (var stream = typeof(OAuthStore).Assembly.GetManifestResourceStream("oauth-client.json")) {
            if (stream == null) config = Read<Client>(Path.Combine(directory, "client.bin"));
            else using (var reader = new StreamReader(stream))
                config = new JavaScriptSerializer().Deserialize<Client>(reader.ReadToEnd());
        }
        if (config == null || !Regex.IsMatch(config.clientId ?? "", @"\A[0-9]+\z") ||
            String.IsNullOrWhiteSpace(config.clientSecret)) throw new InvalidDataException();
        return config;
    }

    internal Grant Load(string clientId)
    {
        if (!File.Exists(Tokens) || Disconnected) return null;
        var grant = Read<Grant>(Tokens);
        return grant != null && grant.ClientId == clientId && !String.IsNullOrEmpty(grant.Refresh) ? grant : null;
    }

    internal void Save(Grant grant)
    {
        Directory.CreateDirectory(directory);
        var bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(grant));
        var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        string tmp = Tokens + "." + Guid.NewGuid().ToString("N");
        try {
            File.WriteAllBytes(tmp, encrypted);
            if (File.Exists(Tokens)) File.Replace(tmp, Tokens, null);
            else File.Move(tmp, Tokens);
            File.Delete(Marker);
        } finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    internal void ForgetGrant() { File.Delete(Tokens); }

    internal void Disconnect()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Marker, "1");
        ForgetGrant();
    }
}

internal sealed class ApiFailure : Exception
{
    internal readonly int Code;
    internal readonly int Delay;
    internal ApiFailure(string status, int code = 0, int delay = 0) : base(status)
    { Code = code; Delay = delay; }
}

internal sealed class AsanaApi : IDisposable
{
    sealed class Token
    {
        public string access_token { get; set; }
        public string refresh_token { get; set; }
        public int expires_in { get; set; }
    }
    internal sealed class Identity
    {
        public string gid { get; set; }
        public string name { get; set; }
        public string email { get; set; }
        public Space[] workspaces { get; set; }
    }
    internal sealed class Space { public string gid { get; set; } }
    sealed class Response { public Identity data { get; set; } }
    sealed class ReadResult { public string[] failed_gids { get; set; } }
    sealed class ReadResponse { public ReadResult data { get; set; } }

    readonly HttpClient http;
    readonly OAuthStore store;
    readonly Func<OAuthRequest, CancellationToken, Task<string>> authorize;
    OAuthStore.Client client;
    OAuthStore.Grant grant;
    readonly SemaphoreSlim authLock = new SemaphoreSlim(1, 1);
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    internal const string Root = "https://app.asana.com";
    internal DateTime RetryAfter { get; private set; }
    internal bool GrantRejected { get; private set; }

    internal AsanaApi(OAuthStore vault, Func<OAuthRequest, CancellationToken, Task<string>> prompt,
        HttpMessageHandler handler)
    {
        store = vault;
        authorize = prompt;
        http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 4194304 };
    }

    async Task<string> Send(HttpRequestMessage request, CancellationToken cancel)
    {
        using (request) {
            cancel.ThrowIfCancellationRequested();
            if (RetryAfter > DateTime.UtcNow) throw new ApiFailure("APIの利用制限により待機中", 429,
                (int)Math.Ceiling((RetryAfter - DateTime.UtcNow).TotalSeconds));
            using (var response = await http.SendAsync(request, cancel)) {
                cancel.ThrowIfCancellationRequested();
                int code = (int)response.StatusCode;
                if (code == 429) {
                    var header = response.Headers.RetryAfter;
                    double wait = header == null ? 60 : header.Delta.HasValue ? header.Delta.Value.TotalSeconds :
                        (header.Date.Value - DateTimeOffset.UtcNow).TotalSeconds;
                    int seconds = (int)Math.Min(2147483647, Math.Max(1, Math.Ceiling(wait)));
                    RetryAfter = DateTime.UtcNow.AddSeconds(seconds);
                    throw new ApiFailure("APIの利用制限により待機中", code, seconds);
                }
                if (!response.IsSuccessStatusCode)
                    throw new ApiFailure(code == 403 ? "権限を確認してください（403）" :
                        code == 401 ? "認証の再試行が必要です（401）" :
                        "Asanaに接続できません（" + code + "）", code);
                string body = await response.Content.ReadAsStringAsync();
                cancel.ThrowIfCancellationRequested();
                return body;
            }
        }
    }

    async Task<OAuthStore.Grant> Exchange(string refresh, CancellationToken cancel)
    {
        var fields = new Dictionary<string, string> {
            { "client_id", client.clientId }, { "client_secret", client.clientSecret }
        };
        if (refresh != null) {
            fields.Add("grant_type", "refresh_token");
            fields.Add("refresh_token", refresh);
        } else {
            var challenge = new OAuthRequest(client.clientId);
            var code = await authorize(challenge, cancel);
            cancel.ThrowIfCancellationRequested();
            if (!OAuthRequest.ValidCode(code)) throw new ApiFailure("認可をキャンセルしました");
            fields.Add("grant_type", "authorization_code");
            fields.Add("redirect_uri", OAuthRequest.Redirect);
            fields.Add("code", code);
            fields.Add("code_verifier", challenge.Verifier);
        }
        var request = new HttpRequestMessage(HttpMethod.Post, Root + "/-/oauth_token") {
            Content = new FormUrlEncodedContent(fields)
        };
        var result = json.Deserialize<Token>(await Send(request, cancel));
        if (result == null || String.IsNullOrEmpty(result.access_token) || result.expires_in <= 0 ||
            (refresh == null && String.IsNullOrEmpty(result.refresh_token)))
            throw new ApiFailure("トークンを取得できませんでした");
        var next = new OAuthStore.Grant {
            ClientId = client.clientId, Access = result.access_token,
            Refresh = String.IsNullOrEmpty(result.refresh_token) ? refresh : result.refresh_token,
            Expires = DateTime.UtcNow.AddSeconds(result.expires_in).Ticks
        };
        cancel.ThrowIfCancellationRequested();
        try { store.Save(next); }
        catch (Exception) { throw new ApiFailure("接続情報をこのPCに保存できません"); }
        return next;
    }

    void RejectGrant()
    {
        // A remote revocation is not a local opt-out. Never restore this grant on retry.
        grant = null;
        GrantRejected = true;
        try { store.ForgetGrant(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal async Task Connect(bool interactive, CancellationToken cancel)
    {
        await authLock.WaitAsync(cancel);
        try {
            if (client == null) {
                try { client = store.ReadClient(); }
                catch (Exception) { throw new ApiFailure("OAuth設定が未登録か読み込めません"); }
                try { grant = store.Load(client.clientId); }
                catch (Exception) { grant = null; }
            }
            if (grant != null && !String.IsNullOrEmpty(grant.Access) &&
                DateTime.UtcNow.AddSeconds(60).Ticks < grant.Expires) return;
            if (grant != null) {
                try { grant = await Exchange(grant.Refresh, cancel); return; }
                catch (ApiFailure error) {
                    if (error.Code != 400 && error.Code != 401) throw;
                    RejectGrant();
                }
            }
            if (!interactive) throw new ApiFailure("Asana APIへの再接続が必要です", 401);
            grant = await Exchange(null, cancel);
            GrantRejected = false;
        } finally { authLock.Release(); }
    }

    internal Task<string> Get(string path, CancellationToken cancel)
    {
        return Request(path, null, cancel);
    }

    internal async Task MarkRead(string workspace, string notification, CancellationToken cancel)
    {
        if (String.IsNullOrWhiteSpace(workspace) || String.IsNullOrWhiteSpace(notification))
            throw new ApiFailure("対象の通知を確認できません");
        var body = json.Serialize(new { data = new { workspace, notification_gids = new[] { notification } } });
        var result = json.Deserialize<ReadResponse>(await Request(
            "/users/me/notifications/markRead?opt_fields=failed_gids", body, cancel));
        // Even a 200 response can report a deleted or inaccessible notification.
        if (result == null || result.data == null || result.data.failed_gids == null ||
            result.data.failed_gids.Length != 0) throw new ApiFailure("対象の通知を更新できません");
    }

    async Task<string> Request(string path, string body, CancellationToken cancel)
    {
        for (int attempt = 0; ; attempt++) {
            await Connect(false, cancel);
            var used = grant;
            var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post,
                Root + "/api/1.0" + path);
            if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", used.Access);
            try { return await Send(request, cancel); }
            catch (ApiFailure error) {
                if (error.Code != 401) throw;
                if (attempt != 0) {
                    if (grant == used) RejectGrant();
                    throw;
                }
                if (grant == used) used.Expires = 0;
            }
        }
    }

    internal async Task<Identity> Me(CancellationToken cancel)
    {
        var response = json.Deserialize<Response>(await Get("/users/me?opt_fields=gid,name,email,workspaces.gid", cancel));
        if (response == null || response.data == null || String.IsNullOrEmpty(response.data.gid))
            throw new ApiFailure("本人情報を取得できませんでした");
        return response.data;
    }

    public void Dispose() { http.Dispose(); }
}
