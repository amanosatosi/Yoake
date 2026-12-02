using System.Runtime.InteropServices;
using Yoake.Core.Subtitles;

namespace Yoake.Native;

public static partial class WindowsScreenColor
{
    public sealed record Sample(int X,int Y,IReadOnlyList<AssColor> Pixels)
    {
        public AssColor Center=>Pixels[24];
    }
    public static Sample SampleAtCursor(byte transparency)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        if(!GetCursorPos(out var point))throw new InvalidOperationException("Cannot locate screen cursor.");
        return SampleAt(point.X,point.Y,transparency);
    }
    public static Sample SampleAt(int screenX,int screenY,byte transparency)
    {
        using var capture=new CaptureSession();
        return capture.SampleAt(screenX,screenY,transparency);
    }

    // Aegisub-style desktop-to-bitmap blit. Reuse the small DIB and DC
    // throughout the gesture, with no per-pixel desktop reads.
    public sealed class CaptureSession : IDisposable
    {
        private nint _screen,_memory,_bitmap,_previous,_bits;
        public CaptureSession()
        {
            if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
            try
            {
                _screen=GetDC(0);
                if(_screen==0)throw new InvalidOperationException("Cannot sample screen.");
                _memory=CreateCompatibleDC(_screen);
                if(_memory==0)throw new InvalidOperationException("Cannot create sample DC.");
                var info=new BitmapInfo{Size=40,Width=7,Height=-7,Planes=1,BitCount=32};
                _bitmap=CreateDIBSection(_screen,in info,0,out _bits,0,0);
                if(_bitmap==0||_bits==0)throw new InvalidOperationException("Cannot create sample bitmap.");
                _previous=SelectObject(_memory,_bitmap);
                if(_previous==0||_previous==-1)throw new InvalidOperationException("Cannot select sample bitmap.");
            }
            catch{Dispose();throw;}
        }
        private readonly int[] _pixels=new int[49];
        public Sample SampleAtCursor(byte transparency)
        {
            if(!GetCursorPos(out var point))throw new InvalidOperationException("Cannot locate screen cursor.");
            return SampleAt(point.X,point.Y,transparency);
        }
        public Sample SampleAt(int x,int y,byte transparency)
        {
            ObjectDisposedException.ThrowIf(_bits==0,this);
            var monitor=MonitorFromPoint(new Point{X=x,Y=y},0);
            if(monitor==0)throw new InvalidOperationException("Screen pixel unavailable.");
            var info=new MonitorInfo{Size=40};
            if(!GetMonitorInfo(monitor,ref info))throw new InvalidOperationException("Cannot locate screen monitor.");
            var left=GetSystemMetrics(76);var top=GetSystemMetrics(77);
            var right=left+GetSystemMetrics(78);var bottom=top+GetSystemMetrics(79);
            var sx=Math.Max(x-3,left);var sy=Math.Max(y-3,top);
            var ex=Math.Min(x+4,right);var ey=Math.Min(y+4,bottom);
            if(ex<=sx||ey<=sy)throw new InvalidOperationException("Screen pixel unavailable.");
            if(ex-sx!=7||ey-sy!=7){Array.Clear(_pixels);Marshal.Copy(_pixels,0,_bits,49);}
            if(!BitBlt(_memory,sx-(x-3),sy-(y-3),ex-sx,ey-sy,_screen,sx,sy,0x00CC0020))
                throw new InvalidOperationException("Cannot capture screen neighborhood.");
            if(!GdiFlush())throw new InvalidOperationException("Cannot finish screen capture.");
            Marshal.Copy(_bits,_pixels,0,49);
            var pixels=new AssColor[49];
            for(var dy=-3;dy<=3;dy++)for(var dx=-3;dx<=3;dx++)
            {
                var index=(dy+3)*7+dx+3;
                var px=x+dx;var py=y+dy;
                var inCenter=px>=info.Monitor.Left&&px<info.Monitor.Right&&py>=info.Monitor.Top&&py<info.Monitor.Bottom;
                var available=inCenter||MonitorFromPoint(new Point{X=px,Y=py},0)!=0;
                var rgb=available?_pixels[index]:0;
                pixels[index]=new((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb,transparency);
            }
            return new(x,y,pixels);
        }
        public void Dispose()
        {
            if(_memory!=0&&_previous!=0&&_previous!=-1)SelectObject(_memory,_previous);
            if(_memory!=0)DeleteDC(_memory);
            if(_bitmap!=0)DeleteObject(_bitmap);
            if(_screen!=0)ReleaseDC(0,_screen);
            _screen=_memory=_bitmap=_previous=_bits=0;
        }
    }
    // Cursor coordinates and desktop DC pixels are physical screen coordinates,
    // including negative coordinates on monitors left/above the primary display.
    public static AssColor AtCursor(byte transparency)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        // The input overlay has closed. Wait for composition so its one-alpha
        // hit-test surface cannot contaminate the sampled desktop pixel.
        _=DwmFlush();
        if(!GetCursorPos(out var point))throw new InvalidOperationException("Cannot locate screen cursor.");
        var dc=GetDC(0);if(dc==0)throw new InvalidOperationException("Cannot sample screen.");
        try{var rgb=GetPixel(dc,point.X,point.Y);if(rgb==uint.MaxValue)throw new InvalidOperationException("Screen pixel unavailable.");return new((byte)rgb,(byte)(rgb>>8),(byte)(rgb>>16),transparency);}
        finally{ReleaseDC(0,dc);}
    }
    [LibraryImport("dwmapi.dll")] private static partial int DwmFlush();
    [StructLayout(LayoutKind.Sequential)] private struct Point{public int X,Y;}
    [LibraryImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out Point point);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint window,nint dc);
    [LibraryImport("gdi32.dll")] private static partial uint GetPixel(nint dc,int x,int y);
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        public uint Size;public int Width,Height;public ushort Planes,BitCount;
        public uint Compression,SizeImage;public int XPelsPerMeter,YPelsPerMeter;public uint ClrUsed,ClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo{public uint Size;public NativeRect Monitor,Work;public uint Flags;}
    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromPoint(Point point,uint flags);
    [LibraryImport("user32.dll",EntryPoint="GetMonitorInfoW")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint dc,in BitmapInfo info,uint usage,out nint bits,nint section,uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc,nint obj);
    [LibraryImport("gdi32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("gdi32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
    [LibraryImport("gdi32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool BitBlt(nint dst,int x,int y,int width,int height,nint src,int sx,int sy,uint rop);
    [LibraryImport("gdi32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static partial bool GdiFlush();
}
