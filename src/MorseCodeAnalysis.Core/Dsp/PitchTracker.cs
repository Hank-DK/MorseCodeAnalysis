namespace MorseCodeAnalysis.Core.Dsp;

/// <summary>
/// 從頻譜找出摩斯音的頻率，並隨時間追蹤（容許緩慢飄移，也容許換另一台發報而跳頻）。
/// </summary>
internal sealed class PitchTracker
{
    private const int FrameSize = 512;      // 64 ms
    private const int Hop = 256;            // 32 ms
    private const int BlockFrames = 16;     // 約 0.5 秒決定一次頻率
    private const int HalfWindowFrames = 48; // 前後各約 1.5 秒一起平均，短暫雜音才不會帶走頻率
    private const double BinWidth = (double)SignalGrid.SampleRate / FrameSize;

    private readonly Fft _fft = new(FrameSize);
    private readonly float[] _window = new float[FrameSize];
    private readonly float[] _re = new float[FrameSize];
    private readonly float[] _im = new float[FrameSize];

    public PitchTracker()
    {
        for (int i = 0; i < FrameSize; i++)
            _window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * (i + 0.5) / FrameSize));
    }

    /// <summary>回傳每一格（tick）的音調頻率。previousFrequency 用來讓前後兩次分析保持連貫。</summary>
    public float[] Track(ReadOnlySpan<float> audio, int tickCount, DecoderSettings settings, double? previousFrequency)
    {
        var result = new float[tickCount];
        if (settings.FixedFrequency is double fixedFrequency)
        {
            Array.Fill(result, (float)fixedFrequency);
            return result;
        }

        int firstBin = Math.Max(3, (int)Math.Ceiling(settings.MinFrequency / BinWidth));
        int lastBin = Math.Min(FrameSize / 2 - 3, (int)Math.Floor(settings.MaxFrequency / BinWidth));
        const int margin = 20;
        int low = Math.Max(1, firstBin - margin), high = Math.Min(FrameSize / 2 - 1, lastBin + margin);
        int bins = high - low + 1;

        int frames = Math.Max(1, (audio.Length - FrameSize) / Hop + 1);
        var amplitude = new float[frames][];
        for (int f = 0; f < frames; f++) amplitude[f] = Amplitudes(audio, f * Hop, low, bins);

        int blocks = Math.Max(1, (frames + BlockFrames - 1) / BlockFrames);
        int candidates = lastBin - firstBin + 1;
        var scores = new float[blocks][];
        var peaks = new float[blocks][];
        for (int b = 0; b < blocks; b++)
            (scores[b], peaks[b]) = ScoreBlock(amplitude, b * BlockFrames + BlockFrames / 2, firstBin - low, candidates);

        int[] path = SmoothPath(scores, previousFrequency is double p ? (int)Math.Round(p / BinWidth) - firstBin : null);

        var blockFrequency = new double[blocks];
        for (int b = 0; b < blocks; b++)
            blockFrequency[b] = (firstBin + path[b] + peaks[b][path[b]]) * BinWidth;

        const double ticksPerBlock = (double)BlockFrames * Hop / SignalGrid.TickSamples;
        for (int t = 0; t < tickCount; t++)
        {
            double position = Math.Clamp((t - FrameSize / 2.0 / SignalGrid.TickSamples) / ticksPerBlock - 0.5, 0, blocks - 1);
            int b0 = (int)position, b1 = Math.Min(b0 + 1, blocks - 1);
            double fraction = position - b0;
            // 差距小視為飄移，平滑內插；差距大視為換台，直接切換
            result[t] = (float)(Math.Abs(blockFrequency[b0] - blockFrequency[b1]) < 2.5 * BinWidth
                ? blockFrequency[b0] + (blockFrequency[b1] - blockFrequency[b0]) * fraction
                : blockFrequency[fraction < 0.5 ? b0 : b1]);
        }
        return result;
    }

    private float[] Amplitudes(ReadOnlySpan<float> audio, int start, int low, int bins)
    {
        for (int i = 0; i < FrameSize; i++)
        {
            _re[i] = start + i < audio.Length ? audio[start + i] * _window[i] : 0;
            _im[i] = 0;
        }
        _fft.Transform(_re, _im);
        var result = new float[bins];
        for (int i = 0; i < bins; i++)
            result[i] = MathF.Sqrt(_re[low + i] * _re[low + i] + _im[low + i] * _im[low + i]);
        return result;
    }

    private static (float[] Score, float[] Peak) ScoreBlock(float[][] amplitude, int center, int offset, int candidates)
    {
        int from = Math.Max(0, center - HalfWindowFrames), to = Math.Min(amplitude.Length, center + HalfWindowFrames);
        int bins = amplitude[0].Length, count = Math.Max(1, to - from);
        var mean = new double[bins];
        var square = new double[bins];
        for (int f = from; f < to; f++)
        {
            float[] row = amplitude[f];
            for (int i = 0; i < bins; i++)
            {
                mean[i] += row[i];
                square[i] += row[i] * row[i];
            }
        }
        for (int i = 0; i < bins; i++)
        {
            mean[i] /= count;
            square[i] /= count;
        }

        var score = new float[candidates];
        var peak = new float[candidates];
        Span<double> neighbours = stackalloc double[41];
        for (int c = 0; c < candidates; c++)
        {
            int i = c + offset, n = 0;
            for (int j = Math.Max(0, i - 20); j <= Math.Min(bins - 1, i + 20); j++)
                if (Math.Abs(j - i) > 2) neighbours[n++] = mean[j];
            var sorted = neighbours[..n];
            sorted.Sort();
            double floor = sorted[n / 2] + 1e-9;

            // 固定不變的載波（變動小）不是摩斯訊號，降低它的分數；
            // 旁邊的頻率格也會收到同一個載波的餘波，所以改看附近最強的那一格
            int strongest = i;
            for (int j = Math.Max(0, i - 2); j <= Math.Min(bins - 1, i + 2); j++) if (mean[j] > mean[strongest]) strongest = j;
            double variation = Math.Sqrt(Math.Max(0, square[strongest] - mean[strongest] * mean[strongest])) / (mean[strongest] + 1e-12);
            double keyed = Math.Clamp((variation - 0.15) / 0.25, 0.05, 1);
            score[c] = (float)(Math.Log(mean[i] / floor + 1e-9) * keyed);

            double a = Math.Log(mean[Math.Max(0, i - 1)] + 1e-12), m = Math.Log(mean[i] + 1e-12), z = Math.Log(mean[Math.Min(bins - 1, i + 1)] + 1e-12);
            double curvature = a - 2 * m + z;
            peak[c] = curvature < -1e-6 ? (float)Math.Clamp(0.5 * (a - z) / curvature, -0.5, 0.5) : 0;
        }
        return (score, peak);
    }

    /// <summary>以動態規劃找出整段最合理的頻率軌跡：頻率可小幅移動，大幅跳動要有明顯證據。</summary>
    private static int[] SmoothPath(float[][] scores, int? previous)
    {
        const float stepCost = 0.15f, jumpCost = 2.5f;
        int blocks = scores.Length, bins = scores[0].Length;
        var total = new float[bins];
        var from = new int[blocks][];
        for (int i = 0; i < bins; i++)
            total[i] = scores[0][i] - (previous is int p ? Math.Min(jumpCost, Math.Abs(i - p) * stepCost) : 0);
        from[0] = new int[bins];

        for (int b = 1; b < blocks; b++)
        {
            int bestIndex = Array.IndexOf(total, total.Max());
            var next = new float[bins];
            from[b] = new int[bins];
            for (int i = 0; i < bins; i++)
            {
                float best = total[bestIndex] - jumpCost;
                int source = bestIndex;
                for (int j = Math.Max(0, i - 2); j <= Math.Min(bins - 1, i + 2); j++)
                {
                    float value = total[j] - Math.Abs(i - j) * stepCost;
                    if (value > best) (best, source) = (value, j);
                }
                next[i] = best + scores[b][i];
                from[b][i] = source;
            }
            total = next;
        }

        var path = new int[blocks];
        path[^1] = Array.IndexOf(total, total.Max());
        for (int b = blocks - 1; b > 0; b--) path[b - 1] = from[b][path[b]];
        return path;
    }
}
