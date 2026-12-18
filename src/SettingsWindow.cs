using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace CommandPalette
{
    internal sealed class SettingsWindow : Window
    {
        private readonly DesktopHost host;
        private readonly StackPanel body;
        private readonly ScrollViewer scroll;
        internal const int TaskPlanSection = 4;
        private const int MouseFinderSection = 5;
        private readonly Button[] sections = new Button[6];
        private readonly Grid pages;
        internal bool IsTaskPlanActive { get { return page == TaskPlanSection && IsActive; } }
        private int page;
        private TextBlock status, indexStatus, shortcutStatus, pinningStatus;
        private StackPanel shortcutKeys;

        internal SettingsWindow(DesktopHost host)
        {
            this.host = host;
            Title = "命令面板 · 设置";
            Width = 950;
            Height = 675;
            MinWidth = 720;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Visuals.Background;
            Foreground = Visuals.Foreground;
            FontFamily = Visuals.Font;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            SourceInitialized += (s, e) =>
            {
                int enabled = 1;
                Native.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref enabled, sizeof(int));
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(208) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Content = grid;

            var sidebar = new DockPanel { Margin = new Thickness(15, 26, 14, 20), LastChildFill = true };
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 27) };
            var brandIcon = Visuals.Box(Visuals.Glyph("\uE945", 18, Visuals.Accent), Visuals.AccentBackground, 9);
            brandIcon.Width = 36;
            brandIcon.Height = 36;
            brand.Children.Add(brandIcon);
            var brandName = Visuals.Text("命令面板", 18, null, true);
            brandName.Margin = new Thickness(10, 0, 0, 0);
            brand.Children.Add(brandName);
            DockPanel.SetDock(brand, Dock.Top);
            sidebar.Children.Add(brand);

            var launch = Visuals.Button("打开命令面板", host.ShowPalette);
            DockPanel.SetDock(launch, Dock.Bottom);
            sidebar.Children.Add(launch);
            var nav = new StackPanel();
            string[] labels = { "常规", "本地搜索", "翻译", "窗口置顶", TaskPlanView.FeatureName, "查找鼠标" };
            string[] icons = { "\uE713", "\uE721", "\uE8C1", "\uE718", "\uE9D9", "\uE962" };
            for (int i = 0; i < labels.Length; i++)
            {
                int selected = i;
                var navContent = new StackPanel { Orientation = Orientation.Horizontal };
                var glyph = Visuals.Glyph(icons[i], 16, Visuals.Accent);
                glyph.Width = 22;
                glyph.Margin = new Thickness(0, 0, 7, 0);
                navContent.Children.Add(glyph);
                navContent.Children.Add(Visuals.Text(labels[i], 14));
                var item = Visuals.Button(labels[i], () => ShowSection(selected));
                item.Content = navContent;
                item.HorizontalContentAlignment = HorizontalAlignment.Left;
                item.Margin = new Thickness(0, 0, 0, 5);
                item.MinHeight = 43;
                AutomationProperties.SetName(item, labels[i]);
                sections[i] = item;
                nav.Children.Add(item);
            }
            sidebar.Children.Add(nav);
            grid.Children.Add(new Border
            {
                Background = Visuals.ColorBrush("#201E27"), BorderBrush = Visuals.Line,
                BorderThickness = new Thickness(0, 0, 1, 0), Child = sidebar
            });

            body = new StackPanel { MaxWidth = 850, Margin = new Thickness(32, 25, 32, 25) };
            scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
            pages = new Grid();
            Grid.SetColumn(pages, 1);
            grid.Children.Add(pages);
            pages.Children.Add(scroll);
            host.Catalog.Updated += UpdateIndex;
            host.ShortcutChanged += UpdateShortcut;
            host.PinningChanged += UpdatePinning;
            Closed += (s, e) =>
            {
                host.Catalog.Updated -= UpdateIndex;
                host.ShortcutChanged -= UpdateShortcut;
                host.PinningChanged -= UpdatePinning;
            };
            ShowSection(0);
        }

        internal void ShowSection(int index)
        {
            if (index == TaskPlanSection && pages.Children.Count > 1) return;
            page = index;
            for (int i = 0; i < sections.Length; i++)
            {
                sections[i].Background = i == index ? Visuals.AccentBackground : Brushes.Transparent;
                sections[i].BorderBrush = i == index ? Visuals.ColorBrush("#655480") : Brushes.Transparent;
            }
            if (pages.Children.Count > 1) pages.Children.RemoveAt(1);
            if (page == TaskPlanSection)
            {
                scroll.Visibility = Visibility.Collapsed;
                pages.Children.Add(new TaskPlanView(host.TaskScheduler));
                return;
            }
            scroll.Visibility = Visibility.Visible;
            body.Children.Clear();
            indexStatus = null;
            shortcutStatus = null;
            pinningStatus = null;
            shortcutKeys = null;
            switch (page)
            {
                case 0: General(); break;
                case 1: Search(); break;
                case 2: Translation(); break;
                case 3: Pinning(); break;
                case MouseFinderSection: MouseFinderSettings(); break;
            }
            status = Visuals.Text("", 12, Visuals.Accent);
            status.Margin = new Thickness(1, 12, 0, 0);
            status.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(status);
            scroll.ScrollToTop();
        }

        private void Header(string title, string detail)
        {
            var titleBlock = Visuals.Text(title, 30, null, true);
            titleBlock.Margin = new Thickness(0, 0, 0, 6);
            body.Children.Add(titleBlock);
            var description = Visuals.Text(detail, 14, Visuals.Secondary);
            description.TextWrapping = TextWrapping.Wrap;
            description.Margin = new Thickness(1, 0, 0, 21);
            body.Children.Add(description);
        }

        private void General()
        {
            Header("常规", "设置如何唤出命令面板，以及何时在后台运行。");
            var demo = new DockPanel { LastChildFill = true, Margin = new Thickness(17, 16, 17, 16) };
            var demoButton = Visuals.Button("试用面板", host.ShowPalette, true);
            demoButton.VerticalAlignment = VerticalAlignment.Center;
            demoButton.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(demoButton, Dock.Right);
            demo.Children.Add(demoButton);
            var preview = new StackPanel();
            preview.Children.Add(Visuals.Text("唤出命令面板", 17, null, true));
            shortcutKeys = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            preview.Children.Add(shortcutKeys);
            demo.Children.Add(preview);
            var hero = Visuals.Box(demo, Visuals.Gradient("#332940", "#272537"), 10, Visuals.ColorBrush("#554765"));
            hero.Margin = new Thickness(0, 0, 0, 14);
            body.Children.Add(hero);

            var editShortcut = Visuals.Button("更改快捷键", () =>
            {
                var editor = new ShortcutEditor(host) { Owner = this };
                editor.ShowDialog();
            });
            shortcutStatus = Card("全局快捷键", host.HotkeyStatus, "\uE765", editShortcut);

            UpdateShortcut();

            var startup = new CheckBox
            {
                Content = "开机启动", Foreground = Visuals.Foreground, VerticalAlignment = VerticalAlignment.Center,
                IsChecked = DesktopHost.IsStartupEnabled(), Margin = new Thickness(8, 0, 2, 0)
            };
            Card("登录 Windows 时运行", "登录后启动，并在通知区域后台运行。", "\uE7E8", startup);
            bool reverting = false;
            startup.Click += (s, e) =>
            {
                if (reverting) return;
                try
                {
                    DesktopHost.SetStartup(startup.IsChecked == true);
                    Message(startup.IsChecked == true ? "已启用开机启动。" : "已关闭开机启动。");
                }
                catch (Exception ex)
                {
                    reverting = true;
                    startup.IsChecked = startup.IsChecked != true;
                    reverting = false;
                    Message("无法更改开机启动 · " + ex.Message, true);
                }
            };
            Card("通知区域", "双击托盘图标进入设置，右键可打开面板或退出。", "\uE770", null);
        }

        private void UpdateShortcut()
        {
            if (shortcutStatus == null) return;
            shortcutStatus.Text = host.HotkeyStatus;
            shortcutKeys.Children.Clear();
            var shortcut = host.ActiveShortcut ?? host.PreferredShortcut;
            foreach (var key in shortcut.Label.Split(new[] { " + " }, StringSplitOptions.None))
                shortcutKeys.Children.Add(Visuals.Keycap(key));
        }

        private void Search()
        {
            Header("本地搜索", "输入应用名称即可搜索。使用 ? 搜索下方目录中的文件和文件夹。");
            var update = Visuals.Button("立即刷新", host.Reindex);
            indexStatus = Card("索引状态", host.Catalog.Status, "\uE895", update);
            var add = Visuals.Button("添加目录", () =>
            {
                using (var dialog = new Forms.FolderBrowserDialog
                {
                    Description = "选择一个要搜索的目录", ShowNewFolderButton = false
                })
                {
                    if (dialog.ShowDialog(new DialogOwner(new WindowInteropHelper(this).Handle)) != Forms.DialogResult.OK) return;
                    string folder = Path.GetFullPath(dialog.SelectedPath);
                    if (host.Config.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                    {
                        Message("此目录已在搜索范围中。");
                        return;
                    }
                    ChangeRoots(host.Config.Folders.Concat(new[] { folder }).ToArray());
                }
            }, true);
            Card("搜索目录", "添加本机磁盘上的任意目录，索引会包含其子目录。", "\uE8B7", add);
            foreach (string folder in host.Config.Folders)
            {
                var remove = Visuals.Button("移除", () => ChangeRoots(host.Config.Folders.Where(path => path != folder).ToArray()));
                Card(Path.GetFileName(folder.TrimEnd('\\', '/')).Length == 0 ? folder :
                    Path.GetFileName(folder.TrimEnd('\\', '/')), folder, "\uE8B7", remove);
            }
            if (host.Config.Folders.Length == 0)
                Card("暂无搜索目录", "添加目录即可启用文件和文件夹搜索。", "\uE8B7", null);
        }

        private void ChangeRoots(string[] updated)
        {
            string[] old = host.Config.Folders;
            host.Config.Folders = updated;
            if (Save())
            {
                ShowSection(1);
                host.Reindex();
                Message("搜索目录已更新。");
            }
            else host.Config.Folders = old;
        }

        private void UpdateIndex()
        {
            if (indexStatus != null) indexStatus.Text = host.Catalog.Status;
        }

        private void Translation()
        {
            Header("翻译", "在命令面板输入 tr 加上原文，按 Enter 获取译文，再按 Enter 复制。");
            var source = Combo(TranslationLanguage.All.Select(language => language.Name), TranslationLanguage.Find(host.Config.SourceLanguage).Name, "原文语言");
            Card("原文语言", "自动模式根据输入推断中文或英语。", "\uE8C1", source);
            var target = Combo(TranslationLanguage.All.Select(language => language.Name), TranslationLanguage.Find(host.Config.TargetLanguage).Name, "目标语言");
            Card("目标语言", "自动模式把中文译成英文，其余原文译成简体中文。", "\uE72A", target);
            bool reverting = false;
            Action change = () =>
            {
                if (reverting) return;
                string oldSource = host.Config.SourceLanguage;
                string oldTarget = host.Config.TargetLanguage;
                string src = TranslationLanguage.All[Math.Max(0, source.SelectedIndex)].Code;
                string dst = TranslationLanguage.All[Math.Max(0, target.SelectedIndex)].Code;
                bool same = src != "auto" && src == dst;
                host.Config.SourceLanguage = src;
                host.Config.TargetLanguage = dst;
                if (!same && Save()) return;
                if (same) Message("请选择不同的原文和目标语言。", true);
                host.Config.SourceLanguage = oldSource;
                host.Config.TargetLanguage = oldTarget;
                reverting = true;
                source.SelectedItem = TranslationLanguage.Find(oldSource).Name;
                target.SelectedItem = TranslationLanguage.Find(oldTarget).Name;
                reverting = false;
            };
            source.SelectionChanged += (s, e) => change();
            target.SelectionChanged += (s, e) => change();
            Card("MyMemory 在线翻译", "按 Enter 后会将原文发送给 MyMemory。单次最多 500 个 UTF-8 字节。", "\uE774", null);
        }

        private void Pinning()
        {
            Header("窗口置顶", "按下快捷键可置顶当前窗口，再按一次即可取消。置顶边框会跟随 Windows 强调色。");
            var enabled = new CheckBox
            {
                Content = "启用窗口置顶", Foreground = Visuals.Foreground,
                IsChecked = host.Config.PinWindowsEnabled, VerticalAlignment = VerticalAlignment.Center
            };
            Card("始终置顶", "在后台处理置顶快捷键。", "\uE718", enabled);
            var editShortcut = Visuals.Button("更改置顶快捷键", () =>
            {
                var editor = new ShortcutEditor(host, true) { Owner = this };
                editor.ShowDialog();
            });
            pinningStatus = Card("置顶快捷键", host.PinningStatus, "\uE765", editShortcut);
            enabled.Click += (s, e) =>
            {
                string error;
                if (!host.SetPinningEnabled(enabled.IsChecked == true, out error))
                    enabled.IsChecked = host.Config.PinWindowsEnabled;
                Message(error ?? "设置已保存。", error != null);
            };
        }

        private void MouseFinderSettings()
        {
            Header("查找鼠标", "快速按两次同一个 Ctrl 键，第二次按下时聚光圆就会收拢到鼠标指针。按任意键退出。");
            var enabled = new CheckBox
            {
                Content = "启用查找鼠标", Foreground = Visuals.Foreground,
                IsChecked = host.MouseFinderEnabled, VerticalAlignment = VerticalAlignment.Center
            };
            Card("双击 Ctrl", "左 Ctrl 和右 Ctrl 都可以单独使用。", "\uE765", enabled);
            var preview = Visuals.Button("试用聚光", host.PreviewMouseFinder, true);
            preview.IsEnabled = host.MouseFinderEnabled;
            Card("鼠标聚光", "遮暗所有屏幕，亮圆实时跟随鼠标。进入和退出各约 0.5 秒，先快后慢。", "\uE962", preview);
            enabled.Click += (sender, args) =>
            {
                string error;
                host.SetMouseFinderEnabled(enabled.IsChecked == true, out error);
                enabled.IsChecked = preview.IsEnabled = host.MouseFinderEnabled;
                Message(error ?? "设置已保存。", error != null);
            };
        }

        private void UpdatePinning()
        {
            if (pinningStatus != null) pinningStatus.Text = host.PinningStatus;
        }

        private TextBlock Card(string title, string detail, string icon, UIElement control)
        {
            var layout = new DockPanel { LastChildFill = true, Margin = new Thickness(14, 12, 14, 12) };
            if (control != null)
            {
                if (control is FrameworkElement)
                {
                    var element = (FrameworkElement)control;
                    element.VerticalAlignment = VerticalAlignment.Center;
                    element.Margin = new Thickness(12, 0, 0, 0);
                }
                DockPanel.SetDock(control, Dock.Right);
                layout.Children.Add(control);
            }
            var glyph = Visuals.Glyph(icon, 17, Visuals.Accent);
            glyph.Width = 29;
            glyph.Margin = new Thickness(0, 0, 9, 0);
            DockPanel.SetDock(glyph, Dock.Left);
            layout.Children.Add(glyph);
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleText = Visuals.Text(title, 14, null, true);
            titleText.TextWrapping = TextWrapping.Wrap;
            content.Children.Add(titleText);
            var detailText = Visuals.Text(detail, 12, Visuals.Secondary);
            detailText.Margin = new Thickness(0, 3, 0, 0);
            detailText.TextWrapping = TextWrapping.Wrap;
            content.Children.Add(detailText);
            layout.Children.Add(content);
            var box = Visuals.Box(layout, Visuals.Surface, 8, Visuals.Line);
            box.Margin = new Thickness(0, 0, 0, 8);
            box.MinHeight = 62;
            body.Children.Add(box);
            return detailText;
        }

        private static ComboBox Combo(IEnumerable<string> entries, string selected, string label)
        {
            var combo = new ComboBox
            {
                ItemsSource = entries.ToArray(), SelectedItem = selected, MinWidth = 167, MinHeight = 34,
                Padding = new Thickness(9, 5, 9, 5), Foreground = Visuals.Foreground, FontSize = 13,
                Template = (ControlTemplate)XamlReader.Parse(ComboTemplate)
            };
            AutomationProperties.SetName(combo, label);
            var style = new Style(typeof(ComboBoxItem));
            style.Setters.Add(new Setter(Control.ForegroundProperty, Visuals.Foreground));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Visuals.Surface));
            combo.ItemContainerStyle = style;
            return combo;
        }

        private const string ComboTemplate = @"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ComboBox'>
  <Grid>
    <ToggleButton Focusable='False' ClickMode='Press'
        IsChecked='{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}'>
      <ToggleButton.Template>
        <ControlTemplate TargetType='ToggleButton'>
          <Border Background='#302D39' BorderBrush='#56505F' BorderThickness='1' CornerRadius='6'>
            <Path Data='M 0 0 L 4 4 L 8 0' Stroke='#CEBCFF' StrokeThickness='1.4'
                HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,11,0'/>
          </Border>
        </ControlTemplate>
      </ToggleButton.Template>
    </ToggleButton>
    <ContentPresenter Margin='10,5,26,5' IsHitTestVisible='False' VerticalAlignment='Center'
        Content='{TemplateBinding SelectionBoxItem}'/>
    <Popup Name='PART_Popup' AllowsTransparency='True' Placement='Bottom' Focusable='False'
        IsOpen='{TemplateBinding IsDropDownOpen}' PopupAnimation='Fade'>
      <Border MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}'
          MaxHeight='300' Background='#23212A' BorderBrush='#56505F' BorderThickness='1' CornerRadius='6' Padding='2'>
        <ScrollViewer VerticalScrollBarVisibility='Auto'><ItemsPresenter/></ScrollViewer>
      </Border>
    </Popup>
  </Grid>
