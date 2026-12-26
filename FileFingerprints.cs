using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Hd2Mod
{
    /// <summary>Optional, bounded deployment acceleration. The ownership ledger remains separate.</summary>
    internal sealed class FileFingerprints
    {
        private const int Limit = 8192;
        private static readonly Regex Digest = new Regex(@"\A[A-F0-9]{64}\z", RegexOptions.CultureInvariant);
        private readonly string path;
        private readonly Dictionary<string, (string Stamp, string Hash)> entries =
            new Dictionary<string, (string Stamp, string Hash)>(StringComparer.OrdinalIgnoreCase);
        private bool loaded, dirty;
        private string conflictKey;
        private IReadOnlyList<Deploy.Clash> conflicts;

        internal FileFingerprints(string home) => path = Path.Combine(home, "file-fingerprints-v1.json");

        private void Load()
        {
            if (loaded) return;
            loaded = true;
            try
            {
                foreach (var pair in LocalFiles.Read(path).Take(Limit))
                {
                    if (!(pair.Value is string value) || value.Length < 65 || value[64] != '|') continue;
                    var hash = value.Substring(0, 64);
                    if (Digest.IsMatch(hash)) entries[pair.Key] = (value.Substring(65), hash);
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is FormatException) { }
        }

        internal string Find(string filename, string stamp)
        {
            Load();
            return entries.TryGetValue(filename, out var entry) && entry.Stamp == stamp ? entry.Hash : null;
        }

        internal void Remember(string filename, string stamp, string hash)
        {
            Load();
            if (entries.TryGetValue(filename, out var previous) && previous == (stamp, hash)) return;
            if (entries.Count >= Limit && !entries.ContainsKey(filename)) entries.Remove(entries.Keys.First());
            entries[filename] = (stamp, hash);
            dirty = true;
        }

        internal void Save()
        {
            if (!dirty) return;
            try
            {
                LocalFiles.Write(path, entries.ToDictionary(entry => entry.Key,
                    entry => (object)(entry.Value.Hash + "|" + entry.Value.Stamp), StringComparer.OrdinalIgnoreCase));
                dirty = false;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
        }

        internal IReadOnlyList<Deploy.Clash> ReviewConflicts(List<Wanted> wanted, Dictionary<string, string> hashes)
        {
            // NUL cannot appear in a usable patch path. New source bytes, options or order invalidate this result.
            var key = string.Join("\0", wanted.SelectMany(file => new[] { file.Name, file.Mod, file.Src, hashes[file.Name] }));
            if (conflictKey == key && conflicts != null) return conflicts;
            var result = Deploy.Clashes(wanted);
            conflictKey = key;
            conflicts = result;
            return result;
        }
    }
}
