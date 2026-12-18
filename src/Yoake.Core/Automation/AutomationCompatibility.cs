using System.Text;

namespace Yoake.Core.Automation;

public enum AutomationCompatibility
{
    Aegisub322,
    Aegisub35,
    YoakeNative
}

public readonly record struct AutomationSourceInspection(AutomationCompatibility Compatibility, bool UsesDependencyControl,
    bool ExplicitCompatibility);

public static class AutomationCompatibilityClassifier
{
    public static string DisplayName(this AutomationCompatibility compatibility) => compatibility switch
    {
        AutomationCompatibility.Aegisub35 => "Aegisub 3.5+",
        AutomationCompatibility.YoakeNative => "Yoake Native",
        _ => "Aegisub 3.2.2"
    };

    public static AutomationCompatibility Classify(string source, bool modernDirectory, AutomationCompatibility? userOverride = null) =>
        userOverride ?? Inspect(source, modernDirectory).Compatibility;

    public static AutomationSourceInspection Inspect(string source, bool modernDirectory, AutomationCompatibility? userOverride = null,
        CancellationToken cancellationToken = default)
    {
        var tokens = Tokenize(source, cancellationToken).ToArray();
        var imports = new HashSet<string>(StringComparer.Ordinal) { "require", "include" };
        var optional = new HashSet<string>(StringComparer.Ordinal) { "pcall", "xpcall" };
        var moduleNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var modern = modernDirectory;
        var dependencyControl = false;
        AutomationCompatibility? declared = null;

        for (var i = 0; i < tokens.Length; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var name = At(i);
            if (name.Kind != TokenKind.Name) continue;
            if (name.Text == "aegisub" &&
                ((At(i + 1).Text is "." or ":" && At(i + 2).Text == "version") ||
                 (At(i + 1).Text == "[" && At(i + 2).Kind == TokenKind.String &&
                  At(i + 2).Text == "version" && At(i + 3).Text == "]")))
                modern = true;
            if (At(i + 1).Text == "=" && At(i - 1).Text is not ("." or ":"))
            {
                var valueIndex = i + 2;
                if (At(valueIndex).Text == "_G" && At(valueIndex + 1).Text == ".") valueIndex += 2;
                var value = At(valueIndex);
                var isImport = value.Kind == TokenKind.Name && imports.Contains(value.Text);
                var isOptional = value.Kind == TokenKind.Name && optional.Contains(value.Text);
                var standalone = !StartsArgument(At(valueIndex + 1)) || At(valueIndex + 1).Line != value.Line;
                if (name.Text is not ("require" or "include")) SetAlias(imports, name.Text, isImport && standalone);
                if (name.Text is not ("pcall" or "xpcall")) SetAlias(optional, name.Text, isOptional && standalone);
                if (value.Kind == TokenKind.String) moduleNames[name.Text] = value.Text;
                else moduleNames.Remove(name.Text);
                if (name.Text is "script_compatibility" or "script_min_aegisub_version")
                    declared = value.Text switch
                    {
                        "3.2.2" or "aegisub-3.2.2" => AutomationCompatibility.Aegisub322,
                        "3.5+" or "aegisub-3.5+" => AutomationCompatibility.Aegisub35,
                        "yoake" or "yoake-native" => AutomationCompatibility.YoakeNative,
                        _ when Version.TryParse(value.Text, out var version) && version >= new Version(3, 5) => AutomationCompatibility.Aegisub35,
                        _ => declared
                    };
            }

            if (At(i - 1).Text is "." or ":" && At(i - 2).Text != "_G") continue;
            var argument = i + 1;
            if (At(argument).Text == "(") argument++;
            else if (At(argument).Line != name.Line) continue;
            if (optional.Contains(name.Text))
            {
                if (At(argument).Text == "_G" && At(argument + 1).Text == ".") argument += 2;
                if (At(argument).Kind != TokenKind.Name || !imports.Contains(At(argument).Text) || At(argument + 1).Text != ",") continue;
                argument += 2;
            }
            else if (!imports.Contains(name.Text)) continue;
            var module = At(argument);
            if (module.Kind == TokenKind.String || module.Kind == TokenKind.Name && moduleNames.ContainsKey(module.Text))
            {
                var value = module.Kind == TokenKind.String ? module.Text : moduleNames[module.Text];
                dependencyControl |= IsDependencyControl(value);
                modern |= value is "aegisub.lfs" or "aegisub.internal.ffi" or "aegisub.internal.argcheck";
            }
        }
        return new(userOverride ?? declared ?? (modern || dependencyControl ? AutomationCompatibility.Aegisub35 : AutomationCompatibility.Aegisub322),
            dependencyControl, userOverride.HasValue || declared.HasValue);

        Token At(int index) => (uint)index < (uint)tokens.Length ? tokens[index] : new("", TokenKind.Symbol, -1);
    }

