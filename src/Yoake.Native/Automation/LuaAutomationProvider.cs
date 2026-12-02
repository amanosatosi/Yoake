using System.Text;
using Yoake.Core.Automation;

namespace Yoake.Native.Automation;

public sealed class LuaAutomationProvider(string hostAdapterPath) : IAutomationRuntimeProvider
{
    private readonly AutomationArtworkCache _artwork = new();
    private readonly Lazy<string> _adapter = new(() => File.ReadAllText(hostAdapterPath));
    public ValueTask<IAutomationScript> LoadAsync(string path, AutomationPathResolver paths, CancellationToken cancellationToken)
        => LoadAsync(path, paths, null, cancellationToken);
    public async ValueTask<IAutomationScript> LoadAsync(string path, AutomationPathResolver paths, IAutomationHostServices? platformServices, CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            path = Path.GetFullPath(path);
            var source = File.ReadAllText(path, new UTF8Encoding(false, true)).TrimStart('\uFEFF');
            cancellationToken.ThrowIfCancellationRequested();
            return LoadPrepared(paths.InspectSource(path, source), platformServices, true, null, cancellationToken);
        }, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask<IAutomationScript> LoadPreparedAsync(AutomationLoadSource source, IAutomationHostServices? platformServices,
        bool allowDependencyControl, AutomationDiagnostics? diagnostics, CancellationToken cancellationToken) =>
        // The bounded coordinator already dispatches initialization off the UI thread.
        ValueTask.FromResult(LoadPrepared(source, platformServices, allowDependencyControl, diagnostics, cancellationToken));

    private IAutomationScript LoadPrepared(AutomationLoadSource source, IAutomationHostServices? services, bool allowDependencyControl,
        AutomationDiagnostics? diagnostics, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        LuaAutomationScript script;
        using (diagnostics?.Measure("interpreter.create"))
            script = new LuaAutomationScript(source.Path, source.Paths, _artwork, services);
        try
        {
            script.Initialize(_adapter.Value, source.Source, token, allowDependencyControl, diagnostics);
            return script;
        }
        catch { script.Dispose(); throw; }
    }
}
