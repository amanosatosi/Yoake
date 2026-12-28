using Yoake.Core.Audio;
using Yoake.Core.Commands;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;
using Yoake.UI.Commands;

namespace Yoake.UI.ViewModels;

public sealed record DialogTimeDrag(long Press, long Release, DialogTimeChange? Plan);

public sealed partial class MainWindowViewModel
{
    private sealed record DialogTimeGesture(SubtitleEditor Editor, AssEvent Line, long DocumentRevision,
        long DraftRevision, AudioClipInterval Active, AudioClipInterval? Next, AudioClipInterval? Previous, int? Caret);

    private DialogTimeGesture? _dialogTimeGesture;
    public DialogTimeDrag? DialogTimePreview { get; private set; }
    public AudioRangeMoveModifier AudioRangeMoveGesture => _settings.AudioRangeMoveGesture;

    public bool BeginDialogTimeChange(long press)
    {
        InvokeGesture("audio/dialog-time/begin", press);
        return _dialogTimeGesture is not null;
    }
    public void UpdateDialogTimeChange(long release) => InvokeGesture("audio/dialog-time/update", release);
    public void EndDialogTimeChange(long release) => InvokeGesture("audio/dialog-time/apply", release);

    private void RegisterDialogTimeChanger()
    {
        bool Owned(CommandContext context) => _activeId is not null && (context.DocumentId is null || context.DocumentId == _activeId);
        void Register(string id, string label, Action<long> action, Func<bool> available)
        {
            _registry.Register(new(new(id, label, label, "Audio timing"), (invocation, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (invocation.Parameter is long time) action(time);
                return ValueTask.CompletedTask;
            }, context => Owned(context) && available()));
            Actions[id] = new RegistryCommand(_registry, id, CurrentContext);
        }
        Register("audio/dialog-time/begin", "Start Dialog Time Changer", StartDialogTimeChange,
            () => DialogTimeChangerEnabled && !HasGesture && !HasEditOperation && !IsKaraokeMode);
        Register("audio/dialog-time/update", "Preview Dialog Time Changer", PreviewDialogTimeChange, () => _dialogTimeGesture is not null);
        Register("audio/dialog-time/apply", "Apply Dialog Time Changer", release => FinishDialogTimeChange(release), () => _dialogTimeGesture is not null);
    }

    private void StartDialogTimeChange(long press)
    {
        if (HasPendingAudioTiming || ActiveEditor is not { } editor || SelectedEvent is not { } line ||
            VisualState is not { } state || !ValidAudioTimingDraft() || DialogTimeChange.Range(line) is null ||
            PrimaryAudioRange is not { } active) return;
        var index = editor.Document.Events.IndexOf(line);
        var next = DialogTimeChange.Range(editor.Document.Events.ElementAtOrDefault(index + 1));
        var previous = index > 0 ? DialogTimeChange.Range(editor.Document.Events[index - 1]) : null;
        // The text editor stores raw ASS offsets, including in Balanced and
        // Simplified views. Capture before any timing commit reloads the draft.
        int? caret = TextSelectionStart == TextSelectionEnd ? TextCursor : null;
        _dialogTimeGesture = new(editor, line, editor.Document.Revision, state.DraftRevision, active, next, previous, caret);
        _editBurstDelay?.Cancel();
        _editBurstDelay?.Dispose();
        _editBurstDelay = null;
        DialogTimePreview = new(press, press, null);
        OnPropertyChanged(nameof(DialogTimePreview));
        OnPropertyChanged(nameof(HasGesture));
    }

    private void PreviewDialogTimeChange(long release)
    {
        if (_dialogTimeGesture is not { } gesture || DialogTimePreview is not { } preview) return;
        var plan = DialogTimeChange.Plan(gesture.Active, gesture.Next, gesture.Previous, preview.Press, release);
        if (plan?.Kind == DialogTimeChangeKind.Split &&
            (gesture.Caret is not int caret || DialogTimeText.SplitAtCaret(Draft?.Text ?? gesture.Line.Text, caret) is null))
            plan = null;
        DialogTimePreview = new(preview.Press, release, plan);
        OnPropertyChanged(nameof(DialogTimePreview));
    }

    private void FinishDialogTimeChange(long? release = null)
    {
        if (_dialogTimeGesture is not { } gesture || DialogTimePreview is not { } preview) return;
        _dialogTimeGesture = null;
        DialogTimePreview = null;
        try
        {
            if (release is not { } end || VisualState?.DraftRevision != gesture.DraftRevision ||
                !ReferenceEquals(SelectedEvent, gesture.Line) || !ReferenceEquals(ActiveEditor, gesture.Editor) ||
                gesture.Editor.Document.Revision != gesture.DocumentRevision ||
                DialogTimeChange.Plan(gesture.Active, gesture.Next, gesture.Previous, preview.Press, end) is null) return;
            var editor = gesture.Editor;
            using var transaction = editor.Undo.BeginTransaction("Dialog Time Changer");
            if (!CommitDraft() || editor.ApplyDialogTimeChange(gesture.Line, preview.Press, end, gesture.Caret) is not { } result) return;
            transaction.Commit();
            SetSelectedEvents(result.Other is { } other ? [gesture.Line, other] : [gesture.Line]);
            ReloadDraft();
            if (result.Caret is int caret)
            {
                TextCursor = TextSelectionStart = TextSelectionEnd = caret;
                // Reuse the non-focus-stealing source-offset restoration path.
                SearchSelectionApplied?.Invoke(this, EventArgs.Empty);
            }
            if (_settings.DialogTimeAutoPreview) PreviewCapturedAudio(result.Change.Preview, "audio/dialog-time/apply");
        }
        finally
        {
            OnPropertyChanged(nameof(DialogTimePreview));
            OnPropertyChanged(nameof(HasGesture));
            GestureEnded?.Invoke(this, EventArgs.Empty);
            if (Draft?.IsChanged == true && _editBurstDelay is null)
            {
                var delay = new CancellationTokenSource();
                _editBurstDelay = delay;
                _ = FinalizeBurstAsync(delay.Token);
            }
        }
    }
}
