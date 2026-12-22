using MorseCodeAnalysis.Core.Dsp;

namespace MorseCodeAnalysis.Core.Decoding;

/// <summary>一個點或劃之前的間隔種類。</summary>
internal enum GapKind
{
    /// <summary>分析範圍的開頭，之前沒有其他點劃。</summary>
    Leading,
    /// <summary>同一個字元內的短間隔。</summary>
    Element,
    /// <summary>字元或單字之間的間隔。</summary>
    Long,
    /// <summary>長時間靜音。</summary>
    Silence,
}

/// <summary>判定出的一個點或劃，時間單位為格（tick）。</summary>
/// <param name="DotTicks">此處的點長，也就是當下的發報速度。</param>
/// <param name="Evidence">「有訊號」相對於「只有雜訊」的對數可能性比，越大越可靠。</param>
/// <param name="TypeMargin">判為點（或劃）比另一種解讀好多少；接近 0 代表兩者難以分辨。</param>
/// <param name="GapMargin">之前的間隔種類比另一種解讀好多少。</param>
internal readonly record struct KeyMark(
    int Start, int End, bool IsDash, double DotTicks, GapKind GapBefore, float Evidence, float TypeMargin, float GapMargin);

/// <summary>
/// 找出最能解釋整段音訊的點、劃與間隔排列。
/// </summary>
/// <remarks>
/// 做法是通訊接收機常用的最大可能性序列估計（Viterbi 演算法），屬於固定公式的統計計算，
/// 沒有訓練資料也沒有模型檔。相較於「音量超過門檻就算有聲」，它同時考慮：
/// 整個點或劃累積的能量、長度是否符合 1:3 的比例、間隔是否合理，以及速度是否連貫，
/// 因此雜音中的單一爆音或短暫中斷不會直接變成錯字。
/// </remarks>
internal sealed class KeyingDecoder
{
    // 速度以約 6% 為一級，同時評估所有速度，不需要事先知道發報速度
    private const double SpeedRatio = 1.06;
    // 同相累加的最長時間（格）。太長時頻率的些微誤差會讓能量互相抵消
    private const int MaxCoherentTicks = 25;
    private const int CarrierMinTicks = 300;
    private const int CarrierCoherentTicks = 10;
    private const float CarrierCost = 14f;
    private const float SilenceCost = 8f;
    private const float Unreachable = -1e9f;

    private readonly double[] _dotTicks;
    private readonly Prior[] _dot, _dash, _elementGap, _longGap;
    private readonly int[] _silenceTicks;

    /// <summary>某個速度下，各種長度的對數機率；Values[i] 對應長度 From + i。</summary>
    private readonly record struct Prior(int From, float[] Values)
    {
        public int To => From + Values.Length - 1;
    }

    public KeyingDecoder(double minWpm, double maxWpm)
    {
        double shortest = SignalGrid.DotTicks(maxWpm), longest = SignalGrid.DotTicks(minWpm);
        int count = Math.Max(1, (int)Math.Ceiling(Math.Log(longest / shortest) / Math.Log(SpeedRatio)) + 1);
        _dotTicks = new double[count];
        _dot = new Prior[count];
        _dash = new Prior[count];
        _elementGap = new Prior[count];
        _longGap = new Prior[count];
        _silenceTicks = new int[count];
        for (int k = 0; k < count; k++)
        {
            double u = _dotTicks[k] = shortest * Math.Pow(SpeedRatio, k);
            _dot[k] = Build(u, 0.45, 1.75, r => 0.5 * Spread(r, 1));
            _dash[k] = Build(u, 1.75, 4.8, r => 0.5 * Spread(r, 3));
            _elementGap[k] = Build(u, 0.4, 1.9, r => 0.62 * Spread(r, 1));
            // 字元與單字間隔合併成一類，另外再分；有些人會刻意拉長間隔，所以加上一段平坦的分布
            _longGap[k] = Build(u, 1.6, 10, r => 0.38 * (0.6 * Spread(r, 3) + 0.25 * Spread(r, 7) + 0.15 / (r * Math.Log(10 / 1.6))));
            _silenceTicks[k] = _longGap[k].To + 1;
        }
    }

