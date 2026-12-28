using System.Runtime.InteropServices;
using Yoake.Core.Subtitles;

namespace Yoake.Native;

public interface IScreenColorCapture : IDisposable
{
    WindowsScreenColor.Sample SampleAtCursor(byte transparency);
    WindowsScreenColor.Sample SampleAt(int x, int y, byte transparency);
}

public static partial class ScreenColorCapture
{
    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    public static IScreenColorCapture Create(Func<int, int, byte, WindowsScreenColor.Sample?>? fallbackSampler = null)
    {
        if (OperatingSystem.IsWindows())
            return new WindowsCaptureAdapter(new WindowsScreenColor.CaptureSession(), fallbackSampler);

        if (OperatingSystem.IsLinux())
        {
            var x11 = X11CaptureSession.TryOpen(fallbackSampler);
            if (x11 is not null) return x11;
            if (fallbackSampler is not null) return new FallbackCaptureSession(fallbackSampler);
            throw new InvalidOperationException("Desktop sampling requires X11 or an active video preview.");
        }

        if (OperatingSystem.IsMacOS())
            return new MacOsCaptureSession(fallbackSampler);

        if (fallbackSampler is not null)
            return new FallbackCaptureSession(fallbackSampler);

        throw new PlatformNotSupportedException("Screen color sampling is not supported on this platform.");
    }

    internal static WindowsScreenColor.Sample BuildSampleFromBgra(
        int centerX, int centerY, byte transparency, int width, int height,
        Func<int, int, (bool Available, byte R, byte G, byte B)> readPixel)
    {
        var pixels = new AssColor[49];
        for (var dy = -3; dy <= 3; dy++)
        {
            for (var dx = -3; dx <= 3; dx++)
            {
                var idx = (dy + 3) * 7 + (dx + 3);
                var px = centerX + dx;
                var py = centerY + dy;
                if (px >= 0 && px < width && py >= 0 && py < height)
                {
                    var (ok, r, g, b) = readPixel(px, py);
                    pixels[idx] = ok ? new AssColor(r, g, b, transparency) : new AssColor(0, 0, 0, transparency);
                }
                else
                {
                    pixels[idx] = new AssColor(0, 0, 0, transparency);
                }
            }
        }
        return new WindowsScreenColor.Sample(centerX, centerY, pixels);
    }

    private sealed class WindowsCaptureAdapter(
        WindowsScreenColor.CaptureSession inner,
        Func<int, int, byte, WindowsScreenColor.Sample?>? fallback) : IScreenColorCapture
    {
        public WindowsScreenColor.Sample SampleAtCursor(byte transparency) => inner.SampleAtCursor(transparency);
        public WindowsScreenColor.Sample SampleAt(int x, int y, byte transparency)
        {
            try { return inner.SampleAt(x, y, transparency); }
            catch when (fallback is not null)
            {
                return fallback(x, y, transparency) ?? throw new InvalidOperationException("Screen pixel unavailable.");
            }
        }
        public void Dispose() => inner.Dispose();
    }

    private sealed class FallbackCaptureSession(Func<int, int, byte, WindowsScreenColor.Sample?> fallback) : IScreenColorCapture
    {
        public WindowsScreenColor.Sample SampleAtCursor(byte transparency)
            => new(0, 0, Enumerable.Repeat(new AssColor(0, 0, 0, transparency), 49).ToArray());

        public WindowsScreenColor.Sample SampleAt(int x, int y, byte transparency)
            => fallback(x, y, transparency)
               ?? new WindowsScreenColor.Sample(x, y, Enumerable.Repeat(new AssColor(0, 0, 0, transparency), 49).ToArray());

        public void Dispose() { }
    }

    // Linux X11 desktop sampler via libX11.so.6 (ZPixmap 7x7 root-window read).
    // Falls back to the in-app video sampler on Wayland or when X11 display is unavailable.
    private sealed class X11CaptureSession : IScreenColorCapture
    {
        private const int ZPixmap = 2;
        private const ulong AllPlanes = ulong.MaxValue;
        private nint _display;
        private readonly nint _root;
        private readonly int _width, _height;
        private readonly Func<int, int, byte, WindowsScreenColor.Sample?>? _fallback;

        private X11CaptureSession(nint display, nint root, int width, int height, Func<int, int, byte, WindowsScreenColor.Sample?>? fallback)
        {
            _display = display; _root = root; _width = width; _height = height; _fallback = fallback;
        }

