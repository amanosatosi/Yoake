using System.Diagnostics;
using System.Globalization;
using System.Text;
using Yoake.Core.Subtitles;
using Yoake.Core.Yohane;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = Encoding.UTF8;

if (args is not [var phase, var target, var runtimeDirectory, var modelDirectory, var fixtureDirectory, var outputDirectory])
    throw new ArgumentException("Expected phase, device, runtime directory, model directory, fixture directory and output directory.");

var device = target switch
{
    "cpu" => YohaneDevice.Cpu,
    "cuda" => YohaneDevice.NvidiaCuda,
    _ => throw new ArgumentException("Unknown device.")
};
var runtime = new YohaneRuntime(Path.GetFullPath(runtimeDirectory), Path.GetFullPath("third_party/yohane/worker.py"));
modelDirectory = Path.GetFullPath(modelDirectory);
var model = new YohaneModel();
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(25));
var token = deadline.Token;
var output = new DirectProgress<string>(Console.WriteLine);
Directory.CreateDirectory(outputDirectory);

switch (phase)
{
    case "install":
        await runtime.InstallAsync(device, output, token);
        Require(runtime.IsInstalled(device), "The production installer did not mark the runtime ready.");
        var info = await runtime.ProbeAsync(device, token);
        Require(info.Python.StartsWith("3.13.", StringComparison.Ordinal)
            && info.Torch == "2.15.0+" + (device == YohaneDevice.Cpu ? "cpu" : "cu132")
            && info.Torchaudio.Split('+')[0] == "2.11.1"
            && info.Transformers == "5.24.1" && info.Numpy == "2.3.5"
            && info.Sudachipy == "0.7.0" && info.Dictionary == "20261015",
            "The worker reported unexpected installed versions. " + info);
        var readings = new YohaneLyrics("春は来る\\N空へ");
        var suggestions = await runtime.ReadingsAsync(device, readings.Parts.Select(part => part.Surface).ToArray(), token);
        Require(readings.Map(readings.Suggest(suggestions)).Select(mora => mora.Tokens)
            .SequenceEqual("ha ru wa ku ru so ra e".Split(' ')), "Unexpected Sudachi readings for kanji or particles.");
        var deviceResult = device == YohaneDevice.Cpu ? "CPU runtime installed and probed."
            : info.CudaAvailable ? "CUDA runtime installed and probed. A compatible GPU was detected."
            : "CUDA runtime installed and probed. No compatible NVIDIA GPU was detected. GPU inference is unverified.";
        Publish("runtime.md", $"""
            # Yohane {target} runtime

            {deviceResult}

            | Package | Installed version |
            | --- | --- |
            | Python | {info.Python} |
            | PyTorch | {info.Torch} |
            | TorchAudio | {info.Torchaudio} |
            | Transformers | {info.Transformers} |
            | NumPy | {info.Numpy} |
            | SudachiPy | {info.Sudachipy} |
            | SudachiDict-small | {info.Dictionary} |
            | CUDA build | {info.CudaVersion ?? "none"} |

            The actual worker imported the required modules, initialized the dictionary and converted 春は来る and 空へ.
            """);
        break;

    case "model":
        var issue = await model.CheckAsync(modelDirectory, token);
        if (issue is not null)
        {
            Console.WriteLine(issue);
            await model.DownloadAsync(modelDirectory, new DirectProgress<YohaneDownloadProgress>(_ => { }), token);
        }
        Require(await model.CheckAsync(modelDirectory, token) is null, "The production model checksum verification failed.");
        Console.WriteLine($"Verified model {YohaneModel.Revision}, {YohaneModel.DownloadBytes:N0} bytes.");
        break;

    case "align":
        Require(await model.CheckAsync(modelDirectory, token) is null, "The pinned model is unavailable.");
        await AlignAsync();
        break;

    default:
        throw new ArgumentException("Unknown integration phase.");
}

