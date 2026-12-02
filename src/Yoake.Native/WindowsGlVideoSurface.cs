using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Yoake.Core.Media;
using Yoake.Core.Subtitles;

namespace Yoake.Native;

// Experimental Win32/WGL video canvas. All calls and window messages belong
// to its owning UI thread; no Avalonia rendering or frame decoding on motion.
public sealed unsafe partial class WindowsGlVideoSurface : IDisposable
{
    private const string ClassName = "Yoake.Experimental.WglVideo";
    private static readonly Dictionary<nint, WindowsGlVideoSurface> Instances = [];
    private static bool _registered;
    private nint _window, _dc, _gl;
    private uint _texture, _font;
    private int _textureWidth, _textureHeight, _glyphWidth = 8, _glyphHeight = 14;
    private bool _hasFrame, _inside, _tracking, _shift;
    private int _x, _y;
    private VideoPresentation _area;
    private double _scriptWidth = 384, _scriptHeight = 288;
    public nint Handle => _window;
    public event Action<AssPoint?>? PointerPosition;
    public event Action<AssPoint>? DoubleClick;
    public event Action<Exception>? Failed;

    public WindowsGlVideoSurface(nint parent)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        RegisterWindowClass();
        try
        {
            _window = CreateWindowEx(0, ClassName, "", 0x40000000 | 0x04000000, 0, 0, 1, 1, parent, 0, GetModuleHandle(null), 0);
            if (_window == 0) throw new InvalidOperationException("Cannot create native video child window.");
            _dc = GetDC(_window);
            var pfd = new PixelFormatDescriptor { Size = 40, Version = 1, Flags = 0x25, ColorBits = 32, AlphaBits = 8 };
            var format = ChoosePixelFormat(_dc, in pfd);
            if (_dc == 0 || format == 0 || DescribePixelFormat(_dc, format, 40, out var actual) == 0 ||
                (actual.Flags & 0x40) != 0 && (actual.Flags & 0x1000) == 0 ||
                !SetPixelFormat(_dc, format, in pfd))
                throw new InvalidOperationException("No accelerated double-buffered WGL pixel format.");
            _gl = wglCreateContext(_dc);
            if (_gl == 0) throw new InvalidOperationException("Cannot create WGL context.");
            var previousDc = wglGetCurrentDC(); var previousGl = wglGetCurrentContext();
            MakeCurrent();
            try
            {
                glGenTextures(1, out _texture);
                glBindTexture(0x0DE1, _texture);
                glTexParameteri(0x0DE1, 0x2801, 0x2601);
                glTexParameteri(0x0DE1, 0x2800, 0x2601);
                glTexParameteri(0x0DE1, 0x2802, 0x812F);
                glTexParameteri(0x0DE1, 0x2803, 0x812F);
                glDisable(0x0BD0); // GL_DITHER
                glClearColor(0, 0, 0, 1);
                _font = glGenLists(95);
                var oldFont = SelectObject(_dc, GetStockObject(11)); // ANSI_FIXED_FONT
                try
                {
                    if (_font != 0 && !wglUseFontBitmaps(_dc, 32, 95, _font))
                    { glDeleteLists(_font, 95); _font = 0; }
                    if (GetTextExtentPoint32(_dc, "0", 1, out var size))
                    { _glyphWidth = size.X; _glyphHeight = size.Y; }
                }
                finally { if (oldFont != 0 && oldFont != -1) SelectObject(_dc, oldFont); }
                CheckGl("initialize native video");
            }
            finally { wglMakeCurrent(previousDc, previousGl); }
            Instances.Add(_window, this);
        }
        catch { Dispose(); throw; }
    }

    private static void RegisterWindowClass()
    {
        if (_registered) return;
        fixed (char* name = ClassName)
        {
            var wc = new WindowClass
            {
                Style = 0x20 | 0x08, // CS_OWNDC | CS_DBLCLKS
                WindowProc = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint>)&WindowProc,
                Instance = GetModuleHandle(null), ClassName = (nint)name
            };
            if (RegisterClass(in wc) == 0)
                throw new InvalidOperationException("Cannot register native video window class.");
        }
        _registered = true;
    }

    public void SetViewport(VideoPresentation pixels, double scriptWidth, double scriptHeight)
    {
        _area = pixels; _scriptWidth = scriptWidth; _scriptHeight = scriptHeight;
    }

    // The frame is copied into a GL texture only when the published video
    // changes. The bitmap lock need not survive this synchronous call.
    public void Upload(nint pixels, int width, int height, int rowBytes)
    {
        if (pixels == 0 || width <= 0 || height <= 0 || rowBytes < width * 4 || rowBytes % 4 != 0)
            throw new ArgumentException("Invalid BGRA video frame.");
        var previousDc = wglGetCurrentDC(); var previousGl = wglGetCurrentContext();
        MakeCurrent();
        try
        {
            glBindTexture(0x0DE1, _texture);
            glPixelStorei(0x0CF2, rowBytes / 4);
            try
            {
                if (_textureWidth != width || _textureHeight != height)
                {
                    glTexImage2D(0x0DE1, 0, 0x8058, width, height, 0, 0x80E1, 0x1401, 0);
                    CheckGl("allocate video texture");
                    _textureWidth = width; _textureHeight = height;
                }
                glTexSubImage2D(0x0DE1, 0, 0, 0, width, height, 0x80E1, 0x1401, pixels);
                CheckGl("upload video texture");
                _hasFrame = true;
            }
            finally { glPixelStorei(0x0CF2, 0); }
        }
        finally { wglMakeCurrent(previousDc, previousGl); }
    }

    public void Clear() { _hasFrame = false; _inside = false; }
    public void Redraw()
    {
        if (_gl == 0 || !GetClientRect(_window, out var rect) || rect.Right <= 0 || rect.Bottom <= 0) return;
        int width = rect.Right, height = rect.Bottom;
        var previousDc = wglGetCurrentDC(); var previousGl = wglGetCurrentContext();
        MakeCurrent();
        try
        {
            glViewport(0, 0, width, height);
            glDisable(0x0C11); // GL_SCISSOR_TEST
            glClear(0x4000);
            glMatrixMode(0x1701); glLoadIdentity(); glOrtho(0, width, height, 0, -1, 1);
            glMatrixMode(0x1700); glLoadIdentity();
            if (_hasFrame && _area.Width > 0 && _area.Height > 0)
            {
                float l = (float)_area.X, t = (float)_area.Y, r = (float)(_area.X + _area.Width), b = (float)(_area.Y + _area.Height);
                glEnable(0x0DE1);
                glBindTexture(0x0DE1, _texture); glColor3f(1, 1, 1);
                glBegin(7); // GL_QUADS; top-down BGRA source
                glTexCoord2f(0, 0); glVertex2f(l, t);
                glTexCoord2f(1, 0); glVertex2f(r, t);
                glTexCoord2f(1, 1); glVertex2f(r, b);
                glTexCoord2f(0, 1); glVertex2f(l, b);
                glEnd(); glDisable(0x0DE1);
                if (_inside && _area.Contains(_x, _y))
                {
                    int x0 = Math.Clamp((int)Math.Ceiling(l), 0, width), x1 = Math.Clamp((int)Math.Floor(r), 0, width);
                    int y0 = Math.Clamp((int)Math.Ceiling(t), 0, height), y1 = Math.Clamp((int)Math.Floor(b), 0, height);
                    glEnable(0x0C11); glScissor(x0, height - y1, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
                    // Same framebuffer logic operation as Aegisub's wxGLCanvas.
                    glEnable(0x0BF2); glLogicOp(0x150A); // GL_COLOR_LOGIC_OP, GL_INVERT
                    glLineWidth(1);
                    glBegin(1);
                    glVertex2f(l, _y + .5f); glVertex2f(r, _y + .5f);
                    glVertex2f(_x + .5f, t); glVertex2f(_x + .5f, b);
                    glEnd(); glDisable(0x0BF2);
                    var p = ScriptPoint();
                    if (_shift) p = new(_scriptWidth - p.X, _scriptHeight - p.Y);
                    var label = FormattableString.Invariant($"{p.X:0.##}, {p.Y:0.##}");
                    float tx = _x > (x0 + x1) / 2 ? _x - label.Length * _glyphWidth - 4 : _x + 4;
                    float ty = _y > (y0 + y1) / 2 ? _y - 4 : _y + _glyphHeight + 3;
                    tx = Math.Clamp(tx, x0, Math.Max(x0, x1 - label.Length * _glyphWidth));
                    ty = Math.Clamp(ty, Math.Min(y1, y0 + _glyphHeight), y1);
                    DrawText(label, tx + 1, ty + 1, 0);
                    DrawText(label, tx, ty, 1);
                    glDisable(0x0C11);
                }
            }
            if (!SwapBuffers(_dc)) throw new InvalidOperationException("Native video buffer presentation failed.");
        }
        finally { wglMakeCurrent(previousDc, previousGl); }
    }
    private AssPoint ScriptPoint() => _area.ToScript(_x, _y, _scriptWidth, _scriptHeight);
    private void DrawText(string text, float x, float y, float color)
    {
        if (_font == 0) return;
        byte* bytes = stackalloc byte[text.Length];
        for (var i = 0; i < text.Length; i++) bytes[i] = (byte)text[i];
        glColor3f(color, color, color); glRasterPos2f(x, y);
        glListBase(_font - 32); glCallLists(text.Length, 0x1401, (nint)bytes);
    }
    private void MakeCurrent()
    {
        if (!wglMakeCurrent(_dc, _gl)) throw new InvalidOperationException("Cannot activate WGL video context.");
    }
    private static void CheckGl(string operation)
    {
        uint error = glGetError();
        if (error != 0) throw new InvalidOperationException($"OpenGL {operation}: 0x{error:X}");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WindowProc(nint hwnd, uint message, nuint wParam, nint lParam)
    {
        if (!Instances.TryGetValue(hwnd, out var surface)) return DefWindowProc(hwnd, message, wParam, lParam);
        try
        {
            switch (message)
            {
                case 0x000F: // WM_PAINT
                    ValidateRect(hwnd, 0); surface.Redraw(); return 0;
                case 0x0014: return 1; // no background erase flicker
                case 0x0005: surface.Redraw(); break;
                case 0x0020: // WM_SETCURSOR
                    if ((ushort)lParam == 1) { SetCursor(0); return 1; }
                    break;
                case 0x0200: // WM_MOUSEMOVE
                    surface._x = (short)(long)lParam;
                    surface._y = (short)((long)lParam >> 16);
                    surface._shift = (wParam & 4) != 0;
                    surface._inside = true;
                    if (!surface._tracking)
                    {
                        var tracking = new MouseTracking { Size = (uint)sizeof(MouseTracking), Flags = 2, Window = hwnd };
                        surface._tracking = TrackMouseEvent(ref tracking);
                    }
                    surface.Redraw();
                    surface.PointerPosition?.Invoke(surface._area.Contains(surface._x, surface._y) ? surface.ScriptPoint() : null);
                    return 0;
                case 0x02A3: // WM_MOUSELEAVE
                    surface._tracking = surface._inside = false;
                    surface.Redraw(); surface.PointerPosition?.Invoke(null); return 0;
                case 0x0203: // WM_LBUTTONDBLCLK
                    surface._x = (short)(long)lParam; surface._y = (short)((long)lParam >> 16);
                    if (surface._area.Contains(surface._x, surface._y)) surface.DoubleClick?.Invoke(surface.ScriptPoint());
                    return 0;
            }
        }
        catch (Exception ex)
        {
            // Never let an exception escape the unmanaged callback.
            try { surface.Failed?.Invoke(ex); } catch { }
        }
        return DefWindowProc(hwnd, message, wParam, lParam);
    }
    public void Dispose()
    {
        if (_window != 0) Instances.Remove(_window);
        if (_gl != 0)
        {
            if (wglGetCurrentContext() == _gl) wglMakeCurrent(0, 0);
            // Deleting the context releases its private textures and lists.
            wglDeleteContext(_gl); _gl = 0;
        }
        if (_dc != 0) { ReleaseDC(_window, _dc); _dc = 0; }
        if (_window != 0) { DestroyWindow(_window); _window = 0; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct WindowClass
    {
        public uint Style; public nint WindowProc; public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background, MenuName, ClassName;
    }
    [StructLayout(LayoutKind.Sequential)] private struct PixelFormatDescriptor
    {
        public ushort Size, Version; public uint Flags;
        public byte PixelType, ColorBits, RedBits, RedShift, GreenBits, GreenShift, BlueBits, BlueShift, AlphaBits, AlphaShift;
        public byte AccumBits, AccumRedBits, AccumGreenBits, AccumBlueBits, AccumAlphaBits, DepthBits, StencilBits, AuxBuffers, LayerType, Reserved;
        public uint LayerMask, VisibleMask, DamageMask;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeSize { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseTracking { public uint Size, Flags; public nint Window; public uint HoverTime; }
    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetModuleHandle(string? name);
    [LibraryImport("user32.dll", EntryPoint = "RegisterClassW")] private static partial ushort RegisterClass(in WindowClass wc);
    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")] private static partial nint DefWindowProc(nint hwnd, uint message, nuint wParam, nint lParam);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint dc);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(nint hwnd, out NativeRect rect);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ValidateRect(nint hwnd, nint rect);
    [LibraryImport("user32.dll")] private static partial nint SetCursor(nint cursor);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TrackMouseEvent(ref MouseTracking tracking);
    [LibraryImport("gdi32.dll")] private static partial int ChoosePixelFormat(nint dc, in PixelFormatDescriptor pfd);
    [LibraryImport("gdi32.dll")] private static partial int DescribePixelFormat(nint dc, int format, uint bytes, out PixelFormatDescriptor pfd);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetPixelFormat(nint dc, int format, in PixelFormatDescriptor pfd);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SwapBuffers(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint obj);
    [LibraryImport("gdi32.dll")] private static partial nint GetStockObject(int obj);
    [LibraryImport("gdi32.dll", EntryPoint = "GetTextExtentPoint32W", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetTextExtentPoint32(nint dc, string text, int count, out NativeSize size);
    [LibraryImport("opengl32.dll")] private static partial nint wglCreateContext(nint dc);
    [LibraryImport("opengl32.dll")] private static partial nint wglGetCurrentDC();
    [LibraryImport("opengl32.dll")] private static partial nint wglGetCurrentContext();
    [LibraryImport("opengl32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool wglMakeCurrent(nint dc, nint context);
    [LibraryImport("opengl32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool wglDeleteContext(nint context);
    [LibraryImport("opengl32.dll", EntryPoint = "wglUseFontBitmapsW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool wglUseFontBitmaps(nint dc, uint first, uint count, uint list);
    [LibraryImport("opengl32.dll")] private static partial void glGenTextures(int count, out uint texture);
    [LibraryImport("opengl32.dll")] private static partial void glBindTexture(uint target, uint texture);
    [LibraryImport("opengl32.dll")] private static partial void glTexParameteri(uint target, uint pname, int param);
    [LibraryImport("opengl32.dll")] private static partial void glTexImage2D(uint target, int level, int internalFormat, int width, int height, int border, uint format, uint type, nint pixels);
    [LibraryImport("opengl32.dll")] private static partial void glTexSubImage2D(uint target, int level, int x, int y, int width, int height, uint format, uint type, nint pixels);
    [LibraryImport("opengl32.dll")] private static partial void glPixelStorei(uint pname, int param);
    [LibraryImport("opengl32.dll")] private static partial uint glGetError();
    [LibraryImport("opengl32.dll")] private static partial void glClearColor(float r, float g, float b, float a);
    [LibraryImport("opengl32.dll")] private static partial void glClear(uint mask);
    [LibraryImport("opengl32.dll")] private static partial void glViewport(int x, int y, int w, int h);
    [LibraryImport("opengl32.dll")] private static partial void glMatrixMode(uint mode);
    [LibraryImport("opengl32.dll")] private static partial void glLoadIdentity();
    [LibraryImport("opengl32.dll")] private static partial void glOrtho(double l, double r, double b, double t, double near, double far);
    [LibraryImport("opengl32.dll")] private static partial void glEnable(uint cap);
    [LibraryImport("opengl32.dll")] private static partial void glDisable(uint cap);
    [LibraryImport("opengl32.dll")] private static partial void glColor3f(float r, float g, float b);
    [LibraryImport("opengl32.dll")] private static partial void glBegin(uint mode);
    [LibraryImport("opengl32.dll")] private static partial void glEnd();
    [LibraryImport("opengl32.dll")] private static partial void glTexCoord2f(float s, float t);
    [LibraryImport("opengl32.dll")] private static partial void glVertex2f(float x, float y);
    [LibraryImport("opengl32.dll")] private static partial void glLogicOp(uint op);
    [LibraryImport("opengl32.dll")] private static partial void glLineWidth(float width);
    [LibraryImport("opengl32.dll")] private static partial void glScissor(int x, int y, int w, int h);
    [LibraryImport("opengl32.dll")] private static partial uint glGenLists(int range);
    [LibraryImport("opengl32.dll")] private static partial void glDeleteLists(uint list, int range);
    [LibraryImport("opengl32.dll")] private static partial void glListBase(uint list);
    [LibraryImport("opengl32.dll")] private static partial void glCallLists(int count, uint type, nint lists);
    [LibraryImport("opengl32.dll")] private static partial void glRasterPos2f(float x, float y);
}