        public static X11CaptureSession? TryOpen(Func<int, int, byte, WindowsScreenColor.Sample?>? fallback)
        {
            try
            {
                var display = XOpenDisplay(0);
                if (display == 0) return null;
                var screen = XDefaultScreen(display);
                var root = XRootWindow(display, screen);
                var width = XDisplayWidth(display, screen);
                var height = XDisplayHeight(display, screen);
                if (root == 0 || width <= 0 || height <= 0)
                {
                    XCloseDisplay(display);
                    return null;
                }
                return new X11CaptureSession(display, root, width, height, fallback);
            }
            catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }
        }

        public WindowsScreenColor.Sample SampleAtCursor(byte transparency)
        {
            ObjectDisposedException.ThrowIf(_display == 0, this);
            if (XQueryPointer(_display, _root, out _, out _, out var rx, out var ry, out _, out _, out _) == 0)
                throw new InvalidOperationException("Cannot locate X11 cursor.");
            return SampleAt(rx, ry, transparency);
        }

        public WindowsScreenColor.Sample SampleAt(int x, int y, byte transparency)
        {
            ObjectDisposedException.ThrowIf(_display == 0, this);
            if (_fallback?.Invoke(x, y, transparency) is { } inApp)
                return inApp;

            var sx = Math.Clamp(x - 3, 0, Math.Max(0, _width - 1));
            var sy = Math.Clamp(y - 3, 0, Math.Max(0, _height - 1));
            var ex = Math.Clamp(x + 4, sx, _width);
            var ey = Math.Clamp(y + 4, sy, _height);
            var w = ex - sx;
            var h = ey - sy;
            if (w <= 0 || h <= 0)
                return new WindowsScreenColor.Sample(x, y, Enumerable.Repeat(new AssColor(0, 0, 0, transparency), 49).ToArray());

            var imgPtr = XGetImage(_display, _root, sx, sy, (uint)w, (uint)h, AllPlanes, ZPixmap);
            if (imgPtr == 0)
                return new WindowsScreenColor.Sample(x, y, Enumerable.Repeat(new AssColor(0, 0, 0, transparency), 49).ToArray());

            try
            {
                var img = Marshal.PtrToStructure<XImageHeader>(imgPtr);
                var rMask = img.RedMask == 0 ? 0x00FF0000UL : img.RedMask;
                var gMask = img.GreenMask == 0 ? 0x0000FF00UL : img.GreenMask;
                var bMask = img.BlueMask == 0 ? 0x000000FFUL : img.BlueMask;
                var rShift = MaskShift(rMask);
                var gShift = MaskShift(gMask);
                var bShift = MaskShift(bMask);

                return BuildSampleFromBgra(x, y, transparency, _width, _height, (px, py) =>
                {
                    if (px < sx || px >= ex || py < sy || py >= ey) return (false, 0, 0, 0);
                    var pixel = XGetPixel(imgPtr, px - sx, py - sy);
                    var r = (byte)((pixel & rMask) >> rShift);
                    var g = (byte)((pixel & gMask) >> gShift);
                    var b = (byte)((pixel & bMask) >> bShift);
                    return (true, r, g, b);
                });
            }
            finally
            {
                XDestroyImage(imgPtr);
            }
        }

        private static int MaskShift(ulong mask)
        {
            var shift = 0;
            while (mask != 0 && (mask & 1) == 0) { mask >>= 1; shift++; }
            return shift;
        }