    /// <summary>長度比例的機率密度：多數很準確（窄分布），少數誤差較大（寬分布，對應手打）。</summary>
    private static double Spread(double ratio, double nominal)
    {
        double x = Math.Log(ratio / nominal);
        return (0.7 * Normal(x, 0.08) + 0.3 * Normal(x, 0.28)) / ratio;
    }

    private static double Normal(double x, double sigma) => Math.Exp(-0.5 * x * x / (sigma * sigma)) / (sigma * 2.5066);

    private static Prior Build(double dotTicks, double from, double to, Func<double, double> density)
    {
        int first = Math.Max(1, (int)Math.Round(from * dotTicks)), last = Math.Max(first, (int)Math.Round(to * dotTicks));
        var values = new float[last - first + 1];
        for (int i = 0; i < values.Length; i++)
            values[i] = (float)Math.Log(density((first + i) / dotTicks) / dotTicks + 1e-30);
        return new Prior(first, values);
    }

    /// <param name="z">窄頻訊號。</param>
    /// <param name="noise">每格的雜訊功率。</param>
    /// <param name="assumed">每格預期的「訊號振幅／雜訊」比。</param>
    /// <param name="offset">從第幾格開始解碼（之前的部分只供估計雜訊）。</param>
    /// <param name="previousDotTicks">先前的點長；讓前後兩次分析的速度保持連貫。</param>
    /// <param name="dotRange">只評估此範圍內的點長；null 代表全部。</param>
    public List<KeyMark> Decode(Baseband z, float[] noise, float[] assumed, int offset, double? previousDotTicks, (double Min, double Max)? dotRange = null)
    {
        int slowest = _dotTicks.Length - 1, fastest = 0;
        if (dotRange is var (min, max))
        {
            while (fastest < slowest && _dotTicks[fastest + 1] <= min) fastest++;
            while (slowest > fastest && _dotTicks[slowest - 1] >= max) slowest--;
        }
        return Decode(z, noise, assumed, offset, previousDotTicks, fastest, slowest - fastest + 1);
    }

