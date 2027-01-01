// Development-only integration harness; never compiled into the distribution.
// Real WebView2, synthetic local pages and direct component calls (no SendInput/hooks).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

internal static class TransferTests
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly bool VerifyNotifications = Environment.GetEnvironmentVariable("ASANIZE_VERIFY_NOTIFICATIONS") == "1";
    internal static List<BrowserTab> Tabs(BrowserForm form) { return (List<BrowserTab>)typeof(BrowserForm).GetField("tabs", Private).GetValue(form); }
    internal static void Call(BrowserForm form, string method, params object[] args) { typeof(BrowserForm).GetMethod(method, Private).Invoke(form, args); }
    internal static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    [STAThread]
    static void Main()
    {
        typeof(Program).GetMethod("SetProcessDpiAwarenessContext", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { new IntPtr(-4) });
        Program.TestMode = true;
        Program.PayloadDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        Program.TestLog = Path.Combine(Program.PayloadDirectory, "trace.log");
        File.WriteAllText(Program.TestLog, "");
        Program.ShowEvent = new EventWaitHandle(false, EventResetMode.AutoReset);
        CoreWebView2Environment.SetLoaderDllFolderPath(Program.PayloadDirectory);
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        using (var session = new AppSession())
        using (var timer = new System.Windows.Forms.Timer { Interval = 100 }) {
            timer.Tick += async delegate {
                timer.Stop();
                try {
                    await Verify(session);
                    await VerifyErase(session);
                    string result = "PASS: OAuth OOB, PKCE, simulated token exchange and renewal, DPAPI, account, API polling and feed, transfer, round-trip, insertion, state, negative-hit-test, empty-source, navigation, inbox delta, vertical/compact tabs, 300ms continuous hover, overlay width and pinning, tab motion, bulk close, task names, link validation, no browsing history, legacy file deletion on explicit erase, settings, templates, Dash isolation, comment and Dash quick menus and custom order, independent Dash/comment context menus and icon hide/restore, variables and recents";
                    if (VerifyNotifications) result += ", synthetic WebView2 notifications (origin, unread deduplication, EXE mark and notification icon contrast at 16-32px, show, replacement, JS close, simulated click after transfer, inbox parsing and per-story delivery)";
                    File.WriteAllText(Path.Combine(Program.PayloadDirectory, "result.txt"), result);
                }
                catch (Exception error) { Environment.ExitCode = 1; File.WriteAllText(Path.Combine(Program.PayloadDirectory, "result.txt"), error.ToString()); }
                await session.ExitApplication();
                foreach (var window in session.Windows.ToArray()) {
                    typeof(BrowserForm).GetField("closing", Private).SetValue(window, true); window.Close();
                }
            };
            timer.Start(); Application.Run(session);
        }
        Program.ShowEvent.Dispose();
    }

    internal static async Task Ready(BrowserTab tab)
    {
        for (int i = 0; i < 500; i++) {
            if (tab.View.CoreWebView2 != null && tab.View.CoreWebView2.Source.StartsWith("https://tests.asanize.invalid/")) {
                if (await tab.View.CoreWebView2.ExecuteScriptAsync("document.readyState === 'complete' && !!document.querySelector('input')") == "true") return;
            }
            await Task.Delay(20);
        }
        throw new TimeoutException("Synthetic page did not initialize");
    }

    static async Task VerifyErase(AppSession session)
    {
        Check(Program.TestMode, "Need test-only profile");
        var paths = StoragePaths.Open();
        var legacyHistory = Path.Combine(paths.Settings, "task-history.json");
        Check(!File.Exists(legacyHistory), "Opening tasks created a browsing history file");
        File.WriteAllText(legacyHistory, "[]");
        var dash = Path.Combine(paths.Personal, "dash_prompt");
        var keep = Path.Combine(dash, "unrelated.md");
        File.WriteAllText(keep, "unrelated");
        session.Data.Save(null,"delete","fixture","text");
        session.Data.Save(null,"delete","fixture","text",true);
        var oauth=Path.Combine(Program.PayloadDirectory,"TestOAuth");
        Directory.CreateDirectory(oauth);
        File.WriteAllText(Path.Combine(oauth,"grant.bin"),"synthetic");
        File.WriteAllText(Path.Combine(paths.Settings,"notify-reader.enabled"),"1");
        Check(await session.EraseAndExit(),"Deletion cancelled");
        Check(!Directory.EnumerateFileSystemEntries(Path.Combine(Program.PayloadDirectory,"profile")).Any() &&
            !File.Exists(Path.Combine(oauth,"grant.bin")) && !Directory.GetFiles(paths.Settings,"*.json").Any() &&
            !File.Exists(Path.Combine(paths.Settings,"notify-stories.disabled")) &&
            !File.Exists(Path.Combine(paths.Settings,"notify-reader.enabled")) &&
            Directory.GetFiles(dash,"*.md").Single()==keep && !new LocalData(paths).Comments.Any(t=>!t.shared),
            "Deletion scope or cleanup");
        File.Delete(keep);
        Program.Log("verify-erase-isolated-webview-settings-oauth-and-templates");
    }

    static void TransferTo(BrowserTab tab, BrowserForm target, int insertBefore)
    {
        var source = tab.Owner;
        // Component-level transfer test, independent of foreground focus restrictions.
        // Physical mouse routing is verified separately; do not label this as a drag test.
        source.ShowDropHint(0); target.ShowDropHint(insertBefore);
        Call(source, "MoveTabTo", tab, target, insertBefore);
        var session = (AppSession)typeof(BrowserForm).GetField("session", Private).GetValue(target);
        Check(session.Windows.All(window => (int)typeof(BrowserForm).GetField("insertion", Private).GetValue(window) == -1), "Drop hint remained");
    }

    static async Task WaitForPage(CoreWebView2 core, string condition, string message)
    {
        for (int i = 0; i < 100; i++) {
            if (await core.ExecuteScriptAsync(condition) == "true") return;
            await Task.Delay(50);
        }
        throw new TimeoutException(message);
    }

    static byte[] EmbeddedBytes(string name)
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        using (var buffer = new MemoryStream()) {
            Check(stream != null, "Missing test resource: " + name);
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    static void VerifyTrayBadge(Icon original)
    {
        foreach (int side in new[] { 16, 20, 24, 32 }) {
            var samples = new HashSet<string>();
            foreach (int count in new[] { 1, 2, 9, 10, 42, 99, 100, 999 }) {
                using (var icon = TrayBadge.Create(original, count, side))
                using (var image = icon.ToBitmap()) {
                    Check(image.Size == new Size(side, side), "Bad tray size " + side);
                    int red = 0, blue = 0, white = 0;
                    var pixels = new System.Text.StringBuilder();
                    for (int y = 0; y < side; y++) for (int x = 0; x < side; x++) {
                        Color c = image.GetPixel(x, y);
                        pixels.Append((char)c.G);
                        if (c.A < 160) continue;
                        if (y < side / 2 && c.R > 190 && c.G < 130 && c.B < 130) red++;
                        if (y > side / 2 && c.R < 70 && c.G < 90 && c.B > c.R) blue++;
                        if (y > side / 2 && c.R > 200 && c.G > 200 && c.B > 200) white++;
                    }
                    Check(red >= 4 && blue >= 6 && white >= 4 && image.GetPixel(0, 0).A < 16,
                        "Missing flower, badge, text or transparency at " + side + "px / " + count);
                    Check(samples.Add(pixels.ToString()) == (count <= 100), "Wrong badge digits or 99+ limit");
                }
            }
        }
        Program.Log("verify-tray-badge-16-20-24-32");
    }

    static void VerifyNotificationIcon()
    {
        const string registration = @"Software\Classes\AppUserModelId\Asanize.Desktop.Test";
        Uri icon;
        using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(registration)) {
            Check(key != null, "Test notification identity was not registered");
            Check(Uri.TryCreate(key.GetValue("IconUri") as string, UriKind.Absolute, out icon) &&
                icon.IsFile && !icon.IsUnc && icon.Host.Length == 0 && File.Exists(icon.LocalPath),
                "Test IconUri does not resolve to a local file");
        }
        byte[] registered = File.ReadAllBytes(icon.LocalPath);
        Check(registered.SequenceEqual(EmbeddedBytes("app.notification-color.png")), "Registered icon differs from the embedded notification PNG");

        // Decode the original ICO frame directly, without an Icon.ToBitmap conversion.
        byte[] ico = EmbeddedBytes("app.ico");
        int count = BitConverter.ToUInt16(ico, 4);
        int entry = Enumerable.Range(0, count).Select(i => 6 + 16 * i)
            .SingleOrDefault(i => ico[i] == 128 && ico[i + 1] == 128);
        Check(entry != 0, "Missing 128x128 frame in the embedded EXE icon");
        int size = BitConverter.ToInt32(ico, entry + 8);
        int offset = BitConverter.ToInt32(ico, entry + 12);
        Check(size > 0 && offset >= 6 + 16 * count && offset <= ico.Length - size, "Invalid 128x128 EXE frame");

        using (var source = new MemoryStream(ico, offset, size))
        using (var original = new Bitmap(source))
        using (var stream = new MemoryStream(registered))
        using (var bitmap = new Bitmap(stream)) {
            Check(bitmap.RawFormat.Guid == System.Drawing.Imaging.ImageFormat.Png.Guid &&
                bitmap.Width == 128 && bitmap.Height == 128, "Notification icon must decode as a 128x128 PNG");
            for (int y = 0; y < 128; y++)
                for (int x = 0; x < 128; x++) {
                    Color before = original.GetPixel(x, y);
                    Color after = bitmap.GetPixel(x, y);
                    if (before.ToArgb() == after.ToArgb()) continue;
                    Check(before.A == 0 && after.A <= 2 && (x < 8 || y < 8 || x >= 120 || y >= 120),
                        "Notification icon changed the EXE mark or exceeded the allowed margin opacity");
                }
            Check(bitmap.GetPixel(64, 64).A == 0, "Notification mark lost its transparent center");
            foreach (int width in new[] { 16, 20, 24, 32 }) {
                using (var scaled = new Bitmap(bitmap, width, width)) {
                    Color light = scaled.GetPixel(0, 0);
                    Color dark = scaled.GetPixel(0, width - 1);
                    Check(light.A > 0 && light.R > 240 && dark.A > 0 && dark.R < 15,
                        "Notification margin lost its light/dark contrast at " + width + "px");
                }
            }
            // Sample the interior of each of the six red asanizes in the supplied mark.
            foreach (var point in new[] { new Point(62, 30), new Point(32, 47), new Point(92, 47),
                new Point(32, 80), new Point(92, 80), new Point(62, 96) }) {
                Color pixel = bitmap.GetPixel(point.X, point.Y);
                Check(pixel.A > 240 && pixel.R > 200 && pixel.G < 130 && pixel.B < 130,
                    "Missing red asanize in the decoded notification icon");
            }
        }
        Program.Log("verify-registered-notification-icon-128");
    }

    static async Task VerifyUnread(NotificationBridge bridge, BrowserTab tab, BrowserTab other)
    {
        var core = tab.View.CoreWebView2;
        var peer = other.View.CoreWebView2;
        Check(!bridge.UnreadEnabled, "Unread fallback should start disabled in test mode");
        bridge.UnreadEnabled = true;
        await core.ExecuteScriptAsync("document.title = 'Synthetic inbox'");
        await peer.ExecuteScriptAsync("document.title = 'Synthetic task'");
        await Task.Delay(5700); // Allow the initial title baseline to settle before the first transition.
        Check(bridge.UnreadSubmitted == 0, "Neutral titles triggered a notification");
        // Toggle during the 2.5 second delay. API mode must discard the pending
        // toast and ignore new marks even if the API is offline in this fixture.
        var confirm = bridge.ConfirmEnable;
        bridge.ConfirmEnable = (owner, message) => true;
        try {
            bridge.ObserveTitle(tab, "● Pending");
            bridge.SetInboxOption("stories", true, null);
            Check(!bridge.UnreadActive && bridge.UnreadEnabled, "API must suspend the unread preference");
            bridge.SetInboxOption("unread", false, null); // A stale request from another settings window.
            bridge.SetInboxOption("stories", false, null);
            await Task.Delay(3100);
            Check(bridge.UnreadSubmitted == 0, "Queued unread notification was not cancelled");
            bridge.SetInboxOption("stories", true, null);
            bridge.ObserveTitle(tab, "Clear");
            bridge.ObserveTitle(tab, "● During API mode");
            Check((await bridge.StatusAsync(core.Profile)).Contains("新着マーク　休止中"), "Suspension not reported");
            bridge.SetInboxOption("stories", false, null);
            Check(bridge.UnreadActive, "Saved preference lost after disabling API");
            bridge.ObserveTitle(tab, "● Still marked");
            await Task.Delay(3100);
            Check(bridge.UnreadSubmitted == 0 && bridge.ActiveCount == 0, "Stale mark replayed after API switch");
            bridge.ObserveTitle(tab, "Clear");
            Program.Log("verify-unread-api-exclusion");
        } finally {
            bridge.SetInboxOption("stories", false, null);
            bridge.ConfirmEnable = confirm;
        }
        tab.Owner.Hide();
        await core.ExecuteScriptAsync("document.title = '\u25cf Synthetic inbox'");
        await peer.ExecuteScriptAsync("document.title = '\u25cf Synthetic task'");
        for (int i = 0; i < 100 && bridge.UnreadSubmitted == 0; i++) await Task.Delay(50);
        Check(bridge.UnreadSubmitted == 1, "Expected one unread notification across both tabs");
        VerifyNotificationIcon();
        await peer.ExecuteScriptAsync("document.title = '\u25cf Another task'");
        await Task.Delay(3100); // Longer than the debounce interval, still the same unread state.
        Check(bridge.UnreadSubmitted == 1 && bridge.Received == 0, "Duplicate unread or misclassified web event");
        await core.ExecuteScriptAsync("document.title = 'Synthetic inbox'");
        await Task.Delay(150);
        Check(bridge.ActiveCount == 1, "Notification was lost while a peer was marked");
        Check(bridge.FindTab(NotificationBridge.Workspace(core.Source)) == other, "Inbox reader ignored the marked peer");
        if (bridge.ActiveCount != 0) bridge.Clicked(bridge.LastId);
        Check(other.View.Visible && !tab.View.Visible, "Unread click did not follow the remaining marked tab");
        bridge.UnreadEnabled = false;
        await core.ExecuteScriptAsync("document.title = 'Synthetic inbox'");
        await peer.ExecuteScriptAsync("document.title = 'Synthetic task'");
        tab.Owner.Reveal();
        tab.Owner.SelectTab(tab);
        Check(bridge.ActiveCount == 0, "Unread notification was not cleared");
        Program.Log("verify-unread-deduplicated");
    }

    static async Task VerifyWebNotifications(NotificationBridge bridge, BrowserTab tab, BrowserTab other)
    {
        const string page = "https://tests.asanize.invalid/1/123/home";
        const string inbox = "https://tests.asanize.invalid/1/123/inbox/456";
        Check(NotificationBridge.Workspace(page) == "123" && NotificationBridge.Workspace(inbox) == "123" &&
            NotificationBridge.Workspace(page.Replace("/123/", "/124/")) == "124", "Workspace scope lost");
        Check(BrowserForm.InboxLink("\"" + inbox + "\"", page) == inbox, "Valid inbox link rejected");
        foreach (string url in new[] { inbox + "?next=evil", inbox + "#fragment", inbox.Replace("/123/", "/124/"),
            inbox.Replace("invalid/", "invalid.example/"), inbox.Replace("inbox", "task"), "javascript:void(0)" })
            Check(BrowserForm.InboxLink("\"" + url + "\"", page) == null, "Unexpected inbox destination accepted");
        Check(NotificationBridge.Trusted("https://tests.asanize.invalid/tabs.html"), "Test origin rejected");
        foreach (string url in new[] { "http://tests.asanize.invalid/", "https://tests.asanize.invalid:8443/",
            "https://tests.asanize.invalid.example/", "https://tests.asanize.invalid@example.invalid/", "about:blank" })
            Check(!NotificationBridge.Trusted(url), "Untrusted origin accepted: " + url);

        var first = tab.Owner;
        var core = tab.View.CoreWebView2;
        first.SelectTab(tab);
        // The reader does not need Web notification permission and must not persist a denial.
        var savedConfirm = bridge.ConfirmEnable;
        bridge.ConfirmEnable = (owner, message) => true;
        try {
            bridge.SetInboxOption("reader", true, null);
            await core.ExecuteScriptAsync("Notification.requestPermission().then(p=>window.readerPermission=p)");
            await WaitForPage(core,"window.readerPermission==='denied'","Reader mode asked for Web notification permission");
        } finally {
            bridge.SetInboxOption("reader", false, null);
            bridge.ConfirmEnable = savedConfirm;
        }
        for (int i=0; i<2; i++) {
            await core.ExecuteScriptAsync("window.readerPermission=null;Notification.requestPermission().then(p=>window.readerPermission=p)");
            await WaitForPage(core,"window.readerPermission==='denied'","Web permission requested with reader off");
        }
        Check((await bridge.StatusAsync(core.Profile)).Contains("サイトの通知権限　未設定"), "Automatic denial persisted");
        await NotificationBridge.SetWebPermission(core.Profile,true);
        // Use the real browser API only on the synthetic HTTPS virtual host.
        await core.ExecuteScriptAsync(@"
            window.events = [];
            window.notices = [];
            window.sendNotice = function (id) {
                const n = new Notification('Asanize test ' + id, {
                    body: 'Synthetic notification', tag: 'integration-test', silent: true
                });
                notices[id] = n;
                for (const name of ['show', 'click', 'close', 'error'])
                    n.addEventListener(name, () => events.push(name + id));
            };
            Notification.requestPermission().then(value => window.permissionResult = value);");
        await WaitForPage(core, "window.permissionResult === 'granted'", "Synthetic notification permission not granted");
        Check((await bridge.StatusAsync(core.Profile)).Contains("サイトの通知権限　許可"), "Notification permission diagnostics");
        await VerifyUnread(bridge, tab, other);
        int submitted = bridge.Submitted;
        await core.ExecuteScriptAsync("sendNotice(1)");
        await WaitForPage(core, "events.includes('show1')", "First notification did not report show");
        string oldId = bridge.LastId;
        Check(bridge.ActiveCount == 1 && !String.IsNullOrEmpty(oldId), "Missing active notification");
        await core.ExecuteScriptAsync("sendNotice(2)");
        await WaitForPage(core, "events.includes('show2') && events.includes('close1')", "Replacement did not show and retire the old notification");
        Check(bridge.ActiveCount == 1 && bridge.LastId != oldId, "Same tag did not replace the notification");
        bridge.Clicked(oldId);
        Check(bridge.ActiveCount == 1, "Stale click removed the replacement");
        await core.ExecuteScriptAsync("notices[2].close()");
        for (int i = 0; i < 100 && bridge.ActiveCount != 0; i++) await Task.Delay(50);
        Check(bridge.ActiveCount == 0, "Page close did not remove the notification");
        Program.Log("verify-tag-replacement-and-close");

        await core.ExecuteScriptAsync("sendNotice(3)");
        await WaitForPage(core, "events.includes('show3')", "Third notification did not report show");
        Check(bridge.Received == 3 && bridge.Submitted == submitted + 3, "Web notification totals differ");
        string id = bridge.LastId;
        Call(first, "DetachTab", other, new Point(first.Left + 300, first.Top + 180));
        var second = other.Owner;
        TransferTo(tab, second, 0);
        Check(second != first && tab.Owner == second, "Notification source did not move");
        second.SelectTab(other);
        await Task.Yield(); // Let the detached form process its queued initial Shown event.
        first.Hide(); second.Hide();
        await Task.Delay(150);
        Check(!first.Visible && !second.Visible, "Windows did not remain hidden before activation test");
        int previousClicks = bridge.Clicks;
        WindowsToasts.Activate("Asanize.Desktop", id); // Production callbacks must not reach the harness.
        await Task.Delay(150);
        Check(bridge.Clicks == previousClicks && !first.Visible && !second.Visible, "Wrong app ID activated a notification");
        WindowsToasts.Activate("Asanize.Desktop.Test", id);
        WindowsToasts.Activate("Asanize.Desktop.Test", id); // A duplicate COM/WinRT callback should be ignored.
        await WaitForPage(core, "events.includes('click3')", "No click event after transfer");
        Check(bridge.Clicks == previousClicks + 1 && second.Visible && !first.Visible && tab.View.Visible && !other.View.Visible,
            "Click did not reveal the current owner and tab exactly once");
        Check(await core.ExecuteScriptAsync("events.filter(e => e.startsWith('click') || e.startsWith('error')).join(',') === 'click3'") == "true",
            "Stale, duplicate or failed notification");
        Program.Log("verify-simulated-click-after-transfer");
        await VerifyInboxStories(bridge, tab, inbox);
        int before = bridge.StorySubmitted;
        var notice = new ApiNotice { Workspace = "123", Id = "api-fixture", Title = "API test", Body = "Synthetic API notification" };
        bridge.DeliverApi(notice);
        bridge.DeliverApi(notice);
        Check(bridge.StorySubmitted == before + 1, "API toast delivery and deduplication");
        bridge.Clicked(bridge.LastId);
    }

    static async Task PrepareInboxPage(CoreWebView2 core, string inbox)
    {
        Check(Program.TestMode && core.Source.StartsWith("https://tests.asanize.invalid/", StringComparison.Ordinal),
            "Inbox fixture must run on the local virtual host");
        Check(await core.ExecuteScriptAsync(@"
            (() => {
                history.pushState(null, '', '/1/123/inbox/456');
                const feed = document.createElement('div');
                feed.className = 'InboxFeed';
                document.body.prepend(feed);
                window.addStory = (href, stamp = '') => {
                    const row = document.createElement('div');
                    row.className = 'InboxFeed-thread';
                    row.innerHTML = '<a class=""InboxLinkifiedThreadTitle-link"">Test title</a>' +
                        '<div class=""InboxStory"">' +
                        '<div class=""InboxStoryStructure-content"">User mentioned you</div>' +
                        '<div class=""InboxStoryStructure-richText""></div>' +
                        '<span class=""InboxStoryStructure-timestamp""></span></div>';
                    row.querySelector('a').href = href;
                    row.querySelector('.InboxStoryStructure-timestamp').textContent = stamp;
                    row.querySelector('.InboxStoryStructure-richText').textContent =
                        'Quoted & emoji text ""Hi"" <ok> | 50%; \u65e5\u672c\u8a9e \ud83d\ude03';
                    feed.prepend(row);
                };
                return true;
            })()") == "true", "Unable to prepare the synthetic inbox");
        for (int i = 0; i < 100 && core.Source != inbox; ++i) await Task.Delay(20);
        Check(core.Source == inbox, "Synthetic inbox did not update its URL");
    }

    static async Task VerifyHiddenReader(BrowserTab tab, string inbox)
    {
        Check(Program.TestMode && inbox == "https://tests.asanize.invalid/1/123/inbox/456", "Fixture URL");
        string folder = Directory.CreateDirectory(Path.Combine(Program.PayloadDirectory,"1","123","inbox")).FullName;
        File.WriteAllText(Path.Combine(folder,"456"), "fixture");
        var core = tab.View.CoreWebView2;
        await core.ExecuteScriptAsync("history.replaceState(null,'','/1/123/task/1');document.body.insertAdjacentHTML('afterbegin','<nav id=fixtureNav><a href=/1/123/inbox/456>Inbox</a></nav>')");
        Check(await InboxReader.LinkAsync(tab) == inbox, "Inbox navigation discovery");
        var scopedPaths = new StoragePaths(Path.Combine(Program.PayloadDirectory,"TestSettings"), "Fixture",
            notificationWorkspaceId: "123");
        using (var scoped = new NotificationBridge(scopedPaths, t => { })) {
            scoped.ObserveTitle(tab, "Test title");
            Check(scoped.FindTab("123") == tab, "Selected workspace was not tracked");
            await core.ExecuteScriptAsync("history.replaceState(null,'','/1/1234/inbox/456')");
            scoped.ObserveTitle(tab, "Test title");
            Check(scoped.FindTab("123") == null && scoped.FindTab("1234") == null, "Reader tracked excluded workspace");
            await core.ExecuteScriptAsync("history.replaceState(null,'','/tabs.html')");
            scoped.ObserveTitle(tab, "Test title");
            Check(scoped.FindTab("") == null, "Reader tracked unknown workspace");
            await core.ExecuteScriptAsync("history.replaceState(null,'','/1/123/task/1')");
        }
        var received = new List<string>();
        using (var reader = new InboxReader(() => tab, (t,url,row) => received.Add(row.Key))) {
            var field = typeof(InboxReader).GetField("reader", Private);
            Microsoft.Web.WebView2.WinForms.WebView2 view = null;
            for (int i=0; i<100; i++) {
                view = (Microsoft.Web.WebView2.WinForms.WebView2)field.GetValue(reader);
                if (view != null && view.CoreWebView2 != null && view.CoreWebView2.Source == inbox &&
                    await view.CoreWebView2.ExecuteScriptAsync("!!document.body") == "true") break;
                await Task.Delay(50);
            }
            Check(view != null && !view.Visible && view.CoreWebView2.Source == inbox, "Hidden inbox navigation " + reader.Status);
            await PrepareInboxPage(view.CoreWebView2, inbox);
            const string path = "/1/123/inbox/456/item/17/story/";
            await view.CoreWebView2.ExecuteScriptAsync("addStory('" + path + "111')");
            for (int i=0; i<80 && !reader.Ready; i++) await Task.Delay(50);
            Check(reader.Ready && received.Count==0, "Hidden inbox baseline " + reader.Status);
            await view.CoreWebView2.ExecuteScriptAsync("document.title='● Test';addStory('" + path + "112')");
            for (int i=0; i<80 && received.Count==0; i++) await Task.Delay(50);
            Check(received.Single()==path+"112", "Hidden inbox new message");
            var hidden = view.CoreWebView2;
            const string mention = "タスク名変更時にコメント投稿 さんがあなたをメンションしました";
            await hidden.ExecuteScriptAsync(@"document.querySelector('.InboxFeed').innerHTML =
                '<div class=InboxCompactThreadBaseV2><div class=InboxCompactThreadBaseV2-objectTitle>aa</div>' +
                '<div class=InboxCompactThreadBaseV2-activityName>" + mention + "。</div>' +" +
                "'<div class=InboxCompactThreadBaseV2-activitySummary>" + mention + " +1 Activities</div></div>'");
            Check((await InboxReader.ReadAsync(hidden,inbox)).Single().Body == mention + "。",
                "Duplicate mention with activity counter");
            await hidden.ExecuteScriptAsync("document.querySelector('.InboxCompactThreadBaseV2-activitySummary').textContent='別のコメント'");
            Check((await InboxReader.ReadAsync(hidden,inbox)).Single().Body == mention + "。\n別のコメント",
                "Distinct comment was lost");
        }
        await core.ExecuteScriptAsync("fixtureNav.remove();history.replaceState(null,'','/tabs.html')");
        Program.Log("verify-hidden-inbox-baseline-and-arrival");
    }

    static async Task VerifyInboxStories(NotificationBridge bridge, BrowserTab tab, string inbox)
    {
        const string prefix = "/1/123/inbox/456/item/17/story/";
        const string initial = prefix + "19";
        var core = tab.View.CoreWebView2;
        await PrepareInboxPage(core, inbox);
        Check(InboxReader.ValidStory(inbox, initial), "Valid inbox story was rejected");
        foreach (string path in new[] {
            "https://other.invalid" + initial, initial.Replace("/123/", "/124/"),
            initial.Replace("/456/", "/457/"), initial.Replace("/17/", "/bad/"),
            prefix, prefix + "not-a-number", initial + "/extra", initial + "?q=1", initial + "#fragment"
        }) {
            Check(!InboxReader.ValidStory(inbox, path), "Invalid story passed URL validation");
            // Only the constant test URLs above are used to construct these synthetic links.
            await core.ExecuteScriptAsync("addStory('" + path + "')");
        }
        Check((await InboxReader.ReadAsync(core, inbox)).Count == 0, "Invalid links entered the inbox snapshot");
        await core.ExecuteScriptAsync("addStory('" + initial + "'); addStory('" + initial + "')");
        var baseline = await InboxReader.ReadAsync(core, inbox);
        Check(baseline.Count == 1 && baseline[0].Path == initial && baseline[0].Title == "Test title" && !baseline[0].Recent,
            "Repeated paths were not collapsed or the wrong story was read");
        Check(baseline[0].Body.Contains("User mentioned you") &&
            baseline[0].Body.Contains("Quoted & emoji text \"Hi\" <ok> | 50%; \u65e5\u672c\u8a9e \ud83d\ude03"),
            "Inbox message text did not survive the WebView2 round trip");
        Check((await InboxReader.ReadAsync(core, inbox.Replace("/456", "/457"))).Count == 0,
            "A mismatched inbox returned another user's rows");
        var delta = new InboxDelta();
        Check(delta.Observe(baseline.Select(m => m.Path).ToList()).Count == 0, "Baseline produced a notification");

        await tab.Owner.OpenHome();
        var peer = Tabs(tab.Owner).Last();
        Check(peer != tab, "Missing second inbox tab");
        await Ready(peer);
        var otherCore = peer.View.CoreWebView2;
        await PrepareInboxPage(otherCore, inbox);
        await otherCore.ExecuteScriptAsync("addStory('" + initial + "')");
        int before = bridge.StorySubmitted;
        int active = bridge.ActiveCount;
        var ids = new List<string>();
        foreach (string path in new[] { prefix + "21", prefix + "20" }) {
            await core.ExecuteScriptAsync("addStory('" + path + "', 'just now')");
            await otherCore.ExecuteScriptAsync("addStory('" + path + "', '\u6570\u79d2\u524d')");
            var rows = await InboxReader.ReadAsync(core, inbox);
            var mirror = await InboxReader.ReadAsync(otherCore, inbox);
            Check(rows.Count == ids.Count + 2 && rows[0].Path == path && rows[0].Title == baseline[0].Title && rows[0].Recent,
                "A new story with the same title was lost");
            Check(delta.Observe(rows.Select(m => m.Path).ToList()).SequenceEqual(new[] { path }),
                "New inbox story was not identified exactly once");
            Check(mirror.Count == rows.Count && mirror[0].Path == path && mirror[0].Recent &&
                delta.Observe(mirror.Select(m => m.Path).ToList()).Count == 0, "Second tab duplicated an inbox story");
            bridge.Privacy = ids.Count == 1;
            bridge.DeliverStory(tab, inbox, rows[0]);
            string payload = ((WindowsToasts)typeof(NotificationBridge).GetField("windows", Private).GetValue(bridge)).TestPayload;
            Check(bridge.Privacy ? (payload.Contains("新しい通知があります。") && !payload.Contains("Test title") && !payload.Contains("mentioned") && !payload.Contains("Quoted")) :
                (payload.Contains("Test title") && payload.Contains("mentioned")), "Notification privacy payload mismatch");
            bridge.Privacy = false;
            Check(bridge.StorySubmitted == before + ids.Count + 1 && !String.IsNullOrEmpty(bridge.LastId) &&
                !ids.Contains(bridge.LastId), "Each story needs a distinct Windows notification");
            ids.Add(bridge.LastId);
        }
        await Task.Delay(150);
        Check(bridge.ActiveCount == active + ids.Count, "Story notifications disappeared before activation");
        int clicks = bridge.Clicks;
        foreach (string id in ids) bridge.Clicked(id); // Direct callbacks, no physical click.
        Check(bridge.Clicks == clicks + ids.Count && bridge.ActiveCount == active, "Story click routing failed");
        // Compact Asana feeds use DIVs and expose no story URL. Never navigate to a
        // synthesized story or send a notification for a pre-existing row.
        await core.ExecuteScriptAsync(@"(()=>{
            const feed=document.querySelector('.InboxFeed');
            feed.replaceChildren();
            window.addCompact=(summary)=>{
                const row=document.createElement('div');
                row.className='InboxCompactThreadBase';
                row.innerHTML='<span class=InboxCompactThreadBase-title>Compact test</span>'+
                  '<div class=InboxCompactThreadBase-activityName>Comment</div>'+
                  '<div class=InboxCompactThreadBase-story></div>'+
                  '<div class=InboxCompactThreadBase-timestamp>just now</div>';
                row.querySelector('.InboxCompactThreadBase-story').textContent=summary;
                feed.prepend(row);
            };
            addCompact('previous');
        })()");
        var compact=new InboxDelta();
        var oldRows=await InboxReader.ReadAsync(core,inbox);
        Check(oldRows.Count==1 && oldRows[0].Path==null && oldRows[0].Key!=null &&
            compact.Observe(oldRows.Select(m=>m.Key).ToList()).Count==0,"Compact baseline");
        await core.ExecuteScriptAsync("document.querySelector('.InboxCompactThreadBase-timestamp').textContent='1 min ago';addCompact('new arrival')");
        var arrivals=await InboxReader.ReadAsync(core,inbox);
        Check(arrivals.Count==2 && arrivals[0].Body.Contains("new arrival") && arrivals[0].Recent &&
            compact.Observe(arrivals.Select(m=>m.Key).ToList()).SequenceEqual(new[]{arrivals[0].Key}) &&
            compact.Observe(arrivals.Select(m=>m.Key).ToList()).Count==0,"Compact delta and timestamp changes");
        int prior=bridge.StorySubmitted;
        bridge.DeliverStory(tab,inbox.Replace("/456","/457"),arrivals[0]);
        Check(bridge.StorySubmitted==prior,"Compact notification from wrong feed");
        bridge.DeliverStory(tab,inbox,arrivals[0]);
        bridge.DeliverStory(tab,inbox,arrivals[0]);
        Check(bridge.StorySubmitted==prior+1,"Missing or duplicate compact notification");
        bridge.Clicked(bridge.LastId);
        await core.ExecuteScriptAsync(@"document.querySelector('.InboxCompactThreadBase-title').innerHTML=
            '<a href=""https://other.invalid/1/123/inbox/456/item/17/story/123"">Invalid</a>'");
        Check((await InboxReader.ReadAsync(core,inbox)).Count==1,"Bad link treated as compact row");
        Program.Log("verify-synthetic-inbox-stories-and-linkless-compact-feed");
    }

    static async Task VerifyOAuth(CoreWebView2 core)
    {
        var flow = new OAuthRequest("123");
        var args = System.Web.HttpUtility.ParseQueryString(new Uri(flow.Url).Query);
        using (var sha = System.Security.Cryptography.SHA256.Create()) {
            var challenge = Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.ASCII.GetBytes(flow.Verifier)))
                .TrimEnd('=').Replace('+','-').Replace('/','_');
            Check(args["code_challenge"] == challenge && args["code_challenge_method"] == "S256" &&
                args["redirect_uri"] == OAuthRequest.Redirect && args["state"] == flow.State &&
                flow.State != new OAuthRequest("123").State && !flow.Url.Contains(flow.Verifier), "OAuth request");
        }
        string endpoint = AsanaApi.Root + "/-/oauth_authorize";
        string suffix = "?code=test-code&state=" + flow.State;
        Check(flow.Callback(new Uri(endpoint + suffix)) == "test-code" &&
            flow.Callback(new Uri(OAuthRequest.Redirect + suffix)) == "test-code", "OAuth callback");
        foreach (string address in new [] { "http://app.asana.com/-/oauth_code", "https://app.asana.com.attacker.invalid/-/oauth_code",
            "https://app.asana.com/1/123/task/456", "https://user@app.asana.com/-/oauth_code", "https://app.asana.com:404/-/oauth_code" })
            Check(flow.Callback(new Uri(address + suffix)) == null, "OAuth untrusted origin or path");
        foreach (string query in new [] { "?code=test-code", "?code=test-code&state=wrong", "?error=access_denied", suffix+"&code=second-code" }) {
            try { flow.Callback(new Uri(endpoint + query)); throw new Exception("OAuth callback accepted"); }
            catch (ApiFailure) { }
        }
        Check(Program.TestMode && core.Source.StartsWith("https://tests.asanize.invalid/"), "OAuth fixture origin");
        string script;
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("oauth.js"))
        using (var reader = new StreamReader(stream)) script = reader.ReadToEnd();
        script = script.Replace("https://app.asana.com","https://tests.asanize.invalid").Replace("location.pathname","'/-/oauth_authorize'");
        foreach (var pair in new [] {
            new [] { "Authorization code <input type=password value=not-a-code>", "" },
            new [] { "認可コード <input readonly value=fixture-code>", "code:fixture-code" },
            new [] { "Authorization code <pre>test-oob-code</pre>", "code:test-oob-code" },
            new [] { "Authorization code <code>first-code</code><code>second-code</code>", "manual" },
            new [] { "access_denied", "denied" }, new [] { "forbidden_scopes", "failed" }
        }) {
            var result = await core.ExecuteScriptAsync("(() => {const old=document.body; const temp=document.createElement('body');"+
                "temp.innerHTML='"+pair[0]+"'; document.body=temp; try { return (function(){return " +
                script.Substring(script.IndexOf("(() =>", StringComparison.Ordinal)) + "})(); } finally {document.body=old;} })()");
            Check(result == "\"" + pair[1] + "\"", "OAuth OOB fixture: " + pair[1]);
        }
    }

    static async Task Verify(AppSession session)
    {
        InboxDeltaTests.Verify();
        ApiFeedTests.Run();
        VerifyTrayBadge(session.Icon);
        var first = session.Windows.Single();
        Program.Log("verify-start");
        for (int i=0; Tabs(first).Count == 0 && i<500; i++) await Task.Delay(20);
        Check(Tabs(first).Count > 0, "No initial tab after initialization wait");
        await Ready(Tabs(first)[0]); Program.Log("verify-initial-ready");
        await VerifyHiddenReader(Tabs(first)[0], "https://tests.asanize.invalid/1/123/inbox/456");
        await AsanaApiTests.Run(session);
        await VerifyOAuth(Tabs(first)[0].View.CoreWebView2);
        LocalDataTests.Run();
        await TabLayoutTests.Verify(first);
        await FeatureTests.Verify(first, session);
        await first.OpenHome(); await first.OpenHome();
        Program.Log("verify-three count=" + Tabs(first).Count);
        var tab = Tabs(first)[1]; await Ready(tab); await Ready(Tabs(first)[2]);
        var view = tab.View; var core = view.CoreWebView2;
        int navigations = 0; core.NavigationStarting += delegate { navigations++; };
        await core.ExecuteScriptAsync("document.querySelector('input').value='round-trip-123'; window.scrollTo(0,400)");
        string scroll = await core.ExecuteScriptAsync("window.scrollY");
        Call(first, "DetachTab", tab, new Point(first.Left+300, first.Top+180));
        var second = tab.Owner;
        Check(second != first && session.Windows.Count == 2, "Detach failed");
        await second.OpenHome(); await Ready(Tabs(second).Last());
        TransferTo(tab, first, 1);
        Check(tab.Owner == first && Tabs(first)[1] == tab && Tabs(second).Count == 1, "Existing-window insertion failed");
        Check(view == tab.View && core == tab.View.CoreWebView2, "Browser recreated");
        Check(await core.ExecuteScriptAsync("document.querySelector('input').value") == "\"round-trip-123\"", "Input lost");
        Check(await core.ExecuteScriptAsync("window.scrollY") == scroll, "Scroll lost");
        TransferTo(tab, second, 0);
        Check(Tabs(second)[0] == tab && Tabs(first).Count == 2, "Reverse transfer failed");
        var other = Tabs(second)[1]; TransferTo(other, first, 0);
        TransferTo(tab, first, Tabs(first).Count);
        Check(session.Windows.Count == 1 && second.IsDisposed, "Empty source remained");
        Check(Tabs(first).Last() == tab && navigations == 0, "Order or navigation changed");
        session.Data.Settings.backgroundNotifications = false;
        Check(session.Notifications.AllowDelivery(), "Foreground notification incorrectly suppressed");
        first.Hide();
        Check(!session.Notifications.TestWindowsNotification(), "Background notification leaked while hidden");
        session.Data.Settings.backgroundNotifications = true;
        Check(session.Notifications.AllowDelivery(), "Default background delivery lost");
        Check(session.DropWindow(first.PointToScreen(new Point(30,50))) == null, "Hidden target accepted");
        first.Reveal();
        using (var cover = new Form { TopMost = true, StartPosition = FormStartPosition.Manual, Bounds = first.Bounds, Text = "Integration test cover" }) {
            cover.Show(); cover.BringToFront();
            Check(session.DropWindow(Tabs(first)[0].Header.PointToScreen(new Point(20,16))) == null, "Covered target accepted");
        }
        if (VerifyNotifications) await VerifyWebNotifications(session.Notifications, tab, other);
    }
}