</ControlTemplate>";

        private bool Save()
        {
            try { host.Config.Save(); Message("设置已保存。"); return true; }
            catch (Exception ex) { Message("无法保存设置 · " + ex.Message, true); return false; }
        }

        private void Message(string value, bool error = false)
        {
            status.Text = value;
            status.Foreground = error ? Visuals.Error : Visuals.Accent;
        }

        private sealed class DialogOwner : Forms.IWin32Window
        {
            public IntPtr Handle { get; private set; }
            internal DialogOwner(IntPtr handle) { Handle = handle; }
        }
    }

    internal sealed class ShortcutEditor : Window
    {
        private readonly DesktopHost host;
        private readonly TextBox recorder;
        private readonly TextBlock notice;
        private Shortcut candidate;
        private readonly bool forPinning;

        internal ShortcutEditor(DesktopHost host, bool forPinning = false)
        {
            this.host = host;
            this.forPinning = forPinning;
            Title = forPinning ? "更改置顶快捷键" : "更改快捷键";
            Width = 480;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Background = Visuals.Background;
            Foreground = Visuals.Foreground;
            FontFamily = Visuals.Font;

            var layout = new StackPanel { Margin = new Thickness(22) };
            Content = layout;
            layout.Children.Add(Visuals.Text("录入全局快捷键", 21, null, true));
            var guide = Visuals.Text("按住 Ctrl、Alt、Win 或 Shift，再按一个字母、数字、空格或功能键。", 13, Visuals.Secondary);
            guide.TextWrapping = TextWrapping.Wrap;
            guide.Margin = new Thickness(0, 9, 0, 14);
            layout.Children.Add(guide);

            recorder = new TextBox
            {
                IsReadOnly = true, FontSize = 20, Foreground = Visuals.Foreground,
                BorderBrush = Visuals.Accent, BorderThickness = new Thickness(1),
                Background = Visuals.Input, Padding = new Thickness(12, 8, 12, 8),
                HorizontalContentAlignment = HorizontalAlignment.Center, IsReadOnlyCaretVisible = false,
                ContextMenu = new ContextMenu { Visibility = Visibility.Collapsed }
            };
            AutomationProperties.SetName(recorder, "按下要录入的快捷键");
            InputMethod.SetIsInputMethodEnabled(recorder, false);
            recorder.PreviewKeyDown += OnRecord;
            layout.Children.Add(recorder);

            notice = Visuals.Text("", 12, Visuals.Secondary);
            notice.Margin = new Thickness(0, 10, 0, 12);
            notice.MinHeight = 32;
            notice.TextWrapping = TextWrapping.Wrap;
            layout.Children.Add(notice);

            var buttons = new DockPanel { LastChildFill = false };
            var reset = Visuals.Button("恢复默认", () =>
            {
                SetCandidate(forPinning ? WindowPinning.DefaultHotkey : Shortcut.Default);
                recorder.Focus();
            });
            DockPanel.SetDock(reset, Dock.Left);
            buttons.Children.Add(reset);
            var save = Visuals.Button("保存快捷键", SaveShortcut, true);
            save.IsDefault = true;
            DockPanel.SetDock(save, Dock.Right);
            buttons.Children.Add(save);
            var cancel = Visuals.Button("取消", Close);
            cancel.IsCancel = true;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(cancel, Dock.Right);
            buttons.Children.Add(cancel);
            layout.Children.Add(buttons);

            SetCandidate(forPinning ? host.PreferredPinShortcut : host.PreferredShortcut);
            Loaded += (s, e) =>
            {
                recorder.Focus();
                Keyboard.Focus(recorder);
                host.RecordActiveShortcut = shortcut =>
                {
                    if (!IsActive || !recorder.IsKeyboardFocusWithin || shortcut == null) return false;
                    SetCandidate(shortcut);
                    return true;
                };
            };
            Closed += (s, e) => host.RecordActiveShortcut = null;
        }

        private void OnRecord(object sender, KeyEventArgs args)
        {
            Key key = args.Key == Key.System ? args.SystemKey : args.Key;
            var modifiers = Keyboard.Modifiers;
            if (modifiers == ModifierKeys.None && (key == Key.Tab || key == Key.Escape || key == Key.Enter)) return;
            args.Handled = true;
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt ||
                key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin) return;

            uint chord = 0;
            if ((modifiers & ModifierKeys.Alt) != 0) chord |= Shortcut.Alt;
            if ((modifiers & ModifierKeys.Control) != 0) chord |= Shortcut.Control;
            if ((modifiers & ModifierKeys.Shift) != 0) chord |= Shortcut.Shift;
            if ((modifiers & ModifierKeys.Windows) != 0) chord |= Shortcut.Windows;
            var recorded = Shortcut.Create(chord, (uint)KeyInterop.VirtualKeyFromKey(key));
            if (recorded != null) SetCandidate(recorded);
            else Message("无法录入该组合，请换一组按键。", true);
        }

        private void SetCandidate(Shortcut shortcut)
        {
            candidate = shortcut;
            recorder.Text = candidate.Label;
            Message(forPinning ? host.PinningStatus : host.HotkeyStatus, false);
        }

        private void SaveShortcut()
        {
            string error;
            bool saved = forPinning ? host.ChangePinShortcut(candidate, out error) : host.ChangeShortcut(candidate, out error);
            if (saved) DialogResult = true;
            else Message(error, true);
        }

        private void Message(string text, bool error)
        {
            notice.Text = text;
            notice.Foreground = error ? Visuals.Error : Visuals.Secondary;
        }
    }
}



