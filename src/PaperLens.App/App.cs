using PaperLens.App.Services;
using PaperLens.Core.Services;

namespace PaperLens.App;

public sealed class App : Application
{
    private readonly AppServices _services;

    public App(AppServices services)
    {
        _services = services;
        UserAppTheme = AppTheme.Light;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new MainPage(_services))
        {
            Title = AppPaths.AppName,
            Width = 1340,
            Height = 880,
            MinimumWidth = 1120,
            MinimumHeight = 720
        };
        window.Destroying += (_, _) =>
        {
            try
            {
                _services.Log.Info("应用窗口关闭，正在停止后台任务…");
                _services.Tasks.Dispose();
            }
            catch { /* 退出阶段忽略异常 */ }
        };
        return window;
    }
}
