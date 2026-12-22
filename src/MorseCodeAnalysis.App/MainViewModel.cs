using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;
using System.Windows.Threading;
using MorseCodeAnalysis.App.Audio;
using MorseCodeAnalysis.Core;

namespace MorseCodeAnalysis.App;

internal sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => execute();
}

/// <summary>主視窗的狀態與操作。所有成員都只在畫面執行緒使用。</summary>
internal sealed class MainViewModel : INotifyPropertyChanged
{
    public const double MinFrequency = 200, MaxFrequency = 1950, MinWpm = 5, MaxWpm = 60;

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _settingsTimer;
    private DecodingSession? _session;
    private string? _filePath;
    private int _silentUpdates;
    private string _liveStatus = "";

    public MainViewModel()
    {
        StartMicrophoneCommand = new RelayCommand(StartMicrophone, () => !IsRunning && SelectedMicrophone is not null);
        StopCommand = new RelayCommand(Stop, () => IsRunning);
        RefreshMicrophonesCommand = new RelayCommand(RefreshMicrophones, () => !IsRunning);
        // 拖動滑桿時會連續觸發，停下來才套用
        _settingsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _settingsTimer.Tick += (_, _) => ApplySettings();
        RefreshMicrophones();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>開始新的作業，畫面應清除舊內容。</summary>
    public event Action<TimelineData, bool>? SessionStarted;

    /// <summary>有新的解碼結果。</summary>
    public event Action<DecodeUpdate>? ResultUpdated;

    public ICommand StartMicrophoneCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand RefreshMicrophonesCommand { get; }

    public ObservableCollection<MicrophoneInfo> Microphones { get; } = [];

    public List<DecodedCharacter> Characters { get; } = [];

    public MicrophoneInfo? SelectedMicrophone { get; set => Set(ref field, value); }

    /// <summary>略過 Windows 音效處理（降噪、自動音量）。</summary>
    public bool UseRawAudio { get; set => Set(ref field, value); } = true;

    public bool IsRunning { get; private set => Set(ref field, value); }

    /// <summary>目前（或最近一次）的音源是否為麥克風。</summary>
    public bool IsLive { get; private set; }

    public string SourceName { get; private set => Set(ref field, value); } = "尚未選擇音源";
    public string Status { get; private set => Set(ref field, value); } = "請開啟錄音檔，或選擇麥克風後開始收音。";
    public bool HasProblem { get; private set => Set(ref field, value); }
    public double Progress { get; private set => Set(ref field, value); }
    public string FrequencyText { get; private set => Set(ref field, value); } = "—";
    public string SpeedText { get; private set => Set(ref field, value); } = "—";
    public string SignalText { get; private set => Set(ref field, value); } = "—";
    public string TimeText { get; private set => Set(ref field, value); } = "0:00";
    public double? CurrentFrequency { get; private set; }

    public bool AutoFrequency { get; set { if (Set(ref field, value)) { Changed(nameof(IsManualFrequency)); SettingChanged(); } } } = true;
    public bool IsManualFrequency => !AutoFrequency;
    public double ManualFrequency { get; set { if (Set(ref field, Math.Clamp(Math.Round(value), MinFrequency, MaxFrequency)) && !AutoFrequency) SettingChanged(); } } = 700;
    public bool AutoSpeed { get; set { if (Set(ref field, value)) { Changed(nameof(IsManualSpeed)); SettingChanged(); } } } = true;
    public bool IsManualSpeed => !AutoSpeed;
    public double ManualSpeed { get; set { if (Set(ref field, Math.Clamp(Math.Round(value), MinWpm, MaxWpm)) && !AutoSpeed) SettingChanged(); } } = 20;
    public double Sensitivity { get; set { if (Set(ref field, Math.Clamp(Math.Round(value), -3, 3))) SettingChanged(); } }

    public DecoderSettings Settings => new()
    {
        FixedFrequency = AutoFrequency ? null : ManualFrequency,
        FixedWpm = AutoSpeed ? null : ManualSpeed,
        Sensitivity = (int)Sensitivity,
    };

    public void OpenFile(string path)
    {
        _filePath = path;
        SourceName = Path.GetFileName(path);
        Begin(DecodingSession.ForFile(path, Settings), live: false, "正在分析錄音檔…");
    }

    /// <summary>在頻譜圖上點選頻率，等同改為手動指定。</summary>
    public void PickFrequency(double frequency)
    {
        ManualFrequency = frequency;
        AutoFrequency = false;
    }

    public void Stop() => _session?.Stop();

    /// <summary>視窗關閉時呼叫。</summary>
    public void Shutdown()
    {
        _settingsTimer.Stop();
        Detach();
    }

    public string BuildReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"音源：{SourceName}");
        sb.AppendLine($"匯出時間：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"音調頻率：{FrequencyText}　發報速度：{SpeedText}　訊雜比：{SignalText}");
        if (Characters.Any(c => c.Text == MorseCodeTable.Unknown)) sb.AppendLine($"「{MorseCodeTable.Unknown}」代表無法辨識的字元。");
        sb.AppendLine().AppendLine("【文字】").AppendLine(MorseStreamDecoder.ToText(Characters));
        sb.AppendLine().AppendLine("【點劃】").AppendLine(MorseStreamDecoder.ToCode(Characters));
        return sb.ToString();
    }

