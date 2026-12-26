using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Hd2Mod
{
    public static partial class Deploy
    {
        static readonly Dictionary<string, (string Sig, List<Res> Rows)> rowsKnown =
            new Dictionary<string, (string Sig, List<Res> Rows)>(StringComparer.OrdinalIgnoreCase);

        private static int cachedRows;
        private static int Fill(Stream stream, byte[] buffer)
        {
            var read = 0;
            while (read < buffer.Length)
            {
                int count = stream.Read(buffer, read, buffer.Length - read);
                if (count == 0) break;
                read += count;
            }
            return read;
        }

        public struct Res
        {
            public ulong Type, Id, Off, StreamOff, GpuOff;
            public uint Size, StreamSize, GpuSize;
            public (ulong, ulong) Key => (Type, Id);
        }

        /// <summary>Every resource in a patch archive: a 72-byte header with the type and file
        /// counts at 4 and 8, 32-byte type rows, then 80-byte file rows — the id and the type
        /// first, then the three offsets (archive, stream, gpu), two numbers this reader does
        /// not use, then the three sizes. Read on every mod in the library 2026-10-24: each
        /// row's offset and size stay inside its file.</summary>
        public static List<Res> Rows(string path)
        {
            var sig = FileSig(path);
            lock (rowsKnown) if (rowsKnown.TryGetValue(path, out var had) && had.Sig == sig) return had.Rows;
            var rows = RowsNow(path);
            lock (rowsKnown)
            {
                if (rowsKnown.TryGetValue(path, out var previous)) cachedRows -= previous.Rows.Count;
                if (cachedRows + rows.Count > 600000 || rowsKnown.Count >= 8192)
                {
                    rowsKnown.Clear();
                    cachedRows = 0;
                }
                rowsKnown[path] = (sig, rows);
                cachedRows += rows.Count;
            }
            return rows;
        }

        static string FileSig(string path)
        {
            var fi = new FileInfo(path);
            return fi.Exists ? fi.Length + ":" + fi.LastWriteTimeUtc.Ticks : "-";
        }

        static List<Res> RowsNow(string path)
        {
            var out_ = new List<Res>();
            using (var f = new FileStream(LocalFiles.CheckPath(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var head = new byte[0x48];
                if (Fill(f, head) < 0x48 || BitConverter.ToUInt32(head, 0) != 0xF0000011) return out_;
                uint types = BitConverter.ToUInt32(head, 4), count = BitConverter.ToUInt32(head, 8);
                if (types > 4096 || count > 200000) return out_;
                f.Seek(0x48 + types * 32L, SeekOrigin.Begin);
                if (f.Length - f.Position < count * 80L) return out_;
                var rows = new byte[count * 80];
                int n = Fill(f, rows);
                for (int i = 0; i + 80 <= n; i += 80)
                    out_.Add(new Res
                    {
                        Id = BitConverter.ToUInt64(rows, i),
                        Type = BitConverter.ToUInt64(rows, i + 8),
                        Off = BitConverter.ToUInt64(rows, i + 0x10),
                        StreamOff = BitConverter.ToUInt64(rows, i + 0x18),
                        GpuOff = BitConverter.ToUInt64(rows, i + 0x20),
                        Size = BitConverter.ToUInt32(rows, i + 0x38),
                        StreamSize = BitConverter.ToUInt32(rows, i + 0x3C),
                        GpuSize = BitConverter.ToUInt32(rows, i + 0x40),
                    });
            }
            return out_;
        }

        /// <summary>(type, id) of every resource in a patch archive.</summary>
        public static List<(ulong Type, ulong Id)> Resources(string path) =>
            Rows(path).Select(r => r.Key).ToList();

        /// <summary>Stingray's resource type of a Lua script (murmur64 of "lua").</summary>
        public const ulong LuaType = 0xA14E8DFA2CD117E2;

        /// <summary>The scripts a mod replaces when it brings its own loader: "boot", the script
        /// the engine starts from (murmur64 of "boot"), and the script the community's shared
        /// loaders ship. Read over the user's 75 mods 2026-10-24: only Boot Mod Loader, Bingus
        /// Shared Loader, MDL and two mods that carry a loader of their own hold one of them.
        /// Two mods holding the same one cannot both have their way: the last to load wins.</summary>
        public static readonly ulong[] LoaderScripts = { 0xF476DF93691895FA, 0x7251FDD9BB62480A };

        public class Clash
        {
            public ulong Type, Id;
            public List<string> Mods = new List<string>();
            public bool Same;
            public string Category => Same ? "Identical" : Type != LuaType ? "Override" :
                LoaderScripts.Contains(Id) ? "Loader conflict" : "Lua override";
            /// <summary>The library files that ship it (for which of them the game has now: DeployedWinner).</summary>
            public List<string> Sources = new List<string>();
        }

        /// <summary>Resources that more than one mod ships, in the order they were first seen.
        /// Only those resources' bytes are read, nothing else: the archives are read once for
        /// their rows, then once more for the few resources two mods have in common.</summary>
        public static List<Clash> Clashes(List<Wanted> wanted)
        {
            var seen = new Dictionary<(ulong, ulong), List<(string Path, string Name)>>();
            var from = new Dictionary<(ulong, ulong), List<string>>();     // the archives it is in
            var order = new List<(ulong, ulong)>();
            foreach (var w in wanted)
            {
                if (!Patch.IsMatch(w.Name)) continue;
                foreach (var key in Resources(w.Src).Distinct())
                {
                    if (!seen.TryGetValue(key, out var mods))
                    {
                        seen[key] = mods = new List<(string Path, string Name)>();
                        from[key] = new List<string>();
                        order.Add(key);
                    }
                    var path = w.ModPath ?? w.Mod;
                    if (!mods.Any(mod => Library.TagNames.Equals(mod.Path, path))) mods.Add((path, w.Mod));
                    if (!from[key].Contains(w.Src)) from[key].Add(w.Src);
                }
            }
            var shared = order.Where(k => seen[k].Count > 1).ToList();
            var same = Identical(shared, from);
            return shared.Select(k => new Clash
            {
                Type = k.Item1, Id = k.Item2, Mods = seen[k].Select(mod => mod.Name).ToList(),
                Same = same.Contains(k), Sources = from[k],
            }).ToList();
        }

        /// <summary>Of the resources two mods have in common, the ones whose bytes are the same
        /// in every archive that ships them. A resource whose bytes cannot all be read is left
        /// out: unread bytes are never called the same.</summary>
        static HashSet<(ulong, ulong)> Identical(List<(ulong, ulong)> shared, Dictionary<(ulong, ulong), List<string>> from)
        {
            var out_ = new HashSet<(ulong, ulong)>();
            if (shared.Count == 0) return out_;

            var want = new HashSet<(ulong, ulong)>(shared);
            var hashes = new Dictionary<(ulong, ulong), List<string>>();
            foreach (var archive in shared.SelectMany(k => from[k]).Distinct())
                foreach (var kv in HashesNow(archive, want))
                {
                    if (!hashes.TryGetValue(kv.Key, out var list)) hashes[kv.Key] = list = new List<string>();
                    list.Add(kv.Value);
                }
            foreach (var k in shared)
                if (hashes.TryGetValue(k, out var list) && list.Count == from[k].Count && list.All(h => h == list[0]))
                    out_.Add(k);

            return out_;
        }

        static Dictionary<(ulong, ulong), string> HashesNow(string archive, HashSet<(ulong, ulong)> want)
        {
            var out_ = new Dictionary<(ulong, ulong), string>();
            List<Res> mine;
            try { mine = Rows(archive).Where(r => want.Contains(r.Key)).ToList(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return out_; }
            if (mine.Count == 0) return out_;
            try
            {
                var buffer = new byte[64 * 1024];
                using (var h = System.Security.Cryptography.SHA256.Create())
                using (var a = Reading(archive))
                using (var s = Reading(archive + ".stream"))
                using (var g = Reading(archive + ".gpu_resources"))
                    foreach (var r in mine)
                    {
                        h.Initialize();
                            if (Feed(h, buffer, a, r.Off, r.Size) && Feed(h, buffer, s, r.StreamOff, r.StreamSize) && Feed(h, buffer, g, r.GpuOff, r.GpuSize))
                            {
                                h.TransformFinalBlock(new byte[0], 0, 0);
                                out_[r.Key] = r.Size + ":" + r.StreamSize + ":" + r.GpuSize + ":" + BitConverter.ToString(h.Hash);
                            }
                    }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            return out_;
        }

        static FileStream Reading(string path) =>
            File.Exists(path) ? new FileStream(LocalFiles.CheckPath(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024) : null;

        /// <summary>One slice of a file into the hash; false when the file does not hold it.</summary>
        static bool Feed(System.Security.Cryptography.HashAlgorithm h, byte[] buf, FileStream f, ulong off, uint size)
        {
            if (size == 0) return true;
            if (f == null || off > (ulong)f.Length || (ulong)f.Length - off < size) return false;
            f.Seek((long)off, SeekOrigin.Begin);

            long left = size;
            while (left > 0)
            {
                int n = f.Read(buf, 0, (int)Math.Min(left, buf.Length));
                if (n <= 0) return false;
                h.TransformBlock(buf, 0, n, null, 0);
                left -= n;
            }
            return true;
        }
    }

}

