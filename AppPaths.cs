using System;
using System.IO;

namespace Hd2Mod
{
    /// <summary>至简自己的数据目录名，并负责从旧版 HD2 Mod Quick Deploy 的目录迁移。</summary>
    internal static class AppPaths
    {
        public const string HomeName = "至简MOD管理器";
        public const string LegacyHomeName = "HD2ModQuickDeployOffline";
        public const string WorkspaceName = ".zhijian";
        public const string LegacyWorkspaceName = ".hd2-quick-deploy-offline";

        public static string DefaultHome =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), HomeName);

        public static string LegacyHome =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), LegacyHomeName);

        /// <summary>Reuse a legacy profile in place when there is no current profile.</summary>
        public static string PrepareHome()
        {
            var home = DefaultHome;
            var legacy = LegacyHome;
            return Directory.Exists(home) || !Directory.Exists(legacy) ? home : legacy;
        }
        /// <summary>Resolve the ownership workspace without modifying the game directory.</summary>
        public static string Workspace(string data)
        {
            var workspace = LocalFiles.CheckPath(Path.Combine(data, WorkspaceName));
            var legacy = LocalFiles.CheckPath(Path.Combine(data, LegacyWorkspaceName));
            if (!Directory.Exists(legacy)) return workspace;
            if (Directory.Exists(workspace))
                throw new IOException("Two deployment workspaces found. Check the old and current records before continuing.");
            return legacy;
        }
    }
}
