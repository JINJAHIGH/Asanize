// Runs entirely in test-owned directories. No WebView, account or clipboard access.
using System;
using System.IO;
using System.Linq;
using System.Text;

internal static class LocalDataTests
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("LocalData: " + message);
    }

    static StoragePaths ExistingUser(string root, string name)
    {
        Directory.CreateDirectory(Path.Combine(root, name, "templates"));
        return new StoragePaths(root, name);
    }

    static void VerifyStartup(string root)
    {
        var paths = new StoragePaths(root, "pages");
        var data = new LocalData(paths);
        var o = data.Settings.Copy();
        Check(o.theme=="system" && o.animations && o.tabs && o.commentIcon && o.dashIcon &&
            !o.rocket && !o.developer && o.startupMode=="home" &&
            o.homepage=="https://app.asana.com/","appearance and startup defaults");
        o.startupMode="pages";
        Invalid(()=>data.Update(o),"empty startup list");
        o.startupPages=new[]{"https://example.org/one","https://app.asana.com/1/2/task/3"};
        foreach (string bad in new[]{"javascript:alert(1)","file:///x","https://user@test.invalid/","http://test.invalid/","https://a\\@b/",
            "https://bad-asana.com/","https://app.asana.com.evil.example/","https://example.org/",
            "https://app.asana.com:8443/","https://app.asana.com@other.example/","https://evil@asana.com/"}) {
            o.homepage=bad;
            Invalid(()=>data.Update(o),"unsafe homepage");
        }
        Check(Options.ValidHome("https://ASANA.com") && Options.ValidHome("https://www.asana.com:443/"),"Asana home rejected");
        o.homepage=o.startupPages[1];
        o.theme="dark";
        data.Update(o);
        data=new LocalData(paths);
        Check(data.Settings.startupPages.SequenceEqual(o.startupPages) && data.Settings.homepage==o.homepage &&
            data.Settings.theme=="dark","startup list reload");
        var settings=Path.Combine(paths.Settings,"settings.json");
        File.WriteAllText(settings,File.ReadAllText(settings).Replace(o.homepage,"https://other.example/"));
        var migrated=new LocalData(paths);
        Check(migrated.Settings.homepage==Options.DefaultHome && migrated.Settings.theme=="dark" &&
            String.IsNullOrEmpty(migrated.Warning),"old homepage must not invalidate other preferences");
        string file=Path.Combine(paths.Settings,"open-pages-"+Environment.MachineName+".json");
        data.StorePages(@"{""pages"":[""https://example.org/"",""https://app.asana.com/""],""active"":1,""prompt"":true}");
        Check(data.PreviousPages()==null,"restore without opt-in");
        o.startupMode="restore";
        data.Update(o);
        var saved=data.PreviousPages();
        Check(saved!=null && saved.prompt && saved.active==1 && saved.pages.Length==2,"recovery snapshot");
        data.StorePages(@"{""pages"":[""https://app.asana.com/?access_token=x""]}");
        Check(data.PreviousPages()==null,"sign-in tokens");
        data.StorePages(@"{""pages"":[""https://app.asana.com/""],""active"":5}");
        Check(data.PreviousPages()==null,"out of bounds session");
        data.StorePages("broken");
        Check(data.PreviousPages()==null,"corrupt snapshot");
        data.StorePages(null);
        Check(!File.Exists(file) && data.PreviousPages()==null,"missing snapshot");
    }

    static void Invalid(Action action, string message)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("LocalData: accepted " + message);
    }

    static void VerifyMigration(string root)
    {
        string oldStore = Path.Combine(root, "old", "WebView2");
        string newStore = Path.Combine(root, "new", "WebView2");
        Directory.CreateDirectory(oldStore);
        File.WriteAllText(Path.Combine(oldStore, "fixture"), "first");
        StoragePaths.AdoptDirectory(oldStore, newStore);
        Check(!Directory.Exists(oldStore) && File.ReadAllText(Path.Combine(newStore, "fixture")) == "first",
            "Renamed profile did not keep its data");
        Directory.CreateDirectory(oldStore);
        File.WriteAllText(Path.Combine(oldStore, "fixture"), "second");
        StoragePaths.AdoptDirectory(oldStore, newStore);
        Check(File.ReadAllText(Path.Combine(newStore, "fixture")) == "first" &&
              File.ReadAllText(Path.Combine(oldStore, "fixture")) == "second", "Profile collision");
        string legacy = Path.Combine(root, "legacy");
        string personal = Path.Combine(legacy, "personal-templates");
        string file = Guid.NewGuid().ToString("N") + ".md";
        Directory.CreateDirectory(personal);
        File.WriteAllText(Path.Combine(personal, file), "# 旧版\n<!-- category: 自分用 -->\n\n## 本文");
        File.WriteAllText(Path.Combine(personal, "unrelated.md"), "unrelated");
        File.WriteAllText(Path.Combine(legacy, "notify-stories.enabled"), "1");
        File.WriteAllText(Path.Combine(legacy, "notify-unread.enabled"), "1");
        File.WriteAllText(Path.Combine(legacy, "task-history.json"), "[]");
        File.WriteAllText(Path.Combine(legacy, "favorites.json"), "[]");
        string shared = Path.Combine(root, "shared-public");
        Directory.CreateDirectory(shared);
        File.WriteAllText(Path.Combine(shared, "example.md"), "custom");
        string name = "テスト 1";
        var paths = new StoragePaths(root, name, legacy);
        Check(!paths.Unavailable && paths.Settings == Path.Combine(root, name, "Settings") &&
              paths.Personal == Path.Combine(root, name, "templates") && paths.Shared == shared, "per-user target");
        var data = new LocalData(paths);
        var dash = data.Templates.Single(t => !t.shared);
        var comment = data.Comments.Single(t => !t.shared);
        Check(data.Templates.Single(t => t.shared).body == "custom" && dash.body != "## 本文" &&
              File.Exists(Path.Combine(personal, file)) && File.Exists(Path.Combine(personal, "unrelated.md")),
              "existing share changed or old templates moved");
        Check(Directory.GetFiles(Path.Combine(paths.Personal, "dash_prompt"), "*.md").Length == 1 &&
              Directory.GetFiles(Path.Combine(paths.Personal, "comments"), "*.md").Length == 1, "missing personal examples");
        data.Save(dash.id, "編集後", "個人", "自分専用");
        data.Delete(comment.id);
        foreach (var f in new[]{"notify-stories.enabled","notify-unread.enabled","favorites.json"})
            Check(File.Exists(Path.Combine(paths.Settings,f)) && !File.Exists(Path.Combine(legacy,f)), "option migration");
        Check(File.ReadAllText(Path.Combine(legacy, "task-history.json")) == "[]" &&
              !File.Exists(Path.Combine(paths.Settings, "task-history.json")), "retired history migrated");
        data.Update(new Options { privacy = true });
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "{}");
        var again = new LocalData(new StoragePaths(root, name, legacy));
        Check(again.Settings.privacy && File.Exists(Path.Combine(legacy, "settings.json")),
            "legacy data was reimported");
        Check(again.Templates.Single(t => !t.shared).body == "自分専用" && !again.Comments.Any(),
            "edited or deleted personal examples restored");
        var other = new LocalData(new StoragePaths(root, "別ユーザー"));
        Check(!other.Settings.privacy && other.Templates.Single(t => t.shared).body == "custom" &&
              other.Templates.Single(t => !t.shared).body == dash.body && other.Comments.Single().body == comment.body,
              "accounts not isolated");
        var blocked = new StoragePaths(Path.Combine(legacy, "settings.json"), "blocked");
        var offline = new LocalData(blocked);
        Check(blocked.Unavailable && !offline.Settings.clipboard && offline.Settings.privacy &&
            offline.Templates.Any() && offline.Templates.All(t => t.shared), "unavailable profile did not fail closed");
        Invalid(()=>offline.Update(new Options()),"fallback settings write");
    }

    static void VerifyPreferences(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "shared-public"));
        var p = ExistingUser(root, "from");
        const string retired = "\"history\":true,\"tripleCelebration\":true,\"celebrationCount\":1000000,";
        var retiredKeys = new[] {"\"history\"", "\"tripleCelebration\"", "\"celebrationCount\""};
        File.WriteAllText(Path.Combine(p.Settings,"settings.json"),
            "{"+retired+"\"rocket\":true,\"clipboard\":false,\"privacy\":false,\"compact\":false,\"vertical\":true,\"autoName\":true}");
        var a = new LocalData(p);
        Check(a.Settings.windowsNotifications && a.Settings.backgroundNotifications && a.Settings.autoUpdate &&
            a.Settings.rocket && a.Settings.vertical && !a.Settings.clipboard && String.IsNullOrEmpty(a.Warning), "Upgrade defaults");
        var id = a.Save(null,"タイトル","カテゴリ","## Body");
        a.Favorite(id);
        var file = Path.Combine(root,"prefs.json");
        var scope = new TransferScope { settings=true, templates=true, favorites=true };
        a.Export(file,scope);
        Check(File.ReadAllText(file).Contains("Petal/preferences/1"), "Petal export format");
        Check(!retiredKeys.Any(File.ReadAllText(file).Contains), "Retired option exported");
        var target = ExistingUser(root, "to");
        var b = new LocalData(target);
        b.Update(new Options { privacy=true, windowsNotifications=false, autoUpdate=false });
        b.Import(file,scope);
        b = new LocalData(target);
        Check(b.Settings.privacy && !b.Settings.windowsNotifications && !b.Settings.autoUpdate && b.Settings.vertical &&
            b.Settings.rocket &&
            b.Templates.Single().favorite && b.Templates.Single().body=="## Body","Prefer current");
        b.Save(id,"編集済み","カテゴリ","local");
        b.Import(file,scope);
        Check(b.Templates.Single().body=="local","Local edit lost");
        scope.preferFile=true;
        File.WriteAllText(file, File.ReadAllText(file).Replace("Petal/preferences/1","Asana-WA/preferences/1")
            .Replace("\"settings\":{", "\"settings\":{"+retired));
        Check(File.ReadAllText(file).Contains(retired), "Missing old options in import fixture");
        b.Import(file,scope);
        b = new LocalData(target);
        Check(!b.Settings.privacy && b.Settings.windowsNotifications && b.Settings.autoUpdate && b.Settings.rocket &&
            b.Templates.Single().body=="## Body","Prefer import");
        Check(!retiredKeys.Any(File.ReadAllText(Path.Combine(target.Settings,"settings.json")).Contains) &&
            !File.Exists(Path.Combine(target.Settings,"task-history.json")), "Retired data restored on import");
        File.WriteAllText(file,File.ReadAllText(file).Replace(id,"../bad"));
        Invalid(()=>b.Import(file,scope),"Unsafe template ID");
        a.Export(file,new TransferScope { settings=true });
        Check(!File.ReadAllText(file).Contains("## Body"), "Scope leak");
        Invalid(()=>b.Import(file,scope),"Missing section");
        string folder = Path.Combine(root,"startup-test");
        var startup = new StartupLink(folder,root,p.Settings);
        startup.Initialize();
        Check(!startup.Enabled && startup.Warning != null, "Missing launcher must not register");
        Invalid(()=>startup.Set(true),"Missing launcher");
        File.WriteAllText(Path.Combine(root,"Petal_START.cmd"),"");
        startup.Initialize();
        Check(startup.Enabled && startup.Warning == null, "Default startup and retry");
        string link = Path.Combine(folder,"Petal.lnk");
        File.WriteAllText(link,"old");
        new StartupLink(folder,root,target.Settings).Initialize();
        Check(File.ReadAllText(link)=="old","Initialization overwrote existing link");
        startup.Set(true);
        Check(startup.Enabled && new FileInfo(link).Length>100, "Shortcut overwrite");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        Check(shell.CreateShortcut(link).TargetPath == Path.Combine(root,"Petal_START.cmd"), "Wrong startup target");
        string distribution = Directory.CreateDirectory(Path.Combine(root, "配布 用")).FullName;
        string launcher = Path.Combine(distribution, "Petal_START.cmd");
        File.WriteAllText(launcher, "");
        var published = new StartupLink(folder, root, p.Settings, distribution);
        published.Initialize();
        Check(shell.CreateShortcut(link).TargetPath == launcher, "Old launcher not redirected to distribution");
        startup.Initialize();
        Check(shell.CreateShortcut(link).TargetPath == launcher, "Development launch replaced published registration");
        dynamic direct = shell.CreateShortcut(link);
        direct.TargetPath = Path.Combine(root, "Petal.exe");
        direct.Save();
        published.Initialize();
        Check(shell.CreateShortcut(link).TargetPath == launcher, "Direct executable link not migrated");
        dynamic other = shell.CreateShortcut(link);
        other.TargetPath = Path.Combine(root, "Petal.exe");
        other.Description = "Custom shortcut";
        other.Save();
        published.Initialize();
        Check(shell.CreateShortcut(link).Description == "Custom shortcut", "User shortcut overwritten");
        File.Delete(link);
        published.Initialize();
        Check(!published.Enabled, "Manually removed shortcut re-created");
        published.Set(true);
        Check(shell.CreateShortcut(link).TargetPath == launcher, "Startup setting bypassed distribution launcher");
        published.Set(false);
        string oldLink = Path.Combine(folder, "Asana WebApp.lnk");
        dynamic previous = shell.CreateShortcut(oldLink);
        previous.TargetPath = Path.Combine(root, "Asana-WebApp_START.cmd");
        previous.Save();
        published.Initialize();
        Check(!published.Enabled && File.Exists(oldLink), "Legacy migration ignored opt-out");
        var legacy = new StartupLink(folder, root, Directory.CreateDirectory(Path.Combine(root, "legacy")).FullName, distribution);
        legacy.Initialize();
        Check(!File.Exists(oldLink) && legacy.Enabled && shell.CreateShortcut(link).TargetPath == launcher,
              "Legacy startup migration");
        startup.Set(false); startup.Set(false);
        Check(!startup.Enabled,"Shortcut removal");
        new StartupLink(folder,root,p.Settings).Initialize();
        Check(!startup.Enabled,"Startup re-enabled after explicit opt-out");
        Check(ReleaseChecks.Latest(folder)==null && ReleaseChecks.Hour==3600000, "Update interval / empty folder");
        File.WriteAllText(Path.Combine(folder,"build-info.json"),"{\"version\":\"9.0.0\"}");
        File.WriteAllText(Path.Combine(folder,"Petal_v9.0.0.zip"),"");
        File.WriteAllText(Path.Combine(folder,"Petal_v9.0.0-beta.exe"),"");
        Check(ReleaseChecks.Latest(folder)==null,"Non-release files triggered an update");
        File.WriteAllText(Path.Combine(folder,"Petal_v0.9.1.exe"),"");
        File.WriteAllText(Path.Combine(folder,"Petal_v0.10.0.exe"),"");
        File.WriteAllText(Path.Combine(folder,"other-7.0.0.exe"),"");
        Check(ReleaseChecks.Latest(folder)==new Version(0,10,0),"Numerical version order");
    }

    static void VerifyRetiredHistory(string root)
    {
        var paths = new StoragePaths(root, "upgrade");
        string old = Path.Combine(paths.Settings, "task-history.json");
        string export = Path.Combine(root, "upgrade.json");
        var scope = new TransferScope { settings = true };
        File.WriteAllText(old, "PRIVATE");
        LocalData data;
        using (File.Open(old, FileMode.Open, FileAccess.Read, FileShare.None)) {
            data = new LocalData(paths);
            Check(String.IsNullOrEmpty(data.Warning), "Inaccessible retired history affected startup");
            data.ResetSettings("all");
            data.Export(export, scope);
        }
        Invalid(() => data.Export(old, scope), "export over legacy data");
        Check(File.ReadAllText(old) == "PRIVATE" && !File.ReadAllText(export).Contains("PRIVATE"),
            "Retired data changed or exported");
        data.EraseUserData(Path.Combine(root, "upgrade-profile"), Path.Combine(root, "upgrade-oauth"));
        Check(!File.Exists(old), "Explicit full erasure left retired data");
    }

    static void VerifyComments(string root)
    {
        var paths = ExistingUser(root, "comment");
        var data = new LocalData(paths);
        Check(data.Comments.Count >= 7 && data.Comments.All(t=>t.shared && !t.favorite),"Built-in comments");
        var shared = data.Comments.Last();
        var dash = data.Templates.First();
        var id = data.Save(shared.id,"返信","確認","{{今日}} ありがとうございます。",true);
        Invalid(()=>data.Save(id,"返信","確認","種類違い"),"Comment edit from Dash");
        data.Favorite(shared.id);
        data.RecordInsertion(dash.id);
        data.RecordInsertion(id);
        data.RecordInsertion(shared.id);
        data.RecordInsertion(id);
        data = new LocalData(paths);
        Check(data.Recent(true).SequenceEqual(new[]{id,shared.id}) &&
            data.Recent(false).Single()==dash.id,"Independent recent lists");
        var quick = data.QuickTemplates(true).ToList();
        Check(quick.Count==5 && quick[0].id==shared.id && quick[1].id==id,"Favorite then recent");
        var pinned = data.Templates.Last();
        data.Favorite(pinned.id);
        var dashQuick = data.QuickTemplates(false).ToList();
        Check(dashQuick.Count==5 && dashQuick[0].id==pinned.id && dashQuick[1].id==dash.id &&
            dashQuick.All(t=>data.Templates.Contains(t)) && data.QuickTemplates(true).SequenceEqual(quick),
            "Dash quick ranking and comment isolation");
        var dashOrder = dashQuick.Select(t=>t.id).Reverse().ToArray();
        var commentOrder = quick.Select(t=>t.id).Reverse().ToArray();
        data.SetQuickOrder(false,dashOrder);
        data.SetQuickOrder(true,commentOrder);
        data = new LocalData(paths);
        data.RecordInsertion(shared.id);
        Check(data.QuickTemplates(false).Select(t=>t.id).SequenceEqual(dashOrder) &&
              data.QuickTemplates(true).Select(t=>t.id).SequenceEqual(commentOrder),"Manual orders survive restart");
        Invalid(()=>data.SetQuickOrder(false,commentOrder),"Cross-library order");
        Invalid(()=>data.SetQuickOrder(true,Enumerable.Repeat(id,5).ToArray()),"Duplicate quick items");
        data.SetQuickOrder(false,new string[0]);
        Check(!data.HasQuickOrder(false) && data.HasQuickOrder(true) &&
              data.QuickTemplates(false).First().id==pinned.id,"Reset only Dash");
        var copy = new LocalData(ExistingUser(root, "second"));
        var scope = new TransferScope {templates=true, favorites=true};
        var file = Path.Combine(root, "comments.json");
        data.Export(file,scope);
        copy.Import(file,scope);
        Check(copy.Comments.Single(t=>!t.shared).id==id && copy.Comments.Single(t=>t.favorite).id==shared.id &&
            copy.Templates.All(t=>t.shared) && !copy.Recent(true).Any(),"Comment export and import isolation");
        data.Delete(id);
        Check(data.QuickTemplates(true).Count()==5 && data.QuickTemplates(true).All(t=>t.id!=id), "Deleted slot fallback");
        Check(!new LocalData(paths).Recent(true).Contains(id),"Deleted comment in recent");
        var folder = Path.Combine(paths.Shared,"comments","追加");
        Directory.CreateDirectory(folder);
        for(int i=0;i<12;i++) File.WriteAllText(Path.Combine(folder,i+".md"),"定型文 "+i);
        data.ReloadTemplates();
        foreach(var t in data.Comments) data.RecordInsertion(t.id);
        Check(data.Recent(true).Count()==10 && data.Recent(false).Single()==dash.id,"Recent limit");
    }

    static void VerifySharedFolders(string root)
    {
        string shared = Path.Combine(root,"shared-public");
        var paths = ExistingUser(root, "reader");
        var embedded = new LocalData(paths);
        Check(Directory.Exists(shared) && embedded.Templates.Count == 6 && embedded.Comments.Count == 8 &&
            embedded.Templates.First().category=="状況確認" && embedded.Comments.First().category=="返信",
            "Shared examples or category missing");
        Directory.Move(shared, shared + "-examples");
        string dash = Path.Combine(shared,"dash_prompt");
        string comments = Path.Combine(shared,"comments");
        Directory.CreateDirectory(dash);
        Directory.CreateDirectory(comments);
        File.WriteAllText(Path.Combine(shared,"readme.md"),"ignored");
        File.WriteAllText(Path.Combine(dash,"loose.md"),"ignored");
        File.WriteAllText(Path.Combine(comments,"loose.md"),"ignored");
        var empty = new LocalData(paths);
        Check(!empty.Comments.Any() && !empty.Templates.Any(),"Empty libraries must not introduce defaults or loose files");
        string review = Directory.CreateDirectory(Path.Combine(dash,"レビュー")).FullName;
        string plan = Directory.CreateDirectory(Path.Combine(dash,"計画")).FullName;
        string reply = Directory.CreateDirectory(Path.Combine(comments,"返信")).FullName;
        string first = Path.Combine(review,"01.MD");
        const string markdown = "# 依頼\r\n<!-- category: 旧分類 -->\r\n\r\n## 詳細";
        File.WriteAllText(first,markdown,Encoding.UTF8);
        File.WriteAllText(Path.Combine(plan,"01.md"),"別カテゴリ");
        File.WriteAllText(Path.Combine(reply,"01.md"),"別の種類");
        File.WriteAllText(Path.Combine(plan,"02.md"),"## 見出し\n\n本文");
        File.WriteAllText(Path.Combine(reply,"03.md"),"コメント");
        File.WriteAllText(Path.Combine(reply,"other.txt"),"ignored");
        Directory.CreateDirectory(Path.Combine(plan,"nested"));
        File.WriteAllText(Path.Combine(plan,"nested","skip.md"),"ignored");
        const string oldIds = @"[""shared:02"",""comment:shared:03""]";
        File.WriteAllText(Path.Combine(paths.Settings,"favorites.json"),oldIds);
        File.WriteAllText(Path.Combine(paths.Settings,"quick-templates.json"),oldIds);
        File.WriteAllText(Path.Combine(paths.Settings,"recent-templates.json"),oldIds);
        LocalData data;
        using (File.Open(first,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite | FileShare.Delete)) {
            data = new LocalData(paths);
            Check(data.Warning=="" && data.Templates.Count==3 && data.Comments.Count==2,
                "Startup must read files open in an editor, including .MD");
        }
        var item = data.Templates.Single(t=>t.category=="レビュー");
        Check(item.title=="依頼" && item.body=="## 詳細" && data.Comments.First().category=="返信" &&
            data.Templates.Last().title=="02" && data.Templates.Last().body=="## 見出し\n\n本文",
            "Folder category should override metadata and plain Markdown should keep its heading");
        foreach (bool kind in new[]{false,true}) {
            var last = data.Library(kind).Last();
            Check(last.favorite && data.QuickTemplates(kind).First()==last && data.Recent(kind).Single()==last.id,
                "Legacy favorite, recent or quick order lost");
        }
        data.Favorite(item.id);
        data.RecordInsertion(item.id);
        Invalid(()=>data.Delete(item.id),"deletion of categorized shared template");
        var copy = data.Save(item.id,"複製","個人","個人用");
        data.Delete(copy);
        data = new LocalData(paths);
        Check(data.Templates.Single(t=>t.id==item.id).favorite && !data.Templates.Single(t=>t.body=="別カテゴリ").favorite &&
            !data.Comments.First().favorite && data.Recent(false).First()==item.id, "Shared filename collision");
        Check(File.ReadAllText(first)==markdown && Directory.GetFiles(review).Single()==first, "Shared folder changed");
        using (File.Open(first,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) { }
        File.WriteAllText(first,"外部から変更");
        Directory.Move(shared,shared+"-renamed");
        Directory.Move(shared+"-renamed",shared);
        Check(data.Templates.Single(t=>t.id==item.id).body=="## 詳細" &&
            new LocalData(paths).Templates.Single(t=>t.id==item.id).body=="外部から変更",
            "Startup snapshot and external edit");
        File.WriteAllText(Path.Combine(plan,"bad.md"),"");
        data = new LocalData(paths);
        Check(data.Warning.Length>0 && data.Comments.Count==2 && data.Templates.Count==3,
            "Bad Markdown suppressed other files");
    }

    static void VerifyResetTargets(string root)
    {
        var paths = new StoragePaths(root, "reset");
        var data = new LocalData(paths);
        var comment = data.Save(null,"返信","確認","コメント",true);
        data.Favorite(comment);
        data.RecordInsertion(comment);
        var custom = new Options {
            homepage="https://app.asana.com/1/2/", startupMode="pages", startupPages=new[]{"https://asana.com/"},
            autoUpdate=false, tabs=false, vertical=true, compact=false, autoName=false,
            theme="dark", animations=false, detailCompletionOnly=true, rocket=true,
            dashIcon=false, commentIcon=false, privacy=true, windowsNotifications=false, backgroundNotifications=false,
            apiPollSeconds=30, markReadOnClick=false, clipboard=false, developer=true,
            confirmComplete=true, confirmComment=true, confirmDeleteTask=true, confirmCreateTask=true, confirmRemoveMember=true,
            confirmRename=true, confirmInvite=true, confirmDash=true, confirmDeleteComment=true
        };
        var groups = new[] {
            "startup autoUpdate homepage startupMode startupPages",
            "confirmations confirmComplete confirmComment confirmDeleteTask confirmCreateTask confirmRemoveMember confirmRename confirmInvite confirmDash confirmDeleteComment",
            "appearance theme animations detailCompletionOnly rocket",
            "tabs tabs vertical compact autoName",
            "dash dashIcon", "comments commentIcon",
            "notifications privacy windowsNotifications backgroundNotifications markReadOnClick apiPollSeconds",
            "privacy clipboard", "all"
        };
        var defaults = new Options();
        var json = new System.Web.Script.Serialization.JavaScriptSerializer();
        foreach (string group in groups) {
            var fields = group.Split(' ');
            string target = fields[0];
            data.Update(custom);
            foreach (bool comments in new[]{false,true}) {
                data.SaveTemplateIcon(comments, DateTime.UtcNow.AddDays(1));
                data.SetQuickOrder(comments,data.QuickTemplates(comments).Select(t=>t.id).Reverse().ToArray());
            }
            Invalid(()=>data.ResetSettings(null),"missing reset target");
            Invalid(()=>data.ResetSettings("unknown"),"unknown reset target");
            data.ResetSettings(target);
            data = new LocalData(paths);
            foreach (var field in typeof(Options).GetProperties()) {
                var expected = target=="all" || fields.Skip(1).Contains(field.Name) ? defaults : custom;
                Check(json.Serialize(field.GetValue(data.Settings,null))==json.Serialize(field.GetValue(expected,null)),
                    target+" reset: "+field.Name);
            }
            foreach (bool comments in new[]{false,true}) {
                bool reset = target=="all" || target==(comments?"comments":"dash");
                var deadline = comments ? data.CommentIconHiddenUntil : data.DashIconHiddenUntil;
                Check(data.HasQuickOrder(comments)!=reset && (deadline==DateTime.MinValue)==reset,target+" order or visibility");
            }
            Check(data.Comments.Any(t=>t.id==comment && t.favorite) && data.Recent(true).Contains(comment),
                target+" erased template, favorite or recent");
        }
    }

    internal static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "Petal-data-" + Guid.NewGuid().ToString("N"));
        try {
            VerifyStartup(root);
            VerifyMigration(Path.Combine(root, "migration"));
            VerifyComments(Path.Combine(root, "comments"));
            VerifySharedFolders(Path.Combine(root, "共用 テンプレート"));
            VerifyPreferences(Path.Combine(root, "preferences"));
            VerifyRetiredHistory(root);
            VerifyResetTargets(root);
            var paths = ExistingUser(root, "user");
            string mine = paths.Settings;
            string defaults = paths.Shared;
            string file = Path.Combine(defaults, "01-test.md");
            var data = new LocalData(paths);
            Check(data.Warning == "" && data.Templates.Count >= 2 &&
                data.Templates.All(t => t.shared && !t.favorite && t.body.Length > 100), "shared examples");
            Check(data.Settings.autoUpdate && data.Settings.clipboard && data.Settings.autoName &&
                  !data.Settings.vertical && data.Settings.compact && !data.Settings.privacy, "defaults");
            Directory.Move(defaults, defaults + "-examples");
            Directory.CreateDirectory(defaults);
            data.ReloadTemplates();
            Check(data.Templates.Count == 0 && !data.QuickTemplates(false).Any(), "explicit empty directory must remain empty");

            const string sharedText = "# 進捗\r\n<!-- category: 調査 -->\r\n\r\n## 確認\r\n- 現在のタスク";
            File.WriteAllText(file, sharedText, Encoding.UTF8);
            data.ReloadTemplates();
            var shared = data.Templates.Single();
            Check(shared.title == "進捗" && shared.category == "調査" &&
                shared.body == "## 確認\n- 現在のタスク", "shared metadata and CRLF");
            data.Favorite(shared.id);
            const string body = "## 依頼 🗂\n\n    先頭のインデント\n\n<sample> & \"項目\"";
            string id = data.Save(shared.id, "個人用", "計画", body);
            Check(shared.id != id && data.Templates.Count == 2 && File.ReadAllText(file) == sharedText, "shared copy");
            Invalid(() => data.Delete(shared.id), "shared delete");
            Invalid(() => data.Delete("personal:..\\01-test"), "untrusted delete id");
            Invalid(() => data.Save("missing", "名前", "分類", "本文"), "untrusted edit id");
            Invalid(() => data.Save("", "名前\n改行", "分類", "本文"), "multiline title");
            Invalid(() => data.Save("", "名前", "分類", new string('字', 12001)), "oversized body");
            data.Favorite(id);
            string blankCategory = data.Save("", "新規", "", "### 内容");
            Check(data.Templates.Single(t => t.id == blankCategory).category == "未分類", "create");
            data.Delete(blankCategory);
            data.Update(new Options { vertical = true, compact = true, privacy = true,
                autoName = false, clipboard = false });
            data = new LocalData(paths);
            Check(data.Settings.vertical && data.Settings.compact && data.Settings.privacy &&
                !data.Settings.clipboard && !data.Settings.autoName, "settings after restart");
            Check(data.Templates.Count == 2 && data.Templates.All(t => t.favorite) &&
                data.Templates.Single(t => !t.shared).body == body, "favorites and Unicode round trip");
            Check(data.Save(id, "編集後", "個人", body + "!") == id, "stable edit ID");
            data.ReloadTemplates();
            var edited = data.Templates.Single(t => t.id == id);
            Check(edited.favorite && edited.title == "編集後" && edited.body == body + "!", "edit");
            data.Delete(id);
            Check(!File.ReadAllText(Path.Combine(mine, "favorites.json")).Contains(id), "deleted favorite reference");
            data.Favorite(shared.id);
            data = new LocalData(paths);
            Check(!data.Templates.Single().favorite, "delete and unfavorite");
            File.WriteAllText(file, "形式を指定しないMarkdown");
            data.ReloadTemplates();
            Check(data.Templates.Single().title == "01-test" && data.Templates.Single().body == "形式を指定しないMarkdown",
                "read changed local template");
            File.WriteAllText(Path.Combine(defaults, "02-empty.md"), "");
            Invalid(data.ReloadTemplates, "empty shared template");
            Check(data.Templates.Count == 1, "bad file did not hide other prompts");

            Check(!File.Exists(Path.Combine(mine, "task-history.json")), "Created a history file");
            File.WriteAllText(Path.Combine(mine, "settings.json"), "{invalid");
            data = new LocalData(paths);
            Check(data.Warning.Length > 0 && data.Settings.privacy &&
                !data.Settings.clipboard, "safe damaged settings");
            File.WriteAllText(Path.Combine(mine, "settings.json"), "{}");
            data = new LocalData(paths);
            Check(data.Settings.privacy && !data.Settings.clipboard, "safe missing keys");
        } finally {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
