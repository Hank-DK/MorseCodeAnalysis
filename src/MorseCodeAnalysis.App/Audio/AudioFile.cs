using System.IO;
using NAudio.Wave;

namespace MorseCodeAnalysis.App.Audio;

/// <summary>讀取錄音檔。WAV 直接讀取，其他格式交由 Windows 內建的解碼器處理，不需要網路。</summary>
internal sealed class AudioFile : IDisposable
{
    public const string DialogFilter =
        "錄音檔|*.wav;*.mp3;*.m4a;*.aac;*.wma;*.flac;*.mp4|所有檔案|*.*";

    private readonly WaveStream _reader;
    private readonly SampleConverter _converter;
    private readonly byte[] _buffer;

    private AudioFile(WaveStream reader)
    {
        _reader = reader;
        _converter = new SampleConverter(reader.WaveFormat);
        _buffer = new byte[_converter.FrameBytes * reader.WaveFormat.SampleRate]; // 每次讀 1 秒
    }

    public int SampleRate => _reader.WaveFormat.SampleRate;

    public TimeSpan Duration => _reader.TotalTime;

    public static AudioFile Open(string path)
    {
        if (string.Equals(Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase))
        {
            WaveFileReader? wav = null;
            try
            {
                wav = new WaveFileReader(path);
                return new AudioFile(wav);
            }
            catch (Exception e) when (e is NotSupportedException or FormatException or InvalidDataException)
            {
                // 壓縮過的 WAV（例如 ADPCM）或副檔名與內容不符，改由 Windows 解碼器處理
                wav?.Dispose();
            }
        }

        var reader = new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true });
        try
        {
            return new AudioFile(reader);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    /// <summary>讀取下一段單聲道音訊；讀完時回傳空陣列。</summary>
    public float[] ReadBlock()
    {
        int filled = 0;
        while (filled < _buffer.Length)
        {
            int read = _reader.Read(_buffer, filled, _buffer.Length - filled);
            if (read == 0) break;
            filled += read;
        }
        return _converter.ToMono(_buffer.AsSpan(0, filled));
    }

    public void Dispose() => _reader.Dispose();
}
