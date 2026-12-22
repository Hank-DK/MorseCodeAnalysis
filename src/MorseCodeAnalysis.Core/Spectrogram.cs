using MorseCodeAnalysis.Core.Dsp;

namespace MorseCodeAnalysis.Core;

/// <summary>供畫面繪製的頻譜圖資料：每 32 ms 一欄，每欄由低頻到高頻存放音量。</summary>
public sealed class Spectrogram
{
    private const int FrameSize = 512;
    private const int Hop = 256;

    public const double SecondsPerColumn = (double)Hop / SignalGrid.SampleRate;
    public const double HertzPerBin = (double)SignalGrid.SampleRate / FrameSize;

    /// <summary>每欄的格數，涵蓋 0 到 2000 Hz。</summary>
    public const int BinCount = 129;

    /// <summary>儲存值每增加 1 代表音量增加 0.5 dB。</summary>
    public const double DecibelsPerStep = 0.5;

    private readonly Fft _fft = new(FrameSize);
    private readonly float[] _window = new float[FrameSize];
    private readonly float[] _re = new float[FrameSize];
    private readonly float[] _im = new float[FrameSize];
    private readonly List<byte[]> _columns = [];
    private readonly int? _limit;
    private long _nextSample; // 下一欄起點的絕對位置

    internal Spectrogram(double? keepSeconds)
    {
        _limit = keepSeconds is double s ? (int)(s / SecondsPerColumn) : null;
        for (int i = 0; i < FrameSize; i++)
            _window[i] = (float)((0.5 - 0.5 * Math.Cos(2 * Math.PI * (i + 0.5) / FrameSize)) * 4 / FrameSize);
    }

    public IReadOnlyList<byte[]> Columns => _columns;

    /// <summary>第一欄的欄號；即時模式會捨棄太舊的資料。</summary>
    public int FirstColumn { get; private set; }

    /// <param name="audio">8 kHz 音訊。</param>
    /// <param name="audioStart">audio 第一個樣本的絕對位置。</param>
    internal void Append(ReadOnlySpan<float> audio, long audioStart)
    {
        while (_nextSample + FrameSize <= audioStart + audio.Length)
        {
            ReadOnlySpan<float> frame = audio.Slice((int)(_nextSample - audioStart), FrameSize);
            for (int i = 0; i < FrameSize; i++)
            {
                _re[i] = frame[i] * _window[i];
                _im[i] = 0;
            }
            _fft.Transform(_re, _im);
            var column = new byte[BinCount];
            for (int i = 0; i < BinCount; i++)
            {
                double db = 10 * Math.Log10(_re[i] * _re[i] + _im[i] * _im[i] + 1e-12);
                column[i] = (byte)Math.Clamp((db + 120) / DecibelsPerStep, 0, 255);
            }
            _columns.Add(column);
            _nextSample += Hop;
        }

        if (_limit is int limit && _columns.Count > limit * 5 / 4)
        {
            FirstColumn += _columns.Count - limit;
            _columns.RemoveRange(0, _columns.Count - limit);
        }
    }
}