        public void Dispose()
        {
            if (_display != 0)
            {
                XCloseDisplay(_display);
                _display = 0;
            }
        }
    }

    // macOS CoreGraphics desktop sampler (CGDisplayCreateImageForRect) with in-app fallback.
    private sealed class MacOsCaptureSession(Func<int, int, byte, WindowsScreenColor.Sample?>? fallback) : IScreenColorCapture
    {
        public WindowsScreenColor.Sample SampleAtCursor(byte transparency)
        {
            var ev = CGEventCreate(0);
            if (ev == 0) return SampleAt(0, 0, transparency);
            try
            {
                var loc = CGEventGetLocation(ev);
                return SampleAt((int)Math.Round(loc.X), (int)Math.Round(loc.Y), transparency);
            }
            finally { CFRelease(ev); }
        }

        public WindowsScreenColor.Sample SampleAt(int x, int y, byte transparency)
        {
            if (fallback?.Invoke(x, y, transparency) is { } inApp)
                return inApp;

            var rect = new CGRect { X = x - 3, Y = y - 3, Width = 7, Height = 7 };
            var cgImage = CGDisplayCreateImageForRect(CGMainDisplayID(), rect);
            if (cgImage == 0)
                return new WindowsScreenColor.Sample(x, y, Enumerable.Repeat(new AssColor(0, 0, 0, transparency), 49).ToArray());

            try
            {
                var w = (int)CGImageGetWidth(cgImage);
                var h = (int)CGImageGetHeight(cgImage);
                var stride = (int)CGImageGetBytesPerRow(cgImage);
                var provider = CGImageGetDataProvider(cgImage);
                if (provider == 0 || w <= 0 || h <= 0)
                    return new WindowsScreenColor.Sample(x, y, Enumerable.Repeat(new AssColor(0, 0, 0, transparency), 49).ToArray());

                var data = CGDataProviderCopyData(provider);
                if (data == 0)
                    return new WindowsScreenColor.Sample(x, y, Enumerable.Repeat(new AssColor(0, 0, 0, transparency), 49).ToArray());

                try
                {
                    var ptr = CFDataGetBytePtr(data);
                    var len = (int)CFDataGetLength(data);
                    var pixels = new AssColor[49];
                    for (var dy = 0; dy < 7; dy++)
                    {
                        for (var dx = 0; dx < 7; dx++)
                        {
                            var sx = Math.Clamp(dx * w / 7, 0, w - 1);
                            var sy = Math.Clamp(dy * h / 7, 0, h - 1);
                            var off = sy * stride + sx * 4;
                            if (off + 2 < len)
                            {
                                var b = Marshal.ReadByte(ptr, off);
                                var g = Marshal.ReadByte(ptr, off + 1);
                                var r = Marshal.ReadByte(ptr, off + 2);
                                pixels[dy * 7 + dx] = new AssColor(r, g, b, transparency);
                            }
                            else
                            {
                                pixels[dy * 7 + dx] = new AssColor(0, 0, 0, transparency);
                            }
                        }
                    }
                    return new WindowsScreenColor.Sample(x, y, pixels);
                }
                finally { CFRelease(data); }
            }
            finally { CGImageRelease(cgImage); }
        }

        public void Dispose() { }
    }

    // X11 native interop
    [StructLayout(LayoutKind.Sequential)]
    private struct XImageHeader
    {
        public int Width, Height, XOffset, Format;
        public nint Data;
        public int ByteOrder, BitmapUnit, BitmapBitOrder, BitmapPad, Depth, BytesPerLine, BitsPerPixel;
        public ulong RedMask, GreenMask, BlueMask;
    }

    [LibraryImport("libX11.so.6")] private static partial nint XOpenDisplay(nint displayName);
    [LibraryImport("libX11.so.6")] private static partial int XCloseDisplay(nint display);
    [LibraryImport("libX11.so.6")] private static partial int XDefaultScreen(nint display);
    [LibraryImport("libX11.so.6")] private static partial nint XRootWindow(nint display, int screen);
    [LibraryImport("libX11.so.6")] private static partial int XDisplayWidth(nint display, int screen);
    [LibraryImport("libX11.so.6")] private static partial int XDisplayHeight(nint display, int screen);
    [LibraryImport("libX11.so.6")] private static partial int XQueryPointer(nint display, nint window, out nint rootReturn, out nint childReturn, out int rootX, out int rootY, out int winX, out int winY, out uint maskReturn);
    [LibraryImport("libX11.so.6")] private static partial nint XGetImage(nint display, nint drawable, int x, int y, uint width, uint height, ulong planeMask, int format);
    [LibraryImport("libX11.so.6")] private static partial ulong XGetPixel(nint ximage, int x, int y);
    [LibraryImport("libX11.so.6")] private static partial int XDestroyImage(nint ximage);

    // macOS CoreGraphics native interop
    [StructLayout(LayoutKind.Sequential)] private struct CGPoint { public double X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct CGRect { public double X, Y, Width, Height; }
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [LibraryImport(CoreGraphics)] private static partial uint CGMainDisplayID();
    [LibraryImport(CoreGraphics)] private static partial nint CGEventCreate(nint source);
    [LibraryImport(CoreGraphics)] private static partial CGPoint CGEventGetLocation(nint eventRef);
    [LibraryImport(CoreGraphics)] private static partial nint CGDisplayCreateImageForRect(uint display, CGRect rect);
    [LibraryImport(CoreGraphics)] private static partial nuint CGImageGetWidth(nint image);
    [LibraryImport(CoreGraphics)] private static partial nuint CGImageGetHeight(nint image);
    [LibraryImport(CoreGraphics)] private static partial nuint CGImageGetBytesPerRow(nint image);
    [LibraryImport(CoreGraphics)] private static partial nint CGImageGetDataProvider(nint image);
    [LibraryImport(CoreGraphics)] private static partial nint CGDataProviderCopyData(nint provider);
    [LibraryImport(CoreGraphics)] private static partial void CGImageRelease(nint image);
    [LibraryImport(CoreFoundation)] private static partial nint CFDataGetBytePtr(nint data);
    [LibraryImport(CoreFoundation)] private static partial nint CFDataGetLength(nint data);
    [LibraryImport(CoreFoundation)] private static partial void CFRelease(nint cf);
}
