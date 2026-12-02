using Yoake.Core.Subtitles;
using Yoake.Core.Undo;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private LivePaintEdit? _livePaint;

    private LivePaintEdit? BeginLivePaint()
    {
        if (_livePaint is not null || HasGesture || _activeId is not { } owner ||
            !_documents.TryGetValue(owner, out var state) || Draft is not { } draft || SelectedEvent is not { } line)
            return null;

        return _livePaint = new(this, owner, state, line, draft);
    }

    // The dialog owns a temporary projection of the opening draft and rows.
    // Only an accepted checkpoint is published to the document and undo history.
    private sealed class LivePaintEdit : IDisposable
    {
        private sealed record Row(AssEvent Line, AssTextEdit Source, AssStyle Style);
        private readonly MainWindowViewModel _model;
        private readonly Guid _owner;
        private readonly DocumentState _state;
        private readonly AssEvent _line;
        private readonly AssEvent[] _selection;
        private EventEditDraft _draft;
        private long _revision, _draftRevision;
        private TextPosition _originalPosition = new(0, 0, 0), _position = new(0, 0, 0);
        private string _originalText = "";
        private Row[] _rows = [];
        private AssTextEdit[]? _working;
        private bool _invalid;
        private readonly Dictionary<AssEvent, string> _otherText = [];

        public IReadOnlyDictionary<AssEvent, string> OtherText => _otherText;
        public AssTextEdit Source => _rows[0].Source;
        public bool HasPreview => _working is not null;
        public bool IsShowing(AssTextEdit edit) => _working is {} working && working[0] == edit;
        public void ClearPreview() { if (IsCurrent) Show(null); }
        private SubtitleEditor Editor => _state.Editor;

        internal LivePaintEdit(MainWindowViewModel model, Guid owner, DocumentState state, AssEvent line, EventEditDraft draft)
        {
            _model = model;
            _owner = owner;
            _state = state;
            _line = line;
            _draft = draft;
            _selection = model.SelectedEvents.ToArray();
            Capture();
            state.MediaDraftPauses++;
            model._editBurstDelay?.Cancel();
            model._editBurstDelay?.Dispose();
            model._editBurstDelay = null;
        }

        private TextPosition ReadPosition() => new(_model.TextCursor, _model.TextSelectionStart, _model.TextSelectionEnd);

        private void Capture()
        {
            _revision = Editor.Document.Revision;
            _draftRevision = _state.DraftRevision;
            _originalPosition = _position = ReadPosition();
            _originalText = _draft.Text;
            var text = AssEditorProjection.EncodeNewlines(_originalText);
            int Offset(int index) => AssEditorProjection.EncodeNewlines(_originalText[..Math.Clamp(index, 0, _originalText.Length)]).Length;
            var source = new AssTextEdit(text, Offset(_position.Start), Offset(_position.End));
            var fallback = _model.FormattingStyle;
            var rows = new List<Row> { new(_line, source, fallback) };
            var visible = AssFormatting.VisibleSelection(text, source.SelectionStart, source.SelectionEnd);
            foreach (var line in _model.Selection())
            {
                if (ReferenceEquals(line, _line) || MangetsuMetadata.Kind(line) != MangetsuMetadataKind.None ||
                    MangetsuMetadata.IsInherited(line)) continue;
                var range = AssFormatting.SourceSelection(line.Text, visible.Start, visible.End);
                rows.Add(new(line, new(line.Text, range.Start, range.End), _model.ResolveFormatStyle(line.Style) ?? fallback));
            }
            _rows = rows.ToArray();
        }

        private bool OwnsDraft => !_model._disposed && _model._activeId == _owner &&
            ReferenceEquals(_model.Draft, _draft) && ReferenceEquals(_model.SelectedEvent, _line);
        private bool IsCurrent => !_invalid && OwnsDraft && !_model.HasGesture && Editor.Document.Revision == _revision &&
            _state.DraftRevision == _draftRevision && _selection.SequenceEqual(_model.SelectedEvents) && _position == ReadPosition();

        public bool Preview(Func<AssTextEdit, AssStyle, AssTextEdit> edit, bool selectedLines = false)
        {
            if (!IsCurrent) return false;
            var next = new AssTextEdit[selectedLines ? _rows.Length : 1];
            for (var i = 0; i < next.Length; i++) next[i] = edit(_rows[i].Source, _rows[i].Style);
            Show(next.Where((value, index) => value.Text != _rows[index].Source.Text).Any() ? next : null);
            return true;
        }

        public Action SavePreview()
        {
            var working = _working;
            var revision = _revision;
            return () => { if (IsCurrent && _revision == revision) Show(working); };
        }

        private void Show(AssTextEdit[]? edits)
        {
            if (edits is null && _working is null) return;
            if (edits is not null && _working is not null && edits.SequenceEqual(_working)) return;
            var previous = _working;
            _working = edits;
            var otherChanged = false;
            for (var i = 1; i < _rows.Length; i++)
            {
                var row = _rows[i];
                if (edits is not null && i < edits.Length && edits[i].Text != row.Source.Text)
                {
                    var text = edits[i].Text;
                    if (_otherText.GetValueOrDefault(row.Line) == text) continue;
                    _otherText[row.Line] = text;
                    row.Line.ShowDraft(new Dictionary<string, string> { ["Text"] = text });
                    otherChanged = true;
                }
                else if (_otherText.Remove(row.Line))
                {
                    row.Line.ShowDraft(null);
                    otherChanged = true;
                }
            }

            var textChanged = false;
            if (OwnsDraft && (edits is not null || previous?[0].Text == _draft.Text))
            {
                var text = edits?[0].Text ?? _originalText;
                textChanged = _draft.Text != text;
                _draft.Text = text;
                _draftRevision = _state.DraftRevision;
                SetPosition(edits is null ? _originalPosition : PositionOf(edits[0]));
            }
            if (otherChanged && !textChanged)
            {
                _model.InvalidateSubtitlePreview(true);
                _model.OnPropertyChanged(nameof(PreviewRevision));
            }
        }

        private static TextPosition PositionOf(AssTextEdit edit) =>
            new(edit.SelectionEnd, edit.SelectionStart, edit.SelectionEnd);

        private void SetPosition(TextPosition position)
        {
            _model.TextCursor = position.Caret;
            _model.TextSelectionStart = position.Start;
            _model.TextSelectionEnd = position.End;
            _position = position;
            _model.NotifyTextPositionWithoutFocus();
        }

        public bool Accept(string name)
        {
            if (!IsCurrent) return false;
            if (_working is not { } edits) return true;
            SubtitleEditor.ValidateEventDraftValues(_line, _draft.Values);
            if (_state.KaraokeEnabled && _model.KaraokePlan?.Changed == true)
                throw new InvalidOperationException("Commit or cancel the karaoke plan before publishing this edit draft.");

            var after = PositionOf(edits[0]);
            var before = _originalText == Source.Text ? _originalPosition :
                new TextPosition(Source.SelectionEnd, Source.SelectionStart, Source.SelectionEnd);
            void Bookmark(TextPosition position)
            {
                _model._textPositions.Remove(_line);
                _model._textPositions.Add(_line, position);
                if (_model._activeId == _owner && ReferenceEquals(_model.SelectedEvent, _line))
                {
                    _model.TextCursor = position.Caret;
                    _model.TextSelectionStart = position.Start;
                    _model.TextSelectionEnd = position.End;
                }
            }

            using (var transaction = Editor.Undo.BeginTransaction(name))
            {
                using (Editor.Document.BeginUpdate())
                {
                    Editor.EditEvent(_line, _draft.Values);
                    for (var i = 1; i < edits.Length; i++)
                        if (edits[i].Text != _rows[i].Source.Text)
                            Editor.SetField(_rows[i].Line, "Text", edits[i].Text, name);
                    Editor.Undo.Execute(new DelegateUndoOperation(name, () => Bookmark(before), () => Bookmark(after)));
                }
                transaction.Commit();
            }
            _working = null;
            foreach (var line in _otherText.Keys) line.ShowDraft(null);
            _otherText.Clear();
            _draft = _model.Draft!;
            // An Apply keeps the dialog open. Later Cancel rolls back to here.
            SetPosition(after);
            Capture();
            return true;
        }

        public void AbandonPreview()
        {
            if (HasPreview) Show(null);
            _invalid = true;
        }

        public void Dispose()
        {
            if (HasPreview) Show(null);
            _invalid = true;
            _model._livePaint = null;
            _state.MediaDraftPauses--;
            if (OwnsDraft && _state.MediaDraftPauses == 0 && !_state.KaraokeEnabled &&
                _draft.IsChanged && _model._editBurstDelay is null)
            {
                var delay = new CancellationTokenSource();
                _model._editBurstDelay = delay;
                _ = _model.FinalizeBurstAsync(delay.Token);
            }
        }
    }

    private void NotifyTextPositionWithoutFocus() => SearchSelectionApplied?.Invoke(this, EventArgs.Empty);
}