    public static bool IsDependencyControl(string name)
    {
        var remaining = name.AsSpan();
        while (!remaining.IsEmpty)
        {
            var separator = remaining.IndexOfAny('.', '/', '\\');
            var component = separator < 0 ? remaining : remaining[..separator];
            if (component.Equals("DependencyControl", StringComparison.OrdinalIgnoreCase)) return true;
            if (separator < 0) break;
            remaining = remaining[(separator + 1)..];
        }
        return false;
    }

    private static void SetAlias(HashSet<string> aliases, string name, bool enabled)
    {
        if (enabled) aliases.Add(name);
        else aliases.Remove(name);
    }

    private static bool StartsArgument(Token token) => token.Kind is TokenKind.String or TokenKind.Name || token.Text == "(";
    private enum TokenKind { Name, String, Symbol }
    private readonly record struct Token(string Text, TokenKind Kind, int Line);

    private static IEnumerable<Token> Tokenize(string source, CancellationToken token)
    {
        var line = 0;
        var index = 0;
        while (index < source.Length)
        {
            token.ThrowIfCancellationRequested();
            var c = source[index];
            if (char.IsWhiteSpace(c) || c == '\uFEFF')
            {
                if (c == '\n') line++;
                index++;
                continue;
            }
            if (c == '-' && index + 1 < source.Length && source[index + 1] == '-')
            {
                index += 2;
                if (ReadLongString(source, ref index, ref line, out _)) continue;
                while (index < source.Length && source[index] != '\n') index++;
                continue;
            }
            var startLine = line;
            if (c == '[' && ReadLongString(source, ref index, ref line, out var literal))
            {
                yield return new(literal, TokenKind.String, startLine);
                continue;
            }
            if (c is '\'' or '"')
            {
                var value = new StringBuilder();
                index++;
                while (index < source.Length)
                {
                    var current = source[index++];
                    if (current == c) break;
                    if (current == '\\' && index < source.Length)
                    {
                        current = source[index++];
                        if (char.IsAsciiDigit(current))
                        {
                            var number = current - '0';
                            for (var i = 0; i < 2 && index < source.Length && char.IsAsciiDigit(source[index]); i++)
                                number = number * 10 + source[index++] - '0';
                            current = (char)number;
                        }
                        else current = current switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => current };
                    }
                    if (current == '\n') line++;
                    value.Append(current);
                }
                yield return new(value.ToString(), TokenKind.String, startLine);
                continue;
            }
            if (char.IsAsciiLetterOrDigit(c) || c == '_')
            {
                var start = index++;
                while (index < source.Length && (char.IsAsciiLetterOrDigit(source[index]) || source[index] == '_')) index++;
                yield return new(source[start..index], TokenKind.Name, line);
                continue;
            }
            yield return new(c.ToString(), TokenKind.Symbol, line);
            index++;
        }
    }

    private static bool ReadLongString(string source, ref int index, ref int line, out string text)
    {
        text = "";
        if (index >= source.Length || source[index] != '[') return false;
        var end = index + 1;
        while (end < source.Length && source[end] == '=') end++;
        if (end >= source.Length || source[end] != '[') return false;
        var close = "]" + source[(index + 1)..end] + "]";
        var content = end + 1;
        end = source.IndexOf(close, content, StringComparison.Ordinal);
        if (end < 0) end = source.Length;
        text = source[content..end];
        index = Math.Min(source.Length, end + close.Length);
        line += text.AsSpan().Count('\n');
        return true;
    }
}
