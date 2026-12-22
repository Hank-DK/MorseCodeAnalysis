using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using MorseCodeAnalysis.App.Audio;
using MorseCodeAnalysis.Core;

namespace MorseCodeAnalysis.App;

public partial class MainWindow : Window
{
    private static readonly Brush UncertainBrush = new SolidColorBrush(Color.FromRgb(0xB4, 0x54, 0x09));
    private static readonly Brush PendingBrush = new SolidColorBrush(Color.FromRgb(0x8A, 0x94, 0xA3));

    private readonly MainViewModel _model = new();
    private readonly List<Run> _pendingRuns = [];
    private int _shownCharacters;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _model;
        _model.SessionStarted += OnSessionStarted;
        _model.ResultUpdated += OnResultUpdated;
        _model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.ManualFrequency) or nameof(MainViewModel.AutoFrequency)) UpdateMarker();
            if (e.PropertyName is nameof(MainViewModel.IsRunning)) UpdateProgressVisibility();
        };
        Timeline.FrequencyPicked += _model.PickFrequency;
        Timeline.ViewChanged += UpdateScrollBar;
        Closed += (_, _) => _model.Shutdown();
    }

    internal MainViewModel Model => _model;

    internal void OpenFile(string path) => _model.OpenFile(path);

    private void OnSessionStarted(TimelineData data, bool live)
    {
        TextParagraph.Inlines.Clear();
        _pendingRuns.Clear();
        _shownCharacters = 0;
        CodeOutput.Clear();
        // 收音中直接改開檔案時，「執行中」的狀態沒有改變，所以這裡也要更新
        UpdateProgressVisibility();
        Timeline.SetData(data, canFollow: live);
        UpdateMarker();
    }

    private void OnResultUpdated(DecodeUpdate update)
    {
        bool atEnd = TextOutput.VerticalOffset + TextOutput.ViewportHeight >= TextOutput.ExtentHeight - 4;
        foreach (Run run in _pendingRuns) TextParagraph.Inlines.Remove(run);
        _pendingRuns.Clear();

        var added = _model.Characters.GetRange(_shownCharacters, _model.Characters.Count - _shownCharacters);
        AppendRuns(added, c => c.IsUncertain ? UncertainBrush : null, _shownCharacters == 0, null);
        AppendRuns(update.Pending, _ => PendingBrush, _model.Characters.Count == 0, _pendingRuns);
        if (added.Count > 0)
        {
            string code = MorseStreamDecoder.ToCode(added);
            if (_shownCharacters > 0) code = (added[0].StartsWord ? " / " : " ") + code;
            CodeOutput.AppendText(code);
            CodeOutput.ScrollToEnd();
        }
        _shownCharacters = _model.Characters.Count;
        if (atEnd) TextOutput.ScrollToEnd();

        UpdateMarker();
        Timeline.Refresh();
    }

    /// <summary>把相同顏色的連續字元合併成一段，長篇內容才不會拖慢畫面。</summary>
    private void AppendRuns(IReadOnlyList<DecodedCharacter> characters, Func<DecodedCharacter, Brush?> color, bool isBeginning, List<Run>? track)
    {
        var text = new StringBuilder();
        Brush? current = null;
        for (int i = 0; i <= characters.Count; i++)
        {
            Brush? next = i < characters.Count ? color(characters[i]) : null;
            if (text.Length > 0 && (i == characters.Count || !ReferenceEquals(next, current)))
            {
                var run = new Run(text.ToString());
                if (current is not null) run.Foreground = current;
                TextParagraph.Inlines.Add(run);
                track?.Add(run);
                text.Clear();
            }
            if (i == characters.Count) break;
            current = next;
            if (characters[i].StartsWord && !(isBeginning && i == 0)) text.Append(' ');
            text.Append(characters[i].Text);
        }
    }

    private void UpdateProgressVisibility() =>
        FileProgress.Visibility = _model.IsRunning && !_model.IsLive ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateMarker()
    {
        Timeline.MarkerFrequency = _model.AutoFrequency ? _model.CurrentFrequency : _model.ManualFrequency;
        Timeline.InvalidateVisual();
    }

    private void UpdateScrollBar()
    {
        (double start, double end) = Timeline.Range;
        double maximum = Math.Max(start, end - Timeline.VisibleSeconds);
        TimeScroll.Minimum = start;
        TimeScroll.Maximum = maximum;
        TimeScroll.ViewportSize = Timeline.VisibleSeconds;
        TimeScroll.SmallChange = Timeline.VisibleSeconds / 10;
        TimeScroll.LargeChange = Timeline.VisibleSeconds * 0.9;
        TimeScroll.Value = Timeline.ViewStart;
        TimeScroll.IsEnabled = maximum > start;
    }

    private void OnTimeScroll(object sender, ScrollEventArgs e) => Timeline.ScrollTo(e.NewValue);

    private void OnOpen(object sender, ExecutedRoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "選擇錄音檔", Filter = AudioFile.DialogFilter };
        if (dialog.ShowDialog(this) == true) _model.OpenFile(dialog.FileName);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) _model.OpenFile(files[0]);
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        string text = MorseStreamDecoder.ToText(_model.Characters);
        if (text.Length == 0) return;
        try
        {
            Clipboard.SetDataObject(text, copy: true);
        }
        catch (COMException)
        {
            MessageBox.Show(this, "剪貼簿正被其他程式使用，請再按一次「複製」。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnCanExport(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _model.Characters.Count > 0;

    private void OnExport(object sender, ExecutedRoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "匯出解碼結果",
            Filter = "文字檔|*.txt",
            FileName = $"摩斯解碼_{DateTime.Now:yyyyMMdd_HHmmss}.txt",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, _model.BuildReport(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"無法寫入檔案：{error.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
