using System.Collections.Generic;
using System.Linq;

namespace Hd2Mod
{
    public sealed partial class Manifest
    {
        /// <summary>Every option on and the first sub-option of each, as HD2 Arsenal starts a mod.</summary>
        public List<OptionChoice> Defaults() =>
            Options.Select(o => new OptionChoice
            {
                Name = o.Name, Enabled = true,
                Subs = o.SubOptions.Select((s, i) => new SubChoice { Name = s.Name, Enabled = i == 0 }).ToList(),
            }).ToList();

        /// <summary>The manifest's options with the choices saved for them (by name); new
        /// options take the defaults.</summary>
        public static List<OptionChoice> Merged(Manifest manifest, List<OptionChoice> chosen)
        {
            if (manifest == null) return new List<OptionChoice>();
            var saved = new Dictionary<string, OptionChoice>();
            foreach (var o in chosen ?? new List<OptionChoice>()) saved[o.Name] = o;
            var out_ = manifest.Defaults();
            foreach (var d in out_)
            {
                if (!saved.TryGetValue(d.Name, out var s)) continue;
                d.Enabled = s.Enabled;
                var subs = new Dictionary<string, bool>();
                foreach (var x in s.Subs) subs[x.Name] = x.Enabled;
                if (d.Subs.Any(x => subs.ContainsKey(x.Name)))
                    foreach (var x in d.Subs) x.Enabled = subs.TryGetValue(x.Name, out var on) && on;
                // one sub-option at most: they replace the same resources (the user, 2026-10-27);
                // a choice of several, saved by an older window's Ctrl+click, keeps its first
                bool first = true;
                foreach (var x in d.Subs.Where(x => x.Enabled)) { if (!first) x.Enabled = false; first = false; }
            }
            return out_;
        }
    }
}

