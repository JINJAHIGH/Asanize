using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;

// The build chooses the roots. The signed-in Windows account is resolved at run time.
internal sealed class StoragePaths
{
    internal readonly string Settings, Personal, Shared, Releases, Distribution;
    internal readonly string NotificationWorkspaceId;
    internal static string Tool { get { return Environment.GetEnvironmentVariable("ASANIZE_APP_DIR") ?? AppDomain.CurrentDomain.BaseDirectory; } }
    internal bool Unavailable { get; private set; }
    internal string Warning { get; private set; }

    sealed class Config
    {
        public string userDataRoot { get; set; }
        public string releaseFolder { get; set; }
        public string notificationWorkspaceId { get; set; }
        public string distributionFolder { get; set; }
    }

    static Config ReadConfig()
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("paths.public.json"))
        using (var reader = new StreamReader(stream))
            return new JavaScriptSerializer().Deserialize<Config>(reader.ReadToEnd());
    }

    internal static string DistributionLauncher()
    {
        return Path.Combine(ReadConfig().distributionFolder, "Asanize.exe");
    }

    internal static StoragePaths Open()
    {
        var tool = Tool;
        if (Program.TestMode)
            return new StoragePaths(Path.Combine(Program.PayloadDirectory, "TestSettings"), "Fixture");
        var config = ReadConfig();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var legacy = Path.Combine(local, "Asana-WA");
        // A test run or a standalone loader can already have created the parent.
        // Move each browser/account store intact, without inspecting its contents.
        foreach (string store in new[] { "WebView2", "OAuth" })
        {
            var target = Path.Combine(local, "Asanize", store);
            AdoptDirectory(Path.Combine(local, "Petal", store), target);
            AdoptDirectory(Path.Combine(legacy, store), target);
        }
        return new StoragePaths(config.userDataRoot, Environment.UserName, legacy,
            Path.GetFullPath(Path.Combine(tool, config.releaseFolder)), config.distributionFolder, config.notificationWorkspaceId);
    }

    internal static void AdoptDirectory(string source, string target)
    {
        if (Directory.Exists(target) || !Directory.Exists(source)) return;
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("旧保存先がリンクのため移行できません。");
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        Directory.Move(source, target);
    }

    internal StoragePaths(string root, string account, string legacy = null, string releases = null, string distribution = null,
        string notificationWorkspaceId = null)
    {
        if (String.IsNullOrWhiteSpace(account) || account.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            account.EndsWith(".") || account.EndsWith(" ") || !Path.IsPathRooted(root))
            throw new InvalidDataException("個人設定の保存先が不正です。");
        root = Path.GetFullPath(root);
        var user = Path.Combine(root, account);
        Settings = Path.Combine(user, "Settings");
        Personal = Path.Combine(user, "templates");
        Shared = Path.Combine(root, "shared-public");
        Releases = releases ?? Path.Combine(root, "releases");
        Distribution = distribution;
        NotificationWorkspaceId = notificationWorkspaceId;
        try {
            if (String.Equals(user, Shared, StringComparison.OrdinalIgnoreCase))
                throw new IOException("共用フォルダーとユーザー名が重複しています。");
            if (String.Equals(root.TrimEnd('\\'), @"D:\Asanize\Users", StringComparison.OrdinalIgnoreCase))
            {
                string previous = Path.Combine(@"D:\Petal\Users", account);
                AdoptDirectory(Path.Combine(previous, "Settings"), Settings);
                AdoptDirectory(Path.Combine(previous, "templates"), Personal);
                AdoptDirectory(Path.Combine(@"D:\Asana-WA\Users", account, "Settings"), Settings);
            }
            Directory.CreateDirectory(Settings);
            if (legacy != null) Migrate(legacy);
            InitializeTemplates(Personal, CreatePersonalTemplates);
        } catch (IOException) { StorageError(); }
          catch (UnauthorizedAccessException) { StorageError(); }

        // A read-only share must not disable the user's own settings.
        const string sharedError = "共用フォルダーを作成できないため、内蔵のテンプレートを表示します。";
        try { InitializeTemplates(Shared, CreateSharedTemplates); }
        catch (IOException) { Warning += sharedError; }
        catch (UnauthorizedAccessException) { Warning += sharedError; }
    }

    // Publish once, even when two PCs start together. An existing empty directory
    // means the user has removed the examples and they must stay removed.
    static void InitializeTemplates(string folder, Action<string> populate)
    {
        if (Directory.Exists(folder)) return;
        string stage = folder + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            populate(stage);
            Directory.Move(stage, folder);
        } catch (IOException) {
            if (!Directory.Exists(folder)) throw;
        } finally {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    static void CreatePersonalTemplates(string folder)
    {
        string dash = Directory.CreateDirectory(Path.Combine(folder, "dash_prompt")).FullName;
        string comments = Directory.CreateDirectory(Path.Combine(folder, "comments")).FullName;
        File.WriteAllText(Path.Combine(dash, Guid.NewGuid().ToString("N") + ".md"),
            "# 今日の優先順位\n<!-- category: 計画 -->\n\nこのタスクの期日と依存関係をもとに、今日取り組む作業を優先順に3つまで挙げてください。");
        File.WriteAllText(Path.Combine(comments, Guid.NewGuid().ToString("N") + ".md"),
            "# 希望日の確認\n<!-- category: 返信 -->\n\nご依頼ありがとうございます。いつまでの対応をご希望ですか？");
    }

    static void CreateSharedTemplates(string folder)
    {
        var app = Assembly.GetExecutingAssembly();
        foreach (var resource in app.GetManifestResourceNames()) {
            string[] parts = resource.Split('/');
            if (parts.Length != 3 || (parts[0] != "dash_prompt" && parts[0] != "comments") ||
                !parts[2].EndsWith(".md", StringComparison.OrdinalIgnoreCase)) continue;
            string category = Directory.CreateDirectory(Path.Combine(folder, parts[0], parts[1])).FullName;
            using (var source = app.GetManifestResourceStream(resource))
            using (var target = File.Open(Path.Combine(category, parts[2]), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                source.CopyTo(target);
        }
    }

    void StorageError()
    {
        Unavailable = true;
        Warning = "個人用フォルダーにアクセスできません。保存先とアクセス権を確認して再起動してください。";
    }

    void Migrate(string legacy)
    {
        // Only import known settings. Leave all legacy template files in place.
        var marker = Path.Combine(Settings, ".migrated-v1");
        if (File.Exists(marker)) return;
        foreach (var file in new[] { "settings.json", "favorites.json",
                                    "notify-stories.enabled", "notify-unread.enabled" })
            Import(Path.Combine(legacy, file), Settings);
        File.WriteAllText(marker, "1");
    }

    void Import(string source, string directory)
    {
        if (!File.Exists(source)) return;
        string dest = Path.Combine(directory, Path.GetFileName(source));
        if (File.Exists(dest) || (File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) {
            Warning = "移行先に同名のファイルがあるか、リンクのため一部の旧データを元の場所に残しました。";
            return;
        }
        // Stage on the destination volume. Publish and verify before removing the
        // old copy, including when the new root is a different drive or UNC share.
        string stage = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.Copy(source, stage);
            if (new FileInfo(source).Length > 2 * 1024 * 1024 ||
                !File.ReadAllBytes(stage).SequenceEqual(File.ReadAllBytes(source)))
                throw new IOException("旧データを照合できませんでした。");
            File.Move(stage, dest);
            File.Delete(source);
        } finally {
            if (File.Exists(stage)) File.Delete(stage);
        }
    }
}
