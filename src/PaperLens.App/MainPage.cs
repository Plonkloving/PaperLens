using Microsoft.Maui.Controls.Shapes;
using PaperLens.App.Services;
using PaperLens.App.Views;
using PaperLens.Core.Models;
using TaskStatus = PaperLens.Core.Models.TaskStatus;

namespace PaperLens.App;

/// <summary>主窗口：深色左侧导航 + 浅色内容区 + 底部状态栏。</summary>
public sealed class MainPage : ContentPage, IAppHost
{
    private static readonly (string Key, string Title)[] NavItems =
    {
        ("config", "模型配置"),
        ("library", "论文库"),
        ("single", "单篇分析"),
        ("compare", "多篇对比"),
        ("tasks", "任务中心"),
        ("results", "结果中心"),
        ("settings", "设置")
    };

    private readonly AppServices _services;
    private readonly Dictionary<string, BaseView> _views = new();
    private readonly Dictionary<string, (Border Box, Label Label)> _nav = new();
    private readonly Dictionary<string, TaskStatus> _lastStatuses = new();
    private readonly ContentView _hostView = new();
    private readonly Label _statusLabel;
    private readonly Label _dataLabel;
    private string _current = "";

    public AppServices S => _services;

    public MainPage(AppServices services)
    {
        _services = services;
        BackgroundColor = Ui.Bg;
        NavigationPage.SetHasNavigationBar(this, false);

        // ---------------- 左侧导航
        var brandLine = new BoxView { HeightRequest = 3, WidthRequest = 42, Color = Color.FromArgb("#00A38F"), HorizontalOptions = LayoutOptions.Start, Margin = new Thickness(0, 6, 0, 8) };
        var brand = new VerticalStackLayout
        {
            Spacing = 3,
            Children =
            {
                new Label { Text = "PaperLens", FontSize = 26, FontAttributes = FontAttributes.Bold, TextColor = Colors.White },
                new Label { Text = "论文精读工作台", FontSize = 14, TextColor = Color.FromArgb("#CFE0EC") },
                brandLine,
                new Label
                {
                    Text = "把双时相遥感论文的分析流程沉淀为可独立运行的本地桌面系统。",
                    FontSize = 11.5, TextColor = Ui.SidebarMuted, LineBreakMode = LineBreakMode.WordWrap, Margin = new Thickness(0, 0, 0, 6)
                }
            }
        };

        var navStack = new VerticalStackLayout { Spacing = 4, Margin = new Thickness(0, 14, 0, 0) };
        foreach (var (key, title) in NavItems)
            navStack.Add(MakeNavItem(key, title));

        var sideBottom = new VerticalStackLayout
        {
            Spacing = 3,
            Children =
            {
                new BoxView { HeightRequest = 1, Color = Color.FromArgb("#27455F"), Margin = new Thickness(0, 0, 0, 8) },
                new Label { Text = "本地优先 · 数据仅存本机", FontSize = 11, TextColor = Ui.SidebarMuted },
                new Label { Text = $"v{PaperLens.Core.Services.AppPaths.AppVersion} · .NET MAUI / Windows", FontSize = 11, TextColor = Color.FromArgb("#7F9AB1") }
            }
        };

        var sidebar = new Grid
        {
            BackgroundColor = Ui.Sidebar,
            Padding = new Thickness(18, 24, 18, 16),
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            }
        };
        sidebar.Add(brand, 0, 0);
        sidebar.Add(navStack, 0, 1);
        sidebar.Add(sideBottom, 0, 2);

        // ---------------- 右侧内容
        _hostView.BackgroundColor = Ui.Bg;
        var contentArea = new Grid
        {
            BackgroundColor = Ui.Bg,
            Padding = new Thickness(30, 24, 30, 14)
        };
        contentArea.Add(_hostView);

