using Microsoft.Maui.Controls.Shapes;
using PaperLens.Core.Models;
using PaperLens.Core.Services;
using TaskStatus = PaperLens.Core.Models.TaskStatus;

namespace PaperLens.App.Views;

/// <summary>单篇分析：选择论文与模板（模板一 / 模板二 / 自定义提示词），展示将调用的技能并加入后台任务队列。</summary>
public sealed class SingleAnalysisView : BaseView
{
    private readonly Picker _paperPicker = new();
    private readonly Picker _templatePicker = new();
    private readonly Label _paperMeta = Ui.Caption("请选择论文。");
    private readonly Label _templateDesc = Ui.Sub("");
    private readonly Label _promptLabel = Ui.Body("", 12.5, Ui.InkSoft, bold: true);
    private readonly Editor _promptEditor = new();
    private readonly Label _promptHint = Ui.Caption("");
    private readonly Button _previewBtn;
    private readonly Border _previewBox;
    private readonly Label _previewLabel = new() { FontSize = 12.5, TextColor = Ui.InkSoft, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _skillLabel = Ui.Body("", 13, Ui.InkSoft);
    private readonly Label _queueHint = Ui.Caption("");
    private readonly List<AnalysisTemplate> _templates = new();
    private List<PaperRecord> _papers = new();
    private bool _loading;
    private string? _pendingPaperId;
    private string? _lastPaperId;

    /// <summary>由论文库“单篇分析”按钮传入：下次激活时预选该论文。</summary>
    public string? PendingPaperId
    {
        get => _pendingPaperId;
        set => _pendingPaperId = value;
    }

    public SingleAnalysisView(IAppHost host) : base(host)
    {
        _templates.Add(S.Templates.GetTemplate(TemplateIds.Template1));
        _templates.Add(S.Templates.GetTemplate(TemplateIds.Template2));
        _templates.Add(S.Templates.GetTemplate(TemplateIds.Custom));

        _paperPicker.ItemsSource = _papers;
        _paperPicker.ItemDisplayBinding = new Binding(nameof(PaperRecord.PickerLabel));
        _paperPicker.FontSize = 14;
        _paperPicker.TextColor = Ui.Ink;
        _paperPicker.BackgroundColor = Ui.InputBg;
        _paperPicker.Title = "选择论文";
        _paperPicker.SelectedIndexChanged += (_, _) => UpdatePaperMeta();

        _templatePicker.ItemsSource = _templates;
        _templatePicker.ItemDisplayBinding = new Binding(nameof(AnalysisTemplate.Name));
        _templatePicker.FontSize = 14;
        _templatePicker.TextColor = Ui.Ink;
        _templatePicker.BackgroundColor = Ui.InputBg;
        _templatePicker.SelectedIndexChanged += (_, _) => { if (!_loading) UpdateTemplateUi(); };

        _promptEditor.PlaceholderColor = Ui.Placeholder;
        _promptEditor.FontSize = 13.5;
        _promptEditor.TextColor = Ui.Ink;
        _promptEditor.BackgroundColor = Ui.InputBg;
        _promptEditor.HeightRequest = 130;
        _promptEditor.AutoSize = EditorAutoSizeOption.Disabled;

        _previewBox = new Border
        {
            IsVisible = false,
            BackgroundColor = Color.FromArgb("#F7F9FA"),
            Stroke = Ui.Line,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(12),
            Content = new ScrollView { HeightRequest = 260, Content = _previewLabel }
        };
        _previewBtn = Ui.Small(Ui.Ghost("查看模板全文"));
        _previewBtn.Clicked += (_, _) =>
        {
            _previewBox.IsVisible = !_previewBox.IsVisible;
            _previewBtn.Text = _previewBox.IsVisible ? "收起模板全文" : "查看模板全文";
        };

        // ---------------- 卡片 1：选择论文
        var refreshPapers = Ui.Link("刷新论文列表", (_, _) => _ = RefreshPapersAsync());
        var pickerRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };
        pickerRow.Add(_paperPicker, 0, 0);
        pickerRow.Add(refreshPapers, 1, 0);
        var paperCard = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                SectionTitle("1", "选择论文"),
                pickerRow,
                _paperMeta
            }
        };

        // ---------------- 卡片 2：选择模板
        var templateCard = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                SectionTitle("2", "选择分析模板"),
                _templatePicker,
                _templateDesc,
                Ui.Divider(2),
                _promptLabel,
                _promptEditor,
                _promptHint,
                _previewBtn,
                _previewBox
            }
        };

        // ---------------- 卡片 3：技能
        var manageSkills = Ui.Link("管理技能与开关 →", (_, _) => Host.Navigate("settings"));
        var skillCard = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                SectionTitle("3", "论文阅读技能"),
                _skillLabel,
                manageSkills
            }
        };

        // ---------------- 卡片 4：执行
        var startBtn = Ui.Primary("开始分析（加入任务队列）", OnStartClicked);
        var taskCard = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                SectionTitle("4", "提交分析任务"),
                new HorizontalStackLayout { Spacing = 10, Children = { startBtn, _queueHint } },
                Ui.Caption("分析在后台任务队列中串行执行，可离开本页处理其他工作；进度与错误信息在“任务中心”实时展示，完成后到“结果中心”查看并导出 Markdown / Word / PDF。长论文超过单次输入上限时会自动分块抽取证据再汇总。")
            }
        };

        Content = new ScrollView
        {
            Orientation = ScrollOrientation.Vertical,
            Content = new VerticalStackLayout
            {
                Spacing = 16,
                Padding = new Thickness(0, 0, 6, 8),
                Children =
                {
                    Header("单篇分析", "从论文库选择一篇论文，套用本对话沉淀的两套分析模板或直接输入自定义提示词，由模型产出带证据等级与原文定位的深度精读报告。"),
                    Ui.Card(paperCard),
                    Ui.Card(templateCard),
                    Ui.Card(skillCard),
                    Ui.Card(taskCard)
                }
            }
        };

        _loading = true;
        _templatePicker.SelectedIndex = 0;
        _loading = false;
        UpdateTemplateUi();
    }

    private static View SectionTitle(string index, string title)
    {
        return new HorizontalStackLayout
        {
            Spacing = 8,
            Children =
            {
                new Border
                {
                    BackgroundColor = Ui.Accent, Stroke = Colors.Transparent, StrokeThickness = 0,
                    StrokeShape = new RoundRectangle { CornerRadius = 12 }, WidthRequest = 24, HeightRequest = 24,
                    Padding = new Thickness(0), VerticalOptions = LayoutOptions.Center,
                    Content = new Label { Text = index, FontSize = 12.5, FontAttributes = FontAttributes.Bold, TextColor = Colors.White, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center }
                },
                new Label { Text = title, FontSize = 15.5, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink, VerticalOptions = LayoutOptions.Center }
            }
        };
    }

    public override void OnActivated()
    {
        _ = RefreshPapersAsync();
    }

    private PaperRecord? SelectedPaper
    {
        get
        {
            var idx = _paperPicker.SelectedIndex;
            return idx >= 0 && idx < _papers.Count ? _papers[idx] : null;
        }
    }

    private AnalysisTemplate SelectedTemplate
    {
        get
        {
            var idx = _templatePicker.SelectedIndex;
            return idx >= 0 && idx < _templates.Count ? _templates[idx] : _templates[0];
        }
    }

    private async Task RefreshPapersAsync()
    {
        try
        {
            var wanted = _pendingPaperId ?? _lastPaperId;
            _pendingPaperId = null;
            var papers = await S.Papers.ListAsync();
            _papers = papers;
            _loading = true;
            _paperPicker.ItemsSource = _papers;
            var index = -1;
            if (!string.IsNullOrEmpty(wanted))
                index = _papers.FindIndex(p => p.Id == wanted);
            if (index < 0 && _papers.Count > 0) index = 0;
            _paperPicker.SelectedIndex = index;
            _loading = false;
            if (index >= 0) _lastPaperId = _papers[index].Id;
            UpdatePaperMeta();
            UpdateTemplateUi();
        }
        catch (Exception ex)
        {
            Host.ShowStatus("读取论文库失败：" + ex.Message, true);
        }
    }

    private void UpdatePaperMeta()
    {
        var p = SelectedPaper;
        if (p is null)
        {
            _paperMeta.Text = _papers.Count == 0 ? "论文库为空：请先在左侧“论文库”导入 PDF / DOCX / TXT / Markdown 论文。" : "请选择一篇论文。";
            _paperMeta.TextColor = _papers.Count == 0 ? Ui.Warn : Ui.Muted;
            return;
        }
        _lastPaperId = p.Id;
        var abstractNote = string.IsNullOrWhiteSpace(p.Abstract) ? "未识别摘要" : $"摘要约 {p.Abstract!.Length} 字符";
        _paperMeta.Text = $"{p.AuthorLine} · {p.Year ?? "年份未识别"} · {p.PageCount} 页 · {p.CharCount:N0} 字符 · {p.Sections.Count} 个章节 · {abstractNote}。正文将约以 {Math.Min(p.FullText.Length, S.Config.Load().Model.MaxInputChars):N0} 字符送入模型。";
        _paperMeta.TextColor = Ui.Muted;
        UpdateSkills();
    }

    private void UpdateTemplateUi()
    {
        var idx = _templatePicker.SelectedIndex;
        if (idx < 0 || idx >= _templates.Count) idx = 0;
        var tpl = _templates[idx];
        var isCustom = tpl.Id == TemplateIds.Custom;
        _templateDesc.Text = tpl.Description;
        if (isCustom)
        {
            _promptLabel.Text = "自定义提示词（必填，至少 10 个字符）";
            _promptHint.Text = "该内容将作为系统提示词直接发送给模型。建议写明角色、分析维度、输出格式与证据要求（例如“仅依据论文原文，逐条标注证据等级”）。";
            _promptEditor.Placeholder = "例如：请从研究问题、方法设计、数据集与实验设置、消融实验、局限性与可复现性六个方面分析这篇论文，关键结论注明原文依据（章节/表号/图号），对无法确认的内容明确写“原文未说明”。";
            _previewBtn.IsVisible = false;
            _previewBox.IsVisible = false;
        }
        else
        {
            _promptLabel.Text = "附加要求（可选）";
            _promptHint.Text = "在所选模板基础上补充你关心的重点（例如“重点关注双时相输入如何组织、各阶段特征变化与消融实验”）。留空则完全按模板分析。";
            _promptEditor.Placeholder = "可留空。填写后将追加到模板提示词末尾，作为“用户补充要求”一并发送。";
            _previewLabel.Text = S.Templates.PreviewTemplate(tpl.Id);
            _previewBtn.IsVisible = true;
        }
        UpdateSkills();
    }

    private void UpdateSkills()
    {
        try
        {
            var cfg = S.Config.Load();
            if (!cfg.Analysis.UseSkills)
            {
                _skillLabel.Text = "已在“设置”中关闭论文阅读技能调用，本次仅使用所选模板提示词。";
                _skillLabel.TextColor = Ui.Muted;
                return;
            }
            var tpl = SelectedTemplate;
            var skills = S.Skills.SelectSkills(cfg, TaskType.SingleAnalysis, tpl.Id);
            if (skills.Count == 0)
            {
                _skillLabel.Text = "没有匹配当前任务的论文阅读技能；将仅使用所选模板提示词。可在“设置”中开启本机已安装技能或添加自定义技能目录。";
                _skillLabel.TextColor = Ui.Muted;
                return;
            }
            _skillLabel.Text = "将按优先级调用：" + string.Join("  →  ", skills.Select(s => $"{s.Name}（{s.OriginLabel}·{s.ModeLabel}）")) +
                               "\n提示词注入型技能会作为系统提示词的补充指引；外部进程型技能会在调用模型前运行，其输出同样注入提示词。单个技能失败仅记录警告，不阻断分析。";
            _skillLabel.TextColor = Ui.InkSoft;
        }
        catch (Exception ex)
        {
            _skillLabel.Text = "读取技能列表失败：" + ex.Message;
            _skillLabel.TextColor = Ui.Warn;
        }
    }

    private async void OnStartClicked(object? sender, EventArgs e)
    {
        try
        {
            var paper = SelectedPaper;
            if (paper is null)
            {
                await Host.AlertAsync("无法开始分析", "请先选择一篇已导入的论文。若论文库为空，请到“论文库”导入论文。");
                return;
            }
            var tpl = SelectedTemplate;
            var prompt = (_promptEditor.Text ?? "").Trim();
            if (tpl.Id == TemplateIds.Custom)
            {
                if (prompt.Length == 0)
                {
                    await Host.AlertAsync("请填写自定义提示词", "使用“自定义提示词”时，请填写要发送给模型的分析要求（至少 10 个字符）。");
                    return;
                }
                if (prompt.Length < 10)
                {
                    await Host.AlertAsync("自定义提示词过短", "自定义提示词至少需要 10 个字符，请更具体地描述分析要求。");
                    return;
                }
            }

            // 提前校验模型配置，避免必然失败的任务进入队列。
            var cfg = S.Config.LoadRuntime();
            var errors = LlmClient.ValidateRuntime(cfg.Model);
            if (errors.Count > 0)
            {
                var go = await Host.ConfirmAsync("模型配置不可用", string.Join("；", errors) + "\n\n是否现在前往“模型配置”？", "去配置", "取消");
                if (go) Host.Navigate("config");
                return;
            }

            var task = S.Tasks.EnqueueSingle(paper.Id, paper.Title, tpl.Id, tpl.Name, prompt);
            _queueHint.Text = $"已加入队列：{task.Title}";
            _queueHint.TextColor = Ui.Ok;
            Host.ShowStatus($"已加入任务队列：{task.Title}");
            Host.Navigate("tasks");
        }
        catch (Exception ex)
        {
            _queueHint.Text = "提交失败：" + ex.Message;
            _queueHint.TextColor = Ui.Danger;
            await Host.AlertAsync("提交任务失败", ex.Message);
        }
    }
}
