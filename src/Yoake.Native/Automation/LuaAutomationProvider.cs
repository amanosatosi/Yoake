using System.Text;
using Yoake.Core.Automation;

namespace Yoake.Native.Automation;

public sealed class LuaAutomationProvider(string hostAdapterPath) : IAutomationRuntimeProvider
{
    private readonly AutomationArtworkCache _artwork = new();
    public ValueTask<IAutomationScript> LoadAsync(string path, AutomationPathResolver paths, CancellationToken cancellationToken)
        => LoadAsync(path, paths, null, cancellationToken);
    public async ValueTask<IAutomationScript> LoadAsync(string path, AutomationPathResolver paths, IAutomationHostServices? platformServices, CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            path = Path.GetFullPath(path);
            var source = File.ReadAllText(path, new UTF8Encoding(false, true)).TrimStart('\uFEFF');
            cancellationToken.ThrowIfCancellationRequested();
            var script = new LuaAutomationScript(path, paths.ForScriptSource(path, source), _artwork, platformServices);
            try
            {
                script.Initialize(File.ReadAllText(hostAdapterPath), source, cancellationToken);
                return (IAutomationScript)script;
            }
            catch { script.Dispose(); throw; }
        }, cancellationToken).ConfigureAwait(false);
    }
}
