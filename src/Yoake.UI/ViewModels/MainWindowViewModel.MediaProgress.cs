using System.Collections.Concurrent;
using System.Diagnostics;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Worker callbacks only replace a tiny immutable snapshot. The window polls
    // at 10 Hz while a request exists; no Dispatcher work per indexed packet.
    private sealed record MediaLoadSnapshot(string Stage, double? Percent);
    private sealed class MediaLoadOperation(Guid document, CancellationTokenSource cancellation, string file)
    {
        public Guid Document { get; } = document;
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public string File { get; } = file;
        public long Started { get; } = Stopwatch.GetTimestamp();
        private MediaLoadSnapshot _snapshot = new("Opening media", null);
        public MediaLoadSnapshot Snapshot => Volatile.Read(ref _snapshot);
        public void Report(string stage, double? percent) =>
            Volatile.Write(ref _snapshot, new(stage, percent));
    }
    private sealed record MediaLoadDisplay(MediaLoadOperation Operation, MediaLoadSnapshot Snapshot, bool Cancelling);
    private readonly ConcurrentDictionary<CancellationTokenSource, MediaLoadOperation> _mediaLoadOperations = new();
    private MediaLoadDisplay? _mediaLoadDisplay;
    public bool MediaLoadingActive => !_mediaLoadOperations.IsEmpty;
    public bool MediaLoadingVisible => _mediaLoadDisplay is not null;
    public string MediaLoadingStage => _mediaLoadDisplay is { } d ? d.Cancelling ? "Cancelling…" : d.Snapshot.Stage : "";
    public string MediaLoadingFile => _mediaLoadDisplay?.Operation.File ?? "";
    public bool MediaLoadingIndeterminate => _mediaLoadDisplay?.Snapshot.Percent is null;
    public double MediaLoadingPercent => _mediaLoadDisplay?.Snapshot.Percent ?? 0;
    public bool MediaLoadingCanCancel => _mediaLoadDisplay is { Cancelling: false };
    public string MediaLoadingDetail => _mediaLoadDisplay is { } d
        ? d.Cancelling ? "Waiting for the decoder to stop…" : d.Snapshot.Percent is { } percent ? $"{percent:0}%" : "Working…"
        : "";

    private MediaLoadOperation BeginMediaLoading(Guid document, CancellationTokenSource cancellation, string file)
    {
        var operation = new MediaLoadOperation(document, cancellation, file);
        _mediaLoadOperations[cancellation] = operation;
        OnPropertyChanged(nameof(MediaLoadingActive));
        RefreshMediaLoadingProgress();
        return operation;
    }
    private void EndMediaLoading(CancellationTokenSource cancellation)
    {
        if (!_mediaLoadOperations.TryRemove(cancellation, out _)) return;
        RefreshMediaLoadingProgress();
        OnPropertyChanged(nameof(MediaLoadingActive));
    }
    public void RefreshMediaLoadingProgress()
    {
        var operation = _mediaLoadOperations.Values
            .Where(item => item.Document == _activeId && Stopwatch.GetElapsedTime(item.Started).TotalMilliseconds >= 200)
            .OrderByDescending(item => item.Started).FirstOrDefault();
        var next = operation is null ? null : new MediaLoadDisplay(operation, operation.Snapshot, operation.Cancellation.IsCancellationRequested);
        if (Equals(_mediaLoadDisplay, next)) return;
        _mediaLoadDisplay = next;
        foreach (var name in new[] { nameof(MediaLoadingVisible), nameof(OpeningSubtitleOverlayVisible), nameof(MediaLoadingStage), nameof(MediaLoadingFile),
            nameof(MediaLoadingIndeterminate), nameof(MediaLoadingPercent), nameof(MediaLoadingCanCancel), nameof(MediaLoadingDetail) })
            OnPropertyChanged(name);
    }
    public void CancelVisibleMediaLoading()
    {
        if (_mediaLoadDisplay is not { } display || !_mediaLoadOperations.ContainsKey(display.Operation.Cancellation)) return;
        // Cancel the owning subtitle-open operation as well, preventing a
        // linked audio-stream fallback from restarting indexing after Cancel.
        if (_subtitleOpenMediaDocument == display.Operation.Document) CancelSubtitleOpen();
        try { display.Operation.Cancellation.Cancel(); } catch (ObjectDisposedException) { }
        RefreshMediaLoadingProgress();
    }
}
