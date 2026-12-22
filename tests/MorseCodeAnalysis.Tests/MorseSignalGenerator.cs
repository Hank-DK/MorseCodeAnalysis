using MorseCodeAnalysis.Core;

namespace MorseCodeAnalysis.Tests;

/// <summary>測試訊號的條件。預設為乾淨、節奏標準的 20 WPM。</summary>
public sealed record SignalOptions
{
    public int SampleRate { get; init; } = 8000;
    public double Wpm { get; init; } = 20;
    public double Frequency { get; init; } = 700;
    public double Amplitude { get; init; } = 0.3;

    /// <summary>訊雜比（dB），以 2500 Hz 頻寬為基準；null 代表不加雜訊。</summary>
    public double? SnrDb { get; init; }

    /// <summary>每個點劃與間隔的長度隨機誤差（0.15 = 約 15%），模擬手打。</summary>
    public double Jitter { get; init; }

    /// <summary>劃與點的長度比，標準為 3。</summary>
    public double DashRatio { get; init; } = 3;

    /// <summary>字元與單字間隔的拉長倍率（Farnsworth）。</summary>
    public double SpacingStretch { get; init; } = 1;

    /// <summary>訊號衰落深度（dB）與週期（秒）。</summary>
    public double FadeDb { get; init; }
    public double FadePeriod { get; init; } = 6;

    /// <summary>整段音訊期間的頻率飄移（Hz）。</summary>
    public double DriftHz { get; init; }

    /// <summary>整段音訊期間速度逐漸變化的比例（1.3 = 結尾時快 30%）。</summary>
    public double SpeedChange { get; init; } = 1;

    /// <summary>每秒平均出現幾次爆音（雷電雜音），強度為訊號的 6 倍。</summary>
    public double CrashesPerSecond { get; init; }

    /// <summary>接收機濾波頻寬（Hz），以音調為中心；null 代表不限制。</summary>
    public double? ReceiverBandwidth { get; init; }

    /// <summary>另一台同時發報的干擾：頻率差（Hz）與相對強度（dB）。</summary>
    public double? InterferenceOffsetHz { get; init; }
    public double InterferenceDb { get; init; }

    /// <summary>持續不斷的單音干擾（Hz）與相對強度（dB）。</summary>
    public double? CarrierHz { get; init; }
    public double CarrierDb { get; init; }

    /// <summary>模擬靜噪功能：發報前後超過 0.3 秒的部分完全無聲。</summary>
    public bool Squelch { get; init; }

    public double LeadSeconds { get; init; } = 0.8;
    public double TailSeconds { get; init; } = 0.8;
    public int Seed { get; init; } = 1;
}

/// <summary>由已知文字產生摩斯音訊，用來客觀評量解碼正確率。</summary>
public static class MorseSignalGenerator
{
    public static float[] Generate(string text, SignalOptions o)
    {
        var random = new Random(o.Seed);
        double[] signal = Keyed(text, o, o.Wpm, o.Frequency, o.Amplitude, random, null);

        if (o.InterferenceOffsetHz is double offset)
        {
            double[] other = Keyed("CQ TEST DE JA1ZZZ JA1ZZZ K QRL? 5NN 73 ", o, o.Wpm * 1.17, o.Frequency + offset,
                o.Amplitude * Math.Pow(10, o.InterferenceDb / 20), random, signal.Length);
            for (int i = 0; i < signal.Length; i++) signal[i] += other[i];
        }
        if (o.CarrierHz is double carrier)
        {
            double a = o.Amplitude * Math.Pow(10, o.CarrierDb / 20);
            for (int i = 0; i < signal.Length; i++) signal[i] += a * Math.Sin(2 * Math.PI * carrier * i / o.SampleRate + 1);
        }
        if (o.SnrDb is double snr)
        {
            double noisePower = o.Amplitude * o.Amplitude / 2 / Math.Pow(10, snr / 10);
            double sigma = Math.Sqrt(noisePower * (o.SampleRate / 2.0) / 2500);
            for (int i = 0; i < signal.Length; i++) signal[i] += sigma * Gaussian(random);
        }
        for (int c = 0; c < o.CrashesPerSecond * signal.Length / o.SampleRate; c++)
        {
            int start = random.Next(signal.Length), length = (int)(o.SampleRate * (0.002 + 0.02 * random.NextDouble()));
            for (int i = start; i < Math.Min(signal.Length, start + length); i++)
                signal[i] += o.Amplitude * 6 * Gaussian(random) * Math.Exp(-3.0 * (i - start) / length);
        }
        if (o.ReceiverBandwidth is double bandwidth)
        {
            double low = Math.Max(50, o.Frequency - bandwidth / 2), high = o.Frequency + bandwidth / 2;
            signal = BandPass(signal, low / o.SampleRate, high / o.SampleRate, o.SampleRate / 50);
        }
        if (o.Squelch)
        {
            int lead = (int)((o.LeadSeconds - 0.3) * o.SampleRate), tail = (int)((o.TailSeconds - 0.3) * o.SampleRate);
            Array.Clear(signal, 0, Math.Max(0, lead));
            if (tail > 0) Array.Clear(signal, signal.Length - tail, tail);
        }
        return Array.ConvertAll(signal, v => (float)Math.Clamp(v, -8, 8));
    }

