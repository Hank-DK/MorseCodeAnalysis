using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MorseCodeAnalysis.Core;

namespace MorseCodeAnalysis.App.Controls;

/// <summary>
/// 顯示頻譜圖、音量曲線與判定結果，三者共用同一條時間軸，方便對照「哪裡的聲音被解成什麼字」。
/// 滑鼠滾輪縮放、拖曳捲動、點一下頻譜圖可指定頻率。
/// </summary>
internal sealed class TimelineView : FrameworkElement
{
    private const double AxisWidth = 52, TimeAxisHeight = 20, LetterHeight = 24, KeyHeight = 10, Gap = 6;
    private const double LowFrequency = 150, HighFrequency = 2000;
    private const double MinVisibleSeconds = 2;

    private static readonly Typeface TextFace = new("Microsoft JhengHei UI");
    private static readonly Typeface LetterFace = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Brush Background = Frozen(0x12, 0x18, 0x22), Panel = Frozen(0x1A, 0x22, 0x2E), AxisText = Frozen(0xA9, 0xB4, 0xC2);
    private static readonly Brush LetterBrush = Frozen(0xF2, 0xF5, 0xF9), UncertainBrush = Frozen(0xFF, 0xB4, 0x54), PendingBrush = Frozen(0x8A, 0x97, 0xA8);
    private static readonly Brush KeyBrush = Frozen(0x4C, 0xC3, 0x8A), EnvelopeFill = Frozen(0x2B, 0x5C, 0x8F);
    private static readonly Pen EnvelopePen = FrozenPen(0x6C, 0xB6, 0xFF, 1), ThresholdPen = FrozenPen(0xFF, 0x8A, 0x5C, 1.5), GridPen = FrozenPen(0x2C, 0x37, 0x46, 1);
    private static readonly Pen MarkerPen = FrozenPen(0xFF, 0xFF, 0xFF, 1, dashed: true);
    private static readonly int[] Palette = BuildPalette();

    private TimelineData? _data;
    private double _visibleSeconds = 12;
    private double _start;
    private bool _canFollow;
    private bool _following;
    private Point? _dragFrom;
    private double _dragStart;
    private bool _dragged;

    public TimelineView()
    {
        ClipToBounds = true;
        Focusable = false;
        Cursor = Cursors.Cross;
    }

    /// <summary>使用者點選頻譜圖上的頻率。</summary>
    public event Action<double>? FrequencyPicked;

    /// <summary>可見範圍改變（供捲軸同步）。</summary>
    public event Action? ViewChanged;

    /// <summary>目前使用的頻率，畫成虛線。</summary>
    public double? MarkerFrequency { get; set; }

    public double VisibleSeconds => _visibleSeconds;
    public double ViewStart => _start;

    /// <summary>資料的起訖時間（秒）。</summary>
    public (double Start, double End) Range
    {
        get
        {
            if (_data is null) return (0, 0);
            lock (_data.Sync) return (_data.Start, _data.Duration);
        }
    }

    /// <param name="canFollow">新資料進來時是否自動捲到最後；麥克風模式使用。</param>
    public void SetData(TimelineData? data, bool canFollow)
    {
        _data = data;
        _canFollow = _following = canFollow;
        _start = 0;
        Refresh();
    }

    /// <summary>資料有更新時呼叫。</summary>
    public void Refresh()
    {
        (double start, double end) = Range;
        if (_following) _start = end - _visibleSeconds;
        _start = ClampStart(_start, start, end);
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    public void ScrollTo(double start)
    {
        (double first, double end) = Range;
        _start = ClampStart(start, first, end);
        // 使用者捲到最後就恢復自動跟隨，往回看則停止跟隨
        _following = _canFollow && _start + _visibleSeconds >= end - 0.05;
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    private double ClampStart(double value, double first, double end) => Math.Max(first, Math.Min(value, end - _visibleSeconds));

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        double plot = ActualWidth - AxisWidth;
        if (plot <= 0) return;
        (double first, double end) = Range;
        double ratio = Math.Clamp((e.GetPosition(this).X - AxisWidth) / plot, 0, 1);
        double anchor = _start + ratio * _visibleSeconds;
        double longest = Math.Max(12, end - first);
        _visibleSeconds = Math.Clamp(_visibleSeconds * Math.Pow(0.8, e.Delta / 120.0), MinVisibleSeconds, longest);
        ScrollTo(_following ? end - _visibleSeconds : anchor - ratio * _visibleSeconds);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _dragFrom = e.GetPosition(this);
        _dragStart = _start;
        _dragged = false;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragFrom is not Point from) return;
        double dx = e.GetPosition(this).X - from.X;
        if (!_dragged && Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance) return;
        _dragged = true;
        ScrollTo(_dragStart - dx / Math.Max(1, ActualWidth - AxisWidth) * _visibleSeconds);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        Point point = e.GetPosition(this);
        bool click = _dragFrom is not null && !_dragged;
        _dragFrom = null;
        ReleaseMouseCapture();
        if (click && FrequencyAt(point) is double frequency) FrequencyPicked?.Invoke(frequency);
    }

