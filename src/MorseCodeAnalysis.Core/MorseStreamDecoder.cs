using System.Runtime.InteropServices;
using System.Text;
using MorseCodeAnalysis.Core.Decoding;
using MorseCodeAnalysis.Core.Dsp;

namespace MorseCodeAnalysis.Core;

/// <summary>
/// 摩斯解碼器。陸續送入音訊並呼叫 <see cref="Process"/>，即可取得文字。
/// 錄音檔與麥克風使用同一個類別，差別只在每次送入多少音訊，以及保留多少時間才確定結果。
/// </summary>
/// <remarks>非執行緒安全，同一時間只能由一個執行緒使用。</remarks>
public sealed class MorseStreamDecoder
{
    private const int ContextTicks = 6 * SignalGrid.TicksPerSecond;     // 保留已解碼的 6 秒，供估計雜訊與強度
    private const int MaxWindowTicks = 60 * SignalGrid.TicksPerSecond;  // 未確定的部分最長 60 秒，避免越算越慢

    private const float MaxSample = 1000;
    private const float UncertainMargin = 2.5f;    // 最佳與次佳解讀的差距低於此值，就標示為可能有誤

    private readonly StreamingResampler _resampler;
    private WindowDecoder _window;
    private double _tolerance;
    private readonly double _holdSeconds;
    private readonly int? _traceLimit;

    private readonly List<float> _audio = [];   // 8 kHz，開頭對應 _audioStart
    private int _audioStart;                    // _audio 第一格的絕對位置（tick）
    private int _boundary;                      // 此位置之前的結果已確定（tick）
    private bool _finished;

    private readonly List<KeyMark> _recentMarks = [];
    private readonly Queue<double> _recentGaps = new();
    private double? _dotTicks;
    private double? _frequency;
    private int? _lastCharacterEnd;

    /// <param name="inputSampleRate">輸入音訊的取樣率。</param>
    /// <param name="settings">解碼設定。</param>
    /// <param name="holdSeconds">
    /// 字元結束後至少再等多久才確定。即時模式建議 2.5 秒；檔案不必即時顯示，等久一點較準確。
    /// </param>
    /// <param name="traceSeconds">音量曲線與頻譜圖最多保留多久；null 代表全部保留。</param>
    public MorseStreamDecoder(int inputSampleRate, DecoderSettings? settings = null, double holdSeconds = 2.5, double? traceSeconds = null)
    {
        _resampler = new StreamingResampler(inputSampleRate, SignalGrid.SampleRate);
        settings ??= new DecoderSettings();
        _window = new WindowDecoder(settings);
        _tolerance = Tolerance(settings);
        _holdSeconds = holdSeconds;
        _traceLimit = traceSeconds is double s ? (int)(s * SignalGrid.TicksPerSecond) : null;
        Spectrogram = new Spectrogram(traceSeconds);
    }

    /// <summary>變更設定，從尚未確定的部分開始生效。</summary>
    public void ChangeSettings(DecoderSettings settings)
    {
        _window = new WindowDecoder(settings);
        _tolerance = Tolerance(settings);
        // 改為手動指定時，不再受先前自動判斷的結果影響
        if (settings.FixedFrequency is not null) _frequency = null;
        if (settings.FixedWpm is not null) _dotTicks = null;
    }

    /// <summary>音量曲線；只能在 <see cref="Process"/> 執行完後、下次執行前讀取。</summary>
    public SignalTrace Trace { get; } = new();

    /// <summary>頻譜圖；讀取時機與 <see cref="Trace"/> 相同。</summary>
    public Spectrogram Spectrogram { get; }

    /// <summary>靈敏度每調整 3 級，採用標準放寬或收緊一倍。</summary>
    private static double Tolerance(DecoderSettings settings) => Math.Pow(2, settings.Sensitivity / 3.0);

    /// <summary>送入單聲道音訊，振幅範圍約為 -1 到 1。</summary>
    public void AddSamples(ReadOnlySpan<float> samples)
    {
        ObjectDisposedException.ThrowIf(_finished, this);
        if (samples.ContainsAnyExceptInRange(-MaxSample, MaxSample))
        {
            // 損壞的檔案或驅動程式可能送出無效數值；一個 NaN 就會讓後續所有運算失效，因此先換成 0
            float[] cleaned = samples.ToArray();
            for (int i = 0; i < cleaned.Length; i++)
                if (!float.IsFinite(cleaned[i]) || Math.Abs(cleaned[i]) > MaxSample) cleaned[i] = 0;
            samples = cleaned;
        }
        _resampler.Process(samples, _audio);
    }

