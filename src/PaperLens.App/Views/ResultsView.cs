using System.Text;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Layouts;
using PaperLens.Core.Models;
using PaperLens.Core.Services;
using Path = System.IO.Path;

namespace PaperLens.App.Views;

/// <summary>
/// 结果中心（Claude Desktop 风格三栏）：左侧历史列表 + 中间阅读视图（WebView）+ 右侧对话面板（继续追问 / 复现实验设计）。
/// 支持导出 Markdown / Word / PDF 与删除；复现回答可保存为独立结果并在此刷新选中。
/// </summary>
public sealed class ResultsView : BaseView
{
    private readonly List<ResultRecord> _results = new();
    private readonly Dictionary<string, Border> _rowsById = new();
    private readonly VerticalStackLayout _listHost = new() { Spacing = 8 };
    private readonly Label _listCountLabel = Ui.Caption("");
    private readonly Label _detailTitle = new() { FontSize = 19, FontFamily = Ui.SerifFont, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _detailMeta = Ui.Caption("");
    private readonly Label _detailNote = new() { FontSize = 12.5, TextColor = Ui.Muted, LineBreakMode = LineBreakMode.WordWrap, IsVisible = false };
    private readonly HorizontalStackLayout _detailPills = new() { Spacing = 6 };
    private readonly Label _exportHint = new() { FontSize = 12.5, TextColor = Ui.Muted, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Button _btnMd;
    private readonly Button _btnDocx;
    private readonly Button _btnPdf;
    private readonly Button _btnDelete;
    private readonly Button _btnOpenFolder;
    private readonly Button _btnOpenFile;
    private readonly Label _placeholder;
    private readonly WebView _webView = new();
    private readonly ChatPanel _chat;
    private ResultBundle? _bundle;
    private string? _selectedId;
    private string? _lastExportPath;
    private bool _exporting;

    /// <summary>由“任务中心 / 任务完成提示”跳转时预选的结果 Id。</summary>
    public string? PendingSelectId { get; set; }

    public ResultsView(IAppHost host) : base(host)
    {
        _chat = new ChatPanel(host);
        _chat.ResultPromoted += id =>
        {
            _ = MainThread.InvokeOnMainThreadAsync(async () =>
            {
                try { await RefreshAsync(id); }
                catch (Exception ex) { Host.ShowStatus("刷新结果列表失败：" + ex.Message, true); }
            });
        };

        // ---------------- 左侧列表
        var refreshLink = Ui.Link("刷新", (_, _) => _ = RefreshAsync(null));
        var listHead = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };
        listHead.Add(Ui.H3("历史记录"), 0, 0);
        listHead.Add(_listCountLabel, 1, 0);
        listHead.Add(refreshLink, 2, 0);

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
        leftGrid.Add(new ScrollView
        {
            Orientation = ScrollOrientation.Vertical,
            Content = new VerticalStackLayout { Spacing = 8, Padding = new Thickness(0, 2, 6, 6), Children = { _listHost } }
        }, 0, 1);
        var leftCard = Ui.Card(leftGrid, new Thickness(14));

        // ---------------- 中间详情
        _btnMd = Ui.Small(Ui.Secondary("导出 Markdown", async (_, _) => await ExportAsync(ExportFormat.Markdown)));
        _btnDocx = Ui.Small(Ui.Secondary("导出 Word", async (_, _) => await ExportAsync(ExportFormat.Word)));
        _btnPdf = Ui.Small(Ui.Secondary("导出 PDF", async (_, _) => await ExportAsync(ExportFormat.Pdf)));
        _btnDelete = Ui.Small(Ui.DangerButton("删除结果", async (_, _) => await DeleteCurrentAsync()));
        _btnOpenFolder = Ui.Small(Ui.Ghost("打开所在文件夹", (_, _) =>
        {
            if (!string.IsNullOrEmpty(_lastExportPath)) Ui.SelectInExplorer(_lastExportPath!);
        }));
        _btnOpenFolder.IsVisible = false;
        _btnOpenFile = Ui.Small(Ui.Ghost("打开导出文件", (_, _) =>
        {
            if (!string.IsNullOrEmpty(_lastExportPath)) Ui.OpenFile(_lastExportPath!);
        }));
        _btnOpenFile.IsVisible = false;
        var btnBrowser = Ui.Small(Ui.Ghost("用浏览器预览", (_, _) => OpenHtmlPreview()));

        var actionRow = new FlexLayout
        {
            Wrap = FlexWrap.Wrap,
            Direction = FlexDirection.Row,
            AlignItems = FlexAlignItems.Center,
            JustifyContent = FlexJustify.Start
        };
        foreach (var b in new[] { _btnMd, _btnDocx, _btnPdf, _btnDelete, _btnOpenFolder, _btnOpenFile, btnBrowser })
        {
            b.Margin = new Thickness(0, 0, 8, 6);
            actionRow.Children.Add(b);
        }

        _placeholder = new Label
        {
            Text = "在左侧选择一条历史记录即可查看分析结果。\n\n结果由模型生成并保存在数据目录 results/ 下；导出文件保存在 exports/ 下。",
            FontSize = 13.5, TextColor = Ui.Muted, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.WordWrap, Margin = new Thickness(30)
        };
        _webView.IsVisible = false;
        _webView.BackgroundColor = Colors.White;

        var webHost = new Border
        {
            BackgroundColor = Colors.White,
            Stroke = Ui.Line,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(2),
            Content = new Grid { Children = { _placeholder, _webView } }
        };

        var detailStack = new VerticalStackLayout
        {
            Spacing = 7,
            Children =
            {
                _detailTitle,
                _detailMeta,
                _detailPills,
                _detailNote,
                actionRow,
                _exportHint,
                Ui.Divider(1),
                Ui.Caption("导出位置：数据目录 exports/ 下（默认文件名含结果标题与时间戳）。PDF 通过本机 Edge / Chrome 无头打印生成，需要本机已安装任一浏览器。")
            }
        };
        var middleGrid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            },
            RowSpacing = 10
        };
        middleGrid.Add(detailStack, 0, 0);
        middleGrid.Add(webHost, 0, 1);
        var middleCard = Ui.Card(middleGrid, new Thickness(16, 14));

