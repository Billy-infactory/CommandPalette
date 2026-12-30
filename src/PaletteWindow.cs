using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace CommandPalette
{
    internal static class Visuals
    {
        internal static readonly Brush Background = ColorBrush("#17161C");
        internal static readonly Brush Surface = ColorBrush("#23212A");
        internal static readonly Brush Input = ColorBrush("#1B1A21");
        internal static readonly Brush Raised = ColorBrush("#302D39");
        internal static readonly Brush Line = ColorBrush("#3A3743");
        internal static readonly Brush Foreground = ColorBrush("#F5F1FA");
        internal static readonly Brush Secondary = ColorBrush("#B7B1C3");
        internal static readonly Brush Muted = ColorBrush("#9C96AA");
        internal static readonly Brush Accent = ColorBrush("#CEBCFF");
        internal static readonly Brush AccentBackground = ColorBrush("#403455");
        internal static readonly Brush Error = ColorBrush("#FFADBD");
        internal static readonly FontFamily Font = new FontFamily("Segoe UI, Microsoft YaHei UI");

        internal static Brush ColorBrush(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        internal static Brush Gradient(string first, string last)
        {
            var brush = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString(first),
                (Color)ColorConverter.ConvertFromString(last), 10);
            brush.Freeze();
            return brush;
        }

        internal static TextBlock Text(string text, double size = 13, Brush foreground = null, bool strong = false)
        {
            return new TextBlock
            {
                Text = text, FontFamily = Font, FontSize = size, Foreground = foreground ?? Foreground,
                FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center
            };
        }

        internal static TextBlock Glyph(string value, double size = 16, Brush foreground = null)
        {
            var text = Text(value, size, foreground);
            text.FontFamily = new FontFamily("Segoe MDL2 Assets");
            text.HorizontalAlignment = HorizontalAlignment.Center;
            return text;
        }

        internal static Border Box(UIElement child, Brush fill, double radius = 8, Brush outline = null)
        {
            return new Border
            {
                Child = child, CornerRadius = new CornerRadius(radius), Background = fill,
                BorderBrush = outline, BorderThickness = new Thickness(outline == null ? 0 : 1)
            };
        }

        internal static Border Keycap(string key)
        {
            var box = Box(Text(key, 11, Secondary, true), Raised, 5, Line);
            box.Padding = new Thickness(7, 3, 7, 3);
            box.Margin = new Thickness(0, 0, 5, 0);
            return box;
        }

        internal static Button Button(string label, Action onClick, bool prominent = false)
        {
            var button = new Button
            {
                Content = label, Padding = new Thickness(12, 7, 12, 7), MinHeight = 33, FontSize = 13,
                Background = prominent ? Accent : Raised, Foreground = prominent ? Background : Foreground,
                FontWeight = prominent ? FontWeights.SemiBold : FontWeights.Normal, BorderBrush = Line,
                Cursor = Cursors.Hand
            };
            button.Template = ActionTemplate();
            if (onClick != null) button.Click += (s, e) => onClick();
            return button;
        }

        private static ControlTemplate ActionTemplate()
        {
            var template = new ControlTemplate(typeof(Button));
            var frame = new FrameworkElementFactory(typeof(Border), "Frame");
            frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            frame.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            frame.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            frame.AppendChild(content);
            template.VisualTree = frame;
            template.Triggers.Add(new Trigger
            {
                Property = UIElement.IsMouseOverProperty, Value = true,
                Setters = { new Setter(UIElement.OpacityProperty, .84, "Frame") }
            });
            template.Triggers.Add(new Trigger
            {
                Property = UIElement.IsKeyboardFocusedProperty, Value = true,
                Setters = { new Setter(Border.BorderBrushProperty, Accent, "Frame") }
            });
            template.Triggers.Add(new Trigger
            {
                Property = UIElement.IsEnabledProperty, Value = false,
                Setters = { new Setter(UIElement.OpacityProperty, .45, "Frame") }
            });
            return template;
        }

        internal static Style ListRows()
        {
            var frame = new FrameworkElementFactory(typeof(Border), "Frame");
            frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            frame.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            frame.AppendChild(content);
            var style = new Style(typeof(ListBoxItem));
            var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = frame };
            template.Triggers.Add(new Trigger
            {
                Property = UIElement.IsMouseOverProperty, Value = true,
                Setters = { new Setter(Border.BackgroundProperty, Raised, "Frame") }
            });
            template.Triggers.Add(new Trigger
            {
                Property = ListBoxItem.IsSelectedProperty, Value = true,
                Setters = {
                    new Setter(Border.BackgroundProperty, AccentBackground, "Frame"),
                    new Setter(Border.BorderBrushProperty, ColorBrush("#655480"), "Frame")
                }
            });
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 4)));
            return style;
        }
    }

    internal sealed class PaletteWindow : Window
    {
        private sealed class Row
        {
            internal string Icon, Title, Detail, Verb, Identity;
            internal Action Run;
            internal bool Long;
            internal Row(string icon, string title, string detail, string verb, Action run = null, bool longText = false)
            {
                Icon = icon; Title = title; Detail = detail; Verb = verb; Run = run; Long = longText;
            }
        }

        private readonly DesktopHost host;
        private readonly TextBox input;
        private readonly TextBlock placeholder, caption, feedback, accept;
        private readonly ListBox results;
        private CancellationTokenSource pendingSearch, pendingTranslation;
        private bool clearing, replacingRows, choseResult, showingTranslation;
        private static readonly string[] Modes = { ".", "?", "=", ">", "tr" };

        internal PaletteWindow(DesktopHost host)
        {
            this.host = host;
            Title = "命令面板";
            Width = 720;
            Height = 477;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            FontFamily = Visuals.Font;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(81) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
            Content = Visuals.Box(grid, Visuals.Gradient("#231F2A", "#201C22"), 16, Visuals.ColorBrush("#514754"));

            var search = new Grid { Margin = new Thickness(20, 16, 19, 16) };
            search.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            search.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            search.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var searchIcon = Visuals.Glyph("\uE721", 22, Visuals.Accent);
            searchIcon.Margin = new Thickness(0, 0, 8, 0);
            search.Children.Add(searchIcon);
            placeholder = Visuals.Text("搜索、计算、翻译或运行命令…", 23, Visuals.Muted);
            placeholder.Margin = new Thickness(2, 0, 0, 1);
            placeholder.IsHitTestVisible = false;
            Grid.SetColumn(placeholder, 1);
            search.Children.Add(placeholder);
            input = new TextBox
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                Foreground = Visuals.Foreground, CaretBrush = Visuals.Accent, SelectionBrush = Visuals.AccentBackground,
                FontSize = 23, VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 8000,
                IsUndoEnabled = true, VerticalAlignment = VerticalAlignment.Stretch
            };
            AutomationProperties.SetName(input, "搜索或输入命令");
            Grid.SetColumn(input, 1);
            search.Children.Add(input);
            var settings = Visuals.Button("\uE713", host.ShowSettings);
            settings.FontFamily = new FontFamily("Segoe MDL2 Assets");
            settings.FontSize = 17;
            settings.Background = Brushes.Transparent;
            settings.BorderBrush = Brushes.Transparent;
            settings.ToolTip = "打开设置";
            AutomationProperties.SetName(settings, "打开设置");
            settings.Margin = new Thickness(8, 5, 0, 5);
            Grid.SetColumn(settings, 2);
            search.Children.Add(settings);
            grid.Children.Add(new Border
            {
                Child = search, BorderBrush = Visuals.Line, BorderThickness = new Thickness(0, 0, 0, 1)
            });

            caption = Visuals.Text("快捷命令", 12, Visuals.Accent, true);
            caption.Margin = new Thickness(24, 1, 0, 0);
            Grid.SetRow(caption, 1);
            grid.Children.Add(caption);

            results = new ListBox
            {
                Margin = new Thickness(15, 0, 15, 6), BorderThickness = new Thickness(0), Foreground = Visuals.Foreground,
                Padding = new Thickness(0), Background = Brushes.Transparent, ItemContainerStyle = Visuals.ListRows()
            };
            AutomationProperties.SetName(results, "命令和搜索结果");
            ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(results, ScrollBarVisibility.Auto);
            ScrollViewer.SetCanContentScroll(results, false);
            results.MouseDoubleClick += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Left &&
                    ItemsControl.ContainerFromElement(results, e.OriginalSource as DependencyObject) != null)
                    RunSelected();
            };
            results.SelectionChanged += (s, e) =>
            {
                if (!replacingRows && results.SelectedItem != null) choseResult = true;
                UpdateAccept();
            };
            Grid.SetRow(results, 2);
            grid.Children.Add(results);

            var footer = new DockPanel { Margin = new Thickness(16, 0, 10, 0), LastChildFill = true };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var arrows = Visuals.Keycap("↑ ↓");
            actions.Children.Add(arrows);
            var navigate = Visuals.Text("选择", 11, Visuals.Secondary);
            navigate.Margin = new Thickness(0, 0, 12, 0);
            actions.Children.Add(navigate);
            actions.Children.Add(Visuals.Keycap("Enter"));
            accept = Visuals.Text("打开", 11, Visuals.Secondary);
            accept.Margin = new Thickness(0, 0, 12, 0);
            actions.Children.Add(accept);
            actions.Children.Add(Visuals.Keycap("Esc"));
            actions.Children.Add(Visuals.Text("关闭", 11, Visuals.Secondary));
            DockPanel.SetDock(actions, Dock.Right);
            footer.Children.Add(actions);
            feedback = Visuals.Text("", 12, Visuals.Muted);
            feedback.TextTrimming = TextTrimming.CharacterEllipsis;
            feedback.Margin = new Thickness(0, 0, 8, 0);
            footer.Children.Add(feedback);
            var footerFrame = new Border
            {
                Child = footer, BorderBrush = Visuals.Line, BorderThickness = new Thickness(0, 1, 0, 0)
            };
            Grid.SetRow(footerFrame, 3);
            grid.Children.Add(footerFrame);

            input.TextChanged += (s, e) => { if (!clearing) UpdateQuery(); };
            PreviewKeyDown += OnKeys;
            Deactivated += (s, e) => { if (IsVisible) Hide(); };
            IsVisibleChanged += (s, e) => { if (!IsVisible) CancelWork(); };
            host.Catalog.Updated += () =>
            {
                if (IsVisible && pendingTranslation == null && !showingTranslation && IsSearchMode(input.Text.Trim()))
                    UpdateQuery(true);
            };
            UpdateQuery();
        }

        internal void Open()
        {
            var cursor = Forms.Cursor.Position;
            var bounds = Forms.Screen.FromPoint(cursor).WorkingArea;
            uint dpiX, dpiY;
            if (Native.GetDpiForMonitor(Native.MonitorFromPoint(cursor, 2), 0, out dpiX, out dpiY) != 0)
                dpiX = dpiY = 96;
            Width = Math.Min(720, (bounds.Width - 26) * 96.0 / dpiX);
            Height = Math.Min(477, (bounds.Height - 30) * 96.0 / dpiY);
            var handle = new WindowInteropHelper(this).EnsureHandle();
            int x = bounds.Left + (bounds.Width - (int)Math.Round(Width * dpiX / 96.0)) / 2;
            int y = bounds.Top + Math.Min((int)(bounds.Height * .15), Math.Max(0, bounds.Height - (int)(Height * dpiY / 96.0) - 12));
            Native.SetWindowPos(handle, new IntPtr(-1), x, y, 0, 0, 0x0011);
            clearing = true;
            input.Clear();
            clearing = false;
            UpdateQuery();
            if (!IsVisible) Show();
            Native.SetWindowPos(handle, new IntPtr(-1), x, y, 0, 0, 0x0011);
            Activate();
            Native.SetForegroundWindow(handle);
            FocusManager.SetFocusedElement(this, input);
            Keyboard.Focus(input);
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (IsVisible && IsActive) input.Focus(); }));
        }

        private static string Mode(string query)
        {
            if (query.StartsWith("tr ", StringComparison.OrdinalIgnoreCase) || query.Equals("tr", StringComparison.OrdinalIgnoreCase) ||
                query.StartsWith("译 ", StringComparison.Ordinal) || query.Equals("译", StringComparison.Ordinal)) return "tr";
            if (query.StartsWith("＝", StringComparison.Ordinal)) return "=";
            if (query.Length > 1 && query[0] == '.' && char.IsDigit(query[1])) return "";
            if (query.Length != 0 && Modes.Take(4).Contains(query.Substring(0, 1))) return query.Substring(0, 1);
            return "";
        }

        private static bool IsSearchMode(string query)
        {
            string mode = Mode(query);
            return mode == "" || mode == "." || mode == "?";
        }

        private void CancelWork()
        {
            if (pendingSearch != null) pendingSearch.Cancel();
            pendingSearch = null;
            if (pendingTranslation != null) pendingTranslation.Cancel();
            pendingTranslation = null;
        }

        private void UpdateQuery(bool preserveSelection = false)
        {
            if (!preserveSelection) choseResult = false;
            showingTranslation = false;
            CancelWork();
            string query = input.Text.Trim();
            string mode = Mode(query);
            string value = query;
            if (mode == "tr") value = query.Length > 2 ? query.Substring(query[0] == '译' ? 1 : 2).Trim() : "";
            else if (mode.Length > 0) value = query.Substring(1).Trim();
            placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Feedback("");
            if (query.Length == 0)
            {
                SetRows("快捷命令",
                    new Row(".", "搜索和打开应用", "直接输入名称，或用 . 限定为应用搜索", "选择", () => Insert(". ")),
                    new Row("?", "搜索文件和文件夹", "? 报告", "选择", () => Insert("? ")),
                    new Row("=", "计算表达式", "= (5 + 3) × 2", "选择", () => Insert("= ")),
                    new Row(">", "运行 PowerShell 命令", "> Get-Date", "选择", () => Insert("> ")),
                    new Row("tr", "翻译文本", "tr hello", "选择", () => Insert("tr ")));
                return;
            }

            switch (mode)
            {
                case "=":
                    if (value.Length == 0) { SetRows("计算器", new Row("=", "输入一个算式", "支持 + − ×（也可用 x）÷ %（取余）、乘方 ^ 和括号", "")); break; }
                    try
                    {
                        string result = Calculator.Evaluate(value);
                        SetRows("计算器", new Row("=", result, value, "复制", () => Copy(result, "已复制计算结果")));
                    }
                    catch (FormatException ex) { SetRows("计算器", new Row("=", ex.Message, "示例  = (5 + 3) * 2", "")); }
                    break;
                case ">":
                    SetRows("PowerShell", new Row(">", value.Length == 0 ? "输入要运行的命令" : value,
                        "在新的 Windows PowerShell 窗口中运行", "运行",
                        value.Length == 0 ? (Action)null : () => Launch(() => DesktopHost.RunPowerShell(value))));
                    break;
                case "tr":
                    if (value.Length == 0) SetRows("翻译", new Row("tr", "输入要翻译的内容", "按 Enter 使用 MyMemory 在线翻译", ""));
                    else
                    {
                        string[] pair = Translator.Pair(value, host.Config);
                        string pairLabel = TranslationLanguage.Find(pair[0]).Name + " → " + TranslationLanguage.Find(pair[1]).Name;
                        SetRows("翻译", new Row("tr", value, pairLabel + " · MyMemory", "翻译", () => Translate(value, pair, pairLabel)));
                    }
                    break;
                default:
                    if (mode.Length == 0)
                    {
                        SearchAll(value);
                        break;
                    }
                    string path = value.Trim('"');
                    if (IsLocalPath(path) && (File.Exists(path) || Directory.Exists(path)))
                    {
                        bool directory = Directory.Exists(path);
                        SetRows("打开路径", ItemRow(new SearchItem(Path.GetFileName(path.TrimEnd('\\', '/')), path,
                            directory ? "文件夹" : "文件")));
                    }
                    else Search(mode, value);
                    break;
            }
        }

        private static bool IsLocalPath(string value)
        {
            return value.Length >= 3 && char.IsLetter(value[0]) && value[1] == ':' && (value[2] == '\\' || value[2] == '/');
        }

        private static readonly Regex PowerShellVerb = new Regex(
            @"^(?:(?:Get|Set|New|Remove|Add|Clear|Copy|Move|Rename|Start|Stop|Restart|Test|Resolve|Select|Where|ForEach|Write|Read|Import|Export|Invoke|ConvertTo|ConvertFrom|Format|Out|Measure|Sort|Group|Join|Split)-[A-Za-z][A-Za-z0-9]*(?=\s|$)|\$[A-Za-z_]\w*\s*=)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex EnglishWords = new Regex(@"[A-Za-z]+(?:'[A-Za-z]+)?", RegexOptions.CultureInvariant);
        private static readonly Regex FileExtension = new Regex(@"\.(?=[A-Za-z0-9]{1,8}$)[A-Za-z0-9]*[A-Za-z][A-Za-z0-9]*$", RegexOptions.CultureInvariant);

        private async void SearchAll(string value)
        {
            var appMatches = Catalog.Match(host.Catalog.Apps, value, 5, CancellationToken.None);
            var files = host.Catalog.Files;
            string path = value.Trim('"');
            SearchItem direct = null;
            if (IsLocalPath(path) && (File.Exists(path) || Directory.Exists(path)))
            {
                direct = new SearchItem(Path.GetFileName(path.TrimEnd('\\', '/')), path,
                    Directory.Exists(path) ? "文件夹" : "文件");
            }

            ShowCombined(value, direct, appMatches, new List<SearchItem>(), direct == null && (files.Count > 0 || host.Catalog.Busy));
            if (direct != null || files.Count == 0) return;

            var operation = new CancellationTokenSource();
            pendingSearch = operation;
            try
            {
                var token = operation.Token;
                await Task.Delay(110, token);
                var matches = await Task.Run(() => Catalog.Match(files, value, 6, token), token);
                token.ThrowIfCancellationRequested();
                ShowCombined(value, null, appMatches, matches, false);
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (pendingSearch == operation) pendingSearch = null;
                operation.Dispose();
            }
        }

        private void ShowCombined(string value, SearchItem direct, List<SearchItem> apps, List<SearchItem> files, bool searching)
        {
            string result = AutomaticCalculation(value);
            bool looksLikeFile = IsLocalPath(value.Trim('"')) || FileExtension.IsMatch(value);
            int translationScore = TranslationScore(value, looksLikeFile);
            int appScore = apps.Count == 0 ? 40 : apps[0].Name.Equals(value, StringComparison.OrdinalIgnoreCase) ? 95 :
                apps[0].Name.StartsWith(value, StringComparison.OrdinalIgnoreCase) ? 75 : 64;
            int fileScore = direct != null ? 110 :
                files.Count > 0 && files[0].Name.Equals(value, StringComparison.OrdinalIgnoreCase) ? 94 :
                looksLikeFile ? 84 :
                files.Count > 0 && files[0].Name.StartsWith(value, StringComparison.OrdinalIgnoreCase) ? 72 :
                files.Count > 0 ? 62 : 39;

            var primary = new[] {
                Ranked(appScore, "apps", apps.Count > 0 ? ItemRow(apps[0]) :
                    new Row(".", "搜索应用", "按应用名称查找 · " + value, "搜索", () => Insert(". " + value))),
                Ranked(fileScore, "files", direct != null ? ItemRow(direct) : files.Count > 0 ? ItemRow(files[0]) :
                    new Row("?", "搜索文件和文件夹", searching ? "正在匹配本地名称…" : "按文件名或路径查找 · " + value,
                        "搜索", () => Insert("? " + value))),
                Ranked(result == null ? 15 : 108, "calc", result == null ?
                    new Row("=", "计算器", "将输入作为算式打开", "计算", () => Insert("= " + value)) :
                    new Row("=", result, "计算器  ·  " + value, "复制", () => Copy(result, "已复制计算结果"))),
                Ranked(translationScore, "translate", TranslationRow(value)),
                Ranked(PowerShellVerb.IsMatch(value) ? 90 : 11, "ps",
                    new Row(">", "PowerShell", "查看命令后可执行 · " + value, "查看", () => Insert("> " + value)))
            };
            var alternate = apps.Skip(1).Take(3).Concat(files.Skip(1).Take(4)).Select(ItemRow);
            SetRows("建议和搜索结果", primary.OrderByDescending(item => item.Key).Select(item => item.Value).Concat(alternate).ToArray());
        }

        private static KeyValuePair<int, Row> Ranked(int score, string group, Row row)
        {
            row.Identity = group;
            return new KeyValuePair<int, Row>(score, row);
        }

        private static string AutomaticCalculation(string value)
        {
            if (value.Length > 300 || !value.Any(char.IsDigit)) return null;
            try
            {
                bool hasOperator;
                string result = Calculator.Evaluate(value, out hasOperator);
                return hasOperator ? result : null;
            }
            catch (FormatException) { return null; }
        }

        private static int TranslationScore(string value, bool looksLikeFile)
        {
            if (looksLikeFile) return 20;
            var words = EnglishWords.Matches(value);
            int letters = words.Cast<Match>().Sum(word => word.Length);
            int chinese = value.Count(ch => ch >= '\u3400' && ch <= '\u9fff');
            if ((words.Count >= 4 && letters >= 12 && letters * 2 >= value.Length) ||
                (chinese >= 8 && value.Any(ch => "。，！？；".IndexOf(ch) >= 0))) return 88;
            bool longLatinText = letters >= 10 && letters * 4 >= value.Length * 3;
            if (longLatinText) return 78;
            return words.Count >= 2 || chinese >= 4 ? 37 : 27;
        }

        private Row TranslationRow(string value)
        {
            string[] pair = Translator.Pair(value, host.Config);
            string pairLabel = TranslationLanguage.Find(pair[0]).Name + " → " + TranslationLanguage.Find(pair[1]).Name;
            return new Row("tr", "翻译文本", pairLabel + " · " + value, "翻译", () => Translate(value, pair, pairLabel));
        }

        private async void Search(string mode, string value)
        {
            string title = mode == "?" ? "文件和文件夹" : "应用";
            var apps = host.Catalog.Apps;
            var files = host.Catalog.Files;
            if (mode != "?" || value.Length == 0 || files.Count == 0)
            {
                if (mode == "?" && value.Length == 0)
                {
                    SetRows(title, new Row("?", "输入文件或文件夹名称", host.Catalog.Status, ""));
                    return;
                }
                if (mode == "?")
                {
                    SetRows(title, new Row("?", host.Catalog.Busy ? "正在建立索引…" : "没有找到匹配项",
                        host.Catalog.Busy ? "索引完成后会自动更新结果" : "可在设置中更改搜索目录", ""));
                    return;
                }
                var appMatches = value.Length == 0 ? apps.Take(16).ToList() : Catalog.Match(apps, value, 24, CancellationToken.None);
                if (appMatches.Count == 0)
                    SetRows(title, new Row(".", host.Catalog.Busy ? "正在发现应用…" : "没有找到匹配的应用", "搜索文件和文件夹时，请在名称前加 ?", ""));
                else SetRows(title, appMatches.Select(ItemRow).ToArray());
                return;
            }

            var operation = new CancellationTokenSource();
            pendingSearch = operation;
            SetRows(title, new Row("?", "正在搜索…", "", ""));
            try
            {
                var token = operation.Token;
                await Task.Delay(100, token);
                var matches = await Task.Run(() => Catalog.Match(files, value, 26, token), token);
                token.ThrowIfCancellationRequested();
                if (matches.Count == 0)
                    SetRows(title, new Row("?", "没有找到匹配的文件或文件夹", "可在设置中更改搜索目录", ""));
                else SetRows(title, matches.Select(ItemRow).ToArray());
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (pendingSearch == operation) pendingSearch = null;
                operation.Dispose();
            }
        }

        private Row ItemRow(SearchItem item)
        {
            string icon = item.Kind == "应用" ? "\uE7FC" : item.Kind == "文件夹" ? "\uE8B7" : "\uE8A5";
            string detail = item.Kind == "应用" ? "应用" : item.Target;
            return new Row(icon, string.IsNullOrEmpty(item.Name) ? item.Target : item.Name,
                detail, "打开", () => Launch(() => DesktopHost.OpenTarget(item.Target)));
        }

        private async void Translate(string value, string[] pair, string label)
        {
            if (pendingTranslation != null) return;
            showingTranslation = true;
            var operation = new CancellationTokenSource();
            pendingTranslation = operation;
            SetRows("翻译", new Row("tr", "正在翻译…", label, ""));
            try
            {
                string result = await Translator.Translate(value, pair, operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                SetRows("译文", new Row("tr", result, label, "复制", () => Copy(result, "已复制译文"), true));
            }
            catch (Exception ex)
            {
                if (!operation.IsCancellationRequested)
                {
                    string message = ex is InvalidOperationException ? ex.Message : "暂时无法连接翻译服务。";
                    SetRows("翻译", new Row("tr", message, "重新按 Enter 可重试", "重试", () => Translate(value, pair, label)));
                }
            }
            finally
            {
                if (pendingTranslation == operation) pendingTranslation = null;
                operation.Dispose();
            }
        }

        private void SetRows(string label, params Row[] rows)
        {
            Row previous = choseResult ? Selected() : null;
            replacingRows = true;
            caption.Text = label;
            results.Items.Clear();
            foreach (Row row in rows)
            {
                var layout = new Grid { Margin = new Thickness(9, 5, 10, 5), MinHeight = 43 };
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(45) });
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                TextBlock symbol = row.Icon[0] >= '\uE000' ?
                    Visuals.Glyph(row.Icon, 16, Visuals.Accent) : Visuals.Text(row.Icon, 16, Visuals.Accent, true);
                symbol.HorizontalAlignment = HorizontalAlignment.Center;
                var tile = Visuals.Box(symbol, Visuals.ColorBrush("#393142"), 6);
                tile.Width = 34;
                tile.Height = 34;
                tile.HorizontalAlignment = HorizontalAlignment.Left;
                layout.Children.Add(tile);
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 9, 0) };
                var title = Visuals.Text(row.Title, 15, null, true);
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                if (row.Long) title.TextWrapping = TextWrapping.Wrap;
                stack.Children.Add(title);
                if (row.Detail.Length > 0)
                {
                    var detail = Visuals.Text(row.Detail, 11.5, Visuals.Secondary);
                    detail.TextTrimming = TextTrimming.CharacterEllipsis;
                    detail.Margin = new Thickness(0, 1, 0, 0);
                    stack.Children.Add(detail);
                }
                Grid.SetColumn(stack, 1);
                layout.Children.Add(stack);
                if (row.Verb.Length > 0)
                {
                    var arrow = Visuals.Glyph("\uE76C", 11, Visuals.Secondary);
                    arrow.Margin = new Thickness(5, 0, 6, 0);
                    Grid.SetColumn(arrow, 2);
                    layout.Children.Add(arrow);
                }
                var item = new ListBoxItem { Content = layout, Tag = row, ToolTip = row.Long ? row.Title : null };
                AutomationProperties.SetName(item, row.Title);
                results.Items.Add(item);
            }
            if (results.Items.Count > 0)
            {
                int selected = previous == null ? -1 : Array.FindIndex(rows, row =>
                    previous.Identity != null ? row.Identity == previous.Identity :
                    previous.Title == row.Title && previous.Detail == row.Detail);
                results.SelectedIndex = selected < 0 ? 0 : selected;
                results.ScrollIntoView(results.SelectedItem);
            }
            replacingRows = false;
            UpdateAccept();
        }

        private Row Selected()
        {
            var item = results.SelectedItem as ListBoxItem;
            return item == null ? null : item.Tag as Row;
        }

        private void UpdateAccept()
        {
            if (accept == null) return;
            Row row = Selected();
            accept.Text = row == null || row.Verb.Length == 0 ? "确认" : row.Verb;
        }

        private void OnKeys(object sender, KeyEventArgs e)
        {
            if ((Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return;
            switch (e.Key)
            {
                case Key.Escape:
                    Hide();
                    break;
                case Key.Enter:
                    RunSelected();
                    break;
                case Key.Up:
                case Key.Down:
                    if (results.Items.Count == 0) return;
                    int direction = e.Key == Key.Up ? -1 : 1;
                    results.SelectedIndex = (results.SelectedIndex + direction + results.Items.Count) % results.Items.Count;
                    results.ScrollIntoView(results.SelectedItem);
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }

        private void RunSelected()
        {
            Row row = Selected();
            if (row != null && row.Run != null) row.Run();
        }

        private void Insert(string text)
        {
            input.Text = text;
            input.CaretIndex = text.Length;
            input.Focus();
        }

        private void Copy(string value, string message)
        {
            try { Clipboard.SetText(value); Feedback(message); }
            catch (System.Runtime.InteropServices.ExternalException) { Feedback("剪贴板正在使用，请重试。", true); }
        }

        private void Launch(Action action)
        {
            try { action(); Hide(); }
            catch (Exception ex)
            {
                Feedback("打开失败 · " + ex.Message, true);
            }
        }

        private void Feedback(string text, bool error = false)
        {
            feedback.Text = text;
            feedback.Foreground = error ? Visuals.Error : Visuals.Accent;
            feedback.ToolTip = text.Length == 0 ? null : text;
        }
    }
}


