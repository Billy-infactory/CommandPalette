using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace CommandPalette
{
    // One immutable circle texture and one dim pixel are shared by every monitor.
    // DirectComposition scales and blends the visuals without uploading full-screen frames.
    internal sealed class SpotlightComposition : IDisposable
    {
        internal const int CircleLightAlpha = 34;
        private const int TextureSize = 512;
        private const float TextureRadius = 252f;
        private IntPtr device, dim, circle, zoom, effect;
        private readonly SimpleMethod commit;

        internal SpotlightComposition()
        {
            IntPtr d3d = IntPtr.Zero, context = IntPtr.Zero, dxgi = IntPtr.Zero;
            try
            {
                int level;
                Check(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out d3d, out level, out context));
                var dxgiId = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
                Check(Marshal.QueryInterface(d3d, ref dxgiId, out dxgi));
                var compositionId = new Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3");
                Check(DCompositionCreateDevice(dxgi, ref compositionId, out device));
                commit = Method<SimpleMethod>(device, 3);
                Check(Method<CreateMethod>(device, 13)(device, out zoom));
                Check(Method<CreateMethod>(device, 23)(device, out effect));
                Check(Method<FloatMethod>(effect, 4)(effect, 0));
                dim = CreateSurface(context, 1, new[] { unchecked((int)0xBD000000) });
                circle = CreateSurface(context, TextureSize, CreateCircle());
            }
            catch
            {
                Dispose();
                throw;
            }
            finally
            {
                Release(ref dxgi);
                Release(ref context);
                Release(ref d3d);
            }
        }

        private static int[] CreateCircle()
        {
            var pixels = new int[TextureSize * TextureSize];
            double center = TextureSize / 2.0;
            double radius = TextureRadius;
            for (int y = 0; y < TextureSize; y++)
            {
                double dy = y + 0.5 - center;
                for (int x = 0; x < TextureSize; x++)
                {
                    double dx = x + 0.5 - center;
                    double distance = Math.Sqrt(dx * dx + dy * dy) - radius;
                    double outside = Math.Max(0, Math.Min(1, distance + 0.5));
                    int shade = (int)Math.Round(CircleLightAlpha * (1 - outside));
                    int alpha = (int)Math.Round(189 * outside) + shade;
                    pixels[y * TextureSize + x] = alpha << 24 | shade << 16 | shade << 8 | shade;
                }
            }
            return pixels;
        }

        private IntPtr CreateSurface(IntPtr context, uint size, int[] pixels)
        {
            IntPtr surface = IntPtr.Zero, drawing = IntPtr.Zero, texture = IntPtr.Zero;
            try
            {
                Check(Method<CreateSurfaceMethod>(device, 8)(device, size, size, 87, 1, out surface));
                var textureId = new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C"); // ID3D11Texture2D
                var surfaceId = new Guid("CAFCB56C-6AC3-4889-BF47-9E23BBD260EC"); // IDXGISurface
                Point offset;
                Check(Method<BeginDrawMethod>(surface, 3)(surface, IntPtr.Zero, ref surfaceId, out drawing, out offset));
                try
                {
                    Check(Marshal.QueryInterface(drawing, ref textureId, out texture));
                    var area = new TextureBox { Left = offset.X, Top = offset.Y, Right = offset.X + (int)size,
                        Bottom = offset.Y + (int)size, Back = 1 };
                    Method<UploadMethod>(context, 48)(context, texture, 0, ref area, pixels, size * 4, 0);
                }
                finally { Check(Method<SimpleMethod>(surface, 4)(surface)); } // IDCompositionSurface::EndDraw
                return surface;
            }
            catch
            {
                Release(ref surface);
                throw;
            }
            finally { Release(ref texture); Release(ref drawing); }
        }

        internal void Commit() { Check(commit(device)); }

        internal Overlay CreateOverlay(Rectangle bounds, double scale, double desktopRadius, double smallestRadius)
        {
            // The dim tiles still cover the desktop when the spot shrinks to its minimum size.
            float extent = (float)Math.Ceiling(desktopRadius * TextureRadius / smallestRadius) + TextureSize;
            return new Overlay(this, bounds, scale, extent);
        }

        internal static double MonitorScale(Rectangle bounds)
        {
            uint dpiX, dpiY;
            int result = Native.GetDpiForMonitor(Native.MonitorFromPoint(bounds.Location, 2), 0, out dpiX, out dpiY);
            return result == 0 && dpiX > 0 ? dpiX / 96.0 : 1;
        }

        internal void AnimateRadius(SpotlightTransition transition)
        {
            float endScale = (float)(transition.To / TextureRadius);
            if (transition.Duration == 0)
            {
                Check(Method<FloatMethod>(zoom, 4)(zoom, endScale));
                Check(Method<FloatMethod>(zoom, 6)(zoom, endScale));
                return;
            }

            IntPtr animation = CreateAnimation(transition, TextureRadius);
            try
            {
                Check(Method<PointerMethod>(zoom, 3)(zoom, animation));
                Check(Method<PointerMethod>(zoom, 5)(zoom, animation));
            }
            finally { Release(ref animation); }
        }

        internal void AnimateOpacity(SpotlightTransition transition)
        {
            if (transition.Duration == 0)
            {
                Check(Method<FloatMethod>(effect, 4)(effect, (float)transition.To));
                return;
            }
            IntPtr animation = CreateAnimation(transition, 1);
            try { Check(Method<PointerMethod>(effect, 3)(effect, animation)); }
            finally { Release(ref animation); }
        }

        private IntPtr CreateAnimation(SpotlightTransition transition, double units)
        {
            IntPtr animation = IntPtr.Zero;
            try
            {
                Check(Method<CreateMethod>(device, 25)(device, out animation));
                Check(Method<BeginTimeMethod>(animation, 4)(animation, transition.Start));
                double duration = transition.Duration;
                double inverseTime = 1 / duration;
                double change = (transition.To - transition.From) / units;
                // Expand the same 1 - (1 - t)^3 curve used by SpotlightTransition.ValueAt.
                Check(Method<AddCubicMethod>(animation, 5)(animation, 0, (float)(transition.From / units),
                    (float)(3 * change * inverseTime), (float)(-3 * change * inverseTime * inverseTime),
                    (float)(change * inverseTime * inverseTime * inverseTime)));
                Check(Method<EndAnimationMethod>(animation, 8)(animation, duration, (float)(transition.To / units)));
                return animation;
            }
            catch
            {
                Release(ref animation);
                throw;
            }
        }

        public void Dispose()
        {
            Release(ref effect);
            Release(ref zoom);
            Release(ref circle);
            Release(ref dim);
            Release(ref device);
        }

        internal sealed class Overlay : ISpotlightOverlay
        {
            private const uint ShowWithoutActivation = 0x0050;
            private const int HardBitmapBounds = 1;
            private const int LinearSampling = 1;
            private const int MultiplyOpacity = 1;
            private readonly HwndSource host;
            private IntPtr target, root, position;
            private readonly FloatMethod setX, setY;

            internal Overlay(SpotlightComposition composition, Rectangle bounds, double scale, float extent)
            {
                MonitorBounds = bounds;
                Scale = scale;

                // Popup + disabled, with no redirection bitmap. The visuals are owned by DWM.
                host = new HwndSource(new HwndSourceParameters("CommandPalette Spotlight")
                {
                    PositionX = bounds.Left, PositionY = bounds.Top, Width = bounds.Width, Height = bounds.Height,
                    WindowStyle = unchecked((int)0x88000000),
                    ExtendedWindowStyle = 0x08000000 | 0x00200000 | 0x00000080 | 0x00000020
                });
                host.AddHook(PassThrough);
                IntPtr mask = IntPtr.Zero;
                try
                {
                    IntPtr device = composition.device;
                    Check(Method<CreateTargetMethod>(device, 6)(device, host.Handle, 1, out target));
                    Check(Method<CreateMethod>(device, 7)(device, out root));
                    var clip = new ClipBounds { Right = bounds.Width, Bottom = bounds.Height };
                    Check(Method<ClipMethod>(root, 14)(root, ref clip));
                    Check(Method<IntMethod>(root, 12)(root, HardBitmapBounds)); // Hard tile boundaries, with antialiasing inside the circle texture.
                    UseMultiplyOpacity(root);
                    Check(Method<PointerMethod>(root, 10)(root, composition.effect));

                    Check(Method<CreateMethod>(device, 7)(device, out position));
                    setX = Method<FloatMethod>(position, 4);
                    setY = Method<FloatMethod>(position, 6);
                    AddVisual(root, position);

                    Check(Method<CreateMethod>(device, 7)(device, out mask));
                    Check(Method<PointerMethod>(mask, 7)(mask, composition.zoom));
                    AddVisual(position, mask);

                    // Butt the four dim tiles up to the texture. Their transforms never change.
                    float half = TextureSize / 2f;
                    AddTile(device, mask, composition.dim, -extent, -extent, 2 * extent, extent - half);
                    AddTile(device, mask, composition.dim, -extent, half, 2 * extent, extent - half);
                    AddTile(device, mask, composition.dim, -extent, -half, extent - half, TextureSize);
                    AddTile(device, mask, composition.dim, half, -half, extent - half, TextureSize);
                    AddTile(device, mask, composition.circle, -half, -half, 1, 1, LinearSampling);
                    Check(Method<PointerMethod>(target, 3)(target, root));
                }
                catch
                {
                    Dispose();
                    throw;
                }
                finally { Release(ref mask); }
            }

            public Rectangle MonitorBounds { get; private set; }
            public double Scale { get; private set; }

            public void Open()
            {
                var bounds = MonitorBounds;
                if (!Native.SetWindowPos(host.Handle, new IntPtr(-1), bounds.Left, bounds.Top, bounds.Width, bounds.Height, ShowWithoutActivation))
                    throw new InvalidOperationException("无法定位加速鼠标聚光层。");
            }

            public void Hide() { ShowWindow(host.Handle, 0); }

            internal void Move(Point point)
            {
                Check(setX(position, point.X - MonitorBounds.Left));
                Check(setY(position, point.Y - MonitorBounds.Top));
            }

            private static void UseMultiplyOpacity(IntPtr visual)
            {
                // These tiles do not overlap, so no intermediate full-screen opacity layer is needed.
                var visual2Id = new Guid("E8DE1639-4331-4B26-BC5F-6A321D347A85");
                IntPtr visual2;
                if (Marshal.QueryInterface(visual, ref visual2Id, out visual2) < 0) return;
                try { Check(Method<IntMethod>(visual2, 20)(visual2, MultiplyOpacity)); }
                finally { Release(ref visual2); }
            }

            private static void AddVisual(IntPtr parent, IntPtr child)
            {
                Check(Method<AddVisualMethod>(parent, 16)(parent, child, 1, IntPtr.Zero));
            }

            private static void AddTile(IntPtr device, IntPtr parent, IntPtr surface, float x, float y, float scaleX, float scaleY, int sampling = 0)
            {
                IntPtr visual = IntPtr.Zero;
                try
                {
                    Check(Method<CreateMethod>(device, 7)(device, out visual));
                    var matrix = new Transform { X = x, Y = y, ScaleX = scaleX, ScaleY = scaleY };
                    Check(Method<MatrixMethod>(visual, 8)(visual, ref matrix));
                    Check(Method<IntMethod>(visual, 11)(visual, sampling));
                    Check(Method<PointerMethod>(visual, 15)(visual, surface));
                    AddVisual(parent, visual);
                }
                finally { Release(ref visual); }
            }

            private static IntPtr PassThrough(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                if (message != 0x0084) return IntPtr.Zero; // WM_NCHITTEST
                handled = true;
                return new IntPtr(-1); // HTTRANSPARENT
            }

            public void Dispose()
            {
                Release(ref position);
                Release(ref root);
                Release(ref target);
                host.Dispose();
            }
        }

        private static void Check(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result); }

        private static void Release(ref IntPtr pointer)
        {
            if (pointer == IntPtr.Zero) return;
            Marshal.Release(pointer);
            pointer = IntPtr.Zero;
        }

        // Slots follow the COM declarations in dcomp.h and d3d11.h.
        private static T Method<T>(IntPtr pointer, int slot) where T : class
        {
            var table = Marshal.ReadIntPtr(pointer);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, slot * IntPtr.Size), typeof(T));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Transform
        {
            internal float ScaleX, M12, M21, ScaleY, X, Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ClipBounds
        {
            internal float Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TextureBox
        {
            internal int Left, Top, Front, Right, Bottom, Back;
        }


        private delegate int SimpleMethod(IntPtr self);
        private delegate int CreateMethod(IntPtr self, out IntPtr item);
        private delegate int PointerMethod(IntPtr self, IntPtr item);
        private delegate int MatrixMethod(IntPtr self, ref Transform matrix);
        private delegate int ClipMethod(IntPtr self, ref ClipBounds clip);
        private delegate int IntMethod(IntPtr self, int value);
        private delegate int BeginTimeMethod(IntPtr self, long timestamp);
        private delegate int AddCubicMethod(IntPtr self, double offset, float constant, float linear, float quadratic, float cubic);
        private delegate int EndAnimationMethod(IntPtr self, double offset, float value);
        private delegate int FloatMethod(IntPtr self, float value);
        private delegate int CreateTargetMethod(IntPtr self, IntPtr window, int topmost, out IntPtr target);
        private delegate int AddVisualMethod(IntPtr self, IntPtr visual, int above, IntPtr reference);
        private delegate int CreateSurfaceMethod(IntPtr self, uint width, uint height, int format, int alpha, out IntPtr surface);
        private delegate int BeginDrawMethod(IntPtr self, IntPtr region, ref Guid iid, out IntPtr texture, out Point offset);
        private delegate void UploadMethod(IntPtr self, IntPtr resource, uint subresource, ref TextureBox box,
            [In] int[] data, uint rowPitch, uint depthPitch);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("d3d11.dll")]
        private static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags,
            IntPtr levels, uint levelCount, uint sdkVersion, out IntPtr device, out int level, out IntPtr context);

        [DllImport("dcomp.dll")]
        private static extern int DCompositionCreateDevice(IntPtr dxgiDevice, ref Guid iid, out IntPtr device);
    }

    internal struct SpotlightTransition
    {
        internal readonly double From, To, Duration;
        internal readonly long Start;

        internal SpotlightTransition(double from, double to, long start, double seconds)
        {
            From = from;
            To = to;
            Start = start;
            Duration = seconds < 0.001 ? 0 : seconds;
        }

        internal double SecondsLeft(long time)
        {
            double elapsed = Math.Max(0, time - Start) / (double)Stopwatch.Frequency;
            return Math.Max(0, Duration - elapsed);
        }

        internal double ValueAt(long time)
        {
            double remaining = SecondsLeft(time);
            if (remaining == 0) return To;
            double t = remaining / Duration;
            return To + (From - To) * t * t * t;
        }
    }

    internal interface ISpotlightOverlay : IDisposable
    {
        Rectangle MonitorBounds { get; }
        double Scale { get; }
        void Open();
        void Hide();
    }
}

