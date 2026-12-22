using MorseCodeAnalysis.Core;
using Xunit.Abstractions;

namespace MorseCodeAnalysis.Tests;

/// <summary>沒有摩斯訊號時不應該解出文字。說話聲中偶爾會有很像單一點劃的聲音，因此容許極少數誤判。</summary>
public class AmbientSoundTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RoomNoise_ProducesNoText(int seed) => AssertFewLetters(AmbientSounds.Room(60, seed), 0);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Knocks_ProduceAlmostNoText(int seed) => AssertFewLetters(AmbientSounds.Knocks(60, seed), 3);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Speech_ProducesAlmostNoText(int seed) => AssertFewLetters(AmbientSounds.Speech(60, seed), 8);

    [Fact]
    public void Sensitivity_LowerRejectsMoreAmbientSound_HigherKeepsFaintLetters()
    {
        int Letters(float[] audio, int sensitivity) =>
            Score.DecodeAll(audio, 8000, new DecoderSettings { Sensitivity = sensitivity }).Replace(" ", "").Length;

        int[] speech = [.. new[] { -3, 0, 3 }.Select(level => Letters(AmbientSounds.Speech(60, 1), level))];
        output.WriteLine($"說話聲誤判：低 {speech[0]}、標準 {speech[1]}、高 {speech[2]}");
        Assert.True(speech[0] <= speech[1] && speech[1] <= speech[2] && speech[0] < speech[2]);

        // 調高靈敏度不可讓正常訊號的判讀變差
        const string text = "CQ CQ DE BV2ABC BV2ABC K";
        float[] signal = MorseSignalGenerator.Generate(text, new SignalOptions { SnrDb = -5, Seed = 3 });
        Assert.Equal(text, Score.DecodeAll(signal, 8000, new DecoderSettings { Sensitivity = 3 }));
        Assert.Equal(text, Score.DecodeAll(signal, 8000));
    }

    private void AssertFewLetters(float[] audio, int limit)
    {
        string text = Score.DecodeAll(audio, 8000);
        output.WriteLine($"[{text}]");
        Assert.True(text.Replace(" ", "").Length <= limit, $"誤判過多（上限 {limit} 字）：{text}");
    }
}
