using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Hd2Mod;

namespace QuickDeploy
{
    public partial class MainWindow
    {
        private void OpenPresets(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            var menu = new ContextMenu { MaxHeight = 490 };
            var save = new MenuItem { Header = "Save current profile…" };
            save.Click += (s, args) =>
            {
                var input = new TextBox { MaxLength = 48, VerticalAlignment = VerticalAlignment.Center };
                input.Loaded += (_, a) => input.Focus();
                if (!Dialog("Save profile", "Save the current order, enabled mods, install options and Lua loader under a profile name.", input, "Save", height: 265)) return;
                var name = input.Text.Trim();
                if (library.Presets.ContainsKey(name) && MessageBox.Show(this, $"Overwrite “{name}”?", "Save profile",
                    MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                ProfileAction(() => { library.StorePreset(name); return $"Saved “{name}”"; });
            };
            menu.Items.Add(save);
            if (library.Presets.Count > 0) menu.Items.Add(new Separator());
            foreach (var name in library.Presets.Keys.OrderBy(n => n))
            {
                var item = new MenuItem { Header = new TextBlock { Text = name == Library.UndoName ? "Before last switch" : name } };
                var load = new MenuItem { Header = "Load profile" };
                load.Click += (s, args) => ProfileAction(() => library.LoadPreset(name));
                item.Items.Add(load);
                if (name != Library.UndoName)
                {
                    var delete = new MenuItem { Header = "Delete profile…" };
                    delete.Click += (s, args) =>
                    {
                        if (MessageBox.Show(this, $"Delete “{name}”? Mods and current settings will stay unchanged.", "Delete profile",
                            MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                            ProfileAction(() => { library.StorePreset(name, true); return $"Deleted profile “{name}”"; });
                    };
                    item.Items.Add(delete);
                }
                menu.Items.Add(item);
            }
            button.ContextMenu = menu;
            OpenTools(sender, e);
        }

        private void ProfileAction(Func<string> operation)
        {
            try { message = operation(); }
            catch (Exception error) { message = error.Message; }
            Refresh();
            RefreshDeploymentStatuses();
        }

        private void SelectionCountChanged(object sender, SelectionChangedEventArgs e)
        {
            if (BatchButton != null && Rows != null)
                BatchButton.Content = Rows.SelectedItems.Count > 1 ? $"Batch ({Rows.SelectedItems.Count}) ▾" : "Batch ▾";
        }

        private bool batchMenu;
        private void OpenBatch(object sender, RoutedEventArgs e)
        {
            if (Rows.SelectedItems.Count == 0) { message = "Use Ctrl or Shift to select multiple mods."; Refresh(); return; }
            batchMenu = true;
            Rows.ContextMenu.PlacementTarget = (Button)sender;
            Rows.ContextMenu.Placement = PlacementMode.Bottom;
            Rows.ContextMenu.IsOpen = true;
        }

        private void RowActionsOpened(object sender, RoutedEventArgs e)
        {
            var many = batchMenu || Rows.SelectedItems.Count > 1;
            batchMenu = false;
            foreach (FrameworkElement item in Rows.ContextMenu.Items)
                item.Visibility = (item.Tag as string == "batch") == many ? Visibility.Visible : Visibility.Collapsed;
        }

        private List<Mod> Selection() => Rows.SelectedItems.Cast<Mod>().ToList();
        private void RunBatch(string operation)
        {
            var mods = Selection();
            if (operation == "remove" && !ShowPaths("Remove selected mods", $"Remove {mods.Count} entries from the list only. Source and game files will stay intact.",
                mods.Select(m => m.Name), true)) return;
            ProfileAction(() => { library.Batch(mods, operation); return $"Updated {mods.Count} mods · Preview deployment to apply changes"; });
        }

        private void BatchEnable(object sender, RoutedEventArgs e) => RunBatch("on");
        private void BatchDisable(object sender, RoutedEventArgs e) => RunBatch("off");
        private void BatchTop(object sender, RoutedEventArgs e) => RunBatch("top");
        private void BatchBottom(object sender, RoutedEventArgs e) => RunBatch("bottom");
        private void BatchRemove(object sender, RoutedEventArgs e) => RunBatch("remove");

        private async void BatchShare(object sender, RoutedEventArgs e)
        {
            var mods = Selection();
            var folder = PickFolder("Choose an output folder for individual ZIP files", allowNew: true);
            if (folder == null) return;
            await RunAsync(() =>
            {
                var dir = LocalFiles.Inside(folder, "Zhijian-Share-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                if (mods.Any(m => ModDeletion.ContainsPath(m.Path, dir))) throw new IOException("Choose a location outside the mod folders.");
                Directory.CreateDirectory(dir);
                return ProcessBatch(mods, (m, i) => ModShare.Export(m,
                    Path.Combine(dir, $"{i:D3}-{Library.SafeFolderName(m.Name)}.zip"), null), "Exported", dir);
            });
        }

        private async void BatchRecycle(object sender, RoutedEventArgs e)
        {
            var mods = Selection();
            if (!ShowPaths("Recycle local copies", "Only uninstalled copies extracted by Zhijian will be recycled. External folders and deployed mods will be skipped.",
                mods.Select(m => m.Name), true)) return;
            await RunAsync(() => ProcessBatch(mods, (m, i) =>
            {
                if (string.IsNullOrEmpty(m.ManagedArchive)) throw new IOException("External folder");
                ModDeletion.ReviewDiskDeletion(library, m);
                ModDeletion.ArchiveCopy(library, m);
            }, "Recycled", null));
        }

        private string ProcessBatch(List<Mod> mods, Action<Mod, int> action, string verb, string path)
        {
            var skipped = new List<string>();
            for (int i = 0; i < mods.Count; i++)
            {
                try { action(mods[i], i + 1); }
                catch (Exception error) { skipped.Add(mods[i].Name + " · " + error.Message); }
            }
            var result = $"{verb} {mods.Count - skipped.Count} · Skipped {skipped.Count}" + (path == null ? "" : " · " + path);
            if (skipped.Count > 0) Dispatcher.Invoke(() => ShowPaths("Batch results", result, skipped, false));
            return result;
        }

        private bool OfferUpdate(Mod incoming)
        {
            var old = library.MatchUpdate(incoming);
            if (old == null) return false;
            var replace = Dispatcher.Invoke(() => MessageBox.Show(this,
                $"Matching mod ID found. Check the versions before updating.\n\nCurrent entry: {old.Name}\nNew archive: {incoming.Name}\n\nUpdate this entry and keep its order, enabled state, tags and compatible options?\nOld files will remain at {old.Path}\nChoose No to import separately.",
                "Update mod", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No));
            if (replace != MessageBoxResult.Yes) return false;
            library.ReplaceVersion(old, incoming);
            return true;
        }
    }
}
