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

    static async Task VerifyHub(WebView2 hub, AppSession session)
    {
        Check(Program.TestMode && hub.CoreWebView2.Source == "about:blank", "Hub fixture not isolated");
        await VerifyAutomaticChecks();
        var core = hub.CoreWebView2;
        await WaitFor(hub, "[...document.querySelectorAll('#nav button')].map(b=>b.textContent).join(',')==='基本,外観,プライバシー,閲覧履歴,Dash テンプレート,コメント定型文,情報'", "Navigation order");
        await VerifyLibraryMotion(hub,"settings","comments");
        await core.ExecuteScriptAsync("document.querySelector('.group .btn').click()");
        await WaitFor(hub, "byId('transfer').open && byId('conflicts').hidden", "Export selection");
        await core.ExecuteScriptAsync("byId('cancel-transfer').click();document.querySelectorAll('.group .btn')[1].click()");
        await WaitFor(hub, "byId('transfer').open && !byId('conflicts').hidden && !byId('prefer-file').checked", "Import priority");
        await core.ExecuteScriptAsync("byId('cancel-transfer').click();document.querySelector('#nav [data-page=info]').click();document.querySelector('.about button').click()");
        await WaitFor(hub, "data.result && document.querySelector('.about .version').textContent.includes(data.version)", "Version / manual check");
        await core.ExecuteScriptAsync("document.querySelector('#nav [data-page=appearance]').click();document.querySelector('[data-setting=vertical]').click()");
        await WaitFor(hub, "data.settings.vertical && data.settings.compact && !pending && !document.querySelector('[data-setting=compact]').disabled", "Vertical layout");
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
        await core.ExecuteScriptAsync(@"for (const key of ['comments','templates','comments']) {
            document.querySelector('#nav [data-page='+key+']').click();
            byId('back-settings').click();
        }");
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
                    !fire(document.querySelector('[data-awa-" + icon + @"] img'));
            })()")=="true","Only the template icon should suppress the context menu");
        } else await view.CoreWebView2.ExecuteScriptAsync("document.querySelector('[data-awa-"+icon+"]').click()");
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
            const mark = document.querySelector('[data-awa-" + icon + @"] img');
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
        var tint=ModernMenu.HighlightColor(comments?"コメント定型文":"Dashテンプレート",true);
        var hex=String.Format("#{0:x2}{1:x2}{2:x2}",tint.R,tint.G,tint.B);
        Check(await hub.CoreWebView2.ExecuteScriptAsync("getComputedStyle(panel).getPropertyValue('--tint').trim()==='"+hex+"'")=="true",
            icon+" menu and library colors differ");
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
            string hidden="!document.querySelector('[data-awa-"+icon+"]') && !!document.querySelector('[data-awa-"+other+"]')";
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
                await WaitFor(tab.View,"!document.querySelector('[data-awa-dash],[data-awa-comment]')","Both icons hidden");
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
                await WaitFor(tab.View,"document.querySelector('[data-awa-"+icon+"]') && !document.querySelector('[data-awa-"+other+"]')","Restored wrong icon");
                session.SetTemplateIcon(!comments,DateTime.MinValue);
            }
            await WaitFor(tab.View,"document.querySelectorAll('[data-awa-comment]').length===1 && document.querySelectorAll('[data-awa-dash]').length===1","Icon not restored");
        }
        Program.Log("verify-"+icon+"-context-hide-restore");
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
        await WaitFor(tab.View,"document.querySelectorAll('[data-awa-comment]').length===1 && document.querySelector('#reply+button+[data-awa-comment] img')","Comment button not beside appreciation");
        await WaitFor(tab.View,@"(img=>img.naturalWidth>0 && img.src.startsWith('data:image/png;base64,') &&
            img.src===document.querySelector('[data-awa-dash] img')?.src)(document.querySelector('[data-awa-comment] img'))",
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
        const string ctrl="document.querySelector('[data-awa-comment]').dispatchEvent(new MouseEvent('click',{ctrlKey:true}))";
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
        await WaitFor(tab.View,@"(v=>/\d{4}\/\d\d\/\d\d/.test(v) && v.includes('タスク A担当 Ahttps://tests.asana-wa.invalid/1/123/project/456/task/789') && !v.includes('?foo') && !v.includes('{{'))(document.querySelector('#reply').value)","Variables not expanded");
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
        await core.ExecuteScriptAsync("document.querySelector('[data-awa-dash]').dispatchEvent(new MouseEvent('click',{ctrlKey:true}))");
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
        await VerifyInsertions(form,session,tab);
        await core.ExecuteScriptAsync("document.querySelector('#featuresFixture').remove(); document.title="+old);
        await Task.Delay(550);
        Check(tab.Header.Text!="タスク A", "Task name not reset");
        Check(session.Data.Templates.Count>=2,"Missing shared templates");
        var appMenu = (System.Windows.Forms.ContextMenuStrip)typeof(BrowserForm)
            .GetField("appMenu", BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form);
        var commands = appMenu.Items.Cast<System.Windows.Forms.ToolStripItem>().ToList();
        var blue=ModernMenu.HighlightColor("再起動",true);
        var yellow=ModernMenu.HighlightColor("接続テスト",true);
        var teal=ModernMenu.HighlightColor("コメント定型文",true);
        var purple=ModernMenu.HighlightColor("Dashテンプレート",true);
        Check(blue.B>blue.G && blue.G>blue.R && yellow.R>yellow.G && yellow.G>yellow.B &&
            purple.B>purple.R && purple.R>purple.G && teal.G>teal.B && teal.B>teal.R &&
            blue!=ModernMenu.HighlightColor("再起動",false),"Application menu highlight colors");
        var tray = (System.Windows.Forms.ContextMenuStrip)typeof(AppSession)
            .GetField("menu", BindingFlags.NonPublic|BindingFlags.Instance).GetValue(session);
        Check(BrowserForm.ConnectivityUrl == "https://connectivity-test.asana.com/" &&
            BrowserForm.AsanaLink(BrowserForm.ConnectivityUrl) == null &&
            !NotificationBridge.Trusted(BrowserForm.ConnectivityUrl), "Connectivity site should not gain Asana page privileges");
        foreach (var menu in new[] {appMenu, tray}) {
            var items = menu.Items.Cast<System.Windows.Forms.ToolStripItem>().ToArray();
            Check(items.Skip(items.Length-3).Select(i=>i.Text).SequenceEqual(new[] {"接続テスト","再起動","終了"}),
                "Wrong application menu command order");
            if (menu == tray) form.Hide();
            items[items.Length-3].PerformClick();
            var tabs = TransferTests.Tabs(form);
            Check(form.Visible && tabs.Count==2 && tabs[0]==tab && tabs[1].Header.Selected,
                "Connectivity test did not select a new tab");
            await TransferTests.Ready(tabs[1]);
            Check(tabs[1].View.CoreWebView2.Source=="https://tests.asana-wa.invalid/tabs.html?connectivity-test",
                "Unexpected connectivity fixture URL");
            await form.CloseGroup(tab,BrowserForm.TabGroup.After);
            Check(tabs.Single()==tab && tab.Header.Selected, "Original tab not preserved");
            // Simulate a tab refusing to close. No restart should be left armed.
            tab.ClosePending = true;
            try { items[items.Length-2].PerformClick(); }
            finally { tab.ClosePending = false; }
            Check(!session.Exiting && !session.RestartRequested && !tab.Closed, "Cancelled restart was armed");
        }
        foreach (var label in new[] { "受信トレイの新着を本文付きで個別通知", "受信トレイの新着マークを通知",
                                      "Windows通知を試験", "通知について" }) {
            Check(!commands.Any(i => i.Text == label), "Notification command left on the tab bar");
            Check(tray.Items.Cast<System.Windows.Forms.ToolStripItem>().Count(i => i.Text == label) == 0,
                "Unexpected tray command");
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
        Program.Log("verify-links-task-name-dash-settings");
    }
}
