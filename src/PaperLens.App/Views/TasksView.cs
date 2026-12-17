using Microsoft.Maui.Controls.Shapes;
using PaperLens.Core.Models;
using TaskStatus = PaperLens.Core.Models.TaskStatus;

namespace PaperLens.App.Views;

/// <summary>任务中心：实时展示队列中/执行中/已完成/失败任务，支持失败重试、取消与跳转结果。</summary>
public sealed class TasksView : BaseView
{
    private sealed class TaskRow
    {
        public string Id = "";
        public Border Container = null!;
        public Border PillBox = null!;
        public Label PillLabel = null!;
        public Label TitleLabel = null!;
        public Label MetaLabel = null!;
        public ProgressBar Bar = null!;
        public Label StepLabel = null!;
        public Label ErrorLabel = null!;
        public Button RetryBtn = null!;
        public Button CancelBtn = null!;
        public Button ResultBtn = null!;
        public string? ResultId;
    }

    private readonly Label _summaryLabel = Ui.Body("", 13.5, Ui.InkSoft, bold: true);
    private readonly VerticalStackLayout _listHost = new() { Spacing = 10 };
    private readonly Dictionary<string, TaskRow> _rows = new();
    private List<string> _order = new();

    public TasksView(IAppHost host) : base(host)
    {
        var summaryCard = Ui.SoftCard(new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 14,
            Children =
            {
                new Label { Text = "队列概览", FontSize = 13, FontAttributes = FontAttributes.Bold, TextColor = Ui.InkSoft, VerticalOptions = LayoutOptions.Center },
                _summaryLabel
            }
        }, Color.FromArgb("#EAF0F4"), new Thickness(16, 10));
        Grid.SetColumn(_summaryLabel, 1);

        var scroll = new ScrollView
        {
            Orientation = ScrollOrientation.Vertical,
            Content = new VerticalStackLayout { Padding = new Thickness(0, 2, 6, 8), Children = { _listHost } }
        };

