using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yoake.Core.Yohane;

public enum YohaneDevice { Cpu, NvidiaCuda }
public sealed record YohaneClip(string Path, string[][] Lines);
public sealed record YohaneAlignment(YohaneMoraTime[][][] Clips, double InferenceSeconds,
    double ModelLoadSeconds, long? PeakWorkingSetBytes);
public sealed record YohaneRuntimeInfo(string Python, string Torch, string Torchaudio, string Transformers,
    string Numpy, string Sudachipy, string Dictionary, string? CudaVersion, bool CudaAvailable);
public sealed class YohaneRuntimeException(string message, string technicalDetails) : InvalidOperationException(message)
{
    public string TechnicalDetails { get; } = technicalDetails;
    public override string ToString() => base.ToString() + Environment.NewLine + TechnicalDetails;
}
internal sealed record YohaneRequest(string Operation, string Device, string? ModelPath = null,
    string[]? Surfaces = null, YohaneClip[]? Clips = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(YohaneRequest))]
[JsonSerializable(typeof(YohaneWord[][]))]
[JsonSerializable(typeof(YohaneAlignment))]
[JsonSerializable(typeof(YohaneRuntimeInfo))]
internal partial class YohaneJson : JsonSerializerContext { }

public sealed class YohaneRuntime(string dataDirectory, string workerPath)
{
    private const string UvVersion = "0.10.12";
    private const string RuntimeVersion = "runtime-1";
    private const string ReadyRevision = "sudachi-0.7.0-dict-20261015";
    private static readonly string[] ReadingPackages = ["SudachiPy==0.7.0", "SudachiDict-small==20261015"];
    public static bool IsSupported => RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
        (OperatingSystem.IsWindows() || OperatingSystem.IsLinux());
    public string RuntimeDirectory { get; } = Path.Combine(dataDirectory, RuntimeVersion);

