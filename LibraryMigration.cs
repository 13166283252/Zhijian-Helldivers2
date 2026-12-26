using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Hd2Mod
{
    internal sealed class ArchiveMove
    {
        internal string Source, Target;
        internal List<Mod> Mods;
        internal string Display => string.Join("、", Mods.Select(mod => mod.Name)) + Environment.NewLine + Source + " → " + Target;
    }

    internal static class LibraryMigration
    {
        private static readonly Regex OldArchive = new Regex(@"\A(?:[0-9a-f]{32}|.+_[0-9a-f]{8}(?:-[0-9]+)?)\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static List<ArchiveMove> Review(Library library)
        {
            var targetRoot = library.CheckArchiveRoot(library.ArchiveRoot, library.Game);
            var moves = new List<ArchiveMove>();
            var used = new HashSet<string>(Library.TagNames);
            var sources = library.Mods.Select(mod => ArchiveSource(library, mod)).Where(path => path != null)
                .Distinct(Library.TagNames).ToList();
            foreach (var source in sources)
            {
                if (Library.TagNames.Equals(Path.GetDirectoryName(source), targetRoot)) continue;
                if (!Directory.Exists(source))
                    throw new DirectoryNotFoundException("Source folder not found · " + source);
                if (ModDeletion.ContainsPath(source, targetRoot) ||
                    sources.Any(other => !Library.TagNames.Equals(other, source) && Overlaps(other, source)) ||
                    library.Mods.Any(mod => !Library.TagNames.Equals(mod.Path, source) && ModDeletion.ContainsPath(mod.Path, source)))
                    throw new IOException("A library or another mod uses this entire folder · " + source);
                if (!string.IsNullOrEmpty(library.Game) && Overlaps(source, library.Game))
                    throw new IOException("Source folder overlaps the game folder · " + source);

                var name = Path.GetFileName(source);
                var target = LocalFiles.Inside(targetRoot, name);
                while (File.Exists(target) || Directory.Exists(target) || used.Contains(target))
                    target = LocalFiles.Inside(targetRoot, Library.SafeFolderName(name) + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                used.Add(target);
                moves.Add(new ArchiveMove
                {
                    Source = source, Target = target,
                    Mods = library.Mods.Where(mod => ModDeletion.ContainsPath(source, mod.Path)).ToList(),
                });
            }
            return moves;
        }

        internal static List<string> Apply(Library library, List<ArchiveMove> moves)
        {
            var root = library.CheckArchiveRoot(library.ArchiveRoot, library.Game);
            var stage = LocalFiles.Inside(root, ".zhijian-migrate-" + Guid.NewGuid().ToString("N"));
            var oldPaths = moves.SelectMany(move => move.Mods).ToDictionary(mod => mod,
                mod => (mod.Path, mod.ManagedArchive, mod.ManagedArchiveRoot, mod.PreviousPaths));
            var prepared = new List<(ArchiveMove Move, string Copy, Dictionary<string, string> Files)>();
            var published = new List<string>();
            Directory.CreateDirectory(stage);
            try
            {
                foreach (var move in moves)
                {
                    if (!Library.TagNames.Equals(Path.GetDirectoryName(move.Target), root) ||
                        File.Exists(move.Target) || Directory.Exists(move.Target) ||
                        move.Mods.Any(mod => !library.Mods.Contains(mod) || !ModDeletion.ContainsPath(move.Source, mod.Path)))
                        throw new IOException("Migration paths changed. Preview again.");
                    var copy = LocalFiles.Inside(stage, Path.GetFileName(move.Target));
                    prepared.Add((move, copy, CopyTree(move.Source, copy)));
                }
                foreach (var item in prepared)
                {
                    if (!Matches(item.Move.Source, item.Files))
                        throw new IOException("Source changed while copying · " + item.Move.Source);
                    Directory.Move(item.Copy, item.Move.Target);
                    published.Add(item.Move.Target);
                }
                foreach (var move in moves)
                    foreach (var mod in move.Mods)
                    {
                        mod.PreviousPaths = mod.DeploymentPaths.Distinct(Library.TagNames).ToArray();
                        mod.Path = move.Target + mod.Path.Substring(move.Source.Length);
                        mod.ManagedArchive = Path.GetFileName(move.Target);
                        mod.ManagedArchiveRoot = Library.TagNames.Equals(root, library.DefaultArchiveRoot) ? null : root;
                    }
                library.Save();
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
            {
                foreach (var pair in oldPaths)
                    (pair.Key.Path, pair.Key.ManagedArchive, pair.Key.ManagedArchiveRoot, pair.Key.PreviousPaths) = pair.Value;
                if (published.Count > 0)
                    throw new IOException("Migration cancelled. Original folders are intact. Completed copies remain at " + string.Join("、", published), error);
                throw;
            }
            finally
            {
                // Only the temporary directory from this operation is discarded.
                try { if (Directory.Exists(stage)) Directory.Delete(LocalFiles.CheckPath(stage), true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            var leftovers = new List<string>();
            foreach (var item in prepared)
            {
                // The destination and profile already exist. A source changed since copying stays available.
                try
                {
                    if (!Matches(item.Move.Source, item.Files) || !Matches(item.Move.Target, item.Files))
                    {
                        leftovers.Add(item.Move.Source);
                        continue;
                    }
                    ClearVerifiedSource(item.Move.Source, item.Files);
                }
                catch (IOException) { leftovers.Add(item.Move.Source); }
                catch (UnauthorizedAccessException) { leftovers.Add(item.Move.Source); }
            }
            return leftovers;
        }

        private static string ArchiveSource(Library library, Mod mod)
        {
            if (!string.IsNullOrEmpty(mod.ManagedArchive))
            {
                if (Path.GetFileName(mod.ManagedArchive) != mod.ManagedArchive)
                    throw new IOException("Invalid folder name in library · " + mod.Name);
                var root = library.CheckArchiveRoot(mod.ManagedArchiveRoot ?? library.DefaultArchiveRoot, library.Game);
                var source = LocalFiles.Inside(root, mod.ManagedArchive);
                if (Library.TagNames.Equals(root, source) || !ModDeletion.ContainsPath(source, mod.Path))
                    throw new IOException("Source is outside its registered extraction folder · " + mod.Name);
                return source;
            }
            var prefix = library.DefaultArchiveRoot + "\\";
            if (!mod.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            var folder = mod.Path.Substring(prefix.Length).Split('\\')[0];
            return OldArchive.IsMatch(folder) ? LocalFiles.Inside(library.DefaultArchiveRoot, folder) : null;
        }

        private static bool Overlaps(string a, string b) =>
            ModDeletion.ContainsPath(a, b) || ModDeletion.ContainsPath(b, a);

        private static IEnumerable<(string Relative, bool Directory)> Tree(string root)
        {
            var pending = new Stack<string>();
            pending.Push(LocalFiles.CheckPath(root));
            while (pending.Count > 0)
                foreach (var entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    var path = LocalFiles.CheckPath(entry);
                    var directory = Directory.Exists(path);
                    yield return (path.Substring(root.Length + 1), directory);
                    if (directory) pending.Push(path);
                }
        }

        private static Dictionary<string, string> CopyTree(string source, string target)
        {
            Directory.CreateDirectory(target);
            var files = new Dictionary<string, string>(Library.TagNames);
            foreach (var entry in Tree(source))
            {
                var from = LocalFiles.Inside(source, entry.Relative);
                var to = LocalFiles.Inside(target, entry.Relative);
                if (entry.Directory)
                {
                    Directory.CreateDirectory(to);
                    files.Add(entry.Relative, null);
                    continue;
                }
                using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    input.CopyTo(output);
                    output.Flush(true);
                }
                var digest = LocalFiles.Hash(from);
                if (digest == null || LocalFiles.Hash(to) != digest)
                    throw new IOException("Copy verification failed · " + from);
                files.Add(entry.Relative, digest);
            }
            return files;
        }

        private static bool Matches(string root, Dictionary<string, string> expected)
        {
            var count = 0;
            foreach (var entry in Tree(root))
            {
                if (!expected.TryGetValue(entry.Relative, out var digest) ||
                    (entry.Directory ? digest != null : digest == null || LocalFiles.Hash(Path.Combine(root, entry.Relative)) != digest))
                    return false;
                count++;
            }
            return count == expected.Count;
        }

        private static void ClearVerifiedSource(string root, Dictionary<string, string> expected)
        {
            foreach (var entry in expected.Where(entry => entry.Value != null))
            {
                var path = LocalFiles.Inside(root, entry.Key);
                if (LocalFiles.Hash(path) != entry.Value)
                    throw new IOException("Original file changed during cleanup · " + path);
                File.Delete(path);
            }
            foreach (var directory in expected.Where(entry => entry.Value == null).OrderByDescending(entry => entry.Key.Length))
                Directory.Delete(LocalFiles.Inside(root, directory.Key));
            Directory.Delete(LocalFiles.CheckPath(root));
        }
    }
}
