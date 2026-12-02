using System.Security.Cryptography;
using System.Text;
using Yoake.Core.Commands;

namespace Yoake.Core.Automation;

public sealed record AutomationMacroBinding(string CommandId, IAutomationScript Script, AutomationMacro Macro, AutomationValidation Validation);

// Owned by a workspace controller. All registration/state changes occur on the
// caller's application dispatcher; Lua execution remains behind the provider.
public sealed class AutomationCommandCatalog : IDisposable
{
    private sealed record Registration(Guid? DocumentId, string Path, IAutomationScript Script, IReadOnlyDictionary<string, AutomationMacro> Macros);
    private readonly CommandRegistry _registry;
    private readonly Func<AutomationMacroBinding, CommandInvocation, CancellationToken, ValueTask> _execute;
    private readonly Dictionary<(Guid? Scope, string Path), Registration> _scripts = [];
    private readonly Dictionary<string, AppCommand> _commands = new(StringComparer.Ordinal);
    private readonly Dictionary<(Guid Document, string Command), (IAutomationScript Script, AutomationValidation State)> _validation = [];
    private readonly HashSet<Guid> _busy = [];
    private bool _disposed;
    public event EventHandler? Changed;

    public AutomationCommandCatalog(CommandRegistry registry,
        Func<AutomationMacroBinding, CommandInvocation, CancellationToken, ValueTask> execute)
    {
        _registry = registry; _execute = execute;
    }

    public static string CommandId(string path, string name)
    {
        var normalized = Normalize(path);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
        return $"automation/lua/{hash}/{Uri.EscapeDataString(name)}";
    }
    private static string Normalize(string path) => OperatingSystem.IsWindows()
        ? System.IO.Path.GetFullPath(path).ToUpperInvariant() : System.IO.Path.GetFullPath(path);

    // The caller owns interpreter leases. Registry publication happens once
    // after all registrations for this batch have been validated.
    public void SetScript(Guid? documentId, string path, IAutomationScript? script) =>
        SetScripts(documentId, [(path, script)], replaceScope: false);

    public void SetScripts(Guid? documentId, IReadOnlyList<(string Path, IAutomationScript? Script)> scripts,
        bool replaceScope, Action? commitOwners = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var updates = scripts.Select(item => (Path: Normalize(item.Path), Registration: Prepare(item.Path, item.Script))).ToArray();
        if (replaceScope)
            foreach (var key in _scripts.Keys.Where(key => key.Scope == documentId).ToArray()) _scripts.Remove(key);
        foreach (var (path, registration) in updates)
        {
            if (registration is not null) _scripts[(documentId, path)] = registration;
            else _scripts.Remove((documentId, path));
        }
        foreach (var key in _validation.Keys.Where(k => k.Document == documentId || documentId is null).ToArray())
            if (!ReferenceEquals(Resolve(key.Document, key.Command)?.Script, _validation[key].Script)) _validation.Remove(key);
        commitOwners?.Invoke();
        Rebuild();

        Registration? Prepare(string path, IAutomationScript? script)
        {
            if (script is null) return null;
            var macros = script.Macros.ToDictionary(macro => CommandId(path, macro.Name), StringComparer.Ordinal);
            foreach (var id in macros.Keys)
                if (_registry.TryGet(id, out _) && !_commands.ContainsKey(id))
                    throw new InvalidOperationException($"Automation command ID '{id}' is owned by another controller.");
            return new(documentId, Normalize(path), script, macros);
        }
    }

    public void RemoveDocument(Guid documentId)
    {
        foreach (var key in _scripts.Keys.Where(k => k.Scope == documentId).ToArray()) _scripts.Remove(key);
        foreach (var key in _validation.Keys.Where(k => k.Document == documentId).ToArray()) _validation.Remove(key);
        _busy.Remove(documentId); Rebuild();
    }

    public IReadOnlyList<AutomationMacroBinding> Macros(Guid documentId) => _scripts.Values
        .Where(r => r.DocumentId is null || r.DocumentId == documentId)
        .SelectMany(r => r.Macros.Keys)
        .Distinct(StringComparer.Ordinal).Select(id => Resolve(documentId, id)!).Where(b => b is not null)
        .OrderBy(b => b.Script.Metadata.Name, StringComparer.CurrentCulture).ThenBy(b => b.Macro.Name, StringComparer.CurrentCulture).ToArray();

    public bool IsBusy(Guid documentId) => _busy.Contains(documentId);
    public void UpdateValidation(Guid documentId, AutomationMacroBinding binding, AutomationValidation state)
    {
        if (Resolve(documentId, binding.CommandId)?.Script != binding.Script) return;
        _validation[(documentId, binding.CommandId)] = (binding.Script, state);
        Notify();
    }

    private AutomationMacroBinding? Resolve(Guid documentId, string id)
    {
        foreach (var registration in _scripts.Values.Where(r => r.DocumentId is null || r.DocumentId == documentId)
                     .OrderByDescending(r => r.DocumentId.HasValue))
                if (registration.Macros.TryGetValue(id, out var macro))
                {
                    var state = _validation.TryGetValue((documentId, id), out var cached) && ReferenceEquals(cached.Script, registration.Script)
                        ? cached.State : new AutomationValidation(!macro.HasValidation, null, false);
                    return new(id, registration.Script, macro, state);
                }
        return null;
    }

    private void Rebuild()
    {
        var desired = _scripts.Values.SelectMany(r => r.Macros.Select(m => (Id: m.Key, Macro: m.Value)))
            .GroupBy(p => p.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Macro, StringComparer.Ordinal);
        foreach (var id in _commands.Keys.Where(id => !desired.ContainsKey(id)).ToArray())
        {
            _registry.Unregister(_commands[id]); _commands.Remove(id);
        }
        foreach (var (id, macro) in desired)
        {
            if (_commands.ContainsKey(id)) continue;
            var command = new AppCommand(new(id, macro.Name, macro.Description, "Automation"),
                async (invocation, token) =>
                {
                    if (invocation.Context.DocumentId is not { } doc || Resolve(doc, id) is not { } binding || !_busy.Add(doc)) return;
                    Notify();
                    try { await _execute(binding, invocation, token); }
                    finally { _busy.Remove(doc); Notify(); }
                },
                context => context.DocumentId is { } doc && !_busy.Contains(doc) && Resolve(doc, id)?.Validation.Enabled == true,
                context => context.DocumentId is { } doc && Resolve(doc, id)?.Validation.Active == true);
            _registry.Register(command); _commands[id] = command;
        }
        Notify();
    }

    private void Notify() { Changed?.Invoke(this, EventArgs.Empty); _registry.NotifyStateChanged(); }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        foreach (var command in _commands.Values) _registry.Unregister(command);
        _commands.Clear(); _scripts.Clear(); _validation.Clear(); _busy.Clear(); Notify();
    }
}
