using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI.Commands;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private (Guid Document, AssEvent Line, string Original, string Preview)? _drawingPreview;
    internal Func<Guid, bool>? HasDrawingDraft { get; set; }
    internal Action<Guid>? DrawingDocumentClosed { get; set; }
    internal Func<string, ValueTask>? DrawingCommand { get; set; }
    internal bool DrawingWorkspaceVisible => _settings.DrawingWorkspaceVisible;
    internal (double Width, double Height) DrawingWorkspaceSize => (_settings.DrawingWorkspaceWidth, _settings.DrawingWorkspaceHeight);

    internal void SaveDrawingWorkspace(bool visible, double? width = null, double? height = null)
    {
        var settings = _settings with { DrawingWorkspaceVisible = visible,
            DrawingWorkspaceWidth = width ?? _settings.DrawingWorkspaceWidth,
            DrawingWorkspaceHeight = height ?? _settings.DrawingWorkspaceHeight };
        if (settings == _settings) return;
        _settings = settings;
        _settingsStore.Save(settings);
    }

    private void RegisterDrawingCommands()
    {
        foreach (var (id, label) in new (string, string)[]
        {
            ("workspace", "Drawing workspace"), ("object", "Select object"), ("contour", "Select contour"),
            ("node", "Edit nodes"), ("line", "Line tool"), ("cubic", "Cubic curve"), ("quadratic", "Quadratic curve"),
            ("arc", "Elliptical arc"), ("spline", "B-spline"), ("shape", "Shape tool"), ("pan", "Pan canvas"),
            ("fit", "Fit drawing"), ("reset", "Reset canvas"), ("delete", "Delete selection"), ("duplicate", "Duplicate contour"),
            ("undo", "Undo drawing edit"), ("redo", "Redo drawing edit"), ("apply", "Apply drawing"),
            ("cancel", "Cancel drawing gesture"), ("revert", "Revert drawing"), ("snap", "Toggle snapping"),
            ("zoom-in", "Zoom drawing in"), ("zoom-out", "Zoom drawing out"), ("new", "Insert drawing"),
            ("source", "Toggle drawing source"), ("components", "Toggle components and contours"),
            ("properties", "Toggle drawing properties"), ("preview", "Toggle Mangetsu preview"),
            ("component/add", "Add paint component"), ("component/copy", "Duplicate paint component"),
            ("component/remove", "Delete paint component"), ("component/up", "Move paint component earlier"),
            ("component/down", "Move paint component later"), ("component/lock", "Lock paint component"),
            ("component/hide", "Hide paint component on the canvas"), ("component/move-contour", "Move contour to next component"),
            ("fill", "Component fill and alpha"), ("border", "Component outline color and alpha"), ("gradient", "Component fill gradient"),
            ("split", "Split selected segment"), ("reverse", "Reverse contour"), ("convert", "Convert drawing format"),
            ("new-contour", "Start another contour"), ("join", "Join with next contour"),
            ("separate", "Separate at node"), ("segment/convert", "Convert selected segment"),
            ("spline/close", "Close active B-spline"), ("spline/extend", "Extend active B-spline")
        })
        {
            var commandId = "drawing/" + id;
            _registry.Register(new(new(commandId, label, label, "Drawing"),
                (_, _) => DrawingCommand?.Invoke(id) ?? ValueTask.CompletedTask,
                _ => DrawingCommand is not null));
            Actions[commandId] = new RegistryCommand(_registry, commandId, CurrentContext, hotkeys: () => HotkeyProfile);
        }
    }

    internal string DrawingRecentColorsPath => Path.Combine(Path.GetDirectoryName(_settingsStore.Path)!, "recent-colors.txt");

    internal void SetDrawingPreview(Guid document, AssEvent? line, string original, string? preview)
    {
        (Guid, AssEvent, string, string)? updated = line is not null && preview is not null
            ? (document, line, original, preview) : null;
        if (_drawingPreview == updated) return;
        _drawingPreview = updated;
        InvalidateSubtitlePreview(true);
        OnPropertyChanged(nameof(PreviewRevision));
    }

    private IReadOnlyDictionary<string, string>? WithDrawingPreview(AssEvent line, IReadOnlyDictionary<string, string>? values)
    {
        if (_drawingPreview is not { } preview || preview.Document != ActiveDocumentId ||
            !ReferenceEquals(preview.Line, line) || EditorDraft.Text != preview.Original || _gesture is not null) return values;
        var merged = values is null ? line.FieldNames.ToDictionary(name => name, line.Get) : new Dictionary<string, string>(values);
        merged["Text"] = preview.Preview;
        return merged;
    }

    internal bool ApplyDrawing(Guid document, AssEvent line, string original, string result)
    {
        if (ActiveDocumentId != document || SelectedEvent != line || EditorDraft.Text != original || HasGesture || HasEditOperation)
            return false;
        if (!CommitDraft() || ActiveEditor is not { } editor) return false;
        _drawingPreview = null;
        editor.SetField(line, "Text", result, "Edit vector drawing");
        ReloadDraft();
        return true;
    }
}
