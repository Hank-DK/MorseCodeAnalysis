namespace MorseCodeAnalysis.Core;

/// <summary>解碼設定。數值為 null 代表由程式自動偵測。</summary>
public sealed record DecoderSettings
{
    /// <summary>手動指定的音調頻率（Hz）。</summary>
    public double? FixedFrequency { get; init; }

    /// <summary>手動指定的發報速度（WPM），解碼時仍容許前後約 15% 的誤差。</summary>
    public double? FixedWpm { get; init; }

    /// <summary>
    /// 靈敏度，-3 到 3，0 為標準。調高時較不會漏掉微弱、零星或不規則的發報，
    /// 但環境聲音也較容易被當成訊號；只影響「是否採用」，不影響已採用字元的判讀。
    /// </summary>
    public int Sensitivity { get; init; }

    /// <summary>自動找音調時的搜尋範圍（Hz）。</summary>
    public double MinFrequency { get; init; } = 250;
    public double MaxFrequency { get; init; } = 1500;

    /// <summary>自動判斷速度的範圍（WPM）。</summary>
    public double MinWpm { get; init; } = 5;
    public double MaxWpm { get; init; } = 60;
}