    /// <summary>頻譜圖上某一點代表的頻率；不在頻譜圖內或沒有資料時為 null。</summary>
    internal double? FrequencyAt(Point point)
    {
        Rect spectrum = SpectrumArea();
        if (_data is null || !spectrum.Contains(point)) return null;
        return HighFrequency - (point.Y - spectrum.Top) / spectrum.Height * (HighFrequency - LowFrequency);
    }

    private Rect SpectrumArea()
    {
        double available = Math.Max(0, ActualHeight - TimeAxisHeight - LetterHeight - KeyHeight - Gap * 2);
        return new Rect(AxisWidth, 0, Math.Max(0, ActualWidth - AxisWidth), available * 0.58);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Background, null, new Rect(RenderSize));
        Rect spectrum = SpectrumArea();
        if (spectrum.Width < 20 || spectrum.Height < 20) return;
        double available = spectrum.Height / 0.58;
        var letters = new Rect(AxisWidth, spectrum.Bottom + Gap, spectrum.Width, LetterHeight);
        var keys = new Rect(AxisWidth, letters.Bottom, spectrum.Width, KeyHeight);
        var level = new Rect(AxisWidth, keys.Bottom + Gap, spectrum.Width, available - spectrum.Height);
        dc.DrawRectangle(Panel, null, spectrum);
        dc.DrawRectangle(Panel, null, level);

