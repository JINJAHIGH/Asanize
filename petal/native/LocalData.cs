using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// Lowercase property names are the JSON contract with the local settings window.
internal sealed class Options
{
    public bool vertical { get; set; }
    public bool compact { get; set; }
    public bool privacy { get; set; }
    public bool history { get; set; }
    public bool clipboard { get; set; }
    public bool autoName { get; set; }
    public bool autoUpdate { get; set; }
    public bool windowsNotifications { get; set; }
    public bool backgroundNotifications { get; set; }
    public bool markReadOnClick { get; set; }
    public bool confirmComplete { get; set; }
    public bool confirmComment { get; set; }
    public bool confirmDeleteTask { get; set; }
    public bool confirmCreateTask { get; set; }
    public bool confirmRemoveMember { get; set; }
    public bool confirmRename { get; set; }
    public bool confirmInvite { get; set; }
    public bool confirmDash { get; set; }
    public bool confirmDeleteComment { get; set; }
    public bool detailCompletionOnly { get; set; }
    public string theme { get; set; }
    public bool animations { get; set; }
    public bool tabs { get; set; }
    public bool dashIcon { get; set; }
    public bool commentIcon { get; set; }
    public bool tripleCelebration { get; set; }
    public int celebrationCount { get; set; }
    public bool rocket { get; set; }
    public bool developer { get; set; }
    public string homepage { get; set; }
    public string startupMode { get; set; }
    public string[] startupPages { get; set; }

    internal const string DefaultHome = "https://app.asana.com/";
    public Options()
    {
        compact = history = clipboard = autoName = autoUpdate = windowsNotifications = backgroundNotifications = true;
        animations = tabs = dashIcon = commentIcon = true;
        markReadOnClick = true;
        celebrationCount = 5;
        theme = "system"; homepage = DefaultHome; startupMode = "home"; startupPages = new string[0];
    }

    internal static bool ValidPage(string value)
    {
        Uri url;
        return !String.IsNullOrWhiteSpace(value) && value.Length <= 4096 &&
            value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !value.Contains("\\") && !value.Any(c=>Char.IsControl(c) || Char.IsWhiteSpace(c)) &&
            Uri.TryCreate(value, UriKind.Absolute, out url) && !String.IsNullOrEmpty(url.Host) && url.UserInfo.Length == 0;
    }

