namespace MorseCodeAnalysis.Core.Dsp;

/// <summary>
/// 把指定頻率的音調移到 0 Hz，並用窄頻濾波只留下該頻率附近的聲音，每格輸出一個複數值。
/// 保留相位（而不只是音量），後續才能把整個點或劃的能量累加起來，從雜音中凸顯訊號。
/// </summary>
internal sealed class Baseband
{
    public required float[] Re { get; init; }
    public required float[] Im { get; init; }
    public int Length => Re.Length;

    /// <param name="audio">8 kHz 音訊。</param>
    /// <param name="frequency">每一格的音調頻率。</param>
    /// <param name="filterSeconds">濾波器長度；越長頻寬越窄，雜音越少，但太長會糊掉快速的點劃。</param>
    public static Baseband Extract(ReadOnlySpan<float> audio, float[] frequency, double filterSeconds)
    {
        int ticks = frequency.Length;
        int half = Math.Max(SignalGrid.TickSamples / 2, (int)(filterSeconds * SignalGrid.SampleRate / 2));
        var taps = new float[half * 2];
        double sum = 0;
        for (int i = 0; i < taps.Length; i++)
        {
            double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * (i + 0.5) / taps.Length);
            taps[i] = (float)w;
            sum += w;
        }
        for (int i = 0; i < taps.Length; i++) taps[i] = (float)(taps[i] * 2 / sum); // ×2：實數音調的振幅還原

        var mixedRe = new float[audio.Length];
        var mixedIm = new float[audio.Length];
        double phase = 0;
        for (int i = 0; i < audio.Length; i++)
        {
            double f = frequency[Math.Min(ticks - 1, i / SignalGrid.TickSamples)];
            phase += 2 * Math.PI * f / SignalGrid.SampleRate;
            if (phase > Math.PI) phase -= 2 * Math.PI;
            var (sin, cos) = MathF.SinCos((float)phase);
            mixedRe[i] = audio[i] * cos;
            mixedIm[i] = -audio[i] * sin;
        }

        var re = new float[ticks];
        var im = new float[ticks];
        for (int t = 0; t < ticks; t++)
        {
            int start = t * SignalGrid.TickSamples + SignalGrid.TickSamples / 2 - half;
            int from = Math.Max(0, -start), to = Math.Min(taps.Length, audio.Length - start);
            if (from >= to) continue;
            var h = taps.AsSpan(from, to - from);
            re[t] = VectorMath.Dot(h, mixedRe.AsSpan(start + from, to - from));
            im[t] = VectorMath.Dot(h, mixedIm.AsSpan(start + from, to - from));
        }
        return new Baseband { Re = re, Im = im };
    }
}
