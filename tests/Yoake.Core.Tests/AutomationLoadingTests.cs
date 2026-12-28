using Yoake.Core.Automation;

namespace Yoake.Core.Tests;

public sealed class AutomationLoadingTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "yoake-loader-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("require 'l0.DependencyControl'", true)]
    [InlineData("local get = require\nlocal module = [[l0.DependencyControl]]\npcall(get, module)", true)]
    [InlineData("get = require\nok, dep = pcall get, 'l0.DependencyControl'", true)]
    [InlineData("include [[l0/DependencyControl/init.lua]]", true)]
    [InlineData("require 'aegisub.lfs'", false)]
    [InlineData("-- require 'l0.DependencyControl'\nlocal text = \"require 'l0.DependencyControl'\"", false)]
    [InlineData("print('DependencyControl')\nanother.require 'l0.DependencyControl'", false)]
    public void DependencyClassificationDoesNotChangeAnExplicitCompatibilityChoice(string source, bool usesDependency)
    {
        var result = AutomationCompatibilityClassifier.Inspect(source, modernDirectory: true, AutomationCompatibility.Aegisub322);
        Assert.Equal(usesDependency, result.UsesDependencyControl);
        Assert.True(result.ExplicitCompatibility);
        Assert.Equal(AutomationCompatibility.Aegisub322, result.Compatibility);
    }

    [Fact]
    public async Task OrdinaryResultsPublishInOrderBeforeSequentialDependencyInitialization()
    {
        var slow = Gate();
        var first = Gate();
        var ordinaryWorkerStarted = Gate();
        var dependencyStarted = Gate();
        var finishDependency = Gate();
        var failures = new List<AutomationLoadProgress>();
        var publication = new List<string>();
        var paths = new[] { Write("01-fast.lua"), Write("02-slow.moon"), Write("03-broken.lua"),
            Write("04-dynamic.lua"), Write("00-dep.lua", "require 'l0.DependencyControl'"), Write("05-dep.lua", "require 'l0.DependencyControl'") };
        var provider = new Provider(async (source, allow, token) =>
        {
            var file = Path.GetFileName(source.Path);
            switch (file)
            {
                case "01-fast.lua": await ordinaryWorkerStarted.Task.WaitAsync(token); break;
                case "02-slow.moon": ordinaryWorkerStarted.SetResult(); await slow.Task.WaitAsync(token); break;
                case "03-broken.lua": throw new InvalidOperationException("fixture failure");
                case "04-dynamic.lua" when !allow: throw new AutomationDependencyDeferredException();
                case "00-dep.lua": dependencyStarted.SetResult(); await finishDependency.Task.WaitAsync(token); break;
            }
            return new Script(source.Path);
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var load = Run(provider, paths, true, results =>
        {
            foreach (var result in results) publication.Add(Path.GetFileName(result.Path));
            if (publication.Contains("01-fast.lua")) first.TrySetResult();
        }, progress => failures.Add(progress), timeout.Token);

        await first.Task.WaitAsync(timeout.Token);
        Assert.Equal(new[] { "01-fast.lua" }, publication);
        Assert.False(dependencyStarted.Task.IsCompleted);
        slow.SetResult();
        await dependencyStarted.Task.WaitAsync(timeout.Token);
        Assert.Equal(new[] { "01-fast.lua", "02-slow.moon", "03-broken.lua" }, publication.Take(3));
        Assert.Equal(1, provider.ActiveDependencies);
        finishDependency.SetResult();
        await load;
        Assert.Equal(new[] { "01-fast.lua", "02-slow.moon", "03-broken.lua", "04-dynamic.lua", "00-dep.lua", "05-dep.lua" }, publication);
        Assert.Equal(1, provider.MaxDependencies);
        Assert.Equal(2, provider.MaxOrdinary);
        Assert.Equal(1, failures.Last().Failed);
        Assert.Equal(6, failures.Last().Completed);
    }

    [Fact]
    public async Task AutoloadKeepsOnePackageAndSkipsIdenticalDownloadCopies()
    {
        var user = Write("Script.moon", "-- user version");
        var copy = Write("Script (4).moon", "-- user version");
        var older = Write("Other filename.moon", "-- package installed elsewhere");
        var unrelated = Write("Script (5).moon", "-- unrelated script");
        var module = Write("library.moon", "return {}");
        var log = new List<string>();
        var loaded = new List<AutomationLoadResult>();
        var provider = new Provider((source, _, _) => ValueTask.FromResult<IAutomationScript>(
            new Script(source.Path, source.Path == user || source.Path == older ? "fixture.package" : null,
                source.Path != module)));
        await new AutomationLoading(provider, 2, false, message => log.Add(message), autoload: true).RunAsync(
            (_, _) => [user, copy, older, unrelated, module], path => new(path, []), (_, _) => null, false,
            results => { foreach (var result in results) { result.Published = true; loaded.Add(result); } },
            _ => { }, CancellationToken.None);
        try
        {
            Assert.Equal(new[] { user, unrelated }, loaded.Select(result => result.Path));
            Assert.Contains(log, message => message.Contains("identical copy") && message.Contains(copy));
            Assert.Contains(log, message => message.Contains("fixture.package") && message.Contains(older));
            Assert.Contains(log, message => message.Contains("no macros or export filters") && message.Contains(module));
        }
        finally
        {
            foreach (var result in loaded) result.Script?.Dispose();
        }
    }

    [Fact]
    public async Task CancelledReplacementDisposesReadyInterpretersWithoutPublishing()
    {
        var initialized = Gate();
        var waiting = Gate();
        var retained = new Script(Write("ready.lua"));
        var paths = new[] { retained.Path, Write("waiting.lua") };
        var provider = new Provider(async (source, _, token) =>
        {
            if (source.Path == retained.Path)
            {
                initialized.SetResult();
                return retained;
            }
            waiting.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        });
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var published = 0;
        var batch = Run(provider, paths, false, _ => published++, _ => { }, cancellation.Token);
        await Task.WhenAll(initialized.Task, waiting.Task).WaitAsync(cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => batch);
        Assert.Equal(0, published);
        Assert.True(retained.Disposed);
    }

    [Fact]
    public async Task EmptyReplacementStillPublishesAnEmptyCollection()
    {
        var published = 0;
        await Run(new Provider((_, _, _) => throw new InvalidOperationException()), [], false,
            results => { Assert.Empty(results); published++; }, _ => { }, CancellationToken.None);
        Assert.Equal(1, published);
    }

    private Task Run(Provider provider, string[] paths, bool progressive, Action<IReadOnlyList<AutomationLoadResult>> publish,
        Action<AutomationLoadProgress> progress, CancellationToken token) =>
        new AutomationLoading(provider, 2, false, _ => { }).RunAsync((_, _) => paths, path => new(path, []),
            (_, _) => null, progressive, publish, progress, token);

    private string Write(string name, string source = "")
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, source);
        return path;
    }

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    private sealed class Provider(Func<AutomationLoadSource, bool, CancellationToken, ValueTask<IAutomationScript>> load) : IAutomationRuntimeProvider
    {
        private readonly object _gate = new();
        private int _ordinary, _dependencies;
        public int MaxOrdinary { get; private set; }
        public int MaxDependencies { get; private set; }
        public int ActiveDependencies { get { lock (_gate) return _dependencies; } }
        public ValueTask<IAutomationScript> LoadAsync(string path, AutomationPathResolver paths, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The prepared source must be reused.");
        public async ValueTask<IAutomationScript> LoadPreparedAsync(AutomationLoadSource source, IAutomationHostServices? platformServices,
            bool allowDependencyControl, AutomationDiagnostics? diagnostics, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (allowDependencyControl) MaxDependencies = Math.Max(++_dependencies, MaxDependencies);
                else MaxOrdinary = Math.Max(++_ordinary, MaxOrdinary);
            }
            try { return await load(source, allowDependencyControl, cancellationToken); }
            finally { lock (_gate) { if (allowDependencyControl) _dependencies--; else _ordinary--; } }
        }
    }

    private sealed class Script(string path, string? package = null, bool registersMacro = true) : IAutomationScript
    {
        public bool Disposed { get; private set; }
        public string Path => path;
        public AutomationScriptMetadata Metadata { get; } = new("fixture", "", "", "") { PackageId = package };
        public IReadOnlyList<AutomationMacro> Macros { get; } = registersMacro ? [new(1, "macro", "", false, false)] : [];
        public IReadOnlyList<AutomationExportFilter> Filters => [];
        public ValueTask<AutomationMacroResult> RunAsync(int macroIndex, AutomationInvocation invocation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public ValueTask<AutomationValidation> ValidateAsync(int macroIndex, AutomationInvocation invocation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public void Dispose() => Disposed = true;
    }
}