async Task AlignAsync()
{
    const long rangeOffset = 12000;
    var wave = Path.GetFullPath(Path.Combine(fixtureDirectory, "singing.wav"));
    var duration = ReadWaveMilliseconds(wave);
    var fixture = File.ReadAllLines(Path.Combine(fixtureDirectory, "lyrics.txt"));
    var parsed = fixture.Select(line => new YohaneLyrics(line)).ToArray();
    var groups = parsed.SelectMany(line => line.Parts).Select(part => part.IsReadingLiteral ? "" : part.Surface).ToArray();
    var dictionary = await runtime.ReadingsAsync(device, groups, token);
    var next = 0;
    var maps = parsed.Select(line =>
    {
        var morae = line.Map(line.Suggest(dictionary[next..(next + line.Parts.Count)]));
        next += line.Parts.Count;
        return morae;
    }).ToArray();
    var allMorae = maps.SelectMany(line => line).ToArray();
    Require(allMorae.Any(mora => mora is { Kana: "ん", Tokens: "n" }), "Fixture must contain an independent nasal mora.");
    Require(allMorae.Any(mora => mora.Kana == "っ" && mora.Tokens.Length == 1), "Fixture must contain an independent geminate.");
    Require(allMorae.Any(mora => mora.Kana.Length == 2 && mora.Kana[1] is 'ゃ' or 'ゅ' or 'ょ'), "Fixture must contain combined kana.");
    Require(allMorae.Any(mora => mora.Kana == "ー" && mora.Tokens.Length == 1), "Fixture must contain a prolonged vowel.");
    Require(parsed.SelectMany(line => line.Parts).Any(part => part.IsFurigana), "Fixture must use explicit Mangetsu readings.");
    var wall = Stopwatch.StartNew();
    var aligned = await runtime.AlignAsync(device, Path.GetFullPath(modelDirectory),
        [new(wave, maps.Select(line => line.Select(mora => mora.Tokens).ToArray()).ToArray())], output, token);
    wall.Stop();
    var clips = aligned.Clips.Single();
    Require(clips.Length == parsed.Length, "Worker did not return every lyric line.");
    var references = File.ReadAllLines(Path.Combine(fixtureDirectory, "reference-morae.tsv")).Skip(1)
        .Select(line => line.Split('\t'))
        .Select(fields => (Kana: fields[0], Start: long.Parse(fields[1]), End: long.Parse(fields[2])))
        .ToArray();
    Require(allMorae.Select(mora => mora.Kana).SequenceEqual(references.Select(reference => reference.Kana)),
        "Mapped morae do not match the reference transcription.");
    var table = new StringBuilder("line\tmora\ttokens\tstart_ms\tend_ms\treference_start_ms\treference_end_ms\tonset_delta_ms\tminimum_token_probability\n");
    var document = AssDocument.CreateEmpty();
    var editor = new SubtitleEditor(document);
    var events = fixture.Select(text =>
    {
        var line = editor.Insert(document.Events.LastOrDefault(), true);
        editor.SetField(line, "Text", text, "Load lyric");
        return line;
    }).ToArray();
    var original = document.Serialize();
    var errors = new List<long>();
    var referenceIndex = 0;
    var corrected = false;
    using (var transaction = editor.Undo.BeginTransaction("Automatic Japanese K-Timing"))
    {
        for (var i = 0; i < parsed.Length; i++)
        {
            var times = clips[i];
            Require(times.Length == maps[i].Length && times.All(time => time.Start >= 0 && time.End <= duration + 1),
                "Worker returned incomplete or out-of-range timings.");
            var timed = parsed[i].Render(maps[i], times, rangeOffset);
            Require(timed.Start == (rangeOffset + times[0].Start + 5) / 10 * 10,
                "Reconstructed event start lost the audio range offset.");
            var plan = new ToshikiTimingPlan(timed.Text, timed.Start, timed.End);
            var karaoke = KaraokeSource.Parse(timed.Text);
            Require(plan.Count > 1 && plan.AssignedCount == plan.Count && plan.Slots[^1].End == timed.End,
                "Generated timing could not be loaded for Toshiki review.");
            var originalKaraoke = KaraokeSource.Parse(fixture[i]);
            Require(karaoke.Durations.Sum() == timed.End - timed.Start && karaoke.Raw == originalKaraoke.Raw,
                "Generated ruby and base text did not share a lossless karaoke timeline.");
            if (!corrected && plan.Slots[0].End + 10 < plan.Slots[1].End)
            {
                var correction = plan.Boundaries[0] + 10;
                plan.MoveBoundary(0, correction);
                Require(plan.Boundaries[0] == correction && plan.PreviewText != timed.Text,
                    "Toshiki could not correct a generated boundary.");
                corrected = true;
            }
            editor.SetField(events[i], "Start", AssTime.Format(timed.Start), "Automatic Japanese K-Timing");
            editor.SetField(events[i], "End", AssTime.Format(timed.End), "Automatic Japanese K-Timing");
            editor.SetField(events[i], "Text", timed.Text, "Automatic Japanese K-Timing");
            for (var j = 0; j < times.Length; j++)
            {
                var mora = maps[i][j];
                var time = times[j];
                var reference = references[referenceIndex++];
                var onsetDelta = time.Start - reference.Start;
                errors.Add(Math.Abs(onsetDelta));
                table.AppendLine($"{i + 1}\t{mora.Kana}\t{mora.Tokens}\t{time.Start}\t{time.End}\t{reference.Start}\t{reference.End}\t{onsetDelta}\t{time.MinimumTokenProbability:G6}");
            }
        }
        transaction.Commit();
    }
    Require(corrected, "Fixture did not exercise a Toshiki boundary correction.");
    document.Save(Path.Combine(outputDirectory, "generated.ass"), Encoding.UTF8, bom: true);
    editor.Undo.Undo();
    Require(document.Serialize() == original, "One undo did not restore the untimed lyrics.");
    Publish("mora-timings.tsv", table.ToString());

    var worst = errors.Max();
    var average = errors.Average();
    Publish("benchmark.md", $"""
        # Yohane real singing benchmark

        - Device: {target}, `{Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "unknown CPU"}`
        - Verified model revision: `{YohaneModel.Revision}`
        - Audio: {duration / 1000:F3} s
        - Model loading and ML imports: {aligned.ModelLoadSeconds:F3} s
        - Forward pass and forced alignment: {aligned.InferenceSeconds:F3} s
        - End-to-end worker: {wall.Elapsed.TotalSeconds:F3} s
        - Peak worker working set: {aligned.PeakWorkingSetBytes / (1024.0 * 1024):F1} MiB
        - Ordered mora intervals: {allMorae.Length}
        - Mean absolute onset difference from reference: {average:F1} ms
        - Worst absolute onset difference: {worst} ms
        - Onsets displaced by at least 200 ms: {errors.Count(error => error >= 200)}

        Inspect `mora-timings.tsv` for individual differences and model token probabilities. Reference
        onsets come from the fixture's annotated phones. A karaoke highlight extends to the next
        mora onset, while the TSV reports the model's raw intervals. One clean solo sample cannot
        establish accuracy for mixes, noisy audio, or other singers. Token probabilities are not
        calibrated timing confidence.
        """);
    Require(aligned.ModelLoadSeconds > 0 && aligned.InferenceSeconds > 0 && aligned.PeakWorkingSetBytes > 0,
        "The worker did not return actual performance measurements.");
}

