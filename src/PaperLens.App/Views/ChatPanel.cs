using Microsoft.Maui.Controls.Shapes;
using PaperLens.App.Services;
using PaperLens.Core.Models;
using PaperLens.Core.Services;

namespace PaperLens.App.Views;

/// <summary>
/// 结果页右侧对话面板：基于当前分析结果继续追问 / 批判审读 / 设计复现实验（CCFA 提示词包）。
/// 会话持久化在 results/{id}/chat.json；复现回答可“保存为复现实验设计结果”。
/// </summary>
public sealed class ChatPanel : ContentView
{
    private readonly IAppHost _host;
    private AppServices S => _host.S;

    private readonly VerticalStackLayout _msgHost = new() { Spacing = 10, Padding = new Thickness(0, 2, 4, 8) };
    private readonly ScrollView _scroll;
    private readonly Label _emptyLabel;
    private readonly Label _modeHint;
    private readonly Label _progressLabel = Ui.Caption("");
    private readonly ProgressBar _bar = new() { Progress = 0, HeightRequest = 4, BackgroundColor = Ui.ProgressBg, ProgressColor = Ui.Accent, IsVisible = false };
    private readonly Editor _input;
    private readonly Button _sendBtn;
    private readonly Button _clearBtn;
    private readonly Border _reproBox;
    private readonly Dictionary<FollowUpMode, Button> _modeButtons = new();
    private readonly Dictionary<string, string> _promoted = new();
    private readonly List<ChatEntryMessage> _messages = new();

    // 复现约束表单
    private readonly Entry _specGoal = MakeSpecEntry("复现目标（如：最小可信复现 / 复现全部实验 / 扩展自有权重）");
    private readonly Entry _specPaperType = MakeSpecEntry("论文类型（方法 / 数据集 / 系统 / 应用）");
    private readonly Entry _specVenue = MakeSpecEntry("目标会议或期刊（可选）");
    private readonly Entry _specYear = MakeSpecEntry("目标年份（可选）");
    private readonly Entry _specGpu = MakeSpecEntry("GPU 型号（如 RTX 4090 / A100）");
    private readonly Entry _specGpuCount = MakeSpecEntry("GPU 数量");
    private readonly Entry _specGpuMem = MakeSpecEntry("单卡显存 GB");
    private readonly Entry _specGpuHours = MakeSpecEntry("可用总 GPU 时");
    private readonly Entry _specFramework = MakeSpecEntry("偏好框架（如 PyTorch）");
    private readonly Entry _specDeadline = MakeSpecEntry("截止时间（如 2026-06）");
    private readonly Entry _specCode = MakeSpecEntry("已有代码（有/无、仓库链接）");
    private readonly Entry _specWeights = MakeSpecEntry("已有权重（有/无、来源）");
    private readonly Entry _specData = MakeSpecEntry("已有数据（双时相数据集名称与规模）");
    private readonly Entry _specOther = MakeSpecEntry("其他约束（可选）");

    private string? _resultId;
    private FollowUpMode _mode = FollowUpMode.Ask;
    private CancellationTokenSource? _cts;
    private bool _busy;

    /// <summary>复现回答保存为独立结果后触发（参数为结果 Id），供结果中心刷新列表。</summary>
    public event Action<string>? ResultPromoted;