    private List<KeyMark> Decode(Baseband z, float[] noise, float[] assumed, int offset, double? previousDotTicks, int fastest, int speeds)
    {
        int length = z.Length - offset;
        ReadOnlySpan<Prior> dot = _dot.AsSpan(fastest, speeds), dash = _dash.AsSpan(fastest, speeds);
        int minDot = dot[0].From, maxDot = dot[^1].To, minDash = dash[0].From, maxDash = dash[^1].To;
        var marks = new List<KeyMark>();
        if (length < 2) return marks;

        // 前綴和：任意區段的能量都能用兩次查表得到
        var sumRe = new double[length + 1];
        var sumIm = new double[length + 1];
        for (int t = 0; t < length; t++)
        {
            double scale = 1 / Math.Sqrt(noise[t + offset]);
            sumRe[t + 1] = sumRe[t] + z.Re[t + offset] * scale;
            sumIm[t + 1] = sumIm[t] + z.Im[t + offset] * scale;
        }

        var evidence = new EvidenceTable(sumRe, sumIm, assumed, offset);
        int stride = length + 1;
        // 時間反向存放，讓「往回看 d 格」變成連續記憶體，才能使用向量指令
        var mark = new float[speeds * stride];
        var gap = new float[speeds * stride];
        Array.Fill(mark, Unreachable);
        Array.Fill(gap, Unreachable);
        var initial = new float[speeds];
        for (int k = 0; k < speeds; k++)
        {
            initial[k] = previousDotTicks is double u ? -Math.Min(5f, (float)(25 * Math.Abs(Math.Log(_dotTicks[fastest + k] / u)))) : -3f;
            gap[k * stride + length] = initial[k];
        }

        var dotEvidence = new float[maxDot + 1];
        var dashEvidence = new float[maxDash + 1];
        var longScore = new float[speeds];
        var elementScore = new float[speeds];

        // 長時間靜音：記錄「目前為止最佳的結尾」，之後不論靜音多久都不再增加代價
        var silenceScore = new float[stride];
        var silenceFrom = new int[stride];
        var silenceSpeed = new int[stride];
        silenceScore[0] = Unreachable;
        // 持續載波（調機音）：不輸出文字，也不讓它干擾前後的解碼
        var carrierEvidence = evidence.CarrierPrefix(length, CarrierCoherentTicks);
        double carrierBest = Unreachable;
        int carrierBestStart = 0;
        var carrierStart = new int[stride];
        var bestGapSpeed = new int[stride];

        for (int t = 1; t <= length; t++)
        {
            evidence.Fill(dotEvidence, t, minDot, Math.Min(maxDot, t), 1);
            evidence.Fill(dashEvidence, t, minDash, Math.Min(maxDash, t), 3);

            int column = length - t;
            float silence = silenceScore[t - 1];
            int from = silenceFrom[t - 1], fromSpeed = silenceSpeed[t - 1];
            for (int k = 0; k < speeds; k++)
            {
                int row = k * stride + column;
                float best = Math.Max(Best(gap, row, t, _dot[fastest + k], dotEvidence), Best(gap, row, t, _dash[fastest + k], dashEvidence));
                mark[row] = Math.Max(best, Unreachable);
                elementScore[k] = Best(mark, row, t, _elementGap[fastest + k]);
                longScore[k] = Best(mark, row, t, _longGap[fastest + k]);
                int before = t - _silenceTicks[fastest + k];
                if (before >= 0 && mark[k * stride + length - before] - SilenceCost > silence)
                    (silence, from, fromSpeed) = (mark[k * stride + length - before] - SilenceCost, before, k);
            }

            if (t > CarrierMinTicks)
            {
                int s = t - CarrierMinTicks, bestSpeed = bestGapSpeed[s];
                // 開頭的幾格只涵蓋一部分載波，數值偏低，改以第一個完整區段代替，否則開頭會被另外判成一個點
                int full = s + CarrierCoherentTicks;
                double first = carrierEvidence[full] - carrierEvidence[full - 1];
                double enter = gap[bestSpeed * stride + length - s] - CarrierCost - carrierEvidence[full] + first * CarrierCoherentTicks;
                if (enter > carrierBest) (carrierBest, carrierBestStart) = (enter, s);
                carrierStart[t] = carrierBestStart;
                float leave = (float)(carrierBest + carrierEvidence[t]);
                if (leave > silence) (silence, from, fromSpeed) = (leave, t, -1);
            }
            (silenceScore[t], silenceFrom[t], silenceSpeed[t]) = (silence, from, fromSpeed);

            float bestGap = float.NegativeInfinity;
            for (int k = 0; k < speeds; k++)
            {
                float value = Math.Max(elementScore[k], Math.Max(silence - ResumeCost(fromSpeed, k), initial[k]));
                for (int j = Math.Max(0, k - 2); j <= Math.Min(speeds - 1, k + 2); j++)
                    value = Math.Max(value, longScore[j] - ShiftCost(j, k));
                gap[k * stride + column] = value;
                if (value > bestGap) (bestGap, bestGapSpeed[t]) = (value, k);
            }
        }

        // 結尾：選總分最高的位置；若沒有任何排列比「全是雜訊」更合理，就不輸出
        float final = initial.Max();
        int endSpeed = -1, end = 0;
        for (int k = 0; k < speeds; k++)
            for (int t = 1; t <= length; t++)
                if (mark[k * stride + length - t] > final) (final, endSpeed, end) = (mark[k * stride + length - t], k, t);
        if (silenceScore[length] > final && silenceSpeed[length] < 0)
        {
            int carrierEnd = silenceFrom[length];
            end = carrierStart[carrierEnd];
            endSpeed = bestGapSpeed[end];
            var stub = TraceGap(end, endSpeed);
            (end, endSpeed) = (stub.End, stub.Speed);
        }

        while (endSpeed >= 0)
        {
            int row = endSpeed * stride + length - end;
            (float dotScore, int dotLength) = BestIndex(gap, row, end, _dot[fastest + endSpeed], d => evidence.Of(end, d, 1));
            (float dashScore, int dashLength) = BestIndex(gap, row, end, _dash[fastest + endSpeed], d => evidence.Of(end, d, 3));
            bool isDash = dashScore > dotScore;
            int duration = isDash ? dashLength : dotLength;
            int start = end - duration;
            var previous = TraceGap(start, endSpeed);
            marks.Add(new KeyMark(start + offset, end + offset, isDash, _dotTicks[fastest + endSpeed], previous.Kind, evidence.Of(end, duration, isDash ? 3 : 1),
                Math.Abs(dashScore - dotScore), previous.Margin));
            (end, endSpeed) = (previous.End, previous.Speed);
        }
        marks.Reverse();
        return marks;

        // 還原「在時間 t、速度 k 即將開始下一個點劃」之前是哪一種間隔
        (GapKind Kind, int End, int Speed, float Margin) TraceGap(int t, int k)
        {
            float best = initial[k];
            (GapKind, int, int) result = (GapKind.Leading, 0, -1);
            if (t == 0) return (GapKind.Leading, 0, -1, float.PositiveInfinity);
            int row = k * stride + length - t;
            (float element, int d) = BestIndex(mark, row, t, _elementGap[fastest + k], null);
            float score, separated = best; // separated：所有「不是字元內短間隔」的解讀中最好的分數
            if (element > best) (best, result) = (element, (GapKind.Element, t - d, k));
            for (int j = Math.Max(0, k - 2); j <= Math.Min(speeds - 1, k + 2); j++)
            {
                (score, d) = BestIndex(mark, j * stride + length - t, t, _longGap[fastest + j], null);
                score -= ShiftCost(j, k);
                separated = Math.Max(separated, score);
                if (score > best) (best, result) = (score, (GapKind.Long, t - d, j));
            }
            float resumed = silenceScore[t] - ResumeCost(silenceSpeed[t], k);
            separated = Math.Max(separated, resumed);
            float margin = Math.Abs(element - separated);
            if (resumed > best)
            {
                if (silenceSpeed[t] >= 0) return (GapKind.Silence, silenceFrom[t], silenceSpeed[t], margin);
                int s = carrierStart[silenceFrom[t]];
                var beforeCarrier = TraceGap(s, bestGapSpeed[s]);
                return beforeCarrier with { Kind = beforeCarrier.Kind == GapKind.Leading ? GapKind.Leading : GapKind.Silence };
            }
            return (result.Item1, result.Item2, result.Item3, margin);
        }
    }

