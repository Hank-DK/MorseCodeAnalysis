using MorseCodeAnalysis.Core.Dsp;

namespace MorseCodeAnalysis.Core.Decoding;

/// <summary>一段音訊的分析結果。時間單位為格（tick），從該段音訊開頭起算。</summary>
/// <param name="Levels">實際量測的雜訊與振幅（未套用解碼用的雜訊下限），用來顯示訊雜比。</param>
internal sealed record WindowResult(
    List<KeyMark> Marks, float[] Frequency, float[] Envelope, float[] Threshold, SignalLevels Levels, Baseband Signal);

/// <summary>分析一段音訊：找頻率、濾波、估計強度，再判定點劃。檔案與麥克風共用。</summary>
internal sealed class WindowDecoder
{
    private const int BlindAverageTicks = 6;
    // 每格訊雜比的上下限。下限避免把雜音起伏當成訊號；上限避免訊號很強時過度挑剔
    private const double MinAssumed = 0.75;
    private const double MaxAssumed = 3.2;

    private readonly PitchTracker _pitch = new();
    private readonly DecoderSettings _settings;
    private readonly KeyingDecoder _keying;

    public WindowDecoder(DecoderSettings settings)
    {
        _settings = settings;
        _keying = settings.FixedWpm is double wpm
            ? new KeyingDecoder(wpm / 1.15, wpm * 1.15)
            : new KeyingDecoder(settings.MinWpm, settings.MaxWpm);
    }

    /// <param name="audio">8 kHz 音訊。</param>
    /// <param name="offset">從第幾格開始解碼；之前的部分已解過，只用來估計頻率與強度。</param>
    /// <param name="knownMarks">offset 之前已確定的點劃。</param>
    public WindowResult Decode(float[] audio, int offset, IReadOnlyList<KeyMark> knownMarks,
        double? previousFrequency, double? previousDotTicks)
    {
        int ticks = audio.Length / SignalGrid.TickSamples;
        float[] frequency = _pitch.Track(audio, ticks, _settings, previousFrequency);

        // 第一輪：速度未知，用較寬的濾波取得初步結果
        Baseband z = Baseband.Extract(audio, frequency, 0.016);
        SignalLevels levels = LevelEstimator.EstimateBlind(z, BlindAverageTicks);
        float[] side = SideBand.Measure(audio, frequency);
        float[] blanked = ImpulseBlanker.Apply(audio, side, levels.Amplitude);
        if (!ReferenceEquals(blanked, audio))
        {
            audio = blanked;
            z = Baseband.Extract(audio, frequency, 0.016);
            levels = LevelEstimator.EstimateBlind(z, BlindAverageTicks);
        }
        float[] variation = LevelEstimator.NoiseVariation(side, LevelEstimator.FindMuted(z));
        SignalLevels limited = LimitNoiseFloor(levels, variation);
        List<KeyMark> marks = _keying.Decode(z, limited.Noise, Assumed(limited), offset, previousDotTicks);

        int average = BlindAverageTicks;
        if (marks.Count > 0)
        {
            // 第二輪：依速度收窄濾波、修正頻率誤差，並用已知的點劃位置重新量測強度
            double dot = Median(marks.Select(m => m.DotTicks));
            average = Math.Clamp((int)Math.Round(dot * 0.7), 3, 25);
            if (_settings.FixedFrequency is null) CorrectFrequency(z, marks, frequency);
            z = Baseband.Extract(audio, frequency, Math.Clamp(dot * 0.45 / SignalGrid.TicksPerSecond, 0.010, 0.040));
            List<KeyMark> all = [.. knownMarks, .. marks];
            levels = LevelEstimator.Refine(z, all, LevelEstimator.EstimateBlind(z, Math.Min(average, 10)), average);
            limited = LimitNoiseFloor(levels, variation);
            var range = (marks.Min(m => m.DotTicks) * 0.8, marks.Max(m => m.DotTicks) * 1.25);
            marks = _keying.Decode(z, limited.Noise, Assumed(limited), offset, previousDotTicks, range);
        }

        float[] power = LevelEstimator.MovingPower(z, average);
        float[] assumed = Assumed(limited);
        var envelope = new float[ticks];
        var threshold = new float[ticks];
        for (int t = 0; t < ticks; t++)
        {
            envelope[t] = MathF.Sqrt(power[t] / average);
            threshold[t] = EquivalentThreshold(assumed[t], average) * MathF.Sqrt(limited.Noise[t]);
        }
        return new WindowResult(marks, frequency, envelope, threshold, levels, z);
    }

