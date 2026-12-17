using Microsoft.UI.Xaml;

namespace PaperLens.App.WinUI;

/// <summary>WinUI 3 宿主入口：由 MauiWinUIApplication 创建并启动 MAUI 应用。</summary>
public partial class App : MauiWinUIApplication
{
    public App()
    {
        this.InitializeComponent();
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
