using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Hd2Mod
{
    public static partial class Deploy
    {
        // From Quick Deploy Deploy.Planned at 5dcad06.
        internal static List<Wanted> Planned(IEnumerable<Mod> mods)
        {
            var counters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var out_ = new List<Wanted>();
            foreach (var mod in mods)
            {
                List<string> folders;
                Manifest manifest;
                try { manifest = LocalFiles.ReadModManifest(mod); folders = IncludedFolders(mod, manifest); }
                catch (Exception error) when (error is IOException || error is FormatException || error is UnauthorizedAccessException)
                {
                    throw new IOException(mod.Name + " · " + error.Message, error);
                }
                foreach (var folder in folders)
                {
                    LocalFiles.CheckModFolder(folder);
                    var mains = new List<(long N, string Archive, string File)>();
                    var names = new HashSet<string>(Directory.EnumerateFiles(folder).Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
                    foreach (var f in names)
                    {
                        var m = Patch.Match(f);
                        if (m.Success) mains.Add((long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), m.Groups[1].Value.ToLowerInvariant(), f));
                    }
                    mains.Sort((a, b) =>
                    {
                        int c = a.N.CompareTo(b.N);
                        if (c == 0) c = string.CompareOrdinal(a.Archive, b.Archive);
                        return c != 0 ? c : string.CompareOrdinal(a.File, b.File);
                    });
                    foreach (var (_, archive, f) in mains)
                    {
                        counters.TryGetValue(archive, out var n);
                        counters[archive] = n + 1;
                        var target = archive + ".patch_" + n.ToString(CultureInfo.InvariantCulture);
                        out_.Add(new Wanted { Manifest = manifest, Name = target, Src = LocalFiles.CheckPath(Path.Combine(folder, f)), Mod = mod.Name, ModPath = mod.Path });
                        foreach (var ext in Companions)
                        {
                            var src = Path.Combine(folder, f + ext);
                            if (names.Contains(f + ext)) out_.Add(new Wanted { Name = target + ext, Src = LocalFiles.CheckPath(src), Mod = mod.Name, ModPath = mod.Path });
                        }
                    }
                }
            }
            return out_;
        }
    }
}
