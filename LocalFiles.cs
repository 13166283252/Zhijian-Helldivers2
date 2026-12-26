using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Hd2Mod
{
    internal static class LocalFiles
    {
        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
        private static readonly string[] LoaderFiles = { "hd2_license.json", "boot.lua", "mod.lua" };

        internal static string LocalPath(string path)
        {
            if (path == null || path.Length < 3 || !char.IsLetter(path[0]) || path[1] != ':' ||
                (path[2] != '\\' && path[2] != '/'))
                throw new IOException("Choose a file or folder on a local drive.");
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            if (new DriveInfo(root).DriveType == DriveType.Network || full.Substring(root.Length).Contains(":"))
                throw new IOException("Only local files are supported.");
            return full.Length > root.Length ? full.TrimEnd('\\') : full;
        }

        internal static string CheckPath(string path)
        {
            var full = LocalPath(path);
            for (var cursor = full; cursor != null; cursor = Path.GetDirectoryName(cursor))
            {
                try
                {
                    if ((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Skipped linked file or folder · " + cursor);
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return full;
        }

        // Old Quick Deploy libraries may live at an NTFS junction. Resolve the user's chosen
        // source once, without following any link while reading its target or accepting UNC.
        internal static string ResolveSourceDirectory(string path, int hops = 0)
        {
            if (hops >= 12) throw new IOException("Too many nested mod folder links.");
            var full = LocalPath(path);
            var root = Path.GetPathRoot(full);
            var current = root;
            foreach (var part in full.Substring(root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var next = Path.Combine(current, part);
                var attributes = File.GetAttributes(next);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    next = ResolveSourceDirectory(JunctionTarget(next), hops + 1);
                current = next;
            }
            return CheckPath(current);
        }

        private static string JunctionTarget(string path)
        {
            const uint openReparsePoint = 0x00200000;
            const uint backupSemantics = 0x02000000;
            const uint getReparsePoint = 0x000900A8;
            const uint mountPointTag = 0xA0000003;
            using (var link = CreateFile(path, 0, 7, IntPtr.Zero, 3, openReparsePoint | backupSemantics, IntPtr.Zero))
            {
                var buffer = new byte[16384];
                if (!link.IsInvalid && DeviceIoControl(link, getReparsePoint, IntPtr.Zero, 0, buffer, buffer.Length, out var read, IntPtr.Zero) &&
                    read >= 16 && BitConverter.ToUInt32(buffer, 0) == mountPointTag)
                {
                    var offset = 16 + BitConverter.ToUInt16(buffer, 8);
                    var length = BitConverter.ToUInt16(buffer, 10);
                    if (length > 0 && length % 2 == 0 && offset + length <= read)
                    {
                        var target = Encoding.Unicode.GetString(buffer, offset, length);
                        if (target.StartsWith(@"\??\", StringComparison.Ordinal)) return LocalPath(target.Substring(4));
                    }
                }
            }
            throw new IOException("Cannot read directory junction · " + path);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string fileName, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle file, uint control, IntPtr input, int inputLength,
            [Out] byte[] output, int outputLength, out int bytesReturned, IntPtr overlapped);

        internal static string Inside(string root, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(":"))
                throw new IOException("Invalid relative path.");
            var full = Path.GetFullPath(Path.Combine(root, relative));
            var prefix = root.TrimEnd('\\') + "\\";
            if (!PathComparer.Equals(full.TrimEnd('\\'), root.TrimEnd('\\')) &&
                !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Path leads outside the mod folder.");
            return CheckPath(full);
        }

        internal static bool HasManifestOrRestriction(string path) => File.Exists(Path.Combine(path, "manifest.json")) ||
            LoaderFiles.Any(name => File.Exists(Path.Combine(path, name)));

        internal static bool HasLoaderFiles(string folder) =>
            LoaderFiles.Any(name => File.Exists(Path.Combine(folder, name)));

        internal static void CheckModFolder(string folder)
        {
            CheckPath(folder);
            if (File.Exists(Path.Combine(folder, "hd2_license.json")))
                throw new IOException("Zhijian cannot deploy mods containing a license file.");
        }

        internal static Manifest ReadModManifest(Mod mod)
        {
            CheckModFolder(mod.Path);
            var manifest = Manifest.Read(mod.Path);
            if (manifest.Options.Count == 0 && !mod.LooseOnly)
                manifest.Options = mod.Layout.Count > 0 ? mod.Layout : FolderLayout.Of(mod.Path);
            return manifest;
        }

        internal static string DataDirectory(string game)
        {
            game = CheckPath(game);
            var executable = CheckPath(Path.Combine(game, "bin", "helldivers2.exe"));
            var data = CheckPath(Path.Combine(game, "data"));
            if (!File.Exists(executable) || !Directory.Exists(data))
                throw new IOException("Select the game folder containing bin\\helldivers2.exe and the data folder.");
            return data;
        }

        internal static Dictionary<string, object> Read(string path)
        {
            CheckPath(path);
            if (!File.Exists(path)) return new Dictionary<string, object>();
            if (new FileInfo(path).Length > 64 * 1024 * 1024)
                throw new IOException("Configuration file too large · " + Path.GetFileName(path));
            var raw = Json.Parse(File.ReadAllText(path)) as Dictionary<string, object>;
            return raw ?? throw new FormatException("Invalid configuration file · " + Path.GetFileName(path));
        }

        internal static void Write(string path, Dictionary<string, object> value, string backup = null)
        {
            CheckPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".new";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var bytes = new UTF8Encoding(false).GetBytes(Json.Write(value, true));
                    if (bytes.Length > 64 * 1024 * 1024) throw new IOException("Configuration exceeds 64 MB. Original file preserved.");
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, backup == null ? null : CheckPath(backup));
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        internal static string Hash(string path)
        {
            CheckPath(path);
            if (!File.Exists(path)) return null;
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }
    }
}

