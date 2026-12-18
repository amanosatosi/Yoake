using System.Runtime.InteropServices;
using Yoake.Core.Media;

namespace Yoake.Native;

public enum MotionModel { Position, PositionRotation, PositionScale, PositionScaleRotation }

// The provider owns the native ABI. The editor only sees managed frames and samples.
public static partial class OpenCvMotionTracker
{
    private static volatile bool _nativeUnavailable;
    public static bool IsUsingFallback => _nativeUnavailable;

    [StructLayout(LayoutKind.Sequential)]
    private struct Marker { public double X, Y, Size, SearchSize, Rotation; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Result { public Marker Marker; public double Confidence; public int State; }

    public static unsafe TrackingPoint Track(DecodedVideoFrame from, DecodedVideoFrame to, TrackingRegion region,
        TrackingPoint previous, int frame, MotionModel model, double threshold, CancellationToken token, bool normalize = true)
    {
        token.ThrowIfCancellationRequested();
        if (from.Width != to.Width || from.Height != to.Height || from.Stride < from.Width * 4 || to.Stride < to.Width * 4 ||
            from.Pixels.LongLength < (long)from.Stride * from.Height || to.Pixels.LongLength < (long)to.Stride * to.Height)
            throw new ArgumentException("Invalid or mismatched tracking frames.");

        var allowScale = model is MotionModel.PositionScale or MotionModel.PositionScaleRotation;
        var allowRotation = model is MotionModel.PositionRotation or MotionModel.PositionScaleRotation;
        var maxSize = Math.Min(TrackingRegion.MaxPatternSize, Math.Min(from.Width, from.Height));
        var size = allowScale ? Math.Clamp(region.Width * previous.Scale, TrackingRegion.MinPatternSize, maxSize) : region.Width;
        var searchSize = Math.Max(region.SearchWidth, size);
        var rotation = allowRotation ? previous.Rotation : region.Rotation;

        if (!_nativeUnavailable)
        {
            var marker = new Marker { X = previous.X, Y = previous.Y, Size = size, SearchSize = searchSize, Rotation = rotation };
            Result result;
            try
            {
                fixed (byte* source = from.Pixels, destination = to.Pixels)
                {
                    if (TrackNative(source, from.Stride, destination, to.Stride, from.Width, from.Height, &marker, &marker,
                        frame, (int)model, threshold, normalize ? 1 : 0, 1, &result) == 0)
                        throw new InvalidOperationException("OpenCV could not process the tracking frame.");
                }
                token.ThrowIfCancellationRequested();
                var state = Enum.IsDefined((MotionTrackState)result.State) ? (MotionTrackState)result.State : MotionTrackState.Lost;
                var confidence = state == MotionTrackState.Lost ? Math.Min(result.Confidence, 0) : Math.Clamp(result.Confidence, 0, 1);
                var nextScale = allowScale ? Math.Clamp(result.Marker.Size / Math.Max(1d, region.Width), .1, 10) : 1d;
                var nextRotation = allowRotation ? result.Marker.Rotation : region.Rotation;
                return new(frame, result.Marker.X, result.Marker.Y, confidence, nextScale, nextRotation, state);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                _nativeUnavailable = true;
            }
        }

        // Native OpenCV bridge unavailable on this host; fall back to managed NCC tracker.
        var clampedWidth = Math.Clamp((int)Math.Round(size), TrackingRegion.MinPatternSize, maxSize);
        var clampedSearch = Math.Clamp((int)Math.Round(searchSize), clampedWidth, TrackingRegion.MaxSearchSize);
        var fallbackRegion = new TrackingRegion(
            Math.Clamp(previous.X, clampedWidth / 2d, from.Width - clampedWidth / 2d),
            Math.Clamp(previous.Y, clampedWidth / 2d, from.Height - clampedWidth / 2d),
            clampedWidth, clampedWidth, clampedSearch, clampedSearch, rotation);
        var tracker = new MotionPatternTracker(from.Pixels, from.Width, from.Height, from.Stride, fallbackRegion);
        return tracker.Track(to.Pixels, to.Width, to.Height, to.Stride, previous, frame, token, threshold);
    }

    [LibraryImport("yoake-motion.dll", EntryPoint = "yoake_motion_track")]
    private static unsafe partial int TrackNative(byte* from, int fromPitch, byte* to, int toPitch, int width, int height,
        Marker* pattern, Marker* search, int frame, int mode, double threshold, int normalize, int prepass, Result* result);
}