void Publish(string file, string contents)
{
    File.WriteAllText(Path.Combine(outputDirectory, file), contents);
    if (file.EndsWith(".md", StringComparison.Ordinal))
    {
        Console.WriteLine(contents);
        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { } summary)
            File.AppendAllText(summary, contents + "\n\n");
    }
}

static double ReadWaveMilliseconds(string path)
{
    using var reader = new BinaryReader(File.OpenRead(path));
    string Id() => Encoding.ASCII.GetString(reader.ReadBytes(4));
    Require(Id() == "RIFF", "Fixture is not a RIFF WAV file.");
    reader.ReadUInt32();
    Require(Id() == "WAVE" && Id() == "fmt ", "Fixture lacks a WAV format chunk.");
    Require(reader.ReadUInt32() == 16 && reader.ReadUInt16() == 1, "Fixture WAV must be uncompressed PCM.");
    var channels = reader.ReadUInt16();
    var rate = reader.ReadUInt32();
    reader.ReadUInt32();
    reader.ReadUInt16();
    Require(reader.ReadUInt16() == 16 && Id() == "data", "Fixture WAV must have 16-bit PCM and no metadata chunks.");
    return reader.ReadUInt32() * 1000.0 / (channels * rate * 2);
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidDataException(message);
}

sealed class DirectProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
