using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hd2Mod;

namespace QuickDeploy
{
    public partial class MainWindow
    {
        private readonly Dictionary<string, Task<BitmapImage>> rowPreviews =
            new Dictionary<string, Task<BitmapImage>>(StringComparer.OrdinalIgnoreCase);
        private readonly SemaphoreSlim previewWorkers = new SemaphoreSlim(3);

        private void LoadRowPreview(object sender, RoutedEventArgs e) => UpdateRowPreview((Button)sender);

        private void RowPreviewChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            var button = (Button)sender;
            if (button.IsLoaded) UpdateRowPreview(button);
        }

        private async void UpdateRowPreview(Button button)
        {
            button.Content = "—";
            button.ToolTip = "Looking for a preview…";
            if (!(button.DataContext is Mod mod)) return;
            var path = mod.Path;
            var cover = mod.Cover;
            if (!rowPreviews.TryGetValue(path, out var work))
            {
                if (rowPreviews.Count >= 384)
                {
                    var evict = rowPreviews.FirstOrDefault(pair => pair.Value.IsCompleted).Key;
                    if (evict != null) rowPreviews.Remove(evict);
                    else return;
                }
                work = ReadRowPreview(mod);
                rowPreviews.Add(path, work);
            }
            var bitmap = await work;
            if (cover != mod.Cover || !ReferenceEquals(button.DataContext, mod) || !Library.TagNames.Equals(path, mod.Path)) return;
            if (bitmap == null) { button.ToolTip = "Right-click to set a cover"; return; }
            var thumb = new Image { Source = bitmap, Stretch = Stretch.UniformToFill, ClipToBounds = true };
            thumb.SetResourceReference(WidthProperty, "ThumbSize");
            thumb.SetResourceReference(HeightProperty, "ThumbSize");
            button.Content = thumb;
            button.ToolTip = HoverPreview(button, mod, bitmap);
        }

        private async Task<BitmapImage> ReadRowPreview(Mod mod)
        {
            await previewWorkers.WaitAsync();
            try { return await Task.Run(() => CoverPreview(mod, 88)); }
            finally { previewWorkers.Release(); }
        }

        private async void ShowModPreview(object sender, RoutedEventArgs e)
        {
            var mod = (sender as Button)?.DataContext as Mod ?? Rows.SelectedItem as Mod;
            if (mod == null || busy) return;
            var path = mod.Path;
            var bitmap = await Task.Run(() => CoverPreview(mod, 1120));
            if (busy || !Library.TagNames.Equals(path, mod.Path)) return;
            if (bitmap == null)
            {
                message = $"No preview available for {mod.Name}.";
                Refresh();
                return;
            }
            var preview = new Image { Source = bitmap, Stretch = Stretch.Uniform, Margin = new Thickness(8) };
            Dialog("Mod preview", mod.Name, preview, "Close", cancelable: false);
        }

        internal static BitmapImage LoadModPreview(string path, List<ManifestOption> fallback, int width)
        {
            try
            {
                path = LocalFiles.CheckPath(path);
                if (!Directory.Exists(path)) return null;
                Manifest manifest;
                try { manifest = Manifest.Read(path); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is FormatException)
                {
                    manifest = new Manifest();
                }

                var options = manifest.Options.Count > 0 ? manifest.Options : fallback;
                var mod = new Mod { Path = path };
                var candidates = new List<string>();
                if (!string.IsNullOrWhiteSpace(manifest.IconPath)) candidates.Add(SafeInside(path, manifest.IconPath));
                foreach (var name in new[] { "preview.png", "preview.jpg", "thumbnail.png", "thumbnail.jpg", "icon.png" })
                    candidates.Add(SafeInside(path, name));
                foreach (var option in options.Take(12))
                {
                    candidates.Add(ResolveOptionImage(mod, manifest, option, null));
                    foreach (var sub in option.SubOptions.Take(12))
                        candidates.Add(ResolveOptionImage(mod, manifest, option, sub));
                }
                candidates.Add(FindFirstImage(path));
                foreach (var folder in Directory.EnumerateDirectories(path).Take(24))
                {
                    // Reuse the path check to avoid reading images through linked folders.
                    var safe = SafeInside(path, Path.GetFileName(folder));
                    if (safe != null) candidates.Add(FindFirstImage(safe));
                }
                foreach (var candidate in candidates.Where(candidate => candidate != null)
                    .Distinct(Library.TagNames).Take(24))
                {
                    if (!File.Exists(candidate) || !IsPreviewImage(candidate)) continue;
                    var image = LoadPreviewImage(candidate, width);
                    if (image != null) return image;
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException) { }
            return null;
        }
    }
}
