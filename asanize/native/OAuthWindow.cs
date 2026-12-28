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

// This control sits above the current page. Its WebView has neither the
// settings bridge nor the page tools and never contributes to tab history.
internal sealed class OAuthWindow : UserControl
{
    internal readonly Panel Card = new Panel { BackColor = UiTheme.Window };
    internal readonly PictureBox AppIcon = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom };
    internal readonly Button CloseButton = new Button { Text = "×", AccessibleName = "Asana への接続をキャンセル",
        FlatStyle = FlatStyle.Flat, ForeColor = UiTheme.Ink, Cursor = Cursors.Hand };
    readonly Panel heading = new Panel { Dock = DockStyle.Top };
    readonly Label caption = new Label { Text = "Asana への接続", ForeColor = UiTheme.Ink, TextAlign = ContentAlignment.MiddleLeft };
    readonly Label origin = new Label { ForeColor = UiTheme.Muted, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    readonly WebView2 browser = new WebView2 { Dock = DockStyle.Fill };
    readonly TaskCompletionSource<string> result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly System.Windows.Forms.Timer check = new System.Windows.Forms.Timer { Interval = 350 };
    readonly OAuthRequest request;
    readonly string inspect;
    bool busy, navigating, presented;
    DateTime revealAfter;
    int navigation;
    readonly Panel manual = new Panel { Dock = DockStyle.Bottom, Visible = false };
    readonly Label label = new Label { Text = "認可コード", Dock = DockStyle.Left, TextAlign = ContentAlignment.MiddleLeft };
    readonly Button submit = new Button { Text = "コードを送信", Dock = DockStyle.Right, FlatStyle = FlatStyle.Flat };
    readonly TextBox codeBox = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true, MaxLength = 2048 };

    internal OAuthWindow(OAuthRequest flow, Icon icon)
    {
        request = flow;
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("oauth.js"))
        using (var reader = new StreamReader(stream)) inspect = reader.ReadToEnd();
        Dock = DockStyle.Fill;
        Visible = false;
        DoubleBuffered = ResizeRedraw = true;
        AutoScaleMode = AutoScaleMode.None;
        AccessibleName = caption.Text;
        AccessibleRole = AccessibleRole.Dialog;
        ForeColor = UiTheme.Ink;
        BackColor = UiTheme.Dark ? Color.FromArgb(27, 30, 39) : Color.FromArgb(233, 237, 244);
        Font = new Font("Yu Gothic UI", 10);
        caption.Font = new Font("Yu Gothic UI", 12, FontStyle.Bold);
        origin.Font = new Font("Segoe UI", 9);
        CloseButton.Font = new Font("Segoe UI", 16);
        var iconImage = icon.ToBitmap();
        AppIcon.Image = iconImage;
        var fonts = new[] { Font, CloseButton.Font, caption.Font, origin.Font };
        CloseButton.FlatAppearance.BorderSize = 0;
        CloseButton.FlatAppearance.MouseOverBackColor = UiTheme.Dark ? Color.FromArgb(55, 58, 65) : Color.FromArgb(233, 235, 241);
        CloseButton.Click += delegate { Cancel(); };
        submit.FlatAppearance.BorderSize = 0;
        submit.BackColor = Color.FromArgb(40, 87, 181);
        submit.ForeColor = Color.White;
        codeBox.AccessibleName = label.Text;
        submit.Click += delegate {
            if (manual.Visible && OAuthRequest.ValidCode(codeBox.Text.Trim())) result.TrySetResult(codeBox.Text.Trim());
        };
        browser.KeyDown += delegate(object sender, KeyEventArgs e) {
            if (e.KeyData == Keys.Escape) { e.SuppressKeyPress = true; Cancel(); }
        };
        heading.Controls.AddRange(new Control[] { AppIcon, caption, origin, CloseButton });
        manual.Controls.AddRange(new Control[] { codeBox, label, submit });
        Card.Controls.AddRange(new Control[] { browser, manual, heading });
        Controls.Add(Card);
        Resize += delegate { Arrange(); };
        HandleCreated += delegate { Arrange(); };
        DpiChangedAfterParent += delegate { Arrange(); };
        Arrange();
        check.Tick += Inspect;
        Disposed += delegate {
            Cancel();
            check.Dispose();
            iconImage.Dispose();
            foreach (var font in fonts) font.Dispose();
        };
    }

    int Px(int value) { return (int)Math.Round(value * DeviceDpi / 96.0); }

    void Arrange()
    {
        int margin = Px(ClientSize.Width < Px(720) || ClientSize.Height < Px(560) ? 10 : 26);
        int w = Math.Max(1, Math.Min(Px(664), ClientSize.Width - 2 * margin));
        int h = Math.Max(1, Math.Min(Px(760), ClientSize.Height - 2 * margin));
        Card.SetBounds((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
        using (var path = TabButton.Rounded(Card.ClientRectangle, Px(19))) Card.Region = new Region(path);
        heading.Height = Px(66);
        AppIcon.SetBounds(Px(18), Px(17), Px(32), Px(32));
        CloseButton.SetBounds(w - Px(54), Px(13), Px(40), Px(40));
        int width = Math.Max(1, w - Px(122));
        caption.SetBounds(Px(62), Px(9), width, Px(26));
        origin.SetBounds(Px(62), Px(35), width, Px(20));
        manual.Height = Px(50);
        manual.Padding = new Padding(Px(14), Px(10), Px(14), Px(10));
        label.Width = Px(80);
        submit.Width = Px(110);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        var owner = FindForm() as BrowserForm;
        var image = owner == null ? null : owner.OAuthBackdrop;
        if (image != null) e.Graphics.DrawImage(image, ClientRectangle);
        using (var veil = new SolidBrush(Color.FromArgb(UiTheme.Dark ? 145 : 88, 17, 25, 44)))
            e.Graphics.FillRectangle(veil, ClientRectangle);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var shadow = new SolidBrush(Color.FromArgb(9, 7, 14, 32))) {
            for (int i = 2; i <= 20; i += 2) {
                var box = Rectangle.Inflate(Card.Bounds, Px(i), Px(i));
                box.Offset(0, Px(6));
                using (var path = TabButton.Rounded(box, Px(19 + i))) e.Graphics.FillPath(shadow, path);
            }
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Cancel(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    internal void Cancel() { result.TrySetResult(null); }

    void Conceal()
    {
        if (!presented || result.Task.IsCompleted) return;
        presented = false;
        var owner = FindForm() as BrowserForm;
        if (owner != null) owner.HideOAuth(this);
    }

    internal static async Task<string> Prompt(BrowserForm owner, CoreWebView2Environment env, OAuthRequest request, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (owner == null || owner.IsDisposed) throw new ApiFailure("認証画面を準備できません");
        using (var overlay = new OAuthWindow(request, owner.Icon))
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        using (deadline.Token.Register(() => overlay.result.TrySetCanceled())) {
            deadline.CancelAfter(TimeSpan.FromMinutes(10));
            try {
                owner.AttachOAuth(overlay);
                if (overlay.result.Task.IsCompleted) return await overlay.result.Task;
                var handle = overlay.browser.Handle;
                var init = overlay.browser.EnsureCoreWebView2Async(env);
                var first = await Task.WhenAny(init, overlay.result.Task, Task.Delay(30000, cancel));
                if (overlay.result.Task.IsCompleted) return await overlay.result.Task;
                if (first != init) throw new ApiFailure("認証画面を準備できません");
                await init;
                cancel.ThrowIfCancellationRequested();
                overlay.Start();
                return await overlay.result.Task;
            } finally {
                owner.DetachOAuth(overlay);
            }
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
            Conceal();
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
            if (e.Source != core.Source || e.WebMessageAsJson != "\"asanize.oauth.action\"") return;
            Conceal();
            revealAfter = DateTime.UtcNow.AddMilliseconds(1200);
        };
#if TRANSFER_TESTS
        core.SetVirtualHostNameToFolderMapping("tests.asanize.invalid", Program.PayloadDirectory, CoreWebView2HostResourceAccessKind.DenyCors);
        core.Navigate("https://tests.asanize.invalid/tabs.html?state=fixture");
#else
        core.Navigate(request.Url);
#endif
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
            if (!presented && DateTime.UtcNow >= revealAfter) {
                // Never include query, path or fragment in the popup header.
                if (uri.Scheme != "https" || uri.UserInfo != "") { Fail("認可の移動先を確認できません"); return; }
                origin.Text = "https://" + uri.IdnHost + (uri.IsDefaultPort ? "" : ":" + uri.Port);
                var owner = FindForm() as BrowserForm;
                if (owner == null || owner.IsDisposed) { Cancel(); return; }
                presented = true;
                owner.ShowOAuth(this);
                browser.Focus();
            }
        } catch (Exception) { Fail("認可画面を確認できません"); }
        finally { busy = false; }
    }
}
