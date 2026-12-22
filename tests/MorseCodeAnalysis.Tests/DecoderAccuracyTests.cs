using Xunit.Abstractions;

namespace MorseCodeAnalysis.Tests;

/// <summary>乾淨或輕微干擾的訊號：必須完全正確。</summary>
public class CleanSignalTests
{
    private const string Text = "CQ CQ DE BV2ABC BV2ABC K = THE QUICK BROWN FOX JUMPS OVER THE LAZY DOG 0123456789 /?.,";

    [Theory]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(13)]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(40)]
    [InlineData(50)]
    public void Decode_AnySpeed(double wpm) => AssertExact(new SignalOptions { Wpm = wpm });

    [Theory]
    [InlineData(300)]
    [InlineData(450)]
    [InlineData(1000)]
    [InlineData(1400)]
    public void Decode_AnyPitch(double frequency) => AssertExact(new SignalOptions { Frequency = frequency, SnrDb = 6 });

    [Theory]
    [InlineData(11025)]
    [InlineData(44100)]
    [InlineData(48000)]
    public void Decode_AnySampleRate(int sampleRate) => AssertExact(new SignalOptions { SampleRate = sampleRate, SnrDb = 6 });

    [Theory]
    [InlineData(0.001)]
    [InlineData(1.0)]
    public void Decode_AnyVolume(double amplitude) => AssertExact(new SignalOptions { Amplitude = amplitude, SnrDb = 6 });

    [Fact]
    public void Decode_StretchedSpacing() => AssertExact(new SignalOptions { SpacingStretch = 3, SnrDb = 6 });

    [Fact]
    public void Decode_SquelchedReceiver() =>
        AssertExact(new SignalOptions { Squelch = true, SnrDb = 3, LeadSeconds = 5, TailSeconds = 5 });

    [Fact]
    public void Decode_SteadyCarrierNearby() => AssertExact(new SignalOptions { CarrierHz = 1000, CarrierDb = 6, SnrDb = 6 });

    private static void AssertExact(SignalOptions options) =>
        Assert.Equal(Text, Score.DecodeAll(MorseSignalGenerator.Generate(Text, options), options.SampleRate));
}

/// <summary>雜音與不良收訊：錯誤率必須低於設定的上限。上限依實測結果再留餘裕，用來防止日後改壞。</summary>
public class NoisySignalTests(ITestOutputHelper output)
{
    private const string Text = "CQ CQ DE JH8XYZ/P JH8XYZ/P K = QSL VIA BUREAU MY ADDRESS: 47 KING ST. = PWR 5W TO VERTICAL = "
        + "JUMPING ZEBRAS QUICKLY VEXED WIZARDS OF FOGHORN BAY AT 1845Z ON 7.026 MHZ = TEMP -3 C TU 73";

    private static readonly SignalOptions Standard = new() { Seed = 901 };

    private static readonly Dictionary<string, (SignalOptions Options, double Limit)> Cases = new()
    {
        ["雜訊 0 dB"] = (Standard with { SnrDb = 0 }, 0.01),
        ["雜訊 -6 dB"] = (Standard with { SnrDb = -6 }, 0.05),
        ["雜訊 -8 dB"] = (Standard with { SnrDb = -8 }, 0.10),
        ["雜訊 -10 dB、10 WPM"] = (Standard with { SnrDb = -10, Wpm = 10 }, 0.08),
        ["雜訊 -3 dB、35 WPM"] = (Standard with { SnrDb = -3, Wpm = 35 }, 0.05),
        ["手打誤差 15%"] = (Standard with { Jitter = 0.15, SnrDb = 5 }, 0.03),
        ["手打誤差 20%"] = (Standard with { Jitter = 0.20, SnrDb = 5 }, 0.06),
        ["劃偏長"] = (Standard with { DashRatio = 4, SnrDb = 3 }, 0.02),
        ["劃偏短"] = (Standard with { DashRatio = 2.5, SnrDb = 3 }, 0.02),
        ["慢速衰落 15 dB"] = (Standard with { FadeDb = 15, FadePeriod = 6, SnrDb = 5 }, 0.05),
        ["快速衰落 10 dB"] = (Standard with { FadeDb = 10, FadePeriod = 1, SnrDb = 5 }, 0.05),
        ["頻率飄移 60 Hz"] = (Standard with { DriftHz = 60, SnrDb = 0 }, 0.02),
        ["速度加快 1.5 倍"] = (Standard with { SpeedChange = 1.5, SnrDb = 3 }, 0.03),
        ["每秒 1 次爆音"] = (Standard with { CrashesPerSecond = 1, SnrDb = 5 }, 0.05),
        ["窄頻接收機"] = (Standard with { ReceiverBandwidth = 300, SnrDb = -3 }, 0.03),
        ["相距 200 Hz 的他台"] = (Standard with { InterferenceOffsetHz = 200, InterferenceDb = -3, SnrDb = 5 }, 0.03),
    };

    public static TheoryData<string> CaseNames => new(Cases.Keys);

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Decode_StaysBelowErrorLimit(string name)
    {
        (SignalOptions options, double limit) = Cases[name];
        string actual = Score.DecodeAll(MorseSignalGenerator.Generate(Text, options), options.SampleRate);
        double error = Score.CharacterErrorRate(Text, actual);
        output.WriteLine($"{name}：字元錯誤率 {error:P1}（上限 {limit:P0}）\n{actual}");
        Assert.True(error <= limit, $"{name}：字元錯誤率 {error:P1} 超過上限 {limit:P0}\n{actual}");
    }
}
