using System.Text.Json;
using System.Text.Json.Serialization;
using Yoake.Core.Media;

namespace Yoake.Core.Settings;

// Local UI state is deliberately separate from authored ASS and preferences.
// Coordinates are desktop pixels, while window sizes are DIPs.
public sealed record WindowPlacement(double Width, double Height, int? X = null, int? Y = null, bool Maximized = false)
{
    public WindowPlacement Normalize() => this with
    {
        Width = double.IsFinite(Width) && Width >= 100 ? Math.Min(Width, 10000) : 1440,
        Height = double.IsFinite(Height) && Height >= 100 ? Math.Min(Height, 10000) : 900,
        X = X is >= -100000 and <= 100000 && Y is >= -100000 and <= 100000 ? X : null,
        Y = X is >= -100000 and <= 100000 && Y is >= -100000 and <= 100000 ? Y : null
    };
}

public sealed record WorkspacePaneState(double? SubtitleHeight = null, double? MediaHeight = null, double? VideoWidth = null)
{
    public WorkspacePaneState Normalize() => new(Size(SubtitleHeight), Size(MediaHeight), Size(VideoWidth));
    private static double? Size(double? n) => n is {} value && double.IsFinite(value) && value >= 100 ? Math.Min(value, 5000) : null;
}

public sealed record DocumentViewState(string Path, long FileStamp, int ActiveRow, int ScrollRow,
    int Caret, int SelectionStart, int SelectionEnd, int? VideoFrame, double? VideoZoom, VideoAspect? Aspect,
    double ContentZoom, double PanX, double PanY, bool Detached, double AudioStart, double AudioSpan)
{
    public DocumentViewState Normalize() => this with
    {
        ActiveRow = Math.Max(0, ActiveRow), ScrollRow = Math.Max(0, ScrollRow),
        Caret = Math.Max(0, Caret), SelectionStart = Math.Max(0, SelectionStart), SelectionEnd = Math.Max(0, SelectionEnd),
        VideoFrame = VideoFrame is >= 0 ? VideoFrame : null,
        VideoZoom = VideoZoom is {} z && double.IsFinite(z) && z > 0 ? Math.Clamp(z, .125, 10) : null,
        Aspect = Aspect is {} a && Enum.IsDefined(a.Kind) && double.IsFinite(a.Custom) && a.Custom is >= .5 and <= 5 ? a : null,
        ContentZoom = double.IsFinite(ContentZoom) ? Math.Clamp(ContentZoom, .125, 10) : 1,
        PanX = Bounded(PanX), PanY = Bounded(PanY),
        AudioStart = double.IsFinite(AudioStart) ? Math.Clamp(AudioStart, 0, 1e9) : 0,
        AudioSpan = double.IsFinite(AudioSpan) && AudioSpan > 0 ? Math.Clamp(AudioSpan, .02, 3600) : 20
    };
    private static double Bounded(double n) => double.IsFinite(n) ? Math.Clamp(n, -100000, 100000) : 0;
    public static long Stamp(string path)
    {
        try { var file = new FileInfo(path); return file.Exists ? file.LastWriteTimeUtc.Ticks : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return 0; }
    }
}

public sealed record WorkspacePersistence
{
    public WindowPlacement? MainWindow { get; init; }
    public WindowPlacement? DetachedVideo { get; init; }
    public WorkspacePaneState Panes { get; init; } = new();
    public bool TimingByFrames { get; init; }
    public string[] OpenTabs { get; init; } = [];
    public string? ActiveTab { get; init; }
    public DocumentViewState[] Documents { get; init; } = [];

    public WorkspacePersistence Normalize()
    {
        static bool ValidPath(string? p)
        {
            if (string.IsNullOrWhiteSpace(p) || p.Length > 32767) return false;
            try { return System.IO.Path.IsPathFullyQualified(p) && p.IndexOf('\0') < 0; }
            catch (ArgumentException) { return false; }
        }
        var tabs = (OpenTabs ?? []).Where(ValidPath).Distinct(StringComparer.OrdinalIgnoreCase).Take(64).ToArray();
        return this with
        {
            MainWindow = MainWindow?.Normalize(), DetachedVideo = DetachedVideo?.Normalize(),
            Panes = (Panes ?? new()).Normalize(), OpenTabs = tabs,
            ActiveTab = tabs.FirstOrDefault(p => string.Equals(p,ActiveTab,StringComparison.OrdinalIgnoreCase)),
            Documents = (Documents ?? []).Where(d => d is not null && ValidPath(d.Path) && d.FileStamp > 0)
                .DistinctBy(d => d.Path, StringComparer.OrdinalIgnoreCase).Take(128).Select(d => d.Normalize()).ToArray()
        };
    }

    public DocumentViewState? Find(string path)
    {
        var stamp = DocumentViewState.Stamp(path);
        return stamp == 0 ? null : Documents.FirstOrDefault(d => d.FileStamp == stamp &&
            string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase));
    }

    public WorkspacePersistence Remember(DocumentViewState view) => (this with
    {
        Documents = new[] { view }.Concat(Documents.Where(d => !string.Equals(d.Path,view.Path,StringComparison.OrdinalIgnoreCase)))
            .Take(128).ToArray()
    }).Normalize();
}

public sealed class WorkspacePersistenceStore(string path)
{
    public WorkspacePersistence Load(Action<Exception>? report = null)
    {
        try
        {
            if (!File.Exists(path)) return new();
            using var input = File.OpenRead(path);
            if (input.Length > 4 * 1024 * 1024) throw new IOException("Workspace state exceeds the size limit.");
            return (JsonSerializer.Deserialize(input, WorkspacePersistenceJsonContext.Default.WorkspacePersistence) ?? new()).Normalize();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { report?.Invoke(error); return new(); }
    }

    public void Save(WorkspacePersistence state)
    {
        var destination = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temporary))
                JsonSerializer.Serialize(stream, state.Normalize(), WorkspacePersistenceJsonContext.Default.WorkspacePersistence);
            File.Move(temporary, destination, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(WorkspacePersistence))]
internal partial class WorkspacePersistenceJsonContext : JsonSerializerContext { }
