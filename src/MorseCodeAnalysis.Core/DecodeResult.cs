namespace MorseCodeAnalysis.Core;

/// <summary>解出的一個字元。</summary>
/// <param name="Text">字元；無法辨識時為 <see cref="MorseCodeTable.Unknown"/>。</param>
/// <param name="Code">點劃，例如 ".-"。</param>
/// <param name="StartsWord">此字元之前是否應有空白（新單字的開頭）。</param>
/// <param name="IsUncertain">訊號太弱或間隔模稜兩可，結果可能有誤。</param>
public sealed record DecodedCharacter(
    string Text, string Code, double StartSeconds, double EndSeconds,
    double Wpm, double Frequency, bool StartsWord, bool IsUncertain);

/// <summary>一次分析後的狀態。</summary>
/// <param name="Committed">這次新確定的字元，之後不會再更改。</param>
/// <param name="Pending">最近幾秒的暫定結果，收到更多聲音後可能修正。</param>
/// <param name="SignalToNoiseDb">訊雜比（dB），以無線電慣用的 2500 Hz 頻寬為基準；沒有訊號時為 null。</param>
public sealed record DecodeUpdate(
    IReadOnlyList<DecodedCharacter> Committed, IReadOnlyList<DecodedCharacter> Pending,
    double Frequency, double? Wpm, double? SignalToNoiseDb, double AnalyzedSeconds);

/// <summary>供畫面繪製的音量曲線，每 4 ms 一點。</summary>
public sealed class SignalTrace
{
    public const double SecondsPerPoint = 0.004;

    internal readonly List<float> EnvelopeList = [];
    internal readonly List<float> ThresholdList = [];
    internal readonly List<bool> KeyDownList = [];

    /// <summary>第一點對應的時間位置（以點為單位）；即時模式會捨棄太舊的資料。</summary>
    public int FirstPoint { get; internal set; }

    /// <summary>最近一次分析從哪一點開始有變動；之前的資料與上次相同。</summary>
    public int ChangedFrom { get; internal set; }

    /// <summary>摩斯音的音量。</summary>
    public IReadOnlyList<float> Envelope => EnvelopeList;

    /// <summary>等效的判斷門檻：音量持續高於此值時，會被視為有訊號。</summary>
    public IReadOnlyList<float> Threshold => ThresholdList;

    /// <summary>最後判定為「有訊號」（點或劃）的位置。</summary>
    public IReadOnlyList<bool> KeyDown => KeyDownList;
}
