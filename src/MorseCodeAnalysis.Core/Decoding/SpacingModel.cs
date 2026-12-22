namespace MorseCodeAnalysis.Core.Decoding;

/// <summary>
/// 區分字元間隔與單字間隔。標準是 3 與 7 個點長，但手打或刻意拉長間隔時會整體變長，
/// 因此依實際量到的間隔推算整體拉長的倍率，再決定分界。
/// </summary>
internal static class SpacingModel
{
    /// <param name="gapRatios">各個長間隔，以點長為單位。</param>
    /// <returns>超過幾個點長就視為單字間隔。</returns>
    public static double WordThreshold(IReadOnlyCollection<double> gapRatios)
    {
        double bestScore = double.NegativeInfinity, bestStretch = 1;
        for (double stretch = 0.8; stretch <= 9; stretch *= 1.05)
        {
            // 沒有足夠證據時傾向標準間隔
            double x = Math.Log(stretch) / 0.35, score = -0.5 * Math.Min(x * x, 12);
            foreach (double ratio in gapRatios)
                score += Math.Log(0.70 * Density(ratio, 3 * stretch, 0.20) + 0.25 * Density(ratio, 7 * stretch, 0.25) + 0.05 * 0.3 / ratio);
            if (score > bestScore) (bestScore, bestStretch) = (score, stretch);
        }
        return bestStretch * Math.Sqrt(21);
    }

    private static double Density(double value, double nominal, double sigma)
    {
        double x = Math.Log(value / nominal) / sigma;
        return Math.Exp(-0.5 * x * x) / (value * sigma * 2.5066);
    }
}