    /// <summary>長時間靜音後重新開始：通常維持原速，但也可能換人發報而改變速度。</summary>
    private static float ResumeCost(int before, int after) => before < 0 ? 3f : Math.Min(5f, Math.Abs(before - after) * 0.6f);

    private static float ShiftCost(int a, int b) => Math.Abs(a - b) * 1.2f;

    private static float Best(float[] scores, int row, int t, in Prior prior, float[] evidence)
    {
        int count = Math.Min(prior.Values.Length, t - prior.From + 1);
        return count <= 0 ? Unreachable : VectorMath.MaxOfSum(
            scores.AsSpan(row + prior.From, count), evidence.AsSpan(prior.From, count), prior.Values.AsSpan(0, count));
    }

    private static float Best(float[] scores, int row, int t, in Prior prior)
    {
        int count = Math.Min(prior.Values.Length, t - prior.From + 1);
        return count <= 0 ? Unreachable : VectorMath.MaxOfSum(scores.AsSpan(row + prior.From, count), prior.Values.AsSpan(0, count));
    }

    private static (float Score, int Length) BestIndex(float[] scores, int row, int t, in Prior prior, Func<int, float>? evidence)
    {
        float best = float.NegativeInfinity;
        int length = prior.From;
        for (int d = prior.From; d <= Math.Min(prior.To, t); d++)
        {
            float value = scores[row + d] + (evidence?.Invoke(d) ?? 0) + prior.Values[d - prior.From];
            if (value > best) (best, length) = (value, d);
        }
        return (best, length);
    }

