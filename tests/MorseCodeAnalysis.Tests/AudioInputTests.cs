using System.IO;
using MorseCodeAnalysis.App;
using MorseCodeAnalysis.App.Audio;
using MorseCodeAnalysis.Core;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace MorseCodeAnalysis.Tests;

public sealed class AudioInputTests : IDisposable
{
    private const string Text = "CQ CQ DE BV2ABC K";
    private readonly string _folder = Directory.CreateTempSubdirectory("摩斯 測試").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void ToMono_ReadsPcmAndAveragesChannels(int bits)
    {
        var format = new WaveFormat(8000, bits, 2);
        // 左聲道 0.5、右聲道 0，平均應為 0.25
        byte[] frame = bits switch
        {
            8 => [192, 128],
            16 => [0, 0x40, 0, 0],
            24 => [0, 0, 0x40, 0, 0, 0],
            _ => [0, 0, 0, 0x40, 0, 0, 0, 0],
        };
        float[] mono = new SampleConverter(format).ToMono([.. frame, .. frame, 1]);
        Assert.Equal(2, mono.Length);
        Assert.All(mono, v => Assert.Equal(0.25f, v, 3));
    }

    [Fact]
    public void ToMono_KeepsNegativePcm24()
    {
        float[] mono = new SampleConverter(new WaveFormat(8000, 24, 1)).ToMono([0, 0, 0xC0]);
        Assert.Equal(-0.5f, mono[0], 4);
    }

    [Theory]
    [InlineData(16, 1)]
    [InlineData(24, 2)]
    [InlineData(32, 2)]
    public void WavFile_IsDecoded(int bits, int channels) => Assert.Equal(Text, Decode(WriteWav($"測試{bits}.wav", bits, channels)));

    [Fact]
    public void ExtensibleWavFormat_IsSupported()
    {
        // 多數錄音軟體的 24 位元 WAV 使用這種延伸格式
        float[] mono = new SampleConverter(new WaveFormatExtensible(48000, 24, 1)).ToMono([0, 0, 0x40]);
        Assert.Equal(0.5f, mono[0], 4);
    }

    [Fact]
    public void Mp3File_IsDecoded()
    {
        string wav = WriteWav("來源.wav", 16, 1), mp3 = Path.Combine(_folder, "壓縮.mp3");
        MediaFoundationApi.Startup();
        using (var reader = new WaveFileReader(wav)) MediaFoundationEncoder.EncodeToMp3(reader, mp3, 64000);
        Assert.Equal(Text, Decode(mp3));
    }

    [Fact]
    public void BrokenFile_ReportsErrorInsteadOfCrashing()
    {
        string path = Path.Combine(_folder, "壞檔.mp3");
        File.WriteAllText(path, "not audio");
        Assert.NotNull(Run(DecodingSession.ForFile(path, new DecoderSettings())).Error);
    }

    [Fact]
    public void FileSession_ReportsProgressAndFillsTimeline()
    {
        DecodingSession session = DecodingSession.ForFile(WriteWav("進度.wav", 16, 1, repeat: 4), new DecoderSettings());
        (List<SessionUpdate> updates, Exception? error) = Run(session);

        Assert.Null(error);
        Assert.True(updates.Count >= 2);
        Assert.Equal(1, updates[^1].Progress);
        Assert.True(updates.Zip(updates.Skip(1)).All(p => p.First.Progress <= p.Second.Progress));
        TimelineData data = session.Timeline;
        Assert.Equal(updates.Sum(u => u.Decode.Committed.Count), data.Characters.Count);
        Assert.Empty(data.Pending);
        Assert.Equal(data.Envelope.Count, data.KeyDown.Count);
        Assert.InRange(data.Envelope.Count * SignalTrace.SecondsPerPoint, data.Duration - 0.1, data.Duration + 0.1);
        Assert.InRange(data.Columns.Count * Spectrogram.SecondsPerColumn, data.Duration - 0.2, data.Duration + 0.1);
        // 每個字元的時間範圍內都應有「有訊號」的標記，圖形上的文字才會對齊
        Assert.All(data.Characters, c => Assert.True(data.KeyDown[(int)((c.StartSeconds + 0.01) / SignalTrace.SecondsPerPoint)]));
    }

    [Fact]
    public void Timeline_DropsOldLiveDataAndStaysAligned()
    {
        float[] audio = MorseSignalGenerator.Generate(string.Join(' ', Enumerable.Repeat(Text, 6)), new SignalOptions { SnrDb = 10 });
        var decoder = new MorseStreamDecoder(8000, traceSeconds: 10);
        var data = new TimelineData();
        for (int i = 0; i < audio.Length; i += 8000)
        {
            decoder.AddSamples(audio.AsSpan(i, Math.Min(8000, audio.Length - i)));
            data.Update(decoder, decoder.Process());
            Assert.Equal(decoder.Trace.FirstPoint, data.FirstPoint);
            Assert.Equal(decoder.Trace.Envelope, data.Envelope);
            Assert.Equal(decoder.Spectrogram.FirstColumn, data.FirstColumn);
            Assert.Equal(decoder.Spectrogram.Columns.Count, data.Columns.Count);
        }
        Assert.True(data.Start > 5);
        Assert.InRange(data.Envelope.Count, 2000, 3125);
    }

    [Fact]
    public void StoppingFileSession_KeepsPartialResultAndEnds()
    {
        DecodingSession session = DecodingSession.ForFile(WriteWav("停止.wav", 16, 1, repeat: 30), new DecoderSettings());
        session.Updated += _ => session.Stop();
        (List<SessionUpdate> updates, Exception? error) = Run(session);
        Assert.Null(error);
        Assert.True(updates[^1].Progress < 1);
        Assert.NotEmpty(session.Timeline.Characters);
    }

    private string Decode(string path)
    {
        (List<SessionUpdate> updates, Exception? error) = Run(DecodingSession.ForFile(path, new DecoderSettings()));
        Assert.Null(error);
        return MorseStreamDecoder.ToText(updates.SelectMany(u => u.Decode.Committed));
    }

    private static (List<SessionUpdate> Updates, Exception? Error) Run(DecodingSession session)
    {
        var updates = new List<SessionUpdate>();
        Exception? error = null;
        using var ended = new ManualResetEventSlim();
        session.Updated += updates.Add;
        session.Ended += e => { error = e; ended.Set(); };
        session.Start();
        Assert.True(ended.Wait(TimeSpan.FromSeconds(60)), "作業沒有在時限內結束");
        return (updates, error);
    }

    private string WriteWav(string name, int bits, int channels, int repeat = 1)
    {
        const int rate = 22050;
        float[] audio = MorseSignalGenerator.Generate(string.Join(' ', Enumerable.Repeat(Text, repeat)), new SignalOptions { SampleRate = rate, SnrDb = 10 });
        string path = Path.Combine(_folder, name);
        using var writer = new WaveFileWriter(path, bits == 32 ? WaveFormat.CreateIeeeFloatWaveFormat(rate, channels) : new WaveFormat(rate, bits, channels));
        foreach (float v in audio)
            for (int c = 0; c < channels; c++) writer.WriteSample(Math.Clamp(v, -1, 1));
        return path;
    }
}
