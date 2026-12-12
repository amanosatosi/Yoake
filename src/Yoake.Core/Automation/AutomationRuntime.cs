using Yoake.Core.Subtitles;

namespace Yoake.Core.Automation;

public sealed record AutomationScriptMetadata(string Name, string Description, string Author, string Version)
{
    public string? PackageId { get; init; }
}
public sealed record AutomationMacro(int Index, string Name, string Description, bool HasValidation, bool HasToggle);
public sealed record AutomationExportFilter(int Index, string Name, string Description, int Priority, bool HasConfiguration);
public sealed record AutomationMacroResult(IReadOnlyList<int>? Selection, int? ActiveLine)
{
    public bool KeepActiveWithEmptySelection { get; init; }
}
public sealed record AutomationSelectionState(IReadOnlyList<AssEvent> Selection, AssEvent? ActiveLine);
public sealed record AutomationValidation(bool Enabled, string? Help, bool Active);
public sealed record AutomationInvocation(AutomationSubtitleDocument Subtitles, IReadOnlyList<int> SelectedLines, int ActiveLine, IAutomationHostServices Services)
{
    public AutomationDiagnostics? Diagnostics { get; init; }
    public AutomationDialogAppearance? DialogAppearance { get; init; }
}
public sealed record AutomationTextMetrics(double Width, double Height, double Descent, double ExternalLeading);
public sealed record AutomationVideoSize(int Width, int Height, double AspectRatio, int AspectRatioMode);
public sealed record AutomationDialogRequest(IReadOnlyList<AutomationLine> Controls, IReadOnlyList<string>? Buttons, IReadOnlyDictionary<string, string>? ButtonIds)
{
    public AutomationDialogAppearance? Appearance { get; init; }
}
public sealed record AutomationDialogResult(object Button, IReadOnlyDictionary<string, object?> Values);
public sealed record AutomationFileDialogRequest(string Title, string DefaultDirectory, string DefaultFile, string Wildcards,
    bool Save, bool AllowMultiple, bool MustExist, bool PromptOverwrite);
public sealed record AutomationFilterBinding(IAutomationScript Script, AutomationExportFilter Filter, string Name);
public sealed record AutomationFilterSettings(AutomationFilterBinding Binding, IReadOnlyDictionary<string, object?> Values);

public sealed record AutomationLoadSource(string Path, string Source, AutomationPathResolver Paths, AutomationSourceInspection Inspection)
{
    public AutomationLoadSource ForDependencyControl() => Inspection.ExplicitCompatibility ? this :
        this with { Paths = Paths.WithCompatibility(Path, Inspection.Compatibility == AutomationCompatibility.Aegisub322
            ? AutomationCompatibility.Aegisub35 : Inspection.Compatibility) };
}

public sealed class AutomationDependencyDeferredException() :
    Exception("DependencyControl initialization deferred to the sequential loading stage.");

// Host services are document/session values, never raw Lua state or UI objects.
// Implementations marshal platform/UI operations; the provider calls on workers.
public interface IAutomationHostServices
{
    // Aegisub 3.2.2's default. The adapter filters before formatting/transport.
    int TraceLevel => 3;
    string? FileName { get; }
    IReadOnlyDictionary<string, object?> ProjectProperties { get; }
    int? FrameFromMilliseconds(int milliseconds);
    int? MillisecondsFromFrame(int frame);
    AutomationVideoSize? VideoSize { get; }
    IReadOnlyList<int> Keyframes { get; }
    AutomationTextMetrics MeasureText(AutomationLine style, string text);
    AutomationTextMetrics MeasureText(AutomationLine style, string text, bool legacy) => MeasureText(style,text);
    string Translate(string text);
    string DecodePath(string path) => path;
    string? ClipboardGet();
    bool ClipboardSet(string text);
    AutomationDialogResult DisplayDialog(AutomationDialogRequest request, CancellationToken cancellationToken);
    IReadOnlyList<string>? PickFiles(AutomationFileDialogRequest request, CancellationToken cancellationToken)
        => throw new NotSupportedException("Automation file dialogs are unavailable.");
    void ReportProgress(double? percent = null, string? task = null, string? title = null);
    void Log(string message, int level);
}

public interface IAutomationScript : IDisposable
{
    string Path { get; }
    AutomationScriptMetadata Metadata { get; }
    AutomationCompatibility Compatibility => AutomationCompatibility.Aegisub322;
    AutomationAppearance? Appearance => null;
    IReadOnlyList<AutomationMacro> Macros { get; }
    IReadOnlyList<AutomationExportFilter> Filters { get; }
    ValueTask<AutomationMacroResult> RunAsync(int macroIndex, AutomationInvocation invocation, CancellationToken cancellationToken);
    ValueTask<AutomationValidation> ValidateAsync(int macroIndex, AutomationInvocation invocation, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<AutomationLine>> ConfigureFilterAsync(int filterIndex, AutomationInvocation invocation, CancellationToken cancellationToken)
        => throw new NotSupportedException("Export configuration is unavailable in this provider.");
    ValueTask RunFilterAsync(int filterIndex, AutomationInvocation invocation, IReadOnlyDictionary<string, object?> settings, CancellationToken cancellationToken)
        => throw new NotSupportedException("Export filters are unavailable in this provider.");
}

public interface IAutomationRuntimeProvider
{
    ValueTask<IAutomationScript> LoadAsync(string path, AutomationPathResolver paths, CancellationToken cancellationToken);
    // Initialization has no subtitle/media context. Platform services such as
    // clipboard remain available to require() and master-script top-level code.
    ValueTask<IAutomationScript> LoadAsync(string path, AutomationPathResolver paths, IAutomationHostServices? platformServices, CancellationToken cancellationToken)
        => LoadAsync(path, paths, cancellationToken);
    ValueTask<IAutomationScript> LoadPreparedAsync(AutomationLoadSource source, IAutomationHostServices? platformServices,
        bool allowDependencyControl, AutomationDiagnostics? diagnostics, CancellationToken cancellationToken)
        => LoadAsync(source.Path, source.Paths, platformServices, cancellationToken);
}
