using System.Collections.Concurrent;
using System.Diagnostics;
using MorseCodeAnalysis.App.Audio;
using MorseCodeAnalysis.Core;

namespace MorseCodeAnalysis.App;

/// <param name="Progress">檔案的處理進度（0 到 1）；麥克風為 null。</param>
/// <param name="Peak">這次收到的最大音量，用來提醒使用者麥克風沒有聲音。</param>
internal sealed record SessionUpdate(DecodeUpdate Decode, double? Progress, float Peak);

/// <summary>
/// 一次解碼作業（一個檔案，或一次麥克風收音）。解碼在背景執行，畫面不會卡住。
/// 所有事件都在背景執行緒觸發。
/// </summary>
internal sealed class DecodingSession : IDisposable
{
    // 檔案模式每次分析的長度；等待時間較長，判斷時能參考更多後文
    private const double FileChunkSeconds = 20;
    private const double FileHoldSeconds = 8;
    private const double LiveIntervalMilliseconds = 400;
    private const double LiveKeepSeconds = 600;

    private readonly CancellationTokenSource _stop = new();
    private readonly Action<DecodingSession> _run;
    private volatile DecoderSettings? _changedSettings;
    private DecoderSettings _settings;

    private DecodingSession(DecoderSettings settings, Action<DecodingSession> run)
    {
        _settings = settings;
        _run = run;
    }

    public TimelineData Timeline { get; } = new();

    public event Action<SessionUpdate>? Updated;

    /// <summary>即時音源已開始收音；參數為是否使用原始音訊。</summary>
    public event Action<bool>? LiveStarted;

    /// <summary>作業結束；發生錯誤時附上例外。</summary>
    public event Action<Exception?>? Ended;

    public static DecodingSession ForFile(string path, DecoderSettings settings) =>
        new(settings, session => session.RunFile(path));

    /// <param name="open">開啟音源；參數為是否要求原始音訊。</param>
    /// <param name="raw">優先使用原始音訊；裝置不支援時自動改用一般模式。</param>
    public static DecodingSession ForLive(Func<bool, ILiveSource> open, bool raw, DecoderSettings settings) =>
        new(settings, session => session.RunLive(open, raw));

    public void Start()
    {
        var thread = new Thread(() =>
        {
            Exception? error = null;
            try { _run(this); }
            catch (Exception e) { error = e; }
            Ended?.Invoke(error);
        }) { IsBackground = true, Name = "Morse decoding" };
        thread.Start();
    }

    /// <summary>要求結束；已收到的聲音會先解碼完，再觸發 <see cref="Ended"/>。</summary>
    public void Stop() => _stop.Cancel();

    /// <summary>變更設定，下一次分析時生效。</summary>
    public void ChangeSettings(DecoderSettings settings) => _changedSettings = settings;

    public void Dispose() => Stop();

    private void RunFile(string path)
    {
        using AudioFile file = AudioFile.Open(path);
        var decoder = new MorseStreamDecoder(file.SampleRate, _settings, FileHoldSeconds);
        double total = Math.Max(file.Duration.TotalSeconds, 0.001), read = 0, analyzed = 0;
        while (!_stop.IsCancellationRequested)
        {
            float[] block = file.ReadBlock();
            if (block.Length == 0) break;
            decoder.AddSamples(block);
            read += (double)block.Length / file.SampleRate;
            if (read - analyzed < FileChunkSeconds) continue;
            analyzed = read;
            Publish(decoder, decoder.Process(), Math.Min(1, read / total), 1);
        }
        Publish(decoder, decoder.Process(finish: true), _stop.IsCancellationRequested ? Math.Min(1, read / total) : 1, 1);
    }

    private void RunLive(Func<bool, ILiveSource> open, bool raw)
    {
        // 是否支援原始音訊，有些裝置在開啟時就會回報，有些要到實際收音才會失敗，兩種都要能改用一般模式
        if (raw && TryRunLive(open, raw: true, canFallBack: true)) return;
        TryRunLive(open, raw: false, canFallBack: false);
    }

    /// <returns>false 代表尚未收到任何聲音就失敗，可以改用其他模式再試。</returns>
    private bool TryRunLive(Func<bool, ILiveSource> open, bool raw, bool canFallBack)
    {
        bool received = false;
        try
        {
            using ILiveSource source = open(raw);
            var queue = new ConcurrentQueue<float[]>();
            Exception? failure = null;
            using var stopped = new ManualResetEventSlim();
            source.SamplesAvailable += samples => { received = true; queue.Enqueue(samples); };
            source.Stopped += e => { failure = e; stopped.Set(); };

            var decoder = new MorseStreamDecoder(source.SampleRate, _settings, traceSeconds: LiveKeepSeconds);
            source.Start();
            LiveStarted?.Invoke(raw);
            WaitHandle[] signals = [_stop.Token.WaitHandle, stopped.WaitHandle];
            var clock = Stopwatch.StartNew();
            while (WaitHandle.WaitAny(signals, (int)Math.Max(1, LiveIntervalMilliseconds - clock.ElapsedMilliseconds)) == WaitHandle.WaitTimeout)
            {
                clock.Restart();
                if (_changedSettings is { } changed && !ReferenceEquals(changed, _settings))
                {
                    _settings = changed;
                    decoder.ChangeSettings(changed);
                }
                float peak = Drain(queue, decoder);
                Publish(decoder, decoder.Process(), null, peak);
            }

            if (!stopped.IsSet)
            {
                source.Stop();
                // 等錄音執行緒交出最後一段聲音
                stopped.Wait(TimeSpan.FromSeconds(2));
            }
            if (failure is not null && !received) throw failure;
            float last = Drain(queue, decoder);
            Publish(decoder, decoder.Process(finish: true), null, last);
            if (failure is not null) throw failure;
            return true;
        }
        catch (Exception e) when (canFallBack && !received && !_stop.IsCancellationRequested && !IsAccessDenied(e))
        {
            return false;
        }
    }

    /// <summary>Windows 隱私權設定不允許使用麥克風；換模式也沒有用。</summary>
    public static bool IsAccessDenied(Exception e) => e is UnauthorizedAccessException || e.HResult == unchecked((int)0x80070005);

    private static float Drain(ConcurrentQueue<float[]> queue, MorseStreamDecoder decoder)
    {
        float peak = 0;
        while (queue.TryDequeue(out float[]? samples))
        {
            foreach (float s in samples) peak = Math.Max(peak, Math.Abs(s));
            decoder.AddSamples(samples);
        }
        return peak;
    }

    private void Publish(MorseStreamDecoder decoder, DecodeUpdate update, double? progress, float peak)
    {
        Timeline.Update(decoder, update);
        Updated?.Invoke(new SessionUpdate(update, progress, peak));
    }
}
