using System.Runtime.InteropServices;
using Yoake.Core.Subtitles;

namespace Yoake.Native;

public sealed unsafe partial class MangetsuSubtitleRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct TrackPrefix
    {
        public int StyleCount, StyleCapacity, EventCount, EventCapacity;
        public nint Styles;
        public TrackEvent* Events;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackEvent
    {
        public long Start, Duration;
        public int ReadOrder, Layer, Style;
        public nint Name;
        public int MarginLeft, MarginRight, MarginVertical;
        public nint Effect, Text, RenderPrivate;
    }

    public AssPerspectiveLayout? GetPerspectiveLayout(string eventSuffix)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_track == 0) return null;
            var track = (TrackPrefix*)_track;
            if (track->EventCount <= 0 || track->Events == null) return null;
            var rectangle = stackalloc double[4];
            var corners = stackalloc double[8];
            try
            {
                for (var row = 0; ; row++)
                {
                    var result = PerspectiveNative.ass_get_perspective_layout(_renderer, row, out var index, rectangle, corners);
                    if (result < 0) return null;
                    if (result == 0 || index < 0 || index >= track->EventCount ||
                        Marshal.PtrToStringUTF8(track->Events[index].Text)?.EndsWith(eventSuffix, StringComparison.Ordinal) != true) continue;
                    var bounds = new AssBox(rectangle[0], rectangle[1], rectangle[2] - rectangle[0], rectangle[3] - rectangle[1]);
                    if (!(bounds.Width > 0 && bounds.Height > 0)) return null;
                    return new(bounds, [new(corners[0], corners[1]), new(corners[2], corners[3]),
                        new(corners[4], corners[5]), new(corners[6], corners[7])]);
                }
            }
            catch (EntryPointNotFoundException) { return null; }
        }
    }

    private static partial class PerspectiveNative
    {
        [LibraryImport("mangetsu.dll")]
        internal static partial int ass_get_perspective_layout(nint renderer, int entry, out int eventIndex, double* rectangle, double* corners);
    }
}
