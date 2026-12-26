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
            if (!library.Mods.Contains(mod)) throw new IOException("这个 MOD 已不在列表中。");
            var path = LocalFiles.CheckPath(mod.Path);
            var source = string.IsNullOrEmpty(mod.ManagedArchive) ? path : ManagedSource(library, mod);
            if (!Directory.Exists(source)) throw new IOException("找不到 MOD 文件夹 · " + source);
            if (mod.LooseOnly || new DirectoryInfo(source).Parent == null || ContainsPath(source, library.Home) ||
                ModDeletion.ContainsPath(source, library.DefaultArchiveRoot) ||
                ModDeletion.ContainsPath(source, library.ArchiveRoot) ||
                library.Mods.Any(entry => entry.ManagedArchiveRoot != null && ContainsPath(source, entry.ManagedArchiveRoot)))
                throw new IOException("拒绝删除整个磁盘、管理器目录或散装补丁的共享文件夹。");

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
                throw new IOException("拒绝删除系统目录或用户文件夹。");
            if (library.Mods.Any(other => other != mod && Overlap(source, other.Path)))
                throw new IOException("还有其他 MOD 引用此目录，请先处理共享引用。");
            if (!string.IsNullOrEmpty(library.Game))
            {
                if (Overlap(source, library.Game)) throw new IOException("拒绝删除与游戏目录重叠的文件夹。");
                new Deployment(library.Game).RequireUndeployedSource(source, mod.PreviousPaths);
            }

            CheckTree(source);
            return source;
        }

        internal static void DeleteFromDisk(Library library, Mod mod, string reviewed)
        {
            var source = ReviewDiskDeletion(library, mod);
            if (!Library.TagNames.Equals(source, reviewed))
                throw new IOException("MOD 路径已变化，请重新确认。");

            // Stage on the same volume so a failed library save can restore the intact folder.
            var pending = Path.Combine(Path.GetDirectoryName(source), ".zhijian-delete-" + Guid.NewGuid().ToString("N"));
            Directory.Move(source, pending);
            try { RemoveReference(library, mod); }
            catch
            {
                try { Directory.Move(pending, source); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    throw new IOException("列表保存失败，原文件仍在 · " + pending, error);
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
                throw new IOException("已移除列表项，部分文件未能删除 · " + pending + " · " + error.Message, error);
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
                        throw new IOException("文件夹中包含链接，无法安全删除 · " + entry);
                    if ((attributes & FileAttributes.Directory) != 0) folders.Push(entry);
                }
            }
        }

        internal static void RemoveReference(Library library, Mod mod)
        {
            var index = library.Mods.IndexOf(mod);
            if (index < 0) throw new IOException("这个 MOD 已不在列表中。");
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
                throw new IOException("这个目录与其他 MOD 共用。");
            if (!string.IsNullOrEmpty(library.Game) && Overlap(source, library.Game))
                throw new IOException("本地副本与游戏目录重叠。");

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
                throw new IOException("仅可回收由本版本解压并登记的本地副本。");
            var root = LocalFiles.CheckPath(mod.ManagedArchiveRoot ?? library.DefaultArchiveRoot);
            var source = LocalFiles.Inside(root, mod.ManagedArchive);
            if (Library.TagNames.Equals(root, source) || !ContainsPath(source, LocalFiles.CheckPath(mod.Path)))
                throw new IOException("这个目录不属于已登记的本地副本。");
            return source;
        }

        private static bool Overlap(string a, string b) => ContainsPath(a, b) || ContainsPath(b, a);

        internal static bool ContainsPath(string root, string path) =>
            Library.TagNames.Equals(root, path) || path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
