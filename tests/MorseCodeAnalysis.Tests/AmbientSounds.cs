namespace MorseCodeAnalysis.Tests;

/// <summary>合成的環境聲音：都不含摩斯訊號，用來確認程式不會無中生有。</summary>
public static class AmbientSounds
{
    private const int Rate = 8000;

    /// <summary>類似說話：基頻起伏、含多個泛音，並以音節的節奏忽大忽小。</summary>
    public static float[] Speech(double seconds, int seed)
    {
        var random = new Random(seed);
        var audio = new float[(int)(seconds * Rate)];
        double phase = 0;
        for (int i = 0; i < audio.Length;)
        {
            int length = (int)(Rate * (0.08 + 0.22 * random.NextDouble())), pause = (int)(Rate * (random.NextDouble() < 0.2 ? 0.5 : 0.05) * random.NextDouble());
            double pitch = 100 + 110 * random.NextDouble(), slide = 0.8 + 0.4 * random.NextDouble(), formant1 = 300 + 500 * random.NextDouble(), formant2 = 900 + 1300 * random.NextDouble(), level = 0.05 + 0.1 * random.NextDouble();
            for (int k = 0; k < length && i < audio.Length; k++, i++)
            {
                double position = (double)k / length, f0 = pitch * (1 + (slide - 1) * position);
                phase += 2 * Math.PI * f0 / Rate;
                double value = 0;
                for (int h = 1; h * f0 < 3500; h++)
                {
                    double f = h * f0;
                    value += Math.Sin(h * phase) * (1 / (1 + Math.Pow((f - formant1) / 90, 2)) + 0.5 / (1 + Math.Pow((f - formant2) / 130, 2)) + 0.02);
                }
                audio[i] = (float)(level * value * Math.Sin(Math.PI * position));
            }
            i += pause;
        }
        AddWhite(audio, 0.002, random);
        return audio;
    }

    /// <summary>不規則的敲擊聲（鍵盤、碰撞），每次有不同的共振頻率。</summary>
    public static float[] Knocks(double seconds, int seed)
    {
        var random = new Random(seed);
        var audio = new float[(int)(seconds * Rate)];
        for (double t = 0.3; t < seconds; t += 0.08 + 0.9 * random.NextDouble() * random.NextDouble())
        {
            int start = (int)(t * Rate);
            double decay = 0.004 + 0.03 * random.NextDouble(), level = 0.05 + 0.2 * random.NextDouble();
            double[] modes = [200 + 500 * random.NextDouble(), 500 + 900 * random.NextDouble(), 1200 + 1500 * random.NextDouble()];
            for (int i = start; i < Math.Min(audio.Length, start + Rate / 5); i++)
            {
                double s = (double)(i - start) / Rate;
                audio[i] += (float)(level * Math.Exp(-s / decay) * (modes.Sum(m => Math.Sin(2 * Math.PI * m * s)) / 3 + 0.5 * Gaussian(random)));
            }
        }
        AddWhite(audio, 0.002, random);
        return audio;
    }

    /// <summary>低頻較強的背景雜訊，開頭有一小段完全無聲（麥克風剛啟動時的情況）。</summary>
    public static float[] Room(double seconds, int seed)
    {
        var random = new Random(seed);
        var audio = new float[(int)(seconds * Rate)];
        double low = 0;
        for (int i = (int)(0.3 * Rate); i < audio.Length; i++)
        {
            low = 0.95 * low + Gaussian(random);
            double wind = 1 + 0.5 * Math.Sin(2 * Math.PI * 0.4 * i / Rate);
            audio[i] = (float)(0.003 * low * wind + 0.002 * Gaussian(random) + 0.004 * Math.Sin(2 * Math.PI * 120 * i / Rate));
        }
        return audio;
    }

    private static void AddWhite(float[] audio, double sigma, Random random)
    {
        for (int i = 0; i < audio.Length; i++) audio[i] += (float)(sigma * Gaussian(random));
    }

    private static double Gaussian(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}
