using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace CommandPalette
{
    internal sealed class Shortcut
    {
        internal const uint Alt = 1, Control = 2, Shift = 4, Windows = 8;
        internal readonly string Label;
        internal readonly uint Modifiers;
        internal readonly uint Key;

        private Shortcut(uint modifiers, uint key)
        {
            Modifiers = modifiers;
            Key = key;
            var labels = new System.Collections.Generic.List<string>();
            if ((modifiers & Windows) != 0) labels.Add("Win");
            if ((modifiers & Control) != 0) labels.Add("Ctrl");
            if ((modifiers & Alt) != 0) labels.Add("Alt");
            if ((modifiers & Shift) != 0) labels.Add("Shift");
            labels.Add(key >= 0x30 && key <= 0x39 ? ((char)key).ToString() :
                System.Windows.Input.KeyInterop.KeyFromVirtualKey((int)key).ToString());
            Label = string.Join(" + ", labels);
        }

        internal static readonly Shortcut Default = new Shortcut(Alt, 0x20);
        internal static readonly Shortcut[] Fallbacks = {
            Default, new Shortcut(Control | Alt, 0x20), new Shortcut(Control | Shift, 0x20),
            new Shortcut(Windows | Alt, 0x20), new Shortcut(Alt | Shift, 0x50), new Shortcut(Control | Alt, 0x50)
        };

        internal bool Matches(Shortcut other)
        {
            return other != null && Modifiers == other.Modifiers && Key == other.Key;
        }

        internal static Shortcut Create(uint modifiers, uint key)
        {
            bool functionKey = key >= 0x70 && key <= 0x87 && key != 0x7B;
            bool regularKey = key == 0x20 || key == 0x09 || key == 0x0D || key == 0x1B
                || (key >= 0x21 && key <= 0x28) || key == 0x2D || key == 0x2E
                || (key >= 0x30 && key <= 0x39) || (key >= 0x41 && key <= 0x5A)
                || (key >= 0x60 && key <= 0x6F);
            if ((modifiers & ~15u) != 0 || modifiers == 0 || (!functionKey && (!regularKey || modifiers == Shift)))
                return null;
            return new Shortcut(modifiers, key);
        }

        internal static Shortcut FromConfig(Preferences config)
        {
            var configured = Create(config.HotkeyModifiers, config.HotkeyKey);
            return configured ?? Fallbacks.FirstOrDefault(shortcut => shortcut.Label == config.Hotkey) ?? Default;
        }
    }

    internal sealed class DesktopHost : IDisposable
    {
        private readonly Application application;
        private readonly HwndSource hotkeyWindow;
        private readonly Forms.NotifyIcon tray;
        private readonly Forms.ContextMenuStrip trayMenu;
        private readonly Icon icon;
        private readonly DispatcherTimer refreshTimer;
        private readonly WindowPinning windowPinning;
        internal event Action PinningChanged;
        private readonly PaletteWindow palette;
        private SettingsWindow settings;
        internal readonly TaskScheduler TaskScheduler = new TaskScheduler();
        private readonly MouseFinder mouseFinder;
        private int hotkeyId;
        private Shortcut registered;
        private Shortcut preferred;
        private string preferredError;
        private readonly DispatcherTimer shortcutTimer;
        private bool disposed;
        internal event Action ShortcutChanged;
        internal Func<Shortcut, bool> RecordActiveShortcut;

        internal readonly Preferences Config;
        internal readonly Catalog Catalog = new Catalog();

        internal DesktopHost(Application application, bool showSettings)
        {
            this.application = application;
            Config = Preferences.Load();
            mouseFinder = new MouseFinder(application.Dispatcher);
            try { mouseFinder.SetEnabled(Config.MouseFinderEnabled); }
            catch (Win32Exception ex) { Trace.WriteLine(ex); }
            preferred = Shortcut.FromConfig(Config);

            hotkeyWindow = new HwndSource(new HwndSourceParameters("Command Palette Hotkey")
            {
                Width = 1, Height = 1, WindowStyle = 0, ParentWindow = new IntPtr(-3)
            });
            hotkeyWindow.AddHook(HotkeyMessage);
            string error;
            if (!TryHotkey(preferred, out error))
            {
                preferredError = error;
                foreach (var alternative in Shortcut.Fallbacks)
                {
                    string ignored;
                    if (!alternative.Matches(preferred) && TryHotkey(alternative, out ignored)) break;
                }
            }

            windowPinning = new WindowPinning(hotkeyWindow.Handle);
            if (Config.PinWindowsEnabled) windowPinning.Register(PreferredPinShortcut);

            icon = Icon.ExtractAssociatedIcon(ExecutablePath);
            trayMenu = new Forms.ContextMenuStrip();
            trayMenu.Items.Add("打开命令面板", null, (s, e) => ShowPalette());
            trayMenu.Items.Add(TaskPlanView.FeatureName, null, (s, e) => OpenSettings(SettingsWindow.TaskPlanSection));
            trayMenu.Items.Add("设置", null, (s, e) => ShowSettings());
            trayMenu.Items.Add(new Forms.ToolStripSeparator());
            trayMenu.Items.Add("退出", null, (s, e) => application.Shutdown());
            tray = new Forms.NotifyIcon
            {
                Text = "命令面板",
                Icon = icon ?? SystemIcons.Application,
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            tray.MouseDoubleClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) ShowSettings(); };
            tray.BalloonTipClicked += (s, e) => ShowSettings();
            TaskScheduler.Finished += (message, failed) =>
            {
                if (settings == null || !settings.IsTaskPlanActive)
                    tray.ShowBalloonTip(5000, TaskPlanView.FeatureName, message,
                        failed ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
            };
            mouseFinder.Failed += message => tray.ShowBalloonTip(4000, "查找鼠标", message, Forms.ToolTipIcon.Warning);
            palette = new PaletteWindow(this);
            if (showSettings) ShowSettings();
            if (error != null && !showSettings)
                tray.ShowBalloonTip(5000, "命令面板", HotkeyStatus + " 双击托盘图标可更换快捷键。", Forms.ToolTipIcon.Warning);

            refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            refreshTimer.Tick += (s, e) => { if (!Catalog.Busy) Reindex(); };
            refreshTimer.Start();
            shortcutTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            shortcutTimer.Tick += RetryPreferredShortcut;
            shortcutTimer.Tick += (s, e) => RetryPinningHotkey();
            shortcutTimer.Start();
            application.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Reindex));
        }

        internal static string ExecutablePath { get { return Assembly.GetExecutingAssembly().Location; } }

        internal Shortcut ActiveShortcut { get { return registered; } }
        internal Shortcut PreferredShortcut { get { return preferred; } }

        internal string HotkeyStatus
        {
            get
            {
                if (registered == null) return preferredError ?? "快捷键注册失败。";
                if (preferred.Matches(registered)) return registered.Label + " 已启用";
                return preferredError + " 当前使用 " + registered.Label + "。";
            }
        }

        internal bool ChangeShortcut(Shortcut shortcut, out string error)
        {
            if (shortcut.Matches(PreferredPinShortcut))
            {
                error = shortcut.Label + " 已分配给窗口置顶。";
                return false;
            }
            if (!TryHotkey(shortcut, out error, true)) return false;
            preferred = shortcut;
            preferredError = null;
            if (ShortcutChanged != null) ShortcutChanged();
            return true;
        }

        private bool TryHotkey(Shortcut shortcut, out string error, bool save = false)
        {
            error = null;
            bool different = !shortcut.Matches(registered);
            int trial = hotkeyId == 1 ? 2 : 1;
            if (different && !Native.RegisterHotKey(hotkeyWindow.Handle, trial, shortcut.Modifiers | 0x4000, shortcut.Key))
            {
                int code = Marshal.GetLastWin32Error();
                error = code == 1409 ? shortcut.Label + " 已被其他程序占用。" :
                    shortcut.Label + " 无法注册（Windows 错误 " + code + "）。";
                return false;
            }
            if (save)
            {
                var oldLabel = Config.Hotkey;
                uint oldModifiers = Config.HotkeyModifiers, oldKey = Config.HotkeyKey;
                Config.Hotkey = shortcut.Label;
                Config.HotkeyModifiers = shortcut.Modifiers;
                Config.HotkeyKey = shortcut.Key;
                try { Config.Save(); }
                catch (Exception ex)
                {
                    Config.Hotkey = oldLabel;
                    Config.HotkeyModifiers = oldModifiers;
                    Config.HotkeyKey = oldKey;
                    if (different) Native.UnregisterHotKey(hotkeyWindow.Handle, trial);
                    error = "无法保存快捷键 · " + ex.Message;
                    return false;
                }
            }
            if (different)
            {
                if (hotkeyId != 0) Native.UnregisterHotKey(hotkeyWindow.Handle, hotkeyId);
                hotkeyId = trial;
                registered = shortcut;
            }
            return true;
        }

        private void RetryPreferredShortcut(object sender, EventArgs args)
        {
            // A launcher that starts first can temporarily reserve the preferred combination.
            if (preferred.Matches(registered)) return;
            string error;
            if (!TryHotkey(preferred, out error))
            {
                preferredError = error;
                return;
            }
            preferredError = null;
            if (ShortcutChanged != null) ShortcutChanged();
        }

        internal Shortcut PreferredPinShortcut
        {
            get { return Shortcut.Create(Config.PinHotkeyModifiers, Config.PinHotkeyKey) ?? WindowPinning.DefaultHotkey; }
        }

        internal bool ChangePinShortcut(Shortcut shortcut, out string error)
        {
            if (shortcut.Matches(preferred) || shortcut.Matches(registered))
            {
                error = shortcut.Label + " 已分配给命令面板。";
                return false;
            }

            uint oldModifiers = Config.PinHotkeyModifiers, oldKey = Config.PinHotkeyKey;
            bool saved = windowPinning.TryShortcut(shortcut, () =>
            {
                Config.PinHotkeyModifiers = shortcut.Modifiers;
                Config.PinHotkeyKey = shortcut.Key;
                try { Config.Save(); }
                catch
                {
                    Config.PinHotkeyModifiers = oldModifiers;
                    Config.PinHotkeyKey = oldKey;
                    throw;
                }
            }, Config.PinWindowsEnabled, out error);

            if (saved && PinningChanged != null) PinningChanged();
            return saved;
        }

        internal string PinningStatus
        {
            get
            {
                if (!Config.PinWindowsEnabled) return PreferredPinShortcut.Label + " · 已关闭";
                return windowPinning.RegistrationError ?? PreferredPinShortcut.Label + " 已启用";
            }
        }

        internal bool SetPinningEnabled(bool enabled, out string error)
        {
            bool previous = Config.PinWindowsEnabled;
            Config.PinWindowsEnabled = enabled;
            try { Config.Save(); }
            catch (Exception ex)
            {
                Config.PinWindowsEnabled = previous;
                error = "无法保存设置 · " + ex.Message;
                return false;
            }

            if (enabled) windowPinning.Register(PreferredPinShortcut);
            else windowPinning.Disable();

            error = windowPinning.RegistrationError;
            if (PinningChanged != null) PinningChanged();
            return true;
        }

        private void RetryPinningHotkey()
        {
            if (Config.PinWindowsEnabled && windowPinning.RegistrationError != null &&
                windowPinning.Register(PreferredPinShortcut) && PinningChanged != null)
                PinningChanged();
        }

        private IntPtr HotkeyMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0312 && windowPinning.Handles(wParam.ToInt32()) && Config.PinWindowsEnabled)
            {
                handled = true;
                if (RecordActiveShortcut != null && RecordActiveShortcut(windowPinning.ActiveShortcut)) return IntPtr.Zero;
                string error = windowPinning.ToggleForeground();
                if (error != null)
                    tray.ShowBalloonTip(4000, "窗口置顶", error, Forms.ToolTipIcon.Warning);
                return IntPtr.Zero;
            }
            if (msg == 0x0312 && wParam.ToInt32() == hotkeyId)
            {
                handled = true;
                if (RecordActiveShortcut != null && RecordActiveShortcut(registered)) return IntPtr.Zero;
                if (palette.IsVisible && palette.IsActive) palette.Hide();
                else ShowPalette();
            }
            return IntPtr.Zero;
        }

        internal void ShowPalette()
        {
            if (!disposed) palette.Open();
        }

        internal void ShowSettings() { OpenSettings(null); }

        private void OpenSettings(int? section)
        {
            if (disposed) return;
            palette.Hide();
            if (settings == null)
            {
                settings = new SettingsWindow(this);
                settings.Closed += (s, e) => settings = null;
                settings.Show();
            }
            if (section.HasValue) settings.ShowSection(section.Value);
            if (settings.WindowState == WindowState.Minimized) settings.WindowState = WindowState.Normal;
            settings.Activate();
            Native.SetForegroundWindow(new WindowInteropHelper(settings).Handle);
        }

        internal bool MouseFinderEnabled { get { return mouseFinder.Enabled; } }

        internal void PreviewMouseFinder() { mouseFinder.Preview(); }

        internal bool SetMouseFinderEnabled(bool enabled, out string error)
        {
            bool previousConfig = Config.MouseFinderEnabled;
            bool previouslyEnabled = mouseFinder.Enabled;
            try
            {
                mouseFinder.SetEnabled(enabled);
                Config.MouseFinderEnabled = enabled;
                Config.Save();
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                Config.MouseFinderEnabled = previousConfig;
                try { mouseFinder.SetEnabled(previouslyEnabled); }
                catch (Win32Exception restoreError) { Trace.WriteLine(restoreError); }
                error = "无法更改鼠标定位设置 · " + ex.Message;
                return false;
            }
        }

        internal void Reindex() { Catalog.Refresh(Config.Folders.ToArray()); }

        internal static void OpenTarget(string target)
        {
            ProcessStartInfo launch = target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                ? new ProcessStartInfo("explorer.exe", "\"" + target + "\"")
                : new ProcessStartInfo(target);
            launch.UseShellExecute = true;
            using (Process.Start(launch)) { }
        }

        internal static void RunPowerShell(string command)
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\powershell.exe");
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
            using (Process.Start(new ProcessStartInfo(exe, "-NoLogo -NoProfile -NoExit -EncodedCommand " + encoded)
            {
                UseShellExecute = true,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            })) { }
        }

        private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupName = "CommandPalette";

        internal static bool IsStartupEnabled()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(StartupKey))
                return key != null && key.GetValue(StartupName) != null;
        }

        internal static void SetStartup(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(StartupKey))
            {
                if (enabled) key.SetValue(StartupName, "\"" + ExecutablePath + "\"", RegistryValueKind.String);
                else key.DeleteValue(StartupName, false);
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            refreshTimer.Stop();
            shortcutTimer.Stop();
            windowPinning.Dispose();
            mouseFinder.Dispose();
            TaskScheduler.Dispose();
            Catalog.Dispose();
            tray.Visible = false;
            tray.Dispose();
            trayMenu.Dispose();
            if (icon != null) icon.Dispose();
            if (hotkeyId != 0) Native.UnregisterHotKey(hotkeyWindow.Handle, hotkeyId);
            hotkeyWindow.Dispose();
        }
    }

    internal static class Native
    {
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")]
        internal static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll")]
        internal static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")]
        internal static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        internal static extern IntPtr MonitorFromPoint(System.Drawing.Point point, uint flags);
        [DllImport("shcore.dll")]
        internal static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("dwmapi.dll")]
        internal static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }

    internal static class Program
    {
        private const string Instance = @"Local\CommandPalette.44F5655B";
        private const string SettingsSignal = Instance + ".Settings";

        [STAThread]
        internal static void Main(string[] args)
        {
            bool showSettings = args.Any(arg => arg.Equals("--settings", StringComparison.OrdinalIgnoreCase));
            bool ownsInstance;
            using (var mutex = new Mutex(true, Instance, out ownsInstance))
            {
                if (!ownsInstance)
                {
                    if (showSettings)
                    {
                        try { using (var existing = EventWaitHandle.OpenExisting(SettingsSignal)) existing.Set(); }
                        catch (WaitHandleCannotBeOpenedException) { }
                    }
                    return;
                }

                using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, SettingsSignal))
                {
                    var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    try
                    {
                        using (var host = new DesktopHost(application, showSettings))
                        {
                            var listener = ThreadPool.RegisterWaitForSingleObject(signal, (s, expired) =>
                            {
                                if (!application.Dispatcher.HasShutdownStarted)
                                    application.Dispatcher.BeginInvoke(new Action(host.ShowSettings));
                            }, null, Timeout.Infinite, false);
                            try { application.Run(); }
                            finally { listener.Unregister(null); }
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(ex.Message, "无法启动命令面板", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
        }
    }
}



