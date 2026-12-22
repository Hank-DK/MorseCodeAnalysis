using System.Runtime.InteropServices;
using MorseCodeAnalysis.Core;

namespace MorseCodeAnalysis.App;

/// <summary>
/// 圖形要顯示的資料。解碼執行緒寫入、畫面執行緒讀取，存取時都必須鎖定 <see cref="Sync"/>。
/// </summary>
internal sealed class TimelineData
{
    public Lock Sync { get; } = new();

    public List<float> Envelope { get; } = [];
    public List<float> Threshold { get; } = [];
    public List<bool> KeyDown { get; } = [];
    public int FirstPoint { get; private set; }

    public List<byte[]> Columns { get; } = [];
    public int FirstColumn { get; private set; }

    public List<DecodedCharacter> Characters { get; } = [];
    public IReadOnlyList<DecodedCharacter> Pending { get; private set; } = [];

    /// <summary>已收到的音訊總長度（秒）。</summary>
    public double Duration { get; private set; }

    /// <summary>目前保留的資料從第幾秒開始。</summary>
    public double Start => FirstPoint * SignalTrace.SecondsPerPoint;

    public void Update(MorseStreamDecoder decoder, DecodeUpdate update)
    {
        lock (Sync)
        {
            SignalTrace trace = decoder.Trace;
            // 只複製有變動的部分，長錄音才不會越來越慢
            int keep = Math.Clamp(trace.ChangedFrom - FirstPoint, 0, Envelope.Count);
            int source = FirstPoint + keep - trace.FirstPoint;
            if (source < 0)
            {
                // 解碼器已捨棄這段資料，全部重新複製
                (keep, source, FirstPoint) = (0, 0, trace.FirstPoint);
            }
            Replace(Envelope, trace.Envelope, keep, source);
            Replace(Threshold, trace.Threshold, keep, source);
            Replace(KeyDown, trace.KeyDown, keep, source);
            int excess = trace.FirstPoint - FirstPoint;
            if (excess > 0)
            {
                Envelope.RemoveRange(0, excess);
                Threshold.RemoveRange(0, excess);
                KeyDown.RemoveRange(0, excess);
                FirstPoint = trace.FirstPoint;
            }

            Spectrogram spectrogram = decoder.Spectrogram;
            for (int i = Math.Max(0, FirstColumn + Columns.Count - spectrogram.FirstColumn); i < spectrogram.Columns.Count; i++)
                Columns.Add(spectrogram.Columns[i]);
            int old = Math.Min(Columns.Count, spectrogram.FirstColumn - FirstColumn);
            if (old > 0) Columns.RemoveRange(0, old);
            FirstColumn = spectrogram.FirstColumn;

            Characters.AddRange(update.Committed);
            Pending = update.Pending;
            Duration = update.AnalyzedSeconds;
        }
    }

    private static void Replace<T>(List<T> target, IReadOnlyList<T> source, int keep, int from)
    {
        target.RemoveRange(keep, target.Count - keep);
        if (source is List<T> list) target.AddRange(CollectionsMarshal.AsSpan(list)[from..]);
        else for (int i = from; i < source.Count; i++) target.Add(source[i]);
    }
}
