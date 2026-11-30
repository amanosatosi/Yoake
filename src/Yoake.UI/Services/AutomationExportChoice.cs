using Yoake.Core.Automation;

namespace Yoake.UI.Services;

public sealed record AutomationExportOption(AutomationFilterBinding Binding, IReadOnlyList<AutomationLine> Controls, string? Error)
{
    public AutomationDialogAppearance? Appearance { get; init; }
}
public sealed record AutomationExportChoice(IReadOnlyList<AutomationFilterSettings> Filters, string Encoding);
public sealed record AutomationSearchPaths(string[]? Autoload, string[]? Includes);
