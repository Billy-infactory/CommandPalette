using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Media;
using System.Windows.Threading;
using System.Runtime.InteropServices;

namespace CommandPalette
{
    internal sealed class WindowPinning : IDisposable
    {
        internal static readonly Shortcut DefaultHotkey = Shortcut.Create(Shortcut.Control | Shortcut.Shift, 0x50);
        private const string WindowMarker = "CommandPalette.Pinned.44F5655B";
        private const int ExtendedStyle = -20, TopmostStyle = 8;
        private const uint KeepSizePositionAndFocus = 0x0001 | 0x0002 | 0x0010 | 0x0200;
        private static readonly IntPtr Mark = new IntPtr(1);
        private readonly Dictionary<IntPtr, PinBorder> pinned = new Dictionary<IntPtr, PinBorder>();
        private readonly DispatcherTimer borderTimer;
        private WindowsAccent accent;
        private readonly IntPtr receiver;
        private readonly uint processId = GetCurrentProcessId();
        private int registeredId;
        internal Shortcut ActiveShortcut { get; private set; }
        internal bool Handles(int id) { return registeredId != 0 && registeredId == id; }
        internal string RegistrationError { get; private set; }

        internal WindowPinning(IntPtr receiver)
        {
            this.receiver = receiver;
            borderTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
            borderTimer.Tick += (sender, args) => RefreshBorders();
        }

        internal bool Register(Shortcut shortcut)
        {
            string error;
            bool result = TryShortcut(shortcut, null, true, out error);
            RegistrationError = error;
            return result;
        }

        internal bool TryShortcut(Shortcut shortcut, Action save, bool activate, out string error)
        {
            error = null;
            bool different = !shortcut.Matches(ActiveShortcut);
            int trial = registeredId == 3 ? 4 : 3;
            if (different && !Native.RegisterHotKey(receiver, trial, shortcut.Modifiers | 0x4000, shortcut.Key))
            {
                int code = Marshal.GetLastWin32Error();
                error = code == 1409 ? shortcut.Label + " 已被占用。" :
                    shortcut.Label + " 无法注册（Windows 错误 " + code + "）。";
                return false;
            }

            try { if (save != null) save(); }
            catch (Exception ex)
            {
                if (different) Native.UnregisterHotKey(receiver, trial);
                error = "无法保存快捷键 · " + ex.Message;
                return false;
            }

            if (different)
            {
                if (activate)
                {
                    if (registeredId != 0) Native.UnregisterHotKey(receiver, registeredId);
                    registeredId = trial;
                    ActiveShortcut = shortcut;
                }
                else Native.UnregisterHotKey(receiver, trial);
            }
            RegistrationError = null;
            return true;
        }

        internal string ToggleForeground()
        {
            return Toggle(GetForegroundWindow());
        }

        internal string Toggle(IntPtr window)
        {
            var target = GetAncestor(window, 2);
            uint owner;
            if (target == IntPtr.Zero || target == GetDesktopWindow() || target == GetShellWindow() ||
                GetWindowThreadProcessId(target, out owner) == 0 || owner == processId)
                return null;

            if (IsTopmost(target))
            {
                if (!SetTopmost(target, false)) return "无法取消此窗口的置顶。";
                Forget(target);
                Play(SystemSounds.Exclamation);
                return null;
            }

            if (pinned.ContainsKey(target)) Forget(target);
            if (!SetProp(target, WindowMarker, Mark)) return "无法置顶此窗口，可能需要与目标程序相同的权限。";
            if (!SetTopmost(target, true))
            {
                Forget(target);
                return "无法置顶此窗口。";
            }
            PinBorder border = null;
            try
            {
                border = new PinBorder(target);
                pinned.Add(target, border);
                borderTimer.Start();
                if (accent == null) accent = new WindowsAccent();
                border.Follow(accent.Current());
            }
            catch (Exception ex)
            {
                Trace.WriteLine(ex);
                if (border != null && !pinned.ContainsKey(target)) border.Dispose();
                SetTopmost(target, false);
                Forget(target);
                return "无法显示置顶边框。";
            }
            Play(SystemSounds.Asterisk);
            return null;
        }

        private static bool IsTopmost(IntPtr window)
        {
            return (GetWindowLong(window, ExtendedStyle) & TopmostStyle) != 0;
        }

        private static bool SetTopmost(IntPtr window, bool enabled)
        {
            return Native.SetWindowPos(window, new IntPtr(enabled ? -1 : -2), 0, 0, 0, 0, KeepSizePositionAndFocus);
        }

        private void RefreshBorders()
        {
            foreach (var window in new List<IntPtr>(pinned.Keys))
            {
                if (GetProp(window, WindowMarker) != Mark || !IsTopmost(window)) Forget(window);
                else pinned[window].Follow(accent.Current());
            }
        }

        private void Forget(IntPtr window)
        {
            PinBorder border;
            if (pinned.TryGetValue(window, out border))
            {
                pinned.Remove(window);
                border.Dispose();
            }
            if (GetProp(window, WindowMarker) == Mark) RemoveProp(window, WindowMarker);
            if (pinned.Count == 0) borderTimer.Stop();
        }

        private static void Play(SystemSound sound)
        {
            try { sound.Play(); }
            catch (Exception ex) { Trace.WriteLine(ex); }
        }

        internal void Disable()
        {
            if (registeredId != 0)
            {
                Native.UnregisterHotKey(receiver, registeredId);
                registeredId = 0;
                ActiveShortcut = null;
            }
            RegistrationError = null;
            borderTimer.Stop();
            foreach (var window in new List<IntPtr>(pinned.Keys))
            {
                if (GetProp(window, WindowMarker) == Mark)
                {
                    if (IsTopmost(window) && !SetTopmost(window, false))
                    {
                        Trace.WriteLine("Unable to release pinned window " + window);
                    }
                }
                Forget(window);
            }
        }

        public void Dispose() { Disable(); }

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")]
        private static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint owner);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetProp(IntPtr hwnd, string name, IntPtr value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetProp(IntPtr hwnd, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr RemoveProp(IntPtr hwnd, string name);
    }
}