    /// <summary>分析目前收到的音訊。</summary>
    /// <param name="finish">音訊已全部送完，把剩餘內容全部確定。</param>
    public DecodeUpdate Process(bool finish = false)
    {
        if (finish && !_finished)
        {
            _resampler.Flush(_audio);
            _finished = true;
        }

        Spectrogram.Append(CollectionsMarshal.AsSpan(_audio), (long)_audioStart * SignalGrid.TickSamples);

        int ticks = _audio.Count / SignalGrid.TickSamples;
        int endTick = _audioStart + ticks;
        if (ticks < SignalGrid.TicksPerSecond / 2 && !finish || ticks < 2)
            return new DecodeUpdate([], [], _frequency ?? 0, null, null, endTick / (double)SignalGrid.TicksPerSecond);

        float[] audio = CollectionsMarshal.AsSpan(_audio)[..(ticks * SignalGrid.TickSamples)].ToArray();
        int offset = _boundary - _audioStart;
        List<KeyMark> known = [.. _recentMarks.Select(m => Shift(m, -_audioStart))];
        WindowResult result = _window.Decode(audio, offset, known, _frequency, _dotTicks);
        List<Letter> letters = RemoveIsolatedNoise(GroupLetters(result.Marks), audio, result, out int doubtful);

        UpdateTrace(result, offset);

        double threshold = SpacingModel.WordThreshold([.. _recentGaps, .. GapRatios(letters)]);
        var decoded = new List<DecodedCharacter>(letters.Count);
        int? previousEnd = _lastCharacterEnd;
        for (int i = 0; i < letters.Count; i++)
        {
            // 與下一個字元之間的間隔若模稜兩可，兩個字元都可能切錯
            float nextGap = i + 1 < letters.Count ? letters[i + 1].Marks[0].GapMargin : float.PositiveInfinity;
            decoded.Add(ToCharacter(letters[i], previousEnd, nextGap, threshold, result));
            previousEnd = letters[i].End + _audioStart;
        }

        int committed = Commit(letters, endTick, finish);
        if (committed > 0) _frequency = decoded[committed - 1].Frequency;

        int visible = Math.Max(committed, letters.Count - doubtful);
        Letter? latest = visible > 0 ? letters[visible - 1] : null;
        var update = new DecodeUpdate(
            decoded[..committed], decoded[committed..visible],
            latest is null ? result.Frequency[^1] : decoded[visible - 1].Frequency,
            latest?.Wpm,
            latest is null ? null : SignalToNoise(result, latest),
            endTick / (double)SignalGrid.TicksPerSecond);
        DropOldAudio();
        return update;
    }

    /// <summary>把字元清單組成文字。</summary>
    public static string ToText(IEnumerable<DecodedCharacter> characters)
    {
        var sb = new StringBuilder();
        foreach (DecodedCharacter c in characters)
        {
            if (c.StartsWord && sb.Length > 0) sb.Append(' ');
            sb.Append(c.Text);
        }
        return sb.ToString();
    }

    /// <summary>把字元清單組成點劃，字元間以空白、單字間以 " / " 分隔。</summary>
    public static string ToCode(IEnumerable<DecodedCharacter> characters)
    {
        var sb = new StringBuilder();
        foreach (DecodedCharacter c in characters)
        {
            if (sb.Length > 0) sb.Append(c.StartsWord ? " / " : " ");
            sb.Append(c.Code);
        }
        return sb.ToString();
    }

