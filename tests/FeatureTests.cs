using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.WinForms;

internal static class FeatureTests
{
    static void Check(bool condition, string label) { TransferTests.Check(condition, label); }

    static async Task WaitFor(WebView2 hub, string script, string label)
    {
        for (int attempt = 0; attempt < 80; ++attempt) {
            if (await hub.CoreWebView2.ExecuteScriptAsync("!!(" + script + ")") == "true") return;
            await Task.Delay(40);
        }
        Check(false, label);
    }

    static async Task<WebView2> WaitForPopup(BrowserForm form, FieldInfo field)
    {
        for (int i=0; i<100; i++) {
            await Task.Delay(70);
            var hub = (WebView2)field.GetValue(form);
            if (hub!=null && hub.Visible && hub.CoreWebView2!=null) return hub;
        }
        throw new Exception("Dash popup failed to open");
    }

    static async Task VerifyAutomaticChecks()
    {
        string folder = System.IO.Path.Combine(Program.PayloadDirectory, "update-fixture");
        System.IO.Directory.CreateDirectory(folder);
        string build = System.IO.Path.Combine(folder, "build-info.json");
        int calls = 0;
        try {
            using (var checks = new ReleaseChecks(folder, v => calls++)) {
                var timer = (System.Windows.Forms.Timer)typeof(ReleaseChecks)
                    .GetField("timer",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(checks);
                Check(!timer.Enabled && timer.Interval == 3600000, "Default auto-check timer");
                System.IO.File.WriteAllText(build, "{\"version\":\"4.0.0\"}");
                await checks.Check();
                Check(calls == 0 && checks.Result.Contains("4.0.0"), "Manual check must not notify");
                timer.Interval = 100; // accelerate only the isolated test timer
                checks.Enable(true);
                await checks.Check();
                Check(calls == 1, "Missing first auto-check");
                await Task.Delay(250);
                Check(calls == 1, "Repeated alert");
                System.IO.File.WriteAllText(build, "{\"version\":\"4.1.0\"}");
                for (int i=0; i<30 && calls<2; ++i) await Task.Delay(50);
                Check(calls == 2, "Periodic update not detected");
                checks.Enable(false);
                Check(!timer.Enabled, "Timer still active");
            }
        } finally { System.IO.File.Delete(build); }
    }

    static async Task VerifyInboxSwitches(WebView2 hub, AppSession session)
    {
        Check(Program.TestMode,"Inbox test requires isolated settings");
        var directory = StoragePaths.Open().Settings;
        var core = hub.CoreWebView2;
        var bridge = session.Notifications;
        var confirm = bridge.ConfirmEnable;
        int confirmations = 0;
        bool approve = false;
        bridge.ConfirmEnable = (owner, message) => { confirmations++; return approve; };
        try {
            await WaitFor(hub,"data.inbox.stories && data.settings.markReadOnClick","Notification defaults");
            await core.ExecuteScriptAsync("document.querySelector('[data-setting=markReadOnClick]').click()");
            await WaitFor(hub,"!pending && !data.settings.markReadOnClick","Read option off");
            Check(!bridge.MarkReadOnClick && !new LocalData(StoragePaths.Open()).Settings.markReadOnClick,"Saved click option");
            await core.ExecuteScriptAsync("document.querySelector('[data-setting=markReadOnClick]').click()");
            await WaitFor(hub,"!pending && data.settings.markReadOnClick","Read option on");
            await core.ExecuteScriptAsync("document.querySelector('[data-setting=stories]').click()");
            await WaitFor(hub,"!pending && !data.inbox.stories","Disable default subscription");
            Check(System.IO.File.Exists(System.IO.Path.Combine(directory,"notify-stories.disabled")),"Missing explicit opt-out");
            foreach (var id in new[] { "stories", "unread" }) {
                string file = System.IO.Path.Combine(directory, "notify-" + id + ".enabled");
                string control = "document.querySelector('[data-setting="+id+"]')";
                string value = "!pending && " + control + ".getAttribute('aria-checked')===";
                await WaitFor(hub,value+"'false'","New subscription not initially off");
                Check(!System.IO.File.Exists(file),"Unexpected saved subscription");

                approve=false;
                await core.ExecuteScriptAsync(control + ".click()");
                await WaitFor(hub,value+"'false'","Cancelled activation changed control");
                Check(!System.IO.File.Exists(file),"Cancelled activation persisted");
                approve=true;
                await core.ExecuteScriptAsync(control + ".click()");
                await WaitFor(hub,value+"'true'","Privacy switch failed to enable");
                Check(System.IO.File.ReadAllText(file)=="1","Settings to disk");
                await core.ExecuteScriptAsync(control + ".click()");
                await WaitFor(hub,value+"'false'","Privacy switch failed to disable");
                Check(!System.IO.File.Exists(file),"Settings disable did not persist");
            }
            Check(confirmations==4,"Enable confirmation missing or disabling asked unexpectedly");
            const string unread = "document.querySelector('[data-setting=unread]')";
            const string stories = "document.querySelector('[data-setting=stories]')";
            const string active = "!pending && data.inbox.unread && !data.inbox.stories && !" + unread +
                ".disabled && " + unread + ".getAttribute('aria-checked')==='true'";
            const string paused = "!pending && data.inbox.unread && data.inbox.stories && " + unread +
                ".disabled && " + unread + ".getAttribute('aria-checked')==='false' && " + unread +
                ".closest('.setting').textContent.includes('一時停止')";
            await core.ExecuteScriptAsync(unread + ".click()");
            await WaitFor(hub, active, "Unread preference not set");
            approve=false;
            await core.ExecuteScriptAsync(stories + ".click()");
            await WaitFor(hub, active, "Cancelled API activation suppressed unread notices");
            approve=true;
            await core.ExecuteScriptAsync(stories + ".click()");
            await WaitFor(hub, paused, "API activation must pause unread notices");
            await core.ExecuteScriptAsync(unread + ".click();nav.querySelector('[data-page=privacy]').click();" +
                "nav.querySelector('[data-page=notifications]').click()");
            await WaitFor(hub, paused, "Reopened notification settings lost suspended switch state");
            Check(bridge.UnreadEnabled && !bridge.UnreadActive &&
                System.IO.File.Exists(System.IO.Path.Combine(directory,"notify-unread.enabled")),
                "API activation overwrote the saved unread preference");
            // A change initiated outside this settings page must also refresh the dependent switch.
            bridge.SetInboxOption("stories",false,null);
            await WaitFor(hub, active, "Native API deactivation failed to restore the saved preference");
            Check(bridge.UnreadActive, "Unread notices did not resume");
            await core.ExecuteScriptAsync(unread + ".click()");
            await WaitFor(hub, "!pending && !data.inbox.unread", "Unread preference cleanup");
            Program.Log("verify-api-suspends-and-restores-unread-switch");
            string blocked = System.IO.Path.Combine(directory,"notify-stories.enabled");
            System.IO.Directory.CreateDirectory(blocked);
            try {
                await core.ExecuteScriptAsync("document.querySelector('[data-setting=stories]').click()");
                await WaitFor(hub,"!pending && !byId('alert').hidden && !data.inbox.stories && !data.inbox.unread",
                    "Failed save must keep the previous state");
            } finally { System.IO.Directory.Delete(blocked); }
            Program.Log("verify-inbox-switch-confirm-cancel-persistence-failure");
        } finally { bridge.ConfirmEnable = confirm; }
    }

    static async Task VerifyOAuthOverlay(WebView2 hub, AppSession session)
    {
        var owner = (BrowserForm)hub.FindForm();
        int forms = System.Windows.Forms.Application.OpenForms.Count;
        var prompt = OAuthWindow.Prompt(owner, await session.EnvironmentAsync(), new OAuthRequest("123"),
            System.Threading.CancellationToken.None);
        for (int i=0; i<150 && !owner.OAuthVisible && !prompt.IsCompleted; i++) await Task.Delay(40);
        if (prompt.IsCompleted) await prompt;
        var overlay = owner.Controls.OfType<OAuthWindow>().Single();
        TabLayoutTests.CheckCaption(owner, true);
        Check(owner.OAuthVisible && overlay.Visible && !hub.Enabled && hub.Visible &&
            owner.Controls.GetChildIndex(overlay)<owner.Controls.GetChildIndex(hub) &&
            overlay.Bounds==owner.OverlayBounds && hub.Bounds==owner.OverlayBounds &&
            forms==System.Windows.Forms.Application.OpenForms.Count, "OAuth must cover settings in the same window");
        Check(Math.Abs(overlay.Card.Left*2+overlay.Card.Width-overlay.Width)<=1 &&
            Math.Abs(overlay.Card.Top*2+overlay.Card.Height-overlay.Height)<=1, "OAuth popup not centered");
        using (var expected = session.Icon.ToBitmap()) {
            var actual = (System.Drawing.Bitmap)overlay.AppIcon.Image;
            Check(overlay.AppIcon.Visible && actual.Size==expected.Size, "OAuth popup icon hidden or wrong size");
            for (int y=0; y<expected.Height; y++)
                for (int x=0; x<expected.Width; x++)
                    Check(actual.GetPixel(x,y)==expected.GetPixel(x,y), "OAuth popup icon differs from EXE");
        }
        var auth = overlay.Card.Controls.OfType<WebView2>().Single();
        Check(auth.CoreWebView2.Source.StartsWith("https://tests.petal.invalid/") &&
            await auth.CoreWebView2.ExecuteScriptAsync("!window.__petalPageTools && !window.data")=="true",
            "OAuth WebView must be separate from settings and page tools");
        await auth.CoreWebView2.ExecuteScriptAsync("window.chrome.webview.postMessage('petal.oauth.action')");
        for (int i=0; i<20 && owner.OAuthVisible; i++) await Task.Delay(30);
        Check(!owner.OAuthVisible && hub.Enabled && !prompt.IsCompleted, "OAuth did not hide after interaction");
        for (int i=0; i<80 && !owner.OAuthVisible; i++) await Task.Delay(40);
        Check(owner.OAuthVisible && overlay.Visible, "Additional OAuth step did not reopen in place");
        overlay.CloseButton.PerformClick();
        Check(await prompt==null && !owner.OAuthVisible && overlay.IsDisposed && hub.Enabled &&
            !owner.Controls.OfType<OAuthWindow>().Any() && owner.OAuthBackdrop==null,
            "OAuth popup close lost settings or left modal state behind");
        await WaitFor(hub, "current==='notifications' && !!byId('api-test')", "Settings page changed after OAuth");
        var retry = OAuthWindow.Prompt(owner, await session.EnvironmentAsync(), new OAuthRequest("123"),
            System.Threading.CancellationToken.None);
        for (int i=0; i<150 && !owner.OAuthVisible && !retry.IsCompleted; i++) await Task.Delay(40);
        Check(owner.OAuthVisible, "Second OAuth popup missing");
        owner.Close();
        Check(await retry==null && !owner.Visible && !owner.IsDisposed && !owner.OAuthVisible && hub.Enabled,
            "Closing the app during OAuth must cancel it and keep the window in the tray");
        owner.Reveal();
        await WaitFor(hub, "current==='notifications' && !!byId('api-test')", "Settings lost after tray restore");
        Program.Log("verify-oauth-overlay-icon-hide-restore-cancel");
    }

    static async Task VerifyApiPanel(WebView2 hub)
    {
        Check(Program.TestMode, "API settings must run in test mode");
        var core = hub.CoreWebView2;
        await WaitFor(hub, @"document.querySelector('[data-setting=stories]').getAttribute('aria-label')==='API経由で通知取得' &&
            byId('api-status').textContent.length>0 && !byId('api-status').textContent.includes('確認中…')",
            "Missing API notification switch or initial status");
        Check(await core.ExecuteScriptAsync(@"(()=>{
            const status=byId('api-status');
            function verify(state,text) {
                showStatus(status,{state,status:text});
                const label=status.querySelector('strong'), svg=label.querySelector('svg');
                const color=getComputedStyle(label).color;
                const [red,green]=color.match(/\d+/g).map(Number);
                return status.textContent==='ステータス：'+text && getComputedStyle(svg).color===color &&
                    (state==='online'?green>red:red>green);
            }
            return verify('error','接続エラー') && verify('online','オンライン');
        })()")=="true","API status colors, labels and icons");
        await CaptureSettings(hub,"notifications");
        await core.ExecuteScriptAsync("byId('api-status').textContent='fixture';byId('api-test').click()");
        await WaitFor(hub, @"!byId('api-test').disabled && byId('api-result').textContent.length>0 &&
            !byId('notice').open && !pending && byId('alert').hidden",
            "Account check must return an inline result");
        await core.ExecuteScriptAsync("byId('api-status').textContent='fixture'");
        await WaitFor(hub, "byId('api-status').textContent!='fixture' && byId('api-result').textContent.length>0",
            "Live status update lost account result");
        await core.ExecuteScriptAsync("byId('api-disconnect').click();byId('stay').click()");
        await WaitFor(hub, "!ask.open && byId('api-result').textContent.length>0", "Disconnect cancellation");
        await core.ExecuteScriptAsync("nav.querySelector('[data-page=privacy]').click();nav.querySelector('[data-page=notifications]').click()");
        await WaitFor(hub, "!byId('api-result').textContent && !byId('api-retry').disabled", "Account details survived page change");
        Program.Log("verify-hub-api-status-account-test");
    }

    static async Task VerifyPageSettings(BrowserForm form, WebView2 view)
    {
        var field = typeof(BrowserForm).GetField("hubView",BindingFlags.NonPublic|BindingFlags.Instance);
        var core = view.CoreWebView2;
        await WaitFor(view,"!!window.__petalGuards","Page guards missing");
        var result = await core.ExecuteScriptAsync(System.IO.File.ReadAllText(System.IO.Path.Combine(Program.PayloadDirectory,"guards.js")));
        Check(result=="\"ok\"","Operation confirmation: "+result);
        await core.ExecuteScriptAsync(System.IO.File.ReadAllText(System.IO.Path.Combine(Program.PayloadDirectory,"menu.js")));
        await WaitFor(view,"window.petalMenus?.ready()","Asana settings entry placement or duplicate");
        Check(await core.ExecuteScriptAsync("petalMenus.labels()")=="true","Asana notification labels or unintended text change");
        foreach (var item in new[]{"account","hacks"}) {
            await core.ExecuteScriptAsync("petalMenus."+item+".click()");
            var hub = await WaitForPopup(form,field);
            await WaitFor(view,"petalMenus.closed('"+item+"')","Asana menu remained open: "+item);
            await WaitFor(hub,"current==='settings' && !panel.hidden","Asana menu did not open Petal settings");
            await WaitFor(hub,@"!motion() || (getComputedStyle(panel).animationDelay.split(',').every(t=>parseFloat(t)===.2)
                && parseFloat(getComputedStyle(byId('backdrop')).animationDuration)===.2)","Blur and popup timing");
            await hub.CoreWebView2.ExecuteScriptAsync("byId('close').click()");
            await WaitClosed(form,field);
        }
        await core.ExecuteScriptAsync("petalMenus.dispose()");
        Program.Log("verify-guards-and-asana-settings-entries");
    }

    static async Task VerifyNewSettings(WebView2 hub)
    {
        var core=hub.CoreWebView2;
        Check(await core.ExecuteScriptAsync(@"(()=>{
            const controls=[...page.querySelectorAll('.confirm-list .toggle')];
            const home=byId('homepage');
            home.value='https://app.asana.com.example.org/';
            home.dispatchEvent(new Event('change'));
            return controls.length===9 && controls.every(b=>b.ariaChecked==='false') &&
                !home.validity.valid && !pending && data.inbox.stories && data.settings.markReadOnClick;
        })()")=="true","Confirmation defaults or external homepage");
        await core.ExecuteScriptAsync("page.querySelector('[data-setting=confirmComplete]').click()");
        await WaitFor(hub,"!pending && data.settings.confirmComplete && !data.settings.confirmComment","Independent confirmation preference");
        await core.ExecuteScriptAsync("nav.querySelector('[data-page=appearance]').click();page.querySelector('[data-setting=detailCompletionOnly]').click()");
        await WaitFor(hub,"!pending && data.settings.detailCompletionOnly && page.querySelector('[data-setting=celebrationCount]').closest('.setting').hidden","Detail / count default");
        await core.ExecuteScriptAsync("page.querySelector('[data-setting=tripleCelebration]').click()");
        await WaitFor(hub,"!pending && data.settings.tripleCelebration && !page.querySelector('[data-setting=celebrationCount]').closest('.setting').hidden","Count visibility");
        Check(await core.ExecuteScriptAsync(@"(()=>{
            const count=page.querySelector('input[type=number][data-setting=celebrationCount]');
            if (!count || count.disabled || count.valueAsNumber!==5 || count.hasAttribute('max')) return false;
            for (const value of ['', '1', '2.5']) {
                count.value=value;
                count.dispatchEvent(new Event('change'));
                if (pending || count.valueAsNumber!==5) return false;
            }
            count.value='12';
            count.dispatchEvent(new Event('change'));
            return true;
        })()")=="true","Count must accept integers from 2 upwards");
        await WaitFor(hub,"!pending && data.settings.celebrationCount===12","Count change");
        var saved = new LocalData(StoragePaths.Open()).Settings;
        Check(saved.celebrationCount==12 && saved.confirmComplete && saved.detailCompletionOnly,"New settings not persisted");
        await core.ExecuteScriptAsync("page.querySelector('[data-setting=rocket]').scrollIntoView({block:'end'})");
        await CaptureSettings(hub,"appearance");
        await core.ExecuteScriptAsync("nav.querySelector('[data-page=notifications]').click();page.querySelector('[data-setting=stories]').click()");
        await WaitFor(hub,"!pending && !data.inbox.stories","Disable API before selective reset");
        Check(await core.ExecuteScriptAsync(@"(()=>{
            nav.querySelector('[data-page=settings]').click();
            byId('erase-data').click();
            if (!ask.open || !byId('proceed').disabled || document.activeElement!==byId('stay')) return false;
            byId('erase-confirm').value='削除';
            byId('erase-confirm').dispatchEvent(new Event('input'));
            if (byId('proceed').disabled) return false;
            byId('stay').click();
            byId('reset-settings').scrollIntoView({block:'center'});
            byId('reset-settings').click();
            if (!resetSheet.open || ask.open || document.activeElement!==byId('cancel-reset') ||
                [...resetSheet.querySelectorAll('[data-reset]')].map(b=>b.dataset.reset).join(',')!==
                'all,startup,confirmations,appearance,tabs,dash,comments,notifications,privacy') return false;
            byId('cancel-reset').click();
            if (resetSheet.open || pending) return false;
            byId('reset-settings').click();
            resetSheet.querySelector('[data-reset=all]').click();
            if (!ask.open || resetSheet.open || document.activeElement!==byId('stay')) return false;
            byId('stay').click();
            return !pending && !ask.open && data.settings.confirmComplete;
        })()")=="true","Cancel reset / erase");
        await core.ExecuteScriptAsync("byId('reset-settings').click()");
        await CaptureSettings(hub,"reset-options");
        await core.ExecuteScriptAsync("resetSheet.querySelector('[data-reset=confirmations]').click()");
        await WaitFor(hub,"ask.open && !pending && byId('ask-title').textContent.includes('操作の確認') && byId('erase-check').hidden","Reset target confirmation");
        await CaptureSettings(hub,"reset-confirm");
        await core.ExecuteScriptAsync("byId('proceed').click()");
        await WaitFor(hub,"!pending && byId('notice').open && !data.settings.confirmComplete && data.settings.detailCompletionOnly && data.settings.celebrationCount===12 && !data.inbox.stories","Reset only confirmations");
        Check(System.IO.File.Exists(System.IO.Path.Combine(StoragePaths.Open().Settings,"notify-stories.disabled")),"Unrelated reset enabled API");
        const string reset = "byId('dismiss-notice').click();byId('reset-settings').click();";
        await core.ExecuteScriptAsync(reset+"resetSheet.querySelector('[data-reset=notifications]').click();byId('proceed').click()");
        await WaitFor(hub,"!pending && byId('notice').open && data.inbox.stories && data.settings.detailCompletionOnly && data.settings.celebrationCount===12","Reset only notifications");
        await core.ExecuteScriptAsync(reset+"resetSheet.querySelector('[data-reset=all]').click();byId('proceed').click()");
        await WaitFor(hub,"!pending && byId('notice').open && !data.settings.confirmComplete && !data.settings.detailCompletionOnly && data.settings.celebrationCount===5 && data.inbox.stories","Reset all settings");
        await core.ExecuteScriptAsync("byId('dismiss-notice').click()");
        Program.Log("verify-confirmation-settings-appearance-reset");
    }

    static async Task VerifyHub(WebView2 hub, AppSession session)
    {
        Check(Program.TestMode && hub.CoreWebView2.Source == "about:blank", "Hub fixture not isolated");
        await VerifyAutomaticChecks();
        var core = hub.CoreWebView2;
        await WaitFor(hub, "[...document.querySelectorAll('#nav button')].map(b=>b.textContent).join(',')==='基本,外観,通知,プライバシー,Dash テンプレート,コメント定型文,Petal について'", "Navigation order");
        Check(await core.ExecuteScriptAsync("!Object.hasOwn(data,'history') && !Object.hasOwn(data.settings,'history')")=="true",
            "Browsing history was sent to the settings view");
        await VerifyNewSettings(hub);
        await VerifyHubPreferences(hub,session);
        await VerifyLibraryMotion(hub,"settings","comments");
        await core.ExecuteScriptAsync("document.querySelector('.group .btn').click()");
        await WaitFor(hub, "byId('transfer').open && byId('conflicts').hidden", "Export selection");
        await core.ExecuteScriptAsync("byId('cancel-transfer').click();document.querySelectorAll('.group .btn')[1].click()");
        await WaitFor(hub, "byId('transfer').open && !byId('conflicts').hidden && !byId('prefer-file').checked", "Import priority");
        await core.ExecuteScriptAsync("byId('cancel-transfer').click();document.querySelector('#nav [data-page=info]').click();document.querySelector('.about .primary').click()");
        await WaitFor(hub, "data.result && document.querySelector('.about .version').textContent.includes(data.version)", "Version / manual check");
        await core.ExecuteScriptAsync("document.querySelector('#nav [data-page=appearance]').click();document.querySelector('[data-setting=vertical]').click()");
        await WaitFor(hub, "data.settings.vertical && data.settings.compact && !pending && !document.querySelector('[data-setting=compact]').disabled", "Vertical layout");
        await core.ExecuteScriptAsync("document.querySelector('[data-setting=horizontal]').click()");
        await WaitFor(hub, "!data.settings.vertical && !pending", "Horizontal layout");
        await core.ExecuteScriptAsync("document.querySelector('#nav [data-page=notifications]').click();document.querySelector('[data-setting=windowsNotifications]').click()");
        await WaitFor(hub, "!pending && document.querySelector('[data-setting=backgroundNotifications]').disabled", "Master switch");
        Check(!session.Notifications.TestWindowsNotification(), "Master switch leaked notification");
        await core.ExecuteScriptAsync("document.querySelector('[data-setting=windowsNotifications]').click()");
        await WaitFor(hub, "!pending && data.settings.windowsNotifications", "Master switch restore");
        Check(await core.ExecuteScriptAsync("page.querySelector('[data-setting=stories]').closest('.setting').textContent.includes('新着を定期的に確認')")=="true",
            "Expected periodic notification description");
        await WaitFor(hub, "document.querySelector('[data-setting=testNotification]') && document.querySelector('[data-setting=aboutNotifications]') && document.querySelector('.nav-item svg path').getAttribute('d').length>50",
            "Notification tools or Font Awesome icons missing");
        await VerifyApiPanel(hub);
        await VerifyOAuthOverlay(hub, session);
        await VerifyInboxSwitches(hub,session);
        await core.ExecuteScriptAsync("document.querySelector('[data-setting=aboutNotifications]').click()");
        await WaitFor(hub, "document.querySelector('#notice').open && document.querySelector('#notice-text').textContent.includes('プライバシーモード') && document.querySelectorAll('#notice-text dl dd').length>=6",
            "Notification status is not available from settings");
        await CaptureSettings(hub,"about-notifications");
        await core.ExecuteScriptAsync("document.querySelector('#dismiss-notice').click()");
        bool original = session.Data.Settings.privacy;
        foreach (bool state in new[] { !original, original }) {
            await core.ExecuteScriptAsync("document.querySelector('[data-setting=privacy]').click()");
            await WaitFor(hub, "document.querySelector('[data-setting=privacy]').getAttribute('aria-checked')==='" +
                (state ? "true" : "false") + "'", "Privacy switch did not refresh");
            Check(session.Notifications.Privacy == state && session.Data.Settings.privacy == state, "Privacy state mismatch");
        }
        await core.ExecuteScriptAsync("document.querySelector('#nav [data-page=privacy]').click()");
        await VerifyLibraryMotion(hub,"privacy","templates");
        var originalCount = session.Data.Templates.Count;
        await core.ExecuteScriptAsync("document.querySelector('#nav [data-page=templates]').click()");
        await WaitFor(hub, "byId('nav').hidden && !byId('nav').childElementCount && !byId('back-settings').hidden && byId('heading').textContent==='Dash テンプレート' && document.querySelectorAll('#filters button').length>=4", "Standalone template picker");
        await WaitFor(hub, "getComputedStyle(document.querySelector('.selected .star')).opacity==='1' && [...document.querySelectorAll('.template:not(.selected):not(:hover) .star')].some(b=>getComputedStyle(b).opacity==='0') && !document.body.innerText.includes('EXE 横')",
            "Template favorite visibility or old location note");
        await core.ExecuteScriptAsync(@"document.querySelector('.toolbar .primary').click();
          document.querySelector('.editor input').value='Fixture';
          document.querySelector('.editor textarea').value='## Test\n\n- A';
          document.querySelector('.editor .primary').click()");
        await WaitFor(hub,"document.querySelector('.preview-text h2')?.textContent==='Fixture'","Template save did not return a preview");
        Check(session.Data.Templates.Count==originalCount+1, "Personal copy missing");
        var id = session.Data.Templates.Last(t => !t.shared && t.title=="Fixture").id;
        await core.ExecuteScriptAsync("document.querySelector('.selected .star').click()");
        await WaitFor(hub, "getComputedStyle(document.querySelector('.selected .star path')).fill==='rgb(255, 189, 54)'", "Favorite not highlighted");
        await core.ExecuteScriptAsync(@"document.querySelector('.actions .btn').click();
          document.querySelector('.editor input').value='Fixture edited';
          document.querySelector('.editor .primary').click()");
        await WaitFor(hub,"document.querySelector('.preview-text h2')?.textContent==='Fixture edited'","Template edit failed");
        Check(session.Data.Templates.Any(t=>t.id==id && t.favorite && t.title=="Fixture edited"),"Edit lost favorite or changed identity");
        await core.ExecuteScriptAsync("document.querySelector('.actions .danger').click();document.querySelector('#stay').click()");
        Check(session.Data.Templates.Count==originalCount+1, "Cancel deleted the template");
        await core.ExecuteScriptAsync("document.querySelector('.actions .danger').click();document.querySelector('#proceed').click()");
        await WaitFor(hub, "!document.querySelector('.selected .star') || document.querySelector('.preview-text h2').textContent!=='Fixture edited'", "Template delete did not refresh");
        Check(session.Data.Templates.Count==originalCount && session.Data.Templates.All(t=>t.id!=id), "Template delete failed");
        await core.ExecuteScriptAsync("byId('back-settings').click()");
        await WaitFor(hub,"current==='privacy' && !byId('nav').hidden && !byId('filters').childElementCount && byId('back-settings').hidden", "Back to original page");
        Check(await core.ExecuteScriptAsync(@"!document.querySelector('[data-page=history],[data-setting=history]') &&
            !panel.textContent.includes('閲覧履歴') && !Object.hasOwn(data,'history') && !Object.hasOwn(data.settings,'history')")=="true",
            "Browsing history returned after settings or template changes");
        const string toggleClipboard = "page.querySelector('[data-setting=clipboard]').click()";
        await core.ExecuteScriptAsync(toggleClipboard);
        await WaitFor(hub, "!pending && data.settings.clipboard===false", "Clipboard suggestions did not turn off");
        await core.ExecuteScriptAsync(toggleClipboard);
        await WaitFor(hub, "!pending && data.settings.clipboard===true", "Clipboard suggestions did not turn on");
        Program.Log("verify-hub-privacy-template-save-favorite-edit-cancel-delete");
    }

    static async Task VerifyHubPreferences(WebView2 hub, AppSession session)
    {
        var core=hub.CoreWebView2;
        await WaitFor(hub,"!pending && !panel.getAnimations().length","Hub did not settle");
        // A synthetic pointer sequence exercises our handlers, not OS mouse capture.
        Check(await core.ExecuteScriptAsync(@"(()=>{
            window.fixtureOptions=data.settings;
            const size=()=>[panel.offsetWidth,panel.offsetHeight].join(',');
            const original=size();
            for(const key of ['privacy','notifications','info','settings']) {
                nav.querySelector('[data-page='+key+']').click();
                if(current!==key || size()!==original) return false;
            }
            const first=nav.querySelector('[aria-current=page]');
            const target=nav.querySelector('[data-page=appearance]');
            const point=(type,row)=>{
                const r=row.getBoundingClientRect();
                first.dispatchEvent(new PointerEvent(type,{pointerId:31,bubbles:true,isPrimary:true,
                    clientX:r.left+r.width/2,clientY:r.top+r.height/2}));
            };
            point('pointerdown',first); point('pointermove',target); point('pointerup',target);
            return current==='appearance' && size()===original && nav.querySelectorAll('hr').length===2 &&
                target.getAttribute('aria-current')==='page' && !!byId('nav-highlight');
        })()")=="true","Settings dimensions or highlight drag");
        var original=session.Data.Settings.Copy();
        try {
            await core.ExecuteScriptAsync(@"nav.querySelector('[data-page=settings]').click();
                byId('homepage').value='https://app.asana.com/one';
                byId('homepage').dispatchEvent(new Event('change'));");
            await WaitFor(hub,"!pending && data.settings.homepage==='https://app.asana.com/one'",
                "New-tab home address was not saved");
            await core.ExecuteScriptAsync("document.querySelector('[name=startupMode][value=pages]').click()");
            await WaitFor(hub,"!pending && data.settings.startupMode==='pages' && !byId('startup-pages').hidden",
                "Custom startup mode did not show its page list");
            await core.ExecuteScriptAsync(@"(()=>{
                byId('add-page').click();
                const input=document.querySelector('#startup-pages .page-row:last-child input');
                input.value='https://tests.petal.invalid/two';
                input.dispatchEvent(new Event('change'));
            })()");
            await WaitFor(hub,"!pending && data.settings.startupPages.length===2","Startup page not added");
            var saved = new LocalData(StoragePaths.Open()).Settings;
            Check(saved.homepage=="https://app.asana.com/one" && saved.startupMode=="pages" &&
                saved.startupPages.SequenceEqual(new[]{saved.homepage,"https://tests.petal.invalid/two"}),
                "Startup page list did not persist in the selected order");
            await core.ExecuteScriptAsync("document.querySelector('#startup-pages .page-row button').click()");
            await WaitFor(hub,@"!pending && data.settings.startupPages.length===1 &&
                data.settings.startupPages[0]==='https://tests.petal.invalid/two' &&
                document.querySelector('#startup-pages .page-row button').disabled","Wrong startup page removed");
            await core.ExecuteScriptAsync("document.querySelector('[name=startupMode][value=home]').click()");
            await WaitFor(hub,"!pending && data.settings.startupMode==='home' && byId('startup-pages').hidden",
                "Home mode did not hide the startup list");
            await core.ExecuteScriptAsync("nav.querySelector('[data-page=appearance]').click()");
            foreach (var theme in new[]{"dark","light"}) {
                await core.ExecuteScriptAsync("(()=>{const theme=document.querySelector('[data-setting=theme]');"+
                    "theme.value='"+theme+"';theme.dispatchEvent(new Event('change'));})()");
                await WaitFor(hub,"!pending && data.settings.theme==='"+theme+"' && "+
                    "document.documentElement.classList.contains('dark')===(data.settings.theme==='dark')","Hub theme "+theme);
                Check(UiTheme.Dark==(theme=="dark"),"Native theme "+theme);
                await WaitFor(hub,"matchMedia('(prefers-color-scheme: "+theme+")').matches",
                    "WebView profile theme "+theme);
            }
            foreach (var key in new[]{"dashIcon","commentIcon","tabs","animations"}) {
                await core.ExecuteScriptAsync("document.querySelector('[data-setting="+key+"]').click()");
                await WaitFor(hub,"!pending && !data.settings."+key+" && document.querySelector('[data-setting="+key+
                    "]').getAttribute('aria-checked')==='false'","Appearance switch "+key);
                if(key=="dashIcon") Check(!session.DashIconVisible && session.CommentIconVisible,"Dash visibility leaked");
            }
            Check(!session.CommentIconVisible && !UiTheme.Tabs && !UiTheme.Animations,"Appearance switches ignored");
            Check(await core.ExecuteScriptAsync(@"(()=>{
                nav.querySelector('[data-page=info]').click();
                for(let i=0;i<9;i++) byId('about-logo').click();
                return byId('heading').textContent==='Petal について' && !page.innerText.includes('開発モード') &&
                    !pending && !nav.querySelector('[data-page=developer]') && !document.querySelector('.confetti') &&
                    !document.getAnimations().length;
            })()")=="true","Developer mode entered too early or animations persisted");
            await core.ExecuteScriptAsync("byId('about-logo').click()");
            await WaitFor(hub,"!pending && data.settings.developer && nav.querySelector('[data-page=developer]') && "+
                "getComputedStyle(byId('app-icon')).filter!=='none'","Developer mode not enabled");
            Check(await core.ExecuteScriptAsync(@"(()=>{
                const badge=page.querySelector('.about h2 + .developer-badge');
                return badge?.offsetWidth>0 && badge.textContent==='開発モード' &&
                    getComputedStyle(badge).color==='rgb(255, 255, 255)' &&
                    getComputedStyle(badge).backgroundColor==='rgb(8, 199, 184)';
            })()")=="true","Developer mode badge missing or wrong colors");
            await CaptureSettings(hub,"developer");
            await core.ExecuteScriptAsync("for(let i=0;i<5;i++) byId('about-logo').click()");
            await WaitFor(hub,"!pending && !data.settings.developer && !nav.querySelector('[data-page=developer]') && "+
                "!page.innerText.includes('開発モード') && getComputedStyle(byId('app-icon')).filter==='none'","Developer mode not disabled");
            await core.ExecuteScriptAsync("send('settings',{settings:window.fixtureOptions})");
            await WaitFor(hub,"!pending && JSON.stringify(data.settings)===JSON.stringify(window.fixtureOptions)",
                "Fixture preferences did not restore");
            await core.ExecuteScriptAsync("delete window.fixtureOptions;nav.querySelector('[data-page=settings]').click()");
        } catch {
            session.Data.Update(original);
            session.SettingsChanged();
            throw;
        }
        Program.Log("verify-hub-drag-size-homepage-startup-themes-animations-icons-tabs-and-developer");
    }

    static async Task VerifyLibraryMotion(WebView2 hub, string source, string target)
    {
        // Sample the actual dialog across a round trip, after its first entrance has settled.
        await WaitFor(hub,"!pending && !panel.getAnimations().length", "Panel entrance did not finish");
        var core = hub.CoreWebView2;
        await core.ExecuteScriptAsync(@"(() => {
            const probe = window.motionProbe = {starts:[], resized:false, frames:0, done:false};
            const {width,height} = panel.getBoundingClientRect();
            const track = e => { if (e.target === panel) probe.starts.push(e.animationName); };
            panel.addEventListener('animationstart',track);
            function sample() {
                const rect = panel.getBoundingClientRect();
                if (Math.abs(width-rect.width) > .5 || Math.abs(height-rect.height) > .5) probe.resized=true;
                probe.frames++;
                if (!probe.done) requestAnimationFrame(sample);
            }
            requestAnimationFrame(sample);
            document.querySelector('#nav [data-page=" + target + @"]').click();
            setTimeout(() => {
                byId('back-settings').click();
                setTimeout(() => {
                    panel.removeEventListener('animationstart',track);
                    probe.done = true;
                }, 530);
            }, 530);
        })()");
        await WaitFor(hub, "motionProbe.done", "Library round trip did not finish");
        string record = await core.ExecuteScriptAsync("motionProbe");
        Program.Log("verify-library-motion " + source + " " + target + " " + record);
        Check(await core.ExecuteScriptAsync("motionProbe.frames>1 && !motionProbe.resized && !motionProbe.starts.length")=="true",
            "Library switch resized or replayed the panel entrance: " + record);
        Check(await core.ExecuteScriptAsync(@"['comments','templates','comments'].every(key=>{
            document.querySelector('#nav [data-page='+key+']').click();
            const actions=page.querySelector('.actions');
            const ok=actions && !actions.textContent.includes('挿入は');
            byId('back-settings').click();
            return ok;
        })")=="true","Unexpected template insertion hint in settings");
        Check(await core.ExecuteScriptAsync(@"current==='" + source + @"' && document.activeElement.dataset.page==='comments' &&
            !panel.getAnimations().length && page.getAnimations().length<=1")=="true","Quick library switches lost focus or stacked animations");
    }

    static async Task WaitClosed(BrowserForm form, FieldInfo field)
    {
        for(int i=0;i<80 && field.GetValue(form)!=null;i++) await Task.Delay(30);
        var hub=field.GetValue(form) as WebView2;
        if(hub!=null) throw new Exception("Picker still open " + await hub.CoreWebView2.ExecuteScriptAsync("[current,pending,byId('alert').textContent]"));
    }

    static async Task<System.Windows.Forms.ContextMenuStrip> OpenTemplateMenu(BrowserForm form, WebView2 view, string icon, bool context = false)
    {
        var field=typeof(BrowserForm).GetField("quickMenu",BindingFlags.NonPublic|BindingFlags.Instance);
        if (context) {
            Check(await view.CoreWebView2.ExecuteScriptAsync(@"(()=>{
                const fire=el=>el.dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,cancelable:true,button:2}));
                return fire(document.querySelector('.CopilotInputObjectiveCard-input')) && fire(document.querySelector('#reply')) &&
                    !fire(document.querySelector('[data-petal-" + icon + @"] img'));
            })()")=="true","Only the template icon should suppress the context menu");
        } else await view.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-petal-"+icon+"]').click()");
        for (int i=0;i<60;i++) {
            await Task.Delay(40);
            var menu=field.GetValue(form) as System.Windows.Forms.ContextMenuStrip;
            if (menu!=null && menu.Visible) return menu;
        }
        throw new Exception("Quick menu missing");
    }

    static async Task VerifyOutsideClick(BrowserForm form, BrowserTab tab, string icon, bool context)
    {
        var core = tab.View.CoreWebView2;
        var menu = await OpenTemplateMenu(form,tab.View,icon,context);
        // Mimic a page control handling the press itself. Dismissal must not consume it.
        Check(await core.ExecuteScriptAsync(@"(() => {
            const el = document.querySelector('#reply');
            let received = false;
            el.addEventListener('pointerdown', e => { received = true; e.stopPropagation(); }, {once:true});
            return el.dispatchEvent(new PointerEvent('pointerdown',{bubbles:true,cancelable:true})) && received;
        })()") == "true", icon+" outside click blocked");
        for (int i=0; i<40 && menu.Visible; i++) await Task.Delay(25);
        Check(!menu.Visible,icon+" menu stayed open after outside click");
        Check(await core.ExecuteScriptAsync(@"document.querySelector('#reply').value==='abcd' &&
            document.querySelector('.CopilotInputObjectiveCard-input').innerText==='draft'")=="true",
            icon+" dismissal changed the draft");
    }

    static async Task VerifyIconToggle(BrowserForm form, BrowserTab tab, string icon, string other)
    {
        var core = tab.View.CoreWebView2;
        var field = typeof(BrowserForm).GetField("quickMenu",BindingFlags.NonPublic|BindingFlags.Instance);
        var first = await OpenTemplateMenu(form,tab.View,other);
        var menu = await OpenTemplateMenu(form,tab.View,icon);
        Check(!first.Visible && menu != first, icon+" did not replace the previous menu");
        string repeat = @"(() => {
            const mark = document.querySelector('[data-petal-" + icon + @"] img');
            mark.dispatchEvent(new PointerEvent('pointerdown',{bubbles:true}));
            mark.click();
        })()";
        foreach (bool context in new[] {false, true}) {
            if (context) menu = await OpenTemplateMenu(form,tab.View,icon,true);
            await core.ExecuteScriptAsync(repeat);
            await Task.Delay(180);
            Check(field.GetValue(form)==null && !menu.Visible, icon+" reopened on the second click");
        }
        // Closing natively (e.g. Escape) must not swallow the next press.
        menu = await OpenTemplateMenu(form,tab.View,icon);
        menu.Close();
        menu = await OpenTemplateMenu(form,tab.View,icon);
        menu.Close();
    }

    static async Task VerifyTemplateMenu(BrowserForm form, AppSession session, BrowserTab tab, FieldInfo field, bool comments)
    {
        string icon=comments?"comment":"dash";
        string page=comments?"comments":"templates";
        string insert=comments?"コメントに挿入":"Dash に挿入";
        string other=comments?"dash":"comment";
        await VerifyIconToggle(form,tab,icon,other);
        await VerifyOutsideClick(form,tab,icon,false);
        await VerifyOutsideClick(form,tab,icon,true);
        var menu=await OpenTemplateMenu(form,tab.View,icon,true);
        Check(menu.Items.Count==2 && menu.Items[0].Text=="非表示" &&
            menu.Items[1].Text==(comments?"コメント定型文を表示":"Dashテンプレートを表示"),icon+" context menu");
        Check((string)menu.Items[1].Tag==(comments?"comment":"layer-group"),icon+" context symbol");
        menu.Items[1].PerformClick(); menu.Close();
        var hub=await WaitForPopup(form,field);
        await WaitFor(hub,"current==='"+page+"' && byId('restore-template-icon').hidden && document.querySelector('.actions .primary')?.textContent==='"+insert+"'","Context menu lost insertion target");
        Check(await hub.CoreWebView2.ExecuteScriptAsync("byId('template-emblem').querySelector('path').getAttribute('d')===icons['"+
            (comments?"comment":"layer-group")+"'].path")=="true",icon+" heading symbol");
        string darkTint=comments?"#203e52":"#3d365e", lightTint=comments?"#e1f4fe":"#efedff";
        Check(await hub.CoreWebView2.ExecuteScriptAsync("getComputedStyle(panel).getPropertyValue('--tint').trim()==="+
            "(document.documentElement.classList.contains('dark')?'"+darkTint+"':'"+lightTint+"')")=="true",
            icon+" library colors");
        if (comments) {
            await WaitFor(hub,"!panel.getAnimations().length","Comment picker entrance");
            foreach (var theme in new[]{"light","dark"}) {
                await hub.CoreWebView2.ExecuteScriptAsync("document.documentElement.classList.toggle('dark',"+(theme=="dark"?"true":"false")+")");
                await WaitFor(hub,@"[...document.querySelectorAll('.toolbar .primary,.actions .primary')].every(b=>
                    getComputedStyle(b).color==='rgb(16, 59, 84)' && getComputedStyle(b).backgroundColor==='rgb(144, 214, 245)')",
                    "Comment action contrast "+theme);
                await CaptureSettings(hub,"comments-"+theme);
            }
            await hub.CoreWebView2.ExecuteScriptAsync("appearance()");
        }
        var expectedOrder=session.Data.QuickTemplates(comments).Select(t=>t.id).ToList();
        var otherBefore=session.Data.QuickTemplates(!comments).Select(t=>t.id).ToList();
        var core=hub.CoreWebView2;
        await core.ExecuteScriptAsync("document.querySelector('[data-scope=quick]').click()");
        await WaitFor(hub,"document.querySelectorAll('.order-row').length===5","Missing sortable slots");
        await core.ExecuteScriptAsync(@"(()=>{
            const rows=document.querySelectorAll('.order-row');
            const fire=(row,type,y)=>row.dispatchEvent(new PointerEvent(type,{bubbles:true,pointerId:21,clientY:y}));
            const first=rows[0].getBoundingClientRect().top+16, last=rows[4].getBoundingClientRect().top+16;
            fire(rows[4],'pointerdown',last); fire(rows[4],'pointermove',first); fire(rows[4],'pointerup',first);
        })()");
        await WaitFor(hub,"!pending && !document.querySelector('.order-head button').disabled","Quick order was not saved");
        var moved=expectedOrder[4]; expectedOrder.RemoveAt(4); expectedOrder.Insert(0,moved);
        Check(session.Data.QuickTemplates(comments).Select(t=>t.id).SequenceEqual(expectedOrder) &&
              session.Data.QuickTemplates(!comments).Select(t=>t.id).SequenceEqual(otherBefore),"Wrong drop order");
        await core.ExecuteScriptAsync(@"(()=>{
            const pick=document.querySelector('.order-row select');
            pick.value=libraryItems().find(t=>!quickIds().includes(t.id)).id;
            pick.dispatchEvent(new Event('change'));
        })()");
        await WaitFor(hub,"!pending && !byId('alert').textContent","Replace failed");
        Check(session.Data.QuickTemplates(comments).First().id!=moved,"Quick replacement missing");
        await core.ExecuteScriptAsync("document.querySelector('.order-head button').click()");
        await WaitFor(hub,"!pending && document.querySelector('.order-head button').disabled","Reset failed");
        Check(!session.Data.HasQuickOrder(comments),"Manual order not reset");
        await core.ExecuteScriptAsync("byId('close').click()");
        await WaitClosed(form,field);

        foreach (int minutes in new[]{1,60,0}) {
            menu=await OpenTemplateMenu(form,tab.View,icon,true);
            var hide=(System.Windows.Forms.ToolStripMenuItem)menu.Items[0];
            Check(hide.DropDownItems.Cast<System.Windows.Forms.ToolStripItem>().Select(i=>i.Text)
                .SequenceEqual(new[]{"1分","1時間","無期限"}),"Hide durations");
            var before=DateTime.UtcNow;
            hide.DropDownItems[minutes==1?0:minutes==60?1:2].PerformClick();
            menu.Close();
            var data=new LocalData(StoragePaths.Open());
            var saved=comments?data.CommentIconHiddenUntil:data.DashIconHiddenUntil;
            Check(minutes==0 ? saved==DateTime.MaxValue :
                saved>=before.AddMinutes(minutes) && saved<=DateTime.UtcNow.AddMinutes(minutes),"Persisted hide deadline");
            string hidden="!document.querySelector('[data-petal-"+icon+"]') && !!document.querySelector('[data-petal-"+other+"]')";
            await WaitFor(tab.View,hidden,"Hide only "+icon);
            await tab.View.CoreWebView2.ExecuteScriptAsync("document.querySelector('#reply').parentNode.append(document.createElement('span'))");
            await Task.Delay(250);
            Check(await tab.View.CoreWebView2.ExecuteScriptAsync(hidden)=="true","Mutation recreated hidden icon");
            if (minutes>0) {
                // Accelerate only the fixture's deadline. The normal session timer must restore the icon.
                session.SetTemplateIcon(comments,DateTime.UtcNow.AddMilliseconds(450));
                Check(!(comments?session.CommentIconVisible:session.DashIconVisible),"Temporary hide ended early");
            } else {
                // Hide both, then restore just one through the library. The other must stay hidden.
                session.SetTemplateIcon(!comments,DateTime.MaxValue);
                await WaitFor(tab.View,"!document.querySelector('[data-petal-dash],[data-petal-comment]')","Both icons hidden");
                form.ShowHub(page);
                hub=await WaitForPopup(form,field);
                await WaitFor(hub,"byId('restore-template-icon')?.offsetWidth>0","Restore unavailable when hidden");
                await hub.CoreWebView2.ExecuteScriptAsync("byId('restore-template-icon').click()");
                await WaitFor(hub,"!pending && byId('restore-template-icon').hidden","Restore did not clear hidden state");
                await hub.CoreWebView2.ExecuteScriptAsync("byId('close').click()");
                await WaitClosed(form,field);
                data=new LocalData(StoragePaths.Open());
                Check((comments?data.CommentIconHiddenUntil:data.DashIconHiddenUntil)==DateTime.MinValue &&
                    (comments?data.DashIconHiddenUntil:data.CommentIconHiddenUntil)==DateTime.MaxValue,"Independent restore not persisted");
                await WaitFor(tab.View,"document.querySelector('[data-petal-"+icon+"]') && !document.querySelector('[data-petal-"+other+"]')","Restored wrong icon");
                session.SetTemplateIcon(!comments,DateTime.MinValue);
            }
            await WaitFor(tab.View,"document.querySelectorAll('[data-petal-comment]').length===1 && document.querySelectorAll('[data-petal-dash]').length===1","Icon not restored");
        }
        Program.Log("verify-"+icon+"-context-hide-restore");
    }

    static async Task VerifyStartupPages(BrowserForm form, AppSession session)
    {
        var original=session.Data.Settings.Copy();
        var next=original.Copy();
        var tabs=TransferTests.Tabs(form);
        var anchor=tabs.Single();
        var close=typeof(BrowserForm).GetMethod("CloseTab",BindingFlags.NonPublic|BindingFlags.Instance);
        const string url="https://tests.petal.invalid/tabs.html?";
        next.startupMode="pages";
        next.startupPages=new[]{url+"first",url+"second"};
        next.homepage=Options.DefaultHome;
        try {
            session.Data.Update(next);
            await form.OpenStartupPages();
            Check(tabs.Count==3 && tabs[1].Header.Selected,"Startup set count and focus");
            await TransferTests.Ready(tabs[1]);
            await TransferTests.Ready(tabs[2]);
            Check(tabs[1].View.CoreWebView2.Source==next.startupPages[0] &&
                tabs[2].View.CoreWebView2.Source==next.startupPages[1],"Startup set order");
            foreach (var child in tabs.Skip(1).ToArray()) await (Task<bool>)close.Invoke(form,new object[]{child});
            next.startupMode="restore";
            session.Data.Update(next);
            session.Data.StorePages("broken");
            await form.OpenStartupPages();
            await TransferTests.Ready(tabs.Last());
            Check(tabs.Last().View.CoreWebView2.Source.Split('#')[0]==url.TrimEnd('?'),"Damaged session did not fall back to isolated homepage");
            await (Task<bool>)close.Invoke(form,new object[]{tabs.Last()});
            session.Data.StorePages(@"{""pages"":[""https://tests.petal.invalid/tabs.html?recovered""],""active"":0,""prompt"":true}");
            bool confirmed=false;
            using(var timer=new System.Windows.Forms.Timer { Interval=120 }) {
                timer.Tick+=delegate {
                    var prompt=form.OwnedForms.FirstOrDefault(w=>w.AcceptButton is System.Windows.Forms.Button);
                    if (prompt==null) return;
                    timer.Stop();
                    var button=(System.Windows.Forms.Button)prompt.AcceptButton;
                    confirmed=button.Text=="再度開く";
                    button.PerformClick();
                };
                timer.Start();
                await form.OpenStartupPages();
            }
            Check(confirmed && tabs.Count==2,"Recovery prompt missing");
            await TransferTests.Ready(tabs.Last());
            Check(tabs.Last().View.CoreWebView2.Source==url+"recovered","Restore wrong page");
            await (Task<bool>)close.Invoke(form,new object[]{tabs.Last()});
            Check(tabs.Single()==anchor,"Session tests leaked tabs");
            Program.Log("verify-startup-order-corrupt-fallback-recovery-prompt");
        } finally {
            session.Data.Update(original);
            session.Data.StorePages(null);
        }
    }

    static async Task CheckCelebration(WebView2 view, string expected="phoenix,narwhal,otter,yeti,unicorn")
    {
        await WaitFor(view, "document.querySelectorAll('[data-petal-celebration]').length==="+expected.Split(',').Length,
            "Missing completion characters");
        string result=await view.CoreWebView2.ExecuteScriptAsync(@"(()=>{
            const group=[...document.querySelectorAll('[data-petal-celebration]')];
            let last=-1;
            for (const el of group) {
                const art=el.shadowRoot?.querySelectorAll('canvas');
                const bands=el.shadowRoot?.querySelectorAll('svg path');
                const motion=el.getAnimations()[0]?.effect;
                if (art?.length!==2 || bands?.length!==6 || !motion ||
                    !art[1].getAnimations().length || getComputedStyle(el).pointerEvents!=='none' ||
                    getComputedStyle(el.shadowRoot.querySelector('svg')).maskImage==='none') return 'static';
                const delay=motion.getTiming().delay;
                if (delay<=last) return 'timing';
                last=delay;
                const frames=motion.getKeyframes();
                const start=new DOMMatrix(frames[0].transform),end=new DOMMatrix(frames.at(-1).transform);
                if (start.m41>=0 || end.m41<=innerWidth || end.m42>=start.m42) return 'direction';
                for (const layer of art) {
                    const data=layer.getContext('2d').getImageData(0,0,layer.width,layer.height).data;
                    let solid=0;
                    for(let i=3;i<data.length;i+=4) if(data[i]>240) solid++;
                    if(data[3] || solid<1000 || solid>layer.width*layer.height*.7) return 'matte '+el.dataset.petalCelebration+' '+solid+' '+data[3]+' '+(layer===art[0]);
                }
            }
            return group.map(el=>el.dataset.petalCelebration).join(',');
        })()");
        Check(result.Trim('"')==expected,"Invalid artwork or motion: "+result);
    }

    // Optional visual regression samples of the synthetic test page only.
    static async Task CaptureSettings(WebView2 hub,string name)
    {
        if (!Program.TestMode || Environment.GetEnvironmentVariable("PETAL_SETTINGS_CHECK")!="1") return;
        await Task.Delay(200);
        using (var file=System.IO.File.Create(System.IO.Path.Combine(Program.PayloadDirectory,name+".png")))
            await hub.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,file);
    }

    static async Task CaptureCelebrations(Microsoft.Web.WebView2.Core.CoreWebView2 core)
    {
        const string setup=@"(()=>{
            const layer=document.createElement('style');
            layer.id='fixture-background';
            document.head.append(layer);
            const group=document.querySelectorAll('[data-petal-celebration]');
            const instant=group[0].getAnimations()[0].effect.getTiming().duration*.72;
            for (const el of group) {
                for(const a of [...el.getAnimations(),...el.shadowRoot.getAnimations()]) {
                    a.pause();
                    a.currentTime=instant;
                }
            }
        })()";
        await core.ExecuteScriptAsync(setup);
        foreach (var theme in new[]{"light","dark"}) {
            string color=theme=="dark" ? "#222634" : "#ffffff";
            await core.ExecuteScriptAsync("document.getElementById('fixture-background').textContent="+
                    "'body>*:not([data-petal-celebration]){visibility:hidden!important} :root{background:"+color+"!important;overflow:hidden}'");
            await Task.Delay(100);
            var file=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"celebration-"+theme+".png");
            using (var output=System.IO.File.Create(file))
                await core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png,output);
            using (var frame=new System.Drawing.Bitmap(file))
                Check(frame.GetPixel(2,2).ToArgb()==System.Drawing.ColorTranslator.FromHtml(color).ToArgb(),
                    "Wrong background for "+theme+" screenshot");
        }
        await core.ExecuteScriptAsync(@"document.getElementById('fixture-background').remove();
            document.querySelectorAll('[data-petal-celebration]').forEach(el=>{
                for(const a of [...el.getAnimations(),...el.shadowRoot.getAnimations()]) a.play();
            })");
    }

    static async Task VerifyEffects(WebView2 view)
    {
        var core=view.CoreWebView2;
        await core.ExecuteScriptAsync(@"(()=>{
            const el=document.querySelector('#reply');
            const send=document.createElement('button');
            send.id='mockSend';send.ariaLabel='コメントを送信';
            send.innerHTML='<svg width=20 height=20></svg>';
            send.onclick=()=>{el.value='';};
            el.parentElement.append(send);
            const task=document.createElement('button');
            task.id='mockTask';task.ariaLabel='完了にする';
            task.onclick=()=>task.ariaLabel='未完了にする';
            document.querySelector('#featuresFixture').append(task);
        })()");
        Check(await core.ExecuteScriptAsync("!document.querySelector('[data-petal-rocket]')")=="true","Unexpected default send effect");
        await core.ExecuteScriptAsync("window.__petalPageTools.configureEffects(true,true,true)");
        await WaitFor(view,"document.querySelector('#mockSend [data-petal-rocket]')","Rocket missing");
        await core.ExecuteScriptAsync(@"(()=>{
            const task=document.querySelector('#mockTask');
            const removed=task.cloneNode(true);
            removed.removeAttribute('id');task.after(removed);
            removed.onclick=()=>removed.remove();
            removed.click();
            task.ariaLabel='未完了にする';
            task.onclick=()=>task.ariaLabel='完了にする';
            task.click();
            task.onclick=()=>task.ariaLabel='未完了にする';
        })()");
        await Task.Delay(200);
        Check(await core.ExecuteScriptAsync("!document.querySelector('[data-petal-celebration]')")=="true",
            "Opening a page, removing a control or undoing completion triggered a celebration");
        await core.ExecuteScriptAsync("document.querySelector('#mockSend').click();document.querySelector('#mockTask').click()");
        await WaitFor(view,"document.querySelectorAll('[data-petal-celebration]').length===5 && document.querySelectorAll('[data-petal-effect]').length>5",
            "Missing rocket smoke or completion effects");
        await CheckCelebration(view);
        if (System.Environment.GetEnvironmentVariable("PETAL_FRAME_CHECK")=="1") await CaptureCelebrations(core);
        await Task.Delay(3100);
        await WaitFor(view,"document.querySelector('[data-petal-effect]:not([data-petal-celebration])')","Landing missing");
        await WaitFor(view,"!document.querySelector('[data-petal-effect]') && !document.querySelector('[data-petal-rocket]').style.opacity",
            "Rocket did not return");
        await core.ExecuteScriptAsync(@"document.querySelector('#reply').value='sample';document.querySelector('#mockSend').click();
            document.querySelector('#mockTask').ariaLabel='完了にする';document.querySelector('#mockTask').click()");
        await WaitFor(view,"document.querySelector('[data-petal-effect]')","Repeated launch missing");
        await CheckCelebration(view);
        await core.ExecuteScriptAsync("window.__petalPageTools.configureEffects(false,true,true)");
        Check(await core.ExecuteScriptAsync(@"!document.querySelector('[data-petal-rocket],[data-petal-effect]') &&
            !document.querySelector('#mockSend svg').style.visibility")=="true","Turning off motion must restore the original send icon");
        const string complete = "document.querySelector('#mockTask').ariaLabel='完了にする';document.querySelector('#mockTask').click();";
        const string finish = @"window.previousWave=[...document.querySelectorAll('[data-petal-celebration]')];
            previousWave.forEach(el=>el.getAnimations()[0].finish());";
        await core.ExecuteScriptAsync("window.__petalPageTools.configureEffects(true,true,false,2);"+complete);
        await CheckCelebration(view,"phoenix,narwhal");
        await core.ExecuteScriptAsync("window.__petalPageTools.configureEffects(true,true,false,12);"+complete);
        // Finish the actual Web Animations so each wave can be checked without a wall-clock delay.
        for (int wave=0; wave<2; ++wave) {
            await CheckCelebration(view);
            await core.ExecuteScriptAsync(finish);
            await WaitFor(view,"previousWave.every(el=>!el.isConnected)","Previous wave still present");
        }
        await CheckCelebration(view,"phoenix,narwhal");
        await core.ExecuteScriptAsync(finish);
        await WaitFor(view,"!document.querySelector('[data-petal-celebration]')","Extra characters after 12");

        await core.ExecuteScriptAsync("window.__petalPageTools.configureEffects(true,true,false,1000000);"+complete);
        await CheckCelebration(view);
        await core.ExecuteScriptAsync("window.previousWave=[...document.querySelectorAll('[data-petal-celebration]')];"+complete);
        await WaitFor(view,"previousWave.every(el=>!el.isConnected)","New completion did not replace earlier flights");
        await CheckCelebration(view);
        await core.ExecuteScriptAsync(finish+"window.__petalPageTools.configureEffects(true,false,false,5);");
        await Task.Delay(150);
        Check(await core.ExecuteScriptAsync("!document.querySelector('[data-petal-effect]')")=="true","Disabled celebration restarted");
        Program.Log("verify-rocket-smoke-landing-interrupt-celebration-count");
    }

    static async Task VerifyInsertions(BrowserForm form, AppSession session, BrowserTab tab)
    {
        var field=typeof(BrowserForm).GetField("hubView",BindingFlags.NonPublic|BindingFlags.Instance);
        var core=tab.View.CoreWebView2;
        session.SetTemplateIcon(true,DateTime.MinValue);
        session.SetTemplateIcon(false,DateTime.MinValue);
        foreach(var fixture in session.Data.Comments.Where(t=>!t.shared && t.title=="置換試験").ToArray()) session.Data.Delete(fixture.id);
        await core.ExecuteScriptAsync(@"(()=>{
          const pane=document.querySelector('.TaskPane');
          pane.insertAdjacentHTML('beforeend','<div class=TaskPaneAssignee><span class=AssigneeToken-name>担当 A</span></div>'+
            '<div class=CommentComposer><textarea id=reply>abcd</textarea><button aria-label=感謝を伝える></button></div>');
          history.pushState({},'','/1/123/project/456/task/789?foo=1');
          const reply=document.querySelector('#reply');
          reply.focus();reply.setSelectionRange(1,3);
        })()");
        await WaitFor(tab.View,"document.querySelectorAll('[data-petal-comment]').length===1 && document.querySelector('#reply+button+[data-petal-comment] img')","Comment button not beside appreciation");
        await WaitFor(tab.View,@"(img=>img.naturalWidth>0 && img.src.startsWith('data:image/png;base64,') &&
            img.src===document.querySelector('[data-petal-dash] img')?.src)(document.querySelector('[data-petal-comment] img'))",
            "Both inline buttons should use the app mark");
        await VerifyTemplateMenu(form,session,tab,field,true);
        await VerifyTemplateMenu(form,session,tab,field,false);
        await core.ExecuteScriptAsync("document.querySelector('#reply').focus();document.querySelector('#reply').setSelectionRange(1,3)");
        var menu=await OpenTemplateMenu(form,tab.View,"comment");
        Check(menu.Items.Count==6 && menu.Items[5].Text.Contains("すべて"),"Quick menu size");
        Check(await core.ExecuteScriptAsync(BrowserForm.InsertScript("wrong"))=="false","Dash inserted into comment");
        menu.Items[0].PerformClick(); menu.Close();
        await WaitFor(tab.View,"/^a.+d$/.test(document.querySelector('#reply').value) && !document.querySelector('#reply').value.includes('bc')","Selection replacement");
        for(int i=0;i<30 && !session.Data.Recent(true).Any();i++) await Task.Delay(30);
        Check(session.Data.Recent(true).Any(),"Quick insertion not recorded");
        Check(await core.ExecuteScriptAsync(@"(()=>{
          const field=document.querySelector('#reply');
          return document.activeElement===field && document.execCommand('undo') && field.value==='abcd' &&
            field.selectionStart===1 && field.selectionEnd===3;
        })()")=="true","Quick comment undo did not restore the selected draft");
        menu=await OpenTemplateMenu(form,tab.View,"comment");
        menu.Items[5].PerformClick(); menu.Close();
        var hub=await WaitForPopup(form,field);
        await WaitFor(hub,"current==='comments' && document.querySelector('.actions .primary')?.textContent==='コメントに挿入'","Arrow picker missing");
        await hub.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('.filter')[2].click()");
        await WaitFor(hub,"scope==='recent' && selected===data.recentComments[0]","Quick item not in recent filter");
        await hub.CoreWebView2.ExecuteScriptAsync("byId('close').click()");
        await WaitClosed(form,field);
        const string ctrl="document.querySelector('[data-petal-comment]').dispatchEvent(new MouseEvent('click',{ctrlKey:true}))";
        await core.ExecuteScriptAsync(ctrl);
        hub=await WaitForPopup(form,field);
        await WaitFor(hub,"current==='comments' && document.querySelector('.toolbar .primary')","Ctrl picker missing");
        await hub.CoreWebView2.ExecuteScriptAsync(@"document.querySelector('.toolbar .primary').click();
            document.querySelector('.editor input').value='置換試験';
            document.querySelectorAll('.variables button').forEach(b=>b.click());
            document.querySelector('.editor .primary').click()");
        await WaitFor(hub,"scope==='personal' && document.querySelector('.preview-text h2')?.textContent==='置換試験'","Comment save failed");
        await hub.CoreWebView2.ExecuteScriptAsync("document.querySelector('.actions .primary').click()");
        await WaitClosed(form,field);
        await WaitFor(tab.View,@"(v=>/\d{4}\/\d\d\/\d\d/.test(v) && v.includes('タスク A担当 Ahttps://tests.petal.invalid/1/123/project/456/task/789') && !v.includes('?foo') && !v.includes('{{'))(document.querySelector('#reply').value)","Variables not expanded");
        Check(await core.ExecuteScriptAsync("document.execCommand('undo') && document.querySelector('#reply').value==='abcd'")=="true","Expanded comment undo");
        var comment=session.Data.Recent(true).First();
        Check(comment.StartsWith("comment:personal:"),"Comment insertion order");
        await core.ExecuteScriptAsync(ctrl);
        hub=await WaitForPopup(form,field);
        await WaitFor(hub,"document.querySelector('.actions .primary')","Stale picker");
        await core.ExecuteScriptAsync("document.querySelector('#reply').value='changed'");
        await hub.CoreWebView2.ExecuteScriptAsync("document.querySelector('.actions .primary').click()");
        await WaitFor(hub,"!pending && !byId('alert').hidden","Stale target accepted");
        Check(session.Data.Recent(true).First()==comment,"Rejected paste recorded");
        await hub.CoreWebView2.ExecuteScriptAsync("byId('close').click()");
        await WaitClosed(form,field);
        session.Data.Delete(comment);
        await core.ExecuteScriptAsync("history.back()");
        await WaitFor(tab.View,"location.pathname==='/tabs.html'","Unable to restore test URL");
        await core.ExecuteScriptAsync(@"(()=>{
          const el=document.querySelector('.CopilotInputObjectiveCard-input [contenteditable]');
          el.innerHTML='<b>draft</b>'; el.focus(); getSelection().selectAllChildren(el); getSelection().collapseToEnd();
          document.execCommand('insertText',false,'123');
          window.draftBefore=el.innerHTML;
        })()");
        menu=await OpenTemplateMenu(form,tab.View,"dash");
        var dashItems=session.Data.QuickTemplates(false).ToList();
        Check(menu.Items.Count==6 && menu.Items[5].Text=="すべてのテンプレート  ▼" &&
            menu.Items.Cast<System.Windows.Forms.ToolStripItem>().Take(5).Select(i=>i.AccessibleName)
                .SequenceEqual(dashItems.Select(t=>t.title)),"Dash quick menu contents");
        var commentRecent=session.Data.Recent(true).ToArray();
        Check(await core.ExecuteScriptAsync(BrowserForm.InsertScript("wrong",true))=="false","Comment inserted into Dash");
        menu.Items[1].PerformClick(); menu.Close();
        await WaitFor(tab.View,"document.querySelector('.CopilotInputObjectiveCard-input').innerText.length>10 && document.querySelector('#reply').value==='changed'","Dash quick paste isolation");
        for(int i=0;i<40 && session.Data.Recent(false).FirstOrDefault()!=dashItems[1].id;i++) await Task.Delay(30);
        Check(session.Data.Recent(false).First()==dashItems[1].id && session.Data.Recent(true).SequenceEqual(commentRecent),"Wrong quick history");
        Check(await core.ExecuteScriptAsync(@"(()=>{
          const el=document.querySelector('.CopilotInputObjectiveCard-input [contenteditable]');
          const pasted=el.innerHTML;
          return el===document.activeElement && document.execCommand('insertText',false,'next') &&
            document.execCommand('undo') && el.innerHTML===pasted &&
            document.execCommand('undo') && el.innerHTML===window.draftBefore &&
            document.execCommand('redo') && el.innerHTML===pasted && document.execCommand('undo');
        })()")=="true","Dash undo/redo changed earlier typing or formatting");
        menu=await OpenTemplateMenu(form,tab.View,"dash");
        Check(menu.Items[0].AccessibleName==dashItems[1].title,"Dash quick ordering after insertion");
        menu.Items[5].PerformClick(); menu.Close();
        hub=await WaitForPopup(form,field);
        await WaitFor(hub,"current==='templates' && document.querySelector('.actions .primary')?.textContent==='Dash に挿入'","Dash arrow picker missing");
        await hub.CoreWebView2.ExecuteScriptAsync("byId('close').click()");
        await WaitClosed(form,field);
        await core.ExecuteScriptAsync("document.querySelector('[data-petal-dash]').dispatchEvent(new MouseEvent('click',{ctrlKey:true}))");
        hub=await WaitForPopup(form,field);
        await WaitFor(hub,"current==='templates' && document.querySelector('.actions .primary')","Dash target");
        await hub.CoreWebView2.ExecuteScriptAsync("document.querySelector('.actions .primary').click()");
        await WaitClosed(form,field);
        Check(session.Data.Recent(false).First()==session.Data.Templates.First().id,"Dash recent order");
        await WaitFor(tab.View,"document.querySelector('.CopilotInputObjectiveCard-input').innerText.length>10 && document.querySelector('#reply').value==='changed'","Dash paste isolation");
        Check(await core.ExecuteScriptAsync(@"document.execCommand('undo') &&
            document.querySelector('.CopilotInputObjectiveCard-input [contenteditable]').innerHTML===window.draftBefore")=="true","Dash library undo");
        Program.Log("verify-comment-quick-ctrl-variables-stale-dash-quick-arrow-ctrl-recents");
    }

    internal static async Task Verify(BrowserForm form, AppSession session)
    {
        const string story = "https://app.asana.com/1/123/inbox/345/item/67/story/89";
        Check(BrowserForm.AsanaLink("  " + story + "  ") == story, "Valid clipboard link rejected");
        foreach (var bad in new[]{"http://app.asana.com/0/1/2", "https://app.asana.com.evil.invalid/",
            "https://app.asana.com@evil.invalid/","https://app.asana.com:9443/",story+"\nmore","javascript:void(0)", "https://bad@ app.asana.com/"})
            Check(BrowserForm.AsanaLink(bad) == null, "Invalid clipboard URL accepted");
        string raw = "● 「テスト」の受信トレイ - 修正 - 確認 - Asana";
        Check(BrowserForm.ShortTitle(raw, null, true) == "● 修正 - 確認" && BrowserForm.ShortTitle(raw, "ABC", false)==raw, "Auto title fallback");
        var tab = TransferTests.Tabs(form).Single();
        var core = tab.View.CoreWebView2;
        string old = await core.ExecuteScriptAsync("document.title");
        await VerifyPageSettings(form,tab.View);
        await core.ExecuteScriptAsync(@"(() => {
          let node=document.createElement('div');node.id='featuresFixture';
          node.innerHTML='<div class=TaskPane><div class=TaskPaneTitle><textarea>タスク A</textarea></div></div>'+
            '<div class=CommentComposer><div contenteditable=true>skip</div><button aria-label=@メンション></button></div>'+
            '<div class=CopilotInputObjectiveCard-container><div class=CopilotInputObjectiveCard-input><div contenteditable=true>draft</div></div>'+
            '<div class=CopilotInputObjectiveCard-inputActions><button aria-label=@メンション></button></div></div>';
          document.body.prepend(node);document.title='受信トレイ - Asana';
        })()");
        for(int i=0;i<60 && tab.Header.Text!="タスク A";i++)await Task.Delay(60);
        Check(tab.Header.Text=="タスク A","Task name from open details not reflected");
        Check(await core.ExecuteScriptAsync("document.querySelectorAll('[data-petal-dash]').length===1 && !document.querySelector('.CommentComposer [data-petal-dash]')")=="true","Dash not isolated");
        Check(await core.ExecuteScriptAsync(BrowserForm.InsertScript("test"))=="false","Insertion without a target was allowed");
        await VerifyInsertions(form,session,tab);
        await VerifyEffects(tab.View);
        await core.ExecuteScriptAsync("document.querySelector('#featuresFixture').remove(); document.title="+old);
        await Task.Delay(550);
        Check(tab.Header.Text!="タスク A", "Task name not reset");
        Check(session.Data.Templates.Count>=2,"Missing shared templates");
        var appMenu = (System.Windows.Forms.ContextMenuStrip)typeof(BrowserForm)
            .GetField("appMenu", BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form);
        var commands = appMenu.Items.Cast<System.Windows.Forms.ToolStripItem>().ToList();
        var yellow=ModernMenu.HighlightColor("再起動",true);
        var purple=ModernMenu.HighlightColor("Dashテンプレート",true);
        var comment=ModernMenu.HighlightColor("コメント定型文",true);
        Check(yellow.R>=yellow.G && yellow.G>yellow.B && comment.B>comment.G && comment.G>comment.R &&
              purple.B>purple.R && purple.B>purple.G && yellow!=purple &&
              ModernMenu.HighlightColor("接続テスト",true)==ModernMenu.HighlightColor("接続テスト",false),
              "Application menu highlight colors");
        var tray = (System.Windows.Forms.ContextMenuStrip)typeof(AppSession)
            .GetField("menu", BindingFlags.NonPublic|BindingFlags.Instance).GetValue(session);
        Check(BrowserForm.ConnectivityUrl == "https://connectivity-test.asana.com/" &&
            BrowserForm.AsanaLink(BrowserForm.ConnectivityUrl) == null &&
            !NotificationBridge.Trusted(BrowserForm.ConnectivityUrl), "Connectivity site should not gain Asana page privileges");
        foreach (var menu in new[] {appMenu, tray}) {
            var items = menu.Items.Cast<System.Windows.Forms.ToolStripItem>().ToArray();
            Check(!items.Any(i => i.Text == "閲覧履歴"), "Browsing history command still present");
            Check(items.Skip(items.Length-3).Select(i=>i.Text).SequenceEqual(new[] {"接続テスト","再起動","終了"}),
                "Wrong application menu command order");
            if (menu == tray) form.Hide();
            items[items.Length-3].PerformClick();
            var tabs = TransferTests.Tabs(form);
            Check(form.Visible && tabs.Count==2 && tabs[0]==tab && tabs[1].Header.Selected,
                "Connectivity test did not select a new tab");
            await TransferTests.Ready(tabs[1]);
            Check(tabs[1].View.CoreWebView2.Source=="https://tests.petal.invalid/tabs.html?connectivity-test",
                "Unexpected connectivity fixture URL");
            await form.CloseGroup(tab,BrowserForm.TabGroup.After);
            Check(tabs.Single()==tab && tab.Header.Selected, "Original tab not preserved");
            // Simulate a tab refusing to close. No restart should be left armed.
            tab.ClosePending = true;
            try { items[items.Length-2].PerformClick(); }
            finally { tab.ClosePending = false; }
            Check(!session.Exiting && !session.RestartRequested && !tab.Closed, "Cancelled restart was armed");
        }
        foreach (var label in new[] { "API経由で通知取得", "受信トレイの新着マークを通知",
                                      "Windows通知を試験", "通知について" }) {
            Check(!commands.Any(i => i.Text == label), "Notification command left on the tab bar");
            Check(tray.Items.Cast<System.Windows.Forms.ToolStripItem>().Count(i => i.Text == label) == 0,
                "Unexpected tray command");
        }
        var field = typeof(BrowserForm).GetField("hubView",BindingFlags.NonPublic|BindingFlags.Instance);
        Check(Program.TestMode, "Expected isolated settings");
        form.ShowHub("settings");
        WebView2 hub = null;
        for(int i=0;i<100;i++){
            await Task.Delay(70);
            hub = (WebView2)field.GetValue(form);
            if(hub!=null && hub.Visible && hub.CoreWebView2!=null &&
                await hub.CoreWebView2.ExecuteScriptAsync("!!document.querySelector('[data-setting=autoUpdate]')")=="true")break;
        }
        Check(hub!=null && hub.Visible && hub.CoreWebView2.Source=="about:blank","Local settings hub did not open");
        Check(hub.Bounds == form.OverlayBounds, "Settings cover the caption or miss part of the content");
        TabLayoutTests.CheckCaption(form, true);
        await VerifyHub(hub, session);
        await hub.CoreWebView2.ExecuteScriptAsync("document.getElementById('close').click()");
        for(int i=0;i<50 && field.GetValue(form)!=null;i++)await Task.Delay(30);
        Check(field.GetValue(form)==null, "Hub failed to close");
        TabLayoutTests.CheckCaption(form, false);
        Check(tab.View.Enabled, "Closing hub did not re-enable original tab");
        commands.Single(i => i.Text == "Dashテンプレート").PerformClick();
        hub = await WaitForPopup(form, field);
        await WaitFor(hub, "byId('heading').textContent==='Dash テンプレート' && byId('nav').hidden && byId('back-settings').hidden && document.querySelector('.template-title') && !document.querySelector('.actions .primary')",
            "Tab menu did not open standalone template management");
        await hub.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('.filter')[2].click()");
        await WaitFor(hub,"scope==='recent' && selected===data.recentDash[0] && !selected.startsWith('comment:')","Dash recent items");
        await hub.CoreWebView2.ExecuteScriptAsync("byId('close').click()");
        for(int i=0;i<50 && field.GetValue(form)!=null;i++) await Task.Delay(30);
        Check(field.GetValue(form)==null && tab.View.Enabled,"Tab menu template popup did not close");
        form.ShowHub("templates",tab);
        hub = await WaitForPopup(form, field);
        await WaitFor(hub, "byId('nav').hidden && byId('back-settings').hidden && document.querySelector('.actions .primary')?.textContent==='Dash に挿入'", "Direct Dash popup mixed with settings");
        await hub.CoreWebView2.ExecuteScriptAsync("document.querySelector('.toolbar .primary').click()");
        await WaitFor(hub, "getComputedStyle(byId('rail')).display==='none' && document.querySelector('.editor')", "Editor still showed the library rail");
        await hub.CoreWebView2.ExecuteScriptAsync("document.querySelector('.edit-buttons .btn').click();byId('close').click()");
        for(int i=0;i<50 && field.GetValue(form)!=null;i++) await Task.Delay(30);
        Check(field.GetValue(form)==null && tab.View.Enabled,"Dash popup did not close");
        await VerifyStartupPages(form,session);
        Program.Log("verify-links-task-name-dash-settings");
    }
}
