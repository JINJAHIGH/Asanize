using System;
using System.IO;
using System.Text.RegularExpressions;

// Shared by the launcher and the in-app update check. Inspect filenames only.
internal static class ReleaseFiles
{
    internal static Version ParseVersion(string name)
    {
        var match = Regex.Match(name ?? "", @"\AAsanize_v([0-9]+\.[0-9]+\.[0-9]+)\.exe\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        Version version;
        return match.Success && Version.TryParse(match.Groups[1].Value, out version) ? version : null;
    }

    internal static FileInfo Latest(string directory)
    {
        FileInfo latest = null;
        Version highest = null;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("Asanize_v*.exe")) {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var version = ParseVersion(file.Name);
            if (version == null || (highest != null && version <= highest)) continue;
            latest = file;
            highest = version;
        }
        return latest;
    }
}
