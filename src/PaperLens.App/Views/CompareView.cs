using Microsoft.Maui.Controls.Shapes;
using PaperLens.Core.Models;
using PaperLens.Core.Services;

namespace PaperLens.App.Views;

/// <summary>多篇对比：勾选 2–10 份已完成的单篇分析结果，复用本对话的跨论文对比方法生成对比报告。</summary>
public sealed class CompareView : BaseView
{
    private readonly VerticalStackLayout _listHost = new() { Spacing = 8 };
    private readonly Label _listTitle = Ui.H3("选择单篇分析结果（2–10 份）");
    private readonly Label _countLabel = Ui.Body("已选择 0 / 10 份（至少 2 份）", 14, Ui.Muted, bold: true);
    private readonly Editor _promptEditor = new();
    private readonly Label _methodLabel = new() { FontSize = 12.5, TextColor = Ui.InkSoft, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Border _methodBox;
    private readonly Button _methodBtn;
    private readonly Button _startBtn;
    private readonly Label _resultHint = Ui.Caption("");
    private readonly List<ResultRecord> _results = new();
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private bool _building;

    public CompareView(IAppHost host) : base(host)
    {
        var refreshLink = Ui.Link("刷新列表", (_, _) => _ = RefreshAsync());
        var listHead = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            }
        };
        listHead.Add(_listTitle, 0, 0);
        listHead.Add(refreshLink, 1, 0);

