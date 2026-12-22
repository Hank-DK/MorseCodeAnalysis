using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MorseCodeAnalysis.App.Audio;

/// <summary>可選擇的收音裝置。</summary>
internal sealed record MicrophoneInfo(string? Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>即時音源。</summary>
internal interface ILiveSource : IDisposable
{
    /// <summary>收到一段單聲道音訊（在錄音執行緒上觸發）。</summary>
    event Action<float[]>? SamplesAvailable;

    /// <summary>收音結束；若因裝置移除等問題中斷，會附上例外。</summary>
    event Action<Exception?>? Stopped;

    int SampleRate { get; }

    void Start();

    void Stop();
}

/// <summary>從麥克風或線路輸入收音。</summary>
internal sealed class Microphone : ILiveSource
{
    private readonly WasapiRecorder _recorder;
    private readonly SampleConverter _converter;

    private Microphone(WasapiRecorder recorder)
    {
        _recorder = recorder;
        _converter = new SampleConverter(recorder.WaveFormat);
        _recorder.DataAvailable += (data, flags, _, _) =>
        {
            float[] samples = _converter.ToMono(data);
            // 驅動程式標示為靜音時，緩衝區內容沒有意義
            if (flags.HasFlag(AudioClientBufferFlags.Silent)) Array.Clear(samples);
            SamplesAvailable?.Invoke(samples);
        };
        _recorder.RecordingStopped += (_, e) => Stopped?.Invoke(e.Exception);
    }

    public event Action<float[]>? SamplesAvailable;

    public event Action<Exception?>? Stopped;

    public int SampleRate => _recorder.WaveFormat.SampleRate;

    public static IReadOnlyList<MicrophoneInfo> List()
    {
        using var enumerator = new MMDeviceEnumerator();
        var result = new List<MicrophoneInfo>();
        foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            using (device) result.Add(new MicrophoneInfo(device.ID, device.FriendlyName));
        return result;
    }

    /// <summary>開啟裝置並開始收音前的準備；呼叫 <see cref="Start"/> 才會真正開始。</summary>
    /// <param name="raw">
    /// 是否略過 Windows 的降噪與自動音量。內建麥克風的降噪會把持續的單音當成雜音消掉，而摩斯音正是單音，因此預設要略過。
    /// </param>
    public static Microphone Open(MicrophoneInfo info, bool raw)
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDevice device = info.Id is null
            ? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
            : enumerator.GetDevice(info.Id);
        WasapiRecorderBuilder builder = new WasapiRecorderBuilder().WithDevice(device).WithSharedMode();
        return new Microphone((raw ? builder.WithRawMode() : builder).Build());
    }

    public void Start() => _recorder.StartRecording();

    public void Stop() => _recorder.StopRecording();

    public void Dispose() => _recorder.Dispose();
}
