using MorseCodeAnalysis.Core.Dsp;

namespace MorseCodeAnalysis.Tests;

public class ResamplerTests
{
    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    [InlineData(22050)]
    [InlineData(16000)]
    [InlineData(6000)]
    public void Process_KeepsToneAmplitudeAndTiming(int rate)
    {
        List<float> output = Resample(Tone(700, rate, 1), rate, 4096);
        Assert.InRange(output.Count, 7990, 8010);
        for (int i = 200; i < 7800; i++)
            Assert.InRange(output[i] - Math.Sin(2 * Math.PI * 700 * i / 8000), -0.01, 0.01);
    }

    [Fact]
    public void Process_RemovesFrequenciesThatWouldAlias()
    {
        // 7300 Hz 若未濾除，降到 8 kHz 後會變成 700 Hz，看起來就像摩斯音
        List<float> output = Resample(Tone(7300, 48000, 1), 48000, 4096);
        Assert.All(output.Skip(200).Take(7600), v => Assert.InRange(v, -0.002f, 0.002f));
    }

    [Fact]
    public void Process_ResultDoesNotDependOnBlockSize()
    {
        float[] input = Tone(700, 44100, 1);
        List<float> large = Resample(input, 44100, input.Length), small = Resample(input, 44100, 137);
        Assert.Equal(large.Count, small.Count);
        for (int i = 0; i < large.Count; i++) Assert.Equal(large[i], small[i], 4);
    }

    private static List<float> Resample(float[] input, int rate, int block)
    {
        var resampler = new StreamingResampler(rate, 8000);
        var output = new List<float>();
        for (int i = 0; i < input.Length; i += block) resampler.Process(input.AsSpan(i, Math.Min(block, input.Length - i)), output);
        resampler.Flush(output);
        return output;
    }

    private static float[] Tone(double frequency, int rate, double seconds)
    {
        var tone = new float[(int)(rate * seconds)];
        for (int i = 0; i < tone.Length; i++) tone[i] = (float)Math.Sin(2 * Math.PI * frequency * i / rate);
        return tone;
    }
}
