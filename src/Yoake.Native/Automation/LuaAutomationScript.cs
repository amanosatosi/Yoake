using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Yoake.Core.Automation;

namespace Yoake.Native.Automation;

internal sealed partial class LuaAutomationScript : IAutomationScript
{
    private readonly AutomationPathResolver _paths;
    private readonly IAutomationHostServices? _platformServices;
    private readonly AutomationAppearanceReader _appearanceReader;
    private AutomationStyle? _scriptStyle;
    private readonly Dictionary<string, AutomationStyle> _macroStyles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AutomationStyle> _submenuStyles = new(StringComparer.Ordinal);
    private bool _collectAppearance;
    private int _appearanceCalls;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<AutomationMacro> _macros = [];
    private readonly List<AutomationExportFilter> _filters = [];
    private readonly Dictionary<int, AutomationLine> _reads = [];
    private readonly Dictionary<(string Class, string Raw), AutomationLine?> _templates = [];
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private GCHandle _owner;
    private IntPtr _runtime;
    private AutomationInvocation? _invocation;
    private string? _mode;
    private CancellationToken _cancellation;
    private bool _disposed;
    private int _nextRead;
    private string? _initialSource;
    private bool _guardDependencyControl, _deferred;
    private AutomationDiagnostics? _loadDiagnostics;
    public string Path { get; }
    public AutomationScriptMetadata Metadata { get; private set; }
    public AutomationCompatibility Compatibility => _paths.Compatibility;
    public AutomationAppearance? Appearance { get; private set; }
    public IReadOnlyList<AutomationMacro> Macros => _macros;
    public IReadOnlyList<AutomationExportFilter> Filters => _filters;

    public unsafe LuaAutomationScript(string path, AutomationPathResolver paths, AutomationArtworkCache artwork, IAutomationHostServices? platformServices = null)
    {
        Path = path; _paths = paths; _platformServices = platformServices;
        _appearanceReader = new(artwork, paths.IncludeDirectories);
        Metadata = new(System.IO.Path.GetFileName(path), "", "", "");
        _owner = GCHandle.Alloc(this);
        try
        {
            var callback=(IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int, int*, IntPtr>)&Dispatch;
            _runtime = _paths.IsModern ? CreateModern(callback,GCHandle.ToIntPtr(_owner)) : Create(callback,GCHandle.ToIntPtr(_owner));
            if (_runtime == IntPtr.Zero) throw new InvalidOperationException("Could not create the native LuaJIT interpreter.");
        }
        catch { _owner.Free(); throw; }
    }

    public void Initialize(string adapter, string source, CancellationToken cancellationToken,
        bool allowDependencyControl = true, AutomationDiagnostics? diagnostics = null)
    {
        _cancellation = cancellationToken;
        _guardDependencyControl = !allowDependencyControl;
        _loadDiagnostics = diagnostics;
        using (diagnostics?.Measure("interpreter.bootstrap"))
            Run(adapter, "@Yoake/automation/host.lua", cancellationToken);
        // The adapter's loader handles Unicode paths and .moon without relying
        // on process CWD or Lua's ANSI filesystem functions.
        _initialSource = source;
        _collectAppearance = true;
        try
        {
            using (diagnostics?.Measure("interpreter.master_inclusive"))
                Run($"include({Literal(Path)})", "@" + Path, cancellationToken);
            Run("if __yoake_finish_initialization then __yoake_finish_initialization() end", "=finish initialization", cancellationToken);
        }
        finally { _initialSource = null; _collectAppearance = false; _guardDependencyControl = false; _loadDiagnostics = null; }
        if (_scriptStyle is not null || _macroStyles.Count != 0 || _submenuStyles.Count != 0)
            Appearance = new(_scriptStyle, _macroStyles, _submenuStyles);
        using var result = JsonDocument.Parse(Run("return __yoake_metadata()", "=metadata", cancellationToken) ?? "{}");
        var root = result.RootElement;
        string Field(string key) => root.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString() : "";
        var name = Field("name");
        Metadata = new(name.Length == 0 ? System.IO.Path.GetFileName(Path) : name, Field("description"), Field("author"), Field("version"))
        {
            PackageId = Field("namespace")
        };
    }

