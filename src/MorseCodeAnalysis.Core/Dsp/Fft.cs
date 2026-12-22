namespace MorseCodeAnalysis.Core.Dsp;

/// <summary>固定長度（2 的次方）的複數 FFT，旋轉因子預先算好以便重複使用。</summary>
internal sealed class Fft
{
    private readonly int _size;
    private readonly float[] _cos;
    private readonly float[] _sin;
    private readonly int[] _reversed;

    public Fft(int size)
    {
        if (size < 2 || (size & (size - 1)) != 0) throw new ArgumentException("FFT 長度必須是 2 的次方", nameof(size));
        _size = size;
        _cos = new float[size / 2];
        _sin = new float[size / 2];
        for (int i = 0; i < size / 2; i++)
        {
            _cos[i] = (float)Math.Cos(2 * Math.PI * i / size);
            _sin[i] = (float)-Math.Sin(2 * Math.PI * i / size);
        }

        int bits = System.Numerics.BitOperations.Log2((uint)size);
        _reversed = new int[size];
        for (int i = 0; i < size; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++) if ((i & (1 << b)) != 0) r |= 1 << (bits - 1 - b);
            _reversed[i] = r;
        }
    }

    public void Transform(float[] re, float[] im)
    {
        for (int i = 0; i < _size; i++)
        {
            int j = _reversed[i];
            if (j <= i) continue;
            (re[i], re[j]) = (re[j], re[i]);
            (im[i], im[j]) = (im[j], im[i]);
        }

        for (int half = 1; half < _size; half <<= 1)
        {
            int stride = _size / (half * 2);
            for (int start = 0; start < _size; start += half * 2)
            {
                for (int k = 0; k < half; k++)
                {
                    float wr = _cos[k * stride], wi = _sin[k * stride];
                    int a = start + k, b = a + half;
                    float tr = re[b] * wr - im[b] * wi;
                    float ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                }
            }
        }
    }
}
