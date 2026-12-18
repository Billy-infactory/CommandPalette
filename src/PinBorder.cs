using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace CommandPalette
{
    internal sealed class PinBorder : Forms.Form
    {
        private const int PreviousWindow = 3, ExtendedFrameBounds = 9, Cloaked = 14;
        private const uint NoSizeOrMove = 0x0003, NoZOrder = 0x0004, NoActivate = 0x0010;
        private const uint ShowWindow = 0x0040, HideWindow = 0x0080, NoOwnerZOrder = 0x0200;
        private readonly IntPtr target;
        private Rectangle bounds;
        private int stroke;
        private int diameter;
        private bool shown;

        internal PinBorder(IntPtr target)
        {
            this.target = target;
            FormBorderStyle = Forms.FormBorderStyle.None;
            ShowInTaskbar = false;
            AutoScaleMode = Forms.AutoScaleMode.None;
            SetLayeredWindowAttributes(Handle, 0, 255, 2);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override Forms.CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                // Keep mouse input flowing through the entire layered window.
                parameters.ExStyle |= 0x00000008 | 0x00000020 | 0x00000080 | 0x00080000 | 0x08000000;
                return parameters;
            }
        }

        internal void Follow(Color color)
        {
            Frame frame;
            int cloaked;
            if (!IsWindowVisible(target) || IsIconic(target) ||
                (DwmGetWindowAttribute(target, Cloaked, out cloaked, sizeof(int)) == 0 && cloaked != 0) ||
                (DwmGetWindowAttribute(target, ExtendedFrameBounds, out frame, Marshal.SizeOf(typeof(Frame))) != 0 &&
                    !GetWindowRect(target, out frame)))
            {
                HideBorder();
                return;
            }

            var next = Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom);
            int dpi = (int)GetDpiForWindow(target);
            int width = Math.Max(2, ((dpi == 0 ? 96 : dpi) * 3 + 48) / 96);
            if (next.Width <= 2 * width || next.Height <= 2 * width)
            {
                HideBorder();
                return;
            }

            int cornerPreference;
            bool rounded = !IsZoomed(target) &&
                DwmGetWindowAttribute(target, 33, out cornerPreference, sizeof(int)) == 0 && cornerPreference != 1;
            int corners = rounded ? Math.Min(width * 5, Math.Min(next.Width, next.Height)) : 0;
            if (BackColor != color) BackColor = color;
            if (next.Size != bounds.Size || stroke != width || diameter != corners)
            {
                UpdateRegion(next.Size, width, corners);
                stroke = width;
                diameter = corners;
            }

            var previous = GetWindow(target, PreviousWindow);
            // Insert immediately above the target so other topmost windows can cover both.
            bool inPlace = previous == Handle;
            if (!shown || next != bounds || !inPlace)
            {
                var insertAfter = previous == IntPtr.Zero ? new IntPtr(-1) : previous;
                uint flags = NoActivate | NoOwnerZOrder | ShowWindow;
                if (inPlace) flags |= NoZOrder;
                if (Native.SetWindowPos(Handle, insertAfter, next.X, next.Y, next.Width, next.Height, flags))
                {
                    bounds = next;
                    shown = true;
                }
            }
        }

        private void HideBorder()
        {
            if (!shown) return;
            Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                NoSizeOrMove | NoZOrder | NoActivate | NoOwnerZOrder | HideWindow);
            shown = false;
        }

        private void UpdateRegion(Size size, int width, int corners)
        {
            var outer = new Rectangle(Point.Empty, size);
            var inner = Rectangle.Inflate(outer, -width, -width);
            using (var outside = Outline(outer, corners))
            using (var inside = Outline(inner, Math.Max(0, corners - width * 2)))
            {
                var old = Region;
                var ring = new Region(outside);
                ring.Exclude(inside);
                Region = ring;
                if (old != null) old.Dispose();
            }
        }

        private static GraphicsPath Outline(Rectangle rectangle, int corners)
        {
            var path = new GraphicsPath();
            if (corners == 0) path.AddRectangle(rectangle);
            else
            {
                path.AddArc(rectangle.Left, rectangle.Top, corners, corners, 180, 90);
                path.AddArc(rectangle.Right - corners, rectangle.Top, corners, corners, 270, 90);
                path.AddArc(rectangle.Right - corners, rectangle.Bottom - corners, corners, corners, 0, 90);
                path.AddArc(rectangle.Left, rectangle.Bottom - corners, corners, corners, 90, 90);
                path.CloseFigure();
            }
            return path;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Frame { internal int Left, Top, Right, Bottom; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Frame value, int size);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out Frame frame);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, int relationship);
        [DllImport("user32.dll")]
        private static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte opacity, uint flags);
    }

    internal sealed class WindowsAccent
    {
        private object settings;
        private MethodInfo getColor;
        private object[] accent;
        private PropertyInfo red, green, blue;
        private DateTime nextRead = DateTime.MinValue;
        private Color current;

        internal WindowsAccent()
        {
            try
            {
                var settingsType = Type.GetType("Windows.UI.ViewManagement.UISettings, Windows.UI.ViewManagement, ContentType=WindowsRuntime");
                if (settingsType == null) return;
                settings = Activator.CreateInstance(settingsType);
                getColor = settingsType.GetMethod("GetColorValue");
                accent = new[] { Enum.Parse(getColor.GetParameters()[0].ParameterType, "Accent") };
                red = getColor.ReturnType.GetProperty("R");
                green = getColor.ReturnType.GetProperty("G");
                blue = getColor.ReturnType.GetProperty("B");
            }
            catch (Exception ex)
            {
                Trace.WriteLine(ex);
                settings = null;
            }
        }

        internal Color Current()
        {
            var now = DateTime.UtcNow;
            if (now < nextRead) return current;

            nextRead = now.AddMilliseconds(500);
            if (settings != null && red != null && green != null && blue != null)
            {
                try
                {
                    var value = getColor.Invoke(settings, accent);
                    current = Color.FromArgb((byte)red.GetValue(value), (byte)green.GetValue(value), (byte)blue.GetValue(value));
                    return current;
                }
                catch (TargetInvocationException ex) { Trace.WriteLine(ex); settings = null; }
            }

            uint fallback;
            bool opaque;
            current = DwmGetColorizationColor(out fallback, out opaque) == 0
                ? Color.FromArgb((int)(fallback >> 16 & 255), (int)(fallback >> 8 & 255), (int)(fallback & 255))
                : SystemColors.Highlight;
            return current;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetColorizationColor(out uint color, out bool opaque);
    }
}
