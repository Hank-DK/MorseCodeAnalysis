namespace MorseCodeAnalysis.Core.Dsp;

/// <summary>
/// 解碼核心共用的時間刻度。所有音源先轉成 8 kHz，再以 4 ms 為一格（tick）處理；
/// 60 WPM 的點長約 20 ms，等於 5 格，仍足以分辨點與劃。
/// </summary>
internal static class SignalGrid
{
    public const int SampleRate = 8000;
    public const int TickSamples = 32;
    public const int TicksPerSecond = SampleRate / TickSamples;

    /// <summary>標準速度定義：PARIS 為 50 個點長，因此點長（秒）= 1.2 / WPM。</summary>
    public static double DotTicks(double wpm) => 1.2 / wpm * TicksPerSecond;

    public static double Wpm(double dotTicks) => 1.2 * TicksPerSecond / dotTicks;
}
