using MorseCodeAnalysis.Core;

namespace MorseCodeAnalysis.Tests;

/// <summary>解碼器在各種使用情況下的行為。</summary>
public class DecoderBehaviorTests
{
    private const int Rate = 8000;

    [Fact]
    public void Noise_ProducesNoText()
    {
        for (int seed = 0; seed < 4; seed++) Assert.Equal("", Score.DecodeAll(Noise(60, 0.1, seed), Rate));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(5000)]
    [InlineData(80000)]
    public void SilenceOrTinyInput_ProducesNoText(int samples) => Assert.Equal("", Score.DecodeAll(new float[samples], Rate));

    [Fact]
    public void InvalidSamples_DoNotBreakLaterDecoding()
    {
        float[] audio = MorseSignalGenerator.Generate("CQ CQ DE BV2ABC K", new SignalOptions { SnrDb = 10, LeadSeconds = 8 });
        audio[100] = float.NaN;
        audio[200] = float.PositiveInfinity;
        Assert.Equal("CQ CQ DE BV2ABC K", Score.DecodeAll(audio, Rate));
    }

    [Fact]
    public void ClippedAudioWithDcOffset_IsDecoded()
    {
        float[] audio = MorseSignalGenerator.Generate("CQ DE BV2ABC K", new SignalOptions { SnrDb = 10, Amplitude = 2 });
        for (int i = 0; i < audio.Length; i++) audio[i] = Math.Clamp(audio[i], -0.8f, 0.8f) + 0.15f;
        Assert.Equal("CQ DE BV2ABC K", Score.DecodeAll(audio, Rate));
    }

    [Fact]
    public void TwoStationsTakingTurns_AreBothDecoded()
    {
        // 頻率、速度、強度都不同的兩台輪流發報
        var first = new SignalOptions { Frequency = 620, Wpm = 18, Amplitude = 0.4, TailSeconds = 1 };
        var second = new SignalOptions { Frequency = 810, Wpm = 27, Amplitude = 0.12, TailSeconds = 1 };
        float[] audio =
        [
            .. MorseSignalGenerator.Generate("CQ CQ DE BV2ABC BV2ABC K", first),
            .. MorseSignalGenerator.Generate("BV2ABC DE JA1XYZ JA1XYZ KN", second),
            .. MorseSignalGenerator.Generate("JA1XYZ DE BV2ABC R TNX UR 599 599 K", first),
            .. MorseSignalGenerator.Generate("R R TU 73 DE JA1XYZ", second),
        ];
        AddNoise(audio, 0.04);
        Assert.Equal("CQ CQ DE BV2ABC BV2ABC K BV2ABC DE JA1XYZ JA1XYZ KN JA1XYZ DE BV2ABC R TNX UR 599 599 K R R TU 73 DE JA1XYZ",
            Score.DecodeAll(audio, Rate));
    }

    [Fact]
    public void TuningCarrierBeforeMessage_ProducesNoText()
    {
        var carrier = new float[Rate * 6];
        for (int i = 0; i < carrier.Length; i++) carrier[i] = (float)(0.3 * Math.Sin(2 * Math.PI * 700 * i / Rate));
        float[] audio = [.. new float[Rate], .. carrier, .. MorseSignalGenerator.Generate("VVV DE BV2ABC", new SignalOptions { LeadSeconds = 2 })];
        AddNoise(audio, 0.03);
        Assert.Equal("VVV DE BV2ABC", Score.DecodeAll(audio, Rate));
    }

    [Theory]
    [InlineData("SOS")]
    [InlineData("K")]
    [InlineData("73")]
    public void VeryShortMessage_IsNotMistakenForNoise(string text) =>
        Assert.Equal(text, Score.DecodeAll(MorseSignalGenerator.Generate(text, new SignalOptions { SnrDb = 10, Jitter = 0.15, TailSeconds = 5 }), Rate));

    [Fact]
    public void Prosigns_AreShownAsSingleSymbol() =>
        Assert.Equal("TU 73 <SK>", Score.DecodeAll(MorseSignalGenerator.Generate("TU 73 <SK>", new SignalOptions { SnrDb = 10 }), Rate));

