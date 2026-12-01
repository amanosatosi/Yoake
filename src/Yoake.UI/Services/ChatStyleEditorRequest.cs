using Yoake.Core.Subtitles;

namespace Yoake.UI.Services;

public sealed record ChatStyleEditorRequest(AssTextEdit Source, ChatAppearance Defaults, string RecentColorsPath,
    string PresetPath, Func<AssTextEdit, bool> Apply);