    /// <summary>
    /// 訊號很強時，把雜訊估計值拉高到與訊號成固定比例，讓判斷門檻維持在振幅的一半左右；
    /// 否則門檻會跟著極低的雜訊往下掉，連濾波的尾音、回音都被當成訊號。
    /// </summary>
    /// <param name="variation">背景雜訊隨時間起伏的倍率。</param>
    private static SignalLevels LimitNoiseFloor(SignalLevels levels, float[] variation)
    {
        const double localRatio = 1 / MaxAssumed;
        const int block = 50, reach = 20; // 前後 4 秒內的最大振幅
        int n = levels.Noise.Length, blocks = (n + block - 1) / block;
        var peak = new float[blocks];
        for (int t = 0; t < n; t++) peak[t / block] = Math.Max(peak[t / block], levels.Amplitude[t]);
        float globalFloor = Math.Max(peak.Max() * peak.Max() * 1e-5f, 1e-14f);

        var noise = new float[n];
        for (int b = 0; b < blocks; b++)
        {
            float nearby = 0;
            for (int j = Math.Max(0, b - reach); j <= Math.Min(blocks - 1, b + reach); j++) nearby = Math.Max(nearby, peak[j]);
            // 附近有強訊號時，低 20 dB 以上的聲音視為殘響或雜質
            float floor = Math.Max(globalFloor, nearby * nearby * 0.01f * (float)(1 / (MinAssumed * MinAssumed)) * 0.25f);
            for (int t = b * block; t < Math.Min(n, (b + 1) * block); t++)
            {
                double local = levels.Amplitude[t] * localRatio;
                noise[t] = Math.Max(Math.Max(levels.Noise[t] * variation[t], floor), (float)(local * local));
            }
        }
        return levels with { Noise = noise };
    }
    /// <summary>每格預期的訊號振幅（相對於雜訊）。</summary>
    private static float[] Assumed(SignalLevels levels)
    {
        var result = new float[levels.Noise.Length];
        for (int t = 0; t < result.Length; t++)
        {
            double ratio = levels.Amplitude[t] / Math.Sqrt(levels.Noise[t]);
            result[t] = (float)Math.Clamp(ratio, MinAssumed, MaxAssumed);
        }
        return result;
    }

    /// <summary>找出「有訊號」與「只有雜訊」可能性相等時的音量，畫在圖上供使用者參考。</summary>
    private static float EquivalentThreshold(float a, int ticks)
    {
        // ln I0(x) ≈ x - ½ ln(2πx)，解 ln I0(2·a·Z) = a²·ticks
        double target = a * a * ticks, x = Math.Max(1, target);
        for (int i = 0; i < 4; i++) x = target + 0.5 * Math.Log(2 * Math.PI * Math.Max(x, 0.5));
        return (float)(x / (2 * a * ticks));
    }

    /// <summary>由點劃內的相位轉動速度，算出頻率的細微誤差並修正。</summary>
    private static void CorrectFrequency(Baseband z, List<KeyMark> marks, float[] frequency)
    {
        const int lag = 3, half = 500;
        int n = frequency.Length;
        var centers = new List<(int At, double Re, double Im, double Weight)>();
        foreach (KeyMark m in marks)
        {
            double re = 0, im = 0, energy = 0;
            for (int t = Math.Max(0, m.Start + 1); t < Math.Min(n, m.End - 1) - lag; t++)
            {
                re += z.Re[t + lag] * z.Re[t] + z.Im[t + lag] * z.Im[t];
                im += z.Im[t + lag] * z.Re[t] - z.Re[t + lag] * z.Im[t];
                energy += z.Re[t] * z.Re[t] + z.Im[t] * z.Im[t];
            }
            centers.Add(((m.Start + m.End) / 2, re, im, energy));
        }

        int first = 0;
        var correction = new float[n / 50 + 2];
        for (int g = 0; g < correction.Length; g++)
        {
            int at = g * 50;
            double re = 0, im = 0, energy = 0;
            while (first < centers.Count && centers[first].At < at - half) first++;
            for (int i = first; i < centers.Count && centers[i].At <= at + half; i++)
            {
                double w = 1 - Math.Abs(centers[i].At - at) / (half + 1.0);
                re += w * centers[i].Re;
                im += w * centers[i].Im;
                energy += w * centers[i].Weight;
            }
            // 相位雜亂代表此處不可靠，不修正
            if (energy > 0 && Math.Sqrt(re * re + im * im) > 0.35 * energy)
                correction[g] = (float)Math.Clamp(Math.Atan2(im, re) / (2 * Math.PI * lag) * SignalGrid.TicksPerSecond, -12, 12);
        }
        for (int t = 0; t < n; t++)
        {
            int g = t / 50;
            float f = (t - g * 50) / 50f;
            frequency[t] += correction[g] + (correction[g + 1] - correction[g]) * f;
        }
    }

    internal static double Median(IEnumerable<double> values)
    {
        double[] sorted = [.. values.Order()];
        return sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
    }
}