    public async ValueTask<AutomationMacroResult> RunAsync(int macroIndex, AutomationInvocation invocation, CancellationToken cancellationToken)
    {
        var text = await InvokeAsync(macroIndex, "run", invocation, cancellationToken).ConfigureAwait(false);
        using var measurement = invocation.Diagnostics?.Measure("provider.result_readback");
        using var json = JsonDocument.Parse(text);
        IReadOnlyList<int>? selection = null; int? active = null;
        if (json.RootElement.TryGetProperty("first", out var first) && first.ValueKind == JsonValueKind.Object)
            selection = first.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number).Select(p => Integer(p.Value)).ToArray();
        if (json.RootElement.TryGetProperty("second", out var second) && second.ValueKind == JsonValueKind.Number) active = Integer(second);
        if (active is < 1 || active > invocation.Subtitles.Count)
        {
            invocation.Services.Log($"Active row {active} is out of bounds; retaining the original active row.\n", 1);
            active = invocation.ActiveLine;
        }
        if (selection is not null)
        {
            List<int> valid = [];
            HashSet<int> seen = [];
            foreach (var index in selection)
            {
                if (!seen.Add(index)) continue;
                if (index < 1 || index > invocation.Subtitles.Count || !Equals(invocation.Subtitles.Read(index)["class"], "dialogue"))
                {
                    invocation.Services.Log($"Selected row {index} is out of bounds or not a dialogue line; stopping selection readback.\n", 1);
                    break;
                }
                valid.Add(index);
            }
            selection = valid;
            if (valid.Count > 0)
            {
                var preferred = active is > 0 ? active.Value : invocation.ActiveLine;
                active = valid.Contains(preferred) ? preferred : valid[0];
            }
        }
        if (!_paths.IsModern)
            return invocation.Subtitles.ResolveLegacySelection(invocation.SelectedLines, invocation.ActiveLine, selection, active);
        return new(selection, active);
    }

    public async ValueTask<AutomationValidation> ValidateAsync(int macroIndex, AutomationInvocation invocation, CancellationToken cancellationToken)
    {
        var macro = _macros.Single(m => m.Index == macroIndex);
        bool enabled = true, active = false; string? help = null;
        if (macro.HasValidation)
        {
            try
            {
                using var json = JsonDocument.Parse(await InvokeAsync(macroIndex, "validate", invocation, cancellationToken).ConfigureAwait(false));
                enabled = json.RootElement.TryGetProperty("first", out var first) && first.ValueKind is not JsonValueKind.Null and not JsonValueKind.False;
                if (json.RootElement.TryGetProperty("second", out var second) && second.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    help = second.ToString();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { enabled = false; invocation.Services.Log($"Macro validation failed: {e}\n", 1); }
        }
        if (macro.HasToggle)
        {
            try
            {
                using var json = JsonDocument.Parse(await InvokeAsync(macroIndex, "isactive", invocation, cancellationToken).ConfigureAwait(false));
                active = json.RootElement.TryGetProperty("first", out var first) && first.ValueKind is not JsonValueKind.Null and not JsonValueKind.False;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { invocation.Services.Log($"Macro toggle callback failed: {e}\n", 1); }
        }
        return new(enabled, help, active);
    }

    public async ValueTask<IReadOnlyList<AutomationLine>> ConfigureFilterAsync(int filterIndex, AutomationInvocation invocation, CancellationToken cancellationToken)
    {
        if (!_filters.Single(f => f.Index == filterIndex).HasConfiguration) return [];
        using var json = JsonDocument.Parse(await InvokeAsync(filterIndex, "config", invocation, cancellationToken).ConfigureAwait(false));
        if (!json.RootElement.TryGetProperty("first", out var controls) || controls.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Cannot create export configuration from a non-table value.");
        return Values(controls).Select(v => Line(v, default)).ToArray();
    }

    public async ValueTask RunFilterAsync(int filterIndex, AutomationInvocation invocation, IReadOnlyDictionary<string, object?> settings, CancellationToken cancellationToken)
    {
        _ = _filters.Single(f => f.Index == filterIndex);
        await InvokeAsync(filterIndex, "run", invocation, cancellationToken, settings).ConfigureAwait(false);
    }

    private async ValueTask<string> InvokeAsync(int index, string method, AutomationInvocation invocation, CancellationToken cancellationToken, IReadOnlyDictionary<string, object?>? settings = null)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _mode = method == "run" && _filters.Any(f => f.Index == index) ? "filter" : method;
            _invocation = invocation; _cancellation = cancellationToken; _reads.Clear(); _templates.Clear(); _nextRead = 0;
            var result = await Task.Run(() => Run($"return __yoake_invoke({index},{Literal(method)},{Literal(settings)},{Literal(invocation.Diagnostics is not null)},{Literal(invocation.Services.TraceLevel)})", "@" + Path, cancellationToken) ?? "{}", cancellationToken).ConfigureAwait(false);
            using var json = JsonDocument.Parse(result);
            if (json.RootElement.TryGetProperty("cancelled", out var cancelled) && cancelled.ValueKind == JsonValueKind.True)
                throw new OperationCanceledException("Automation script cancelled execution.");
            return result;
        }
        finally { _invocation = null; _mode = null; _reads.Clear(); _templates.Clear(); _gate.Release(); }
    }

    private string? Run(string source, string name, CancellationToken cancellationToken)
    {
        var diagnostics = _invocation?.Diagnostics;
        var started = diagnostics?.Start() ?? 0;
        cancellationToken.ThrowIfCancellationRequested();
        if(_paths.IsModern)ResetCancellationModern(_runtime);else ResetCancellation(_runtime);
        using var registration = cancellationToken.Register(() => {if(_paths.IsModern)CancelModern(_runtime);else Cancel(_runtime);});
        var bytes = Encoding.UTF8.GetBytes(source);
        IntPtr pointer;
        var status = _paths.IsModern ? ExecuteModern(_runtime,bytes,bytes.Length,name,out pointer) : Execute(_runtime,bytes,bytes.Length,name,out pointer);
        var result = pointer == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(pointer);
        diagnostics?.Finish("provider.execute", started);
        cancellationToken.ThrowIfCancellationRequested();
        if (_deferred) throw new AutomationDependencyDeferredException();
        if (status != 0) throw new InvalidOperationException($"Automation script '{Path}' failed:\n{result}");
        return result;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe IntPtr Dispatch(IntPtr owner, IntPtr request, int length, int* responseLength)
    {
        *responseLength = 0;
        var response = IntPtr.Zero;
        AutomationDiagnostics? diagnostics = null;
        long started = 0;
        try
        {
            byte[] data;
            try
            {
                var script = (LuaAutomationScript)GCHandle.FromIntPtr(owner).Target!;
                diagnostics = script._invocation?.Diagnostics;
                started = diagnostics?.Start() ?? 0;
                var bytes = new ReadOnlySpan<byte>((void*)request, length);
                object?[] values;
                if (bytes.Length == 0) throw new ArgumentException("Empty Automation request.");
                if (bytes[0] == (byte)'F')
                {
                    var handling = diagnostics?.Start() ?? 0;
                    values = script.HandleScalar(bytes);
                    diagnostics?.Finish(bytes[1] == 0 ? "host.subs_count" : "host.subs_read", handling);
                    diagnostics?.Finish("transport.scalar_request", started);
                }
                else if (bytes[0] == 2)
                {
                    var (op, args) = AutomationRequest.Decode(bytes);
                    diagnostics?.Finish("transport.binary_request_decode", started);
                    var handling = diagnostics?.Start() ?? 0;
                    values = script.Handle(op, args);
                    diagnostics?.Finish("host." + op, handling);
                }
                else
                {
                    var reader = new Utf8JsonReader(bytes);
                    using var json = JsonDocument.ParseValue(ref reader);
                    diagnostics?.Finish("transport.json_parse", started);
                    var root = json.RootElement;
                    var op = root.GetProperty("op").GetString()!;
                    var handling = diagnostics?.Start() ?? 0;
                    values = script.Handle(op, root.GetProperty("args"));
                    diagnostics?.Finish("host." + op, handling);
                }
                var encoding = diagnostics?.Start() ?? 0;
                data = AutomationReply.Encode(values);
                diagnostics?.Finish("transport.binary_encode", encoding);
            }
            catch (Exception exception) { data = AutomationReply.Encode([], exception.Message); }
            response = Marshal.AllocCoTaskMem(data.Length);
            Marshal.Copy(data, 0, response, data.Length);
            *responseLength = data.Length;
            diagnostics?.Finish("transport.callback", started);
            return response;
        }
        catch
        {
            if (response != IntPtr.Zero) Marshal.FreeCoTaskMem(response);
            *responseLength = 0;
            return IntPtr.Zero; // Includes failures encoding an error/diagnostic.
        }
    }

    private object?[] HandleScalar(ReadOnlySpan<byte> bytes)
    {
        var subs = _invocation?.Subtitles ?? throw new InvalidOperationException("No active Automation subtitle context.");
        if (bytes.Length == 2 && bytes[1] == 0) return [subs.Count];
        if (bytes.Length == 10 && bytes[1] == 1)
        {
            var index = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(bytes[2..]));
            return ReadSubtitle(subs, CheckedInteger(index));
        }
        throw new ArgumentException("Invalid scalar Automation request.");
    }

    private object?[] ReadSubtitle(AutomationSubtitleDocument subs, int index)
    {
        var line = subs.Read(index); var id = ++_nextRead; _reads[id] = line;
        if (line["class"] is string kind && line["raw"] is string raw)
        {
            var key = (kind, raw);
            if (_templates.TryGetValue(key, out var previous))
            {
                if (previous is not null && !previous.SourceFieldNames.SequenceEqual(line.SourceFieldNames)) _templates[key] = null;
            }
            else _templates.Add(key, line);
        }
        var fields = new Dictionary<string, object?>(line.Fields, StringComparer.Ordinal);
        if (line["extra"] is IReadOnlyDictionary<string, string> extra)
            fields["extra"] = extra.ToDictionary(p => AutomationExtraCodec.ToHex(p.Key), p => AutomationExtraCodec.ToHex(p.Value), StringComparer.Ordinal);
        return [fields, id];
    }

    private object?[] Handle(string op, AutomationArgument args)
    {
        AutomationArgument Arg(int i) => args.TryGetProperty(i.ToString(CultureInfo.InvariantCulture), out var v) ? v : default;
        string Text(int i) => Arg(i).ValueKind is JsonValueKind.String or JsonValueKind.Number ? Arg(i).ToString() : throw new ArgumentException("Expected a string argument.");
        int Index(int i) => Integer(Arg(i));
        var subs = _invocation?.Subtitles;
        var services = _invocation?.Services;
        if (op.StartsWith("subs_", StringComparison.Ordinal) || op == "undo_point")
            if (subs is null) throw new InvalidOperationException("No active Automation subtitle context.");
        if (op is "subs_write" or "subs_delete" or "subs_deleterange" or "subs_append" or "subs_insert" or "undo_point")
            if (_mode is not ("run" or "filter")) throw new InvalidOperationException("Subtitles are read-only during validation and export configuration.");
        if (op == "undo_point" && _mode == "filter") throw new InvalidOperationException("Export filters cannot set undo points.");
        if ((op == "dialog" || op.StartsWith("file_dialog_", StringComparison.Ordinal)) && _mode != "run") throw new InvalidOperationException("This Automation invocation cannot open a dialog.");
        switch (op)
        {
            case "load_options": return [_guardDependencyControl, _loadDiagnostics is not null, _paths.IsModern];
            case "guard_dependency":
                GuardDependencyControl(Text(1));
                return [];
            case "load_profile":
                if (_loadDiagnostics is { } timings)
                    foreach (var sample in Arg(1).EnumerateObject()) timings.Record("lua." + sample.Name, sample.Value.GetDouble());
                return [];
            case "appearance_set":
                if (!_collectAppearance || ++_appearanceCalls > 128) return [false];
                try
                {
                    var scope = Text(1);
                    var target = Text(2);
                    var style = _appearanceReader.ReadStyle(Data(Arg(3)));
                    switch (scope)
                    {
                        case "script": _scriptStyle = style; break;
                        case "macro" when !string.IsNullOrWhiteSpace(target): _macroStyles[target] = style; break;
                        case "submenu" when !string.IsNullOrWhiteSpace(target): _submenuStyles[target] = style; break;
                        default: return [false];
                    }
                    return [true];
                }
                catch (Exception exception) when (exception is FormatException or ArgumentException or IOException or UnauthorizedAccessException or System.Xml.XmlException)
                {
                    _platformServices?.Log($"Appearance for '{Path}': {exception.Message}", 1);
                    return [false];
                }
            case "appearance_error":
                if (_collectAppearance && _appearanceCalls++ < 128) _platformServices?.Log($"Appearance for '{Path}': {Text(1)}", 1);
                return [];
            case "diagnostics":
                var samples = Arg(1);
                foreach (var sample in Arg(1).EnumerateObject())
                    if (sample.Name is not ("calls" or "compilations"))
                        _invocation?.Diagnostics?.Record("lua." + sample.Name, sample.Value.GetDouble(),
                            sample.Name == "compile" ? samples.GetProperty("compilations").GetInt64() : samples.GetProperty("calls").GetInt64());
                return [];
            case "read_file":
                var file = Text(1);
                if (_initialSource is { } source && string.Equals(file, Path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    _initialSource = null;
                    return [source];
                }
                GuardDependencyControl(file);
                return [File.ReadAllText(file, new UTF8Encoding(false, true)).TrimStart('\uFEFF')];
            case "include_path":
                var include = Text(1);
                var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (_initialSource is { } && string.Equals(include, Path, pathComparison)) return [Path];
                GuardDependencyControl(include);
                return [_paths.ResolveInclude(include)];
            case "package_path": return [_paths.PackagePath];
            case "package_cpath": return [_paths.PackageCPath];
            case "native_library":
                return [_paths.ResolveNativeLibrary(Text(1), Arg(2).ValueKind == JsonValueKind.String ? Text(2) : null,
                    Arg(3).GetBoolean())];
            case "module_path":
                var module = Text(1);
                GuardDependencyControl(module);
                return [_paths.ResolveModule(module, Text(2))];
            case "decode_path": return [services?.DecodePath(_paths.RewriteProfilePath(Text(1))) ?? _paths.DecodePath(Text(1))];
            case "register_macro":
                var name = Text(2);
                if (!_names.Add(name)) throw new ArgumentException($"A macro named '{name}' is already defined in script '{Path}'.");
                _macros.Add(new(Index(1), name, Text(3), Arg(4).GetBoolean(), Arg(5).GetBoolean())); return [];
            case "register_filter": _filters.Add(new(Index(1), Text(2), Text(3), Index(6), Arg(4).GetBoolean())); return [];
            case "selection": return [_invocation!.SelectedLines, _invocation.ActiveLine];
            case "subs_count": return [subs!.Count];
            case "subs_script_resolution": return [subs!.ScriptResolution.Width,subs.ScriptResolution.Height];
            case "subs_read": return ReadSubtitle(subs!, Index(1));
            case "subs_write":
                subs!.Write(Index(1), Arg(2).ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : Line(Arg(2), Arg(3), writing: true)); return [];
            case "subs_delete":
                var indexes = Arg(1).ValueKind == JsonValueKind.Object ? Values(Arg(1)).Select(Integer) : Values(args).Select(Integer);
                subs!.Delete(indexes.ToArray()); return [];
            case "subs_deleterange": subs!.DeleteRange(Index(1), Index(2)); return [];
            case "subs_append": case "subs_insert":
                var table = Arg(1); var provenance = Arg(2); var count = table.GetProperty("n").GetInt32();
                var offset = op == "subs_insert" ? 2 : 1;
                List<AutomationLine> lines = [];
                var legacyAppend = !_paths.IsModern && (op == "subs_append" ||
                    op == "subs_insert" && Integer(table.GetProperty("1")) == subs!.Count+1);
                try
                {
                    for (var i = offset; i <= count; i++)
                    {
                        var key = i.ToString(CultureInfo.InvariantCulture);
                        lines.Add(Line(table.GetProperty(key), provenance.TryGetProperty(key, out var token) ? token : default, writing: true));
                    }
                }
                catch when (legacyAppend)
                {
                    subs!.AppendLegacy(lines.ToArray());
                    throw;
                }
                if (legacyAppend) subs!.AppendLegacy(lines.ToArray());
                else if (op == "subs_insert") subs!.Insert(Integer(table.GetProperty("1")), lines.ToArray());
                else subs!.Append(lines.ToArray());
                return [];
            case "undo_point": subs!.SetUndoPoint(Text(1)); return [];
            case "karaoke": return [AutomationKaraokeParser.Parse(Line(Arg(1), default))
                .ToDictionary(p => int.Parse(p.Key, CultureInfo.InvariantCulture), p => p.Value)];
            case "is_cancelled": return [_cancellation.IsCancellationRequested];
            case "progress": services!.ReportProgress(NullableNumber(Arg(1)), NullableText(Arg(2)), NullableText(Arg(3))); return [];
            case "log": services!.Log(Text(1), Index(2)); return [];
            case "file_name": return [services?.FileName];
            case "project_properties": return [services?.ProjectProperties];
            case "gettext": return [services?.Translate(Text(1)) ?? Text(1)];
            case "frame_from_ms": return [services?.FrameFromMilliseconds(Index(1))];
            case "ms_from_frame": return [services?.MillisecondsFromFrame(Index(1))];
            case "keyframes": return [services?.Keyframes];
            case "video_size":
                return services?.VideoSize is { } size ? [size.Width, size.Height, size.AspectRatio, size.AspectRatioMode] : [null];
            case "text_extents":
                var measuredStyle = Line(Arg(1), default); AutomationSubtitleDocument.ValidateStyle(measuredStyle);
                var metrics = services?.MeasureText(measuredStyle, Text(2), !_paths.IsModern) ?? WindowsAutomationTextMeasurer.Measure(measuredStyle, Text(2), legacy: !_paths.IsModern);
                return [metrics.Width, metrics.Height, metrics.Descent, metrics.ExternalLeading];
            case "clipboard_get": return [(services ?? _platformServices)?.ClipboardGet()];
            case "clipboard_set": return [(services ?? _platformServices)?.ClipboardSet(Text(1)) ?? false];
            case "file_dialog_open": case "file_dialog_save":
                static bool Truth(AutomationArgument v) => v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False);
                var save = op == "file_dialog_save";
                var multiple = !save && Truth(Arg(5));
                var mustExist = !save && (Arg(6).ValueKind is JsonValueKind.Null or JsonValueKind.Undefined || Truth(Arg(6)));
                var paths = services!.PickFiles(new(Text(1), Text(2), Text(3), Text(4), save, multiple, mustExist, save && !Truth(Arg(5))), _cancellation);
                return [multiple ? paths : paths?.FirstOrDefault() as object];
            case "dialog":
                var controls = Values(Arg(1)).Select(v => Line(v, default)).ToArray();
                var buttons = Arg(2).ValueKind == JsonValueKind.Object ? Values(Arg(2)).Select(v => v.ToString()).ToArray() : null;
                var ids = Arg(3).ValueKind == JsonValueKind.Object ? Arg(3).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ToString()) : null;
                var dialog = services!.DisplayDialog(new(controls, buttons, ids) { Appearance = _invocation?.DialogAppearance }, _cancellation);
                return [dialog.Button, dialog.Values];
            default: throw new NotSupportedException($"Automation API '{op}' is not implemented yet.");
        }
    }

    private void GuardDependencyControl(string name)
    {
        if (!_guardDependencyControl || !AutomationCompatibilityClassifier.IsDependencyControl(name)) return;
        _deferred = true;
        // A Lua pcall may consume the transport error. Keep the native count hook
        // armed and reject this result even if the master returns successfully.
        if (_paths.IsModern) CancelModern(_runtime);
        else Cancel(_runtime);
        throw new AutomationDependencyDeferredException();
    }

    private AutomationLine Line(AutomationArgument table, AutomationArgument token, bool writing = false)
    {
        if (table.ValueKind != JsonValueKind.Object) throw new ArgumentException("Can't convert a non-table value to AssEntry.");
        AutomationLine? template = null;
        if (token.ValueKind == JsonValueKind.Number) _reads.TryGetValue(Integer(token), out template);
        // Unmodified utils.table.copy does not copy a weak-table identity. The
        // exact raw source field survives it and carries the source schema and
        // unknown fields into generated copies without leaking private fields.
        if (template is null && table.TryGetProperty("class", out var kind) && kind.ValueKind == JsonValueKind.String &&
            table.TryGetProperty("raw", out var raw) && raw.ValueKind == JsonValueKind.String)
        {
            if (_templates.TryGetValue((kind.GetString()!, raw.GetString()!), out template) && template is null && writing)
                throw new ArgumentException("Copied subtitle line has ambiguous ASS Format provenance. Use the original detached line table to preserve unknown fields.");
        }
        var line = template?.Copy() ?? new AutomationLine();
        line.Fields.Clear();
        foreach (var pair in table.EnumerateObject())
            line[pair.Name] = pair.Value.ValueKind switch
            {
                JsonValueKind.String => pair.Value.GetString(), JsonValueKind.Number => pair.Value.GetDouble(),
                JsonValueKind.True => true, JsonValueKind.False => false, JsonValueKind.Null => null,
                JsonValueKind.Object when pair.Name == "extra" => pair.Value.EnumerateObject().ToDictionary(p => AutomationExtraCodec.FromHex(p.Name), p => AutomationExtraCodec.FromHex(p.Value.GetString()!), StringComparer.Ordinal),
                JsonValueKind.Object => Data(pair.Value),
                _ => throw new ArgumentException($"Unsupported field '{pair.Name}'.")
            };
        return line;
    }

    private static IEnumerable<AutomationArgument> Values(AutomationArgument table) => table.EnumerateObject()
        .Where(p => p.Name != "n").OrderBy(p => int.TryParse(p.Name, out var i) ? i : int.MaxValue).Select(p => p.Value);
    private static object? Data(AutomationArgument value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().ToDictionary(p => p.Name, p => Data(p.Value), StringComparer.Ordinal),
        JsonValueKind.String => value.GetString(), JsonValueKind.Number => value.GetDouble(),
        JsonValueKind.True => true, JsonValueKind.False => false, JsonValueKind.Null => null,
        _ => throw new ArgumentException("Unsupported Automation data value.")
    };
    private static int Integer(AutomationArgument element)
    {
        double n;
        if (element.ValueKind == JsonValueKind.Number) n = element.GetDouble();
        else if (element.ValueKind == JsonValueKind.String && double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) n = parsed;
        else throw new ArgumentException("Expected numeric Automation argument.");
        return CheckedInteger(n);
    }
    private static int CheckedInteger(double n)
    {
        if (!double.IsFinite(n) || n < int.MinValue || n > int.MaxValue) throw new ArgumentException("Automation integer out of range.");
        return (int)n;
    }
    private static double? NullableNumber(AutomationArgument v) => v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    private static string? NullableText(AutomationArgument v) => v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString() : null;

    // Data-only Lua literals. Strings are byte-escaped; input cannot become code.
    private static string Literal(object? value)
    {
        switch (value)
        {
            case null: return "nil";
            case string text:
                var output = new StringBuilder("\"");
                foreach (var b in Encoding.UTF8.GetBytes(text)) output.Append('\\').Append(b.ToString("D3", CultureInfo.InvariantCulture));
                return output.Append('"').ToString();
            case bool b: return b ? "true" : "false";
            case int n: return n.ToString(CultureInfo.InvariantCulture);
            case long n: return n.ToString(CultureInfo.InvariantCulture);
            case double n when double.IsFinite(n): return n.ToString("G17", CultureInfo.InvariantCulture);
            case IReadOnlyDictionary<string, object?> fields: return "{" + string.Join(',', fields.Select(p => "[" + Literal(p.Key) + "]=" + Literal(p.Value))) + "}";
            case IReadOnlyDictionary<string, string> fields: return "{" + string.Join(',', fields.Select(p => "[" + Literal(p.Key) + "]=" + Literal(p.Value))) + "}";
            case IReadOnlyDictionary<int, object?> fields: return "{" + string.Join(',', fields.Select(p => "[" + Literal(p.Key) + "]=" + Literal(p.Value))) + "}";
            case IReadOnlyList<int> array: return "{" + string.Join(',', array.Select(n => Literal(n))) + "}";
            case IReadOnlyList<string> array: return "{" + string.Join(',', array.Select(n => Literal(n))) + "}";
            default: throw new ArgumentException("Unsupported Automation host response value.");
        }
    }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            if (_disposed) return;
            _disposed = true; if(_paths.IsModern)DestroyModern(_runtime);else Destroy(_runtime); _runtime = IntPtr.Zero;
            if (_owner.IsAllocated) _owner.Free();
            _reads.Clear(); _templates.Clear(); _macros.Clear(); _filters.Clear();
        }
        finally { _gate.Release(); }
    }

    [LibraryImport("yoake-automation.dll", EntryPoint = "ya_create_v3")]
    private static partial IntPtr Create(IntPtr callback, IntPtr context);
    [LibraryImport("yoake-automation.dll", EntryPoint = "ya_execute", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Execute(IntPtr runtime, byte[] source, int length, string name, out IntPtr result);
    [LibraryImport("yoake-automation.dll", EntryPoint = "ya_cancel")]
    private static partial void Cancel(IntPtr runtime);
    [LibraryImport("yoake-automation.dll", EntryPoint = "ya_reset_cancellation")]
    private static partial void ResetCancellation(IntPtr runtime);
    [LibraryImport("yoake-automation.dll", EntryPoint = "ya_destroy")]
    private static partial void Destroy(IntPtr runtime);
    [LibraryImport("yoake-automation-modern.dll", EntryPoint = "ya_create_v3")]
    private static partial IntPtr CreateModern(IntPtr callback, IntPtr context);
    [LibraryImport("yoake-automation-modern.dll", EntryPoint = "ya_execute", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int ExecuteModern(IntPtr runtime, byte[] source, int length, string name, out IntPtr result);
    [LibraryImport("yoake-automation-modern.dll", EntryPoint = "ya_cancel")]
    private static partial void CancelModern(IntPtr runtime);
    [LibraryImport("yoake-automation-modern.dll", EntryPoint = "ya_reset_cancellation")]
    private static partial void ResetCancellationModern(IntPtr runtime);
    [LibraryImport("yoake-automation-modern.dll", EntryPoint = "ya_destroy")]
    private static partial void DestroyModern(IntPtr runtime);
}
