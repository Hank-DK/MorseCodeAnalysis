namespace MorseCodeAnalysis.Core.Dsp;

/// <summary>
/// 摩斯音兩側頻率（±200 Hz）的音量。摩斯音只有單一頻率，不會出現在兩側，
/// 因此兩側的變化可用來得知背景雜訊的起伏與突發的爆音。
/// </summary>
internal static class SideBand
{
    private const float OffsetHz = 200;
    // 10 ms 的濾波在 ±200 Hz 處剛好完全濾掉摩斯音本身
    public const double FilterSeconds = 0.010;

    /// <summary>每格取兩側中較小的一側；只有一側有聲音時多半是別台訊號，不代表背景雜訊。</summary>
    public static float[] Measure(ReadOnlySpan<float> audio, float[] frequency)
    {
        float[] upper = Power(audio, frequency, OffsetHz), lower = Power(audio, frequency, -OffsetHz);
        for (int t = 0; t < upper.Length; t++) upper[t] = Math.Min(upper[t], lower[t]);
        return upper;
    }

    /// <summary>指定頻率偏移處，每格的音量（功率）。</summary>
    public static float[] Power(ReadOnlySpan<float> audio, float[] frequency, float offset)
    {
        Baseband z = Baseband.Extract(audio, Array.ConvertAll(frequency, f => f + offset), FilterSeconds);
        var power = new float[z.Length];
        for (int t = 0; t < power.Length; t++) power[t] = z.Re[t] * z.Re[t] + z.Im[t] * z.Im[t];
        return power;
    }
}

/// <summary>壓低突發爆音（雷電雜音、開關火花）：兩側頻率同時突然變大時，把那一小段音量降低。</summary>
internal static class ImpulseBlanker
{
    /// <param name="side"><see cref="SideBand.Measure"/> 的結果；爆音處會一併修正。</param>
    /// <returns>處理後的音訊；沒有偵測到爆音時直接回傳原陣列。</returns>
    public static float[] Apply(float[] audio, float[] side, float[] amplitude)
    {
        int ticks = side.Length;
        var gain = new float[ticks];
        bool found = false;
        const int block = 250, reach = 500;
        var original = (float[])side.Clone();
        var sample = new float[(reach * 2 + block) / 4 + 2];
        for (int from = 0; from < ticks; from += block)
        {
            int count = 0, to = Math.Min(ticks, from + block);
            for (int t = Math.Max(0, from - reach); t < Math.Min(ticks, to + reach) && count < sample.Length; t += 4) sample[count++] = original[t];
            Array.Sort(sample, 0, count);
            float typical = sample[count / 2];
            for (int t = from; t < to; t++)
            {
                float limit = Math.Max(12 * typical, 0.12f * amplitude[t] * amplitude[t]);
                bool impulse = original[t] > limit && limit > 0;
                gain[t] = impulse ? MathF.Sqrt(Math.Max(typical, 1e-3f * limit) / original[t]) : 1;
                if (impulse) side[t] = typical;
                found |= impulse;
            }
        }
        if (!found) return audio;

        var result = new float[audio.Length];
        for (int i = 0; i < audio.Length; i++)
        {
            int t = Math.Min(ticks - 1, i / SignalGrid.TickSamples);
            result[i] = audio[i] * Math.Min(gain[t], Math.Min(gain[Math.Max(0, t - 1)], gain[Math.Min(ticks - 1, t + 1)]));
        }
        return result;
    }
}