    private static double[] Keyed(string text, SignalOptions o, double wpm, double frequency, double amplitude, Random random, int? totalSamples)
    {
        double dot = 1.2 / wpm;
        var marks = new List<(double Start, double End)>();
        double time = o.LeadSeconds;
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int symbols = words.Sum(w => w.Length), sent = 0;
        double Unit() => dot / Math.Pow(o.SpeedChange, symbols > 1 ? (double)sent / (symbols - 1) : 0);
        double Vary(double seconds) => o.Jitter == 0 ? seconds : seconds * Math.Exp(o.Jitter * Math.Clamp(Gaussian(random), -2.2, 2.2));

        do
        {
            foreach (string word in words)
            {
                foreach (string symbol in Symbols(word))
                {
                    foreach (char element in symbol)
                    {
                        double length = Vary(Unit() * (element == '-' ? o.DashRatio : 1));
                        marks.Add((time, time + length));
                        time += length + Vary(Unit());
                    }
                    time += Vary(Unit() * (3 * o.SpacingStretch - 1));
                    sent++;
                }
                time += Vary(Unit() * 4 * o.SpacingStretch);
            }
        } while (totalSamples is int total && time * o.SampleRate < total);

        int samples = totalSamples ?? (int)((marks[^1].End + o.TailSeconds) * o.SampleRate);
        var signal = new double[samples];
        const double rise = 0.005; // 一般發報機的上升時間，避免喀嗒聲
        double fadePhase = random.NextDouble() * 2 * Math.PI, phase = 0;
        int index = 0;
        for (int i = 0; i < samples; i++)
        {
            double t = (double)i / o.SampleRate;
            phase += 2 * Math.PI * (frequency + o.DriftHz * i / samples) / o.SampleRate;
            while (index < marks.Count && marks[index].End + rise < t) index++;
            if (index >= marks.Count) break;
            (double start, double end) = marks[index];
            double edge = Math.Min(t - start, end - t) / rise + 0.5;
            if (edge <= 0) continue;
            double envelope = edge >= 1 ? 1 : 0.5 - 0.5 * Math.Cos(Math.PI * edge);
            double fade = o.FadeDb == 0 ? 1 : Math.Pow(10, -o.FadeDb / 20 * (0.5 - 0.5 * Math.Cos(2 * Math.PI * t / o.FadePeriod + fadePhase)));
            signal[i] = amplitude * envelope * fade * Math.Sin(phase);
        }
        return signal;
    }

    /// <summary>拆出每個符號的點劃；&lt;SK&gt; 之類的通訊符號視為一個符號。</summary>
    private static IEnumerable<string> Symbols(string word)
    {
        for (int i = 0; i < word.Length; i++)
        {
            if (word[i] == '<' && word.IndexOf('>', i) is int close and > 0)
            {
                yield return string.Concat(word[(i + 1)..close].Select(c => MorseCodeTable.Encode(c)));
                i = close;
            }
            else yield return MorseCodeTable.Encode(word[i]) ?? throw new ArgumentException($"沒有 '{word[i]}' 的摩斯碼");
        }
    }

    private static double[] BandPass(double[] input, double low, double high, int half)
    {
        var taps = new double[half * 2 + 1];
        for (int i = 0; i < taps.Length; i++)
        {
            int n = i - half;
            double ideal = n == 0 ? 2 * (high - low) : (Math.Sin(2 * Math.PI * high * n) - Math.Sin(2 * Math.PI * low * n)) / (Math.PI * n);
            taps[i] = ideal * (0.54 + 0.46 * Math.Cos(Math.PI * n / half));
        }
        var output = new double[input.Length];
        for (int i = 0; i < input.Length; i++)
        {
            double sum = 0;
            for (int k = Math.Max(0, i + half - input.Length + 1); k < Math.Min(taps.Length, i + half + 1); k++) sum += taps[k] * input[i + half - k];
            output[i] = sum;
        }
        return output;
    }

    private static double Gaussian(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}

/// <summary>評分工具。</summary>
public static class Score
{
    /// <summary>字元錯誤率：把解碼結果改成正確答案所需的最少增、刪、改字數，除以正確答案字數（含空白）。</summary>
    public static double CharacterErrorRate(string expected, string actual)
    {
        var previous = new int[actual.Length + 1];
        for (int j = 0; j <= actual.Length; j++) previous[j] = j;
        for (int i = 1; i <= expected.Length; i++)
        {
            var row = new int[actual.Length + 1];
            row[0] = i;
            for (int j = 1; j <= actual.Length; j++)
                row[j] = Math.Min(Math.Min(row[j - 1], previous[j]) + 1, previous[j - 1] + (expected[i - 1] == actual[j - 1] ? 0 : 1));
            previous = row;
        }
        return (double)previous[actual.Length] / expected.Length;
    }

    /// <summary>以檔案模式（每次 20 秒）解碼整段音訊。</summary>
    public static string DecodeAll(float[] audio, int sampleRate, DecoderSettings? settings = null, double chunkSeconds = 20, double holdSeconds = 8)
    {
        var decoder = new MorseStreamDecoder(sampleRate, settings, holdSeconds);
        var characters = new List<DecodedCharacter>();
        int chunk = (int)(sampleRate * chunkSeconds);
        for (int i = 0; i < audio.Length; i += chunk)
        {
            decoder.AddSamples(audio.AsSpan(i, Math.Min(chunk, audio.Length - i)));
            characters.AddRange(decoder.Process().Committed);
        }
        characters.AddRange(decoder.Process(finish: true).Committed);
        return MorseStreamDecoder.ToText(characters);
    }
}