    /// <summary>決定哪些字元已可確定，並移動分析起點。回傳確定的字元數。</summary>
    private int Commit(List<Letter> letters, int endTick, bool finish)
    {
        int limit = endTick - _audioStart - (int)(_holdSeconds * SignalGrid.TicksPerSecond);
        bool overflow = endTick - _boundary > MaxWindowTicks;
        int count = 0;
        while (count < letters.Count)
        {
            Letter letter = letters[count];
            // 慢速時一個字元較長，等待時間也要跟著拉長
            int hold = (int)(letter.DotTicks * 8);
            if (!finish && letter.End + hold > limit) break;
            if (_lastCharacterEnd is int previous)
            {
                double ratio = (letter.Start + _audioStart - previous) / letter.DotTicks;
                if (ratio < 40) _recentGaps.Enqueue(ratio);
                while (_recentGaps.Count > 40) _recentGaps.Dequeue();
            }
            _recentMarks.AddRange(letter.Marks.Select(m => Shift(m, _audioStart)));
            _lastCharacterEnd = letter.End + _audioStart;
            _dotTicks = letter.DotTicks;
            // 起點移到字元結束後一個點長，剩下的間隔屬於下一次分析的開頭
            _boundary = _lastCharacterEnd.Value + (int)Math.Ceiling(letter.DotTicks);
            count++;
        }

        if (finish) _boundary = endTick;
        else if (count == letters.Count || overflow)
        {
            // 後面沒有任何點劃，靜音部分不必重複分析
            int quietUntil = _audioStart + limit;
            // 超過上限仍無法確定，代表不是正常發報（例如連續不斷的機器聲），直接略過；
            // 否則待分析的範圍會無限變長，越算越慢
            if (count < letters.Count && !overflow) quietUntil = Math.Min(quietUntil, _audioStart + letters[count].Start - 2);
            _boundary = Math.Max(_boundary, quietUntil);
        }
        return count;
    }

    private void DropOldAudio()
    {
        int keepFrom = Math.Max(_audioStart, _boundary - ContextTicks);
        int drop = keepFrom - _audioStart;
        if (drop > 0)
        {
            _audio.RemoveRange(0, Math.Min(_audio.Count, drop * SignalGrid.TickSamples));
            _audioStart = keepFrom;
        }
        _recentMarks.RemoveAll(m => m.End < _audioStart);
    }

    private DecodedCharacter ToCharacter(Letter letter, int? previousEnd, float nextGapMargin, double threshold, WindowResult result)
    {
        string code = string.Concat(letter.Marks.Select(m => m.IsDash ? '-' : '.'));
        double gap = previousEnd is int end ? (letter.Start + _audioStart - end) / letter.DotTicks : double.PositiveInfinity;
        float margin = Math.Min(nextGapMargin, letter.Marks.Min(m => Math.Min(m.Evidence, Math.Min(m.TypeMargin, m.GapMargin))));
        return new DecodedCharacter(
            MorseCodeTable.Decode(code), code,
            (letter.Start + _audioStart) / (double)SignalGrid.TicksPerSecond,
            (letter.End + _audioStart) / (double)SignalGrid.TicksPerSecond,
            letter.Wpm,
            result.Frequency[Math.Clamp((letter.Start + letter.End) / 2, 0, result.Frequency.Length - 1)],
            gap > threshold,
            margin < UncertainMargin || !MorseCodeTable.IsKnown(code));
    }

    private IEnumerable<double> GapRatios(List<Letter> letters)
    {
        int? previous = _lastCharacterEnd - _audioStart;
        foreach (Letter letter in letters)
        {
            if (previous is int end && (letter.Start - end) / letter.DotTicks is var ratio && ratio < 40) yield return ratio;
            previous = letter.End;
        }
    }

    private static List<Letter> GroupLetters(List<KeyMark> marks)
    {
        var letters = new List<Letter>();
        var current = new List<KeyMark>();
        foreach (KeyMark mark in marks)
        {
            if (mark.GapBefore != GapKind.Element && current.Count > 0)
            {
                letters.Add(new Letter(current));
                current = [];
            }
            current.Add(mark);
        }
        if (current.Count > 0) letters.Add(new Letter(current));
        return letters;
    }

    /// <summary>
    /// 移除不像發報的零星聲音。前後都是長時間靜音的一小組點劃，必須證據充足、
    /// 且速度合理才保留；緊接在已確定文字之後的視為同一段發報，只需聽起來像發報。
    /// </summary>
    /// <param name="doubtful">結尾有幾個字元仍在接收中且證據不足，暫時不顯示。</param>
    private List<Letter> RemoveIsolatedNoise(List<Letter> letters, float[] audio, WindowResult result, out int doubtful)
    {
        const double isolatedDots = 12;
        doubtful = 0;
        int windowEnd = result.Envelope.Length;
        ToneCheck? tone = null;
        var kept = new List<Letter>(letters.Count);
        int from = 0;
        while (from < letters.Count)
        {
            int to = from + 1;
            while (to < letters.Count && letters[to].Start - letters[to - 1].End < isolatedDots * letters[to].DotTicks) to++;
            // 太長的一段分批檢查，發報中途混入的說話聲才能單獨剔除
            for (int i = from, marks = 0; i < to; i++)
            {
                marks += letters[i].Marks.Count;
                if (marks >= 8 && letters.Skip(i + 1).Take(to - i - 1).Sum(l => l.Marks.Count) >= 5) to = i + 1;
            }
            List<Letter> run = letters.GetRange(from, to - from);
            // 緊接在前一組已保留的字元之後，視為同一段發報
            int? previousEnd = kept.Count > 0 ? kept[^1].End : _lastCharacterEnd - _audioStart;
            bool continues = previousEnd is int end && run[0].Start - end < isolatedDots * run[0].DotTicks;
            tone ??= new ToneCheck(audio, result);
            bool convincing = tone.LooksLikeKeying([.. run.SelectMany(l => l.Marks)], continues, _tolerance) && (continues || IsConvincing(run, result));
            // 仍在接收中的最後一組可能還沒收完，先保留但不顯示
            bool ongoing = to == letters.Count && windowEnd - run[^1].End < isolatedDots * run[^1].DotTicks && !_finished;
            if (convincing || ongoing) kept.AddRange(run);
            if (!convincing && ongoing) doubtful = run.Count;
            from = to;
        }
        return kept;
    }

