using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI.Commands;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void RegisterLineFoldCommands()
    {
        bool Owns(CommandContext context) => _activeId is { } owner && (context.DocumentId is null || context.DocumentId == owner) &&
            !HasGesture && !HasEditOperation;
        void Register(string id, string label, Action<CommandInvocation> execute, Func<bool> enabled)
        {
            id = "grid/fold/" + id;
            _registry.Register(new(new(id, label, label, "Grid"), (invocation, token) =>
            { token.ThrowIfCancellationRequested(); execute(invocation); return ValueTask.CompletedTask; },
                context => Owns(context) && enabled()));
            Actions[id] = new RegistryCommand(_registry, id, CurrentContext, hotkeys: () => HotkeyProfile);
        }
        Register("create", "Create fold", _ =>
        {
            var rows = Selection().OrderBy(line => line.Number).ToArray();
            if (rows.Length >= 2) RunEdit(editor => editor.CreateFold(rows[0], rows[^1]));
            RevealFoldSelection();
        }, () =>
        {
            var rows = Selection();
            return rows.Length >= 2 && ActiveEditor?.CanCreateFold(rows.MinBy(line => line.Number)!, rows.MaxBy(line => line.Number)!) == true;
        });

        Register("toggle", "Toggle fold", invocation =>
        {
            var lines = invocation.Parameter is AssEvent explicitLine ? new[] { explicitLine } : Selection();
            RunEdit(editor =>
            {
                var folds = FoldsAt(lines);
                var collapse = folds.All(fold => !fold.IsCollapsed);
                editor.ChangeFolds(folds, collapse);
            });
            RevealFoldSelection();
        }, () => _gridFoldIndex?.Folds.Count > 0);

        foreach (var (id, text, state) in new (string Id, string Label, bool? State)[]
            { ("open", "Expand folds", false), ("close", "Collapse folds", true), ("clear", "Remove folds", null) })
        {
            Register(id, text, _ => ChangeGridFolds(state, all: false), () => FoldsAt(Selection()).Any(fold => fold.IsCollapsed != state));
            Register(id + "_all", text.Replace("folds", "all folds", StringComparison.Ordinal), _ => ChangeGridFolds(state, all: true),
                () => _gridFoldIndex?.Folds.Any(fold => fold.IsCollapsed != state) == true);
        }
    }

    private LineFold[] FoldsAt(IEnumerable<AssEvent> lines) => lines.Select(line => _gridFoldIndex?.For(line)).OfType<LineFold>().Distinct().ToArray();

    private void ChangeGridFolds(bool? collapsed, bool all)
    {
        RunEdit(editor => editor.ChangeFolds(all ? editor.Document.LineFolds.Folds : FoldsAt(Selection()), collapsed));
        RevealFoldSelection();
    }

    private void RevealFoldSelection()
    {
        if (SelectedEvent is { } current && FoldHeaderFor(current) is { } header)
        {
            var suppress = _suppressSelectionSeek;
            _suppressSelectionSeek = true;
            try { SelectedEvent = header; }
            finally { _suppressSelectionSeek = suppress; }
        }
        SetSelectedEvents(SelectedEvents.Where(line => GridIndexOf(line) >= 0).ToArray());
    }
}
