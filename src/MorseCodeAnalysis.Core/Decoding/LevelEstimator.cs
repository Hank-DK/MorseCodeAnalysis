using MorseCodeAnalysis.Core.Dsp;

namespace MorseCodeAnalysis.Core.Decoding;

/// <summary>每一格的雜訊強度與訊號振幅估計值。</summary>
/// <param name="Noise">雜訊功率（把 n 格相加時，雜訊的總功率約為 n × Noise）。</param>
/// <param name="Amplitude">按下電鍵時的音調振幅；沒有訊號時接近 0。</param>
internal sealed record SignalLevels(float[] Noise, float[] Amplitude);

/// <summary>估計雜訊底與訊號強度，兩者都隨時間變動，以應付訊號忽大忽小。</summary>
internal static class LevelEstimator
{
    private const int NoiseGrid = 125;        // 每 0.5 秒估一次雜訊
    private const int NoiseHalfWindow = 1000; // 前後各 4 秒
    private const int AmplitudeGrid = 25;     // 每 0.1 秒估一次振幅

    /// <summary>尚不知道點劃位置時的初步估計，只依據音量分布。</summary>
    public static SignalLevels EstimateBlind(Baseband z, int averageTicks)
    {
        float[] power = MovingPower(z, averageTicks);
        float[] noise = EstimateNoise(power, FindMuted(z));
        const int half = 150; // 前後各 0.6 秒，短到足以跟上快速衰落
        int points = (z.Length - 1) / AmplitudeGrid + 2;
        var amplitude = new float[points];
        for (int g = 0; g < points; g++)
        {
            int center = g * AmplitudeGrid;
            double s1 = 0, s2 = 0, sw = 0, n = 0;
            for (int t = Math.Max(0, center - half); t < Math.Min(z.Length, center + half); t += 2)
            {
                double w = 1 - Math.Abs(t - center) / (double)half;
                sw += w;
                s1 += w * power[t];
                s2 += w * power[t] * power[t];
                n += w * noise[t];
            }
            if (sw <= 0) continue;
            s1 /= sw; s2 /= sw; n /= sw;
            // 有聲與無聲混在一起時，E[y²]/E[y] 會自動偏向有聲的部分，扣掉雜訊影響後就是訊號功率，
            // 而且結果與「有聲所占的比例」無關，因此間隔很長時也不會低估。
            double excess = s1 - n;
            double signal = excess > 0.02 * n ? (s2 - 2 * n * n) / excess - 4 * n : 0;
            amplitude[g] = (float)Math.Sqrt(Math.Max(0, signal) / averageTicks);
        }
        return new SignalLevels(noise, Interpolate(amplitude, AmplitudeGrid, z.Length));
    }

