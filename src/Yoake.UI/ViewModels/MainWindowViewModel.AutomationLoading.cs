using System.Diagnostics;
using Yoake.Core.Automation;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly SemaphoreSlim _automationLoadGate = new(1, 1);
    private CancellationTokenSource? _automationReplacement;
    private bool _automationAutoloadAttempted;
    private AutomationLoadProgress? _automationLoadProgress;
    private readonly string? _automationLoadProfile = Environment.GetEnvironmentVariable("YOAKE_AUTOMATION_LOAD_PROFILE");
    private readonly int _automationLoadWorkers = AutomationLoading.WorkerCount(Environment.GetEnvironmentVariable("YOAKE_AUTOMATION_LOAD_WORKERS"));

    public AutomationLoadProgress? AutomationLoadingProgress => _automationLoadProgress;
    public bool AutomationLoadingVisible => _automationLoadProgress is not null;
    public bool AutomationLoadingBarVisible => _automationLoadProgress?.IsLoading == true;
    public bool AutomationLoadingIndeterminate => _automationLoadProgress?.Stage == AutomationLoadStage.Discovering;
    public bool AutomationLoadingFailed => _automationLoadProgress is { Failed: > 0 };
    public double AutomationLoadingPercent => _automationLoadProgress is { Total: > 0 } progress ? progress.Completed * 100d / progress.Total : 0;
    public string AutomationLoadingText => _automationLoadProgress switch
    {
        { Stage: AutomationLoadStage.Discovering } => "Finding Automation scripts…",
        { Stage: AutomationLoadStage.Ordinary } state => $"Loading Automation… {state.Completed}/{state.Total}",
        { Stage: AutomationLoadStage.DependencyControl } state => $"Loading DependencyControl… {state.Completed}/{state.Total}",
        { Failed: > 0 } state => $"{state.Failed} Automation { (state.Failed == 1 ? "failure" : "failures") }",
        { } => "Automation ready",
        _ => ""
    };
    public string AutomationLoadingTooltip => _automationLoadProgress is { } state
        ? string.Join('\n', state.Active.Concat(state.Failures).Prepend(AutomationLoadingText).Append("Open Automation Manager"))
        : "";

    private void SetAutomationLoadProgress(AutomationLoadProgress? status)
    {
        if (_disposed) return;
        _automationLoadProgress = status;
        foreach (var name in new[] { nameof(AutomationLoadingProgress), nameof(AutomationLoadingVisible), nameof(AutomationLoadingBarVisible),
            nameof(AutomationLoadingIndeterminate), nameof(AutomationLoadingFailed), nameof(AutomationLoadingPercent),
            nameof(AutomationLoadingText), nameof(AutomationLoadingTooltip) })
            OnPropertyChanged(name);
        if (status is { Stage: AutomationLoadStage.Finished, Failed: 0 }) _ = HideCompletedAutomationProgressAsync(status);
    }

    private async Task HideCompletedAutomationProgressAsync(AutomationLoadProgress status)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(2), _automationLifetime.Token); }
        catch (OperationCanceledException) { return; }
        if (ReferenceEquals(_automationLoadProgress, status)) SetAutomationLoadProgress(null);
    }

    private async Task RescanAutomationAsync(CancellationToken token)
    {
        if (_disposed) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token, _automationLifetime.Token);
        var superseded = _automationReplacement;
        _automationReplacement = request;
        superseded?.Cancel();
        _automationScanning = true;
        _registry.NotifyStateChanged();
        var entered = false;
        try
        {
            var configuration = CaptureAutomationLoading(null);
            await _automationLoadGate.WaitAsync(request.Token);
            entered = true;
            request.Token.ThrowIfCancellationRequested();
            var progressive = !_automationAutoloadAttempted && !_automationEntries.Any(item => item.DocumentId is null);
            _automationAutoloadAttempted = true;
            await ReloadAutomationSkinsAsync(request.Token);
            await RunAutomationLoadingAsync(configuration,
                (ct, report) => AutomationPathResolver.Discover(configuration.Directories, ct, report),
                progressive, results =>
                {
                    request.Token.ThrowIfCancellationRequested();
                    if (_disposed || !ReferenceEquals(_automationReplacement, request))
                        throw new OperationCanceledException(request.Token);
                    PublishAutomationAutoload(results, replace: !progressive);
                }, request.Token, autoload: true);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (ReferenceEquals(_automationReplacement, request)) SetAutomationLoadProgress(null);
        }
        finally
        {
            if (entered) _automationLoadGate.Release();
            if (ReferenceEquals(_automationReplacement, request))
            {
                _automationReplacement = null;
                _automationScanning = false;
                if (!_disposed) _registry.NotifyStateChanged();
            }
        }
    }

    private async Task ReloadAutomationScriptAsync(AutomationScriptItem item, CancellationToken token)
    {
        if (item.Loading || !_automationEntries.Contains(item) || _disposed) return;
        item.Loading = true;
        OnPropertyChanged(nameof(AutomationScripts));
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token, item.Lifetime.Token, _automationLifetime.Token);
        var entered = false;
        try
        {
            var configuration = CaptureAutomationLoading(item.DocumentId);
            await _automationLoadGate.WaitAsync(request.Token);
            entered = true;
            request.Token.ThrowIfCancellationRequested();
            await RunAutomationLoadingAsync(configuration, (_, _) => [item.Path], false, results =>
            {
                request.Token.ThrowIfCancellationRequested();
                if (_disposed || !_automationEntries.Contains(item)) throw new OperationCanceledException(request.Token);
                var result = results.Single();
                item.Loading = false;
                _automationCatalog.SetScripts(item.DocumentId, [(item.Path, result.Script ?? item.Script)], replaceScope: false,
                    () => InstallAutomationInterpreter(item, result));
                ScheduleAutomationValidation();
            }, request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (entered) SetAutomationLoadProgress(null);
        }
        catch (Exception error)
        {
            item.Error = error.ToString();
            if (!_disposed) LogAutomationLoading($"Automation reload '{item.Path}': {error}");
        }
        finally
        {
            if (entered) _automationLoadGate.Release();
            item.Loading = false;
            if (!_disposed) OnPropertyChanged(nameof(AutomationScripts));
        }
    }

    private void PublishAutomationAutoload(IReadOnlyList<AutomationLoadResult> results, bool replace)
    {
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var old = _automationEntries.Where(item => item.DocumentId is null).ToDictionary(item => item.Path, pathComparer);
        var updates = results.Select(result => (Item: old.GetValueOrDefault(result.Path) ?? new AutomationScriptItem(result.Path, null), Result: result))
            .ToArray();
        _automationCatalog.SetScripts(null, updates.Select(update => (update.Item.Path, update.Result.Script ?? update.Item.Script)).ToArray(), replace, () =>
        {
            if (replace) _automationEntries.RemoveAll(item => item.DocumentId is null);
            foreach (var (item, result) in updates)
            {
                InstallAutomationInterpreter(item, result);
                if (replace || !old.ContainsKey(item.Path)) _automationEntries.Add(item);
                old.Remove(item.Path);
            }
            if (replace)
                foreach (var removed in old.Values)
                {
                    removed.Interpreter?.Retire();
                    removed.Interpreter = null;
                    removed.Lifetime.Dispose();
                }
        });
        ScheduleAutomationValidation();
    }

    private void InstallAutomationInterpreter(AutomationScriptItem item, AutomationLoadResult result)
    {
        item.Error = result.Error?.ToString();
        if (result.Script is null) return;
        var previous = item.Interpreter;
        item.Interpreter = new(result.Script, QueueAutomationDisposal);
        result.Published = true;
        previous?.Retire();
    }

    private sealed record AutomationLoadingConfiguration(string[] Directories, string[] Includes, IReadOnlyDictionary<string, string> Tokens,
        Dictionary<string, AutomationCompatibility> Overrides, IAutomationRuntimeProvider Provider,
        Func<AutomationPathResolver, CancellationToken, IAutomationHostServices> PlatformServices);

    private AutomationLoadingConfiguration CaptureAutomationLoading(Guid? document)
    {
        var tokens = AutomationTokens(document);
        var resolver = new AutomationPathResolver(Path.Combine(AppContext.BaseDirectory, "context.lua"), [], tokens);
        return new(AutomationAutoloadDirectories.Select(resolver.DecodePath).ToArray(), AutomationIncludeDirectories.ToArray(), tokens,
            new(AutomationPreferences.CompatibilityOverrides, StringComparer.Ordinal), AutomationRuntimeProvider, CaptureAutomationPlatformServices());
    }

    private async Task RunAutomationLoadingAsync(AutomationLoadingConfiguration configuration,
        Func<CancellationToken, Action<string, Exception>, IReadOnlyList<string>> discover, bool progressive,
        Action<IReadOnlyList<AutomationLoadResult>> publish, CancellationToken token, bool autoload = false)
    {
        var profiling = _automationLoadProfile is "1" or "summary";
        var coordinator = new AutomationLoading(configuration.Provider, _automationLoadWorkers, profiling, LogAutomationLoading,
            detailedProfiling: _automationLoadProfile == "1", autoload: autoload);
        var cancellationStarted = 0L;
        using var registration = profiling ? token.Register(() => Interlocked.Exchange(ref cancellationStarted, Stopwatch.GetTimestamp())) : default;
        try
        {
            await coordinator.RunAsync(discover, path => new AutomationPathResolver(path, configuration.Includes, configuration.Tokens,
                configuration.Overrides.TryGetValue(AutomationScriptIdentity.ForPath(path), out var value) ? value : null),
                configuration.PlatformServices, progressive, publish, SetAutomationLoadProgress, token);
        }
        finally
        {
            var since = Interlocked.Read(ref cancellationStarted);
            if (profiling && since > 0)
                LogAutomationLoading(FormattableString.Invariant($"Automation cancellation drain: {Stopwatch.GetElapsedTime(since).TotalMilliseconds:F2} ms"));
        }
    }

    private void QueueAutomationDisposal(IAutomationScript script) => _ = Task.Run(() =>
    {
        try { script.Dispose(); }
        catch (Exception error) { LogAutomationLoading($"Automation disposal '{script.Path}': {error}"); }
    });

    internal void LogAutomationMenuLoad(long start)
    {
        if (_automationLoadProfile == "1")
            LogAutomationLoading(FormattableString.Invariant($"Automation menu rebuild: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms"));
    }

    private void LogAutomationLoading(string message)
    {
        try { _automationLog.Info(message); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
