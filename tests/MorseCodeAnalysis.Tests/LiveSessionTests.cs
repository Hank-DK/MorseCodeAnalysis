using MorseCodeAnalysis.App;
using MorseCodeAnalysis.App.Audio;
using MorseCodeAnalysis.Core;

namespace MorseCodeAnalysis.Tests;

/// <summary>以模擬音源測試即時收音流程，不需要真的麥克風。</summary>
public class LiveSessionTests
{
    private const string Text = "CQ DE BV2ABC K";

    [Fact]
    public void LiveAudio_IsDecodedAndFinishedOnStop()
    {
        Result result = Run(_ => new FakeSource(), raw: true);
        Assert.Null(result.Error);
        Assert.Equal([true], result.Started);
        Assert.Equal(Text, result.Text);
    }

    [Theory]
    [InlineData(Failure.OnOpen)]
    [InlineData(Failure.OnStart)]
    [InlineData(Failure.AfterStart)]
    public void RawAudioUnsupported_FallsBackToNormalMode(Failure failure)
    {
        Result result = Run(raw => raw ? Create(failure) : new FakeSource(), raw: true);
        Assert.Null(result.Error);
        Assert.False(result.Started[^1]);
        Assert.Equal(Text, result.Text);
    }

    [Fact]
    public void AccessDenied_IsReportedWithoutRetry()
    {
        int opened = 0;
        Result result = Run(_ => { opened++; throw new UnauthorizedAccessException(); }, raw: true);
        Assert.IsType<UnauthorizedAccessException>(result.Error);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void DeviceRemovedWhileRecording_KeepsDecodedTextAndReportsError()
    {
        Result result = Run(_ => new FakeSource { FailAtEnd = true }, raw: true);
        Assert.IsType<InvalidOperationException>(result.Error);
        Assert.Equal(Text, result.Text);
    }

    public enum Failure { OnOpen, OnStart, AfterStart }

    private static FakeSource Create(Failure failure) => failure == Failure.OnOpen
        ? throw new InvalidOperationException("不支援")
        : new FakeSource { FailOnStart = failure == Failure.OnStart, FailImmediately = failure == Failure.AfterStart };

    private sealed record Result(string Text, List<bool> Started, Exception? Error);

    private static Result Run(Func<bool, ILiveSource> open, bool raw)
    {
        DecodingSession session = DecodingSession.ForLive(open, raw, new DecoderSettings());
        var characters = new List<DecodedCharacter>();
        var started = new List<bool>();
        Exception? error = null;
        using var ended = new ManualResetEventSlim();
        session.LiveStarted += started.Add;
        session.Updated += u =>
        {
            characters.AddRange(u.Decode.Committed);
            if (u.Decode.AnalyzedSeconds > 8) session.Stop();
        };
        session.Ended += e => { error = e; ended.Set(); };
        session.Start();
        Assert.True(ended.Wait(TimeSpan.FromSeconds(30)), "作業沒有在時限內結束");
        return new Result(MorseStreamDecoder.ToText(characters), started, error);
    }

    /// <summary>在背景快速送出預先產生的音訊。</summary>
    private sealed class FakeSource : ILiveSource
    {
        private Thread? _thread;
        private volatile bool _stop;

        public bool FailOnStart { get; init; }
        public bool FailImmediately { get; init; }
        public bool FailAtEnd { get; init; }

        public event Action<float[]>? SamplesAvailable;
        public event Action<Exception?>? Stopped;

        public int SampleRate => 8000;

        public void Start()
        {
            if (FailOnStart) throw new InvalidOperationException("不支援");
            _thread = new Thread(() =>
            {
                Exception? error = null;
                if (FailImmediately) error = new InvalidOperationException("不支援");
                else
                {
                    float[] audio = MorseSignalGenerator.Generate(Text, new SignalOptions { SnrDb = 10, TailSeconds = 1 });
                    foreach (float[] block in audio.Chunk(400)) SamplesAvailable?.Invoke(block);
                    if (FailAtEnd) error = new InvalidOperationException("裝置已移除");
                    else while (!_stop) Thread.Sleep(10);
                }
                Stopped?.Invoke(error);
            }) { IsBackground = true };
            _thread.Start();
        }

        public void Stop() => _stop = true;

        public void Dispose()
        {
            _stop = true;
            _thread?.Join();
        }
    }
}
