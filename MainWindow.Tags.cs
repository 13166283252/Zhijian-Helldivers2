using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Hd2Mod;

namespace QuickDeploy
{
    public partial class MainWindow
    {
        private void OpenTagFilter(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom, MaxHeight = 460 };
            var manage = new MenuItem { Header = "管理标签…" };
            manage.Click += ManageTags;
            menu.Items.Add(manage);
            menu.Items.Add(new Separator());
            menu.Items.Add(TagFilterItem(null));
            foreach (var tag in FilterTags.OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase))
                menu.Items.Add(TagFilterItem(tag));
            button.ContextMenu = menu;
            menu.IsOpen = true;
        }

        private MenuItem TagFilterItem(string tag)
        {
            var item = new MenuItem
            {
                Header = tag ?? "全部标签",
                IsCheckable = true,
                IsChecked = Library.TagNames.Equals(tagFilter, tag),
            };
            if (Library.TagNames.Equals(tag, "冲突")) item.SetResourceReference(MenuItem.ForegroundProperty, "ConflictInk");
            item.Click += (sender, args) => { tagFilter = tag; Refresh(); };
            return item;
        }

        private void EditTags(object sender, RoutedEventArgs e)
        {
            if (!(Rows.SelectedItem is Mod mod)) return;
            var panel = new DockPanel();
            var add = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            add.Children.Add(new TextBlock { Text = "新标签（可选）", Margin = new Thickness(0, 0, 0, 5) });
            var entry = new TextBox { MinHeight = 28 };
            add.Children.Add(entry);
            DockPanel.SetDock(add, Dock.Bottom);
            panel.Children.Add(add);

            var choices = new StackPanel();
            var auto = new CheckBox { Content = "显示自动分类（Lua 标识始终保留）", IsChecked = !mod.HideCategories };
            choices.Children.Add(auto);
            choices.Children.Add(new TextBlock { Text = "自动识别 · " + string.Join(" · ", mod.Categories),
                Margin = new Thickness(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap });
            var boxes = new List<CheckBox>();
            foreach (var tag in library.Tags.OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase))
            {
                var box = new CheckBox
                {
                    Content = tag, IsChecked = mod.Tags.Contains(tag, Library.TagNames),
                    Margin = new Thickness(0, 3, 0, 5),
                };
                choices.Children.Add(box);
                boxes.Add(box);
            }
            panel.Children.Add(new ScrollViewer { Content = choices, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            if (!Dialog("编辑标签", mod.Name, panel, "保存")) return;
            var selected = boxes.Where(box => box.IsChecked == true).Select(box => (string)box.Content).ToList();
            if (!string.IsNullOrWhiteSpace(entry.Text)) selected.Add(entry.Text);
            Update(() => { mod.HideCategories = auto.IsChecked != true; library.SetTags(mod, selected); }, mod);
        }

        private void ManageTags(object sender, RoutedEventArgs e)
        {
            var panel = new DockPanel();
            var input = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var name = new TextBox { MinHeight = 28, Margin = new Thickness(0, 4, 0, 8) };
            System.Windows.Automation.AutomationProperties.SetName(name, "标签名称");
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            var status = new TextBlock { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
            var list = new ListBox();
            input.Children.Add(new TextBlock { Text = "标签名称" });
            input.Children.Add(name);
            input.Children.Add(buttons);
            input.Children.Add(status);
            DockPanel.SetDock(input, Dock.Bottom);
            panel.Children.Add(input);
            panel.Children.Add(list);

            void Reload(string selected)
            {
                list.ItemsSource = library.Tags.OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase).ToList();
                list.SelectedItem = selected;
            }

            void ActionButton(string label, Func<string, string> action)
            {
                var button = new Button
                {
                    Content = label, MinWidth = 70, Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0, 0, 8, 0),
                };
                button.Click += (s, args) =>
                {
                    try
                    {
                        string selected = null;
                        library.CommitList(() => selected = action(list.SelectedItem as string));
                        status.Text = "";
                        Reload(selected);
                    }
                    catch (Exception error) { status.Text = error.Message; }
                };
                buttons.Children.Add(button);
            }

            list.SelectionChanged += (s, args) => { name.Text = list.SelectedItem as string ?? ""; };
            ActionButton("新建", _ => library.AddTag(name.Text));
            ActionButton("重命名", tag =>
            {
                var renamed = library.RenameTag(tag, name.Text);
                if (Library.TagNames.Equals(tagFilter, tag)) tagFilter = renamed;
                return renamed;
            });
            ActionButton("删除", tag =>
            {
                if (tag == null) throw new ArgumentException("请选择要删除的标签。");
                if (MessageBox.Show(this, $"从标签列表和所有 MOD 中删除“{tag}”？", "删除标签",
                    MessageBoxButton.OKCancel) != MessageBoxResult.OK) return tag;
                library.RemoveTag(tag);
                return null;
            });
            Reload(tagFilter);
            Dialog("管理标签", "", panel, "完成", cancelable: false);
            Refresh();
        }
    }
}