    public ChatPanel(IAppHost host)
    {
        _host = host;
        BackgroundColor = Colors.White;

        // ---------------- 标题 + 模式切换
        var header = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                Ui.H3("继续追问 · 复现实验设计"),
                Ui.Caption("像 Claude 对话一样基于当前分析继续提问；切换到“复现实验设计”可填写约束，生成可执行的复现方案并保存为独立结果。")
            }
        };

        var modeRow = new HorizontalStackLayout { Spacing = 6 };
        foreach (var mode in new[] { FollowUpMode.Ask, FollowUpMode.Critique, FollowUpMode.Repro })
        {
            var captured = mode;
            var btn = Ui.Small(Ui.Ghost(mode.ToLabel(), (_, _) => SetMode(captured)));
            _modeButtons[mode] = btn;
            modeRow.Add(btn);
        }

        _modeHint = Ui.Caption("");

        // ---------------- 复现约束表单
        var specGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 8,
            RowSpacing = 7
        };
        var specEntries = new[]
        {
            _specGoal, _specPaperType, _specVenue, _specYear, _specGpu, _specGpuCount, _specGpuMem,
            _specGpuHours, _specFramework, _specDeadline, _specCode, _specWeights, _specData, _specOther
        };
        for (var i = 0; i < specEntries.Length; i++)
        {
            var e = specEntries[i];
            specGrid.Add(e, i % 2, i / 2);
            specGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }
        _reproBox = new Border
        {
            IsVisible = false,
            BackgroundColor = Ui.CardWarm,
            Stroke = Ui.Line,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(10),
            Content = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    Ui.Caption("复现约束（均可留空；按已填信息设计复现路径，未填项会给出假设与核验办法）"),
                    new ScrollView { HeightRequest = 190, Content = specGrid }
                }
            }
        };

        // ---------------- 消息区
        _emptyLabel = new Label
        {
            Text = "选择一条分析结果后，可在此继续追问细节、请求批判审读，或设计复现实验。",
            FontSize = 13,
            TextColor = Ui.Muted,
            LineBreakMode = LineBreakMode.WordWrap,
            Margin = new Thickness(4, 14, 4, 0)
        };
        _msgHost.Children.Add(_emptyLabel);
        _scroll = new ScrollView
        {
            Orientation = ScrollOrientation.Vertical,
            Content = _msgHost
        };

        // ---------------- 输入区
        _input = Ui.Editor("输入追问内容…");
        _input.HeightRequest = 76;
        _sendBtn = Ui.Small(Ui.Primary("发送", OnSendClicked));
        _clearBtn = Ui.Small(Ui.Ghost("清空会话", async (_, _) => await ClearAsync()));
        var composerBottom = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 8
        };
        composerBottom.Add(_sendBtn, 0, 0);
        composerBottom.Add(_clearBtn, 1, 0);
        composerBottom.Add(_progressLabel, 2, 0);

        var composer = new VerticalStackLayout
        {
            Spacing = 6,
            Children = { _input, composerBottom, _bar }
        };

        var root = new Grid
        {
            Padding = new Thickness(14, 12),
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto)
            },
            RowSpacing = 8
        };
        root.Add(header, 0, 0);
        root.Add(new VerticalStackLayout { Spacing = 5, Children = { modeRow, _modeHint } }, 0, 1);
        root.Add(_reproBox, 0, 2);
        root.Add(_scroll, 0, 3);
        root.Add(composer, 0, 4);
        Content = root;

        SetMode(FollowUpMode.Ask);
        SetComposerEnabled(false);
    }

    private static Entry MakeSpecEntry(string placeholder)
    {
        var e = Ui.Input(placeholder);
        e.FontSize = 12.5;
        e.HeightRequest = 34;
        return e;
    }

    // ------------------------------------------------------------ 公共接口

    /// <summary>加载指定结果的追问会话；resultId 为 null 时清空并禁用输入。</summary>
    public async Task LoadAsync(string? resultId)
    {
        CancelCurrent();
        _resultId = resultId;
        _promoted.Clear();
        _messages.Clear();
        _progressLabel.Text = "";
        _bar.IsVisible = false;

        if (string.IsNullOrWhiteSpace(resultId))
        {
            _emptyLabel.Text = "选择一条分析结果后，可在此继续追问细节、请求批判审读，或设计复现实验。";
            RenderMessages();
            SetComposerEnabled(false);
            return;
        }

        SetComposerEnabled(true);
        try
        {
            var thread = await S.FollowUp.GetThreadAsync(resultId!);
            if (_resultId != resultId) return;
            _messages.AddRange(thread.Messages);
        }
        catch (Exception ex)
        {
            _host.ShowStatus("读取追问会话失败：" + ex.Message, true);
        }
        _emptyLabel.Text = "还没有追问记录。输入问题后点击“发送”，或切换到“复现实验设计”填写约束后生成复现方案。";
        RenderMessages();
        await ScrollToEndAsync();
    }

    // ------------------------------------------------------------ 模式

    private void SetMode(FollowUpMode mode)
    {
        _mode = mode;
        foreach (var (m, btn) in _modeButtons)
        {
            var on = m == mode;
            btn.BackgroundColor = on ? Ui.Accent : Colors.White;
            btn.TextColor = on ? Colors.White : Ui.InkSoft;
            btn.BorderColor = on ? Ui.Accent : Ui.Line;
        }
        _reproBox.IsVisible = mode == FollowUpMode.Repro;
        _modeHint.Text = mode switch
        {
            FollowUpMode.Critique => "批判审读：以审稿人视角质疑证据等级、实验对照与结论边界。",
            FollowUpMode.Repro => "复现实验设计：结合论文与结果给出阶段化复现步骤、资源估算、风险与验收标准；完成后可保存为独立结果。",
            _ => "继续追问：针对当前分析中的任意结论、术语或证据继续提问，回答会带上会话上下文。"
        };
        _input.Placeholder = mode switch
        {
            FollowUpMode.Critique => "补充希望批判审读的重点（必填，例如：重点质疑消融实验的公平性）",
            FollowUpMode.Repro => "补充复现要求或特别说明（可选；留空则按上方约束与论文默认设置设计）",
            _ => "输入追问内容（例如：为什么该结论只给了 B 级证据？）"
        };
    }

    private ReproSpec BuildSpec() => new()
    {
        GoalType = (_specGoal.Text ?? "").Trim(),
        PaperType = (_specPaperType.Text ?? "").Trim(),
        TargetVenue = (_specVenue.Text ?? "").Trim(),
        TargetYear = (_specYear.Text ?? "").Trim(),
        GpuModel = (_specGpu.Text ?? "").Trim(),
        GpuCount = (_specGpuCount.Text ?? "").Trim(),
        GpuMemoryGb = (_specGpuMem.Text ?? "").Trim(),
        GpuHours = (_specGpuHours.Text ?? "").Trim(),
        Framework = (_specFramework.Text ?? "").Trim(),
        Deadline = (_specDeadline.Text ?? "").Trim(),
        ExistingCode = (_specCode.Text ?? "").Trim(),
        ExistingWeights = (_specWeights.Text ?? "").Trim(),
        ExistingData = (_specData.Text ?? "").Trim(),
        OtherConstraints = (_specOther.Text ?? "").Trim()
    };

    // ------------------------------------------------------------ 发送 / 停止 / 清空

    private async void OnSendClicked(object? sender, EventArgs e)
    {
        if (_busy)
        {
            try { _cts?.Cancel(); } catch { /* 忽略 */ }
            return;
        }
        if (string.IsNullOrWhiteSpace(_resultId))
        {
            _host.ShowStatus("请先在左侧选择一条分析结果", true);
            return;
        }
        var rid = _resultId!;
        var mode = _mode;
        var text = (_input.Text ?? "").Trim();
        if (mode != FollowUpMode.Repro && text.Length == 0)
        {
            _host.ShowStatus("请输入要追问的内容", true);
            _input.Focus();
            return;
        }
        var spec = mode == FollowUpMode.Repro ? BuildSpec() : null;
        var cts = new CancellationTokenSource();
        _cts = cts;
        _busy = true;
        SetBusyUi(true, mode);
        try
        {
            var progress = new Progress<AnalysisProgress>(p =>
            {
                if (_resultId != rid) return;
                _progressLabel.Text = $"{p.Percent}% · {p.Step}";
                _bar.Progress = Math.Clamp(p.Percent / 100.0, 0, 1);
            });
            ChatEntryMessage msg;
            if (mode == FollowUpMode.Repro)
                msg = await S.FollowUp.DesignReproductionAsync(rid, spec!, text, progress, cts.Token);
            else
                msg = await S.FollowUp.AskAsync(rid, text, mode, progress, cts.Token);

            if (_resultId != rid) return;
            if (msg.Error is null)
            {
                _input.Text = "";
                _host.ShowStatus(mode == FollowUpMode.Repro
                    ? "已生成复现实验设计，可点击“保存为复现实验设计结果”"
                    : $"已完成{msg.ModeLabel}：{msg.Content.Length:N0} 字符");
            }
            else
            {
                _host.ShowStatus($"{msg.ModeLabel}调用失败：{msg.Error}", true);
            }
            await ReloadThreadAsync(rid);
        }
        catch (OperationCanceledException)
        {
            if (_resultId == rid)
            {
                _host.ShowStatus("已停止本次生成");
                await ReloadThreadAsync(rid);
            }
        }
        catch (Exception ex)
        {
            if (_resultId == rid)
            {
                _host.ShowStatus("追问失败：" + ex.Message, true);
                await _host.AlertAsync("追问失败", ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) _cts = null;
            try { cts.Dispose(); } catch { /* 忽略 */ }
            _busy = false;
            SetBusyUi(false, _mode);
        }
    }

    private void SetBusyUi(bool busy, FollowUpMode mode)
    {
        _sendBtn.Text = busy ? "停止" : "发送";
        _sendBtn.BackgroundColor = busy ? Ui.DangerSoft : Ui.Accent;
        _sendBtn.TextColor = busy ? Ui.Danger : Colors.White;
        _sendBtn.BorderColor = busy ? Ui.DangerLine : Colors.Transparent;
        _sendBtn.IsEnabled = busy || !string.IsNullOrWhiteSpace(_resultId);
        _clearBtn.IsEnabled = !busy && !string.IsNullOrWhiteSpace(_resultId) && _messages.Count > 0;
        foreach (var btn in _modeButtons.Values) btn.IsEnabled = !busy;
        _input.IsEnabled = !busy && !string.IsNullOrWhiteSpace(_resultId);
        _bar.IsVisible = busy;
        if (!busy)
        {
            _progressLabel.Text = "";
            _bar.Progress = 0;
            _bar.IsVisible = false;
        }
        else
        {
            _progressLabel.Text = mode == FollowUpMode.Repro ? "正在设计复现实验…" : "正在生成回答…";
            _bar.Progress = 0.02;
            _bar.IsVisible = true;
        }
    }

    private async Task ReloadThreadAsync(string rid)
    {
        try
        {
            var thread = await S.FollowUp.GetThreadAsync(rid);
            if (_resultId != rid) return;
            _messages.Clear();
            _messages.AddRange(thread.Messages);
            RenderMessages();
            await ScrollToEndAsync();
        }
        catch (Exception ex)
        {
            S.Log.Warn("重新加载追问会话失败：" + ex.Message);
        }
    }

    private async Task ClearAsync()
    {
        if (string.IsNullOrWhiteSpace(_resultId) || _busy) return;
        var rid = _resultId!;
        try
        {
            var yes = await _host.ConfirmAsync("清空会话", "确定清空当前结果的追问会话吗？清空后不可恢复（已有分析结果不受影响）。", "清空", "取消");
            if (!yes) return;
            if (_busy) return;
            await S.FollowUp.ClearThreadAsync(rid);
            if (_resultId != rid) return;
            _messages.Clear();
            _promoted.Clear();
            RenderMessages();
            _host.ShowStatus("已清空追问会话");
        }
        catch (Exception ex)
        {
            await _host.AlertAsync("清空失败", ex.Message);
        }
    }

    private void CancelCurrent()
    {
        try { _cts?.Cancel(); } catch { /* 忽略 */ }
    }

    // ------------------------------------------------------------ 消息渲染

    private void RenderMessages()
    {
        _msgHost.Children.Clear();
        var empty = _messages.Count == 0;
        _emptyLabel.IsVisible = empty;
        if (empty)
        {
            _msgHost.Children.Add(_emptyLabel);
            return;
        }
        foreach (var m in _messages)
            _msgHost.Children.Add(BuildMessage(m));
        _clearBtn.IsEnabled = !_busy && !string.IsNullOrWhiteSpace(_resultId);
    }

    private View BuildMessage(ChatEntryMessage m)
    {
        var isUser = m.IsUser;
        var content = new Label
        {
            Text = m.Content,
            FontSize = 13,
            TextColor = m.Error is not null ? Ui.Danger : Ui.Ink,
            LineBreakMode = LineBreakMode.WordWrap,
            LineHeight = 1.28
        };
        var stack = new VerticalStackLayout { Spacing = 5 };
        if (!isUser)
        {
            var head = new HorizontalStackLayout { Spacing = 6 };
            head.Add(new Label { Text = m.ModeLabel, FontSize = 11.5, FontAttributes = FontAttributes.Bold, TextColor = Ui.AccentDark, VerticalOptions = LayoutOptions.Center });
            var meta = $"{m.Model ?? "模型"} · {m.CreatedAt:HH:mm}";
            if (m.IsMock) meta += " · Mock 演示";
            if (m.PromptTokens + m.CompletionTokens > 0) meta += $" · Tokens {m.PromptTokens}+{m.CompletionTokens}";
            head.Add(new Label { Text = meta, FontSize = 11, TextColor = Ui.Muted, VerticalOptions = LayoutOptions.Center });
            stack.Add(head);
        }
        else
        {
            stack.Add(new Label { Text = $"你 · {m.CreatedAt:HH:mm}", FontSize = 11, TextColor = Ui.Muted });
        }
        stack.Add(content);

        if (!isUser && m.ReproSpec is not null && !m.ReproSpec.IsEmpty)
        {
            var desc = m.ReproSpec.Describe();
            if (desc.Length > 260) desc = desc[..260] + "…";
            stack.Add(Ui.Caption("约束：" + desc));
        }
        if (!isUser && m.Error is not null)
            stack.Add(Ui.Caption("本次调用未成功，已保留问题与错误原因，可直接重试或改用其他模式。", Ui.Danger));

        if (!isUser && m.Error is null && string.Equals(m.Mode, "repro", StringComparison.OrdinalIgnoreCase))
            stack.Add(BuildPromoteRow(m));

        var bubble = new Border
        {
            BackgroundColor = isUser ? Ui.AccentSoft : Ui.CardWarm,
            Stroke = isUser ? Colors.Transparent : Ui.Line,
            StrokeThickness = isUser ? 0 : 1,
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(12, 9),
            Margin = isUser ? new Thickness(28, 0, 0, 0) : new Thickness(0, 0, 0, 0),
            Content = stack
        };
        return bubble;
    }

    private View BuildPromoteRow(ChatEntryMessage m)
    {
        if (_promoted.TryGetValue(m.Id, out var promotedId))
        {
            return new HorizontalStackLayout
            {
                Spacing = 8,
                Margin = new Thickness(0, 2, 0, 0),
                Children =
                {
                    Ui.Small(Ui.Secondary("查看已保存的复现结果", (_, _) => _host.OpenResult(promotedId))),
                    Ui.Caption("已保存到结果中心", Ui.Ok)
                }
            };
        }
        var btn = Ui.Small(Ui.Secondary("保存为复现实验设计结果"));
        btn.Clicked += async (_, _) => await PromoteAsync(m, btn);
        return new HorizontalStackLayout
        {
            Spacing = 8,
            Margin = new Thickness(0, 2, 0, 0),
            Children = { btn, Ui.Caption("保存后可在“结果中心”查看、导出，并继续追问") }
        };
    }

    private async Task PromoteAsync(ChatEntryMessage m, Button btn)
    {
        if (string.IsNullOrWhiteSpace(_resultId)) return;
        var rid = _resultId!;
        btn.IsEnabled = false;
        try
        {
            var rec = await S.FollowUp.PromoteToResultAsync(rid, m.Id);
            if (_resultId != rid) return;
            _promoted[m.Id] = rec.Id;
            _host.ShowStatus($"已保存为独立结果：{rec.DisplayTitle}");
            RenderMessages();
            ResultPromoted?.Invoke(rec.Id);
        }
        catch (Exception ex)
        {
            btn.IsEnabled = true;
            _host.ShowStatus("保存复现结果失败：" + ex.Message, true);
            await _host.AlertAsync("保存失败", ex.Message);
        }
    }

    private void SetComposerEnabled(bool enabled)
    {
        _sendBtn.IsEnabled = enabled;
        _input.IsEnabled = enabled;
        _clearBtn.IsEnabled = enabled && _messages.Count > 0;
        foreach (var btn in _modeButtons.Values) btn.IsEnabled = enabled;
        if (!enabled) _sendBtn.Text = "发送";
    }

    private async Task ScrollToEndAsync()
    {
        try
        {
            await Task.Delay(40);
            await _scroll.ScrollToAsync(0, Math.Max(0, _msgHost.Height), false);
        }
        catch { /* 滚动失败忽略 */ }
    }
}
