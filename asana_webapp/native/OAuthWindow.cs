using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal sealed class OAuthRequest
{
    internal const string Redirect = "urn:ietf:wg:oauth:2.0:oob";
    internal readonly string Verifier = RandomValue();
    internal readonly string State = RandomValue();
    internal readonly string Url;
    internal OAuthRequest(string clientId)
    {
        using (var sha = SHA256.Create()) {
            Url = AsanaApi.Root + "/-/oauth_authorize?response_type=code&client_id=" + Uri.EscapeDataString(clientId) +
                "&redirect_uri=" + Uri.EscapeDataString(Redirect) +
                "&scope=openid%20email%20profile%20default%20identity&state=" + State +
                "&code_challenge_method=S256&code_challenge=" + Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(Verifier)));
        }
    }

    static string RandomValue()
    {
        var bytes = new byte[32];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        return Base64Url(bytes);
    }
    static string Base64Url(byte[] bytes)
    {
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    internal static bool ValidCode(string value)
    {
        return Regex.IsMatch(value ?? "", @"\A[!-~]{8,2048}\z");
    }

    internal static bool ResultPage(Uri uri)
    {
        return uri.Scheme == "https" && uri.IsDefaultPort && uri.Host == "app.asana.com" &&
            uri.UserInfo == "" && Regex.IsMatch(uri.AbsolutePath, @"\A/-/oauth_(authorize|code|success|redirect|oob|result|authorize_success)/?\z");
    }

    // For OOB, some responses keep the original authorization URL and render a
    // code only. A URL carrying an explicit code always needs the original state.
    internal string Callback(Uri uri)
    {
        if (!ResultPage(uri) && uri.GetLeftPart(UriPartial.Path) != Redirect) return null;
        var query = HttpUtility.ParseQueryString(uri.Query);
        if ((query["state"] != null && query["state"] != State) ||
            (query["code"] != null && query["state"] != State))
            throw new ApiFailure("認可要求が一致しません。再試行してください");
        if (query["error"] != null) throw new ApiFailure("アクセスが拒否されたか、認可に失敗しました");
        if (query["code"] != null && (query.GetValues("code").Length != 1 || !ValidCode(query["code"])))
            throw new ApiFailure("認可コードが無効です");
        return query["code"];
    }
}

