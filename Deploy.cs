using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Hd2Mod
{
    public class Wanted
    {
        public string Name, Src, Mod, ModPath;
        internal Manifest Manifest;
    }

    public static partial class Deploy
    {
        public static readonly Regex Patch = new Regex(@"^([0-9a-f]{16})\.patch_([0-9]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        public static readonly string[] Companions = { ".gpu_resources", ".stream" };
        public static readonly Regex Managed = new Regex(@"^([0-9a-f]{16})\.patch_([0-9]+)(\.(gpu_resources|stream))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool ContainsLua(Mod mod)
        {
            try
            {
                foreach (var folder in IncludedFolders(mod))
                {
                    LocalFiles.CheckModFolder(folder);
                    foreach (var file in Directory.EnumerateFiles(folder))
                    {
                        if (!Patch.IsMatch(Path.GetFileName(file))) continue;
                        try
                        {
                            if (Rows(LocalFiles.CheckPath(file)).Any(row => row.Type == LuaType)) return true;
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                e is FormatException || e is ArgumentException || e is InvalidOperationException || e is OverflowException) { }
            return false;
        }

        public static bool HasLoaderScript(string patch)
        {
            try
            {
                return Rows(patch).Any(row => row.Type == LuaType && LoaderScripts.Contains(row.Id));
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        public static bool GameRunning()
        {
            var processes = Process.GetProcessesByName("helldivers2");
            foreach (var process in processes) process.Dispose();
            return processes.Length != 0;
        }

        public static bool HasPatch(string folder) => Directory.EnumerateFiles(folder).Any(f => Patch.IsMatch(Path.GetFileName(f)));

        internal static void Walk(string folder, List<string> found)
        {
            LocalFiles.CheckModFolder(folder);
            if (HasPatch(folder)) found.Add(folder);
            var dirs = Directory.EnumerateDirectories(folder).OrderBy(p => p, StringComparer.Ordinal);
            foreach (var dir in dirs) Walk(dir, found);
        }

        public static List<string> IncludedFolders(Mod mod) => IncludedFolders(mod, LocalFiles.ReadModManifest(mod));

        internal static List<string> IncludedFolders(Mod mod, Manifest manifest)
        {
            var folder = mod.Path;
            if (manifest.Options.Count == 0)
            {
                if (HasPatch(folder) || mod.LooseOnly) return new List<string> { folder };
                var found = new List<string>();
                Walk(folder, found);
                return found;
            }
            var chosen = Manifest.Merged(manifest, mod.Options);
            var included = new List<string>();
            for (int i = 0; i < manifest.Options.Count; i++)
            {
                var option = manifest.Options[i];
                var choice = chosen[i];
                if (!choice.Enabled) continue;
                included.AddRange(option.Include.Select(p => LocalFiles.Inside(folder, p)));
                for (int j = 0; j < option.SubOptions.Count; j++)
                    if (choice.Subs[j].Enabled)
                        included.AddRange(option.SubOptions[j].Include.Select(p => LocalFiles.Inside(folder, p)));
            }
            return included.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

    }
}

