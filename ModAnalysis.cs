using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Hd2Mod
{
    internal sealed class ModAnalysis
    {
        internal readonly List<string> Tags = new List<string>();
        internal readonly List<string> Notes = new List<string>();
        internal bool Lua, Loader, Hub, Mdl, NeedsMdl, NeedsHub, Incomplete;
        internal string Warning;
        internal string Requirement;
        private const ulong HubScript = 0x774742D411CEA285;
        private static bool Has(string text, string pattern) =>
            Regex.IsMatch(text ?? "", pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private const string MdlName = @"(?<![a-z])MDL[\s_-]*3(?!\d)";
        private const string HubName = @"HD2[\s_-]*Data[\s_-]*Hub";

        internal static ModAnalysis Read(Mod mod, List<Wanted> planned = null)
        {
            var a = new ModAnalysis();
            var types = new HashSet<ulong>();
            var scripts = new HashSet<ulong>();
            try
            {
                var manifest = planned == null ? LocalFiles.ReadModManifest(mod) : planned[0].Manifest;
                var name = manifest.Name ?? Path.GetFileName(mod.Path);
                var paths = planned != null ? planned.Select(w => w.Src) :
                    Deploy.IncludedFolders(mod, manifest).SelectMany(folder =>
                    {
                        LocalFiles.CheckModFolder(folder);
                        return Directory.EnumerateFiles(folder);
                    });
                foreach (var path in paths)
                {
                    if (!Deploy.Patch.IsMatch(Path.GetFileName(path))) continue;
                    try
                    {
                        var rows = Deploy.Rows(planned == null ? LocalFiles.CheckPath(path) : path);
                        if (rows.Count == 0) a.Incomplete = true;
                        foreach (var row in rows)
                        {
                            types.Add(row.Type);
                            if (row.Type == Deploy.LuaType) scripts.Add(row.Id);
                        }
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { a.Incomplete = true; }
                }
                a.Lua = scripts.Count > 0;
                a.Loader = scripts.Overlaps(Deploy.LoaderScripts);
                a.Hub = scripts.Contains(HubScript);
                a.Mdl = a.Loader && (Has(name, MdlName) || manifest.Options.Any(o => Has(o.Name, MdlName)));
                if (a.Lua)
                {
                    a.Tags.Add("Lua");
                    if (a.Loader) a.Tags.Add("Loader");
                    if (a.Hub) a.Tags.Add("Data Hub");
                    var requirement = Regex.Match(manifest.Description ?? "",
                        @"(?:\brequires?\b|\bneeds?\b|需要|依赖|前置)(?:(?!\.\s)[^。\r\n;；!！?？]){0,180}",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Value;
                    a.Requirement = requirement;
                    a.NeedsHub = !a.Hub && Has(requirement, HubName);
                    a.NeedsMdl = !a.Mdl && (a.Hub || a.NeedsHub || Has(requirement, MdlName));
                }
                if (types.Count == 0) return a;
                if (planned == null) a.Classify(types, name);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException ||
                e is ArgumentException || e is InvalidOperationException || e is OverflowException)
            { a.Incomplete = true; }
            return a;
        }

        private void Classify(HashSet<ulong> types, string name)
        {
            // Stingray resource type IDs, independent of translated or user-edited display names.
            if (types.Overlaps(new ulong[] { 0x535A7BD3E650D799, 0x504B55235D21440E, 0xAF32095C82F2B070, 0x90641B51C98B7AAC }))
                Tags.Add("Audio");
            if (types.Contains(0xA8193123526FAD64) || types.Contains(0xED8D9F4EC867EBFD)) Tags.Add("Particles");
            if (types.Contains(0x0D972BAB10B40FD3)) Tags.Add("Text");
            if (types.Contains(0x931E336D7646CC26)) Tags.Add("Animation");
            if (types.Contains(0x18DEAD01056B72E9) || types.Contains(0x48FF313713A997A1)) Tags.Add("Models");
            if (types.Contains(0xCD4238C6A0C69E32) || types.Contains(0xEAC0B497876ADEDF)) Tags.Add("Textures");
            string hint = null;
            if (Has(name, @"界面|图标|准星|HUD|(?<![a-z])(?:UI|icons?|reticle|crosshair)(?![a-z])")) hint = "UI";
            else if (Has(name, @"护甲|盔甲|头盔|披风|armor|armour|helmet|cape|(?<![a-z])(?:A|SA|CM|CE|FS|SC|B|AC|RS)-\d+")) hint = "Armor";
            else if (Has(name, @"武器|步枪|手枪|霰弹枪|机枪|weapon|rifle|(?<![a-z])(?:AR|LAS|MG|PLAS|SG|R|SMG|BR|EAT|JAR|AMR|CB)-\d+")) hint = "Weapons";
            else if (Tags.Contains("Audio") && Has(name, @"配音|语音|voice|dub")) hint = "Voice";
            else if (Tags.Contains("Audio") && Has(name, @"音乐|战斗曲|BGM|music|soundtrack")) hint = "Music";
            if (hint != null) Tags.Insert(Lua ? 1 : 0, hint);
            if (Tags.Count == 0) Tags.Add("Uncategorized");
        }

        internal static ModAnalysis[] Scan(IList<Mod> mods)
        {
            var all = mods.Select(m => Read(m)).ToArray();
            Check(mods, all);
            return all;
        }

        internal static List<string> PlannedWarnings(List<Wanted> wanted)
        {
            var groups = wanted.Where(w => Deploy.Patch.IsMatch(w.Name)).GroupBy(w => w.ModPath, Library.TagNames).ToList();
            var mods = groups.Select(g => new Mod { Enabled = true, Name = g.First().Mod, Path = g.Key }).ToList();
            var all = groups.Select((g, i) => Read(mods[i], g.ToList())).ToArray();
            Check(mods, all);
            return mods.Select((m, i) => all[i].Warning == null ? null : m.Name + " · " + all[i].Warning)
                .Where(s => s != null).ToList();
        }

        internal static void Check(IList<Mod> mods, ModAnalysis[] all)
        {
            foreach (var item in all) { item.Notes.Clear(); item.Warning = null; }
            var enabled = all.Where((a, i) => mods[i].Enabled).ToList();
            int loaders = enabled.Count(a => a.Loader);
            bool mdl = enabled.Any(a => a.Mdl), hub = enabled.Any(a => a.Hub);
            foreach (var a in enabled)
            {
                if (a.Incomplete) a.Notes.Add("Some patches are empty or unreadable");
                if (a.NeedsMdl && !mdl) a.Notes.Add("MDL3 not detected. Check loader options");
                if (a.NeedsHub && !hub) a.Notes.Add("HD2 Data Hub not detected. Check install options");
                if (a.Loader && loaders > 1) a.Notes.Add("Multiple loaders enabled. Check for conflicts");
                if (a.Notes.Count > 0) a.Warning = string.Join(" · ", a.Notes);
            }
        }

        internal static List<string> Report(IList<Mod> mods, bool warningsOnly)
        {
            var all = Scan(mods);
            var lines = new List<string>();
            for (int i = 0; i < mods.Count; i++)
            {
                var a = all[i];
                if (!mods[i].Enabled || (!a.Lua && !a.Incomplete)) continue;
                var label = mods[i].Name + "  ·  ";
                if (a.Warning != null) lines.Add(label + a.Warning);
                if (warningsOnly) continue;
                if (a.Warning == null)
                    lines.Add(label + (a.Mdl ? "MDL3 loader" : a.Loader ? "Lua loader" :
                        a.NeedsMdl || a.NeedsHub ? "Known dependencies detected" : "No explicit dependency recognized"));
                if (a.Hub) lines.Add(label + "Provides HD2 Data Hub");
                if (!string.IsNullOrEmpty(a.Requirement)) lines.Add("    " + a.Requirement);
            }
            return lines;
        }
    }
}
