using Microsoft.Maui.Controls.Shapes;
using PaperLens.App.Services;
using PaperLens.App.Views;
using PaperLens.Core.Models;
using PaperLens.Core.Services.Netdisk;
using TaskStatus = PaperLens.Core.Models.TaskStatus;
using Path = System.IO.Path;

namespace PaperLens.App;

/// <summary>主窗口：Claude Desktop 风格浅米色分组侧栏 + 暖米色内容区 + 底部状态栏（工作区、同步状态、版本）。</summary>
public sealed class MainPage : ContentPage, IAppHost
{
    private static readonly (string Group, (string Key, string Title)[] Items)[] NavGroups =
    {
        ("分析", new[]
        {
            ("single", "单篇分析"),
            ("compare", "多篇对比"),
            ("results", "结果中心"),
            ("notes", "笔记")
        }),
        ("资料", new[]
        {
            ("library", "论文库")
        }),
        ("系统", new[]
        {
            ("tasks", "任务中心"),
            ("config", "模型配置"),
            ("settings", "设置")
        })
    };

    private readonly AppServices _services;
    private readonly Dictionary<string, BaseView> _views = new();
    private readonly Dictionary<string, (Border Box, Label Label)> _nav = new();
    private readonly Dictionary<string, TaskStatus> _lastStatuses = new();
    private readonly ContentView _hostView = new();
    private readonly Label _statusLabel;
    private readonly Label _dataLabel;
    private readonly Label _syncLabel;
    private readonly BoxView _syncDot;
    private readonly Label _wsTitle;
    private readonly Label _wsPath;
    private readonly Label _updateHint;
    private string _current = "";

    public AppServices S => _services;
    public string CurrentKey => _current;