// Dedicated top-level window, never a normal tab. No URL, code or form value
// is passed to history, the clipboard, the settings UI or the application log.
internal sealed class OAuthWindow : Form
{
    readonly WebView2 browser = new WebView2 { Dock = DockStyle.Fill };
    readonly TaskCompletionSource<string> result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly System.Windows.Forms.Timer check = new System.Windows.Forms.Timer { Interval = 350 };
    readonly OAuthRequest request;
    readonly string inspect;
    bool busy, navigating;
    DateTime revealAfter;
    int navigation;
    readonly Panel manual = new Panel { Dock = DockStyle.Bottom, Height = 40, Visible = false };
    readonly TextBox codeBox = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true, MaxLength = 2048 };

    internal OAuthWindow(OAuthRequest flow)
    {
        request = flow;
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("oauth.js"))
        using (var reader = new StreamReader(stream)) inspect = reader.ReadToEnd();
        var windowIcon = AppSession.LoadAppIcon();
        Icon = windowIcon;
        Disposed += delegate { check.Dispose(); windowIcon.Dispose(); };
        Text = "Asana への接続";
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(640, 720);
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        manual.Padding = new Padding(8);
        var label = new Label { Text = "認可コード（自動取得できない場合）", Dock = DockStyle.Left, Width = 220, TextAlign = ContentAlignment.MiddleLeft };
        var submit = new Button { Text = "コードを送信", Dock = DockStyle.Right, Width = 106 };
        submit.Click += delegate {
            if (manual.Visible && OAuthRequest.ValidCode(codeBox.Text.Trim())) result.TrySetResult(codeBox.Text.Trim());
        };
        manual.Controls.Add(codeBox);
        manual.Controls.Add(label);
        manual.Controls.Add(submit);
        Controls.Add(browser);
        Controls.Add(manual);
        FormClosing += delegate { result.TrySetResult(null); };
        check.Tick += Inspect;
    }

    internal static async Task<string> Prompt(CoreWebView2Environment env, OAuthRequest request, CancellationToken cancel)
    {
        using (var form = new OAuthWindow(request))
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        using (deadline.Token.Register(() => form.result.TrySetCanceled())) {
            deadline.CancelAfter(TimeSpan.FromMinutes(10));
            var handle = form.Handle;
            var init = form.browser.EnsureCoreWebView2Async(env);
            if (await Task.WhenAny(init, Task.Delay(30000, cancel)) != init) throw new ApiFailure("認証画面を準備できません");
            await init;
            cancel.ThrowIfCancellationRequested();
            form.Start();
            return await form.result.Task;
        }
    }

    void Fail(string message) { result.TrySetException(new ApiFailure(message)); }

    void Start()
    {
        var core = browser.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.Settings.IsWebMessageEnabled = true;
        core.DownloadStarting += delegate(object s, CoreWebView2DownloadStartingEventArgs e) { e.Cancel = true; };
        core.NewWindowRequested += delegate(object s, CoreWebView2NewWindowRequestedEventArgs e) {
            e.Handled = true;
            Uri uri;
            if (e.IsUserInitiated && Uri.TryCreate(e.Uri, UriKind.Absolute, out uri) && uri.Scheme == "https" && uri.UserInfo == "")
                core.Navigate(uri.AbsoluteUri);
        };
        core.PermissionRequested += delegate(object s, CoreWebView2PermissionRequestedEventArgs e) {
            e.State = CoreWebView2PermissionState.Deny; e.SavesInProfile = false;
        };
        core.ProcessFailed += delegate { Fail("認証画面を読み込めません"); };
        core.NavigationStarting += delegate(object s, CoreWebView2NavigationStartingEventArgs e) {
            navigating = true;
            navigation++;
            Hide();
            manual.Visible = false;
            codeBox.Clear();
            try {
                var uri = new Uri(e.Uri);
                string code = request.Callback(uri);
                if (code != null) { e.Cancel = true; result.TrySetResult(code); return; }
                if (uri.Scheme != "https" || uri.UserInfo != "") { e.Cancel = true; Fail("認可の移動先を確認できません"); }
            } catch (ApiFailure failure) { e.Cancel = true; Fail(failure.Message); }
              catch (Exception) { e.Cancel = true; Fail("認可の移動先を確認できません"); }
        };
        core.NavigationCompleted += delegate(object s, CoreWebView2NavigationCompletedEventArgs e) {
            if (!e.IsSuccess && e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            if (!e.IsSuccess) { Fail("認証ページに接続できません"); return; }
            navigating = false;
            revealAfter = DateTime.UtcNow.AddMilliseconds(450);
            check.Start();
        };
        core.WebMessageReceived += delegate(object s, CoreWebView2WebMessageReceivedEventArgs e) {
            if (e.Source != core.Source || e.WebMessageAsJson != "\"awa.oauth.action\"") return;
            Hide();
            revealAfter = DateTime.UtcNow.AddMilliseconds(1200);
        };
        core.Navigate(request.Url);
    }

    async void Inspect(object sender, EventArgs args)
    {
        if (busy || navigating || result.Task.IsCompleted) return;
        busy = true;
        int version = navigation;
        try {
            var core = browser.CoreWebView2;
            var uri = new Uri(core.Source);
            string code = request.Callback(uri);
            if (code != null) { result.TrySetResult(code); return; }
            bool trusted = OAuthRequest.ResultPage(uri);
            if (trusted || (uri.GetLeftPart(UriPartial.Authority) == AsanaApi.Root &&
                uri.AbsolutePath.StartsWith("/-/login", StringComparison.Ordinal))) {
                var raw = await core.ExecuteScriptAsync(inspect);
                if (version != navigation || result.Task.IsCompleted || IsDisposed || uri.AbsoluteUri != core.Source) return;
                var value = new JavaScriptSerializer().Deserialize<string>(raw);
                if (value == "denied") { Fail("アクセスが拒否されました"); return; }
                if (value == "failed") { Fail("認可できません。OAuth設定とアクセス権を確認してください"); return; }
                if (value != null && value.StartsWith("code:") && OAuthRequest.ValidCode(value.Substring(5))) {
                    result.TrySetResult(value.Substring(5));
                    return;
                }
                manual.Visible = trusted && (value == "manual" || value == "allow-manual");
            }
            if (!Visible && DateTime.UtcNow >= revealAfter) {
                Text = "Asana への接続  —  " + uri.GetLeftPart(UriPartial.Authority);
                Show();
                Activate();
                browser.Focus();
            }
        } catch (Exception) { Fail("認可画面を確認できません"); }
        finally { busy = false; }
    }
}
