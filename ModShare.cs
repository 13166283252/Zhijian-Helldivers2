using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Hd2Mod
{
    internal static class ModShare
    {
        internal static void Export(Mod mod, string destination, string previousId)
        {
            var root = LocalFiles.CheckPath(mod.Path);
            LocalFiles.CheckModFolder(root);
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Mod source folder not found · " + root);
            destination = LocalFiles.CheckPath(destination);
            if (!Library.TagNames.Equals(Path.GetExtension(destination), ".zip") ||
                ModDeletion.ContainsPath(root, destination))
                throw new IOException("Save the ZIP outside the mod source folder.");

            var temp = LocalFiles.Inside(Path.GetDirectoryName(destination), ".zhijian-share-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true, Encoding.UTF8))
                    {
                        if (mod.LooseOnly) AddLooseFiles(zip, root);
                        else AddModFiles(zip, mod, root);
                    }
                    output.Flush(true);
                }
                if (HardLinks.Read(destination, false).Id != previousId)
                    throw new IOException("Destination changed. Choose it again.");
                if (previousId == null) File.Move(temp, destination);
                else File.Replace(temp, destination, null);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        private static void AddLooseFiles(ZipArchive zip, string root)
        {
            var main = Directory.EnumerateFiles(root).Where(path => Deploy.Patch.IsMatch(Path.GetFileName(path))).ToList();
            if (main.Count == 0) throw new IOException("No patches available to share.");
            foreach (var path in main)
            {
                AddFile(zip, path, Path.GetFileName(path));
                foreach (var suffix in Deploy.Companions)
                {
                    var companion = path + suffix;
                    if (File.Exists(companion)) AddFile(zip, companion, Path.GetFileName(companion));
                }
            }
        }

        private static void AddModFiles(ZipArchive zip, Mod mod, string root)
        {
            var folders = new Stack<string>();
            folders.Push(root);
            var prefix = root.TrimEnd('\\') + "\\";
            var hasPatch = false;
            while (folders.Count > 0)
            {
                var folder = folders.Pop();
                LocalFiles.CheckModFolder(folder);
                foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
                {
                    var path = LocalFiles.CheckPath(entry);
                    var relative = path.Substring(prefix.Length).Replace('\\', '/');
                    if (Directory.Exists(path))
                    {
                        zip.CreateEntry(relative + "/");
                        folders.Push(path);
                    }
                    else
                    {
                        AddFile(zip, path, relative);
                        hasPatch |= Deploy.Patch.IsMatch(Path.GetFileName(path));
                    }
                }
            }
            if (!hasPatch) throw new IOException("No patches available to share.");
            if (!File.Exists(Path.Combine(root, "manifest.json")) && mod.Layout.Count > 0)
            {
                var entry = zip.CreateEntry("manifest.json", CompressionLevel.Fastest);
                using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                    writer.Write(Json.Write(new Dictionary<string, object>
                    {
                        ["name"] = mod.Name, ["options"] = PortableOptions(root, mod.Layout),
                    }, true));
            }
        }

        private static List<object> PortableOptions(string root, IEnumerable<ManifestOption> options) =>
            options.Select(option => (object)new Dictionary<string, object>
            {
                ["name"] = option.Name, ["include"] = option.Include.Select(path =>
                {
                    LocalFiles.Inside(root, path);
                    return path.Replace('\\', '/');
                }).ToList(),
                ["suboptions"] = PortableOptions(root, option.SubOptions),
            }).ToList();

        private static void AddFile(ZipArchive zip, string path, string name)
        {
            using (var source = new FileStream(LocalFiles.CheckPath(path), FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan))
            using (var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open())
                source.CopyTo(entry);
        }
    }
}