    public MainPage(AppServices services)
    {
        _services = services;
        BackgroundColor = Ui.Bg;
        NavigationPage.SetHasNavigationBar(this, false);

        // ---------------- 左侧栏品牌
        var brand = new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                new Label { Text = "PaperLens", FontSize = 27, FontFamily = Ui.SerifFont, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink },
                new BoxView { HeightRequest = 3, WidthRequest = 34, Color = Ui.Accent, HorizontalOptions = LayoutOptions.Start, Margin = new Thickness(0, 6, 0, 6) },
                new Label { Text = "论文精读工作台 · 本地优先", FontSize = 12, TextColor = Ui.SidebarMuted }
            }
        };

        // ---------------- 分组导航
        var navStack = new VerticalStackLayout { Spacing = 2 };
        foreach (var (group, items) in NavGroups)
        {
            navStack.Add(new Label
            {
                Text = group, FontSize = 11.5, FontAttributes = FontAttributes.Bold, TextColor = Ui.Placeholder,
                Margin = new Thickness(12, 14, 0, 4)
            });
            foreach (var (key, title) in items)
                navStack.Add(MakeNavItem(key, title));
        }

        // ---------------- 侧栏底部：工作区入口 + 同步状态 + 版本
        _wsTitle = new Label { Text = "工作区", FontSize = 12.5, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink, LineBreakMode = LineBreakMode.TailTruncation };
        _wsPath = new Label { Text = _services.Paths.Root, FontSize = 11, TextColor = Ui.SidebarMuted, LineBreakMode = LineBreakMode.MiddleTruncation };
        var wsBox = new Border
        {
            BackgroundColor = Color.FromArgb("#E7E4DB"),
            Stroke = Colors.Transparent,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(11, 8),
            Content = new VerticalStackLayout
            {
                Spacing = 1,
                Children =
                {
                    new Label { Text = "当前工作区 · 点击管理", FontSize = 10.5, TextColor = Ui.SidebarMuted },
                    _wsTitle,
                    _wsPath
                }
            }
        };
        var wsTap = new TapGestureRecognizer();
        wsTap.Tapped += (_, _) => Navigate("settings");
        wsBox.GestureRecognizers.Add(wsTap);

        _syncDot = new BoxView { WidthRequest = 8, HeightRequest = 8, CornerRadius = 4, Color = Ui.Placeholder, VerticalOptions = LayoutOptions.Center };
        _syncLabel = new Label { Text = "网盘同步未启用", FontSize = 11.5, TextColor = Ui.SidebarMuted, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation };
        var syncRow = new HorizontalStackLayout
        {
            Spacing = 7,
            Padding = new Thickness(4, 2),
            Children = { _syncDot, _syncLabel }
        };
        var syncTap = new TapGestureRecognizer();
        syncTap.Tapped += (_, _) => Navigate("settings");
        syncRow.GestureRecognizers.Add(syncTap);

        _updateHint = new Label { Text = "", FontSize = 11, TextColor = Ui.AccentDark, IsVisible = false, LineBreakMode = LineBreakMode.WordWrap };
        var updateTap = new TapGestureRecognizer();
        updateTap.Tapped += (_, _) => Navigate("settings");
        _updateHint.GestureRecognizers.Add(updateTap);

        var sideBottom = new VerticalStackLayout
        {
            Spacing = 7,
            Children =
            {
                new BoxView { HeightRequest = 1, Color = Ui.SidebarLine, Margin = new Thickness(0, 0, 0, 4) },
                wsBox,
                syncRow,
                _updateHint,
                new Label { Text = $"v{PaperLens.Core.Services.AppPaths.AppVersion} · .NET MAUI / Windows", FontSize = 10.5, TextColor = Ui.Placeholder }
            }
        };

        var sidebar = new Grid
        {
            BackgroundColor = Ui.Sidebar,
            Padding = new Thickness(16, 22, 14, 14),
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            }
        };
        sidebar.Add(brand, 0, 0);
        sidebar.Add(new ScrollView { Orientation = ScrollOrientation.Vertical, Content = navStack, Margin = new Thickness(0, 4, 0, 8) }, 0, 1);
        sidebar.Add(sideBottom, 0, 2);

        // ---------------- 右侧内容
        _hostView.BackgroundColor = Ui.Bg;
        var contentArea = new Grid
        {
            BackgroundColor = Ui.Bg,
            Padding = new Thickness(28, 22, 28, 12)
        };
        contentArea.Add(_hostView);

        // ---------------- 状态栏
        _statusLabel = new Label { Text = "就绪", FontSize = 12, TextColor = Ui.Muted, LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center };
        _dataLabel = new Label { Text = "工作区：" + _services.Paths.Root, FontSize = 11.5, TextColor = Ui.Placeholder, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.End, LineBreakMode = LineBreakMode.TailTruncation };
        var statusBar = new Grid
        {
            BackgroundColor = Ui.Bg,
            Padding = new Thickness(28, 7, 28, 8),
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 16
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
                new ColumnDefinition(new GridLength(236)),
                new ColumnDefinition(new GridLength(1)),
                new ColumnDefinition(GridLength.Star)
            }
        };
        root.Add(sidebar, 0, 0);
        root.Add(new BoxView { Color = Ui.SidebarLine, WidthRequest = 1 }, 1, 0);
        root.Add(right, 2, 0);
        Content = root;

        // ---------------- 视图实例
        _views["config"] = new ModelConfigView(this);
        _views["library"] = new LibraryView(this);
        _views["single"] = new SingleAnalysisView(this);
        _views["compare"] = new CompareView(this);
        _views["tasks"] = new TasksView(this);
        _views["results"] = new ResultsView(this);
        _views["notes"] = new NotesView(this);
        _views["settings"] = new SettingsView(this);

        _services.Tasks.Changed += () => MainThread.BeginInvokeOnMainThread(OnTasksChanged);
        _services.Sync.StatusChanged += snap => MainThread.BeginInvokeOnMainThread(() => UpdateSyncUi(snap));
        _services.Updates.StateChanged += () => MainThread.BeginInvokeOnMainThread(RefreshUpdateHint);

        UpdateWorkspaceLabel();
        UpdateSyncUi(_services.Sync.GetSnapshot());

        Loaded += (_, _) =>
        {
            var cfg = _services.Config.Load();
            if (cfg.Model.IsMock)
                ShowStatus("就绪 · 当前为离线演示模式（mock://demo），分析结果仅用于演示；可在“模型配置”中接入真实模型。");
            else
                ShowStatus($"就绪 · 模型：{cfg.Model.Model}（{cfg.Model.EndpointHost}）");
            Navigate("config");
            try { _services.Updates.TriggerStartupCheck(); }
            catch (Exception ex) { _services.Log.Warn("启动更新检查触发失败：" + ex.Message); }
        };
    }

    private View MakeNavItem(string key, string title)
    {
        var label = new Label { Text = title, FontSize = 14, TextColor = Ui.SidebarMuted, VerticalOptions = LayoutOptions.Center };
        var box = new Border
        {
            BackgroundColor = Colors.Transparent,
            Stroke = Colors.Transparent,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 9 },
            Padding = new Thickness(12, 10),
            Content = label
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => Navigate(key);
        box.GestureRecognizers.Add(tap);
        _nav[key] = (box, label);
        return box;
    }

    private void UpdateWorkspaceLabel()
    {
        try
        {
            var root = _services.Paths.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(root);
            _wsTitle.Text = string.IsNullOrWhiteSpace(name) ? root : name;
            _wsPath.Text = root;
            _dataLabel.Text = "工作区：" + _services.Paths.Root;
        }
        catch { /* 展示失败忽略 */ }
    }

    private void UpdateSyncUi(SyncStatusSnapshot snap)
    {
        try
        {
            string text;
            Color color;
            if (snap.IsSyncing)
            {
                text = $"同步中… {snap.Percent:0}%";
                color = Ui.Accent;
            }
            else if (!snap.Enabled)
            {
                text = "网盘同步未启用";
                color = Ui.Placeholder;
            }
            else if (snap.NeedsReauthorize)
            {
                text = "网盘需重新授权";
                color = Ui.Danger;
            }
            else if (snap.IsOffline)
            {
                text = "网络不可用，待同步 " + snap.PendingCount + " 项";
                color = Ui.Warn;
            }
            else if (snap.PendingCount > 0)
            {
                text = $"待同步 {snap.PendingCount} 项";
                color = Ui.Warn;
            }
            else if (snap.LastSyncAt is not null)
            {
                text = $"已同步 · {snap.LastSyncAt:MM-dd HH:mm}";
                color = Ui.Ok;
            }
            else
            {
                text = "已启用 · 尚未同步";
                color = Ui.SidebarMuted;
            }
            _syncLabel.Text = text;
            _syncLabel.TextColor = color == Ui.Placeholder ? Ui.SidebarMuted : color;
            _syncDot.Color = color;
        }
        catch (Exception ex)
        {
            _services.Log.Warn("刷新同步状态显示失败：" + ex.Message);
        }
    }

    private void RefreshUpdateHint()
    {
        try
        {
            var r = _services.Updates.LastResult;
            if (r is not null && r.Available)
            {
                _updateHint.Text = $"发现新版本 v{r.LatestVersion} · 点击前往设置更新";
                _updateHint.IsVisible = true;
            }
            else
            {
                _updateHint.IsVisible = false;
            }
        }
        catch { /* 忽略 */ }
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
            box.BackgroundColor = selected ? Ui.SidebarSelected : Colors.Transparent;
            label.TextColor = selected ? Ui.AccentDark : Ui.SidebarMuted;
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
                    {
                        ShowStatus($"任务完成：{t.Title} → 结果已保存到“结果中心”");
                        TrySyncAfterAnalysis();
                    }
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

    private void TrySyncAfterAnalysis()
    {
        try
        {
            var cfg = _services.Config.Load();
            if (!cfg.Sync.Enabled || !cfg.Sync.AutoSync || !cfg.Sync.SyncAfterAnalysis) return;
            _ = Task.Run(async () =>
            {
                try { await _services.Sync.TryAutoSyncAsync(afterAnalysis: true).ConfigureAwait(false); }
                catch (Exception ex) { _services.Log.Warn("分析后自动同步失败：" + ex.Message); }
            });
        }
        catch (Exception ex)
        {
            _services.Log.Warn("读取同步配置失败（分析后同步）：" + ex.Message);
        }
    }
}
