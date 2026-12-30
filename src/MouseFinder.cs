using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using PixelPoint = System.Drawing.Point;
using PixelRect = System.Drawing.Rectangle;

namespace CommandPalette
{
    internal sealed class MouseFinder : IDisposable
    {
        internal const int Duration = 500;
        private const double SmallRadiusDip = 62;
        private const double DurationSeconds = Duration / 1000.0;
        private readonly Dispatcher dispatcher;
        private readonly HookProc callback;
        private readonly ControlDoubleTap gesture = new ControlDoubleTap();
        private readonly List<ISpotlightOverlay> windows = new List<ISpotlightOverlay>();
        private SpotlightComposition composition;
        private bool compositionFailed;
        private IntPtr hook;
        private bool active;
        private bool closing;
        private bool previewQueued;
        private bool dismissQueued;
        private int triggerControlKey;
        private SpotlightTransition opacity;
        private SpotlightTransition radiusAnimation;
        private double largeRadius;
        private double smallRadius;
        private PixelPoint lastPoint;
        private double lastProgress = -1;

        internal MouseFinder(Dispatcher dispatcher)
        {
            this.dispatcher = dispatcher;
            callback = ObserveKey;
        }

        internal event Action<string> Failed;

        internal bool Enabled { get { return hook != IntPtr.Zero; } }

        internal void SetEnabled(bool enabled)
        {
            if (enabled == Enabled) return;
            gesture.Reset();
            if (!enabled)
            {
                SystemEvents.DisplaySettingsChanged -= DisplayChanged;
                UnhookWindowsHookEx(hook);
                hook = IntPtr.Zero;
                triggerControlKey = 0;
                DisposeOverlays();
                compositionFailed = false;
                return;
            }

            // The hook recognizes the trigger and dismissal, then passes the key to Windows.
            hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
            QueueWarmup();
        }

