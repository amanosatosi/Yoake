using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Yoake.Core.Automation;

public enum AutomationLoadStage { Discovering, Ordinary, DependencyControl, Finished }

public sealed record AutomationLoadProgress(AutomationLoadStage Stage, int Completed, int Total,
    string[] Active, string[] Failures, int Failed)
{
    public bool IsLoading => Stage != AutomationLoadStage.Finished;
}

public sealed record AutomationLoadResult(string Path, IAutomationScript? Script, Exception? Error)
{
    internal bool Deferred { get; init; }
    // The batch disposes unclaimed results, including when a generation is superseded.
    public bool Published { get; set; }
}

// Call on the publication dispatcher. Only source inspection and bounded
// initialization workers use the thread pool. The caller serializes batches.
public sealed class AutomationLoading(IAutomationRuntimeProvider provider, int workers,
    bool profiling, Action<string> log, bool detailedProfiling = true, bool autoload = false)
{
    private sealed record Candidate(string Path, AutomationLoadSource? Source, Exception? Error);
    public static int WorkerCount(string? value) => int.TryParse(value, out var count) && count is >= 1 and <= 4 ? count : 2;

    public async Task RunAsync(Func<CancellationToken, Action<string, Exception>, IReadOnlyList<string>> discover,
        Func<string, AutomationPathResolver> resolve, Func<AutomationPathResolver, CancellationToken, IAutomationHostServices?> services,
        bool progressive, Action<IReadOnlyList<AutomationLoadResult>> publish, Action<AutomationLoadProgress> progress,
        CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        var failures = new List<string>(8);
        var failed = 0;
        var attempted = 0;
        var firstMacro = false;
        var firstRegisteredMacro = false;
        var results = new List<AutomationLoadResult>();
        var publishedPackages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var bundledEntries = new Dictionary<string, string>(StringComparer.Ordinal);
        // Keep the arrays reachable if cancellation unwinds before publication.
        var stages = new List<AutomationLoadResult?[]>();
        var completed = false;
        try
        {
            progress(new(AutomationLoadStage.Discovering, 0, 0, [], [], 0));
            var candidates = await Task.Run(() =>
            {
                var discovery = Stopwatch.GetTimestamp();
                var paths = discover(token, Fail);
                Profile("enumeration", discovery, $"scripts={paths.Count}");
                var inspection = Stopwatch.GetTimestamp();
                var prepared = new List<Candidate>(paths.Count);
                var exact = new Dictionary<(string Name, string Source), string>();
                for (var i = 0; i < paths.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var path = paths[i];
                    try
                    {
                        var source = File.ReadAllText(path, new UTF8Encoding(false, true)).TrimStart('\uFEFF');
                        token.ThrowIfCancellationRequested();
                        if (autoload)
                        {
                            var resolver = resolve(path);
                            var name = Path.GetFileNameWithoutExtension(path);
                            var duplicateNumber = name.LastIndexOf(" (", StringComparison.Ordinal);
                            if (duplicateNumber >= 0 && name.EndsWith(')') &&
                                int.TryParse(name.AsSpan(duplicateNumber + 2, name.Length - duplicateNumber - 3), out _))
                                name = name[..duplicateNumber];
                            var identity = ((name + Path.GetExtension(path)).ToUpperInvariant(), source);
                            if (exact.TryGetValue(identity, out var existing))
                            {
                                log($"Automation skipped identical copy '{path}'; using '{existing}'.");
                                continue;
                            }
                            exact.Add(identity, path);
                            if (resolver.BundledAutoloadIdentity(path) is { } bundled &&
                                !bundledEntries.TryAdd(bundled, path))
                            {
                                log($"Automation skipped bundled alternative '{path}'; using '{bundledEntries[bundled]}'.");
                                continue;
                            }
                            prepared.Add(new(path, resolver.InspectSource(path, source, token), null));
                            continue;
                        }
                        prepared.Add(new(path, resolve(path).InspectSource(path, source, token), null));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
                    { prepared.Add(new(path, null, error)); }
                }
                Profile("inspection", inspection);
                return prepared;
            }, token);
            var ordinary = candidates.Where(item => item.Source?.Inspection.UsesDependencyControl != true).ToArray();
            var deferred = await StageAsync(ordinary, AutomationLoadStage.Ordinary, Math.Clamp(workers, 1, 4));
            if (deferred.Count > 0)
                log($"Automation loading: {deferred.Count} script(s) deferred after a runtime DependencyControl import.");
            var deferredPaths = deferred.ToHashSet(StringComparer.Ordinal);
            var dependencies = candidates.Where(item => item.Source?.Inspection.UsesDependencyControl == true || deferredPaths.Contains(item.Path)).ToArray();
            await StageAsync(dependencies, AutomationLoadStage.DependencyControl, 1);
            if (!progressive) Publish(results);
            token.ThrowIfCancellationRequested();
            completed = true;
            progress(new(AutomationLoadStage.Finished, attempted, attempted, [], failures.ToArray(), failed));
        }
        finally
        {
            var unclaimed = stages.SelectMany(stage => stage).Where(result => result is { Published: false, Script: not null })
                .Select(result => result!.Script!).ToArray();
            if (unclaimed.Length != 0) await Task.Run(() =>
            {
                foreach (var script in unclaimed)
                    try { script.Dispose(); }
                    catch (Exception error) { log($"Automation disposal '{script.Path}': {error.Message}"); }
            });
            Profile(completed ? "total" : token.IsCancellationRequested ? "cancelled" : "aborted", started, $"failed={failed}");
        }

        void Fail(string path, Exception error)
        {
            failed++;
            if (failures.Count < 12)
            {
                var detail = error.Message.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? error.GetType().Name;
                failures.Add($"{Path.GetFileName(path)}: {detail[..Math.Min(detail.Length, 240)]}");
            }
            log($"Automation loading '{path}': {error}");
        }

        void Profile(string phase, long since, string? detail = null)
        {
            if (profiling) log(FormattableString.Invariant($"Automation loading {phase}: {Stopwatch.GetElapsedTime(since).TotalMilliseconds:F2} ms {detail}"));
        }

        void Publish(IReadOnlyList<AutomationLoadResult> ready)
        {
            token.ThrowIfCancellationRequested();
            var publication = Stopwatch.GetTimestamp();
            publish(ready);
            firstRegisteredMacro |= ready.Any(result => result.Published && result.Script is { Macros.Count: > 0 });
            Profile("publication", publication, $"scripts={ready.Count}");
            if (!firstMacro && ready.Any(result => result.Published && result.Script?.Macros.Any(macro => !macro.HasValidation) == true))
            {
                firstMacro = true;
                Profile("first_usable_macro", started);
            }
        }

        async Task<List<string>> StageAsync(Candidate[] inputs, AutomationLoadStage stage, int count)
        {
            token.ThrowIfCancellationRequested();
            var stageStart = Stopwatch.GetTimestamp();
            if (inputs.Length == 0) { Profile(stage.ToString(), stageStart, "scripts=0"); return []; }
            var stageResults = new AutomationLoadResult?[inputs.Length];
            stages.Add(stageResults);
            var active = new string?[Math.Min(count, inputs.Length)];
            var finished = new ConcurrentQueue<AutomationLoadResult>();
            var next = -1;
            var initialReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = active.Select((_, slot) => Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    var index = Interlocked.Increment(ref next);
                    if (index >= inputs.Length) return;
                    var item = inputs[index];
                    Volatile.Write(ref active[slot], Path.GetFileName(item.Path));
                    var timing = profiling && detailedProfiling ? new AutomationDiagnostics() : null;
                    AutomationLoadResult result;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        if (item.Error is { } error) result = new(item.Path, null, error);
                        else
                        {
                            var source = item.Source!;
                            if (stage == AutomationLoadStage.DependencyControl) source = source.ForDependencyControl();
                            var script = await provider.LoadPreparedAsync(source, services(source.Paths, token),
                                stage == AutomationLoadStage.DependencyControl, timing, token).ConfigureAwait(false);
                            result = new(item.Path, script, null);
                        }
                    }
                    catch (AutomationDependencyDeferredException) when (stage == AutomationLoadStage.Ordinary)
                    { result = new(item.Path, null, null) { Deferred = true }; }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    catch (Exception error) { result = new(item.Path, null, error); }
                    finally { Volatile.Write(ref active[slot], null); }
                    Volatile.Write(ref stageResults[index], result);
                    finished.Enqueue(result);
                    if (timing is not null) log($"Automation load phases [{stage}] '{item.Path}'\n{timing.Report()}");
                    if (index == 0) initialReady.TrySetResult();
                }
            })).ToArray();

            var workersDone = Task.WhenAll(attempts);
            var prefix = 0;
            var done = 0;
            var deferred = 0;
            var publishedAt = 0L;
            List<AutomationLoadResult> ready = [];
            try
            {
                Report();
                var delay = Task.Delay(100, token);
                await Task.WhenAny(workersDone, initialReady.Task, delay);
                while (!workersDone.IsCompleted && !token.IsCancellationRequested)
                {
                    Observe();
                    if (progressive && ready.Count > 0 && (publishedAt == 0 || Stopwatch.GetElapsedTime(publishedAt).TotalMilliseconds >= 500 ||
                        !firstRegisteredMacro && ready.Any(result => result.Script is { Macros.Count: > 0 })))
                        Flush();
                    await Task.WhenAny(workersDone, delay);
                    Report();
                    delay = Task.Delay(100, token);
                }
                await workersDone;
                token.ThrowIfCancellationRequested();
                Observe();
                Flush();
                Report();
                Profile(stage.ToString(), stageStart, $"completed={done} deferred={deferred}");
                return stageResults.OfType<AutomationLoadResult>().Where(result => result.Deferred).Select(result => result.Path).ToList();
            }
            finally { await workersDone; }

            void Observe()
            {
                while (finished.TryDequeue(out var result))
                {
                    if (result.Deferred) { deferred++; continue; }
                    done++;
                    attempted++;
                    if (result.Error is { } error) Fail(result.Path, error);
                }
                while (prefix < stageResults.Length && Volatile.Read(ref stageResults[prefix]) is { } nextResult)
                {
                    prefix++;
                    if (nextResult.Deferred) continue;
                    if (autoload && nextResult.Script is { } script)
                    {
                        if (script.Macros.Count == 0 && script.Filters.Count == 0)
                        {
                            log($"Automation skipped library or empty script '{nextResult.Path}'; it registered no macros or export filters.");
                            continue;
                        }
                        if (script.Metadata.PackageId is { Length: > 0 } id && !publishedPackages.TryAdd(id, nextResult.Path))
                        {
                            log($"Automation skipped '{nextResult.Path}' for package '{id}'; using '{publishedPackages[id]}'.");
                            continue;
                        }
                    }
                    ready.Add(nextResult);
                    results.Add(nextResult);
                }
            }

            void Report() => progress(new(stage, done, inputs.Length - deferred, active.OfType<string>().ToArray(), failures.ToArray(), failed));
            void Flush()
            {
                if (!progressive || ready.Count == 0) return;
                Publish(ready);
                ready.Clear();
                publishedAt = Stopwatch.GetTimestamp();
            }
        }
    }
}
