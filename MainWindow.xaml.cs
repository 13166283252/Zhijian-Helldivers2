using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hd2Mod;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace QuickDeploy
{
    public partial class MainWindow : Window
    {
        private readonly Library library;
        private readonly FileFingerprints fingerprints;
        private readonly ThemePreference appearance;
        private List<Mod> shown = new List<Mod>();
        private string tagFilter;
        private string message;
        private bool busy, verifyingDeployment;
        private int deploymentRevision;
        private Point dragStart;
        private Mod dragItem;
        private bool dragging;

        public MainWindow() : this(AppPaths.PrepareHome()) { }

        internal MainWindow(string home)
        {
            library = new Library(home);
            fingerprints = new FileFingerprints(library.Home);
            appearance = new ThemePreference(library.Home);
            Theme.Apply(appearance.Current);
            if (library.Game == null) library.Game = DetectGame();
            InitializeComponent();
            ApplyDisplayOptions();
            Theme.Attach(this);
            Closing += (s, e) =>
            {
                if (!busy) return;
                e.Cancel = true;
                StatusLine.Text = "操作正在进行，完成后请再关闭至简。";
            };
            Refresh();
            Loaded += (sender, args) => RefreshDeploymentStatuses();
        }

        private static string DetectGame()
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view)
                    .OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 553850"))
                {
                    var path = key?.GetValue("InstallLocation") as string;
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    try { LocalFiles.DataDirectory(path); return path; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            return null;
        }

        private IEnumerable<string> FilterTags => library.Tags.Union(library.Mods.SelectMany(m => m.SearchTags), Library.TagNames);

        private void Refresh(Mod selected = null, bool scroll = false)
        {
            if (Rows == null || Empty == null || TagFilterButton == null || library == null) return;
            var multi = selected == null && Rows.SelectedItems.Count > 1 ? Selection() : null;
            selected = selected ?? Rows.SelectedItem as Mod;
            var query = Search.Text.Trim();
            if (tagFilter != null && !FilterTags.Contains(tagFilter, Library.TagNames)) tagFilter = null;
            shown = library.Mods.Where(mod =>
                (EnabledOnly.IsChecked != true || mod.Enabled) &&
                (DisabledOnly.IsChecked != true || !mod.Enabled) &&
                (tagFilter == null || mod.SearchTags.Contains(tagFilter, Library.TagNames)) &&
                (query.Length == 0 || mod.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                 mod.Note.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0)).ToList();
            Rows.ItemsSource = shown;
            if (multi != null)
            {
                foreach (var item in multi.Where(shown.Contains)) Rows.SelectedItems.Add(item);
            }
            else Rows.SelectedItem = selected;
            if (scroll && selected != null && shown.Contains(selected)) Rows.ScrollIntoView(selected);
            Empty.Text = library.Mods.Count == 0 ? "同步一个解压后的 MOD 文件夹" : shown.Count == 0 ? "没有匹配的 MOD" : "";
            GamePath.Text = library.Game ?? "尚未选择游戏目录";
            GamePath.ToolTip = library.Game;
            var tagLabel = new TextBlock
            {
                Text = (tagFilter ?? "标签") + " ▾", MaxWidth = 125, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            tagLabel.SetResourceReference(TextBlock.ForegroundProperty, Library.TagNames.Equals(tagFilter, "冲突") ? "ConflictInk" : "Ink");
            TagFilterButton.Content = tagLabel;
            TagFilterButton.ToolTip = tagFilter ?? "按标签筛选或管理标签";
            StatusLine.Text = message ?? $"{library.Mods.Count} 个 MOD · {library.Mods.Count(m => m.Enabled)} 个已启用";
        }

        private void SearchChanged(object sender, TextChangedEventArgs e) => Refresh();
        private void FilterChanged(object sender, RoutedEventArgs e) => Refresh();

        private void ClipListViewport(object sender, SizeChangedEventArgs e)
        {
            // WPF Border rounds its own background but does not clip row backgrounds.
            var radius = Math.Max(0, ListFrame.CornerRadius.TopLeft - ListFrame.BorderThickness.Left);
            var clip = new RectangleGeometry(new Rect(e.NewSize), radius, radius);
            clip.Freeze();
            ((Grid)sender).Clip = clip;
        }

        private static T FindAncestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null && !(node is T))
            {
                try { node = VisualTreeHelper.GetParent(node); }
                catch (InvalidOperationException) { return null; }
            }
            return node as T;
        }

        private Mod ModUnderMouse(Point point)
        {
            var hit = Rows.InputHitTest(point) as DependencyObject;
            var row = FindAncestor<ListBoxItem>(hit);
            return row?.DataContext as Mod;
        }

        private void SelectContextRow(object sender, MouseButtonEventArgs e)
        {
            var hit = ModUnderMouse(e.GetPosition(Rows));
            if (hit == null || !Rows.SelectedItems.Contains(hit)) Rows.SelectedItem = hit;
        }

        private void RowMouseDown(object sender, MouseButtonEventArgs e)
        {
            dragItem = null;
            if (e.ChangedButton != MouseButton.Left || Keyboard.Modifiers != ModifierKeys.None || Rows.SelectedItems.Count > 1) return;
            var source = e.OriginalSource as DependencyObject;
            if (FindAncestor<ButtonBase>(source) != null || FindAncestor<ScrollBar>(source) != null ||
                FindAncestor<TextBoxBase>(source) != null) return;
            dragStart = e.GetPosition(Rows);
            dragItem = ModUnderMouse(dragStart);
        }

        private void RowMouseMove(object sender, MouseEventArgs e)
        {
            if (dragItem == null || e.LeftButton != MouseButtonState.Pressed)
            {
                if (e.LeftButton != MouseButtonState.Pressed) dragItem = null;
                return;
            }
            if (dragging || !(e.OriginalSource is DependencyObject)) return;
            var point = e.GetPosition(Rows);
            if (Math.Abs(point.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(point.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            dragging = true;
            try
            {
                DragDrop.DoDragDrop(Rows, dragItem, DragDropEffects.Move);
            }
            finally
            {
                dragging = false;
                dragItem = null;
            }
            e.Handled = true;
        }

        private void RowDragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(typeof(Mod))) return;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            var target = ModUnderMouse(e.GetPosition(Rows));
            if (target != null)
            {
                Rows.SelectedItem = target;
                StatusLine.Text = "松开鼠标，将 MOD 移动到“" + target.Name + "”附近";
            }
        }

        private void RowDrop(object sender, DragEventArgs e)
        {
            if (!(e.Data.GetData(typeof(Mod)) is Mod dragged)) return;
            var target = ModUnderMouse(e.GetPosition(Rows));
            if (target == dragged) return;
            var oldIndex = library.Mods.IndexOf(dragged);
            if (oldIndex < 0) return;

            var insert = target == null ? library.Mods.Count : library.Mods.IndexOf(target);
            if (target != null)
            {
                var container = Rows.ItemContainerGenerator.ContainerFromItem(target) as ListBoxItem;
                if (container != null && e.GetPosition(container).Y > container.ActualHeight / 2) insert++;
            }
            if (oldIndex < insert) insert--;
            if (insert < 0) insert = 0;
            if (insert > library.Mods.Count) insert = library.Mods.Count;
            if (insert == oldIndex)
            {
                e.Handled = true;
                return;
            }

            CommitMove(dragged, insert);
            e.Handled = true;
        }

        private bool Update(Action action, Mod selected = null, bool scroll = false, bool reuseAnalysis = false)
        {
            try { library.CommitList(action); message = null; }
            catch (Exception error) { message = error.Message; }
            Refresh(selected, scroll);
            RefreshDeploymentStatuses(reuseAnalysis);
            return message == null;
        }

        private async Task RunAsync(Func<string> action)
        {
            if (busy) return;
            busy = true;
            Surface.IsEnabled = false;
            StatusLine.Text = "处理中…";
            try { message = await Task.Run(action); }
            catch (Exception error) { message = error.Message; }
            finally
            {
                busy = false;
                Surface.IsEnabled = true;
                Refresh();
                RefreshDeploymentStatuses();
            }
        }

        private static bool IsArchive(string path)
        {
            var extension = Path.GetExtension(path);
            return extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".7z", StringComparison.OrdinalIgnoreCase);
        }

        private bool ImportArchiveWithPassword(string path, List<string> skipped)
        {
            string password = null;
            while (true)
            {
                try
                {
                    return library.ImportArchive(path, password);
                }
                catch (ArchivePasswordRequiredException error)
                {
                    var retry = !string.IsNullOrEmpty(password);
                    var asked = Dispatcher.Invoke(() => AskArchivePassword(Path.GetFileName(path), error.Message, retry));
                    if (asked == null)
                    {
                        skipped.Add(Path.GetFileName(path) + " · 已取消密码输入。");
                        return false;
                    }
                    password = asked;
                }
            }
        }

        private string AskArchivePassword(string fileName, string reason, bool retry)
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = "压缩包：" + fileName,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
            });
            panel.Children.Add(new TextBlock
            {
                Text = retry ? "密码不正确，请重试。取消会跳过这个压缩包。" : "该压缩包带有密码，请输入密码后继续解压。",
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("Muted"),
                Margin = new Thickness(0, 0, 0, 12),
            });
            var box = new PasswordBox { MinHeight = 30, Margin = new Thickness(0, 0, 0, 8) };
            panel.Children.Add(box);
            if (!string.IsNullOrWhiteSpace(reason))
                panel.Children.Add(new TextBlock
                {
                    Text = reason,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (Brush)FindResource("Muted"),
                });
            box.Focus();
            return Dialog("加密压缩包", "输入压缩包密码", panel, "解压") ? box.Password : null;
        }

        private static string PickFolder(string description, string initial = null, bool allowNew = false)
        {
            using (var picker = new Forms.FolderBrowserDialog
            {
                Description = description, ShowNewFolderButton = allowNew,
                SelectedPath = Directory.Exists(initial) ? initial : "",
            })
                return picker.ShowDialog() == Forms.DialogResult.OK ? picker.SelectedPath : null;
        }

        private void ChooseGame(object sender, RoutedEventArgs e)
        {
            var folder = PickFolder("选择 Helldivers 2 游戏目录");
            if (folder == null) return;
            Update(() => library.SetGame(folder));
        }

        private void ChooseModLibrary(object sender, RoutedEventArgs e)
        {
            var folder = PickFolder("选择以后解压导入 MOD 的存放位置。已有 MOD 会继续使用原目录。",
                library.ArchiveRoot, allowNew: true);
            if (folder == null) return;
            try
            {
                library.SetArchiveRoot(folder);
                message = "新的 MOD 库位置 · " + library.ArchiveRoot;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
            {
                message = "无法设置 MOD 库位置 · " + error.Message;
            }
            Refresh();
        }

        private async void MoveModLibrary(object sender, RoutedEventArgs e)
        {
            await RunAsync(() =>
            {
                var moves = LibraryMigration.Review(library);
                if (moves.Count == 0) return "没有可迁移的已解压 MOD。请先设置新的 MOD 库位置。";
                var count = moves.Sum(move => move.Mods.Count);
                var confirmed = Dispatcher.Invoke(() => ShowPaths("迁移已有 MOD",
                    $"把 {count} 个 MOD 迁移到当前库。校验通过并保存新路径后，至简会清理旧副本。" +
                    Environment.NewLine + library.ArchiveRoot, moves.Select(move => move.Display), true));
                if (!confirmed) return "已取消迁移。";
                var leftovers = LibraryMigration.Apply(library, moves);
                if (leftovers.Count > 0)
                    Dispatcher.Invoke(() => ShowPaths("旧副本仍保留", "新路径已保存。以下旧目录还有未清理的文件。", leftovers, false));
                return $"已迁移 {count} 个 MOD，启停与安装选项已保留。" +
                    (leftovers.Count == 0 ? "" : $" 有 {leftovers.Count} 个旧目录未完全清理。");
            });
        }

        private void OpenModLibrary(object sender, RoutedEventArgs e)
        {
            try
            {
                var root = library.CheckArchiveRoot(library.ArchiveRoot, library.Game);
                Directory.CreateDirectory(root);
                OpenFolder(root);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException
                || error is ArgumentException || error is Win32Exception || error is InvalidOperationException)
            {
                message = "无法打开 MOD 库文件夹：" + error.Message;
                Refresh();
            }
        }

        private void OpenTools(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.Placement = PlacementMode.Bottom;
            button.ContextMenu.IsOpen = true;
        }

        private void OpenAppearance(object sender, RoutedEventArgs e)
        {
            LightThemeItem.IsChecked = appearance.Current == Palette.Light;
            DarkThemeItem.IsChecked = appearance.Current == Palette.Dark;
            HelldiversThemeItem.IsChecked = appearance.Current == Palette.Helldivers;
            OpenTools(sender, e);
        }

        private void ChooseTheme(object sender, RoutedEventArgs e)
        {
            try
            {
                appearance.Set(ReferenceEquals(sender, HelldiversThemeItem) ? Palette.Helldivers :
                    ReferenceEquals(sender, DarkThemeItem) ? Palette.Dark : Palette.Light);
                Theme.Apply(appearance.Current);
                Theme.RefreshCaption(this);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                message = "无法保存外观设置 · " + error.Message;
                Refresh();
            }
        }

        private void RecheckDeployment(object sender, RoutedEventArgs e) => RefreshDeploymentStatuses();

        private bool fullScanPending;
        private async void RefreshDeploymentStatuses(bool reuseAnalysis = false)
        {
            fullScanPending |= !reuseAnalysis;
            deploymentRevision++;
            if (verifyingDeployment || busy) return;
            verifyingDeployment = true;
            try
            {
                int revision;
                do
                {
                    revision = deploymentRevision;
                    var game = library.Game;
                    var mods = library.Mods.Select(mod => new Mod
                    {
                        Path = mod.Path, Name = mod.Name, Enabled = mod.Enabled, LuaLoader = mod.LuaLoader,
                        LooseOnly = mod.LooseOnly, Options = mod.Options, Layout = mod.Layout, PreviousPaths = mod.PreviousPaths,
                    }).ToList();
                    foreach (var mod in library.Mods) mod.DeploymentStatus = game == null ? "未选游戏目录" : "正在核对";
                    if (mods.Count == 0) return;
                    var detected = library.Mods.Select(m => m.Analysis).ToArray();
                    if (fullScanPending || detected.Any(a => a == null))
                    {
                        detected = await Task.Run(() => ModAnalysis.Scan(mods));
                        if (revision != deploymentRevision || busy) continue;
                        fullScanPending = false;
                    }
                    else ModAnalysis.Check(mods, detected);
                    bool changed = false;
                    for (int i = 0; i < mods.Count; i++)
                    {
                        var item = library.Mods[i];
                        var result = item.Analysis = detected[i];
                        if (item.CheckNote == result.Warning && item.AutoLua == result.Lua && item.Categories.SequenceEqual(result.Tags)) continue;
                        item.AutoLua = result.Lua;
                        item.Categories = result.Tags.ToArray();
                        item.CheckNote = result.Warning;
                        changed = true;
                    }
                    if (changed) Refresh();
                    if (game == null) return;
                    Dictionary<string, string> statuses = null;
                    try { statuses = await Task.Run(() => new Deployment(game).ReadStatuses(mods)); }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                        error is FormatException || error is ArgumentException) { }
                    if (revision != deploymentRevision || busy) continue;
                    foreach (var mod in library.Mods)
                        mod.DeploymentStatus = statuses != null && statuses.TryGetValue(mod.Path, out var status) ? status : "需核对";
                }
                while (revision != deploymentRevision && !busy);
            }
            finally { verifyingDeployment = false; }
        }

        private async void ViewExternalPatches(object sender, RoutedEventArgs e)
        {
            await RunAsync(() =>
            {
                if (string.IsNullOrEmpty(library.Game)) return "请先选择游戏目录。";
                var game = library.Game;
                var files = new Deployment(game).UnregisteredPatches();
                if (files.Count == 0) return "当前未发现账本之外的补丁。";
                Dispatcher.Invoke(() => ShowPaths("外部补丁", "以下文件在当前部署账本之外，可能由其他管理器使用。",
                    files.Select(name => Path.Combine(game, "data", name)), false));
                return $"发现 {files.Count} 个外部补丁。";
            });
        }

        private void OpenRecycledCopies(object sender, RoutedEventArgs e)
        {
            var folder = library.RecycleFolder(library.ArchiveRoot);
            if (!Directory.Exists(folder)) folder = library.RecycleFolder(library.DefaultArchiveRoot);
            if (Directory.Exists(folder)) OpenFolder(folder);
            else
            {
                message = "回收目录目前为空。";
                Refresh();
            }
        }
        private void OpenSelectedModFolder(object sender, RoutedEventArgs e)
        {
            if (!(Rows.SelectedItem is Mod mod)) return;
            if (!Directory.Exists(mod.Path))
            {
                message = "找不到 MOD 文件夹：" + mod.Path;
                Refresh();
                return;
            }
            try { OpenFolder(mod.Path); }
            catch (Exception error) when (error is Win32Exception || error is InvalidOperationException)
            {
                message = "无法打开 MOD 文件夹：" + error.Message;
                Refresh();
            }
        }

        private async void ShareMod(object sender, RoutedEventArgs e)
        {
            if (!(Rows.SelectedItem is Mod mod)) return;
            var picker = new SaveFileDialog
            {
                Title = "将「" + mod.Name + "」打包为 ZIP",
                FileName = Library.SafeFolderName(mod.Name) + "-MOD.zip",
                Filter = "ZIP 压缩包 (*.zip)|*.zip", AddExtension = true, DefaultExt = ".zip", OverwritePrompt = true,
            };
            if (picker.ShowDialog(this) != true) return;
            await RunAsync(() =>
            {
                var destination = LocalFiles.CheckPath(picker.FileName);
                var id = HardLinks.Read(destination, false).Id;
                ModShare.Export(mod, destination, id);
                return "已生成分享 ZIP · " + destination;
            });
        }

        private void OpenFolder(string folder)
        {
            using (Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"")
            {
                UseShellExecute = true,
            })) { }
        }

        private static bool LooksLikeLuaLoader(Mod mod)
        {
            var name = (mod.Name ?? "").ToLowerInvariant();
            if (name.Contains("loader") || name.Contains("加载器") || name.Contains("chef") ||
                name.Contains("bingus") || name.Contains("mdl3") || name.Contains("boot mod"))
                return true;
            try
            {
                if (LocalFiles.HasLoaderFiles(mod.Path)) return true;
                foreach (var folder in Deploy.IncludedFolders(mod))
                    foreach (var patch in Directory.EnumerateFiles(folder, "*.patch_*"))
                        if (Deploy.HasLoaderScript(patch)) return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (FormatException) { }
            return false;
        }

        private void ChooseLuaLoader(object sender, RoutedEventArgs e)
        {
            var candidates = library.Mods.Where(LooksLikeLuaLoader).ToList();
            if (candidates.Count == 0) candidates = library.Mods.ToList();
            if (candidates.Count == 0)
            {
                message = "MOD 库为空，先导入 Lua 加载器。";
                Refresh();
                return;
            }
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = library.Mods.Any(LooksLikeLuaLoader)
                    ? "检测到以下 Lua 加载器候选："
                    : "未自动识别到加载器，请手动选择：",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
            });
            var list = new ListBox
            {
                ItemsSource = candidates,
                DisplayMemberPath = "Name",
                MinHeight = 240,
            };
            list.SelectedItem = candidates.FirstOrDefault(m => m.LuaLoader) ?? candidates[0];
            panel.Children.Add(list);
            panel.Children.Add(new TextBlock
            {
                Text = "选中的加载器会自动启用，并移动到部署顺序的最后；同一时间只保留一个 Lua 加载器。",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
            });
            if (!Dialog("Lua 加载器", "选择部署时使用的 Lua 加载器", panel, "保存")) return;
            var chosen = list.SelectedItem as Mod;
            if (chosen == null) return;
            if (!Update(() =>
            {
                foreach (var mod in library.Mods) mod.LuaLoader = false;
                chosen.LuaLoader = true;
                chosen.Enabled = true;
                library.Mods.Remove(chosen);
                library.Mods.Add(chosen);
            }, chosen, true, true)) return;
            message = "Lua 加载器：" + chosen.Name + "（部署时排在最后）";
            Refresh(chosen, true);
        }

        private async void ChooseFolder(object sender, RoutedEventArgs e)
        {
            var folder = PickFolder("选择存放已解压 MOD 的文件夹");
            if (folder != null) await Import(new[] { folder }, true);
        }

        private async void ChooseSingle(object sender, RoutedEventArgs e)
        {
            var folder = PickFolder("选择单个 MOD 的文件夹");
            if (folder != null) await Import(new[] { folder }, false);
        }

        private void OpenImport(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.Placement = PlacementMode.Bottom;
            button.ContextMenu.IsOpen = true;
        }

        private async void ChooseZip(object sender, RoutedEventArgs e)
        {
            var picker = new OpenFileDialog
            {
                Filter = "MOD 压缩包 (*.zip;*.rar;*.7z)|*.zip;*.rar;*.7z|所有文件 (*.*)|*.*",
                Multiselect = true,
            };
            if (picker.ShowDialog(this) == true) await Import(picker.FileNames, false);
        }

        private async void ChooseForeignLibrary(object sender, RoutedEventArgs e)
        {
            var arsenal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "hd2arsenal");
            var picker = new OpenFileDialog
            {
                InitialDirectory = Directory.Exists(arsenal)
                    ? arsenal
                    : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                FileName = "hd2a_data.json",
                Filter = "MOD 管理器库 (*.json)|*.json|所有文件 (*.*)|*.*",
            };
            if (picker.ShowDialog(this) != true) return;
            await RunAsync(() =>
            {
                var skipped = new List<string>();
                var count = library.ImportForeignLibrary(picker.FileName, skipped);
                library.Save();
                return ImportResult(count, skipped);
            });
        }

        private async void FilesDropped(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) await Import(paths, false);
        }

        private Task Import(string[] paths, bool sync) => RunAsync(() =>
        {
            var skipped = new List<string>();
            var count = 0;
            var updated = 0;
            foreach (var path in paths)
            {
                try
                {
                    LocalFiles.LocalPath(path);
                    if (Directory.Exists(path))
                        count += sync ? library.SyncFolder(path, skipped) : library.Add(path) ? 1 : 0;
                    else if (IsArchive(path))
                    {
                        if (ImportArchiveWithPassword(path, skipped))
                        {
                            count++;
                            if (OfferUpdate(library.Mods.Last())) updated++;
                        }
                    }
                    else skipped.Add(Path.GetFileName(path) + " · 支持 ZIP / RAR / 7Z 和文件夹。");
                }
                catch (Exception error) when (error is IOException || error is FormatException || error is UnauthorizedAccessException
                    || error is ArgumentException || error is NotSupportedException)
                {
                    skipped.Add(Path.GetFileName(path) + " · " + error.Message);
                }
            }
            library.Save();
            return ImportResult(count - updated, skipped) + (updated == 0 ? "" : $" · 已更新 {updated} 个，请预览部署");
        });

        private string ImportResult(int count, List<string> skipped)
        {
            var summary = $"{library.Mods.Count} 个 MOD · 新增 {count}" + (skipped.Count == 0 ? "" : $" · 跳过 {skipped.Count}");
            if (skipped.Count > 0) Dispatcher.Invoke(() => ShowPaths("导入结果", summary, skipped, false));
            return summary;
        }

        private void ToggleMod(object sender, RoutedEventArgs e)
        {
            var box = (CheckBox)sender;
            var mod = (Mod)box.DataContext;
            Update(() => mod.Enabled = box.IsChecked == true, mod, reuseAnalysis: true);
        }

        private void EnableShown(object sender, RoutedEventArgs e) => SetShown(true);
        private void DisableShown(object sender, RoutedEventArgs e) => SetShown(false);
        private void SetShown(bool enabled) => Update(() =>
        {
            foreach (var mod in shown) mod.Enabled = enabled;
        }, reuseAnalysis: true);

        private void RowMenu(object sender, RoutedEventArgs e)
        {
            var row = (Button)sender;
            if (!Rows.SelectedItems.Contains(row.DataContext)) Rows.SelectedItem = row.DataContext;
            Rows.ContextMenu.PlacementTarget = row;
            Rows.ContextMenu.Placement = PlacementMode.Bottom;
            Rows.ContextMenu.IsOpen = true;
        }

        private void MoveUp(object sender, RoutedEventArgs e) => MoveSelected(index => index - 1);
        private void MoveDown(object sender, RoutedEventArgs e) => MoveSelected(index => index + 1);
        private void MoveToTop(object sender, RoutedEventArgs e) => MoveSelected(_ => 0);
        private void MoveToBottom(object sender, RoutedEventArgs e) => MoveSelected(_ => library.Mods.Count - 1);

        private void MoveSelected(Func<int, int> destination)
        {
            if (!(Rows.SelectedItem is Mod mod)) return;
            var index = library.Mods.IndexOf(mod);
            if (index >= 0) CommitMove(mod, destination(index));
        }

        private void CommitMove(Mod mod, int destination)
        {
            try
            {
                if (!library.MoveMod(mod, destination)) return;
                message = $"已调整「{mod.Name}」的顺序。";
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                message = error.Message;
            }
            Refresh(mod, true);
            RefreshDeploymentStatuses();
        }

        private void RenameMod(object sender, RoutedEventArgs e)
        {
            if (!(Rows.SelectedItem is Mod mod)) return;
            var editor = new TextBox { Text = mod.Name, MinHeight = 34 };
            System.Windows.Automation.AutomationProperties.SetName(editor, "MOD 名称");
            editor.Loaded += (s, args) => { editor.Focus(); editor.SelectAll(); };
            var errorLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(1, 8, 1, 0) };
            errorLabel.SetResourceReference(TextBlock.ForegroundProperty, "ConflictInk");
            var content = new StackPanel { Margin = new Thickness(5) };
            content.Children.Add(editor);
            content.Children.Add(errorLabel);
            if (!Dialog("修改 MOD 名称", "输入新的显示名称", content, "保存", width: 460, height: 230,
                confirmAction: () =>
                {
                    try { library.RenameMod(mod, editor.Text); return true; }
                    catch (Exception error) when (error is ArgumentException || error is IOException || error is UnauthorizedAccessException)
                    {
                        errorLabel.Text = error.Message;
                        editor.Focus();
                        return false;
                    }
                })) return;
            message = $"已更新 MOD 名称为「{mod.Name}」。";
            Refresh(mod, true);
        }

        private void RemoveMod(object sender, RoutedEventArgs e)
        {
            if (!(Rows.SelectedItem is Mod mod)) return;
            if (MessageBox.Show(this, $"从列表移除「{mod.Name}」？源文件和游戏文件会保留。",
                "从列表移除", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            try
            {
                ModDeletion.RemoveReference(library, mod);
                message = $"已从列表移除「{mod.Name}」。";
            }
            catch (Exception error) { message = error.Message; }
            Refresh();
            RefreshDeploymentStatuses();
        }

        private async void UninstallMod(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is Mod mod)) return;
            await RunAsync(() =>
            {
                if (string.IsNullOrEmpty(library.Game)) return "请先选择游戏目录。";
                if (Deploy.GameRunning()) return "游戏正在运行。退出游戏后再点「卸载」。";
                var deployment = new Deployment(library.Game, Deploy.GameRunning, fingerprints);
                if (deployment.RecoveryNeeded) return "上次部署未完成，请先从「预览部署」恢复。";
                var empty = Array.Empty<Mod>();
                var review = deployment.ReviewUninstall(mod);
                if (!review.NeedsConfirmation) return $"「{mod.Name}」没有已部署的补丁。";
                deployment.Apply(empty, review);
                if (mod.Enabled)
                {
                    mod.Enabled = false;
                    try { library.Save(); }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                    {
                        return $"「{mod.Name}」已卸载，但停用状态保存失败 · " + error.Message;
                    }
                }
                return $"已卸载「{mod.Name}」，源文件已保留。";
            });
        }

        private async void ArchiveCopy(object sender, RoutedEventArgs e)
        {
            if (!(Rows.SelectedItem is Mod mod)) return;
            if (string.IsNullOrEmpty(mod.ManagedArchive))
            {
                message = "仅可回收由本版本解压并登记的本地副本。";
                Refresh();
                return;
            }
            if (MessageBox.Show(this, $"将「{mod.Name}」移到本地回收目录，并从列表移除？游戏文件会保留。",
                "回收本地副本", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            await RunAsync(() => "已回收本地副本 · " + ModDeletion.ArchiveCopy(library, mod));
        }

        private async void DeleteModFiles(object sender, RoutedEventArgs e)
        {
            if (!(Rows.SelectedItem is Mod mod)) return;
            await RunAsync(() =>
            {
                var source = ModDeletion.ReviewDiskDeletion(library, mod);
                var summary = $"永久删除「{mod.Name}」的整个文件夹及其中所有文件，并从列表移除？{Environment.NewLine}{Environment.NewLine}" +
                    source + Environment.NewLine + Environment.NewLine + "文件不会进入回收站。";
                if (string.IsNullOrEmpty(mod.ManagedArchive))
                    summary += Environment.NewLine + "这是外部源文件夹。请确认其他管理器无需使用这份文件。";
                var confirm = Dispatcher.Invoke(() => MessageBox.Show(this, summary, "删除 MOD 和硬盘文件",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
                if (!confirm) return "已取消。";
                ModDeletion.DeleteFromDisk(library, mod, source);
                return $"已删除「{mod.Name}」和硬盘文件。";
            });
        }
        private static readonly string[] PreviewImageExtensions =
            { ".png", ".jpg", ".jpeg", ".jpe", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".ico" };

        private static bool IsPreviewImage(string path) =>
            PreviewImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        private static string SafeInside(string root, string relative)
        {
            try { return LocalFiles.Inside(root, relative.Replace('/', '\\')); }
            catch (IOException) { return null; }
            catch (ArgumentException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static string FindFirstImage(string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return null;
                return Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly)
                    .Where(IsPreviewImage).OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase).FirstOrDefault();
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static string ResolveOptionImage(Mod mod, Manifest manifest, ManifestOption option, ManifestOption sub)
        {
            var bases = new List<string> { mod.Path };
            void AddBases(IEnumerable<string> includes)
            {
                foreach (var include in includes ?? Enumerable.Empty<string>())
                {
                    var folder = SafeInside(mod.Path, include);
                    if (folder == null) continue;
                    if (Directory.Exists(folder)) bases.Add(folder);
                    var parent = Path.GetDirectoryName(folder);
                    if (parent != null && Directory.Exists(parent)) bases.Add(parent);
                }
            }
            AddBases(option?.Include);
            AddBases(sub?.Include);
            bases = bases.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var candidates = new List<string>();
            void AddCandidate(string value)
            {
                if (!string.IsNullOrWhiteSpace(value) && !candidates.Contains(value, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(value);
            }
            AddCandidate(sub?.Image);
            AddCandidate(option?.Image);
            AddCandidate(manifest?.IconPath);

            foreach (var candidate in candidates)
            {
                foreach (var root in bases)
                {
                    var path = SafeInside(root, candidate);
                    if (path != null && File.Exists(path) && IsPreviewImage(path)) return path;
                }
            }

            // Many older mods ship a conventional icon/preview but do not reference it in
            // manifest.json; use the option folder first, then the mod root, as a fallback.
            var preferred = new[] { "icon.png", "preview.png", "peview.png", "thumbnail.png", "image.png" };
            foreach (var root in bases)
            {
                foreach (var name in preferred)
                {
                    var path = Path.Combine(root, name);
                    if (File.Exists(path)) return path;
                }
                var first = FindFirstImage(root);
                if (first != null) return first;
            }
            return null;
        }

        private static BitmapImage LoadPreviewImage(string path, int width = 720)
        {
            try
            {
                path = LocalFiles.CheckPath(path);
                var info = new FileInfo(path);
                if (info.Length <= 0 || info.Length > 24 * 1024 * 1024) return null;
                var bytes = File.ReadAllBytes(path);
                using (var stream = new MemoryStream(bytes))
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth = width;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            catch (Exception)
            {
                // Unsupported (e.g. WebP without a WIC codec) or malformed images are ignored.
                return null;
            }
        }

        private void EditOptions(object sender, RoutedEventArgs e)
        {
            if (!(Rows.SelectedItem is Mod mod)) return;
            try
            {
                var manifest = LocalFiles.ReadModManifest(mod);
                var choices = Manifest.Merged(manifest, mod.Options);
                if (choices.Count == 0) { message = "此 MOD 没有安装选项。"; Refresh(); return; }

                var optionsPanel = new StackPanel();
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
                var optionsScroll = new ScrollViewer
                {
                    Content = optionsPanel,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                };
                Grid.SetColumn(optionsScroll, 0);
                grid.Children.Add(optionsScroll);

                var previewTitle = new TextBlock
                {
                    Text = "图片预览", FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("Ink"), TextWrapping = TextWrapping.Wrap,
                };
                var previewImage = new Image
                {
                    Stretch = Stretch.Uniform, MaxWidth = 250, MaxHeight = 300,
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 10),
                };
                var previewMissing = new TextBlock
                {
                    Text = "此安装选项没有可用图片", Foreground = (Brush)FindResource("Muted"),
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 18, 0, 18),
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                var previewCaption = new TextBlock
                {
                    Foreground = (Brush)FindResource("Muted"), FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                };
                var previewStack = new StackPanel();
                previewStack.Children.Add(previewTitle);
                previewStack.Children.Add(previewImage);
                previewStack.Children.Add(previewMissing);
                previewStack.Children.Add(previewCaption);
                var preview = new Border
                {
                    Background = (Brush)FindResource("CardSoft"), BorderBrush = (Brush)FindResource("Grid"),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(12), Child = previewStack,
                    VerticalAlignment = VerticalAlignment.Stretch,
                };
                Grid.SetColumn(preview, 2);
                grid.Children.Add(preview);

                var imageCache = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);
                BitmapImage CachedImage(string path)
                {
                    if (path == null) return null;
                    if (imageCache.TryGetValue(path, out var known)) return known;
                    var loaded = LoadPreviewImage(path);
                    imageCache[path] = loaded;
                    return loaded;
                }

                Action firstPreview = null;
                for (int index = 0; index < choices.Count; index++)
                {
                    var choice = choices[index];
                    var option = index < manifest.Options.Count ? manifest.Options[index] : new ManifestOption { Name = choice.Name };
                    var box = new CheckBox
                    {
                        Content = choice.Name, IsChecked = choice.Enabled,
                        Margin = new Thickness(0, 6, 0, 5), VerticalAlignment = VerticalAlignment.Center,
                    };
                    optionsPanel.Children.Add(box);
                    var variants = choice.Subs.Count > 0 ? new ComboBox
                    {
                        ItemsSource = new[] { "无" }.Concat(choice.Subs.Select(s => s.Name)),
                        SelectedIndex = choice.Subs.FindIndex(s => s.Enabled) + 1,
                        Margin = new Thickness(22, 0, 0, 8),
                    } : null;
                    if (variants != null) optionsPanel.Children.Add(variants);

                    void RefreshPreview()
                    {
                        ManifestOption selected = null;
                        if (variants != null && variants.SelectedIndex > 0 &&
                            variants.SelectedIndex - 1 < option.SubOptions.Count)
                            selected = option.SubOptions[variants.SelectedIndex - 1];
                        var path = ResolveOptionImage(mod, manifest, option, selected);
                        var image = CachedImage(path);
                        previewImage.Source = image;
                        previewImage.Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
                        previewMissing.Visibility = image == null ? Visibility.Visible : Visibility.Collapsed;
                        previewTitle.Text = choice.Name + (selected == null ? "" : " · " + selected.Name);
                        previewCaption.Text = path == null ? "" : Path.GetFileName(path);
                        previewCaption.ToolTip = path;
                    }

                    void ReadChoice()
                    {
                        choice.Enabled = box.IsChecked == true;
                        if (variants != null)
                        {
                            variants.IsEnabled = choice.Enabled;
                            for (int i = 0; i < choice.Subs.Count; i++)
                                choice.Subs[i].Enabled = i + 1 == variants.SelectedIndex;
                        }
                        RefreshPreview();
                    }

                    box.Click += (s, args) => ReadChoice();
                    if (variants != null) variants.SelectionChanged += (s, args) => ReadChoice();
                    ReadChoice();
                    if (index == 0) firstPreview = RefreshPreview;
                }
                firstPreview?.Invoke();

                if (Dialog("安装选项", mod.Name, grid, "保存"))
                    Update(() => mod.Options = choices, mod);
            }
            catch (Exception error) { message = error.Message; Refresh(); }
        }

        private async void ReviewDeployment(object sender, RoutedEventArgs e) => await DeployChanges(false);
        private async void ReviewRemoval(object sender, RoutedEventArgs e) => await DeployChanges(true);

        internal static ProcessStartInfo SteamLaunchInfo() =>
            new ProcessStartInfo("steam://rungameid/553850") { UseShellExecute = true };

        private void LaunchGame(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Deploy.GameRunning()) message = "游戏已在运行。";
                else
                {
                    using (Process.Start(SteamLaunchInfo())) { }
                    message = "已请求 Steam 启动游戏。";
                }
            }
            catch (Exception error) when (error is Win32Exception || error is InvalidOperationException)
            {
                message = "无法通过 Steam 启动游戏，请检查 Steam 客户端。";
            }
            Refresh();
        }

        private static string ConflictSummary(IEnumerable<Deploy.Clash> conflicts) =>
            string.Join(" · ", conflicts.GroupBy(c => c.Category).Select(g => $"{g.Key} {g.Count()}"));

        private static IEnumerable<string> ConflictLines(IEnumerable<Deploy.Clash> conflicts) =>
            conflicts.OrderBy(c => c.Same ? 2 : c.Type == Deploy.LuaType ? 0 : 1)
                .GroupBy(c => new { c.Category, Chain = string.Join(" → ", c.Mods) })
                .Select(g => $"{g.Key.Category} ×{g.Count()}  {g.Key.Chain}  ·  示例 ID {g.First().Id:X16}");

        private async void InspectDependencies(object sender, RoutedEventArgs e)
        {
            await RunAsync(() =>
            {
                var lines = ModAnalysis.Report(library.Mods.Where(m => m.Enabled).ToList(), false);
                if (lines.Count == 0) return "已启用的补丁中未发现 Lua 资源。";
                Dispatcher.Invoke(() => ShowPaths("Lua 前置检查", "按已启用的补丁及安装选项检查 MDL3 和 HD2 Data Hub。仅核对组件是否存在，版本要求请对照作者说明。", lines, false));
                return "已检查当前启用的 Lua MOD。";
            });
        }

        private async void InspectConflicts(object sender, RoutedEventArgs e)
        {
            await RunAsync(() =>
            {
                var enabled = library.Mods.Where(m => m.Enabled).OrderBy(m => m.LuaLoader).ToList();
                if (enabled.Count == 0) return "没有启用的 MOD。";
                var wanted = Deploy.Planned(enabled);
                var unreadable = wanted.Count(w => Deploy.Patch.IsMatch(w.Name) && Deploy.Rows(w.Src).Count == 0);
                var clashes = Deploy.Clashes(wanted);
                var summary = clashes.Count == 0 ? "可读取的资源中未发现重叠。" : ConflictSummary(clashes);
                if (unreadable > 0) summary += $" · {unreadable} 个补丁为空或无法解析";
                Dispatcher.Invoke(() => ShowPaths("已启用 MOD 冲突检查", summary +
                    "\n箭头表示部署顺序。重复资源内容一致，覆盖结果以游戏为准。", ConflictLines(clashes), false));
                return summary;
            });
        }

        private Task DeployChanges(bool remove) => RunAsync(() =>
        {
            if (string.IsNullOrEmpty(library.Game)) return "请先选择游戏目录。";
            var deployment = new Deployment(library.Game, Deploy.GameRunning, fingerprints);
            if (deployment.RecoveryNeeded)
            {
                var repair = Dispatcher.Invoke(() => MessageBox.Show(this, "上次部署未完成。修复后请重新预览。",
                    "修复部署", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK);
                if (!repair) return "上次部署待修复。";
                deployment.Recover();
                return "已修复上次部署。";
            }

            var desired = remove ? new List<Mod>() : library.Mods;
            var review = remove ? deployment.Review(desired) : deployment.ReviewWithRepair(desired);
            var warnings = review.Warnings;
            if (!review.NeedsConfirmation)
            {
                if (warnings.Count > 0) Dispatcher.Invoke(() => ShowPaths("部署检查", "没有文件变更，以下项目仍需核对。", warnings, false));
                return "游戏目录没有待部署变更。";
            }
            var counts = string.Join(" · ", review.Changes.GroupBy(c => c.Kind).Select(group => $"{group.Key} {group.Count()}"));
            var title = remove ? "确认卸载已部署" : "确认硬链接部署";
            if (review.Changes.Any(c => c.Repair))
                counts += "\n修复将用至简硬链接替换内容相同的独立文件。若仍在使用其他管理器，请取消。";
            if (review.Conflicts.Count > 0) counts += "\n" + ConflictSummary(review.Conflicts) + " · 箭头表示部署顺序";
            if (warnings.Count > 0) counts += $"\n{warnings.Count} 个 MOD 需检查，详见下方提示。";
            var details = warnings.Concat(ConflictLines(review.Conflicts))
                .Concat(review.Changes.Select(c => $"{c.Kind}  {c.Name}{(c.Mod == null ? "" : "  ·  " + c.Mod)}")).ToList();
            var build = review.Build == null ? "此路径没有可核对的 Steam 构建号。" : "Steam 构建 " + review.Build;
            if (review.Token != null && review.PreviousBuild != review.Build)
            {
                build += $" · 账本由 {review.PreviousBuild ?? "未绑定"} 迁移";
                details.AddRange(review.Files.Keys.Select(name => "迁移归属  " + name));
            }
            if (details.Count == 0)
            {
                details.Add("记录已核对的归属和安装信息。");
                details.AddRange(review.Files.Keys);
            }
            if (!Dispatcher.Invoke(() => ShowPaths(title, string.Join(Environment.NewLine,
                new[] { counts, library.Game, build }.Where(text => !string.IsNullOrEmpty(text))), details, true)))
                return "已取消。";
            var elapsed = Stopwatch.StartNew();
            var count = remove || !appearance.Animation ? deployment.Apply(desired, review) : ApplyWithAnimation(deployment, desired, review);
            elapsed.Stop();
            var duration = $" · 用时 {elapsed.Elapsed.TotalSeconds:0.00} 秒";
            if (count == 0) return "已更新部署归属记录。" + duration;
            return (remove ? $"已卸载 {count} 个补丁文件，列表配置已保留" : $"已部署 {count} 项文件变更") + duration;
        });

        private int ApplyWithAnimation(Deployment deployment, IEnumerable<Mod> desired, DeploymentReview review)
        {
            var report = Dispatcher.Invoke(DeployAnimation.Begin);
            int result;
            try
            {
                result = deployment.Apply(desired, review, report);
            }
            catch (Exception error)
            {
                Dispatcher.Invoke(() => DeployAnimation.Finish(0, error.Message));
                throw;
            }
            Dispatcher.Invoke(() => DeployAnimation.Finish(result));
            return result;
        }

        private bool ShowPaths(string title, string summary, IEnumerable<string> items, bool confirm)
        {
            var list = new ListBox { ItemsSource = items.ToList(), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            return Dialog(title, summary, list, confirm ? "确认" : "知道了");
        }

        private bool Dialog(string title, string summary, UIElement content, string confirm, bool cancelable = true,
            double width = 660, double height = 480, Func<bool> confirmAction = null)
        {
            var dialog = new Window { Owner = this, Title = title, Width = width, Height = height,
                MinWidth = Math.Min(width, 420), MinHeight = Math.Min(height, 340), WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false, FontFamily = FontFamily, FontSize = FontSize, Background = (Brush)FindResource("Card") };
            Theme.Attach(dialog);
            var dock = new DockPanel { Margin = new Thickness(22, 20, 22, 18) };
            var heading = new TextBlock
            {
                Text = summary, TextWrapping = TextWrapping.Wrap, FontSize = 14.5, FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("Ink"), Margin = new Thickness(0, 0, 0, 12),
            };
            var contentHost = new Border
            {
                BorderBrush = (Brush)FindResource("Grid"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9), Padding = new Thickness(4), Background = (Brush)FindResource("Card"),
                Child = content,
            };
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0) };
            var cancel = new Button { Content = "取消", IsCancel = true, MinWidth = 84, Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 8, 0) };
            var ok = new Button { Content = confirm, IsDefault = true, MinWidth = 84, Padding = new Thickness(10, 0, 10, 0) };
            ok.Click += (s, args) => { if (confirmAction == null || confirmAction()) dialog.DialogResult = true; };
            if (cancelable && confirm != "知道了") footer.Children.Add(cancel);
            footer.Children.Add(ok);
            DockPanel.SetDock(heading, Dock.Top);
            DockPanel.SetDock(footer, Dock.Bottom);
            dock.Children.Add(heading);
            dock.Children.Add(footer);
            dock.Children.Add(contentHost);
            dialog.Content = dock;
            return dialog.ShowDialog() == true;
        }
    }
}