        var root = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            },
            RowSpacing = 12
        };
        var header = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                Header("任务中心", "分析任务在后台串行执行，进度、状态与错误信息实时更新并持久化到 tasks.json；失败或取消的任务可重试，任务完成后可直接跳转到结果。"),
                summaryCard,
                Ui.Caption("任务串行执行：前一个任务完成后自动开始下一个。若应用异常退出，正在执行的任务会被标记为“失败（被中断）”，可点击“重试”继续；仍处于“排队中”的任务会在下次启动时自动恢复。")
            }
        };
        root.Add(header, 0, 0);
        root.Add(scroll, 0, 2);
        Content = root;
    }

    public override void OnActivated()
    {
        RefreshFromService();
    }

    /// <summary>由主窗口在主线程调用：按最新快照更新行（顺序不变时原地刷新，避免重建导致按钮点击丢失）。</summary>
    public void RefreshFromService()
    {
        try
        {
            var snapshot = S.Tasks.Snapshot();
            var q = snapshot.Count(t => t.Status == TaskStatus.Queued);
            var r = snapshot.Count(t => t.Status == TaskStatus.Running);
            var s = snapshot.Count(t => t.Status == TaskStatus.Succeeded);
            var f = snapshot.Count(t => t.Status == TaskStatus.Failed);
            var c = snapshot.Count(t => t.Status == TaskStatus.Canceled);
            _summaryLabel.Text = $"排队 {q} · 执行中 {r} · 已完成 {s} · 失败 {f} · 已取消 {c} · 共 {snapshot.Count} 个任务";

            var ids = snapshot.Select(t => t.Id).ToList();
            var sameOrder = ids.Count == _order.Count && ids.SequenceEqual(_order);
            if (!sameOrder)
            {
                _order = ids;
                _rows.Clear();
                _listHost.Children.Clear();
                if (snapshot.Count == 0)
                {
                    _listHost.Children.Add(Ui.Card(new VerticalStackLayout
                    {
                        Spacing = 8,
                        Children =
                        {
                            Ui.H3("暂无任务"),
                            Ui.Sub("到“单篇分析”或“多篇对比”提交任务后，这里会实时显示排队、执行进度、耗时与错误信息。")
                        }
                    }));
                    return;
                }
                foreach (var t in snapshot)
                {
                    var row = BuildRow(t.Id);
                    _rows[t.Id] = row;
                    _listHost.Children.Add(row.Container);
                }
            }
            foreach (var t in snapshot)
                if (_rows.TryGetValue(t.Id, out var row)) UpdateRow(row, t);
        }
        catch (Exception ex)
        {
            _summaryLabel.Text = "刷新任务列表失败：" + ex.Message;
        }
    }

    private TaskRow BuildRow(string id)
    {
        var title = new Label { FontSize = 14, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink, LineBreakMode = LineBreakMode.WordWrap };
        var pillLabel = new Label { Text = "", FontSize = 11.5, FontAttributes = FontAttributes.Bold, TextColor = Ui.Muted };
        var pillBox = new Border
        {
            BackgroundColor = Color.FromArgb("#ECEFF1"), Stroke = Colors.Transparent, StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 11 }, Padding = new Thickness(9, 3),
            VerticalOptions = LayoutOptions.Start, HorizontalOptions = LayoutOptions.Start, Content = pillLabel
        };
        var head = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 8
        };
        head.Add(pillBox, 0, 0);
        head.Add(title, 1, 0);

        var meta = Ui.Caption("");
        var bar = new ProgressBar { Progress = 0, HeightRequest = 8, BackgroundColor = Color.FromArgb("#E3E9EE"), ProgressColor = Ui.Accent };
        var step = Ui.Caption("");
        var error = new Label { FontSize = 12.5, TextColor = Ui.Danger, LineBreakMode = LineBreakMode.WordWrap, IsVisible = false };

        var retryBtn = Ui.Small(Ui.Secondary("重试"));
        var cancelBtn = Ui.Small(Ui.Ghost("取消任务"));
        var resultBtn = Ui.Small(Ui.Primary("查看结果"));
        retryBtn.Clicked += (_, _) =>
        {
            try
            {
                if (S.Tasks.Retry(id)) Host.ShowStatus("任务已重新加入队列");
            }
            catch (Exception ex) { Host.ShowStatus("重试失败：" + ex.Message, true); }
        };
        cancelBtn.Clicked += (_, _) =>
        {
            try
            {
                if (!S.Tasks.Cancel(id)) return;
                var cur = S.Tasks.Get(id);
                if (cur is not null && cur.Status == TaskStatus.Running)
                    Host.ShowStatus("正在取消任务…（当前模型请求结束后生效）");
                else
                    Host.ShowStatus("任务已取消");
            }
            catch (Exception ex) { Host.ShowStatus("取消失败：" + ex.Message, true); }
        };
        resultBtn.Clicked += (_, _) =>
        {
            var cur = S.Tasks.Get(id);
            if (!string.IsNullOrEmpty(cur?.ResultId)) Host.OpenResult(cur!.ResultId!);
        };

        var buttons = new HorizontalStackLayout { Spacing = 8, Children = { retryBtn, cancelBtn, resultBtn } };

        var stack = new VerticalStackLayout
        {
            Spacing = 7,
            Children = { head, meta, bar, step, error, buttons }
        };
        var container = Ui.Card(stack, new Thickness(16, 12));
        return new TaskRow
        {
            Id = id,
            Container = container,
            PillBox = pillBox,
            PillLabel = pillLabel,
            TitleLabel = title,
            MetaLabel = meta,
            Bar = bar,
            StepLabel = step,
            ErrorLabel = error,
            RetryBtn = retryBtn,
            CancelBtn = cancelBtn,
            ResultBtn = resultBtn
        };
    }

    private static (Color Fg, Color Bg) StatusColors(TaskStatus status) => status switch
    {
        TaskStatus.Queued => (Ui.Warn, Ui.WarnSoft),
        TaskStatus.Running => (Ui.AccentDark, Ui.AccentSoft),
        TaskStatus.Succeeded => (Ui.Ok, Ui.OkSoft),
        TaskStatus.Failed => (Ui.Danger, Ui.DangerSoft),
        _ => (Ui.Muted, Color.FromArgb("#ECEFF1"))
    };

    private static void UpdateRow(TaskRow row, TaskItem t)
    {
        var (fg, bg) = StatusColors(t.Status);
        row.PillLabel.Text = t.StatusLabel;
        row.PillLabel.TextColor = fg;
        row.PillBox.BackgroundColor = bg;
        row.TitleLabel.Text = t.Title;

        var meta = $"{t.TypeLabel} · {(t.Type == TaskType.Comparison ? "跨论文对比" : t.TemplateName ?? "自定义")} · 创建于 {t.CreatedAt:MM-dd HH:mm:ss}";
        if (t.Attempts > 0) meta += $" · 重试 {t.Attempts} 次";
        if (t.StartedAt.HasValue && t.FinishedAt.HasValue && t.FinishedAt.Value >= t.StartedAt.Value)
            meta += $" · 用时 {FormatDuration(t.FinishedAt.Value - t.StartedAt.Value)}";
        row.MetaLabel.Text = meta;

        row.Bar.Progress = t.ProgressFraction;
        row.Bar.ProgressColor = t.Status switch
        {
            TaskStatus.Running => Ui.Accent,
            TaskStatus.Succeeded => Ui.Ok,
            TaskStatus.Failed => Ui.Danger,
            TaskStatus.Canceled => Color.FromArgb("#9AA8B5"),
            _ => Color.FromArgb("#B9C4CD")
        };
        row.StepLabel.Text = $"{t.Progress}% · {(string.IsNullOrWhiteSpace(t.Step) ? t.StatusLabel : t.Step)}";
        row.StepLabel.TextColor = t.Status == TaskStatus.Running ? Ui.AccentDark : Ui.Muted;

        if (!string.IsNullOrWhiteSpace(t.Error))
        {
            row.ErrorLabel.IsVisible = true;
            row.ErrorLabel.Text = "错误信息：" + t.Error;
        }
        else
        {
            row.ErrorLabel.IsVisible = false;
            row.ErrorLabel.Text = "";
        }

        row.RetryBtn.IsVisible = t.CanRetry;
        row.CancelBtn.IsVisible = t.CanCancel;
        row.ResultId = t.ResultId;
        row.ResultBtn.IsVisible = t.Status == TaskStatus.Succeeded && !string.IsNullOrEmpty(t.ResultId);

        row.Container.Stroke = t.Status switch
        {
            TaskStatus.Running => Color.FromArgb("#8FC9C2"),
            TaskStatus.Failed => Color.FromArgb("#E6B5AF"),
            TaskStatus.Succeeded => Color.FromArgb("#B7DDC8"),
            _ => Ui.Line
        };
    }

    private static string FormatDuration(TimeSpan ts)
    {
        if (ts.TotalSeconds < 60) return $"{ts.TotalSeconds:0.0} 秒";
        return $"{(int)ts.TotalMinutes} 分 {ts.Seconds} 秒";
    }
}
