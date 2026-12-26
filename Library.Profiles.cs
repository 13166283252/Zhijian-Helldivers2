using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Hd2Mod
{
    public sealed partial class Library
    {
        internal const string UndoName = "上次切换前";
        internal readonly Dictionary<string, object> Presets;

        private List<object> Capture() => Mods.Select(m =>
        {
            var row = EncodeMod(m);
            return (object)new Dictionary<string, object>
            {
                ["key"] = m.Key, ["path"] = m.Path, ["enabled"] = m.Enabled,
                ["lua_loader"] = m.LuaLoader, ["options"] = row["options"]
            };
        }).ToList();

        internal void StorePreset(string name, bool delete = false)
        {
            if (string.IsNullOrWhiteSpace(name) || name == UndoName || TagNames.Equals(name, "Before last switch")) throw new IOException("Choose a different profile name.");
            var existed = Presets.TryGetValue(name, out var old);
            if (delete) Presets.Remove(name);
            else Presets[name] = Capture();
            try { Save(); }
            catch { if (existed) Presets[name] = old; else Presets.Remove(name); throw; }
        }

        internal void CommitList(Action action)
        {
            var game = Game;
            var tags = Tags.ToArray();
            var backup = Mods.Select(m => (m, m.Enabled, m.LuaLoader, m.Options, m.HideCategories, Tags: m.Tags.ToArray())).ToArray();
            try { action(); Save(); }
            catch
            {
                Game = game;
                Tags.Clear();
                Tags.AddRange(tags);
                Mods.Clear();
                foreach (var state in backup)
                {
                    var m = state.m;
                    m.Enabled = state.Enabled;
                    m.LuaLoader = state.LuaLoader;
                    m.Options = state.Options;
                    m.HideCategories = state.HideCategories;
                    m.Tags.Clear();
                    m.Tags.AddRange(state.Tags);
                    Mods.Add(m);
                }
                throw;
            }
        }

        internal string LoadPreset(string name)
        {
            if (!(Presets[name] is List<object> rows)) throw new IOException("Cannot read profile data.");
            var states = rows.Cast<Dictionary<string, object>>().Select(DecodeMod).ToList();
            var byKey = Mods.ToDictionary(m => m.Key);
            int missing = 0;
            int extras = 0;
            var existed = Presets.TryGetValue(UndoName, out var undo);
            Presets[UndoName] = Capture();
            try
            {
                CommitList(() =>
                {
                    var ordered = new List<Mod>();
                    foreach (var state in states)
                    {
                        if (!byKey.TryGetValue(state.Key, out var mod)) { missing++; continue; }
                        byKey.Remove(state.Key);
                        mod.Enabled = state.Enabled;
                        mod.LuaLoader = state.LuaLoader;
                        mod.Options = state.Options;
                        ordered.Add(mod);
                    }
                    foreach (var mod in Mods.Where(m => byKey.ContainsKey(m.Key)))
                    {
                        mod.Enabled = mod.LuaLoader = false;
                        ordered.Add(mod);
                        extras++;
                    }
                    Mods.Clear();
                    Mods.AddRange(ordered);
                });
            }
            catch { if (existed) Presets[UndoName] = undo; else Presets.Remove(UndoName); throw; }
            return $"Loaded {(name == UndoName ? "Before last switch" : name)} · {Mods.Count(m => m.Enabled)} enabled · {missing} missing · {extras} extra mods disabled · Preview to apply";
        }

        internal void Batch(List<Mod> selection, string operation)
        {
            var chosen = new HashSet<Mod>(selection);
            if (chosen.Count == 0 || !chosen.IsSubsetOf(Mods)) throw new IOException("Select the mods again.");
            CommitList(() =>
            {
                var ordered = Mods.Where(chosen.Contains).ToList();
                switch (operation)
                {
                    case "on": case "off":
                        foreach (var mod in ordered) mod.Enabled = operation == "on";
                        break;
                    case "top": case "bottom": case "remove":
                        Mods.RemoveAll(chosen.Contains);
                        if (operation == "top") Mods.InsertRange(0, ordered);
                        if (operation == "bottom") Mods.AddRange(ordered);
                        break;
                    default: throw new ArgumentException("Unknown action");
                }
            });
        }

        internal Mod MatchUpdate(Mod incoming)
        {
            var id = Manifest.Read(incoming.Path).PackageId;
            if (id == Guid.Empty) return null;
            Mod match = null;
            foreach (var m in Mods.Where(m => m != incoming && !m.LooseOnly))
            {
                try
                {
                    if (Manifest.Read(LocalFiles.CheckPath(m.Path)).PackageId != id) continue;
                    if (match != null) return null;
                    match = m;
                }
                catch (Exception e) when (e is IOException || e is FormatException || e is UnauthorizedAccessException || e is ArgumentException) { }
            }
            return match;
        }

        internal void ReplaceVersion(Mod old, Mod incoming)
        {
            if (old == null || !Mods.Contains(old) || !Mods.Contains(incoming) || MatchUpdate(incoming) != old)
                throw new IOException("Match changed. Kept as a separate entry.");
            var options = Manifest.Merged(LocalFiles.ReadModManifest(incoming), old.Options);
            var custom = !TagNames.Equals(old.Name, Manifest.Read(old.Path).Name);
            var initialKey = incoming.Key;
            var initialName = incoming.Name;
            try
            {
                CommitList(() =>
                {
                    incoming.Key = old.Key;
                    if (custom) incoming.Name = old.Name;
                    incoming.Enabled = old.Enabled;
                    incoming.LuaLoader = old.LuaLoader;
                    incoming.Options = options;
                    incoming.Note = old.Note;
                    incoming.Cover = old.Cover;
                    incoming.HideCategories = old.HideCategories;
                    incoming.Tags.AddRange(old.Tags);
                    incoming.PreviousPaths = old.DeploymentPaths.Distinct(TagNames).ToArray();
                    Mods.Remove(incoming);
                    Mods[Mods.IndexOf(old)] = incoming;
                });
            }
            catch
            {
                incoming.Key = initialKey;
                incoming.Name = initialName;
                incoming.Note = "";
                incoming.Cover = null;
                incoming.HideCategories = false;
                incoming.Tags.Clear();
                incoming.PreviousPaths = Array.Empty<string>();
                throw;
            }
        }
    }
}
