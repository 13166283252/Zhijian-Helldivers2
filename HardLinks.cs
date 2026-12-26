using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Hd2Mod
{
    internal static class HardLinks
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FileInformation
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
            public uint Volume, SizeHigh, SizeLow, LinkCount, IndexHigh, IndexLow;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicInformation
        {
            public long Creation, Access, Write, Change;
            public uint Attributes;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateHardLink(string link, string existing, IntPtr reserved);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass,
            out BasicInformation info, uint size);

        internal static (string Hash, string Id, uint Links) Read(string path, bool hash = true)
        {
            path = LocalFiles.CheckPath(path);
            if (!File.Exists(path)) return (null, null, 0);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.SequentialScan))
            {
                var (id, links) = Identify(file);
                return (hash ? Hash(file) : null, id, links);
            }
        }

        private static (string Id, uint Links) Identify(FileStream file)
        {
            if (!GetFileInformationByHandle(file.SafeFileHandle, out var info))
                throw Error("Cannot verify file ID", file.Name);
            return ($"{info.Volume:X8}{info.IndexHigh:X8}{info.IndexLow:X8}", info.LinkCount);
        }

        private static string Hash(FileStream file)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
        }

        internal sealed class VerificationScope : IDisposable
        {
            private readonly Dictionary<string, (FileStream Lease, string Hash, bool ReadContents)> verified =
                new Dictionary<string, (FileStream Lease, string Hash, bool ReadContents)>(StringComparer.Ordinal);
            private readonly Dictionary<string, bool> ntfs = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            private readonly FileFingerprints fingerprints;

            internal VerificationScope(FileFingerprints fingerprints = null) => this.fingerprints = fingerprints;

            internal (string Hash, string Id, uint Links) Read(string path, bool requireContent = false, bool cacheable = true)
            {
                path = LocalFiles.CheckPath(path);
                if (!File.Exists(path)) return (null, null, 0);
                FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                    128 * 1024, FileOptions.SequentialScan);
                try
                {
                    var (id, links) = Identify(file);
                    var root = Path.GetPathRoot(path);
                    var key = root.ToUpperInvariant() + id;
                    var stamp = cacheable && fingerprints != null ? GetStamp(file, root, id) : null;
                    var alreadyVerified = verified.TryGetValue(key, out var existing);
                    if (alreadyVerified && (!requireContent || existing.ReadContents))
                    {
                        if (stamp != null) fingerprints.Remember(path, stamp, existing.Hash);
                        return (existing.Hash, id, links);
                    }
                    var cached = !requireContent && stamp != null ? fingerprints.Find(path, stamp) : null;
                    var hash = cached ?? Hash(file);
                    if (stamp != null) fingerprints.Remember(path, stamp, hash);
                    // Reuse a digest only while the same file remains open with write sharing denied.
                    // Opening the path again on each use still detects replacements and moved links.
                    if (alreadyVerified) verified[key] = (existing.Lease, hash, cached == null);
                    else if (verified.Count < 2048)
                    {
                        verified.Add(key, (file, hash, cached == null));
                        file = null;
                    }
                    return (hash, id, links);
                }
                finally { file?.Dispose(); }
            }

            private string GetStamp(FileStream file, string root, string id)
            {
                if (!ntfs.TryGetValue(root, out var supported))
                {
                    try { supported = string.Equals(new DriveInfo(root).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase); }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
                    ntfs.Add(root, supported);
                }
                if (!supported || !GetFileInformationByHandleEx(file.SafeFileHandle, 0, out var basic,
                    (uint)Marshal.SizeOf(typeof(BasicInformation))) || basic.Change <= 0) return null;
                return $"{id}:{file.Length:X}:{basic.Creation:X}:{basic.Write:X}:{basic.Change:X}";
            }

            public void Dispose()
            {
                foreach (var entry in verified.Values) entry.Lease.Dispose();
                verified.Clear();
                fingerprints?.Save();
            }
        }

        internal static void Create(string link, string existing)
        {
            link = LocalFiles.CheckPath(link);
            existing = LocalFiles.CheckPath(existing);
            if (!CreateHardLink(link, existing, IntPtr.Zero))
                throw Error("Cannot create a hard link. Check drive support and write permissions", link);
        }

        private static IOException Error(string message, string path)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            return new IOException(message + " · " + path + " · " + error.Message, error);
        }
    }
}
