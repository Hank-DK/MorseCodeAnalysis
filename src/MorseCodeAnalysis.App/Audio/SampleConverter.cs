using System.Buffers.Binary;
using NAudio.Wave;

namespace MorseCodeAnalysis.App.Audio;

/// <summary>把各種位元深度、多聲道的原始資料轉成單聲道浮點數（-1 到 1）。</summary>
internal sealed class SampleConverter
{
    private readonly int _channels;
    private readonly int _bytesPerSample;
    private readonly bool _isFloat;

    public SampleConverter(WaveFormat format)
    {
        WaveFormat standard = format is WaveFormatExtensible extensible ? extensible.AsStandardWaveFormat() : format;
        _channels = format.Channels;
        _bytesPerSample = format.BitsPerSample / 8;
        _isFloat = standard.Encoding == WaveFormatEncoding.IeeeFloat;
        bool supported = _isFloat ? _bytesPerSample is 4 or 8 : standard.Encoding == WaveFormatEncoding.Pcm && _bytesPerSample is >= 1 and <= 4;
        if (!supported || _channels < 1) throw new NotSupportedException($"不支援的音訊格式：{format}");
        FrameBytes = _bytesPerSample * _channels;
    }

    /// <summary>所有聲道各取一個樣本所占的位元組數。</summary>
    public int FrameBytes { get; }

    /// <summary>轉換整數個取樣點；結尾不足一個取樣點的部分會忽略。</summary>
    public float[] ToMono(ReadOnlySpan<byte> data)
    {
        var mono = new float[data.Length / FrameBytes];
        for (int i = 0; i < mono.Length; i++)
        {
            double sum = 0;
            for (int c = 0; c < _channels; c++) sum += Read(data.Slice(i * FrameBytes + c * _bytesPerSample, _bytesPerSample));
            mono[i] = (float)(sum / _channels);
        }
        return mono;
    }

    private double Read(ReadOnlySpan<byte> s) => (_isFloat, _bytesPerSample) switch
    {
        (true, 4) => BinaryPrimitives.ReadSingleLittleEndian(s),
        (true, _) => BinaryPrimitives.ReadDoubleLittleEndian(s),
        (_, 1) => (s[0] - 128) / 128.0,
        (_, 2) => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768.0,
        (_, 3) => ((s[0] << 8 | s[1] << 16 | s[2] << 24) >> 8) / 8388608.0,
        _ => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648.0,
    };
}
