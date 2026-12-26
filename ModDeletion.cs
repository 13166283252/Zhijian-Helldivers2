using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Hd2Mod
{
    internal static class ModDeletion
    {
        internal static string ReviewDiskDeletion(Library library, Mod mod)
        {
            if (!library.Mods.Contains(mod)) throw new IOException("This mod is no longer listed.");
            var path = LocalFiles.CheckPath(mod.Path);
            var source = string.IsNullOrEmpty(mod.ManagedArchive) ? path : ManagedSource(library, mod);
            if (!Directory.Exists(source)) throw new IOException("Mod folder not found · " + source);
            if (mod.LooseOnly || new DirectoryInfo(source).Parent == null || ContainsPath(source, library.Home) ||
                ModDeletion.ContainsPath(source, library.DefaultArchiveRoot) ||
                ModDeletion.ContainsPath(source, library.ArchiveRoot) ||
                library.Mods.Any(entry => entry.ManagedArchiveRoot != null && ContainsPath(source, entry.ManagedArchiveRoot)))
                throw new IOException("Cannot delete a drive, manager folder or shared loose patch folder.");

            var protectedFolders = new[]
            {
                Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.CommonApplicationData,
                Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86,
            };
            if (protectedFolders.Select(Environment.GetFolderPath)
                .Where(folder => !string.IsNullOrEmpty(folder)).Any(folder => ContainsPath(source, folder)) ||
                new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
                    .Select(Environment.GetFolderPath).Where(folder => !string.IsNullOrEmpty(folder))
                    .Any(folder => ContainsPath(folder, source)))
                throw new IOException("Cannot delete system or user folders.");
            if (library.Mods.Any(other => other != mod && Overlap(source, other.Path)))
                throw new IOException("Another mod uses this directory. Resolve the shared reference first.");
            if (!string.IsNullOrEmpty(library.Game))
            {
                if (Overlap(source, library.Game)) throw new IOException("Cannot delete a folder overlapping the game installation.");
                new Deployment(library.Game).RequireUndeployedSource(source, mod.PreviousPaths);
            }

            CheckTree(source);
            return source;
        }

        internal static void DeleteFromDisk(Library library, Mod mod, string reviewed)
        {
            var source = ReviewDiskDeletion(library, mod);
            if (!Library.TagNames.Equals(source, reviewed))
                throw new IOException("Mod path changed. Confirm again.");

            // Stage on the same volume so a failed library save can restore the intact folder.
            var pending = Path.Combine(Path.GetDirectoryName(source), ".zhijian-delete-" + Guid.NewGuid().ToString("N"));
            Directory.Move(source, pending);
            try { RemoveReference(library, mod); }
            catch
            {
                try { Directory.Move(pending, source); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    throw new IOException("Could not save the list. Original files remain at " + pending, error);
                }
                throw;
            }

            try
            {
                CheckTree(pending);
                Directory.Delete(pending, true);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new IOException("Entry removed but some files could not be deleted · " + pending + " · " + error.Message, error);
            }
        }

        private static void CheckTree(string source)
        {
            var folders = new Stack<string>();
            folders.Push(LocalFiles.CheckPath(source));
            while (folders.Count > 0)
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(folders.Pop()))
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Cannot safely delete a folder containing links · " + entry);
                    if ((attributes & FileAttributes.Directory) != 0) folders.Push(entry);
                }
            }
        }

        internal static void RemoveReference(Library library, Mod mod)
        {
            var index = library.Mods.IndexOf(mod);
            if (index < 0) throw new IOException("This mod is no longer listed.");
            library.Mods.RemoveAt(index);
            try { library.Save(); }
            catch
            {
                library.Mods.Insert(index, mod);
                throw;
            }
        }

        internal static string ArchiveCopy(Library library, Mod mod)
        {
            var source = ManagedSource(library, mod);
            if (library.Mods.Any(other => other != mod && Overlap(source, other.Path)))
                throw new IOException("Another mod shares this folder.");
            if (!string.IsNullOrEmpty(library.Game) && Overlap(source, library.Game))
                throw new IOException("Local copy overlaps the game folder.");

            var archive = LocalFiles.CheckPath(library.RecycleFolder(Path.GetDirectoryName(source)));
            var target = LocalFiles.Inside(archive, mod.ManagedArchive);
            Directory.CreateDirectory(archive);
            Directory.Move(source, target);
            try { RemoveReference(library, mod); }
            catch
            {
                Directory.Move(target, source);
                throw;
            }
            return target;
        }

        private static string ManagedSource(Library library, Mod mod)
        {
            if (string.IsNullOrWhiteSpace(mod.ManagedArchive) || Path.GetFileName(mod.ManagedArchive) != mod.ManagedArchive)
                throw new IOException("Only local copies extracted and registered by Zhijian can be recycled.");
            var root = LocalFiles.CheckPath(mod.ManagedArchiveRoot ?? library.DefaultArchiveRoot);
            var source = LocalFiles.Inside(root, mod.ManagedArchive);
            if (Library.TagNames.Equals(root, source) || !ContainsPath(source, LocalFiles.CheckPath(mod.Path)))
                throw new IOException("This folder is not a registered local copy.");
            return source;
        }

        private static bool Overlap(string a, string b) => ContainsPath(a, b) || ContainsPath(b, a);

        internal static bool ContainsPath(string root, string path) =>
            Library.TagNames.Equals(root, path) || path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
