using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace CommandPalette
{
    internal sealed class TaskPlanView : UserControl
    {
        private readonly TaskScheduler scheduler;
        private readonly ListBox apps, queue;
        private readonly TextBox filter, minutes;
        private readonly CheckBox force;
        private readonly Button closeNow, closeLater, suspend, resume, cancel;
        private readonly TextBlock status;
        private readonly DispatcherTimer refresh;
        private RunningApplication[] running = new RunningApplication[0];
        private bool refreshing, detached, managingProcess;

        internal const string FeatureName = "定时任务管理器";

        internal TaskPlanView(TaskScheduler scheduler)
        {
            this.scheduler = scheduler;
            Background = Visuals.Background;
            Foreground = Visuals.Foreground;
            FontFamily = Visuals.Font;

            var layout = new DockPanel { Margin = new Thickness(24) };
            Content = layout;
            var title = Visuals.Text(FeatureName, 27, null, true);
            title.Margin = new Thickness(0, 0, 0, 18);
            DockPanel.SetDock(title, Dock.Top);
            layout.Children.Add(title);

            status = Visuals.Text("", 13, Visuals.Secondary);
            status.TextWrapping = TextWrapping.Wrap;
            status.Margin = new Thickness(0, 12, 0, 0);
            status.MinHeight = 22;
            DockPanel.SetDock(status, Dock.Bottom);
            layout.Children.Add(status);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layout.Children.Add(grid);

            var appPanel = Panel(grid, 0, "正在运行的应用");
            var schedulePanel = Panel(grid, 2, "待执行任务");

            var options = new StackPanel();
            DockPanel.SetDock(options, Dock.Bottom);
            appPanel.Children.Add(options);
            force = new CheckBox
            {
                Content = "强制结束（可能丢失未保存的内容）", Foreground = Visuals.Foreground,
                Margin = new Thickness(0, 10, 0, 8)
            };
            options.Children.Add(force);
            var actions = new WrapPanel();
            closeNow = Visuals.Button("立即关闭", () => CloseApplication(false), true);
            closeLater = Visuals.Button("定时关闭", () => CloseApplication(true));
            AddButton(actions, closeNow);
            AddButton(actions, closeLater);
            options.Children.Add(actions);
            var processActions = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            suspend = Visuals.Button("挂起程序", () => ManageSelectedProcess(true));
            resume = Visuals.Button("恢复程序", () => ManageSelectedProcess(false));
            AddButton(processActions, suspend);
            AddButton(processActions, resume);
            options.Children.Add(processActions);

            var filters = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(filters, Dock.Top);
            appPanel.Children.Add(filters);
            var refreshButton = Visuals.Button("刷新", RefreshApplications);
            refreshButton.Margin = new Thickness(7, 0, 0, 0);
            DockPanel.SetDock(refreshButton, Dock.Right);
            filters.Children.Add(refreshButton);
            filter = CreateInput("筛选应用名称或 PID");
            filter.ToolTip = "输入应用名称或 PID 筛选";
            filter.TextChanged += (sender, args) => ShowApplications();
            filters.Children.Add(filter);

            apps = List("正在运行的应用");
            apps.DisplayMemberPath = "Display";
            apps.SelectionChanged += (sender, args) => SetAppButtons();
            appPanel.Children.Add(apps);
            SetAppButtons();

            var scheduleControls = new StackPanel();
            DockPanel.SetDock(scheduleControls, Dock.Top);
            schedulePanel.Children.Add(scheduleControls);
            var delay = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            delay.Children.Add(Visuals.Text("延时", 13, Visuals.Secondary));
            minutes = CreateInput("延时分钟");
            minutes.Width = 76;
            minutes.Margin = new Thickness(8, 0, 8, 0);
            minutes.Text = "30";
            delay.Children.Add(minutes);
            delay.Children.Add(Visuals.Text("分钟", 13, Visuals.Secondary));
            scheduleControls.Children.Add(delay);
            var power = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) };
            AddButton(power, Visuals.Button("定时关机", () => SchedulePower(TaskAction.Shutdown)));
            AddButton(power, Visuals.Button("定时休眠", () => SchedulePower(TaskAction.Hibernate)));
            scheduleControls.Children.Add(power);

            cancel = Visuals.Button("取消所选任务", () =>
            {
                var selected = queue.SelectedItem as PendingTask;
                if (selected == null) return;
                scheduler.Cancel(selected);
                Message("已取消 · " + selected.Name, false);
            });
            cancel.IsEnabled = false;
            cancel.HorizontalAlignment = HorizontalAlignment.Left;
            cancel.Margin = new Thickness(0, 9, 0, 0);
            DockPanel.SetDock(cancel, Dock.Bottom);
            schedulePanel.Children.Add(cancel);

            queue = List("待执行任务");
            queue.ItemTemplate = TaskTemplate();
            queue.ItemsSource = scheduler.Queue;
            queue.SelectionChanged += (sender, args) => cancel.IsEnabled = queue.SelectedItem != null;
            schedulePanel.Children.Add(queue);

            Message("定时任务会随托盘程序运行。退出托盘程序会取消待执行任务。", false);
            refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            refresh.Tick += (sender, args) => RefreshApplications();
            Loaded += (sender, args) =>
            {
                detached = false;
                scheduler.Finished += Message;
                RefreshApplications();
                refresh.Start();
            };
            Unloaded += (sender, args) =>
            {
                detached = true;
                refresh.Stop();
                scheduler.Finished -= Message;
            };
        }

        private static DockPanel Panel(Grid parent, int column, string title)
        {
            var panel = new DockPanel { Margin = new Thickness(13) };
            var heading = Visuals.Text(title, 16, null, true);
            heading.Margin = new Thickness(0, 0, 0, 10);
            DockPanel.SetDock(heading, Dock.Top);
            panel.Children.Add(heading);
            var border = Visuals.Box(panel, Visuals.Surface, 9, Visuals.Line);
            Grid.SetColumn(border, column);
            parent.Children.Add(border);
            return panel;
        }

        private static TextBox CreateInput(string label)
        {
            var input = new TextBox
            {
                Foreground = Visuals.Foreground, Background = Visuals.Input, BorderBrush = Visuals.Line,
                CaretBrush = Visuals.Accent, Padding = new Thickness(8, 4, 8, 4), MinHeight = 32,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(input, label);
            return input;
        }

        private static ListBox List(string label)
        {
            var list = new ListBox
            {
                Background = Visuals.Input, Foreground = Visuals.Foreground,
                BorderBrush = Visuals.Line, Padding = new Thickness(6), ItemContainerStyle = Visuals.ListRows()
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            AutomationProperties.SetName(list, label);
            return list;
        }

        private static DataTemplate TaskTemplate()
        {
            var layout = new FrameworkElementFactory(typeof(StackPanel));
            layout.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 5, 8, 5));
            var title = new FrameworkElementFactory(typeof(TextBlock));
            title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            title.SetBinding(TextBlock.TextProperty, new Binding("Name"));
            layout.AppendChild(title);
            var time = new FrameworkElementFactory(typeof(TextBlock));
            time.SetValue(TextBlock.ForegroundProperty, Visuals.Secondary);
            time.SetValue(TextBlock.FontSizeProperty, 12.0);
            time.SetBinding(TextBlock.TextProperty, new Binding("TimeLabel"));
            layout.AppendChild(time);
            return new DataTemplate { VisualTree = layout };
        }

        private static void AddButton(Panel group, Button button)
        {
            button.Margin = new Thickness(0, 0, 7, 5);
            group.Children.Add(button);
        }

        private async void RefreshApplications()
        {
            if (refreshing) return;
            refreshing = true;
            try
            {
                var result = await Task.Run(() => RunningApplication.List());
                if (detached) return;
                // Keep the selected application and scroll position when the list has not changed.
                var old = running;
                running = result;
                RunningApplication.ForgetExitedApplications(result);
                if (!old.Select(entry => entry.Display + entry.Started).SequenceEqual(result.Select(entry => entry.Display + entry.Started)))
                    ShowApplications();
            }
            catch (Exception ex) { if (!detached) Message("无法读取应用列表 · " + ex.Message, true); }
            finally { refreshing = false; }
        }

        private void ShowApplications()
        {
            var selected = apps.SelectedItem as RunningApplication;
            var text = filter.Text.Trim();
            var visible = running.Where(app => app.Display.IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray();
            bool forced = force.IsChecked == true;
            var next = selected == null ? null :
                visible.FirstOrDefault(candidate => candidate.Id == selected.Id && candidate.Started == selected.Started);
            apps.ItemsSource = visible;
            apps.SelectedItem = next;
            if (next != null && next.CanForce) force.IsChecked = forced;
            SetAppButtons();
        }

        private void SetAppButtons()
        {
            var selected = apps.SelectedItem as RunningApplication;
            bool enabled = !managingProcess && selected != null;
            closeNow.IsEnabled = closeLater.IsEnabled = enabled;
            suspend.IsEnabled = enabled && selected.CanSuspend && !selected.SuspendedByManager;
            resume.IsEnabled = enabled && selected.CanSuspend && selected.SuspendedByManager;
            force.IsEnabled = enabled && selected.CanForce;
            if (!force.IsEnabled) force.IsChecked = false;
        }

        private bool ReadDue(out DateTimeOffset due)
        {
            due = DateTimeOffset.UtcNow;
            int delay;
            if (!int.TryParse(minutes.Text.Trim(), out delay) || delay < 1 || delay > 10080)
            {
                Message("请输入 1 到 10080 之间的整分钟数。", true);
                minutes.Focus();
                return false;
            }
            due = due.AddMinutes(delay);
            return true;
        }

        private async void ManageSelectedProcess(bool pause)
        {
            var selected = apps.SelectedItem as RunningApplication;
            if (selected == null || !selected.CanSuspend || managingProcess) return;

            managingProcess = true;
            SetAppButtons();
            Message((pause ? "正在挂起 · " : "正在恢复 · ") + selected.Title, false);
            try
            {
                string result = await Task.Run(() => pause ? selected.Suspend() : selected.Resume());
                if (!detached) Message(result + " · " + selected.Title, false);
            }
            catch (Exception ex) { if (!detached) Message("操作失败 · " + ex.Message, true); }
            finally
            {
                managingProcess = false;
                if (!detached) SetAppButtons();
            }
        }

        private void CloseApplication(bool later)
        {
            var selected = apps.SelectedItem as RunningApplication;
            if (selected == null) return;
            DateTimeOffset due = DateTimeOffset.UtcNow;
            if (later && !ReadDue(out due)) return;
            var task = new PendingTask(TaskAction.Close, due, selected, force.IsChecked == true);
            if (later) Schedule(task);
            else
            {
                Message("正在关闭 · " + selected.Title, false);
                scheduler.Execute(task);
            }
        }

        private void SchedulePower(TaskAction action)
        {
            DateTimeOffset due;
            if (!ReadDue(out due)) return;
            if (action == TaskAction.Hibernate && !TaskScheduler.HibernateAvailable())
            {
                Message("Windows 当前未启用休眠。", true);
                return;
            }
            Schedule(new PendingTask(action, due));
        }

        private void Schedule(PendingTask task)
        {
            string error = scheduler.Schedule(task);
            if (error == null) queue.SelectedItem = task;
            Message(error ?? "已安排 · " + task.Name, error != null);
        }

        private void Message(string text, bool error)
        {
            status.Text = text;
            status.Foreground = error ? Visuals.Error : Visuals.Secondary;
        }
    }
}
