using System.Globalization;
using Microsoft.Maui.Storage;
using PaperLens.Core.Models;
using PaperLens.Core.Services;

namespace PaperLens.App.Views;

/// <summary>论文库：多选导入 PDF / DOCX / TXT / Markdown，解析后展示元数据、摘要与章节结构。</summary>
public sealed class LibraryView : BaseView
{
    private readonly VerticalStackLayout _listHost = new() { Spacing = 12 };
    private readonly Button _importBtn;
    private readonly Label _statusLabel = Ui.Caption("");
    private List<PaperRecord> _papers = new();
    private bool _busy;

    public LibraryView(IAppHost host) : base(host)
    {
        _importBtn = Ui.Primary("导入论文…", OnImportClicked);
        var refreshBtn = Ui.Ghost("刷新", (_, _) => _ = RefreshAsync());

        var toolbar = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 10
        };
        toolbar.Add(_importBtn, 0, 0);
        toolbar.Add(refreshBtn, 1, 0);
        toolbar.Add(_statusLabel, 2, 0);

        var header = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Header("论文库", "导入论文文件后自动提取正文文本、章节结构与元数据（标题、作者、年份、DOI/arXiv、摘要），供单篇分析与多篇对比使用。"),
                toolbar
            }
        };

        var scroll = new ScrollView
        {
            Orientation = ScrollOrientation.Vertical,
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(0, 2, 6, 8),
                Children = { _listHost }
            }
        };

        var root = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            },
            RowSpacing = 14
        };
        root.Add(header, 0, 0);
        root.Add(scroll, 0, 1);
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
            _papers = await S.Papers.ListAsync();
            RebuildList();
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "读取论文库失败：" + ex.Message;
            _statusLabel.TextColor = Ui.Danger;
        }
    }

    private void RebuildList()
    {
        _listHost.Children.Clear();
        if (_papers.Count == 0)
        {
            _listHost.Children.Add(Ui.Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Ui.H3("论文库还是空的"),
                    Ui.Sub("点击上方“导入论文…”选择一个或多个文件（支持 PDF、DOCX、TXT、MD，单文件不超过 200 MB）。扫描版 PDF 若无可提取文本会给出明确提示。"),
                    Ui.Sub("提示：导入的原始文件与解析结果保存在数据目录的 papers/ 下，可离线复用。")
                }
            }));
            return;
        }

        foreach (var paper in _papers)
            _listHost.Children.Add(MakePaperCard(paper));
    }

    private View MakePaperCard(PaperRecord paper)
    {
        var pills = new HorizontalStackLayout { Spacing = 6, VerticalOptions = LayoutOptions.Center };
        pills.Add(Ui.Pill(paper.FileType.TrimStart('.').ToUpperInvariant(), Ui.AccentDark, Ui.AccentSoft));
        if (!string.IsNullOrWhiteSpace(paper.Year)) pills.Add(Ui.Pill(paper.Year!, Ui.Muted, Color.FromArgb("#ECEFF1")));
        if (!string.IsNullOrWhiteSpace(paper.Doi)) pills.Add(Ui.Pill("DOI", Ui.InkSoft, Color.FromArgb("#E8EEF3")));
        if (!string.IsNullOrWhiteSpace(paper.ArxivId)) pills.Add(Ui.Pill("arXiv " + paper.ArxivId, Ui.InkSoft, Color.FromArgb("#E8EEF3")));

        var titleRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 10
        };
        titleRow.Add(new Label
        {
            Text = string.IsNullOrWhiteSpace(paper.Title) ? paper.OriginalFileName : paper.Title,
            FontSize = 15, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink, LineBreakMode = LineBreakMode.WordWrap,
            VerticalOptions = LayoutOptions.Center
        }, 0, 0);
        titleRow.Add(pills, 1, 0);

        var stack = new VerticalStackLayout { Spacing = 7 };
        stack.Add(titleRow);
        stack.Add(Ui.Caption($"{paper.AuthorLine} · {paper.MetaLine} · 导入于 {paper.ImportedAt:yyyy-MM-dd HH:mm}"));

        if (!string.IsNullOrWhiteSpace(paper.Abstract))
        {
            stack.Add(new Label
            {
                Text = "摘要：" + paper.Abstract, FontSize = 13, TextColor = Ui.InkSoft, MaxLines = 3, LineBreakMode = LineBreakMode.TailTruncation
            });
        }
        else
        {
            stack.Add(Ui.Caption("未识别到摘要（不影响分析，模型将直接依据正文）。"));
        }

        // 详情（默认折叠）
        var details = new VerticalStackLayout { Spacing = 4, IsVisible = false };
        details.Add(Ui.Divider(2));
        details.Add(Ui.Caption($"原文件：{paper.OriginalFileName} · {paper.FileSizeBytes / 1024.0 / 1024.0:0.00} MB · {paper.PageCount} 页 · {paper.CharCount:N0} 字符 · {paper.WordCount:N0} 词"));
        if (!string.IsNullOrWhiteSpace(paper.ParserNotes)) details.Add(Ui.Caption("解析说明：" + paper.ParserNotes, Ui.Warn));
        if (paper.Sections.Count > 0)
        {
            details.Add(Ui.Caption("章节结构："));
            foreach (var s in paper.Sections.Take(40))
            {
                var indent = new string('·', Math.Max(0, Math.Min(4, s.Level - 1))) + (s.Level > 1 ? " " : "");
                details.Add(new Label
                {
                    Text = $"{indent}{s.Heading}（约 {s.Text.Length:N0} 字符）",
                    FontSize = 12.5, TextColor = Ui.InkSoft, LineBreakMode = LineBreakMode.WordWrap
                });
            }
            if (paper.Sections.Count > 40) details.Add(Ui.Caption($"… 其余 {paper.Sections.Count - 40} 个章节已省略。"));
        }
        else
        {
            details.Add(Ui.Caption("未识别到章节标题，正文将整体提供给模型。"));
        }

        var detailsBtn = Ui.Small(Ui.Ghost("查看章节"));
        detailsBtn.Clicked += (_, _) =>
        {
            details.IsVisible = !details.IsVisible;
            detailsBtn.Text = details.IsVisible ? "收起章节" : "查看章节";
        };
        var analyzeBtn = Ui.Small(Ui.Primary("单篇分析", (_, _) => Host.StartSingleAnalysis(paper.Id)));
        var sourceBtn = Ui.Small(Ui.Ghost("定位原文件", (_, _) =>
        {
            try { Ui.SelectInExplorer(S.Papers.GetOriginalFilePath(paper)); }
            catch (Exception ex) { Host.ShowStatus("无法定位原文件：" + ex.Message, true); }
        }));
        var deleteBtn = Ui.Small(Ui.DangerButton("删除", async (_, _) => await DeletePaperAsync(paper)));

        stack.Add(new HorizontalStackLayout { Spacing = 8, Children = { analyzeBtn, detailsBtn, sourceBtn, deleteBtn } });
        stack.Add(details);
        return Ui.Card(stack, new Thickness(16, 14));
    }

    private async void OnImportClicked(object? sender, EventArgs e)
    {
        if (_busy) return;
        try
        {
            var fileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                [DevicePlatform.WinUI] = new[] { ".pdf", ".docx", ".txt", ".md", ".markdown" }
            });
            var files = await FilePicker.Default.PickMultipleAsync(new PickOptions
            {
                PickerTitle = "选择论文文件（可多选：PDF / DOCX / TXT / MD）",
                FileTypes = fileTypes
            });
            var list = files?.Where(f => f is not null).ToList() ?? new List<FileResult>();
            if (list.Count == 0) return;

            _busy = true;
            _importBtn.IsEnabled = false;
            var ok = 0;
            var errors = new List<string>();
            for (var i = 0; i < list.Count; i++)
            {
                var file = list[i];
                _statusLabel.Text = $"正在导入 {i + 1}/{list.Count}：{file.FileName} …";
                _statusLabel.TextColor = Ui.Muted;
                try
                {
                    await using var stream = await file.OpenReadAsync();
                    var rec = await S.Papers.ImportAsync(stream, file.FileName);
                    ok++;
                    _statusLabel.Text = $"已导入：{rec.Title}（{rec.PageCount} 页，{rec.Sections.Count} 节，{rec.CharCount:N0} 字符）";
                }
                catch (PaperImportException ex)
                {
                    errors.Add($"{file.FileName}：{ex.Message}");
                    _statusLabel.Text = $"导入失败：{file.FileName}";
                    _statusLabel.TextColor = Ui.Danger;
                }
                catch (Exception ex)
                {
                    errors.Add($"{file.FileName}：{ex.Message}");
                    _statusLabel.Text = $"导入失败：{file.FileName}";
                    _statusLabel.TextColor = Ui.Danger;
                }
            }

            await RefreshAsync();
            var summary = ok > 0 ? $"成功导入 {ok} 篇论文" : "没有导入任何论文";
            if (errors.Count > 0)
            {
                _statusLabel.Text = $"{summary}，{errors.Count} 个失败。";
                _statusLabel.TextColor = Ui.Warn;
                await Host.AlertAsync("导入结果", summary + "。\n\n失败详情：\n" + string.Join("\n", errors.Take(8)));
            }
            else
            {
                _statusLabel.Text = summary + "。";
                _statusLabel.TextColor = Ui.Ok;
                Host.ShowStatus(summary);
            }
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "导入失败：" + ex.Message;
            _statusLabel.TextColor = Ui.Danger;
            await Host.AlertAsync("导入失败", ex.Message);
        }
        finally
        {
            _busy = false;
            _importBtn.IsEnabled = true;
        }
    }

    private async Task DeletePaperAsync(PaperRecord paper)
    {
        try
        {
            var yes = await Host.ConfirmAsync("删除论文", $"确定删除《{paper.Title}》及其解析数据与原文件吗？该操作不可撤销（已生成的分析结果不受影响）。", "删除", "取消");
            if (!yes) return;
            await S.Papers.DeleteAsync(paper.Id);
            Host.ShowStatus("已删除论文：" + paper.ShortTitle);
            _statusLabel.Text = "已删除：" + paper.ShortTitle;
            _statusLabel.TextColor = Ui.Muted;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            await Host.AlertAsync("删除失败", ex.Message);
        }
    }
}