    internal static bool ValidHome(string value)
    {
        // Check the literal authority as well as the parsed host. Never let a
        // browser reinterpret escapes, user info or an alternate port here.
        if (!ValidPage(value) || !Regex.IsMatch(value,
            @"\Ahttps://(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)*asana\.com(?::443)?(?:[/?#]|\z)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return false;
        var url = new Uri(value);
        return url.IsDefaultPort && (url.Host == "asana.com" || url.Host.EndsWith(".asana.com", StringComparison.Ordinal));
    }

    internal void Validate()
    {
        if (!new[]{"system","light","dark"}.Contains(theme) || !new[]{"home","restore","pages"}.Contains(startupMode))
            throw new InvalidOperationException("テーマと起動時の設定を確認してください。");
        if (!ValidHome(homepage))
            throw new InvalidOperationException("ホームページには asana.com またはそのサブドメインの HTTPS アドレスを指定してください。");
        if (celebrationCount < 2 || celebrationCount > 5)
            throw new InvalidOperationException("キャラクターの数は 2～5 体から選んでください。");
        if (startupPages == null || startupPages.Length > 32 ||
            (startupMode == "pages" && startupPages.Length == 0) || !startupPages.All(ValidPage))
            throw new InvalidOperationException("起動時のページには有効な HTTPS アドレスを指定してください。");
    }
    internal Options Copy() { return (Options)MemberwiseClone(); }
}

internal sealed class HistoryEntry
{
    public string title { get; set; }
    public string url { get; set; }
    public string time { get; set; }
}

internal sealed class PromptTemplate
{
    public string id { get; set; }
    public string title { get; set; }
    public string category { get; set; }
    public string body { get; set; }
    public bool shared { get; set; }
    public bool favorite { get; set; }
}

// Accessed on the app's UI thread. The shared directory is always read-only.
internal sealed partial class LocalData
{
    const string Timestamp = "yyyy/MM/dd HH:mm";
    const int HistoryLimit = 200;
    // Leave space for the settings, history, and JSON envelope in the hub snapshot.
    internal const int JsonLimit = 16 * 1024 * 1024;
    const int TemplateBudget = 12 * 1024 * 1024;
    readonly string sharedDir, personalDir, commentDir, preferencesFile, historyFile, favoritesFile, recentFile;
    readonly string commentIconFile, dashIconFile, quickFile;
    const int QuickLimit = 5;
    List<string> quickOrder = new List<string>();
    internal DateTime DashIconHiddenUntil { get; private set; }
    internal DateTime CommentIconHiddenUntil { get; private set; }
    const int RecentLimit = 10;
    List<string> recent = new List<string>();
    readonly StoragePaths paths;
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = JsonLimit };
    static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    HashSet<string> favorites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    string preferencesWarning, historyWarning, favoriteWarning, templateWarning;
    internal Options Settings { get; private set; }
    internal List<HistoryEntry> History { get; private set; }
    internal List<PromptTemplate> Templates { get; private set; }
    internal List<PromptTemplate> Comments { get; private set; }
    internal List<PromptTemplate> Library(bool comments) { return comments ? Comments : Templates; }
    IEnumerable<PromptTemplate> AllTemplates { get { return Templates.Concat(Comments); } }
    static bool IsComment(string id) { return id != null && id.StartsWith("comment:", StringComparison.Ordinal); }
    internal string Warning { get { return paths.Warning + preferencesWarning + historyWarning + favoriteWarning + templateWarning; } }

    internal LocalData(StoragePaths paths)
    {
        this.paths = paths;
        var dataDirectory = paths.Settings;
        Settings = new Options();
        History = new List<HistoryEntry>();
        Templates = new List<PromptTemplate>();
        preferencesFile = Path.Combine(dataDirectory, "settings.json");
        historyFile = Path.Combine(dataDirectory, "task-history.json");
        favoritesFile = Path.Combine(dataDirectory, "favorites.json");
        dashIconFile = Path.Combine(dataDirectory, "dash-icon.json");
        commentIconFile = Path.Combine(dataDirectory, "comment-icon.json");
        quickFile = Path.Combine(dataDirectory, "quick-templates.json");
        recentFile = Path.Combine(dataDirectory, "recent-templates.json");
        personalDir = paths.Personal;
        commentDir = Path.Combine(Path.GetDirectoryName(personalDir), "CommentTemplate");
        sharedDir = paths.Shared;
        if (paths.Unavailable) {
            Settings = new Options { history = false, clipboard = false, privacy = true };
            try { ReloadTemplates(); } catch (InvalidOperationException ex) { templateWarning = ex.Message; }
            return;
        }
        CommentIconHiddenUntil = ReadIconDeadline(commentIconFile);
        DashIconHiddenUntil = ReadIconDeadline(dashIconFile);
        try {
            var saved = Read<Dictionary<string, object>>(preferencesFile);
            if (saved != null) {
                // Older versions accepted any HTTPS homepage. Preserve the rest
                // of those preferences, including privacy and notification choices.
                object home;
                if (saved.TryGetValue("homepage", out home) && Options.ValidPage(home as string) &&
                    !Options.ValidHome((string)home)) saved["homepage"] = Options.DefaultHome;
                Settings = ParseSettings(saved);
            }
        }
        catch (Exception) {
            // Avoid exposing notifications or collecting more history after a damaged settings file.
            Settings = new Options { history = false, clipboard = false, privacy = true };
            preferencesWarning = "設定を読み込めませんでした。保護のため通知内容を非表示にしています。";
        }
        try {
            var entries = Read<List<HistoryEntry>>(historyFile);
            if (entries != null)
                History = entries.Where(ValidEntry).Take(HistoryLimit).ToList();
        } catch (Exception) {
            historyWarning = "閲覧履歴を読み込めませんでした。記録を再開するには履歴を消去してください。";
        }
        try {
            var ids = Read<List<string>>(favoritesFile);
            if (ids != null) favorites.UnionWith(ids.Where(id => !String.IsNullOrEmpty(id)));
        } catch (Exception) { favoriteWarning = "お気に入りを読み込めませんでした。"; }
        try {
            var ids = Read<List<string>>(recentFile);
            if (ids != null) recent = ids.Where(id => !String.IsNullOrEmpty(id) && id.Length <= 300)
                .Distinct().Take(RecentLimit * 2).ToList();
        } catch (Exception) { Program.Log("template-recents-unavailable"); }
        try {
            var order = Read<List<string>>(quickFile);
            if (order != null) quickOrder = order.Where(id => !String.IsNullOrEmpty(id) && id.Length <= 300)
                .Distinct().Take(2 * QuickLimit).ToList();
        } catch (Exception) { Program.Log("template-order-unavailable"); }
        try { ReloadTemplates(); }
        catch (InvalidOperationException e) { templateWarning = e.Message; }
    }

    T Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 2048 * 1024) throw new InvalidDataException();
        var data = json.Deserialize<T>(File.ReadAllText(path, Utf8));
        if (data == null) throw new InvalidDataException();
        return data;
    }

    void RequireStorage()
    {
        if (paths.Unavailable) throw new InvalidOperationException(paths.Warning);
    }

    void Write(string path, string contents)
    {
        RequireStorage();
        string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(stage, contents, Utf8);
            // A recently replaced file can be locked briefly by a concurrent reader.
            for (int attempt = 0; ; ++attempt) {
                try {
                    if (File.Exists(path)) File.Replace(stage, path, null);
                    else File.Move(stage, path);
                    break;
                } catch (IOException io) {
                    int code = io.HResult & 0xffff;
                    // ERROR_UNABLE_TO_REMOVE_REPLACED also leaves both names intact.
                    if (attempt >= 3 || (code != 32 && code != 33 && code != 1175)) throw;
                    System.Threading.Thread.Sleep(10 << attempt);
                }
            }
        } catch (Exception ex) {
            throw new InvalidOperationException("保存できませんでした。空き容量と保存先のアクセス権を確認してください。", ex);
        } finally {
            try { File.Delete(stage); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    DateTime ReadIconDeadline(string file)
    {
        try {
            var saved = Read<string>(file);
            if (saved != null) return DateTime.ParseExact(saved, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        } catch (Exception) { Program.Log("template-icon-reset"); }
        return DateTime.MinValue;
    }

    internal void SaveTemplateIcon(bool comments, DateTime until)
    {
        Write(comments ? commentIconFile : dashIconFile, json.Serialize(until.ToString("o", CultureInfo.InvariantCulture)));
        if (comments) CommentIconHiddenUntil = until;
        else DashIconHiddenUntil = until;
    }

    internal void Update(Options settings)
    {
        if (settings == null) throw new InvalidOperationException("設定を確認してください。");
        settings.Validate();
        Write(preferencesFile, json.Serialize(settings));
        Settings = settings;
        preferencesWarning = null;
    }

    static string HistoryUrl(string url)
    {
        Uri uri;
        if (String.IsNullOrEmpty(url) || url.Length > 2048 ||
            !Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.Host != "app.asana.com" || uri.UserInfo != "" ||
            !Regex.IsMatch(uri.AbsolutePath, @"\A/[01]/[0-9]+/")) return null;
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    static bool ValidEntry(HistoryEntry entry)
    {
        DateTime time;
        return entry != null && !String.IsNullOrWhiteSpace(entry.title) && entry.title.Length <= 512 &&
            !String.IsNullOrEmpty(entry.url) && HistoryUrl(entry.url) == entry.url &&
            DateTime.TryParseExact(entry.time, Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    static string HistoryKey(string url)
    {
        // A task can appear under several projects, a thread can contain many stories.
        var task = Regex.Match(url, @"/1/([0-9]+)/(?:.*/)?task/([0-9]+)(?:/|$)");
        if (task.Success) return task.Groups[1].Value + "/task/" + task.Groups[2].Value;
        return Regex.Replace(url, @"(/inbox/[0-9]+/item/[0-9]+)/story/[0-9]+\z", "$1");
    }

    internal void Record(string title, string url)
    {
        if (!Settings.history || historyWarning != null || String.IsNullOrWhiteSpace(title)) return;
        url = HistoryUrl(url);
        if (url == null) return;
        title = title.Trim();
        if (title.Length > 512) title = title.Substring(0, Char.IsHighSurrogate(title[511]) ? 511 : 512);
        string now = DateTime.Now.ToString(Timestamp, CultureInfo.InvariantCulture);
        if (History.Count > 0 && History[0].url == url && History[0].title == title && History[0].time == now) return;
        string key = HistoryKey(url);
        var next = History.Where(h => HistoryKey(h.url) != key).Take(HistoryLimit - 1).ToList();
        next.Insert(0, new HistoryEntry { title = title, url = url, time = now });
        Write(historyFile, json.Serialize(next));
        History = next;
    }

    internal void Clear()
    {
        RequireStorage();
        try { if (File.Exists(historyFile)) File.Delete(historyFile); }
        catch (Exception) { throw new InvalidOperationException("閲覧履歴を消去できませんでした。"); }
        History.Clear();
        historyWarning = null;
    }

    static PromptTemplate Create(string id, string title, string category, string body, bool shared)
    {
        if (String.IsNullOrWhiteSpace(title) || title.Length > 100 || title.Any(Char.IsControl))
            throw new InvalidOperationException("テンプレート名を1～100文字の1行で入力してください。");
        if (String.IsNullOrWhiteSpace(category)) category = "未分類";
        if (category.Length > 40 || category.Any(Char.IsControl))
            throw new InvalidOperationException("カテゴリは40文字以内の1行で入力してください。");
        if (String.IsNullOrWhiteSpace(body) || body.Length > 12000 || body.Contains('\0'))
            throw new InvalidOperationException("本文を1～12,000文字で入力してください。");
        return new PromptTemplate { id = id, title = title.Trim(), category = category.Trim(),
            body = body, shared = shared };
    }

    static PromptTemplate ParseTemplate(string file, string markdown, bool shared, bool comments)
    {
        // The two-line header is metadata. Keep Markdown headings and indentation inside the prompt.
        string name = Path.GetFileNameWithoutExtension(file);
        markdown = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        var header = Regex.Match(markdown, @"\A# ([^\n]+)\n<!-- category: ([^\n]+) -->\n\n?");
        if (!shared && !header.Success) throw new InvalidDataException();
        return Create((comments ? "comment:" : "") + (shared ? "shared:" : "personal:") + name,
            header.Success ? header.Groups[1].Value : name,
            header.Success ? header.Groups[2].Value : "未分類",
            header.Success ? markdown.Substring(header.Length) : markdown, shared);
    }

    void ReadFolder(List<PromptTemplate> result, string folder, bool shared, bool comments, ref int budget)
    {
        bool invalid = false;
        foreach (string file in Directory.EnumerateFiles(folder, "*.md").OrderBy(s => s, StringComparer.OrdinalIgnoreCase)) {
            if (!shared && !Regex.IsMatch(Path.GetFileName(file), @"\A[a-f0-9]{32}\.md\z")) continue;
            try {
                var info = new FileInfo(file);
                if (info.Length > 65536 || (info.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
                var item = ParseTemplate(info.Name, File.ReadAllText(file, Utf8), shared, comments);
                budget -= json.Serialize(item).Length + 1;
                if (budget < 0) { invalid = true; break; }
                result.Add(item);
            } catch (Exception) { invalid = true; }
        }
        if (invalid) throw new InvalidDataException();
    }

    void LoadLibrary(List<PromptTemplate> result, bool comments, ref int budget)
    {
        string shared = comments ? Path.Combine(sharedDir, "comments") : sharedDir;
        string personal = comments ? commentDir : personalDir;
        string prefix = comments ? "comments." : "templates.";
        bool invalid = false;
        try {
            if (Directory.Exists(shared)) ReadFolder(result, shared, true, comments, ref budget);
            else {
                var app = Assembly.GetExecutingAssembly();
                foreach (var resource in app.GetManifestResourceNames().OrderBy(s => s, StringComparer.Ordinal)) {
                    if (!resource.StartsWith(prefix, StringComparison.Ordinal) || !resource.EndsWith(".md", StringComparison.Ordinal)) continue;
                    using (var stream = app.GetManifestResourceStream(resource))
                    using (var reader = new StreamReader(stream, Utf8)) {
                        var item = ParseTemplate(resource.Substring(prefix.Length), reader.ReadToEnd(), true, comments);
                        budget -= json.Serialize(item).Length + 1;
                        if (budget < 0) throw new InvalidDataException();
                        result.Add(item);
                    }
                }
            }
        } catch (Exception) { invalid = true; }
        if (!paths.Unavailable && Directory.Exists(personal)) ReadFolder(result, personal, false, comments, ref budget);
        if (invalid) throw new InvalidDataException();
    }

    internal void ReloadTemplates()
    {
        Templates = new List<PromptTemplate>();
        Comments = new List<PromptTemplate>();
        bool invalid = false;
        int budget = TemplateBudget;
        foreach (bool comments in new[] { false, true }) {
            try { LoadLibrary(Library(comments), comments, ref budget); }
            catch (Exception) { invalid = true; }
        }
        foreach (var item in AllTemplates) item.favorite = favorites.Contains(item.id);
        templateWarning = invalid ? "一部のテンプレートを読み込めませんでした。Markdownファイルの形式、容量、アクセス権を確認してください。" : null;
        if (invalid) throw new InvalidOperationException(templateWarning);
    }

    PromptTemplate Find(string id)
    {
        var item = Library(IsComment(id)).FirstOrDefault(t => t.id == id);
        if (item == null) throw new InvalidOperationException("テンプレートが見つかりません。もう一度開いてください。");
        return item;
    }

    string PersonalFile(PromptTemplate item)
    {
        if (item.shared || !Regex.IsMatch(item.id, @"\A(?:comment:)?personal:[a-f0-9]{32}\z"))
            throw new InvalidOperationException("共用テンプレートは個人用に複製して編集してください。");
        return Path.Combine(IsComment(item.id) ? commentDir : personalDir, item.id.Substring(item.id.LastIndexOf(':') + 1) + ".md");
    }

    internal string Save(string id, string title, string category, string body, bool comments = false)
    {
        var library = Library(comments);
        if (!String.IsNullOrEmpty(id) && IsComment(id) != comments) throw new InvalidOperationException("種類が異なります。");
        var original = String.IsNullOrEmpty(id) ? null : Find(id);
        bool create = original == null || original.shared;
        if (create) id = (comments ? "comment:personal:" : "personal:") + Guid.NewGuid().ToString("N");
        var item = Create(id, title, category, body, false);
        item.favorite = favorites.Contains(id);
        if (AllTemplates.Where(t => t.id != id).Sum(t => json.Serialize(t).Length + 1) +
            json.Serialize(item).Length + 1 > TemplateBudget)
            throw new InvalidOperationException("テンプレートの合計容量が上限を超えています。使用していないテンプレートを整理してください。");
        Write(PersonalFile(item), "# " + item.title + "\n<!-- category: " + item.category + " -->\n\n" + item.body);
        if (create) library.Add(item);
        else library[library.IndexOf(original)] = item;
        return item.id;
    }

    internal void Delete(string id)
    {
        RequireStorage();
        var item = Find(id);
        string file = PersonalFile(item);
        if (item.favorite) Favorite(id);
        try { File.Delete(file); }
        catch (Exception) { throw new InvalidOperationException("テンプレートを削除できませんでした。"); }
        Library(IsComment(id)).Remove(item);
        if (recent.Remove(id)) SaveRecent();
    }

    internal IEnumerable<string> Recent(bool comments)
    {
        return recent.Where(id => IsComment(id) == comments).Take(RecentLimit);
    }

    void SaveRecent()
    {
        // A failed history write must never invite a second paste.
        try { Write(recentFile, json.Serialize(recent)); }
        catch (InvalidOperationException) { Program.Log("template-recents-save-failed"); }
    }

    internal void RecordInsertion(string id)
    {
        if (!AllTemplates.Any(t => t.id == id)) return;
        bool comments = IsComment(id);
        recent = new[] { id }.Concat(Recent(comments).Where(old => old != id)).Take(RecentLimit)
            .Concat(Recent(!comments)).ToList();
        SaveRecent();
    }

    internal IEnumerable<PromptTemplate> QuickTemplates(bool comments)
    {
        // Stored IDs outrank automatic suggestions. Missing files leave space for a fallback.
        return Library(comments).OrderBy(t => quickOrder.Contains(t.id) ? quickOrder.IndexOf(t.id) : Int32.MaxValue)
            .ThenByDescending(t => t.favorite)
            .ThenBy(t => recent.Contains(t.id) ? recent.IndexOf(t.id) : Int32.MaxValue)
            .ThenBy(t => t.shared).Take(QuickLimit);
    }

    internal bool HasQuickOrder(bool comments)
    {
        return quickOrder.Any(id => IsComment(id) == comments);
    }

    internal void SetQuickOrder(bool comments, string[] ids)
    {
        var items = Library(comments);
        if (ids == null || (ids.Length != 0 && ids.Length != Math.Min(QuickLimit, items.Count)) ||
            ids.Distinct().Count() != ids.Length || ids.Any(id => !items.Any(t => t.id == id)))
            throw new InvalidOperationException("候補が変更されました。もう一度並べ替えてください。");
        var next = quickOrder.Where(id => IsComment(id) != comments).Concat(ids).ToList();
        Write(quickFile, json.Serialize(next));
        quickOrder = next;
    }

    internal void Favorite(string id)
    {
        var item = Find(id);
        var next = new HashSet<string>(favorites, StringComparer.OrdinalIgnoreCase);
        if (!next.Add(id)) next.Remove(id);
        Write(favoritesFile, json.Serialize(next.ToArray()));
        favorites = next;
        item.favorite = next.Contains(id);
        favoriteWarning = null;
    }
}