        // ---------------- 右侧对话面板
        var chatCard = new Border
        {
            BackgroundColor = Colors.White,
            Stroke = Ui.Line,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 14 },
            Padding = new Thickness(0),
            Content = _chat
        };

        var body = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(238)),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(new GridLength(382))
            },
            ColumnSpacing = 14
        };
        body.Add(leftCard, 0, 0);
        body.Add(middleCard, 1, 0);
        body.Add(chatCard, 2, 0);

        var root = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            },
            RowSpacing = 12
        };
        root.Add(Header("结果中心", "左侧浏览历史结果，中间阅读分析笔记，右侧像 Claude 一样继续追问或设计复现实验；支持导出 Markdown / Word / PDF。"), 0, 0);
        root.Add(body, 0, 1);
        Content = root;
        ShowEmptyDetail();
    }

    public override void OnActivated()
    {
        var pending = PendingSelectId;
        PendingSelectId = null;
        _ = RefreshAsync(pending);
    }

    private async Task RefreshAsync(string? preselect)
    {
        try
        {
            var list = await S.Results.ListAsync();
            _results.Clear();
            _results.AddRange(list);
            _listCountLabel.Text = $"共 {_results.Count} 条";
            RebuildList();
            var target = preselect;
            if (string.IsNullOrEmpty(target) || !_results.Any(r => r.Id == target))
                target = !string.IsNullOrEmpty(_selectedId) && _results.Any(r => r.Id == _selectedId) ? _selectedId : null;
            if (string.IsNullOrEmpty(target)) target = _results.FirstOrDefault()?.Id;
            if (!string.IsNullOrEmpty(target))
                await SelectAsync(target!);
            else
            {
                _selectedId = null;
                _bundle = null;
                ShowEmptyDetail();
            }
        }
        catch (Exception ex)
        {
            Host.ShowStatus("读取结果列表失败：" + ex.Message, true);
        }
    }

    private void RebuildList()
    {
        _rowsById.Clear();
        _listHost.Children.Clear();
        if (_results.Count == 0)
        {
            _listHost.Children.Add(new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Ui.H3("暂无历史结果"),
                    Ui.Sub("完成“单篇分析”或“多篇对比”后，结果会自动保存在这里，可随时查看、导出或删除。")
                }
            });
            return;
        }
        foreach (var r in _results)
            _listHost.Children.Add(MakeResultItem(r));
    }

    private View MakeResultItem(ResultRecord r)
    {
        var selected = r.Id == _selectedId;
        var title = new Label { Text = r.DisplayTitle, FontSize = 13.5, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink, LineBreakMode = LineBreakMode.WordWrap };
        var meta = Ui.Caption($"{r.KindLabel} · {r.TemplateName ?? "自定义提示词"} · {r.CreatedAt:yyyy-MM-dd HH:mm}");
        var pills = new HorizontalStackLayout { Spacing = 5, Margin = new Thickness(0, 3, 0, 0) };
        if (r.IsComparison) pills.Add(Ui.Pill("多篇对比", Ui.AccentDark, Ui.AccentSoft));
        else if (r.IsRepro) pills.Add(Ui.Pill("复现实验设计", Ui.Ok, Ui.OkSoft));
        else pills.Add(Ui.Pill("单篇分析", Ui.Cool, Ui.CoolSoft));
        if (r.SkillsUsed) pills.Add(Ui.Pill($"技能 {r.UsedSkills.Count}", Ui.Ok, Ui.OkSoft));
        if (r.IsMock) pills.Add(Ui.Pill("Mock 演示", Ui.Warn, Ui.WarnSoft));

        var stack = new VerticalStackLayout { Spacing = 3, Children = { title, meta, pills } };
        var box = new Border
        {
            BackgroundColor = selected ? Ui.AccentSoft : Ui.CardWarm,
            Stroke = selected ? Ui.Accent : Ui.Line,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(12, 10),
            Content = stack
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await SelectAsync(r.Id);
        box.GestureRecognizers.Add(tap);
        _rowsById[r.Id] = box;
        return box;
    }

    private async Task SelectAsync(string id)
    {
        try
        {
            var bundle = await S.Results.GetAsync(id);
            if (bundle is null)
            {
                Host.ShowStatus("该结果已不存在（可能已被删除），已刷新列表。", true);
                _selectedId = null;
                await RefreshAsync(null);
                return;
            }
            _selectedId = id;
            _bundle = bundle;
            foreach (var (rid, box) in _rowsById)
            {
                var on = rid == id;
                box.BackgroundColor = on ? Ui.AccentSoft : Ui.CardWarm;
                box.Stroke = on ? Ui.Accent : Ui.Line;
            }
            ShowDetail(bundle);
            await _chat.LoadAsync(id);
        }
        catch (Exception ex)
        {
            Host.ShowStatus("读取结果失败：" + ex.Message, true);
            await Host.AlertAsync("读取结果失败", ex.Message);
        }
    }

    private void ShowEmptyDetail()
    {
        _bundle = null;
        _placeholder.IsVisible = true;
        _webView.IsVisible = false;
        _webView.Source = null;
        _detailTitle.Text = "未选择结果";
        _detailMeta.Text = "";
        _detailPills.Children.Clear();
        _detailNote.IsVisible = false;
        _detailNote.Text = "";
        _exportHint.Text = "";
        _btnOpenFolder.IsVisible = false;
        _btnOpenFile.IsVisible = false;
        _btnMd.IsEnabled = _btnDocx.IsEnabled = _btnPdf.IsEnabled = _btnDelete.IsEnabled = false;
        _ = _chat.LoadAsync(null);
    }

    private void ShowDetail(ResultBundle bundle)
    {
        var rec = bundle.Record;
        _placeholder.IsVisible = false;
        _webView.IsVisible = true;

        _detailTitle.Text = rec.DisplayTitle;
        var meta = $"{rec.KindLabel} · {rec.TemplateName ?? "自定义提示词"} · 模型 {rec.Model}（{rec.EndpointHost}） · 生成于 {rec.CreatedAt:yyyy-MM-dd HH:mm:ss} · 输入 {rec.InputChars:N0} 字符 · 用时 {rec.DurationMs / 1000.0:0.0} 秒";
        if (rec.ChunkCount > 0) meta += $" · 分块 {rec.ChunkCount}";
        if (rec.PromptTokens + rec.CompletionTokens > 0) meta += $" · Tokens {rec.PromptTokens}+{rec.CompletionTokens}";
        _detailMeta.Text = meta;

        _detailPills.Children.Clear();
        if (rec.IsComparison) _detailPills.Children.Add(Ui.Pill("多篇对比", Ui.AccentDark, Ui.AccentSoft));
        else if (rec.IsRepro) _detailPills.Children.Add(Ui.Pill("复现实验设计", Ui.Ok, Ui.OkSoft));
        else _detailPills.Children.Add(Ui.Pill("单篇分析", Ui.Cool, Ui.CoolSoft));
        if (!string.IsNullOrWhiteSpace(rec.TemplateName)) _detailPills.Children.Add(Ui.Pill(rec.TemplateName!, Ui.InkSoft, Ui.NeutralSoft2));
        if (rec.IsMock) _detailPills.Children.Add(Ui.Pill("离线 Mock 演示", Ui.Warn, Ui.WarnSoft));
        if (rec.SkillsUsed) _detailPills.Children.Add(Ui.Pill($"已调用 {rec.UsedSkills.Count} 个技能", Ui.Ok, Ui.OkSoft));
        if (rec.IsComparison && rec.SourceResultIds.Count > 0) _detailPills.Children.Add(Ui.Pill($"来源 {rec.SourceResultIds.Count} 份单篇结果", Ui.Violet, Ui.VioletSoft));
        if (rec.IsRepro && !string.IsNullOrWhiteSpace(rec.CcfaPackVersion)) _detailPills.Children.Add(Ui.Pill($"CCFA 包 v{rec.CcfaPackVersion}", Ui.Muted, Ui.NeutralSoft));

        var notes = new List<string>();
        if (rec.IsMock) notes.Add("本结果由离线演示（Mock）模式生成，仅用于验证流程与版式，不代表真实模型的分析质量。");
        if (rec.SkillsUsed && rec.UsedSkills.Count > 0) notes.Add("已调用技能：" + string.Join("、", rec.UsedSkills));
        if (!string.IsNullOrWhiteSpace(rec.SkillNotes)) notes.Add("技能说明：" + rec.SkillNotes);
        if (!string.IsNullOrWhiteSpace(rec.CustomPrompt)) notes.Add("用户补充要求：" + Shorten(rec.CustomPrompt!, 180));
        _detailNote.Text = string.Join("\n", notes);
        _detailNote.IsVisible = notes.Count > 0;
        _detailNote.TextColor = rec.IsMock ? Ui.Warn : Ui.Muted;

        _exportHint.Text = "";
        _exportHint.TextColor = Ui.Muted;
        _lastExportPath = null;
        _btnOpenFolder.IsVisible = false;
        _btnOpenFile.IsVisible = false;
        _btnMd.IsEnabled = _btnDocx.IsEnabled = _btnPdf.IsEnabled = _btnDelete.IsEnabled = !_exporting;

        var html = HtmlDocumentBuilder.BuildViewerHtml(rec, bundle.Markdown);
        _webView.Source = new HtmlWebViewSource { Html = html };
    }

    private async Task ExportAsync(ExportFormat format)
    {
        if (_bundle is null || _exporting) return;
        _exporting = true;
        SetActionButtons(false);
        var label = format switch
        {
            ExportFormat.Markdown => "Markdown",
            ExportFormat.Word => "Word（.docx）",
            _ => "PDF"
        };
        _exportHint.Text = $"正在导出 {label}…（PDF 需要调用本机浏览器无头打印，可能需要数秒）";
        _exportHint.TextColor = Ui.Muted;
        try
        {
            var bundle = _bundle;
            var outcome = await S.Exports.ExportAsync(bundle.Record, bundle.Markdown, format);
            _lastExportPath = outcome.FilePath;
            _exportHint.Text = $"已导出 {label}：{outcome.FilePath}（{outcome.SizeBytes / 1024.0:0.0} KB）";
            _exportHint.TextColor = Ui.Ok;
            _btnOpenFolder.IsVisible = true;
            _btnOpenFile.IsVisible = true;
            Host.ShowStatus($"导出成功：{Path.GetFileName(outcome.FilePath)}");
        }
        catch (ExportException ex)
        {
            _exportHint.Text = $"导出 {label} 失败：{ex.Message}";
            _exportHint.TextColor = Ui.Danger;
            Host.ShowStatus($"导出 {label} 失败", true);
            await Host.AlertAsync($"导出 {label} 失败", ex.Message);
        }
        catch (Exception ex)
        {
            _exportHint.Text = $"导出 {label} 失败：{ex.Message}";
            _exportHint.TextColor = Ui.Danger;
            await Host.AlertAsync($"导出 {label} 失败", ex.Message);
        }
        finally
        {
            _exporting = false;
            SetActionButtons(_bundle is not null);
        }
    }

    private void SetActionButtons(bool enabled)
    {
        _btnMd.IsEnabled = enabled;
        _btnDocx.IsEnabled = enabled;
        _btnPdf.IsEnabled = enabled;
        _btnDelete.IsEnabled = enabled;
    }

    private async Task DeleteCurrentAsync()
    {
        if (_bundle is null) return;
        var rec = _bundle.Record;
        try
        {
            var yes = await Host.ConfirmAsync("删除结果", $"确定删除结果《{rec.DisplayTitle}》吗？删除后不可恢复（已导出的文件不受影响）。", "删除", "取消");
            if (!yes) return;
            await S.Results.DeleteAsync(rec.Id);
            Host.ShowStatus("已删除结果：" + rec.DisplayTitle);
            _selectedId = null;
            _bundle = null;
            await RefreshAsync(null);
        }
        catch (Exception ex)
        {
            await Host.AlertAsync("删除失败", ex.Message);
        }
    }

    private void OpenHtmlPreview()
    {
        if (_bundle is null) return;
        try
        {
            var html = HtmlDocumentBuilder.BuildViewerHtml(_bundle.Record, _bundle.Markdown);
            var path = Path.Combine(S.Paths.ExportsDir, $"preview_{_bundle.Record.Id}.html");
            File.WriteAllText(path, html, new UTF8Encoding(false));
            _lastExportPath = path;
            _exportHint.Text = "已生成浏览器预览：" + path;
            _exportHint.TextColor = Ui.Muted;
            Ui.OpenFile(path);
        }
        catch (Exception ex)
        {
            Host.ShowStatus("生成浏览器预览失败：" + ex.Message, true);
        }
    }

    private static string Shorten(string text, int max)
    {
        var t = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }
}