    /// <summary>已有初步點劃位置時的精細估計：有聲處量振幅，無聲處量雜訊。</summary>
    public static SignalLevels Refine(Baseband z, IReadOnlyList<KeyMark> marks, SignalLevels blind, int averageTicks)
    {
        if (marks.Count == 0) return blind;

        float[] power = MovingPower(z, averageTicks);
        // 避開點劃邊緣，只取確定無聲的區段
        bool[] quiet = Array.ConvertAll(FindMuted(z), muted => !muted);
        int guard = averageTicks / 2 + 2;
        foreach (KeyMark m in marks)
            for (int t = Math.Max(0, m.Start - guard); t < Math.Min(z.Length, m.End + guard); t++) quiet[t] = false;

        int noisePoints = (z.Length - 1) / NoiseGrid + 2;
        var noise = new float[noisePoints];
        for (int g = 0; g < noisePoints; g++)
        {
            int center = g * NoiseGrid;
            double sum = 0; int count = 0;
            for (int t = Math.Max(0, center - NoiseHalfWindow); t < Math.Min(z.Length, center + NoiseHalfWindow); t++)
                if (quiet[t]) { sum += power[t]; count++; }
            float fallback = blind.Noise[Math.Clamp(center, 0, z.Length - 1)];
            // 無聲樣本太少時沿用初步估計；突發爆音會拉高平均，所以限制在初步估計的 2.5 倍以內
            noise[g] = count < 40 ? fallback : (float)Math.Clamp(sum / count, fallback * 0.4, fallback * 2.5);
        }
        float[] noiseTicks = Interpolate(noise, NoiseGrid, z.Length);

        var centers = new double[marks.Count];
        var level = new double[marks.Count];
        for (int i = 0; i < marks.Count; i++)
        {
            KeyMark m = marks[i];
            int length = Math.Max(1, m.End - m.Start);
            int chunks = Math.Max(1, (int)Math.Round((double)length / averageTicks));
            double energy = 0;
            for (int c = 0; c < chunks; c++)
            {
                double re = 0, im = 0;
                int a = m.Start + length * c / chunks, b = m.Start + length * (c + 1) / chunks;
                for (int t = Math.Max(0, a); t < Math.Min(z.Length, b); t++) { re += z.Re[t]; im += z.Im[t]; }
                int n = Math.Max(1, b - a);
                energy += (re * re + im * im) / n;
            }
            centers[i] = (m.Start + m.End) / 2.0;
            double noiseHere = noiseTicks[Math.Clamp((int)centers[i], 0, z.Length - 1)];
            level[i] = Math.Max(0, energy - chunks * noiseHere) / length;
        }

        int points = (z.Length - 1) / AmplitudeGrid + 2;
        var amplitude = new float[points];
        double longest = Math.Max(250, averageTicks * 12), shortest = Math.Max(100, averageTicks * 6);
        for (int g = 0; g < points; g++)
        {
            double at = g * AmplitudeGrid, sum = 0, sw = 0;
            // 訊號弱時平均久一點以求穩定；訊號強時縮短，才跟得上快速衰落
            int tick = Math.Clamp((int)at, 0, z.Length - 1);
            double strength = blind.Amplitude[tick] * (double)blind.Amplitude[tick] / noiseTicks[tick] * averageTicks;
            double half = Math.Clamp(longest * Math.Sqrt(15 / Math.Max(strength, 1e-3)), shortest, longest);
            for (int i = LowerBound(centers, at - half); i < marks.Count && centers[i] <= at + half; i++)
            {
                double w = (1.02 - Math.Abs(centers[i] - at) / half) * (marks[i].End - marks[i].Start);
                sum += w * Math.Sqrt(level[i]);
                sw += w;
            }
            amplitude[g] = sw > 0 ? (float)(sum / sw) : blind.Amplitude[tick];
        }
        return new SignalLevels(noiseTicks, Interpolate(amplitude, AmplitudeGrid, z.Length));
    }

    /// <summary>
    /// 背景雜訊相對於長時間平均的起伏倍率（只會放大，不會縮小）。
    /// 風聲、冷氣或接收機自動增益會讓雜訊慢慢變大變小，若不跟著調整，變大時會被誤認為訊號。
    /// </summary>
    /// <param name="side">摩斯音兩側頻率的音量，不受摩斯音本身影響。</param>
    public static float[] NoiseVariation(float[] side, bool[] muted)
    {
        const int half = 100; // 前後各 0.4 秒
        int n = side.Length;
        float[] average = EstimateNoise(side, muted);
        var prefix = new double[n + 1];
        for (int t = 0; t < n; t++) prefix[t + 1] = prefix[t] + side[t];
        var result = new float[n];
        for (int t = 0; t < n; t++)
        {
            int from = Math.Max(0, t - half), to = Math.Min(n, t + half);
            double recent = (prefix[to] - prefix[from]) / (to - from);
            result[t] = average[t] > 0 ? (float)Math.Clamp(recent / average[t], 1, 10) : 1;
        }
        return result;
    }

    /// <summary>以指定長度做同相累加後的功率（除以長度，使純雜訊的期望值等於 Noise）。</summary>
    public static float[] MovingPower(Baseband z, int averageTicks)
    {
        int n = z.Length, before = averageTicks / 2, after = averageTicks - before;
        var result = new float[n];
        double re = 0, im = 0;
        for (int t = -after; t < n; t++)
        {
            int add = t + after - 1, remove = t - before - 1;
            if (add >= 0 && add < n) { re += z.Re[add]; im += z.Im[add]; }
            if (remove >= 0 && remove < n) { re -= z.Re[remove]; im -= z.Im[remove]; }
            if (t >= 0) result[t] = (float)((re * re + im * im) / averageTicks);
        }
        return result;
    }