    /// <summary>計算某區段「有音調」相對於「只有雜訊」的對數可能性比。</summary>
    private sealed class EvidenceTable(double[] sumRe, double[] sumIm, float[] assumed, int offset)
    {
        private const float FadedRatio = 0.36f;
        private const float FadedCost = 2.5f;
        private const float MinFaded = 0.6f;
        private const float TableStep = 0.05f;
        private static readonly float[] LogBesselTable = BuildTable();

        public float Of(int end, int duration, int minChunks)
        {
            // 長的點劃分段累加：段內同相相加以提高靈敏度，段間不要求相位一致以容許頻率誤差
            int chunks = Math.Max(minChunks, (duration + MaxCoherentTicks - 1) / MaxCoherentTicks);
            int start = end - duration;
            // 同時考慮「正常強度」與「剛好衰落變弱」兩種可能，取較合理者；
            // 訊號忽強忽弱時，強度估計值來不及跟上也不會漏掉點劃
            float normal = assumed[offset + start + duration / 2];
            float faded = Math.Max(MinFaded, normal * FadedRatio);
            float normalSum = -normal * normal * duration, fadedSum = -faded * faded * duration - FadedCost;
            int previous = start;
            for (int c = 1; c <= chunks; c++)
            {
                int next = c == chunks ? end : start + duration * c / chunks;
                double re = sumRe[next] - sumRe[previous], im = sumIm[next] - sumIm[previous];
                float x = 2 * MathF.Sqrt((float)(re * re + im * im));
                normalSum += LogBessel(normal * x);
                fadedSum += LogBessel(faded * x);
                previous = next;
            }
            return Math.Max(normalSum, fadedSum);
        }

        /// <summary>一次算出多種長度的值。長度越長，差一兩格的影響越小，因此間隔取樣以節省時間。</summary>
        public void Fill(float[] target, int end, int from, int to, int minChunks)
        {
            int d = from;
            while (d <= to)
            {
                int step = d < 40 ? 1 : d < 80 ? 2 : d < 160 ? 4 : 8;
                float value = Of(end, d, minChunks);
                for (int last = Math.Min(to, d + step - 1); d <= last; d++) target[d] = value;
            }
        }

        public double[] CarrierPrefix(int length, int window)
        {
            var prefix = new double[length + 1];
            for (int t = 1; t <= length; t++)
                prefix[t] = prefix[t - 1] + (t >= window ? Of(t, window, 1) / window : 0);
            return prefix;
        }

        /// <summary>ln I0(x)：相位未知的音調之標準檢測公式。</summary>
        private static float LogBessel(float x)
        {
            if (x >= 50) return x - 0.5f * MathF.Log(6.2831853f * x);
            float position = x / TableStep;
            int index = (int)position;
            float low = LogBesselTable[index];
            return low + (LogBesselTable[index + 1] - low) * (position - index);
        }

        private static float[] BuildTable()
        {
            var table = new float[(int)(50 / TableStep) + 2];
            for (int i = 0; i < table.Length; i++)
            {
                double x = i * TableStep, term = 1, sum = 1;
                for (int n = 1; n < 200 && term > sum * 1e-12; n++)
                {
                    term *= x * x / (4.0 * n * n);
                    sum += term;
                }
                table[i] = (float)Math.Log(sum);
            }
            return table;
        }
    }
}
