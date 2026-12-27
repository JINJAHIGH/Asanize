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
        var tray = (System.Windows.Forms.ContextMenuStrip)typeof(AppSession)
            .GetField("menu", BindingFlags.NonPublic|BindingFlags.Instance).GetValue(session);
        int confirmations = 0;
        bool approve = false;
        bridge.ConfirmEnable = (owner, message) => { confirmations++; return approve; };
        try {
            foreach (var id in new[] { "stories", "unread" }) {
                string label = id=="stories" ? "受信トレイの新着を本文付きで個別通知" : "受信トレイの新着マークを通知";
                string file = System.IO.Path.Combine(directory, "notify-" + id + ".enabled");
                var item = tray.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().Single(i=>i.Text==label);
                string control = "document.querySelector('[data-setting="+id+"]')";
                string value = "!pending && " + control + ".getAttribute('aria-checked')===";
                await WaitFor(hub,value+"'false'","New subscription not initially off");
                Check(!item.Checked && !System.IO.File.Exists(file),"Unexpected saved subscription");

                approve=false;
                await core.ExecuteScriptAsync(control + ".click()");
                await WaitFor(hub,value+"'false'","Cancelled activation changed control");
                Check(!item.Checked && !System.IO.File.Exists(file),"Cancelled activation persisted");
                approve=true;
                await core.ExecuteScriptAsync(control + ".click()");
                await WaitFor(hub,value+"'true'","Privacy switch failed to enable");
                Check(item.Checked && System.IO.File.ReadAllText(file)=="1","Settings to tray / disk");
                item.PerformClick();
                await WaitFor(hub,value+"'false'","Tray disable did not reach open popup");
                Check(!item.Checked && !System.IO.File.Exists(file),"Tray disable did not persist");
                item.PerformClick();
                await WaitFor(hub,value+"'true'","Tray enable did not reach open popup");
                Check(item.Checked && System.IO.File.Exists(file),"Tray enable did not persist");
                await core.ExecuteScriptAsync(control + ".click()");
                await WaitFor(hub,value+"'false'","Privacy switch failed to disable");
                Check(!item.Checked && !System.IO.File.Exists(file),"Settings disable did not persist");
            }
            Check(confirmations==6,"Enable confirmation missing or disabling asked unexpectedly");
            string blocked = System.IO.Path.Combine(directory,"notify-stories.enabled");
            System.IO.Directory.CreateDirectory(blocked);
            try {
                await core.ExecuteScriptAsync("document.querySelector('[data-setting=stories]').click()");
                await WaitFor(hub,"!pending && !byId('alert').hidden && !data.inbox.stories && !data.inbox.unread",
                    "Failed save must keep the previous state");
            } finally { System.IO.Directory.Delete(blocked); }
            Program.Log("verify-inbox-switch-tray-sync-confirm-cancel-persistence-failure");
        } finally { bridge.ConfirmEnable = confirm; }
    }

    static async Task VerifyHub(WebView2 hub, AppSession session)
    {
        Check(Program.TestMode && hub.CoreWebView2.Source == "about:blank", "Hub fixture not isolated");
        await VerifyAutomaticChecks();
        var core = hub.CoreWebView2;
        await WaitFor(hub, "[...document.querySelectorAll('#nav button')].map(b=>b.textContent).join(',')==='基本,外観,プライバシー,閲覧履歴,テンプレート,情報'", "Navigation order");
        await core.ExecuteScriptAsync("document.querySelector('.group .btn').click()");
        await WaitFor(hub, "byId('transfer').open && byId('conflicts').hidden", "Export selection");
        await core.ExecuteScriptAsync("byId('cancel-transfer').click();document.querySelectorAll('.group .btn')[1].click()");
        await WaitFor(hub, "byId('transfer').open && !byId('conflicts').hidden && !byId('prefer-file').checked", "Import priority");
        await core.ExecuteScriptAsync("byId('cancel-transfer').click();document.querySelector('#nav [data-page=info]').click();document.querySelector('.about button').click()");
        await WaitFor(hub, "data.result && document.querySelector('.about .version').textContent.includes(data.version)", "Version / manual check");
        await core.ExecuteScriptAsync("document.querySelector('#nav [data-page=appearance]').click();document.querySelector('[data-setting=vertical]').click()");
        await WaitFor(hub, "data.settings.vertical && !pending && !document.querySelector('[data-setting=compact]').disabled", "Vertical layout");
        await core.ExecuteScriptAsync("document.querySelector('[data-setting=horizontal]').click()");
        await WaitFor(hub, "!data.settings.vertical && !pending", "Horizontal layout");
        await core.ExecuteScriptAsync("document.querySelector('#nav [data-page=privacy]').click();document.querySelector('[data-setting=windowsNotifications]').click()");
        await WaitFor(hub, "!pending && document.querySelector('[data-setting=backgroundNotifications]').disabled", "Master switch");
        Check(!session.Notifications.TestWindowsNotification(), "Master switch leaked notification");
        await core.ExecuteScriptAsync("document.querySelector('[data-setting=windowsNotifications]').click()");
        await WaitFor(hub, "!pending && data.settings.windowsNotifications", "Master switch restore");
        await WaitFor(hub, "document.querySelectorAll('.notification-tools button').length===2 && document.querySelector('.nav-item svg path').getAttribute('d').length>50",
            "Notification tools or Font Awesome icons missing");
        await VerifyInboxSwitches(hub,session);
        await core.ExecuteScriptAsync("document.querySelector('[data-setting=aboutNotifications]').click()");
        await WaitFor(hub, "document.querySelector('#notice').open && document.querySelector('#notice-text').textContent.includes('プライバシーモード')",
            "Notification status is not available from settings");
        await core.ExecuteScriptAsync("document.querySelector('#dismiss-notice').click()");
        bool original = session.Data.Settings.privacy;
        foreach (bool state in new[] { !original, original }) {
            await core.ExecuteScriptAsync("document.querySelector('[data-setting=privacy]').click()");
            await WaitFor(hub, "document.querySelector('[data-setting=privacy]').getAttribute('aria-checked')==='" +
                (state ? "true" : "false") + "'", "Privacy switch did not refresh");
            Check(session.Notifications.Privacy == state && session.Data.Settings.privacy == state, "Privacy state mismatch");
        }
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
        await core.ExecuteScriptAsync("document.querySelector('#nav [data-page=history]').click()");
        await WaitFor(hub, "document.querySelectorAll('.visit').length===2 && document.querySelector('.visit .source').textContent==='受信トレイ' && document.querySelectorAll('.source')[1].textContent==='直接リンク'", "History source badges");
        await core.ExecuteScriptAsync(@"const search=document.querySelector('.toolbar input');
            search.value='Direct';search.dispatchEvent(new Event('input'))");
        await WaitFor(hub, "document.querySelectorAll('.visit').length===1 && !document.querySelector('.visit .inbox')", "History search failed");
        await core.ExecuteScriptAsync("document.querySelector('.toolbar .danger').click();document.querySelector('#proceed').click()");
        await WaitFor(hub, "!document.querySelector('.visit')", "History clear failed");
        Check(!session.Data.History.Any(),"History remained in test profile");
        Program.Log("verify-hub-privacy-template-save-favorite-edit-cancel-delete");
    }

    internal static async Task Verify(BrowserForm form, AppSession session)
    {
        const string story = "https://app.asana.com/1/123/inbox/345/item/67/story/89";
        Check(BrowserForm.IsTaskPage(story) && BrowserForm.IsTaskPage("https://app.asana.com/1/123/project/45/task/67") &&
            BrowserForm.IsTaskPage("https://app.asana.com/0/1/2/f") && !BrowserForm.IsTaskPage("https://app.asana.com/1/123/inbox/345"),
            "History routing");
        Check(BrowserForm.AsanaLink("  " + story + "  ") == story, "Valid clipboard link rejected");
        foreach (var bad in new[]{"http://app.asana.com/0/1/2", "https://app.asana.com.evil.invalid/",
            "https://app.asana.com@evil.invalid/","https://app.asana.com:9443/",story+"\nmore","javascript:void(0)", "https://bad@ app.asana.com/"})
            Check(BrowserForm.AsanaLink(bad) == null, "Invalid clipboard URL accepted");
        string raw = "● 「テスト」の受信トレイ - 修正 - 確認 - Asana";
        Check(BrowserForm.ShortTitle(raw, null, true) == "● 修正 - 確認" && BrowserForm.ShortTitle(raw, "ABC", false)==raw, "Auto title fallback");
        var tab = TransferTests.Tabs(form).Single();
        var core = tab.View.CoreWebView2;
        string old = await core.ExecuteScriptAsync("document.title");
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
        Check(await core.ExecuteScriptAsync("document.querySelectorAll('[data-awa-dash]').length===1 && !document.querySelector('.CommentComposer [data-awa-dash]')")=="true","Dash not isolated");
        Check(await core.ExecuteScriptAsync(BrowserForm.InsertScript("test"))=="false","Insertion without a target was allowed");
        await core.ExecuteScriptAsync("document.querySelector('#featuresFixture').remove(); document.title="+old);
        await Task.Delay(550);
        Check(tab.Header.Text!="タスク A", "Task name not reset");
        Check(session.Data.Templates.Count>=2,"Missing shared templates");
        var appMenu = (System.Windows.Forms.ContextMenuStrip)typeof(BrowserForm)
            .GetField("appMenu", BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form);
        var commands = appMenu.Items.Cast<System.Windows.Forms.ToolStripItem>().ToList();
        var tray = (System.Windows.Forms.ContextMenuStrip)typeof(AppSession)
            .GetField("menu", BindingFlags.NonPublic|BindingFlags.Instance).GetValue(session);
        foreach (var label in new[] { "受信トレイの新着を本文付きで個別通知", "受信トレイの新着マークを通知",
                                      "Windows通知を試験", "通知について" }) {
            Check(!commands.Any(i => i.Text == label), "Notification command left on the tab bar");
            Check(tray.Items.Cast<System.Windows.Forms.ToolStripItem>().Count(i => i.Text == label) == 1,
                "Missing or duplicate tray command");
        }
        var field = typeof(BrowserForm).GetField("hubView",BindingFlags.NonPublic|BindingFlags.Instance);
        Check(Program.TestMode, "Expected isolated settings");
        session.Data.Record("Direct", "https://app.asana.com/1/123/project/45/task/67");
        session.Data.Record("Inbox", story);
        form.ShowHub("settings");
        WebView2 hub = null;
        for(int i=0;i<100;i++){
            await Task.Delay(70);
            hub = (WebView2)field.GetValue(form);
            if(hub!=null && hub.Visible && hub.CoreWebView2!=null &&
                await hub.CoreWebView2.ExecuteScriptAsync("!!document.querySelector('[data-setting=autoUpdate]')")=="true")break;
        }
        Check(hub!=null && hub.Visible && hub.CoreWebView2.Source=="about:blank","Local settings hub did not open");
        await VerifyHub(hub, session);
        await hub.CoreWebView2.ExecuteScriptAsync("document.getElementById('close').click()");
        for(int i=0;i<50 && field.GetValue(form)!=null;i++)await Task.Delay(30);
        Check(field.GetValue(form)==null, "Hub failed to close");
        Check(tab.View.Enabled, "Closing hub did not re-enable original tab");
        commands.Single(i => i.Text == "Dashテンプレート").PerformClick();
        hub = await WaitForPopup(form, field);
        await WaitFor(hub, "byId('heading').textContent==='Dash テンプレート' && byId('nav').hidden && byId('back-settings').hidden && document.querySelector('.template-title') && !document.querySelector('.actions .primary')",
            "Tab menu did not open standalone template management");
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
        Program.Log("verify-links-task-name-dash-settings");
    }
}