    private void StartMicrophone()
    {
        if (SelectedMicrophone is not { } info) return;
        _filePath = null;
        SourceName = info.Name;
        _liveStatus = "正在開啟麥克風…";
        bool wantRaw = UseRawAudio;
        DecodingSession session = DecodingSession.ForLive(raw => Microphone.Open(info, raw), wantRaw, Settings);
        session.LiveStarted += raw => _dispatcher.BeginInvoke(() =>
        {
            if (!ReferenceEquals(session, _session)) return;
            Status = _liveStatus = raw ? "收音中…（已略過 Windows 降噪）"
                : wantRaw ? "收音中…（此裝置無法略過降噪；若解不出文字，請到 Windows 音效設定關閉「音訊增強」）"
                : "收音中…";
        });
        Begin(session, live: true, _liveStatus);
    }

    private void Begin(DecodingSession session, bool live, string status)
    {
        Detach();
        _session = session;
        IsLive = live;
        _silentUpdates = 0;
        Characters.Clear();
        IsRunning = true;
        HasProblem = false;
        Progress = 0;
        Status = status;
        FrequencyText = SpeedText = SignalText = "—";
        TimeText = "0:00";
        CurrentFrequency = null;
        SessionStarted?.Invoke(session.Timeline, live);
        session.Updated += update => _dispatcher.BeginInvoke(() => OnUpdated(session, update));
        session.Ended += error => _dispatcher.BeginInvoke(() => OnEnded(session, error));
        session.Start();
    }

    /// <summary>放棄目前的作業；之後它送來的結果都會忽略。</summary>
    private void Detach()
    {
        _session?.Dispose();
        _session = null;
    }

    private void OnUpdated(DecodingSession session, SessionUpdate update)
    {
        if (!ReferenceEquals(session, _session)) return;
        DecodeUpdate result = update.Decode;
        Characters.AddRange(result.Committed);
        if (update.Progress is double progress) Progress = progress;
        TimeText = FormatTime(result.AnalyzedSeconds);
        if (result.Wpm is double wpm)
        {
            CurrentFrequency = result.Frequency;
            FrequencyText = $"{result.Frequency:F0} Hz";
            SpeedText = $"{wpm:F0} WPM";
            SignalText = result.SignalToNoiseDb is double snr ? snr > 30 ? "> 30 dB" : $"{snr:F0} dB" : "—";
        }
        if (IsLive) CheckInputLevel(update.Peak);
        ResultUpdated?.Invoke(result);
    }

    private void CheckInputLevel(float peak)
    {
        // 正常的麥克風即使在安靜房間也會有微小雜訊；連續約 3 秒完全為零代表被靜音或封鎖
        _silentUpdates = peak < 1e-6f ? _silentUpdates + 1 : 0;
        HasProblem = _silentUpdates >= 8 || peak >= 0.999f;
        Status = _silentUpdates >= 8 ? "沒有收到任何聲音。請確認麥克風未靜音，且 Windows 隱私權設定允許桌面應用程式使用麥克風。"
            : peak >= 0.999f ? "音量過大已失真，請調低輸入音量。"
            : _liveStatus;
    }

    private void OnEnded(DecodingSession session, Exception? error)
    {
        if (!ReferenceEquals(session, _session)) return;
        IsRunning = false;
        CommandManager.InvalidateRequerySuggested();
        if (error is not null)
        {
            Report(IsLive ? DescribeMicrophoneError(error) : DescribeFileError(error));
            return;
        }
        HasProblem = false;
        string outcome = IsLive ? "已停止收音" : Progress < 1 ? "已停止分析" : "分析完成";
        Status = Characters.Count == 0
            ? $"{outcome}，沒有找到摩斯訊號。可以在頻譜圖上點選音調所在的頻率，或調高靈敏度再試。"
            : $"{outcome}，共 {Characters.Count} 個字元。";
    }

    private void SettingChanged()
    {
        _settingsTimer.Stop();
        _settingsTimer.Start();
    }

    private void ApplySettings()
    {
        _settingsTimer.Stop();
        if (IsLive && IsRunning) _session?.ChangeSettings(Settings);
        else if (_filePath is not null) OpenFile(_filePath);
    }

    private void RefreshMicrophones()
    {
        string? previous = SelectedMicrophone?.Id;
        Microphones.Clear();
        try
        {
            foreach (MicrophoneInfo info in Microphone.List()) Microphones.Add(info);
        }
        catch (COMException e)
        {
            Report($"無法取得麥克風清單：{e.Message}");
        }
        SelectedMicrophone = Microphones.FirstOrDefault(m => m.Id == previous) ?? Microphones.FirstOrDefault();
    }

    private void Report(string message)
    {
        Status = message;
        HasProblem = true;
    }

    private static string DescribeMicrophoneError(Exception e) => DecodingSession.IsAccessDenied(e)
        ? "Windows 不允許使用麥克風。請到「設定 → 隱私權與安全性 → 麥克風」開啟「讓傳統型應用程式存取麥克風」。"
        : e.HResult switch
        {
            unchecked((int)0x88890004) => "收音裝置已移除或變更，收音停止。",
            unchecked((int)0x8889000A) => "麥克風正被其他程式獨占使用，請先關閉該程式。",
            _ => $"無法使用麥克風：{e.Message}",
        };

    private static string DescribeFileError(Exception e) => e switch
    {
        FileNotFoundException or DirectoryNotFoundException => "找不到檔案，可能已被移動或刪除。",
        UnauthorizedAccessException => "沒有讀取這個檔案的權限。",
        COMException or NotSupportedException or FormatException or InvalidDataException or EndOfStreamException =>
            "無法讀取這個檔案，格式不支援或檔案已損壞。請先轉成 WAV 或 MP3。",
        _ => $"讀取檔案時發生錯誤：{e.Message}",
    };

    private static string FormatTime(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed(name);
        return true;
    }

    private void Changed(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