        // ---------------- 状态栏
        _statusLabel = new Label { Text = "就绪", FontSize = 12, TextColor = Ui.Muted, LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center };
        _dataLabel = new Label { Text = "数据目录：" + _services.Paths.Root, FontSize = 11.5, TextColor = Color.FromArgb("#7B8B99"), VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.End };
        var statusBar = new Grid
        {
            BackgroundColor = Colors.White,
            Padding = new Thickness(30, 8, 30, 8),
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            }
        };
        statusBar.Add(_statusLabel, 0, 0);
        statusBar.Add(_dataLabel, 1, 0);
        var statusLine = new BoxView { HeightRequest = 1, Color = Ui.Line };

        var right = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto)
            }
        };
        right.Add(contentArea, 0, 0);
        right.Add(statusLine, 0, 1);
        right.Add(statusBar, 0, 2);

        var root = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(228)),
                new ColumnDefinition(GridLength.Star)
            }
        };
        root.Add(sidebar, 0, 0);
        root.Add(right, 1, 0);
        Content = root;

        // ---------------- 视图实例
        _views["config"] = new ModelConfigView(this);
        _views["library"] = new LibraryView(this);
        _views["single"] = new SingleAnalysisView(this);
        _views["compare"] = new CompareView(this);
        _views["tasks"] = new TasksView(this);
        _views["results"] = new ResultsView(this);
        _views["settings"] = new SettingsView(this);

        _services.Tasks.Changed += () => MainThread.BeginInvokeOnMainThread(OnTasksChanged);
        Loaded += (_, _) =>
        {
            var cfg = _services.Config.Load();
            if (cfg.Model.IsMock)
                ShowStatus("就绪 · 当前为离线演示模式（mock://demo），分析结果仅用于演示；可在“模型配置”中接入真实模型。");
            else
                ShowStatus($"就绪 · 模型：{cfg.Model.Model}（{cfg.Model.EndpointHost}）");
            Navigate("config");
        };
    }

    private View MakeNavItem(string key, string title)
    {
        var label = new Label { Text = title, FontSize = 14.5, TextColor = Ui.SidebarMuted, VerticalOptions = LayoutOptions.Center };
        var box = new Border
        {
            BackgroundColor = Colors.Transparent,
            Stroke = Colors.Transparent,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(14, 10),
            Content = label
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => Navigate(key);
        box.GestureRecognizers.Add(tap);
        _nav[key] = (box, label);
        return box;
    }

    // ------------------------------------------------------------ 导航与状态

    public void Navigate(string key)
    {
        if (!_views.TryGetValue(key, out var view)) return;
        _current = key;
        _hostView.Content = view;
        foreach (var (k, (box, label)) in _nav)
        {
            var selected = k == key;
            box.BackgroundColor = selected ? Ui.Accent : Colors.Transparent;
            label.TextColor = selected ? Colors.White : Ui.SidebarMuted;
            label.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
        }
        try { view.OnActivated(); }
        catch (Exception ex) { ShowStatus("刷新页面失败：" + ex.Message, true); }
    }

    public void ShowStatus(string message, bool error = false)
    {
        _statusLabel.Text = $"{DateTime.Now:HH:mm:ss}  {message}";
        _statusLabel.TextColor = error ? Ui.Danger : Ui.Muted;
    }

    public Task<bool> ConfirmAsync(string title, string message, string accept = "确定", string cancel = "取消")
    {
        return MainThread.InvokeOnMainThreadAsync(() => DisplayAlert(title, message, accept, cancel));
    }

    public Task AlertAsync(string title, string message)
    {
        return MainThread.InvokeOnMainThreadAsync(() => DisplayAlert(title, message, "知道了"));
    }

    public void OpenResult(string resultId)
    {
        if (_views.TryGetValue("results", out var v) && v is ResultsView rv)
            rv.PendingSelectId = resultId;
        Navigate("results");
    }

    public void StartSingleAnalysis(string paperId)
    {
        if (_views.TryGetValue("single", out var v) && v is SingleAnalysisView sv)
            sv.PendingPaperId = paperId;
        Navigate("single");
    }

    // ------------------------------------------------------------ 任务事件

    private void OnTasksChanged()
    {
        try
        {
            var snapshot = _services.Tasks.Snapshot();
            var active = snapshot.Count(t => t.Status is TaskStatus.Queued or TaskStatus.Running);
            if (_nav.TryGetValue("tasks", out var nav))
                nav.Label.Text = active > 0 ? $"任务中心（{active}）" : "任务中心";

            foreach (var t in snapshot)
            {
                if (_lastStatuses.TryGetValue(t.Id, out var prev) && prev != t.Status)
                {
                    if (t.Status == TaskStatus.Succeeded && prev == TaskStatus.Running)
                        ShowStatus($"任务完成：{t.Title} → 结果已保存到“结果中心”");
                    else if (t.Status == TaskStatus.Failed && prev == TaskStatus.Running)
                        ShowStatus($"任务失败：{t.Title} —— {t.Error}", true);
                    else if (t.Status == TaskStatus.Canceled && prev == TaskStatus.Running)
                        ShowStatus($"任务已取消：{t.Title}", true);
                    else if (t.Status == TaskStatus.Queued && prev is TaskStatus.Failed or TaskStatus.Canceled)
                        ShowStatus($"任务重新排队：{t.Title}");
                }
                _lastStatuses[t.Id] = t.Status;
            }

            if (_views.TryGetValue("tasks", out var view) && view is TasksView tasksView)
                tasksView.RefreshFromService();
        }
        catch (Exception ex)
        {
            _services.Log.Warn("任务状态刷新异常：" + ex.Message);
        }
    }
}