    private static string DeviceName(YohaneDevice device) => device == YohaneDevice.NvidiaCuda ? "cuda" : "cpu";
    private string EnvironmentPath(YohaneDevice device) => Path.Combine(RuntimeDirectory, DeviceName(device));
    private string ReadyFile(YohaneDevice device) => Path.Combine(EnvironmentPath(device), ".yoake-runtime-ready");
    private string Python(YohaneDevice device) => Path.Combine(EnvironmentPath(device), "venv",
        OperatingSystem.IsWindows() ? "Scripts/python.exe" : "bin/python");
    public bool IsInstalled(YohaneDevice device)
    {
        if (!File.Exists(Python(device))) return false;
        try { return File.ReadAllText(ReadyFile(device)) == ReadyRevision; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    // This method can fetch dependencies and must only be called after the installer dialog is accepted.
    public async Task<YohaneRuntimeInfo> InstallAsync(YohaneDevice device, IProgress<string> progress, CancellationToken token)
    {
        if (!IsSupported) throw new PlatformNotSupportedException("Yohane runtime installation supports x64 Windows and Linux.");
        Directory.CreateDirectory(RuntimeDirectory);
        using var installation = File.Open(Path.Combine(RuntimeDirectory, ".install-lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        Directory.CreateDirectory(EnvironmentPath(device));
        File.Delete(ReadyFile(device));
        var uv = Path.Combine(RuntimeDirectory, OperatingSystem.IsWindows() ? "uv.exe" : "uv");
        if (!File.Exists(uv)) await GetInstallerAsync(uv, progress, token).ConfigureAwait(false);

        var python = Python(device);
        var environment = Path.Combine(EnvironmentPath(device), "venv");
        var deviceIndex = device == YohaneDevice.NvidiaCuda ? "cu132" : "cpu";
        if (!File.Exists(python))
            await InstallStepAsync(uv, "Installing managed Python 3.13",
                ["--no-config", "venv", "--python", "3.13", "--managed-python", "--allow-existing", environment],
                progress, token).ConfigureAwait(false);
        await InstallStepAsync(uv, "Installing PyTorch and TorchAudio",
            ["--no-config", "pip", "install", "--python", python, "--only-binary", ":all:", "--index",
                $"https://download.pytorch.org/whl/{deviceIndex}", "--default-index", "https://pypi.org/simple",
                $"torch==2.15.0+{deviceIndex}", $"torchaudio==2.11.1+{deviceIndex}"],
            progress, token).ConfigureAwait(false);
        await InstallStepAsync(uv, "Installing Transformers and the Japanese reading dictionary",
            ["--no-config", "pip", "install", "--python", python, "--only-binary", ":all:",
                "--default-index", "https://pypi.org/simple", "transformers==5.24.1", "numpy==2.3.5", .. ReadingPackages],
            progress, token).ConfigureAwait(false);
        await InstallStepAsync(uv, "Checking runtime dependency versions",
            ["--no-config", "pip", "check", "--python", python], progress, token).ConfigureAwait(false);
        progress.Report("Checking the installed runtime offline…");
        var info = await ProbeCoreAsync(device, token, verifyInstallation: false).ConfigureAwait(false);
        await File.WriteAllTextAsync(ReadyFile(device), ReadyRevision, token).ConfigureAwait(false);
        return info;
    }

    public Task<YohaneRuntimeInfo> ProbeAsync(YohaneDevice device, CancellationToken token) =>
        ProbeCoreAsync(device, token, verifyInstallation: true);

    private async Task<YohaneRuntimeInfo> ProbeCoreAsync(YohaneDevice device, CancellationToken token, bool verifyInstallation)
    {
        var result = await RunWorkerAsync(new("probe", DeviceName(device)), device, null, token, verifyInstallation)
            .ConfigureAwait(false);
        var info = result.Deserialize(YohaneJson.Default.YohaneRuntimeInfo) ??
            throw new InvalidDataException("The local runtime did not report its package versions.");
        if (device == YohaneDevice.Cpu ? info.CudaVersion is not null : info.CudaVersion != "13.2")
            throw new YohaneRuntimeException("The installed PyTorch wheel does not match the selected runtime. Retry Install Runtime.",
                $"Expected {DeviceName(device)}; got Torch {info.Torch}, CUDA {info.CudaVersion ?? "none"}.");
        return info;
    }

    public async Task<YohaneWord[][]> ReadingsAsync(YohaneDevice device, string[] surfaces, CancellationToken token)
    {
        var result = await RunWorkerAsync(new("readings", DeviceName(device), Surfaces: surfaces), device, null, token)
            .ConfigureAwait(false);
        return result.Deserialize(YohaneJson.Default.YohaneWordArrayArray) ??
            throw new InvalidDataException("The Japanese reading worker did not return readings.");
    }

    public async Task<YohaneAlignment> AlignAsync(YohaneDevice device, string folder, YohaneClip[] clips,
        IProgress<string> progress, CancellationToken token)
    {
        var result = await RunWorkerAsync(new("align", DeviceName(device), folder, Clips: clips), device, progress, token)
            .ConfigureAwait(false);
        return result.Deserialize(YohaneJson.Default.YohaneAlignment) ??
            throw new InvalidDataException("The Yohane worker did not return timing intervals.");
    }

    private async Task<JsonElement> RunWorkerAsync(YohaneRequest request, YohaneDevice device, IProgress<string>? progress,
        CancellationToken token, bool verifyInstallation = true)
    {
        if (verifyInstallation && !IsInstalled(device))
            throw new InvalidOperationException("Install the local Yohane runtime for the selected device first.");
        if (!File.Exists(workerPath))
            throw new FileNotFoundException("This Yoake package is missing its Yohane worker. Reinstall Yoake.");

        var start = StartInfo(Python(device), ["-I", "-u", workerPath]);
        start.RedirectStandardInput = true;
        start.StandardInputEncoding = new UTF8Encoding(false);
        start.Environment["HF_HUB_OFFLINE"] = "1";
        start.Environment["TRANSFORMERS_OFFLINE"] = "1";
        start.Environment["HF_HUB_DISABLE_TELEMETRY"] = "1";
        start.Environment["HF_HOME"] = Path.Combine(RuntimeDirectory, "hf-offline");

        JsonElement result = default;
        string? failure = null;
        string? workerDetails = null;
        var log = new StringBuilder();
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the local Yohane worker.");
        using var cancel = token.Register(() => Terminate(process));
        var stdout = ReadLinesAsync(process.StandardOutput, line =>
        {
            using var message = JsonDocument.Parse(line);
            if (message.RootElement.TryGetProperty("result", out var value)) result = value.Clone();
            if (message.RootElement.TryGetProperty("error", out var error)) failure = error.GetString();
            if (message.RootElement.TryGetProperty("details", out var details)) workerDetails = details.GetString();
            if (message.RootElement.TryGetProperty("status", out var status) && status.GetString() is { } text)
                progress?.Report(text);
        }, reapOnError: process);
        var stderr = ReadLinesAsync(process.StandardError, line => log.AppendLine(line), reapOnError: process);
        try
        {
            var json = JsonSerializer.Serialize(request, YohaneJson.Default.YohaneRequest);
            await process.StandardInput.WriteAsync(json.AsMemory(), token).ConfigureAwait(false);
            process.StandardInput.Close();
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync()).ConfigureAwait(false);
        }
        finally
        {
            Terminate(process);
            try { await Task.WhenAll(stdout, stderr, process.WaitForExitAsync()).ConfigureAwait(false); }
            catch when (token.IsCancellationRequested) { }
        }
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 || result.ValueKind == JsonValueKind.Undefined)
            throw new YohaneRuntimeException(failure ?? "The local Yohane worker stopped. Check the model folder or repair the selected runtime.",
                 $"Worker operation: {request.Operation}. Exit code: {process.ExitCode}.{Environment.NewLine}{workerDetails}{Environment.NewLine}{log}");
        return result;
    }

    private async Task InstallStepAsync(string uv, string stage, string[] command, IProgress<string> progress, CancellationToken token)
    {
        progress.Report(stage + "…");
        var start = StartInfo(uv, command);
        start.Environment["UV_CACHE_DIR"] = Path.Combine(RuntimeDirectory, "cache");
        start.Environment["UV_PYTHON_INSTALL_DIR"] = Path.Combine(RuntimeDirectory, "python");
        start.Environment["UV_NO_PROGRESS"] = "1";
        start.Environment["UV_NO_ENV_FILE"] = "1";
        start.Environment.Remove("UV_OFFLINE");
        var log = new StringBuilder();
        void OnLine(string line)
        {
            lock (log) log.AppendLine(line);
        }
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the runtime installer.");
        using var cancellation = token.Register(() => Terminate(process));
        await Task.WhenAll(ReadLinesAsync(process.StandardOutput, OnLine, process),
            ReadLinesAsync(process.StandardError, OnLine, process), process.WaitForExitAsync()).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            var details = log.ToString();
            var resolutionConflict = details.Contains("No solution found", StringComparison.OrdinalIgnoreCase);
            throw new YohaneRuntimeException(
                resolutionConflict
                    ? "The runtime packages could not be resolved. Check for a Yoake update and use Copy Error if the failure persists."
                    : $"{stage} failed. Check your connection and available disk space, then retry Install Runtime. Downloaded packages stay cached.",
                $"uv exit code: {process.ExitCode}{Environment.NewLine}uv {string.Join(' ', command)}{Environment.NewLine}{details}");
        }
    }

    private static ProcessStartInfo StartInfo(string path, IReadOnlyList<string> args)
    {
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    private static async Task ReadLinesAsync(StreamReader input, Action<string> consume, Process reapOnError)
    {
        try
        {
            while (await input.ReadLineAsync().ConfigureAwait(false) is { } line)
                if (!string.IsNullOrWhiteSpace(line)) consume(line);
        }
        catch
        {
            Terminate(reapOnError);
            throw;
        }
    }

    private static void Terminate(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static async Task GetInstallerAsync(string destination, IProgress<string> progress, CancellationToken token)
    {
        var windows = OperatingSystem.IsWindows();
        var asset = windows ? "uv-x86_64-pc-windows-msvc.zip" : "uv-x86_64-unknown-linux-gnu.tar.gz";
        var hash = windows ? "4C1D55501869B3330D4AABF45AD6024CE2367E0F3AF83344395702D272C22E88" :
            "EC72570C9D1F33021AA80B176D7BABA390DE2CFEB1ABCBEFCA346D563BF17484";
        var archive = destination + ".download";
        var extracted = destination + ".new";
        try
        {
            progress.Report("Downloading the uv runtime installer…");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            using var response = await http.GetAsync($"https://github.com/astral-sh/uv/releases/download/{UvVersion}/{asset}", token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using (var output = File.Create(archive))
                await response.Content.CopyToAsync(output, token).ConfigureAwait(false);
            using var downloaded = File.OpenRead(archive);
            var digest = Convert.ToHexString(await SHA256.HashDataAsync(downloaded, token).ConfigureAwait(false));
            if (digest != hash) throw new InvalidDataException("The runtime installer checksum did not match its published release.");
            downloaded.Position = 0;
            if (windows)
            {
                using var zip = new ZipArchive(downloaded);
                var entry = zip.Entries.Single(value => value.Name == "uv.exe");
                using var input = entry.Open();
                await using var output = File.Create(extracted);
                await input.CopyToAsync(output, token).ConfigureAwait(false);
            }
            else if (OperatingSystem.IsLinux())
            {
                using var gzip = new GZipStream(downloaded, CompressionMode.Decompress);
                using var tar = new TarReader(gzip);
                while (await tar.GetNextEntryAsync(cancellationToken: token).ConfigureAwait(false) is { } entry)
                {
                    if (Path.GetFileName(entry.Name) != "uv" || entry.DataStream is not { } input) continue;
                    await using var output = File.Create(extracted);
                    await input.CopyToAsync(output, token).ConfigureAwait(false);
                    break;
                }
                File.SetUnixFileMode(extracted, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            File.Move(extracted, destination, overwrite: true);
        }
        finally
        {
            File.Delete(archive);
            File.Delete(extracted);
        }
    }
}
