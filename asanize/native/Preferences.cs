using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

internal sealed class TransferScope
{
    public bool settings { get; set; }
    public bool templates { get; set; }
    public bool favorites { get; set; }
    public bool preferFile { get; set; }

    internal void Validate()
    {
        if (!settings && !templates && !favorites) throw new InvalidOperationException("対象を選択してください。");
    }
}

internal sealed partial class LocalData
{
    sealed class Package
    {
        public string format { get; set; }
        public Dictionary<string,object> settings { get; set; }
        public List<PromptTemplate> templates { get; set; }
        public List<string> favorites { get; set; }
    }
    const string Format = "Asanize/preferences/1";
    Options ParseSettings(Dictionary<string,object> values)
    {
        // Discard obsolete fields before type checks, including the old numeric setting.
        values.Remove("tripleCelebration");
        values.Remove("celebrationCount");
        var required = new[] {"vertical","compact","privacy","autoName","clipboard"};
        if (required.Any(k => !values.ContainsKey(k)) || values.Any(p =>
            p.Key == "apiPollSeconds" ? !(p.Value is int) :
            p.Key == "startupPages" ? !(p.Value is System.Collections.IList) :
            p.Key == "startupMode" || p.Key == "homepage" || p.Key == "theme" ? !(p.Value is string) : !(p.Value is bool)))
            throw new InvalidOperationException("設定ファイルの形式が正しくありません。");
        var options = json.ConvertToType<Options>(values);
        // Earlier builds saved compact=false even when vertical tabs had never been enabled.
        if (!options.vertical) options.compact = true;
        options.Validate();
        return options;
    }

    internal void Export(string file, TransferScope scope)
    {
        RequireStorage();
        scope.Validate();
        if (scope.templates) ReloadTemplates();
        if ((scope.settings && preferencesWarning != null) || (scope.favorites && favoriteWarning != null))
            throw new InvalidOperationException(Warning);
        var bundle = new Package { format = Format };
        if (scope.settings) bundle.settings = json.Deserialize<Dictionary<string,object>>(json.Serialize(Settings));
        if (scope.templates) bundle.templates = AllTemplates.Where(t => !t.shared)
            .Select(t => Create(t.id,t.title,t.category,t.body,false)).ToList();
        if (scope.favorites) bundle.favorites = favorites.ToList();
        string output = Path.GetFullPath(file);
        if (new[]{preferencesFile, favoritesFile, recentFile, quickFile, commentIconFile, dashIconFile, SessionFile,
                  Path.Combine(paths.Settings, LegacyHistoryFile)}.Any(f => String.Equals(f,output,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("保存中の設定ファイルと別の名前を指定してください。");
        Write(output, json.Serialize(bundle));
    }

    internal void Import(string file, TransferScope scope)
    {
        RequireStorage();
        scope.Validate();
        Package bundle;
        try {
            if (new FileInfo(file).Length > 4L * JsonLimit) throw new InvalidDataException();
            bundle = json.Deserialize<Package>(File.ReadAllText(file, Utf8));
            if (bundle == null || (bundle.format != Format && bundle.format != "Petal/preferences/1" && bundle.format != "Asana-WA/preferences/1"))
                throw new InvalidDataException();
        } catch (Exception) { throw new InvalidOperationException("Asanize のエクスポートファイルを選択してください。"); }
        if ((scope.settings && bundle.settings == null) || (scope.templates && bundle.templates == null) ||
            (scope.favorites && bundle.favorites == null))
            throw new InvalidOperationException("選んだ項目の一部がファイルにありません。対象を選び直してください。");

        var writes = new Dictionary<string,string>();
        Options next = Settings.Copy();
        if (scope.settings) {
            var incoming = ParseSettings(bundle.settings);
            var defaults = new Options();
            foreach (var property in typeof(Options).GetProperties())
                if (bundle.settings.ContainsKey(property.Name) && (scope.preferFile ||
                    (property.Name == "startupPages" ? Settings.startupPages.Length == 0 :
                     Equals(property.GetValue(Settings),property.GetValue(defaults)))))
                    property.SetValue(next,property.GetValue(incoming));
            next.Validate();
            writes[preferencesFile] = json.Serialize(next);
        }

        if (scope.templates || scope.favorites) ReloadTemplates();
        var merged = AllTemplates.ToDictionary(t => t.id);
        if (scope.templates) {
            var ids = new HashSet<string>();
            foreach (var t in bundle.templates) {
                if (t == null || t.shared || !Regex.IsMatch(t.id ?? "", @"\A(?:comment:)?personal:[a-f0-9]{32}\z") || !ids.Add(t.id))
                    throw new InvalidOperationException("個人テンプレートの識別子が不正です。");
                var item = Create(t.id, t.title, t.category, t.body, false);
                if (!scope.preferFile && merged.ContainsKey(t.id)) continue;
                merged[t.id] = item;
                writes[PersonalFile(item)] = "# " + item.title + "\n<!-- category: " + item.category + " -->\n\n" + item.body;
            }
            if (merged.Values.Sum(t => json.Serialize(t).Length + 1) > TemplateBudget)
                throw new InvalidOperationException("テンプレートの合計容量が上限を超えています。");
        }
        var stars = new HashSet<string>(favorites,StringComparer.OrdinalIgnoreCase);
        if (scope.favorites) {
            if (scope.preferFile) stars.RemoveWhere(id => merged.ContainsKey(id));
            stars.UnionWith(bundle.favorites.Where(id => id != null).Select(CurrentTemplateId).Where(merged.ContainsKey));
            writes[favoritesFile] = json.Serialize(stars.ToArray());
        }
        // Validate the entire selection before modifying any destination.
        var undo = new Stack<Action>();
        try {
            foreach (var change in writes) {
                string path = change.Key;
                bool exists = File.Exists(path);
                if (exists && ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                    new FileInfo(path).Length > 2097152)) throw new InvalidDataException();
                string old = exists ? File.ReadAllText(path, Utf8) : null;
                Write(path,change.Value);
                undo.Push(delegate { if (old == null) File.Delete(path); else Write(path,old); });
            }
        } catch (Exception) {
            bool restored = true;
            while (undo.Count != 0) { try { undo.Pop()(); } catch (Exception) { restored = false; } }
            throw new InvalidOperationException(restored ? "インポートできませんでした。保存先をご確認ください。" :
                "一部を復元できませんでした。保存先を確認して再起動してください。");
        }
        if (scope.settings) { Settings = next; preferencesWarning = null; }
        if (scope.favorites) { favorites = stars; favoriteWarning = null; }
        Templates = merged.Values.Where(t => !IsComment(t.id)).ToList();
        Comments = merged.Values.Where(t => IsComment(t.id)).ToList();
        foreach (var item in AllTemplates) item.favorite = favorites.Contains(item.id);
    }
}
