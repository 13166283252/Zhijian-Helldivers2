using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Hd2Mod;

namespace QuickDeploy
{
    public partial class MainWindow
    {
        private void ApplyDisplayOptions()
        {
            var compact = appearance.Compact;
            CompactItem.IsChecked = compact;
            HoverItem.IsChecked = appearance.Hover;
            AnimationItem.IsChecked = appearance.Animation;
            Resources["RowPadding"] = compact ? new Thickness(10, 2, 10, 2) : new Thickness(16, 9, 16, 9);
            Resources["CoverSize"] = compact ? 32d : 44d;
            Resources["ThumbSize"] = compact ? 28d : 39d;
            Resources["BadgeDock"] = compact ? Dock.Right : Dock.Bottom;
            Resources["BadgeLimit"] = compact ? 218d : 480d;
            Resources["TagLimit"] = compact ? 105d : 300d;

        }

        private void DisplayChanged(object sender, RoutedEventArgs e)
        {
            try { appearance.Set(appearance.Current, CompactItem.IsChecked, HoverItem.IsChecked, AnimationItem.IsChecked); }
            catch (Exception error) { message = error.Message; Refresh(); }
            ApplyDisplayOptions();
        }

        private void EditNote(object sender, RoutedEventArgs e)
        {
            if (!(Rows.SelectedItem is Mod mod)) return;
            var input = new TextBox { Text = mod.Note, MaxLength = 240, VerticalAlignment = VerticalAlignment.Center };
            input.Loaded += (s, args) => { input.Focus(); input.SelectAll(); };
            if (!Dialog("Edit note", mod.Name + "\nNotes are searchable. Clear the text and save to remove the note.", input, "Save", height: 245)) return;
            var old = mod.Note;
            mod.Note = input.Text.Trim();
            try { library.Save(); message = "Note saved."; }
            catch (Exception error) { mod.Note = old; message = error.Message; }
            Refresh(mod);
        }

        private string CoverPath(string id) => Path.Combine(library.Home, "covers", id + ".img");

        private BitmapImage CoverPreview(Mod mod, int size)
        {
            var id = mod.Cover;
            return (id == null ? null : LoadPreviewImage(CoverPath(id), size)) ?? LoadModPreview(mod.Path, mod.Layout, size);
        }

        internal void SaveCover(Mod mod, string path)
        {
            string next = null;
            if (path != null)
            {
                next = Guid.NewGuid().ToString("N");
                var destination = LocalFiles.CheckPath(CoverPath(next));
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                var source = LocalFiles.CheckPath(path);
                if (!IsPreviewImage(source) || new FileInfo(source).Length > 24 * 1024 * 1024)
                    throw new IOException("Select an image up to 24 MB.");
                using (var input = File.OpenRead(source))
                using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    input.CopyTo(output);
                if (LoadPreviewImage(destination, 128) == null)
                {
                    File.Delete(destination);
                    throw new IOException("Cannot read this image. Try PNG or JPG.");
                }
            }
            var previous = mod.Cover;
            mod.Cover = next;
            try { library.Save(); }
            catch { mod.Cover = previous; throw; }
            rowPreviews.Remove(mod.Path);
            if (previous != null && !library.Mods.Any(m => m.Cover == previous))
            {
                try { File.Delete(LocalFiles.CheckPath(CoverPath(previous))); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private void ChooseCover(object sender, RoutedEventArgs e)
        {
            if (!(Rows.SelectedItem is Mod mod)) return;
            var picker = new OpenFileDialog { Title = "Choose cover", Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp" };
            if (picker.ShowDialog(this) == true) ChangeCover(mod, picker.FileName);
        }

        private void ResetCover(object sender, RoutedEventArgs e)
        {
            if (Rows.SelectedItem is Mod mod) ChangeCover(mod, null);
        }

        private void ChangeCover(Mod mod, string source)
        {
            try { SaveCover(mod, source); message = source == null ? "Original cover restored." : "Custom cover saved."; }
            catch (Exception error) { message = error.Message; }
            Refresh(mod);
        }

        private ToolTip HoverPreview(Button owner, Mod mod, BitmapImage thumb)
        {
            var tip = new ToolTip { Content = "Click to enlarge", MaxWidth = 360, Placement = System.Windows.Controls.Primitives.PlacementMode.Right };
            tip.Opened += async (s, e) =>
            {
                if (!appearance.Hover) { tip.Content = "Click to enlarge"; return; }
                var image = new Image { Source = thumb, MaxWidth = 320, MaxHeight = 280, Stretch = Stretch.Uniform };
                tip.Content = image;
                var id = mod.Cover;
                await previewWorkers.WaitAsync();
                try
                {
                    if (!tip.IsOpen || owner.DataContext != mod) return;
                    var full = await Task.Run(() => CoverPreview(mod, 640));
                    if (tip.IsOpen && owner.DataContext == mod && id == mod.Cover && full != null) image.Source = full;
                }
                finally { previewWorkers.Release(); }
            };
            tip.Closed += (s, e) => tip.Content = "Click to enlarge";
            return tip;
        }
    }
}
