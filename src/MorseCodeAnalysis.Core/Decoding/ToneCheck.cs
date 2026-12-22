using MorseCodeAnalysis.Core.Dsp;

namespace MorseCodeAnalysis.Core.Decoding;

/// <summary>
/// 檢查一組點劃是否真的像發報，而不是說話、敲擊、關門等環境聲音。依據有二：
/// 一、環境聲音同時含有許多頻率，判定為點劃的時刻其他頻率也會跟著變大聲；
/// 二、環境聲音的長短不規則、音高會滑動，發報的點劃則長度一致、頻率固定。
/// </summary>
internal sealed class ToneCheck
{
    private static readonly float[] Offsets = [-650, -500, -350, -200, 200, 350, 500, 650];
    private const double RelatedRatio = 0.15; // 該頻率的音量增加超過摩斯音的 15%，視為同時出現
    private const int BroadbandCount = 3;     // 別台訊號最多影響一兩個頻率，達到 3 個才算寬頻聲音

    // 長度誤差＋頻率不穩定度的上限。實測合成訊號：發報（含 -8 dB 雜訊、手打誤差、爆音）最高約 0.35，
    // 說話與敲擊聲的中位數約 0.9
    private const double NewSignalLimit = 0.5;
    private const double ShortSignalLimit = 0.25; // 只有幾個點劃時容易碰巧符合，標準要更嚴
    private const double ContinuingLimit = 0.75;  // 已在發報中時放寬，訊號短暫衰落才不會整段消失
    private const int ShortSignalMarks = 5;

    private readonly Baseband _signal;
    private readonly float[] _center;
    private readonly float[][] _others;
    private readonly double _centerQuiet;
    private readonly double[] _othersQuiet;

    public ToneCheck(ReadOnlySpan<float> audio, WindowResult result)
    {
        float[] frequency = result.Frequency;
        List<KeyMark> marks = result.Marks;
        _signal = result.Signal;
        _center = SideBand.Power(audio, frequency, 0);
        double typical = WindowDecoder.Median(frequency.Select(f => (double)f));
        var others = new List<float[]>();
        foreach (float offset in Offsets)
            if (typical + offset is > 150 and < 3500) others.Add(SideBand.Power(audio, frequency, offset));
        _others = [.. others];

        var quiet = new bool[_center.Length];
        Array.Fill(quiet, true);
        foreach (KeyMark m in marks)
            for (int t = Math.Max(0, m.Start - 4); t < Math.Min(quiet.Length, m.End + 4); t++) quiet[t] = false;
        _centerQuiet = QuietLevel(_center, quiet);
        _othersQuiet = [.. _others.Select(o => QuietLevel(o, quiet))];
    }

    /// <param name="continuing">是否緊接在已確認的發報之後。</param>
    /// <param name="tolerance">寬鬆程度，1 為標準，越大越容易通過。</param>
    public bool LooksLikeKeying(IReadOnlyCollection<KeyMark> marks, bool continuing, double tolerance)
    {
        double limit = continuing ? ContinuingLimit : marks.Count < ShortSignalMarks ? ShortSignalLimit : NewSignalLimit;
        return Irregularity(marks) <= limit * tolerance && IsPureTone(marks);
    }

    /// <summary>點劃長度與標準比例的誤差，加上頻率不穩定的程度；越小越像發報。</summary>
    private double Irregularity(IReadOnlyCollection<KeyMark> marks)
    {
        double re = 0, im = 0, energy = 0, timing = 0;
        foreach (KeyMark m in marks)
        {
            double deviation = Math.Log((m.End - m.Start) / (m.DotTicks * (m.IsDash ? 3 : 1)));
            timing += deviation * deviation;

            // 頻率固定時，相隔固定時間的相位差也固定，相加後不會互相抵消
            int lag = m.DotTicks > 9 ? 5 : 3;
            for (int a = Math.Max(0, m.Start + 1), b = a + lag; b < Math.Min(_signal.Length, m.End - 1); a++, b++)
            {
                re += _signal.Re[a] * _signal.Re[b] + _signal.Im[a] * _signal.Im[b];
                im += _signal.Re[a] * _signal.Im[b] - _signal.Im[a] * _signal.Re[b];
                energy += (_signal.Re[a] * _signal.Re[a] + _signal.Im[a] * _signal.Im[a] + _signal.Re[b] * _signal.Re[b] + _signal.Im[b] * _signal.Im[b]) / 2;
            }
        }
        double steadiness = energy > 0 ? Math.Sqrt(re * re + im * im) / energy : 1;
        return Math.Sqrt(timing / marks.Count) + 1 - steadiness;
    }

    private bool IsPureTone(IReadOnlyCollection<KeyMark> marks)
    {
        double center = Increase(_center, _centerQuiet, marks);
        if (center <= 0) return false;
        int related = 0;
        for (int i = 0; i < _others.Length; i++)
            if (Increase(_others[i], _othersQuiet[i], marks) > RelatedRatio * center) related++;
        return related < BroadbandCount;
    }

    /// <summary>點劃期間比平時多出的音量。</summary>
    private static double Increase(float[] power, double quiet, IReadOnlyCollection<KeyMark> marks)
    {
        double sum = 0;
        foreach (KeyMark m in marks)
            for (int t = Math.Max(0, m.Start); t < Math.Min(power.Length, m.End); t++) sum += power[t] - quiet;
        return sum;
    }

    /// <summary>無聲時的背景音量。用中位數推算，才不會被強訊號邊緣的餘波拉高。</summary>
    private static double QuietLevel(float[] values, bool[] quiet)
    {
        const double medianOfNoise = 0.693; // 純雜訊的功率呈指數分布，中位數是平均值的 0.693 倍
        float[] sample = [.. values.Where((_, t) => quiet[t])];
        if (sample.Length == 0) return 0;
        Array.Sort(sample);
        return sample[sample.Length / 2] / medianOfNoise;
    }
}