    /// <summary>
    /// 找出超過半秒的「完全無聲」。那是靜噪功能或剪接造成的，不是真正的背景雜訊；
    /// 若拿來估計，雜訊值會趨近於零，使恢復收音後的雜訊被誤認為訊號。
    /// 較短的完全無聲則可能是乾淨錄音的點劃間隔，仍要保留。
    /// </summary>
    public static bool[] FindMuted(Baseband z)
    {
        const int minimum = SignalGrid.TicksPerSecond / 2;
        float peak = 0;
        for (int t = 0; t < z.Length; t++) peak = Math.Max(peak, z.Re[t] * z.Re[t] + z.Im[t] * z.Im[t]);
        float limit = peak * 1e-9f;
        var muted = new bool[z.Length];
        int start = 0;
        for (int t = 0; t <= z.Length; t++)
        {
            if (t < z.Length && z.Re[t] * z.Re[t] + z.Im[t] * z.Im[t] <= limit) continue;
            if (t - start >= minimum) Array.Fill(muted, true, start, t - start);
            start = t + 1;
        }
        return muted;
    }

    private static float[] EstimateNoise(float[] power, bool[] muted)
    {
        int n = power.Length, points = (n - 1) / NoiseGrid + 2;
        var noise = new float[points];
        var sample = new float[NoiseHalfWindow * 2 / 3 + 2];
        var prefix = new double[sample.Length + 1];
        for (int g = 0; g < points; g++)
        {
            int center = g * NoiseGrid, count = 0;
            for (int t = Math.Max(0, center - NoiseHalfWindow); t < Math.Min(n, center + NoiseHalfWindow); t += 3)
                if (!muted[t]) sample[count++] = power[t];
            if (count < 40) { noise[g] = -1; continue; }
            Array.Sort(sample, 0, count);
            for (int i = 0; i < count; i++) prefix[i + 1] = prefix[i] + sample[i];

            // 純雜訊的功率呈指數分布。只看「低於 1.5 倍雜訊」的樣本，就不受訊號有多強、
            // 占多少時間影響；反覆代入直到估計值與樣本一致。
            const double cut = 1.5, truncatedMean = 0.5692;
            double estimate = sample[count / 10] / 0.105 + 1e-20;
            for (int iteration = 0; iteration < 40; iteration++)
            {
                int k = UpperBound(sample, count, (float)(estimate * cut));
                if (k < 8) k = Math.Min(8, count);
                double next = prefix[k] / k / truncatedMean;
                bool done = Math.Abs(next - estimate) < 0.002 * estimate;
                estimate = next + 1e-20;
                if (done) break;
            }
            noise[g] = (float)estimate;
        }
        FillMissing(noise);
        return Interpolate(noise, NoiseGrid, n);
    }

    /// <summary>無法估計的位置沿用最近的估計值。</summary>
    private static void FillMissing(float[] values)
    {
        for (int i = 1; i < values.Length; i++) if (values[i] < 0) values[i] = values[i - 1];
        for (int i = values.Length - 2; i >= 0; i--) if (values[i] < 0) values[i] = values[i + 1];
        for (int i = 0; i < values.Length; i++) if (values[i] < 0) values[i] = 0;
    }

    /// <summary>第一個大於或等於 value 的索引。</summary>
    private static int LowerBound(double[] sorted, double value)
    {
        int index = Array.BinarySearch(sorted, value);
        return index >= 0 ? index : ~index;
    }

    private static int UpperBound(float[] sorted, int count, float value)
    {
        int low = 0, high = count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (sorted[middle] <= value) low = middle + 1; else high = middle;
        }
        return low;
    }

    private static float[] Interpolate(float[] grid, int spacing, int length)
    {
        var result = new float[length];
        for (int t = 0; t < length; t++)
        {
            int g = t / spacing;
            float f = (t - g * spacing) / (float)spacing;
            result[t] = grid[g] + (grid[Math.Min(g + 1, grid.Length - 1)] - grid[g]) * f;
        }
        return result;
    }
}