    private bool IsConvincing(List<Letter> run, WindowResult result)
    {
        const double minimumEvidence = 30, shortRunMaximumWpm = 45;
        const int shortRunMarks = 5;
        if (run.Sum(l => l.Marks.Sum(m => (double)m.Evidence)) < minimumEvidence / _tolerance) return false;

        // 只有幾個極短的點劃時，更可能是雜音；除非與先前的發報頻率、速度都一致
        bool sameStation = _frequency is double f && _dotTicks is double dot
            && Math.Abs(result.Frequency[Math.Clamp(run[0].Start, 0, result.Frequency.Length - 1)] - f) < 30
            && Math.Abs(Math.Log(run[0].DotTicks / dot)) < 0.25;
        return sameStation || run.Sum(l => l.Marks.Count) >= shortRunMarks || run.All(l => l.Wpm <= shortRunMaximumWpm);
    }

    private void UpdateTrace(WindowResult result, int offset)
    {
        // 起點之後的部分每次重新計算，因此先移除舊的再補上
        int keep = Math.Clamp(_boundary - Trace.FirstPoint, 0, Trace.EnvelopeList.Count);
        int remove = Trace.EnvelopeList.Count - keep;
        Trace.ChangedFrom = Trace.FirstPoint + keep;
        Trace.EnvelopeList.RemoveRange(keep, remove);
        Trace.ThresholdList.RemoveRange(keep, remove);
        Trace.KeyDownList.RemoveRange(keep, remove);
        Trace.EnvelopeList.AddRange(result.Envelope.AsSpan(offset));
        Trace.ThresholdList.AddRange(result.Threshold.AsSpan(offset));
        var down = new bool[result.Envelope.Length];
        foreach (KeyMark m in result.Marks) Array.Fill(down, true, m.Start, m.End - m.Start);
        Trace.KeyDownList.AddRange(down.AsSpan(offset));

        if (_traceLimit is int limit && Trace.EnvelopeList.Count > limit * 5 / 4)
        {
            int excess = Trace.EnvelopeList.Count - limit;
            Trace.EnvelopeList.RemoveRange(0, excess);
            Trace.ThresholdList.RemoveRange(0, excess);
            Trace.KeyDownList.RemoveRange(0, excess);
            Trace.FirstPoint += excess;
        }
    }

    private static double? SignalToNoise(WindowResult result, Letter letter)
    {
        int t = Math.Clamp((letter.Start + letter.End) / 2, 0, result.Envelope.Length - 1);
        double noise = Math.Max(result.Levels.Noise[t], 1e-12);
        double perTick = result.Levels.Amplitude[t] * (double)result.Levels.Amplitude[t] / noise;
        // 每格 4 ms，2500 Hz 頻寬在一格內相當於 10 個獨立雜訊樣本
        return perTick <= 0 ? null : 10 * Math.Log10(perTick / 10);
    }

    private static KeyMark Shift(KeyMark m, int ticks) => m with { Start = m.Start + ticks, End = m.End + ticks };

    private sealed class Letter(List<KeyMark> marks)
    {
        public List<KeyMark> Marks { get; } = marks;
        public int Start => Marks[0].Start;
        public int End => Marks[^1].End;
        public double DotTicks { get; } = WindowDecoder.Median(marks.Select(m => m.DotTicks));
        public double Wpm => SignalGrid.Wpm(DotTicks);
    }
}