        if (_data is { } data)
        {
            lock (data.Sync)
            {
                DrawSpectrum(dc, data, spectrum);
                DrawLetters(dc, data, letters);
                DrawLevel(dc, data, level, keys);
            }
        }
        else
        {
            FormattedText hint = Text("開啟錄音檔或開始收音後，這裡會顯示頻譜與音量", 14, AxisText, TextFace);
            dc.DrawText(hint, new Point(spectrum.Left + (spectrum.Width - hint.Width) / 2, spectrum.Top + (spectrum.Height - hint.Height) / 2));
        }
        DrawAxes(dc, spectrum, letters, level);
    }

    private double X(double seconds, Rect area) => area.Left + (seconds - _start) / _visibleSeconds * area.Width;

    private void DrawSpectrum(DrawingContext dc, TimelineData data, Rect area)
    {
        // 每欄代表的時間範圍以該次分析的中心為準
        const double half = 0.5;
        int first = Math.Max(0, (int)Math.Floor(_start / Spectrogram.SecondsPerColumn - half) - data.FirstColumn);
        int last = Math.Min(data.Columns.Count - 1, (int)Math.Ceiling((_start + _visibleSeconds) / Spectrogram.SecondsPerColumn - half) - data.FirstColumn);
        if (last <= first) return;

        // 可見範圍很長時，把相鄰的欄合併（取最大值），避免產生過大的影像
        int merge = Math.Max(1, (last - first + 1) / 1600 + 1);
        int width = (last - first + merge) / merge;
        int lowBin = (int)(LowFrequency / Spectrogram.HertzPerBin), highBin = Math.Min(Spectrogram.BinCount - 1, (int)Math.Ceiling(HighFrequency / Spectrogram.HertzPerBin));
        int height = highBin - lowBin + 1;
        var values = new byte[width * height];
        var histogram = new int[256];
        for (int x = 0; x < width; x++)
        {
            for (int c = first + x * merge; c < Math.Min(last + 1, first + (x + 1) * merge); c++)
            {
                byte[] column = data.Columns[c];
                for (int y = 0; y < height; y++) values[y * width + x] = Math.Max(values[y * width + x], column[highBin - y]);
            }
            for (int y = 0; y < height; y++) histogram[values[y * width + x]]++;
        }

        // 以可見範圍的背景雜訊當最暗、最強音當最亮，不論音量大小都看得清楚
        int dark = Percentile(histogram, values.Length, 0.4), bright = Math.Max(dark + 50, Percentile(histogram, values.Length, 0.999));
        var pixels = new int[values.Length];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = Palette[Math.Clamp((values[i] - dark) * 255 / (bright - dark), 0, 255)];
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        image.Freeze();

        double left = (data.FirstColumn + first + half) * Spectrogram.SecondsPerColumn, right = left + (double)width * merge * Spectrogram.SecondsPerColumn;
        double top = Y((highBin + 0.5) * Spectrogram.HertzPerBin, area), bottom = Y((lowBin - 0.5) * Spectrogram.HertzPerBin, area);
        dc.PushClip(new RectangleGeometry(area));
        dc.DrawImage(image, new Rect(new Point(X(left, area), top), new Point(X(right, area), bottom)));
        if (MarkerFrequency is double marker) dc.DrawLine(MarkerPen, new Point(area.Left, Y(marker, area)), new Point(area.Right, Y(marker, area)));
        dc.Pop();
    }

    private static double Y(double frequency, Rect area) => area.Top + (HighFrequency - frequency) / (HighFrequency - LowFrequency) * area.Height;

    private void DrawLevel(DrawingContext dc, TimelineData data, Rect area, Rect keys)
    {
        int first = Math.Max(0, (int)(_start / SignalTrace.SecondsPerPoint) - data.FirstPoint);
        int last = Math.Min(data.Envelope.Count, (int)((_start + _visibleSeconds) / SignalTrace.SecondsPerPoint) - data.FirstPoint + 2);
        if (last - first < 2) return;

        // 每個像素取一點，縮小顯示時取該範圍的最大值，短促的點才不會消失
        double pointsPerPixel = _visibleSeconds / SignalTrace.SecondsPerPoint / area.Width;
        int step = Math.Max(1, (int)pointsPerPixel);
        int count = (last - first + step - 1) / step;
        var envelope = new float[count];
        var threshold = new float[count];
        float peak = 0;
        for (int i = 0; i < count; i++)
        {
            for (int p = first + i * step; p < Math.Min(last, first + (i + 1) * step); p++) envelope[i] = Math.Max(envelope[i], data.Envelope[p]);
            threshold[i] = data.Threshold[first + i * step];
            peak = Math.Max(peak, envelope[i]);
        }
        if (peak <= 0) return;

        Point At(int i, float value) => new(X((data.FirstPoint + first + i * step) * SignalTrace.SecondsPerPoint, area), area.Bottom - Math.Min(1.05, value / peak) * area.Height * 0.92);

        var fill = new StreamGeometry();
        using (StreamGeometryContext g = fill.Open())
        {
            g.BeginFigure(new Point(At(0, 0).X, area.Bottom), isFilled: true, isClosed: true);
            for (int i = 0; i < count; i++) g.LineTo(At(i, envelope[i]), isStroked: true, isSmoothJoin: false);
            g.LineTo(new Point(At(count - 1, 0).X, area.Bottom), isStroked: false, isSmoothJoin: false);
        }
        fill.Freeze();
        var line = new StreamGeometry();
        using (StreamGeometryContext g = line.Open())
        {
            g.BeginFigure(At(0, threshold[0]), isFilled: false, isClosed: false);
            for (int i = 1; i < count; i++) g.LineTo(At(i, threshold[i]), isStroked: true, isSmoothJoin: false);
        }
        line.Freeze();

        dc.PushClip(new RectangleGeometry(area));
        dc.DrawGeometry(EnvelopeFill, EnvelopePen, fill);
        dc.DrawGeometry(null, ThresholdPen, line);
        dc.Pop();

        dc.PushClip(new RectangleGeometry(keys));
        for (int p = first; p < last; p++)
        {
            if (!data.KeyDown[p]) continue;
            int end = p;
            while (end < last && data.KeyDown[end]) end++;
            double left = X((data.FirstPoint + p) * SignalTrace.SecondsPerPoint, keys), right = X((data.FirstPoint + end) * SignalTrace.SecondsPerPoint, keys);
            dc.DrawRectangle(KeyBrush, null, new Rect(left, keys.Top + 2, Math.Max(1, right - left), keys.Height - 4));
            p = end;
        }
        dc.Pop();
    }

    private void DrawLetters(DrawingContext dc, TimelineData data, Rect area)
    {
        dc.PushClip(new RectangleGeometry(area));
        double occupied = double.NegativeInfinity;
        // 已確定的字元依時間排列，用二分搜尋找到可見範圍的開頭
        int low = 0, high = data.Characters.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (data.Characters[middle].EndSeconds < _start) low = middle + 1; else high = middle;
        }
        for (int i = low; i < data.Characters.Count && data.Characters[i].StartSeconds <= _start + _visibleSeconds; i++)
            Draw(data.Characters[i], data.Characters[i].IsUncertain ? UncertainBrush : LetterBrush);
        foreach (DecodedCharacter c in data.Pending) Draw(c, PendingBrush);
        dc.Pop();

        void Draw(DecodedCharacter c, Brush brush)
        {
            FormattedText text = Text(c.Text, 16, brush, LetterFace);
            double x = X((c.StartSeconds + c.EndSeconds) / 2, area) - text.Width / 2;
            if (x < occupied + 1) return; // 縮得太小時略過擠在一起的字
            dc.DrawText(text, new Point(x, area.Top + (area.Height - text.Height) / 2));
            occupied = x + text.Width;
        }
    }

    private void DrawAxes(DrawingContext dc, Rect spectrum, Rect letters, Rect level)
    {
        for (int f = 500; f <= 1500; f += 500)
        {
            double y = Y(f, spectrum);
            DrawRight(dc, $"{f} Hz", y);
            dc.DrawLine(GridPen, new Point(spectrum.Left - 4, y), new Point(spectrum.Left, y));
        }
        DrawRight(dc, "文字", letters.Top + letters.Height / 2);
        DrawRight(dc, "音量", level.Top + level.Height / 2);

        double[] steps = [0.5, 1, 2, 5, 10, 30, 60, 120, 300, 600, 1800];
        double step = steps.FirstOrDefault(s => s / _visibleSeconds * spectrum.Width >= 70, 3600);
        for (double t = Math.Ceiling(Math.Max(0, _start) / step) * step; t <= _start + _visibleSeconds; t += step)
        {
            double x = X(t, level);
            dc.DrawLine(GridPen, new Point(x, level.Bottom), new Point(x, level.Bottom + 4));
            var time = TimeSpan.FromSeconds(t);
            string label = step < 1 ? $"{(int)time.TotalMinutes}:{time.Seconds:00}.{time.Milliseconds / 100}" : $"{(int)time.TotalMinutes}:{time.Seconds:00}";
            FormattedText text = Text(label, 11, AxisText, TextFace);
            if (x + text.Width / 2 < level.Right) dc.DrawText(text, new Point(x - text.Width / 2, level.Bottom + 3));
        }
    }

    private void DrawRight(DrawingContext dc, string label, double y)
    {
        FormattedText text = Text(label, 11, AxisText, TextFace);
        dc.DrawText(text, new Point(AxisWidth - 8 - text.Width, y - text.Height / 2));
    }

    private FormattedText Text(string text, double size, Brush brush, Typeface face) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static int Percentile(int[] histogram, int total, double fraction)
    {
        long target = (long)(total * fraction), sum = 0;
        for (int i = 0; i < histogram.Length; i++) if ((sum += histogram[i]) > target) return i;
        return histogram.Length - 1;
    }

    private static int[] BuildPalette()
    {
        (double At, int R, int G, int B)[] stops = [(0, 18, 24, 34), (0.3, 24, 58, 104), (0.55, 20, 128, 138), (0.8, 122, 209, 81), (1, 253, 231, 37)];
        var palette = new int[256];
        for (int i = 0; i < 256; i++)
        {
            double v = i / 255.0;
            int s = 0;
            while (s < stops.Length - 2 && v > stops[s + 1].At) s++;
            double f = (v - stops[s].At) / (stops[s + 1].At - stops[s].At);
            int Mix(int a, int b) => (int)(a + (b - a) * f);
            palette[i] = Mix(stops[s].R, stops[s + 1].R) << 16 | Mix(stops[s].G, stops[s + 1].G) << 8 | Mix(stops[s].B, stops[s + 1].B);
        }
        return palette;
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(byte r, byte g, byte b, double width, bool dashed = false)
    {
        var pen = new Pen(Frozen(r, g, b), width);
        if (dashed) pen.DashStyle = new DashStyle([4, 4], 0);
        pen.Freeze();
        return pen;
    }
}
