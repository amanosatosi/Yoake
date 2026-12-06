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
public sealed record YohaneAlignment(YohaneMoraTime[][][] Clips, double InferenceSeconds);
internal sealed record YohaneRequest(string Operation, string Device, string? ModelPath = null,
    string[]? Surfaces = null, YohaneClip[]? Clips = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(YohaneRequest))]
[JsonSerializable(typeof(YohaneWord[][]))]
[JsonSerializable(typeof(YohaneAlignment))]
internal partial class YohaneJson : JsonSerializerContext { }

public sealed class YohaneRuntime(string dataDirectory, string workerPath)
{
    private const string UvVersion = "0.10.12";
    private const string RuntimeVersion = "runtime-1";
    private static readonly string[] ReadingPackages = ["SudachiPy==0.6.11", "SudachiDict-small==20261015"];
    public static bool IsSupported => RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
        (OperatingSystem.IsWindows() || OperatingSystem.IsLinux());
    public string RuntimeDirectory { get; } = Path.Combine(dataDirectory, RuntimeVersion);

    private static string DeviceName(YohaneDevice device) => device == YohaneDevice.NvidiaCuda ? "cuda" : "cpu";
    private string EnvironmentPath(YohaneDevice device) => Path.Combine(RuntimeDirectory, DeviceName(device));
    private string ReadyFile(YohaneDevice device) => Path.Combine(EnvironmentPath(device), ".yoake-runtime-ready");
    private string Python(YohaneDevice device) => Path.Combine(EnvironmentPath(device), "venv",
        OperatingSystem.IsWindows() ? "Scripts/python.exe" : "bin/python");
    public bool IsInstalled(YohaneDevice device) => File.Exists(Python(device)) && File.Exists(ReadyFile(device));

    // This method can fetch dependencies and must only be called after the installer dialog is accepted.
    public async Task InstallAsync(YohaneDevice device, IProgress<string> progress, CancellationToken token)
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
        progress.Report("Installing managed Python 3.13…");
        await InstallStepAsync(uv, ["--no-config", "venv", "--python", "3.13", "--managed-python", "--allow-existing", environment],
            progress, token).ConfigureAwait(false);
        progress.Report("Installing PyTorch and TorchAudio for the selected device…");
        await InstallStepAsync(uv,
            ["--no-config", "pip", "install", "--python", python, "--only-binary", ":all:", "--index",
                $"https://download.pytorch.org/whl/{deviceIndex}", $"torch==2.15.0+{deviceIndex}", $"torchaudio==2.11.1+{deviceIndex}"],
            progress, token).ConfigureAwait(false);
        progress.Report("Installing Transformers and the Japanese reading dictionary…");
        await InstallStepAsync(uv, ["--no-config", "pip", "install", "--python", python, "--only-binary", ":all:",
            "transformers==5.24.1", "numpy==2.3.5", .. ReadingPackages], progress, token).ConfigureAwait(false);
        progress.Report("Checking the installed runtime offline…");
        await RunWorkerAsync(new("probe", DeviceName(device)), device, progress, token, verifyInstallation: false)
            .ConfigureAwait(false);
        await File.WriteAllTextAsync(ReadyFile(device), RuntimeVersion, token).ConfigureAwait(false);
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
        var log = new Queue<string>();
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the local Yohane worker.");
        using var cancel = token.Register(() => Terminate(process));
        var stdout = ReadLinesAsync(process.StandardOutput, line =>
        {
            using var message = JsonDocument.Parse(line);
            if (message.RootElement.TryGetProperty("result", out var value)) result = value.Clone();
            if (message.RootElement.TryGetProperty("error", out var error)) failure = error.GetString();
            if (message.RootElement.TryGetProperty("status", out var status) && status.GetString() is { } text)
                progress?.Report(text);
        }, reapOnError: process);
        var stderr = ReadLinesAsync(process.StandardError, line => AddLog(log, line), reapOnError: process);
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
            throw new InvalidOperationException(failure ?? $"The local Yohane worker stopped (exit {process.ExitCode}). " +
                $"Try reinstalling the selected runtime or choosing CPU. {string.Join(' ', log)}");
        return result;
    }

    private async Task InstallStepAsync(string uv, string[] command, IProgress<string> progress, CancellationToken token)
    {
        var start = StartInfo(uv, command);
        start.Environment["UV_CACHE_DIR"] = Path.Combine(RuntimeDirectory, "cache");
        start.Environment["UV_PYTHON_INSTALL_DIR"] = Path.Combine(RuntimeDirectory, "python");
        start.Environment["UV_NO_PROGRESS"] = "1";
        start.Environment["UV_NO_ENV_FILE"] = "1";
        start.Environment.Remove("UV_OFFLINE");
        var log = new Queue<string>();
        void OnLine(string line)
        {
            lock (log) AddLog(log, line);
            progress.Report(line);
        }
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the runtime installer.");
        using var cancellation = token.Register(() => Terminate(process));
        await Task.WhenAll(ReadLinesAsync(process.StandardOutput, OnLine, process),
            ReadLinesAsync(process.StandardError, OnLine, process), process.WaitForExitAsync()).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new InvalidOperationException("Yohane runtime installation failed. Retry installation or select CPU. " + string.Join(' ', log));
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

    private static void AddLog(Queue<string> log, string line)
    {
        if (log.Count >= 6) log.Dequeue();
        log.Enqueue(line.Length > 400 ? line[..400] : line);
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
