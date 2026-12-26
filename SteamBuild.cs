using System;
using System.IO;
using System.Text.RegularExpressions;

namespace Hd2Mod
{
    internal static class SteamBuild
    {
        internal static string ReadReady(string game)
        {
            var install = new DirectoryInfo(game);
            var common = install.Parent;
            var apps = common?.Parent;
            if (!string.Equals(common?.Name, "common", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(apps?.Name, "steamapps", StringComparison.OrdinalIgnoreCase)) return null;

            var path = LocalFiles.CheckPath(Path.Combine(apps.FullName, "appmanifest_553850.acf"));
            string text;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > 256 * 1024) throw new IOException("Steam manifest is too large.");
                using (var reader = new StreamReader(stream)) text = reader.ReadToEnd();
            }

            var build = Value(text, "buildid");
            if (Value(text, "appid") != "553850" || Value(text, "StateFlags") != "4" ||
                !string.Equals(Value(text, "installdir"), install.Name, StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(build ?? "", @"^[0-9]{1,20}$") || build.Trim('0').Length == 0)
                throw new IOException("Steam is updating or the installation path and build could not be verified.");
            return build;
        }

        private static string Value(string text, string key)
        {
            var pattern = "(" + Regex.Escape("\"" + key + "\"") + ")\\s+\"([^\"\\r\\n]*)\"";
            var matches = Regex.Matches(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return matches.Count == 1 ? matches[0].Groups[2].Value : null;
        }
    }
}
