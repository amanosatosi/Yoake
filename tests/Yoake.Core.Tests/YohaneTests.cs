using System.Net;
using System.Net.Http.Headers;
using Yoake.Core.Subtitles;
using Yoake.Core.Yohane;

namespace Yoake.Core.Tests;

public sealed class YohaneTests
{
    [Theory]
    [InlineData("しんきゃく", "shi n kya ku")]
    [InlineData("がっこう", "ga k ko u")]
    [InlineData("ショー", "sho o")]
    [InlineData("きゃしゅちょ", "kya shu cho")]
    [InlineData("ｼｮｰ", "sho o")]
    public void PreservesMoraeAndProducesSupportedLatinTokens(string source, string expected)
    {
        var lyrics = new YohaneLyrics(source);
        Assert.Equal(expected.Split(' '), lyrics.Map(lyrics.Suggest()).Select(unit => unit.Tokens));
    }

    [Fact]
    public void DictionaryReadingsCanBeCorrectedWithoutChangingTheSource()
    {
        var lyrics = new YohaneLyrics(@"{\i1}春は来る\N空へ");
        var edited = lyrics.Suggest(
        [
            [new(0, 1, "ハル", false), new(1, 2, "ワ", false), new(2, 4, "クル", false)],
            [new(0, 1, "ソラ", false), new(1, 2, "エ", false)]
        ]);
        Assert.Equal("ha ru wa ku ru so ra e".Split(' '), lyrics.Map(edited).Select(unit => unit.Tokens));
        edited[0] = edited[0] with { Text = "しゅん" };
        var morae = lyrics.Map(edited);
        Assert.Equal("shu n wa ku ru so ra e".Split(' '), morae.Select(unit => unit.Tokens));
        Assert.Equal(morae[0].SourceOffset, morae[1].SourceOffset);
        var timed = lyrics.Render(morae, Uniform(morae.Length), 800);
        Assert.Equal(@"{\i1}{\k20}春{\k10}は{\k10}来{\k10}る\N{\k20}空{\k10}へ", timed.Text);
        Assert.Equal(800, timed.Start);
    }

    [Fact]
    public void FuriganaUsesOneTimelineAndPreservesOverridesAndText()
    {
        const string source = @"{\future(x)}<思|お{\i1}も>いきり！";
        var lyrics = new YohaneLyrics(source);
        var morae = lyrics.Map(lyrics.Suggest());
        Assert.Equal("o mo i ki ri".Split(' '), morae.Select(unit => unit.Tokens));
        var timed = lyrics.Render(morae, [new(0,190,.6),new(190,470,.4),new(470,710,.2),new(710,1060,.8),new(1060,1700,.9)], 12000);
        Assert.Equal(@"{\future(x)}<思|{\k19}お{\i1}{\k28}も>{\k24}い{\k35}き{\k64}り！", timed.Text);
        Assert.Equal(12000, timed.Start);
        Assert.Equal(13700, timed.End);
        Assert.Equal(.2, timed.MinimumTokenProbability);
        var plan = new ToshikiTimingPlan(timed.Text, timed.Start, timed.End);
        Assert.Equal(new long[] { 12190, 12470, 12710, 13060 }, plan.Boundaries);
        plan.MoveBoundary(1, 12520);
        Assert.Contains(@"{\k33}も>{\k19}い", plan.PreviewText);
    }

    [Fact]
    public void ReplacesOldTimingAndExtendsRefinedMoraeToTheExistingRange()
    {
        var lyrics = new YohaneLyrics(@"{\i1\k50}{\t(0,100,\fscx120)}<思|{\k25}お{\k25}も>{\k10}う");
        Assert.True(lyrics.HasExistingTiming);
        var morae = lyrics.Map(lyrics.Suggest());
        var timed = lyrics.Render(morae, [new(100,200,null),new(240,400,null),new(400,600,null)], 1000, 1000, 2000);
        Assert.Equal(@"{\k10}{\i1}{\t(0,100,\fscx120)}<思|{\k14}お{\k16}も>{\k60}う", timed.Text);
        Assert.Equal((1000L, 2000L), (timed.Start, timed.End));
    }

    [Fact]
    public async Task MissingOrPartialModelIsRejectedWithoutAnInstaller()
    {
        using var directory = new TestDirectory();
        var model = new YohaneModel();
        Assert.Equal("Missing config.json.", await model.CheckAsync(directory.Path, default));
        File.WriteAllText(System.IO.Path.Combine(directory.Path, "config.json"), "{}");
        Assert.Contains("incomplete", await model.CheckAsync(directory.Path, default));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.CheckAsync(directory.Path, cancellation.Token));
    }

    [Fact]
    public async Task CanceledDownloadResumesAndNeverInstallsCorruptData()
    {
        using var directory = new TestDirectory();
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var first = new InterruptedContent(entered);
        const int prefix = 10;
        var length = (int)YohaneModel.Files[0].Bytes;
        long? requestedStart = null;
        using var transport = new DownloadTransport(request =>
        {
            requestedStart = request.Headers.Range?.Ranges.Single().From;
            if (!requestedStart.HasValue)
                return new(HttpStatusCode.OK) { Content = new StreamContent(first) };
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(new byte[length - prefix]) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(prefix, length - 1, length);
            return response;
        });
        var model = new YohaneModel(transport);
        var progress = new Progress<YohaneDownloadProgress>();
        var download = model.DownloadAsync(directory.Path, progress, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        var final = Path.Combine(directory.Path, "config.json");
        Assert.Equal(prefix, new FileInfo(final + ".part").Length);
        Assert.False(File.Exists(final));
        await Assert.ThrowsAsync<InvalidDataException>(() => model.DownloadAsync(directory.Path, progress, default));
        Assert.Equal(prefix, requestedStart);
        Assert.False(File.Exists(final));
        Assert.False(File.Exists(final + ".part"));
    }

    private sealed class DownloadTransport(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response(request));
    }

    private sealed class InterruptedContent(TaskCompletionSource entered) : Stream
    {
        private bool _sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (!_sent)
            {
                _sent = true;
                buffer.Span[..10].Fill(1);
                return 10;
            }
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return 0;
        }
    }

    private static YohaneMoraTime[] Uniform(int count) =>
        Enumerable.Range(0, count).Select(index => new YohaneMoraTime(index * 100, (index + 1) * 100, null)).ToArray();

    private sealed class TestDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("yoake-yohane-test-");
        public string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
