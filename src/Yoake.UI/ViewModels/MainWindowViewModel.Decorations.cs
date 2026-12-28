using Yoake.Core.Commands;
using Yoake.Core.Subtitles;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    public const string ApplyDecorationCommand = "edit/mangetsu/decoration/apply";

    public sealed class DecorationEditSession : IDisposable
    {
        private readonly Func<IReadOnlyDictionary<string, string>, bool> _preview;
        private readonly Func<bool> _accept;
        private readonly Action _dispose;
        private bool _closed;
        internal DecorationEditSession(string decoration, Dictionary<string,string> initial,
            AssColor fill, AssColor border, Func<IReadOnlyDictionary<string,string>,bool> preview,
            Func<bool> accept, Action dispose)
        {
            Decoration = decoration; Initial = initial; Fill = fill; Border = border;
            _preview = preview; _accept = accept; _dispose = dispose;
        }
        public string Decoration { get; }
        public IReadOnlyDictionary<string,string> Initial { get; }
        public AssColor Fill { get; }
        public AssColor Border { get; }
        public bool Accepted { get; private set; }
        public bool Preview(IReadOnlyDictionary<string,string> changes) => !_closed && _preview(changes);
        internal void Accept() { if (!_closed) Accepted = _accept(); }
        public void Dispose() { if (_closed) return; _closed = true; _dispose(); }
    }

    private void RegisterDecorationCommands()
    {
        _registry.Register(new AppCommand(new(ApplyDecorationCommand, "Apply decoration extensions",
            "Commit advanced underline or strikeout settings", "Edit"), (invocation, _) =>
        {
            if (invocation.Parameter is DecorationEditSession session) session.Accept();
            return ValueTask.CompletedTask;
        }, context => !_disposed && _activeId is not null &&
            (context.DocumentId is null || context.DocumentId == _activeId) && !HasGesture && _livePaint is not null));
    }

    public DecorationEditSession? BeginDecorationEdit(string decoration)
    {
        if (decoration is not ("u" or "s") || SelectedEvent is not { IsComment: false, IsVisualLocked: false } ||
            BeginLivePaint() is not { } paint) return null;
        try
        {
            var source = paint.Source;
            var boundary = AssFormatting.Boundary(source.Text, Math.Min(source.SelectionStart, source.SelectionEnd),
                source.SelectionStart == source.SelectionEnd);
            var inline = AssDecorationEditing.ReadInline(source.Text, boundary, decoration);
            var normal = AssFormatting.State(source.Text, boundary, FormattingStyle, ResolveFormatStyle);
            AssColor ColorFor(string rgb, string alpha, string fallback, string fallbackAlpha, AssColor defaultColor)
            {
                var color = AssColor.TryParse(inline.GetValueOrDefault(decoration+rgb), out var c) ? c :
                    AssColor.TryParse(normal.GetValueOrDefault(fallback), out c) ? c : defaultColor;
                var a = AssColor.TryParse(inline.GetValueOrDefault(decoration+alpha), out var explicitAlpha) ? explicitAlpha.Red :
                    AssColor.TryParse(normal.GetValueOrDefault(fallbackAlpha), out var inheritedAlpha) ? inheritedAlpha.Red : defaultColor.Transparency;
                return color with { Transparency = a };
            }
            var fill = ColorFor("c", "a", "1c", "1a", new(255,255,255,0));
            var border = ColorFor("bc", "ba", "3c", "3a", new(0,0,0,0));
            return new(decoration, inline, fill, border,
                changes => paint.Preview((edit, style) => AssDecorationEditing.Apply(edit.Text, edit.SelectionStart,
                    edit.SelectionEnd, decoration, changes, style, ResolveFormatStyle), selectedLines:true),
                () => paint.Accept(decoration == "u" ? "Edit underline extensions" : "Edit strikeout extensions"),
                paint.Dispose);
        }
        catch { paint.Dispose(); throw; }
    }
}
