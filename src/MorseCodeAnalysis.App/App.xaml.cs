using System.IO;
using System.Windows;

namespace MorseCodeAnalysis.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        // 可將錄音檔拖到程式圖示上，或用「開啟檔案」指定本程式
        if (e.Args.Length > 0 && File.Exists(e.Args[0])) window.OpenFile(e.Args[0]);
    }
}
