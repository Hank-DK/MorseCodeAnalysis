using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MorseCodeAnalysis.App;
using MorseCodeAnalysis.App.Controls;
using MorseCodeAnalysis.Core;

namespace MorseCodeAnalysis.Tests;

public class UserInterfaceTests
{
    [Fact]
    public void ClickingBrightLineOnSpectrum_PicksItsFrequency() => OnUiThread(() =>
    {
        var view = new TimelineView();
        view.Measure(new Size(900, 400));
        view.Arrange(new Rect(0, 0, 900, 400));
        Assert.Null(view.FrequencyAt(new Point(400, 100)));

        var decoder = new MorseStreamDecoder(8000);
        decoder.AddSamples(MorseSignalGenerator.Generate("CQ CQ CQ", new SignalOptions { Frequency = 900, SnrDb = 20 }));
        var data = new TimelineData();
        data.Update(decoder, decoder.Process(finish: true));
        view.SetData(data, canFollow: false);
        view.UpdateLayout();

        // 找出畫面上最亮的一列（摩斯音的亮線），點選該處應得到 900 Hz
        var image = new RenderTargetBitmap(900, 400, 96, 96, PixelFormats.Pbgra32);
        image.Render(view);
        var pixels = new byte[900 * 400 * 4];
        image.CopyPixels(pixels, 900 * 4, 0);
        int brightest = Enumerable.Range(0, 150).MaxBy(y => Enumerable.Range(60, 500).Sum(x => pixels[(y * 900 + x) * 4 + 1]));
        Assert.InRange(view.FrequencyAt(new Point(400, brightest))!.Value, 870, 930);
        Assert.Null(view.FrequencyAt(new Point(10, brightest)));   // 左側座標軸
        Assert.Null(view.FrequencyAt(new Point(400, 380)));        // 音量曲線
    });

    [Fact]
    public void PickingFrequency_SwitchesToManualAndStaysInRange() => OnUiThread(() =>
    {
        var model = new MainViewModel();
        model.PickFrequency(812.4);
        Assert.False(model.AutoFrequency);
        Assert.Equal(812, model.Settings.FixedFrequency);
        model.PickFrequency(5000);
        Assert.Equal(MainViewModel.MaxFrequency, model.Settings.FixedFrequency);
        model.AutoFrequency = true;
        Assert.Null(model.Settings.FixedFrequency);
        model.Shutdown();
    });

    [Fact]
    public void Report_ContainsTextCodeAndExplanation() => OnUiThread(() =>
    {
        var model = new MainViewModel();
        model.Characters.Add(new DecodedCharacter("A", ".-", 0, 1, 20, 700, true, false));
        model.Characters.Add(new DecodedCharacter(MorseCodeTable.Unknown, ".-.-.-.-", 2, 3, 20, 700, true, true));
        string report = model.BuildReport();
        Assert.Contains($"A {MorseCodeTable.Unknown}", report);
        Assert.Contains(".- / .-.-.-.-", report);
        Assert.Contains("無法辨識", report);
        model.Shutdown();
    });

    private static void OnUiThread(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception e) { error = e; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
