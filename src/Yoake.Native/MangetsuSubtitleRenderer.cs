using System.Runtime.InteropServices;
using System.Text;
using Yoake.Core.Media;
using Yoake.Core.Subtitles;

namespace Yoake.Native;

public sealed unsafe partial class MangetsuSubtitleRenderer : IDisposable
{
    private const int FontProviderAutodetect = 1;

    private readonly object _gate = new();
    private nint _library;
    private nint _renderer;
    private nint _track;
    private int _width;
    private int _height;
    private byte[] _alphaScratch = [];
    private bool _disposed;
    private readonly byte[]? _referenceFont;
    private string _fontSource;

    public MangetsuSubtitleRenderer(string assText, int width, int height, byte[]? referenceFont = null, string? fontSource = null)
    {
        _referenceFont = referenceFont;
        _fontSource = fontSource ?? AssDocument.ExtractFontSections(assText);
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));

        _library = Native.ass_library_init();
        if (_library == 0)
            throw new InvalidOperationException("Mangetsu ass_library_init failed.");

        try
        {
            // Explicit reference faces are registered before font selection.
            // Existing editor callers do not use this optional diagnostic input.
            if(referenceFont is {Length:>0})
            {
                fixed(byte* font=referenceFont)
                    Native.ass_add_font(_library,"diagnostic.ttf",font,referenceFont.Length);
            }
            if (_fontSource.Length > 0)
            {
                foreach (var attachment in AssDocument.Parse(_fontSource).GetAttachments())
                {
                    if (attachment.Kind != AssAttachmentKind.Font || attachment.Error is not null) continue;
                    var data = attachment.Decode();
                    if (data.Length == 0) continue;
                    fixed (byte* font = data)
                        Native.ass_add_font(_library, attachment.Name, font, data.Length);
                }
            }
            _renderer = Native.ass_renderer_init(_library);
            if (_renderer == 0)
                throw new InvalidOperationException("Mangetsu ass_renderer_init failed.");

            ConfigureSize(width, height);
            Native.ass_set_fonts(_renderer, 0, 0, FontProviderAutodetect, 0, 0);
            ReplaceTrackLocked(assText);
        }
        catch
        {
            CleanupLocked();
            throw;
        }
    }

    public void UpdateTrack(string assText, string? fontSource = null)
    {
        ArgumentNullException.ThrowIfNull(assText);
        lock (_gate)
        {
            ThrowIfDisposed();
            var fonts = fontSource ?? AssDocument.ExtractFontSections(assText);
            if (fonts.Equals(_fontSource, StringComparison.Ordinal))
            {
                ReplaceTrackLocked(assText);
                return;
            }

            // Mangetsu caches embedded fonts in its selector for the lifetime
            // of the renderer. Stage a fresh library before retiring the old one
            // so attachment removal/undo never leaks a stale private face.
            using var replacement = new MangetsuSubtitleRenderer(assText, _width, _height, _referenceFont, fonts);
            (_library, replacement._library) = (replacement._library, _library);
            (_renderer, replacement._renderer) = (replacement._renderer, _renderer);
            (_track, replacement._track) = (replacement._track, _track);
            _fontSource = fonts;
        }
    }

    public void Composite(DecodedVideoFrame frame, double seconds, bool opaquePreview = false)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_gate)
        {
            ThrowIfDisposed();
            ArgumentNullException.ThrowIfNull(frame.Pixels);
            if (frame.Width <= 0 || frame.Height <= 0)
                throw new ArgumentException("Video frame dimensions must be positive.", nameof(frame));
            var rowBytes = checked(frame.Width * 4);
            var pixelCount = checked(frame.Width * frame.Height);
            if (frame.Stride < rowBytes || frame.Pixels.LongLength < (long)(frame.Height - 1) * frame.Stride + rowBytes)
                throw new ArgumentException("Video frame buffer/stride does not contain the BGRA rows.", nameof(frame));
            if (_track == 0)
                return;
            if (frame.Width != _width || frame.Height != _height)
                ConfigureSize(frame.Width, frame.Height);

            var timestamp = (long)Math.Round(Math.Max(0, seconds) * 1000);
            var changed = 0;
            var images = Native.ass_render_frame_rgba(_renderer, _track, timestamp, &changed);
            if (images == 0)
                return;

            try
            {
                // Video presentation uses an explicitly opaque bitmap. Unlike
                // exported frames it has no alpha contract, so avoid two full
                // frame passes. The native compositor produces the same RGB.
                if (opaquePreview)
                {
                    fixed (byte* destination = frame.Pixels)
                        if (Native.ass_composite_images_bgra(images, destination, frame.Width, frame.Height, frame.Stride) != 0)
                            throw new InvalidOperationException("Mangetsu failed to composite subtitles into the video frame.");
                    return;
                }
                // Mangetsu composites RGB but writes zero to destination alpha
                // throughout each RGBA tile, including transparent source pixels.
                // Preserve the host frame's alpha exactly, as mpv's BGRA host does.
                // Grow only when needed; the renderer lock also owns this scratch.
                if (_alphaScratch.Length < pixelCount)
                    _alphaScratch = new byte[pixelCount];
                fixed (byte* destination = frame.Pixels)
                {
                    var alphaIndex = 0;
                    for (var y = 0; y < frame.Height; y++)
                    {
                        var row = destination + y * frame.Stride;
                        for (var x = 0; x < frame.Width; x++)
                            _alphaScratch[alphaIndex++] = row[x * 4 + 3];
                    }
                    try
                    {
                        if (Native.ass_composite_images_bgra(
                            images,
                            destination,
                            frame.Width,
                            frame.Height,
                            frame.Stride) != 0)
                        {
                            throw new InvalidOperationException("Mangetsu failed to composite subtitles into the video frame.");
                        }
                    }
                    finally
                    {
                        // Restore even on a reported compositor failure. RGB and
                        // row padding remain entirely under the native compositor.
                        alphaIndex = 0;
                        for (var y = 0; y < frame.Height; y++)
                        {
                            var row = destination + y * frame.Stride;
                            for (var x = 0; x < frame.Width; x++)
                                row[x * 4 + 3] = _alphaScratch[alphaIndex++];
                        }
                    }
                }
            }
            finally
            {
                Native.ass_free_images_rgba(images);
            }
        }
    }

    /// <summary>Source-resolution, straight BGRA subtitle layer with actual rendered coverage.</summary>
    public DecodedVideoFrame RenderSubtitles(int width, int height, double seconds)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (width != _width || height != _height) ConfigureSize(width, height);
            var stride = checked(width * 4); var pixels = new byte[checked(stride * height)];
            var changed = 0;
            var images = Native.ass_render_frame_rgba(_renderer, _track, (long)Math.Round(Math.Max(0, seconds) * 1000), &changed);
            try
            {
                if (images == 0) return new(width, height, stride, pixels);
                fixed (byte* destination = pixels)
                {
                    // Native RGB composition over black yields premultiplied RGB.
                    // Its destination-alpha behavior is unsuitable for transparent
                    // exports, so reconstruct coverage in native image order.
                    if (Native.ass_composite_images_bgra(images, destination, width, height, stride) != 0)
                        throw new InvalidOperationException("Mangetsu failed to render the subtitle layer.");
                    for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 0;
                    for (var image = (ImageRgba*)images; image != null; image = image->Next)
                    {
                        var left = Math.Max(0, image->X); var right = Math.Min(width, (long)image->X + image->Width);
                        var top = Math.Max(0, image->Y); var bottom = Math.Min(height, (long)image->Y + image->Height);
                        for (var y = top; y < bottom; y++)
                        {
                            var count = checked((int)Math.Max(0, right - left) * 4);
                            if (count == 0) continue;
                            var source = image->Rgba + (y - image->Y) * image->Stride + (left - image->X) * 4;
                            SubtitleAlpha.AccumulateRow(new ReadOnlySpan<byte>(source, count), pixels.AsSpan(y * stride + left * 4, count));
                        }
                    }
                }
                SubtitleAlpha.UnpremultiplyBgra(pixels);
                return new(width, height, stride, pixels);
            }
            finally { Native.ass_free_images_rgba(images); }
        }
    }

    // ASS_ImageRGBA prefix from pinned libassmod's libass/ass.h. Native pointers
    // are confined to this provider boundary, for export and provider verification.
    [StructLayout(LayoutKind.Sequential)]
    private struct ImageRgba
    {
        public int Width, Height, Stride;
        public byte* Rgba;
        public int X, Y, Type;
        public ImageRgba* Next;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            CleanupLocked();
        }
    }

    private void ConfigureSize(int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        Native.ass_set_storage_size(_renderer, width, height);
        Native.ass_set_frame_size(_renderer, width, height);
        _width = width;
        _height = height;
    }

    private void ReplaceTrackLocked(string assText)
    {
        var bytes = Encoding.UTF8.GetBytes(assText);
        nint replacement;
        fixed (byte* buffer = bytes)
        {
            replacement = Native.ass_read_memory(_library, buffer, (nuint)bytes.Length, "UTF-8");
        }
        if (replacement == 0)
            throw new InvalidOperationException("Mangetsu could not parse the active ASS document.");

        if (_track != 0)
            Native.ass_free_track(_track);
        _track = replacement;
    }

    private void CleanupLocked()
    {
        _alphaScratch = [];
        if (_track != 0)
        {
            Native.ass_free_track(_track);
            _track = 0;
        }
        if (_renderer != 0)
        {
            Native.ass_renderer_done(_renderer);
            _renderer = 0;
        }
        if (_library != 0)
        {
            Native.ass_library_done(_library);
            _library = 0;
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private static partial class Native
    {
        private const string Library = "mangetsu.dll";

        [LibraryImport(Library, EntryPoint = "ass_library_init")]
        internal static partial nint ass_library_init();

        [LibraryImport(Library, EntryPoint = "ass_library_done")]
        internal static partial void ass_library_done(nint library);

        [LibraryImport(Library, EntryPoint = "ass_add_font", StringMarshalling = StringMarshalling.Utf8)]
        internal static partial void ass_add_font(nint library, string name, byte* data, int size);

        [LibraryImport(Library, EntryPoint = "ass_renderer_init")]
        internal static partial nint ass_renderer_init(nint library);

        [LibraryImport(Library, EntryPoint = "ass_renderer_done")]
        internal static partial void ass_renderer_done(nint renderer);

        [LibraryImport(Library, EntryPoint = "ass_set_storage_size")]
        internal static partial void ass_set_storage_size(nint renderer, int width, int height);

        [LibraryImport(Library, EntryPoint = "ass_set_frame_size")]
        internal static partial void ass_set_frame_size(nint renderer, int width, int height);

        [LibraryImport(Library, EntryPoint = "ass_set_fonts")]
        internal static partial void ass_set_fonts(
            nint renderer,
            nint defaultFont,
            nint defaultFamily,
            int fontProvider,
            nint config,
            int update);

        [LibraryImport(Library, EntryPoint = "ass_read_memory", StringMarshalling = StringMarshalling.Utf8)]
        internal static partial nint ass_read_memory(nint library, byte* buffer, nuint size, string codepage);

        [LibraryImport(Library, EntryPoint = "ass_free_track")]
        internal static partial void ass_free_track(nint track);

        [LibraryImport(Library, EntryPoint = "ass_render_frame_rgba")]
        internal static partial nint ass_render_frame_rgba(nint renderer, nint track, long now, int* detectChange);

        [LibraryImport(Library, EntryPoint = "ass_composite_images_bgra")]
        internal static partial int ass_composite_images_bgra(
            nint images,
            byte* destination,
            int width,
            int height,
            int stride);

        [LibraryImport(Library, EntryPoint = "ass_free_images_rgba")]
        internal static partial void ass_free_images_rgba(nint images);
    }
}