    [Fact]
    public void FixedFrequency_SelectsTheWeakerStation()
    {
        var weak = new SignalOptions { Frequency = 600, SnrDb = 10, InterferenceOffsetHz = 250, InterferenceDb = 9 };
        float[] audio = MorseSignalGenerator.Generate("CQ CQ DE BV2ABC BV2ABC K", weak);
        Assert.Equal("CQ CQ DE BV2ABC BV2ABC K", Score.DecodeAll(audio, Rate, new DecoderSettings { FixedFrequency = 600 }));
    }

    [Fact]
    public void FixedWpm_IsRespected()
    {
        // 全是劃的內容，光靠聲音無法分辨是快速的劃或慢速的點，指定速度後才有唯一答案
        float[] audio = MorseSignalGenerator.Generate("TTT", new SignalOptions { Wpm = 20, SnrDb = 10 });
        Assert.Equal("TTT", Score.DecodeAll(audio, Rate, new DecoderSettings { FixedWpm = 20 }));
    }

    [Fact]
    public void LiveMode_MatchesTextAndReportsStatus()
    {
        const string text = "CQ CQ DE BV2ABC BV2ABC PSE K";
        float[] audio = MorseSignalGenerator.Generate(text, new SignalOptions { SnrDb = 3, TailSeconds = 5 });
        var decoder = new MorseStreamDecoder(Rate, traceSeconds: 10);
        var committed = new List<DecodedCharacter>();
        bool sawPending = false;
        DecodeUpdate? withSignal = null;
        for (int i = 0; i < audio.Length; i += 3200)
        {
            decoder.AddSamples(audio.AsSpan(i, Math.Min(3200, audio.Length - i)));
            DecodeUpdate update = decoder.Process();
            committed.AddRange(update.Committed);
            sawPending |= update.Pending.Count > 0;
            if (update.Wpm is not null) withSignal = update;
            Assert.Equal(decoder.Trace.Envelope.Count, decoder.Trace.Threshold.Count);
            Assert.Equal(decoder.Trace.Envelope.Count, decoder.Trace.KeyDown.Count);
        }

        // 結尾有足夠的靜音，不必呼叫 finish 也應全部確定
        Assert.Equal(text, MorseStreamDecoder.ToText(committed));
        Assert.True(sawPending);
        Assert.InRange(withSignal!.Frequency, 695, 705);
        Assert.InRange(withSignal.Wpm!.Value, 18, 22);
        Assert.InRange(withSignal.SignalToNoiseDb!.Value, 0, 6);
        Assert.True(decoder.Trace.Envelope.Count <= 10 * 250 * 5 / 4);
        Assert.True(committed.Zip(committed.Skip(1)).All(pair => pair.First.EndSeconds < pair.Second.StartSeconds));
    }

    [Fact]
    public void EndlessMachineSound_DoesNotSlowDownForever()
    {
        // 連續 100 秒、間隔固定的嗶聲永遠不會出現字元間隔，待分析的範圍不可無限變長
        var beeps = new float[Rate * 100];
        for (int i = 0; i < beeps.Length; i++) if (i / 480 % 2 == 0) beeps[i] = (float)(0.3 * Math.Sin(2 * Math.PI * 700 * i / Rate));
        AddNoise(beeps, 0.02);
        var decoder = new MorseStreamDecoder(Rate, traceSeconds: 10);
        double slowest = 0;
        for (int i = 0; i < beeps.Length; i += Rate * 4)
        {
            decoder.AddSamples(beeps.AsSpan(i, Rate * 4));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            decoder.Process();
            slowest = Math.Max(slowest, clock.Elapsed.TotalSeconds);
        }
        Assert.True(slowest < 10, $"單次分析最久 {slowest:F1} 秒");
        Assert.True(decoder.Trace.Envelope.Count <= 70 * 250, $"保留了 {decoder.Trace.Envelope.Count / 250} 秒的資料");
    }

    [Fact]
    public void AddSamples_AfterFinish_Throws()
    {
        var decoder = new MorseStreamDecoder(Rate);
        decoder.Process(finish: true);
        Assert.Throws<ObjectDisposedException>(() => decoder.AddSamples(new float[10]));
    }

    private static float[] Noise(double seconds, double sigma, int seed)
    {
        var audio = new float[(int)(seconds * Rate)];
        AddNoise(audio, sigma, seed);
        return audio;
    }

    private static void AddNoise(float[] audio, double sigma, int seed = 7)
    {
        var random = new Random(seed);
        for (int i = 0; i < audio.Length; i++)
            audio[i] += (float)(sigma * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble()));
    }
}
