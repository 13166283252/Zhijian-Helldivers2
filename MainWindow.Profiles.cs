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
            var save = new MenuItem { Header = "保存当前方案…" };
            save.Click += (s, args) =>
            {
                var input = new TextBox { MaxLength = 48, VerticalAlignment = VerticalAlignment.Center };
                input.Loaded += (_, a) => input.Focus();
                if (!Dialog("保存方案", "输入方案名，保存顺序、启停、安装选项与 Lua 加载器。", input, "保存", height: 230)) return;
                var name = input.Text.Trim();
                if (library.Presets.ContainsKey(name) && MessageBox.Show(this, $"覆盖「{name}」？", "保存方案",
                    MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                ProfileAction(() => { library.StorePreset(name); return $"已保存「{name}」"; });
            };
            menu.Items.Add(save);
            if (library.Presets.Count > 0) menu.Items.Add(new Separator());
            foreach (var name in library.Presets.Keys.OrderBy(n => n))
            {
                var item = new MenuItem { Header = new TextBlock { Text = name } };
                var load = new MenuItem { Header = "载入方案" };
                load.Click += (s, args) => ProfileAction(() => library.LoadPreset(name));
                item.Items.Add(load);
                if (name != Library.UndoName)
                {
                    var delete = new MenuItem { Header = "删除方案…" };
                    delete.Click += (s, args) =>
                    {
                        if (MessageBox.Show(this, $"删除方案「{name}」？MOD 和当前配置会保留。", "删除方案",
                            MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                            ProfileAction(() => { library.StorePreset(name, true); return $"已删除方案「{name}」"; });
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
                BatchButton.Content = Rows.SelectedItems.Count > 1 ? $"批量 ({Rows.SelectedItems.Count}) ▾" : "批量 ▾";
        }

        private bool batchMenu;
        private void OpenBatch(object sender, RoutedEventArgs e)
        {
            if (Rows.SelectedItems.Count == 0) { message = "按住 Ctrl 或 Shift 选择多个 MOD。"; Refresh(); return; }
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
            if (operation == "remove" && !ShowPaths("移除所选 MOD", $"仅移除 {mods.Count} 个列表项，保留源文件和游戏文件。",
                mods.Select(m => m.Name), true)) return;
            ProfileAction(() => { library.Batch(mods, operation); return $"已处理 {mods.Count} 个 MOD · 请预览部署"; });
        }

        private void BatchEnable(object sender, RoutedEventArgs e) => RunBatch("on");
        private void BatchDisable(object sender, RoutedEventArgs e) => RunBatch("off");
        private void BatchTop(object sender, RoutedEventArgs e) => RunBatch("top");
        private void BatchBottom(object sender, RoutedEventArgs e) => RunBatch("bottom");
        private void BatchRemove(object sender, RoutedEventArgs e) => RunBatch("remove");

        private async void BatchShare(object sender, RoutedEventArgs e)
        {
            var mods = Selection();
            var folder = PickFolder("选择分享目录，每个 MOD 生成一个 ZIP", allowNew: true);
            if (folder == null) return;
            await RunAsync(() =>
            {
                var dir = LocalFiles.Inside(folder, "至简分享-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                if (mods.Any(m => ModDeletion.ContainsPath(m.Path, dir))) throw new IOException("请选择 MOD 目录外的位置。");
                Directory.CreateDirectory(dir);
                return ProcessBatch(mods, (m, i) => ModShare.Export(m,
                    Path.Combine(dir, $"{i:D3}-{Library.SafeFolderName(m.Name)}.zip"), null), "导出", dir);
            });
        }

        private async void BatchRecycle(object sender, RoutedEventArgs e)
        {
            var mods = Selection();
            if (!ShowPaths("回收本地副本", "仅回收至简解压且已卸载的副本。外部目录和已部署项会跳过。",
                mods.Select(m => m.Name), true)) return;
            await RunAsync(() => ProcessBatch(mods, (m, i) =>
            {
                if (string.IsNullOrEmpty(m.ManagedArchive)) throw new IOException("外部目录");
                ModDeletion.ReviewDiskDeletion(library, m);
                ModDeletion.ArchiveCopy(library, m);
            }, "回收", null));
        }

        private string ProcessBatch(List<Mod> mods, Action<Mod, int> action, string verb, string path)
        {
            var skipped = new List<string>();
            for (int i = 0; i < mods.Count; i++)
            {
                try { action(mods[i], i + 1); }
                catch (Exception error) { skipped.Add(mods[i].Name + " · " + error.Message); }
            }
            var result = $"{verb} {mods.Count - skipped.Count} 个 · 跳过 {skipped.Count} 个" + (path == null ? "" : " · " + path);
            if (skipped.Count > 0) Dispatcher.Invoke(() => ShowPaths("批量处理结果", result, skipped, false));
            return result;
        }

        private bool OfferUpdate(Mod incoming)
        {
            var old = library.MatchUpdate(incoming);
            if (old == null) return false;
            var replace = Dispatcher.Invoke(() => MessageBox.Show(this,
                $"检测到相同的 MOD 标识。请核对版本。\n\n原条目：{old.Name}\n导入包：{incoming.Name}\n\n是否更新原条目并保留顺序、启停、标签和兼容选项？\n旧文件保留在 {old.Path}\n选择「否」将作为独立 MOD 导入。",
                "更新 MOD", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No));
            if (replace != MessageBoxResult.Yes) return false;
            library.ReplaceVersion(old, incoming);
            return true;
        }
    }
}
