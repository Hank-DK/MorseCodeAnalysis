namespace MorseCodeAnalysis.Core.Dsp;

/// <summary>
/// 把任意取樣率的單聲道音訊轉成固定取樣率，可分段輸入，結果與一次輸入全部相同。
/// 使用加窗 sinc 內插，降取樣時會先濾掉高頻，避免高頻雜音摺疊到摩斯音的頻率上。
/// </summary>
internal sealed class StreamingResampler
{
    private const int LobesPerSide = 12;
    private const int TableResolution = 256;

    private readonly double _step;      // 每個輸出樣本前進多少輸入樣本
    private readonly double _cutoff;    // 相對於輸入取樣率的截止比例（0~1，1 = 輸入的奈奎斯特頻率）
    private readonly int _halfWidth;
    private readonly float[] _table;
    private readonly bool _passThrough;
    private readonly List<float> _buffer = [];
    private double _position;           // 下一個輸出樣本在 _buffer 中的位置

    public StreamingResampler(int inputRate, int outputRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputRate);
        _passThrough = inputRate == outputRate;
        _step = (double)inputRate / outputRate;
        _cutoff = Math.Min(1.0, (double)outputRate / inputRate) * 0.92;
        _halfWidth = (int)Math.Ceiling(LobesPerSide / _cutoff);

        _table = new float[_halfWidth * TableResolution + 2];
        for (int i = 0; i < _table.Length; i++)
        {
            double x = (double)i / TableResolution;
            if (x >= _halfWidth) continue;
            double arg = Math.PI * x * _cutoff;
            double sinc = x == 0 ? 1 : Math.Sin(arg) / arg;
            double r = x / _halfWidth;
            double window = 0.42 + 0.5 * Math.Cos(Math.PI * r) + 0.08 * Math.Cos(2 * Math.PI * r);
            _table[i] = (float)(sinc * window * _cutoff);
        }

        // 前面補零，讓第一個輸出樣本對齊第一個輸入樣本
        for (int i = 0; i < _halfWidth; i++) _buffer.Add(0);
        _position = _halfWidth;
    }

    public void Process(ReadOnlySpan<float> input, List<float> output)
    {
        if (_passThrough)
        {
            output.AddRange(input);
            return;
        }

        _buffer.AddRange(input);
        var data = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_buffer);
        while (_position + _halfWidth < data.Length)
        {
            int center = (int)_position;
            double frac = _position - center;
            double sum = 0;
            for (int i = center - _halfWidth + 1; i <= center + _halfWidth; i++)
            {
                double distance = Math.Abs(i - center - frac) * TableResolution;
                int index = (int)distance;
                if (index >= _table.Length - 1) continue;
                float t0 = _table[index];
                sum += data[i] * (t0 + (_table[index + 1] - t0) * (distance - index));
            }
            output.Add((float)sum);
            _position += _step;
        }

        int discard = Math.Min(_buffer.Count, (int)_position - _halfWidth);
        if (discard > 4096)
        {
            _buffer.RemoveRange(0, discard);
            _position -= discard;
        }
    }

    /// <summary>輸入結束時補零，把濾波器中剩下的樣本送出。</summary>
    public void Flush(List<float> output)
    {
        if (!_passThrough) Process(new float[_halfWidth + 1], output);
    }
}
