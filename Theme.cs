using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Hd2Mod;

namespace QuickDeploy
{
    internal enum Palette { Light, Dark, Helldivers }

    internal sealed class ThemePreference
    {
        private readonly string path;
        internal Palette Current { get; private set; }
        internal bool Compact { get; private set; }
        internal bool Hover { get; private set; } = true;
        internal bool Animation { get; private set; } = true;

        internal ThemePreference(string profile)
        {
            path = Path.Combine(profile, "appearance.json");
            try {
                var saved = LocalFiles.Read(path);
                Compact = Json.Bool(saved, "compact");
                Hover = Json.Bool(saved, "hover", true);
                Animation = Json.Bool(saved, "animation", true);
                var name = Json.Str(saved, "theme");
                Current = name == "helldivers" ? Palette.Helldivers : name == "dark" ? Palette.Dark : Palette.Light; }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is FormatException) { }
        }

        internal void Set(Palette next) => Set(next, Compact, Hover, Animation);

        internal void Set(Palette next, bool compact, bool hover, bool animation)
        {
            LocalFiles.Write(path, new Dictionary<string, object> {
                ["theme"] = next.ToString().ToLowerInvariant(), ["compact"] = compact,
                ["hover"] = hover, ["animation"] = animation });
            Compact = compact;
            Hover = hover;
            Animation = animation;
            Current = next;
        }
    }

    internal static class Theme
    {
        private static Palette active;
        private static bool dark => active != Palette.Light;

        internal static void Apply(Palette next)
        {
            if (active == next) return;
            var resource = "Palette." + next + ".xaml";
            Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/ZhijianModManager;component/" + resource, UriKind.Absolute),
            };
            active = next;
        }

        internal static void Attach(Window window) => window.SourceInitialized += (sender, args) => RefreshCaption(window);

        internal static void RefreshCaption(Window window)
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            const int immersiveDarkMode = 20, captionColor = 35, textColor = 36;
            var enabled = dark ? 1 : 0;
            DwmSetWindowAttribute(handle, immersiveDarkMode, ref enabled, sizeof(int));
            var caption = dark ? BrushColorRef("Canvas") : -1;
            var text = dark ? BrushColorRef("Ink") : -1;
            DwmSetWindowAttribute(handle, captionColor, ref caption, sizeof(int));
            DwmSetWindowAttribute(handle, textColor, ref text, sizeof(int));
        }

        private static int BrushColorRef(string key)
        {
            var color = ((SolidColorBrush)Application.Current.FindResource(key)).Color;
            return color.R | color.G << 8 | color.B << 16;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }
}
