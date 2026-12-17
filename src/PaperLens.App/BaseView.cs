using PaperLens.App.Services;

namespace PaperLens.App;

/// <summary>主窗口需要向各功能视图暴露的宿主能力。</summary>
public interface IAppHost
{
    AppServices S { get; }
    void Navigate(string key);
    void ShowStatus(string message, bool error = false);
    Task<bool> ConfirmAsync(string title, string message, string accept = "确定", string cancel = "取消");
    Task AlertAsync(string title, string message);
    void OpenResult(string resultId);
    void StartSingleAnalysis(string paperId);
}

/// <summary>功能视图基类：所有视图均为纯 C# 构建的 ContentView，由主窗口左侧导航切换。</summary>
public abstract class BaseView : ContentView
{
    protected IAppHost Host { get; }
    protected AppServices S => Host.S;

    protected BaseView(IAppHost host)
    {
        Host = host;
    }

    /// <summary>切换进入本视图时调用（用于刷新数据）。</summary>
    public virtual void OnActivated() { }

    protected static View Header(string title, string subtitle)
    {
        return new VerticalStackLayout
        {
            Spacing = 5,
            Children =
            {
                Ui.Title(title),
                Ui.Sub(subtitle)
            }
        };
    }
}
