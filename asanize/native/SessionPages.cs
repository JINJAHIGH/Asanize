using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

// Only URLs and the active index. Do not persist titles, form contents or login redirects.
internal sealed class PageSet
{
    internal const int Limit = 128;
    public string[] pages { get; set; }
    public int active { get; set; }
    public bool prompt { get; set; }

    internal static bool CanResume(string address)
    {
        if (!Options.ValidPage(address)) return false;
        var uri = new Uri(address);
        if (uri.AbsolutePath.StartsWith("/-/oauth", StringComparison.OrdinalIgnoreCase)) return false;
        return !System.Text.RegularExpressions.Regex.IsMatch(Uri.UnescapeDataString(uri.Query + uri.Fragment),
            @"[?&#](?:code|[a-z_]*token|samlresponse|password|session|assertion)=", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    internal bool Valid()
    {
        return pages != null && pages.Length > 0 && pages.Length <= Limit && active >= 0 && active < pages.Length && pages.All(CanResume);
    }
}

internal sealed partial class LocalData
{
    string SessionFile { get { return Path.Combine(paths.Settings, "open-pages-" + Environment.MachineName + ".json"); } }
    internal PageSet PreviousPages()
    {
        if (paths.Unavailable || Settings.startupMode != "restore") return null;
        try {
            var saved = Read<PageSet>(SessionFile);
            return saved != null && saved.Valid() ? saved : null;
        } catch (Exception) { Program.Log("session-unreadable"); return null; }
    }

    internal void StorePages(string serialized)
    {
        if (paths.Unavailable) return;
        if (serialized == null) File.Delete(SessionFile);
        else Write(SessionFile, serialized);
    }
}

internal sealed partial class AppSession
{
    readonly Timer maintenance = new Timer();
    int saveTick;
    bool restoreEnabled;
    internal bool Restoring;
    Task pageWrite = Task.FromResult(0);
    volatile string lastSaved;

    void UpdateTheme(bool force = false)
    {
        if (!UiTheme.Apply(Data.Settings) && !force) return;
        foreach (var form in Windows.ToArray()) if (!form.IsDisposed) form.RefreshAppearance();
    }

    internal void SettingsChanged()
    {
        UpdateTheme(true);
        RefreshTemplateIcons();
        bool enabled = Data.Settings.startupMode == "restore";
        if (enabled == restoreEnabled) return;
        restoreEnabled = enabled;
        if (enabled) SavePages(true);
        else QueuePages(null);
    }

    // Take the snapshot on the UI thread. Serialize writes so exit cannot race a timer.
    internal void SavePages(bool prompt, bool exiting = false)
    {
        if (!restoreEnabled || Restoring || (!exiting && Exiting)) return;
        var addresses = new List<string>();
        int active = 0;
        foreach (var form in Windows.ToArray())
            form.CollectPages(addresses, form == recent, ref active);
        if (addresses.Count == 0) {
            if (exiting || lastSaved != null) QueuePages(null);
            return;
        }
        if (addresses.Count > PageSet.Limit) {
            if (active >= PageSet.Limit) {
                addresses[PageSet.Limit-1] = addresses[active];
                active = PageSet.Limit-1;
            }
            addresses.RemoveRange(PageSet.Limit, addresses.Count - PageSet.Limit);
        }
        string snapshot = new JavaScriptSerializer().Serialize(new PageSet {
            pages = addresses.ToArray(), active = active, prompt = prompt
        });
        if (snapshot != lastSaved) QueuePages(snapshot);
    }

    internal void ArmRecovery(PageSet saved)
    {
        if (!restoreEnabled) return;
        saved.prompt = true;
        QueuePages(new JavaScriptSerializer().Serialize(saved));
    }

    void QueuePages(string snapshot)
    {
        lastSaved = snapshot;
        pageWrite = pageWrite.ContinueWith(delegate(Task previous) {
            try { Data.StorePages(snapshot); }
            catch (Exception ex) {
                lastSaved = null;
                Program.Log("session-write " + ex.GetType().Name);
            }
        }, TaskScheduler.Default);
    }
}

internal sealed partial class BrowserForm
{
    internal void CollectPages(List<string> addresses, bool current, ref int active)
    {
        foreach (var tab in tabs) {
            if (!Live(tab)) continue;
            try {
                string address = tab.View.CoreWebView2.Source;
                if (!PageSet.CanResume(address)) continue;
                if (current && tab == selected) active = addresses.Count;
                addresses.Add(address);
            } catch (COMException) { }
              catch (InvalidOperationException) { }
        }
    }

    void ApplyWebTheme(CoreWebView2 core)
    {
        try {
            var theme = session.Data.Settings.theme;
            core.Profile.PreferredColorScheme = theme == "dark" ? CoreWebView2PreferredColorScheme.Dark :
                theme == "light" ? CoreWebView2PreferredColorScheme.Light : CoreWebView2PreferredColorScheme.Auto;
        } catch (NotImplementedException) { }
          catch (COMException) { }
          catch (InvalidOperationException) { }
    }

    internal void RefreshAppearance()
    {
        if (closing) return;
        ApplyChrome();
        // Backgrounds on sites without a color scheme must keep their text contrast.
        var current = tabs.FirstOrDefault(Live);
        if (current != null) ApplyWebTheme(current.View.CoreWebView2); // shared profile
    }

    static bool IsFixturePage(string url)
    {
        return Options.ValidPage(url) && new Uri(url).GetLeftPart(UriPartial.Path) == "https://tests.asanize.invalid/tabs.html";
    }

    internal async Task OpenStartupPages()
    {
        var options = session.Data.Settings;
        if (options.startupMode == "home") { await OpenHome(); return; }
        session.Restoring = true;
        try {
            PageSet set = options.startupMode == "pages" ?
                new PageSet { pages = options.startupPages } : session.Data.PreviousPages();
            if (Program.TestMode && set != null && !set.pages.All(IsFixturePage)) set = null;
            // The restore question needs a visible owner before navigation.
            if (set != null && set.prompt) await CompleteStartup();
            if (closing || session.Exiting) return;
            if (set == null || (set.prompt && !ConfirmRestore(options.tabs ? set.pages.Length : 1))) {
                if (!closing && !session.Exiting) await OpenHome();
                return;
            }
            if (options.startupMode == "restore") session.ArmRecovery(set);
            if (!options.tabs) { await OpenPage(set.pages[set.active], true); return; }
            BrowserTab preferred = null;
            for (int i = 0; i < set.pages.Length && !closing && !session.Exiting; i++) {
                if (i > 0 && !UiTheme.Tabs) break;
                int count = tabs.Count;
                await OpenPage(set.pages[i], i == 0);
                if (i == set.active && tabs.Count > count) preferred = tabs.Last();
            }
            if (preferred != null && Live(preferred) && UiTheme.Tabs) SelectTab(preferred);
        } finally { session.Restoring = false; }
    }

    bool ConfirmRestore(int count)
    {
        using (var dialog = new Form {
            Text = "Asanize", Icon = Icon, Owner = this, StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
            ClientSize = new Size(TabPx(388),TabPx(148)), ForeColor = UiTheme.Ink, BackColor = UiTheme.Window
        }) {
            var title = new Label { Text = "前回のページを再度開きますか？", AutoSize = true,
                Font = new Font("Yu Gothic UI",12,FontStyle.Bold), Location = new Point(TabPx(20), TabPx(16)) };
            var hint = new Label { Text = count + " 件のページを復元できます。", AutoSize = true,
                Font = new Font("Yu Gothic UI",10), Location = new Point(TabPx(20), TabPx(51)) };
            var open = new Button { Text = "再度開く", DialogResult = DialogResult.Yes, BackColor = Color.FromArgb(39,100,200),
                ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Bounds = new Rectangle(TabPx(254),TabPx(94),TabPx(112),TabPx(34)) };
            var cancel = new Button { Text = "ホームページを開く", DialogResult = DialogResult.No,
                FlatStyle = FlatStyle.Flat, Bounds = new Rectangle(TabPx(92),TabPx(94),TabPx(150),TabPx(34)) };
            open.FlatAppearance.BorderSize = 0;
            dialog.Controls.AddRange(new Control[]{title,hint,open,cancel});
            dialog.HandleCreated += delegate { UiTheme.ApplyTitleBar(dialog.Handle); };
            dialog.AcceptButton = open;
            dialog.CancelButton = cancel;
            return dialog.ShowDialog(this) == DialogResult.Yes;
        }
    }
}