        private void QueueWarmup()
        {
            dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (Enabled) PrepareHardware();
            }));
        }

        private void DisplayChanged(object sender, EventArgs args)
        {
            dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (!Enabled) return;
                DisposeOverlays();
                compositionFailed = false;
                QueueWarmup();
            }));
        }

        private IntPtr ObserveKey(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0 && Enabled)
            {
                int key = Marshal.ReadInt32(data);
                int kind = message.ToInt32();
                bool down = kind == 0x0100 || kind == 0x0104;
                bool up = kind == 0x0101 || kind == 0x0105;
                if (key == triggerControlKey)
                {
                    // Ignore key repeats until the Ctrl press that opened the spotlight is released.
                    if (up) triggerControlKey = 0;
                }
                else if (active || previewQueued)
                {
                    if (down && !closing && !dismissQueued)
                    {
                        dismissQueued = true;
                        dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                        {
                            if (dismissQueued) BeginDismiss();
                        }));
                    }
                }
                else if ((down || up) && gesture.Update(key, down, Stopwatch.GetTimestamp()))
                {
                    triggerControlKey = key;
                    previewQueued = true;
                    dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                    {
                        if (!previewQueued) return;
                        previewQueued = false;
                        Preview();
                    }));
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        internal void Preview()
        {
            if (!Enabled || (active && !closing)) return;
            try
            {
                if (active)
                {
                    StartTransition(false, false);
                    return;
                }

                gesture.Reset();
                if (composition != null && !MonitorLayoutMatches()) DisposeOverlays();
                PrepareHardware();
                if (composition == null) PrepareFallback();
                if (windows.Count == 0) return;

                lastPoint = Forms.Cursor.Position;
                smallRadius = FindSmallRadius(lastPoint);
                if (composition != null)
                {
                    MoveHardware(lastPoint);
                    StartTransition(false, true);
                    foreach (var window in windows) window.Open();
                }
                else
                {
                    foreach (var window in windows) window.Open();
                    smallRadius = FindSmallRadius(lastPoint);
                    StartTransition(false, true);
                }
                active = true;
                lastProgress = -1;
                CompositionTarget.Rendering += Render;
            }
            catch (Exception ex) { Recover(ex); }
        }

        private bool MonitorLayoutMatches()
        {
            var screens = Forms.Screen.AllScreens;
            if (screens.Length != windows.Count) return false;
            for (int i = 0; i < screens.Length; i++)
            {
                var bounds = screens[i].Bounds;
                if (bounds != windows[i].MonitorBounds || SpotlightComposition.MonitorScale(bounds) != windows[i].Scale)
                    return false;
            }
            return true;
        }

        private void PrepareHardware()
        {
            if (compositionFailed || windows.Count != 0) return;
            try
            {
                var screens = Forms.Screen.AllScreens;
                if (screens.Length == 0) return;
                largeRadius = DesktopRadius(screens);
                double smallestScale = 1;
                var scales = new double[screens.Length];
                for (int i = 0; i < screens.Length; i++)
                {
                    scales[i] = SpotlightComposition.MonitorScale(screens[i].Bounds);
                    smallestScale = Math.Min(smallestScale, scales[i]);
                }

                composition = new SpotlightComposition();
                for (int i = 0; i < screens.Length; i++)
                    windows.Add(composition.CreateOverlay(screens[i].Bounds, scales[i], largeRadius, SmallRadiusDip * smallestScale));
                composition.Commit();
            }
            catch (Exception ex)
            {
                Trace.WriteLine(ex);
                DisposeOverlays();
                compositionFailed = true;
            }
        }

        private void PrepareFallback()
        {
            var screens = Forms.Screen.AllScreens;
            if (screens.Length == 0) return;
            largeRadius = DesktopRadius(screens);
            foreach (var screen in screens) windows.Add(new SpotlightWindow(screen.Bounds));
        }

        private static double DesktopRadius(Forms.Screen[] screens)
        {
            var desktop = screens[0].Bounds;
            foreach (var screen in screens) desktop = PixelRect.Union(desktop, screen.Bounds);
            return Math.Sqrt((double)desktop.Width * desktop.Width + (double)desktop.Height * desktop.Height);
        }

        internal void BeginDismiss()
        {
            dismissQueued = false;
            if (!active || closing) return;
            try { StartTransition(true, false); }
            catch (Exception ex) { Recover(ex); }
        }

        private void StartTransition(bool dismiss, bool fresh)
        {
            // Start sampling as soon as the first committed frame is presented.
            long now = Stopwatch.GetTimestamp();
            double from = fresh ? 0 : ProgressAt(now);
            double to = dismiss ? 0 : 1;
            double seconds = Math.Abs(to - from) * DurationSeconds;
            closing = dismiss;
            opacity = new SpotlightTransition(from, to, now, seconds);
            if (composition == null) return;

            double fromRadius = fresh ? largeRadius : radiusAnimation.ValueAt(now);
            radiusAnimation = new SpotlightTransition(fromRadius, RadiusAt(to), now, seconds);
            composition.AnimateRadius(radiusAnimation);
            composition.AnimateOpacity(opacity);
            composition.Commit();
        }

        private double ProgressAt(long time) { return opacity.ValueAt(time); }

        private double RadiusAt(double progress)
        {
            return largeRadius + (smallRadius - largeRadius) * progress;
        }

        private double FindSmallRadius(PixelPoint point)
        {
            foreach (var window in windows)
                if (window.MonitorBounds.Contains(point)) return SmallRadiusDip * window.Scale;
            return SmallRadiusDip;
        }

        private void MoveHardware(PixelPoint point)
        {
            foreach (SpotlightComposition.Overlay window in windows) window.Move(point);
        }

        private void Render(object sender, EventArgs args)
        {
            long now = Stopwatch.GetTimestamp();
            double progress = ProgressAt(now);
            if (closing && opacity.SecondsLeft(now) == 0)
            {
                StopRendering();
                if (composition != null)
                {
                    foreach (var window in windows) window.Hide();
                }
                else DisposeOverlays();
                return;
            }

            PixelPoint point = Forms.Cursor.Position;
            bool moved = point != lastPoint;
            try
            {
                if (composition != null)
                {
                    // DWM continues both animations independently. Only new cursor coordinates need a commit.
                    if (!moved) return;
                    MoveHardware(point);
                    double radius = FindSmallRadius(point);
                    if (radius != smallRadius)
                    {
                        smallRadius = radius;
                        radiusAnimation = new SpotlightTransition(radiusAnimation.ValueAt(now),
                            RadiusAt(opacity.To), now, opacity.SecondsLeft(now));
                        composition.AnimateRadius(radiusAnimation);
                    }
                    composition.Commit();
                }
                else
                {
                    if (!moved && progress == lastProgress) return;
                    if (moved) smallRadius = FindSmallRadius(point);
                    foreach (SpotlightWindow window in windows) window.Draw(point, RadiusAt(progress), progress);
                }
                lastPoint = point;
                lastProgress = progress;
            }
            catch (Exception ex) { Recover(ex); }
        }

        private void Recover(Exception ex)
        {
            Trace.WriteLine(ex);
            bool wasHardware = composition != null;
            bool wasClosing = closing;
            DisposeOverlays();
            if (wasHardware)
            {
                compositionFailed = true;
                if (!wasClosing) Preview();
                return;
            }

            var failed = Failed;
            if (failed != null) failed("无法显示鼠标聚光。");
        }

        private void StopRendering()
        {
            CompositionTarget.Rendering -= Render;
            active = false;
            closing = false;
            previewQueued = false;
            dismissQueued = false;
            triggerControlKey = 0;
            gesture.Reset();
        }

        private void DisposeOverlays()
        {
            StopRendering();
            foreach (var window in windows) window.Dispose();
            windows.Clear();
            if (composition == null) return;
            composition.Dispose();
            composition = null;
        }

        public void Dispose()
        {
            SetEnabled(false);
        }

        private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint thread);
        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);
    }

    internal sealed class ControlDoubleTap
    {
        private const int Control = 0x11, LeftControl = 0xA2, RightControl = 0xA3;
        private static readonly long TapInterval = Stopwatch.Frequency / 2;
        private int pressing;
        private int previous;
        private bool interrupted;
        private long pressTime;
        private long releaseTime;

        internal bool Update(int key, bool down, long now)
        {
            bool isControl = key == Control || key == LeftControl || key == RightControl;
            if (!isControl)
            {
                if (down)
                {
                    previous = 0;
                    if (pressing != 0) interrupted = true;
                }
                return false;
            }

            if (down)
            {
                if (pressing != 0)
                {
                    if (key != pressing) { interrupted = true; previous = 0; }
                    return false;
                }
                pressing = key;
                pressTime = now;
                interrupted = false;
                if (previous != key || now - releaseTime > TapInterval) return false;
                Reset();
                return true;
            }

            if (key != pressing) return false;
            pressing = 0;
            if (interrupted || now - pressTime > TapInterval)
            {
                previous = 0;
                return false;
            }


            previous = key;
            releaseTime = now;
            return false;
        }

        internal void Reset()
        {
            pressing = 0;
            previous = 0;
            interrupted = false;
        }
    }

    internal sealed class SpotlightWindow : Window, ISpotlightOverlay
    {
        private const int ExtendedStyle = -20, Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
        private readonly SpotlightDrawing drawing = new SpotlightDrawing();
        public PixelRect MonitorBounds { get; private set; }

        internal SpotlightWindow(PixelRect bounds)
        {
            MonitorBounds = bounds;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;
            Content = drawing;
            Left = bounds.Left;
            Top = bounds.Top;
            Width = bounds.Width;
            Height = bounds.Height;
        }

        public void Open()
        {
            var helper = new WindowInteropHelper(this);
            IntPtr handle = helper.EnsureHandle();
            SetWindowLong(handle, ExtendedStyle,
                GetWindowLong(handle, ExtendedStyle) | Transparent | ToolWindow | NoActivate);
            Show();
            if (!Native.SetWindowPos(handle, new IntPtr(-1), MonitorBounds.Left, MonitorBounds.Top,
                MonitorBounds.Width, MonitorBounds.Height, 0x0010))
                throw new InvalidOperationException("无法定位鼠标聚光层。");
        }

        public double Scale { get { return VisualTreeHelper.GetDpi(this).DpiScaleX; } }

        public void Draw(PixelPoint point, double radius, double progress)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double x = (point.X - MonitorBounds.Left) / dpi.DpiScaleX;
            double y = (point.Y - MonitorBounds.Top) / dpi.DpiScaleY;
            drawing.UpdateSpotlight(new Point(x, y), radius / dpi.DpiScaleX, radius / dpi.DpiScaleY, progress);
        }


        public void Dispose() { Close(); }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLong(IntPtr window, int index, int value);

        private sealed class SpotlightDrawing : FrameworkElement
        {
            private readonly SolidColorBrush dim = new SolidColorBrush(Colors.Black);
            private readonly SolidColorBrush insideDim = new SolidColorBrush(Colors.Black);
            private readonly SolidColorBrush light = new SolidColorBrush(Colors.White);
            private readonly RectangleGeometry screen = new RectangleGeometry();
            private readonly EllipseGeometry hole = new EllipseGeometry();
            private readonly GeometryGroup outside = new GeometryGroup { FillRule = FillRule.EvenOdd };
            private readonly DrawingVisual visual = new DrawingVisual();

            internal SpotlightDrawing()
            {
                ClipToBounds = true;
                IsHitTestVisible = false;
                outside.Children.Add(screen);
                outside.Children.Add(hole);
                AddVisualChild(visual);
                using (var context = visual.RenderOpen())
                {
                    context.DrawGeometry(dim, null, outside);
                    context.DrawGeometry(insideDim, null, hole);
                    context.DrawGeometry(light, null, hole);
                }
            }

            internal void UpdateSpotlight(Point point, double radiusX, double radiusY, double progress)
            {
                hole.Center = point;
                hole.RadiusX = radiusX;
                hole.RadiusY = radiusY;
                dim.Opacity = 0.74 * progress;
                insideDim.Opacity = Math.Min(0.30 * progress, 0.22 * (1 - progress));
                light.Opacity = SpotlightComposition.CircleLightAlpha / 255.0 * progress;
            }

            protected override int VisualChildrenCount { get { return 1; } }
            protected override Visual GetVisualChild(int index) { return visual; }

            protected override Size ArrangeOverride(Size size)
            {
                screen.Rect = new Rect(size);
                return size;
            }
        }
    }
}

