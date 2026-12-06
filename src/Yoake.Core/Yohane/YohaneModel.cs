using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Yoake.Core.Yohane;

public sealed record YohaneModelFile(string Name, long Bytes, string Sha256);
public sealed record YohaneDownloadProgress(string File, long Received, long Total, double BytesPerSecond, bool Validating = false);

public sealed class YohaneModel(HttpMessageHandler? transport = null)
{
    public const string Repository = "https://huggingface.co/NextFire/mms-300m-ForcedAligner-karaoke-ja-Latn";
    public const string Revision = "2ab2b5f46539ee284703c281f286b01d2410ee12";
    public const string License = "CC BY-NC-SA 4.0";
    public static IReadOnlyList<YohaneModelFile> Files { get; } = Array.AsReadOnly<YohaneModelFile>(
    [
        new("config.json", 2034, "665DBD5BE3A170D0B53F86E702A4F65F755471A2D81C1E0CF35BA566A72BF382"),
        new("processor_config.json", 299, "8BC3C8D6D97EA61524D5C15D8554B4BAF072D2264C0BDA1839BC7A822C200D66"),
        new("tokenizer_config.json", 1364, "B96525CD12D87182B9EDD1613B47BC691F64184AD9D37C8A2F8B44A5FB3B8043"),
        new("added_tokens.json", 30, "AD6E3518E1AC75C1F277C3AF874F8D73E62EFE8BFB9ED78FF1745E6CFFDD8318"),
        new("vocab.json", 331, "26DC928520B2BDE28E1C9E7FD425AAE6B4EB40CD992BCB0BCC16CA6FADA46491"),
        new("model.safetensors", 1261938632, "4D1D6FBB543534AB32BCCEAC5F5A42052C7FDE3D16A83CBBCE858473D5735042")
    ]);
    public static long DownloadBytes => Files.Sum(file => file.Bytes);

    private readonly Dictionary<string, (long Length, DateTime LastWrite)> _verified = new(StringComparer.Ordinal);

    public async Task<string?> CheckAsync(string folder, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(folder)) return "Choose an absolute path for the local model folder.";
        foreach (var file in Files)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(folder, file.Name);
            if (!File.Exists(path)) return $"Missing {file.Name}.";
            if (!await MatchesAsync(path, file, token).ConfigureAwait(false))
                return $"{file.Name} is incomplete or does not match the supported model revision.";
        }
        return null;
    }

    public async Task DownloadAsync(string folder, IProgress<YohaneDownloadProgress> progress, CancellationToken token)
    {
        Directory.CreateDirectory(folder);
        using var installation = File.Open(Path.Combine(folder, ".yoake-model-download"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        using var http = transport is null ? new HttpClient() : new HttpClient(transport, disposeHandler: false);
        http.Timeout = TimeSpan.FromSeconds(45);
        long complete = 0;
        foreach (var file in Files)
        {
            token.ThrowIfCancellationRequested();
            var final = Path.Combine(folder, file.Name);
            if (!await MatchesAsync(final, file, token).ConfigureAwait(false))
            {
                var partial = final + ".part";
                var bytes = File.Exists(partial) ? new FileInfo(partial).Length : 0;
                if (bytes >= file.Bytes && !await MatchesAsync(partial, file, token).ConfigureAwait(false))
                {
                    File.Delete(partial);
                    bytes = 0;
                }
                if (bytes < file.Bytes)
                    await TransferAsync(http, file, partial, complete, bytes, progress, token).ConfigureAwait(false);
                progress.Report(new(file.Name, complete + file.Bytes, DownloadBytes, 0, true));
                if (!await MatchesAsync(partial, file, token).ConfigureAwait(false))
                {
                    // Leave a short file for resume. A full-length bad file cannot be resumed.
                    if (new FileInfo(partial).Length >= file.Bytes) File.Delete(partial);
                    throw new InvalidDataException($"Download verification failed for {file.Name}. Use Download now to try again.");
                }
                token.ThrowIfCancellationRequested();
                File.Move(partial, final, overwrite: true);
            }
            complete += file.Bytes;
        }
    }

    private async Task<bool> MatchesAsync(string path, YohaneModelFile file, CancellationToken token)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != file.Bytes) return false;
        var signature = (info.Length, info.LastWriteTimeUtc);
        if (_verified.TryGetValue(path, out var previous) && previous == signature) return true;
        using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        if (!Convert.ToHexString(hash).Equals(file.Sha256, StringComparison.Ordinal)) return false;
        _verified[path] = signature;
        return true;
    }

    private static async Task TransferAsync(HttpClient http, YohaneModelFile file, string partial, long complete,
        long previousBytes, IProgress<YohaneDownloadProgress> progress, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Repository}/resolve/{Revision}/{file.Name}");
        if (previousBytes > 0) request.Headers.Range = new RangeHeaderValue(previousBytes, null);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var append = response.StatusCode == HttpStatusCode.PartialContent;
        if (append && (response.Content.Headers.ContentRange?.From != previousBytes ||
            response.Content.Headers.ContentRange.Length != file.Bytes))
            throw new InvalidDataException("The server returned an unexpected range for the model download.");
        var start = append ? previousBytes : 0;
        var received = start;
        using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output = new FileStream(partial, append ? FileMode.Append : FileMode.Create, FileAccess.Write,
            FileShare.None, 128 * 1024, useAsync: true);
        var initial = Stopwatch.GetTimestamp();
        var update = initial;
        var buffer = new byte[128 * 1024];
        while (true)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
            idle.CancelAfter(TimeSpan.FromSeconds(45));
            int size;
            try { size = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new IOException("The download stopped responding. Use Download now to resume."); }
            if (size == 0) break;
            received += size;
            if (received > file.Bytes) throw new InvalidDataException("The server returned too many bytes for the model file.");
            await output.WriteAsync(buffer.AsMemory(0, size), token).ConfigureAwait(false);
            var now = Stopwatch.GetTimestamp();
            if (received == file.Bytes || Stopwatch.GetElapsedTime(update, now).TotalMilliseconds >= 150)
            {
                update = now;
                progress.Report(new(file.Name, complete + received, DownloadBytes,
                    (received - start) / Math.Max(.001, Stopwatch.GetElapsedTime(initial, now).TotalSeconds)));
            }
        }
    }
}