        var leftScroll = new ScrollView
        {
            Orientation = ScrollOrientation.Vertical,
            Content = new VerticalStackLayout { Spacing = 8, Padding = new Thickness(0, 2, 6, 4), Children = { _listHost } }
        };
        var leftGrid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            },
            RowSpacing = 10
        };
        leftGrid.Add(listHead, 0, 0);
        leftGrid.Add(leftScroll, 0, 1);
        var leftCard = Ui.Card(leftGrid, new Thickness(16));

        _promptEditor.Placeholder = "可留空。例如：请重点比较各论文在“双时相数据如何输入检测器”上的差异，并给出选型建议。";
        _promptEditor.PlaceholderColor = Ui.Placeholder;
        _promptEditor.FontSize = 13.5;
        _promptEditor.TextColor = Ui.Ink;
        _promptEditor.BackgroundColor = Ui.InputBg;
        _promptEditor.HeightRequest = 120;
        _promptEditor.AutoSize = EditorAutoSizeOption.Disabled;

        _startBtn = Ui.Primary("开始多篇对比", OnStartClicked);
        _methodBtn = Ui.Small(Ui.Ghost("查看对比方法提示词"));
        _methodLabel.Text = "";
        _methodBox = new Border
        {
            IsVisible = false,
            BackgroundColor = Color.FromArgb("#F7F9FA"),
            Stroke = Ui.Line,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(12),
            Content = new ScrollView { HeightRequest = 240, Content = _methodLabel }
        };
        _methodBtn.Clicked += async (_, _) =>
        {
            if (_methodBox.IsVisible)
            {
                _methodBox.IsVisible = false;
                _methodBtn.Text = "查看对比方法提示词";
                return;
            }
            try
            {
                if (string.IsNullOrEmpty(_methodLabel.Text))
                    _methodLabel.Text = await S.Templates.GetComparePromptAsync();
                _methodBox.IsVisible = true;
                _methodBtn.Text = "收起对比方法提示词";
            }
            catch (Exception ex)
            {
                Host.ShowStatus("读取对比方法提示词失败：" + ex.Message, true);
            }
        };

        var rightCard = Ui.Card(new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Ui.H3("对比选项"),
                _countLabel,
                Ui.Caption("对比方法：复用本对话的跨论文对比分析流程 —— 先对齐比较范围与口径，再逐维度对比并给出共识/争议、性能可比性审查、结论与选型建议，以及差异与原文依据索引。"),
                Ui.Divider(2),
                Ui.Body("补充要求（可选）", 12.5, Ui.InkSoft, bold: true),
                _promptEditor,
                _startBtn,
                _resultHint,
                Ui.Caption("对比任务同样进入后台任务队列；单份长结果会按输入预算做中间截断，可在“模型配置”中调大“单次输入字符上限”或减少参与份数。"),
                Ui.Divider(2),
                _methodBtn,
                _methodBox
            }
        }, new Thickness(16));

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(new GridLength(380))
            },
            ColumnSpacing = 16
        };
        grid.Add(leftCard, 0, 0);
        grid.Add(rightCard, 1, 0);

        var root = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            },
            RowSpacing = 14
        };
        root.Add(Header("多篇对比", "基于已完成的单篇分析结果进行跨论文对比：保留各论文的关键差异、证据等级与原文定位，输出可追溯的对比结论与选型建议。"), 0, 0);
        root.Add(grid, 0, 1);
        Content = root;
    }

    public override void OnActivated()
    {
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            var all = await S.Results.ListAsync();
            _results.Clear();
            _results.AddRange(all.Where(r => !r.IsComparison).OrderByDescending(r => r.CreatedAt));
            // 清理已被删除结果的勾选
            var ids = new HashSet<string>(_results.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
            _selected.RemoveWhere(id => !ids.Contains(id));
            RebuildList();
            UpdateCount();
        }
        catch (Exception ex)
        {
            Host.ShowStatus("读取分析结果失败：" + ex.Message, true);
        }
    }

    private void RebuildList()
    {
        _building = true;
        try
        {
            _listHost.Children.Clear();
            _listTitle.Text = $"选择单篇分析结果（2–10 份）· 共 {_results.Count} 份";
            if (_results.Count == 0)
            {
                var goBtn = Ui.Small(Ui.Primary("去单篇分析", (_, _) => Host.Navigate("single")));
                _listHost.Children.Add(new VerticalStackLayout
                {
                    Spacing = 8,
                    Children =
                    {
                        Ui.H3("暂无可用的单篇分析结果"),
                        Ui.Sub("多篇对比需要至少 2 份已完成的单篇分析。请先到“单篇分析”选择论文并提交任务，完成后回到本页勾选结果。"),
                        goBtn
                    }
                });
                return;
            }
            foreach (var r in _results)
                _listHost.Children.Add(MakeRow(r));
        }
        finally
        {
            _building = false;
        }
    }

    private View MakeRow(ResultRecord r)
    {
        var selected = _selected.Contains(r.Id);
        var check = new CheckBox
        {
            IsChecked = selected, Color = Ui.Accent, VerticalOptions = LayoutOptions.Start, Margin = new Thickness(0, 2, 0, 0)
        };
        var title = new Label
        {
            Text = r.DisplayTitle, FontSize = 13.5, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink, LineBreakMode = LineBreakMode.WordWrap
        };
        var badges = new HorizontalStackLayout { Spacing = 5, Margin = new Thickness(0, 2, 0, 0) };
        badges.Add(Ui.Pill(r.TemplateName ?? "自定义", Ui.AccentDark, Ui.AccentSoft));
        if (r.IsMock) badges.Add(Ui.Pill("Mock 演示", Ui.Warn, Ui.WarnSoft));
        if (r.SkillsUsed) badges.Add(Ui.Pill($"技能 {r.UsedSkills.Count}", Ui.Ok, Ui.OkSoft));
        var meta = Ui.Caption($"{r.Model} · {r.CreatedAt:yyyy-MM-dd HH:mm} · 原文依据 {r.InputChars:N0} 字符输入" + (r.ChunkCount > 0 ? $" · 分块 {r.ChunkCount}" : ""));
        var textStack = new VerticalStackLayout { Spacing = 3, Children = { title, meta, badges } };

        var rowGrid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
            ColumnSpacing = 8
        };
        rowGrid.Add(check, 0, 0);
        rowGrid.Add(textStack, 1, 0);

        var box = new Border
        {
            BackgroundColor = selected ? Ui.AccentSoft : Colors.White,
            Stroke = selected ? Ui.Accent : Ui.Line,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(10, 9),
            Content = rowGrid
        };

        void Apply()
        {
            var on = _selected.Contains(r.Id);
            box.BackgroundColor = on ? Ui.AccentSoft : Colors.White;
            box.Stroke = on ? Ui.Accent : Ui.Line;
        }

        check.CheckedChanged += (_, e) =>
        {
            if (_building) return;
            if (e.Value)
            {
                if (_selected.Count >= AnalysisService.MaxCompareItems && !_selected.Contains(r.Id))
                {
                    _building = true;
                    check.IsChecked = false;
                    _building = false;
                    Host.ShowStatus($"一次最多选择 {AnalysisService.MaxCompareItems} 份单篇分析结果", true);
                    return;
                }
                _selected.Add(r.Id);
            }
            else
            {
                _selected.Remove(r.Id);
            }
            Apply();
            UpdateCount();
        };

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => check.IsChecked = !check.IsChecked;
        textStack.GestureRecognizers.Add(tap);
        return box;
    }

    private void UpdateCount()
    {
        var ok = _selected.Count >= 2;
        _countLabel.Text = $"已选择 {_selected.Count} / {AnalysisService.MaxCompareItems} 份（至少 2 份）";
        _countLabel.TextColor = ok ? Ui.Ok : Ui.Muted;
    }

    private async void OnStartClicked(object? sender, EventArgs e)
    {
        try
        {
            var sources = _results.Where(r => _selected.Contains(r.Id)).OrderBy(r => r.CreatedAt).ToList();
            if (sources.Count < 2)
            {
                await Host.AlertAsync("无法开始对比", $"请至少勾选 2 份单篇分析结果（最多 {AnalysisService.MaxCompareItems} 份）。");
                return;
            }
            var cfg = S.Config.LoadRuntime();
            var errors = LlmClient.ValidateRuntime(cfg.Model);
            if (errors.Count > 0)
            {
                var go = await Host.ConfirmAsync("模型配置不可用", string.Join("；", errors) + "\n\n是否现在前往“模型配置”？", "去配置", "取消");
                if (go) Host.Navigate("config");
                return;
            }
            var task = S.Tasks.EnqueueComparison(sources, (_promptEditor.Text ?? "").Trim());
            _resultHint.Text = "已加入队列：" + task.Title;
            _resultHint.TextColor = Ui.Ok;
            Host.ShowStatus("已加入任务队列：" + task.Title);
            Host.Navigate("tasks");
        }
        catch (AnalysisException ex)
        {
            _resultHint.Text = "提交失败：" + ex.Message;
            _resultHint.TextColor = Ui.Danger;
            await Host.AlertAsync("无法开始对比", ex.Message);
        }
        catch (Exception ex)
        {
            _resultHint.Text = "提交失败：" + ex.Message;
            _resultHint.TextColor = Ui.Danger;
            await Host.AlertAsync("无法开始对比", ex.Message);
        }
    }
}
