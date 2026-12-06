using System.Globalization;
using Avalonia.Controls;
using Yoake.UI.Controls;
using Yoake.UI.Commands;

namespace Yoake.UI.Help;

internal sealed record HelpTopic(string Title, string Description, string Instructions = "", string Tip = "",
    params string[] Commands);

internal static class HelpCatalog
{
    private static readonly Lazy<Dictionary<string, HelpTopic>> Topics = new(Load);

    internal static HelpTopic? Get(string? id) =>
        id is not null && Topics.Value.TryGetValue(id, out var topic) ? topic : null;

    internal static HelpTopic? ForCommand(RegistryCommand? command)
    {
        if (command is null) return null;
        if (Get(command.CommandId) is { } specific) return specific;
        var id = command.CommandId;
        for (var slash = id.LastIndexOf('/'); slash >= 0; slash = id.LastIndexOf('/'))
        {
            id = id[..slash];
            if (Get(id + "/*") is { } shared) return shared with { Title = command.Label };
        }
        var description = command.Description;
        return description.Length > 0 && description != command.Label
            ? new(command.Label, description) : null;
    }

    // Shared topics for C#-built views and controls whose instances have the same workflow.
    internal static HelpTopic? ForControl(Control control) => Get(control switch
    {
        FontPicker => "font.picker",
        Fonts.FontManagerWindow => "tool/font_manager",
        StylesWindow => "styles/manage",
        ScriptInfoWindow => "script-info/edit",
        GradientEditorWindow => "text/format/primary",
        AssColorDialog => "dialog.color",
        AutomationDialog => "dialog.automation",
        AudioTimingOptionsWindow => "audio.timing-options",
        OptionsWindow => "app/options",
        AutomationManagerWindow => "automation/manager",
        AutomationLayoutWindow => "automation/layout",
        AutomationPathsWindow => "automation/paths",
        AutomationExportWindow => "automation/export",
        MangetsuMetadataWindow => "mangetsu/metadata",
        _ => control.Name
    });

    private static Dictionary<string, HelpTopic> Load()
    {
        var topics = new Dictionary<string, HelpTopic>(StringComparer.Ordinal);
        Read("en");
        var culture = CultureInfo.CurrentUICulture;
        if (culture.TwoLetterISOLanguageName != "en") Read(culture.TwoLetterISOLanguageName);
        if (culture.Name.Length > 0 && culture.Name != culture.TwoLetterISOLanguageName) Read(culture.Name);
        return topics;

        void Read(string locale)
        {
            using var stream = typeof(HelpCatalog).Assembly.GetManifestResourceStream($"Yoake.Help.{locale}.tsv");
            if (stream is null) return;
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line) || line[0] == '#') continue;
                var fields = line.Split('\t');
                if (fields.Length is < 3 or > 6) continue;
                topics[fields[0]] = new(fields[1], fields[2],
                    fields.ElementAtOrDefault(3) ?? "", fields.ElementAtOrDefault(4) ?? "",
                    (fields.ElementAtOrDefault(5) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
        }
    }
}
