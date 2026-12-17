using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Layouts;
using PaperLens.Core.Models;
using PaperLens.Core.Services;

namespace PaperLens.App.Views;

/// <summary>
/// 笔记中心：本地笔记与批注的新增 / 查看 / 编辑 / 删除（持久化在 notes/ 下，带修订与待同步队列），
/// 支持从分析结果导入、按类型/关键字筛选、批注增删改与索引重建；百度网盘同步开启后可查看待同步状态。
/// </summary>
public sealed class NotesView : BaseView
{
    private static readonly (string Key, string Label)[] Filters =
    {
        ("all", "全部"), (NoteKinds.Note, "笔记"), (NoteKinds.Annotation, "批注"), (NoteKinds.Analysis, "分析结果"), (NoteKinds.Repro, "复现设计")
    };

    private readonly List<NoteSummary> _summaries = new();
    private readonly List<ResultRecord> _results = new();
    private readonly Dictionary<string, Border> _rows = new();
    private readonly Dictionary<string, (Button Btn, string Key)> _filterButtons = new();

    private readonly Label _countLabel = Ui.Caption("");
    private readonly Label _listStatus = Ui.Caption("");
    private readonly Entry _search = Ui.Input("搜索标题 / 内容 / 标签…");
    private readonly VerticalStackLayout _listHost = new() { Spacing = 8 };
    private readonly Picker _resultPicker = new() { Title = "选择要导入的分析结果", FontSize = 12.5, TextColor = Ui.Ink, BackgroundColor = Ui.InputBg, HeightRequest = 36 };

    private readonly Label _emptyRight = new()
    {
        Text = "在左侧选择一条笔记查看与编辑，或点击“新建笔记”“从结果导入”开始。\n\n笔记与批注保存在数据目录 notes/ 下；开启百度网盘同步后会自动进入待同步队列。",
        FontSize = 13.5, TextColor = Ui.Muted, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center,
        LineBreakMode = LineBreakMode.WordWrap, Margin = new Thickness(30)
    };

    private readonly VerticalStackLayout _editorBox = new() { Spacing = 10, IsVisible = false };
    private readonly Entry _titleEntry = Ui.Input("笔记标题");
    private readonly Entry _tagsEntry = Ui.Input("标签（逗号分隔，可选）");
    private readonly Editor _contentEditor;
    private readonly Label _metaLabel = Ui.Caption("");
    private readonly HorizontalStackLayout _pills = new() { Spacing = 6 };
    private readonly Label _saveStatus = Ui.Caption("");
    private readonly Label _annotationsTitle = Ui.H3("批注");
    private readonly VerticalStackLayout _annotationsHost = new() { Spacing = 8 };
    private readonly Button _btnResultJump;

    // 批注表单
    private readonly Entry _annoQuote = MakeSmallEntry("原文引句（可选）");
    private readonly Entry _annoPage = MakeSmallEntry("页码（可选）");
    private readonly Entry _annoSection = MakeSmallEntry("章节路径（可选）");
    private readonly Entry _annoPaper = MakeSmallEntry("关联论文 ID（可选）");
    private readonly Entry _annoResult = MakeSmallEntry("关联结果 ID（可选）");
    private readonly Entry _annoComment = MakeSmallEntry("批注内容（必填）");
    private readonly Button _addAnnoBtn;
    private readonly Button _cancelEditBtn;

    private NoteDocument? _current;
    private string _filter = "all";
    private string? _editingAnnotationId;
    private bool _activated;
    private bool _loading;

    public NotesView(IAppHost host) : base(host)
    {
        _contentEditor = Ui.Editor("Markdown 正文…");
        _contentEditor.HeightRequest = 230;

        // ---------------- 左侧列表卡片
        var refreshLink = Ui.Link("刷新", (_, _) => _ = LoadAllAsync(false));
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
        listHead.Add(Ui.H3("我的笔记"), 0, 0);
        listHead.Add(_countLabel, 1, 0);
        listHead.Add(refreshLink, 2, 0);

        var filterRow = new FlexLayout { Wrap = FlexWrap.Wrap, Direction = FlexDirection.Row, AlignItems = FlexAlignItems.Center };
        foreach (var (key, label) in Filters)
        {
            var captured = key;
            var btn = Ui.Small(Ui.Ghost(label, (_, _) => SetFilter(captured)));
            btn.Margin = new Thickness(0, 0, 6, 6);
            _filterButtons[key] = (btn, key);
            filterRow.Children.Add(btn);
        }

        var newBtn = Ui.Small(Ui.Primary("新建笔记", async (_, _) => await CreateNoteAsync()));
        var rebuildBtn = Ui.Small(Ui.Ghost("重建索引", async (_, _) => await RebuildIndexAsync()));
        var openDirBtn = Ui.Small(Ui.Ghost("打开笔记目录", (_, _) => Ui.OpenFolder(S.Paths.NotesDir)));
        var actionBar = new FlexLayout
        {
            Wrap = FlexWrap.Wrap,
            Direction = FlexDirection.Row,
            AlignItems = FlexAlignItems.Center,
            Children = { WithMargin(newBtn), WithMargin(rebuildBtn), WithMargin(openDirBtn) }
        };

        var importBox = Ui.SoftCard(new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                Ui.Caption("从分析结果导入为笔记（保留结果 ID，便于回查）"),
                _resultPicker,
                Ui.Small(Ui.Secondary("导入所选结果", async (_, _) => await ImportSelectedResultAsync()))
            }
        }, Ui.CardWarm, new Thickness(10, 8));

        var topStack = new VerticalStackLayout
        {
            Spacing = 9,
            Children = { listHead, _search, filterRow, actionBar, _listStatus, importBox }
        };
        var listScrollHost = new ScrollView
        {
            Orientation = ScrollOrientation.Vertical,
            Content = new VerticalStackLayout { Spacing = 8, Padding = new Thickness(0, 2, 6, 6), Children = { _listHost } }
        };
        var leftGrid = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            },
            RowSpacing = 8
        };
        leftGrid.Add(topStack, 0, 0);
        leftGrid.Add(listScrollHost, 0, 1);
        var leftCard = Ui.Card(leftGrid, new Thickness(14));

        // ---------------- 右侧编辑器卡片
        var titleRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };
        titleRow.Add(_titleEntry, 0, 0);
        _btnResultJump = Ui.Small(Ui.Ghost("打开来源结果", (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_current?.ResultId)) Host.OpenResult(_current!.ResultId!);
        }));
        _btnResultJump.IsVisible = false;
        titleRow.Add(_btnResultJump, 1, 0);

        var saveBtn = Ui.Primary("保存笔记", async (_, _) => await SaveNoteAsync());
        var deleteBtn = Ui.DangerButton("删除笔记", async (_, _) => await DeleteNoteAsync());
        var reloadBtn = Ui.Ghost("重新读取", async (_, _) => { if (_current is not null) await LoadNoteAsync(_current.NoteId); });

        _addAnnoBtn = Ui.Small(Ui.Secondary("添加批注", async (_, _) => await SaveAnnotationAsync()));
        _cancelEditBtn = Ui.Small(Ui.Ghost("取消编辑", (_, _) => ResetAnnotationForm()));
        _cancelEditBtn.IsVisible = false;

        var anchorGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 8,
            RowSpacing = 6
        };
        anchorGrid.Add(_annoQuote, 0, 0);
        anchorGrid.Add(_annoPage, 1, 0);
        anchorGrid.Add(_annoSection, 0, 1);
        anchorGrid.Add(_annoPaper, 1, 1);
        anchorGrid.Add(_annoResult, 0, 2);
        anchorGrid.Add(_annoComment, 1, 2);
        anchorGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        anchorGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        anchorGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        _editorBox.Children.Add(titleRow);
        _editorBox.Children.Add(_pills);
        _editorBox.Children.Add(_metaLabel);
        _editorBox.Children.Add(Ui.Field("标签", _tagsEntry, "多个标签用逗号分隔，例如：双时相, 变化检测, 待复现"));
        _editorBox.Children.Add(Ui.Field("正文（Markdown）", _contentEditor));
        _editorBox.Children.Add(new FlexLayout
        {
            Wrap = FlexWrap.Wrap, Direction = FlexDirection.Row, AlignItems = FlexAlignItems.Center,
            Children = { WithMargin(saveBtn), WithMargin(deleteBtn), WithMargin(reloadBtn), WithMargin(_saveStatus) }
        });
        _editorBox.Children.Add(Ui.Divider(4));
        _editorBox.Children.Add(_annotationsTitle);
        _editorBox.Children.Add(Ui.Caption("批注可关联原文引句、页码、章节、论文 ID 或结果 ID；修改批注仅更新批注文字，新增/删除会生成新修订并进入待同步队列。"));
        _editorBox.Children.Add(_annotationsHost);
        _editorBox.Children.Add(Ui.SoftCard(new VerticalStackLayout
        {
            Spacing = 7,
            Children =
            {
                new Label { Text = "新增 / 编辑批注", FontSize = 12.5, FontAttributes = FontAttributes.Bold, TextColor = Ui.InkSoft },
                anchorGrid,
                new HorizontalStackLayout { Spacing = 8, Children = { _addAnnoBtn, _cancelEditBtn } }
            }
        }, Ui.CardWarm, new Thickness(12, 10)));

        var rightHost = new Grid { BackgroundColor = Colors.Transparent };
        rightHost.Add(_emptyRight);
        rightHost.Add(new ScrollView
        {
            Orientation = ScrollOrientation.Vertical,
            Content = new VerticalStackLayout { Padding = new Thickness(0, 0, 6, 8), Children = { _editorBox } }
        });
        var rightCard = Ui.Card(rightHost, new Thickness(18, 14));

        var body = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(new GridLength(320)),
                new ColumnDefinition(GridLength.Star)
            },
            ColumnSpacing = 14
        };
        body.Add(leftCard, 0, 0);
        body.Add(rightCard, 1, 0);

        var root = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto),
                new RowDefinition(GridLength.Star)
            },
            RowSpacing = 12
        };
        root.Add(Header("笔记与批注", "在本地保存可编辑的论文笔记与批注（notes/ 修订存储），支持从分析结果导入、筛选检索与批注管理；开启百度网盘同步后可查看待同步状态。"), 0, 0);
        root.Add(body, 0, 1);
        Content = root;

        _search.TextChanged += (_, _) => RebuildList();
        S.Sync.StatusChanged += snap => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_activated && !_loading) _ = LoadListAsync(true);
        });
        ResetSelectionUi();
    }

    private static Entry MakeSmallEntry(string placeholder)
    {
        var e = Ui.Input(placeholder);
        e.FontSize = 12.5;
        e.HeightRequest = 36;
        return e;
    }

    private static View WithMargin(View v)
    {
        v.Margin = new Thickness(0, 0, 6, 6);
        return v;
    }

    // ------------------------------------------------------------ 激活与加载

    public override void OnActivated()
    {
        _activated = true;
        _ = LoadAllAsync(true);
    }

    private async Task LoadAllAsync(bool selectFirstIfNone)
    {
        _loading = true;
        try
        {
            await LoadResultsAsync();
            await LoadListAsync(false);
            if (_current is not null && _summaries.Any(s => s.NoteId == _current.NoteId))
            {
                // 保持当前编辑内容，仅刷新列表与待同步标记
                MarkSelected(_current.NoteId);
            }
            else if (selectFirstIfNone && _summaries.Count > 0 && _current is null)
            {
                await LoadNoteAsync(_summaries[0].NoteId);
            }
            else if (_current is null)
            {
                ResetSelectionUi();
            }
        }
        catch (Exception ex)
        {
            _listStatus.Text = "加载笔记失败：" + ex.Message;
            _listStatus.TextColor = Ui.Danger;
            Host.ShowStatus("加载笔记失败：" + ex.Message, true);
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task LoadResultsAsync()
    {
        try
        {
            var list = await S.Results.ListAsync();
            _results.Clear();
            _results.AddRange(list);
            var labels = _results.Select((r, i) => $"{i + 1}. {r.DisplayTitle}（{r.KindLabel}）").ToList();
            _resultPicker.ItemsSource = labels;
            if (labels.Count > 0) _resultPicker.SelectedIndex = 0;
            else _resultPicker.SelectedIndex = -1;
        }
        catch (Exception ex)
        {
            S.Log.Warn("加载结果列表（笔记导入）失败：" + ex.Message);
        }
    }

    private async Task LoadListAsync(bool quiet)
    {
        try
        {
            var list = await S.Notes.ListAsync();
            _summaries.Clear();
            _summaries.AddRange(list);
            var pending = _summaries.Count(s => s.PendingSync);
            _countLabel.Text = $"共 {_summaries.Count} 条 · 待同步 {pending}";
            if (pending > 0 && S.Config.Load().Sync.Enabled) _listStatus.Text = $"待同步 {pending} 项，可到“设置 → 百度网盘同步”立即同步。";
            else _listStatus.Text = "";
            RebuildList();
            MarkSelected(_current?.NoteId);
        }
        catch (Exception ex)
        {
            if (!quiet)
            {
                _listStatus.Text = "读取笔记列表失败：" + ex.Message;
                _listStatus.TextColor = Ui.Danger;
            }
            S.Log.Warn("读取笔记列表失败：" + ex.Message);
        }
    }

    private void SetFilter(string key)
    {
        _filter = key;
        foreach (var (k, (btn, _)) in _filterButtons)
        {
            var on = k == key;
            btn.BackgroundColor = on ? Ui.Accent : Colors.White;
            btn.TextColor = on ? Colors.White : Ui.InkSoft;
            btn.BorderColor = on ? Ui.Accent : Ui.Line;
        }
        RebuildList();
    }

    private void RebuildList()
    {
        _rows.Clear();
        _listHost.Children.Clear();
        var keyword = (_search.Text ?? "").Trim();
        var filtered = _summaries.Where(s =>
        {
            if (_filter != "all" && !string.Equals(s.Kind, _filter, StringComparison.OrdinalIgnoreCase)) return false;
            if (keyword.Length == 0) return true;
            return (s.Title ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase)
                   || (s.Preview ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase)
                   || s.Tags.Any(t => (t ?? "").Contains(keyword, StringComparison.OrdinalIgnoreCase));
        }).ToList();

        if (filtered.Count == 0)
        {
            _listHost.Children.Add(new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    Ui.H3(_summaries.Count == 0 ? "还没有笔记" : "没有符合条件的笔记"),
                    Ui.Sub(_summaries.Count == 0
                        ? "点击“新建笔记”开始记录，或在“从分析结果导入”中选择一条结果生成笔记副本。"
                        : "可更换筛选类型或清空搜索关键字。")
                }
            });
            return;
        }
        foreach (var s in filtered)
            _listHost.Children.Add(MakeNoteItem(s));
    }

    private View MakeNoteItem(NoteSummary s)
    {
        var selected = s.NoteId == _current?.NoteId;
        var title = new Label { Text = s.DisplayTitle, FontSize = 13.5, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink, LineBreakMode = LineBreakMode.WordWrap };
        var meta = Ui.Caption($"{s.KindLabel} · {s.UpdatedAt:MM-dd HH:mm}" + (s.AnnotationCount > 0 ? $" · 批注 {s.AnnotationCount}" : ""));
        var pills = new HorizontalStackLayout { Spacing = 5, Margin = new Thickness(0, 3, 0, 0) };
        if (s.PendingSync) pills.Add(Ui.Pill("待同步", Ui.Warn, Ui.WarnSoft));
        if (s.PaperIds.Count > 0) pills.Add(Ui.Pill($"论文 {s.PaperIds.Count}", Ui.Cool, Ui.CoolSoft));
        if (!string.IsNullOrWhiteSpace(s.ResultId)) pills.Add(Ui.Pill("来自结果", Ui.Violet, Ui.VioletSoft));
        if (s.Tags.Count > 0) pills.Add(Ui.Pill("#" + s.Tags[0] + (s.Tags.Count > 1 ? $" +{s.Tags.Count - 1}" : ""), Ui.Muted, Ui.NeutralSoft));

        var stack = new VerticalStackLayout { Spacing = 3, Children = { title, meta } };
        if (!string.IsNullOrWhiteSpace(s.Preview))
        {
            var preview = s.Preview!.Replace("\r", " ").Replace("\n", " ").Trim();
            if (preview.Length > 110) preview = preview[..110] + "…";
            stack.Add(new Label { Text = preview, FontSize = 12, TextColor = Ui.Muted, LineBreakMode = LineBreakMode.WordWrap });
        }
        stack.Add(pills);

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
        tap.Tapped += async (_, _) => await LoadNoteAsync(s.NoteId);
        box.GestureRecognizers.Add(tap);
        _rows[s.NoteId] = box;
        return box;
    }

    private void MarkSelected(string? noteId)
    {
        foreach (var (id, box) in _rows)
        {
            var on = id == noteId;
            box.BackgroundColor = on ? Ui.AccentSoft : Ui.CardWarm;
            box.Stroke = on ? Ui.Accent : Ui.Line;
        }
    }

    private void ResetSelectionUi()
    {
        _current = null;
        _editingAnnotationId = null;
        _editorBox.IsVisible = false;
        _emptyRight.IsVisible = true;
    }

    private async Task LoadNoteAsync(string noteId)
    {
        try
        {
            var doc = await S.Notes.GetAsync(noteId);
            if (doc is null)
            {
                Host.ShowStatus("笔记不存在或已被删除", true);
                await LoadListAsync(true);
                return;
            }
            _current = doc;
            _titleEntry.Text = doc.Title;
            _tagsEntry.Text = string.Join(", ", doc.Tags);
            _contentEditor.Text = doc.ContentMarkdown;
            _saveStatus.Text = "";
            _editorBox.IsVisible = true;
            _emptyRight.IsVisible = false;
            ResetAnnotationForm();
            RenderNoteMeta(doc);
            RenderAnnotations(doc);
            MarkSelected(doc.NoteId);
        }
        catch (Exception ex)
        {
            Host.ShowStatus("读取笔记失败：" + ex.Message, true);
            await Host.AlertAsync("读取笔记失败", ex.Message);
        }
    }

    private void RenderNoteMeta(NoteDocument doc)
    {
        _pills.Children.Clear();
        _pills.Children.Add(Ui.Pill(doc.KindLabel, Ui.AccentDark, Ui.AccentSoft));
        _pills.Children.Add(Ui.Pill("rev " + ShortRev(doc.Revision), Ui.Muted, Ui.NeutralSoft2));
        if (doc.PaperIds.Count > 0) _pills.Children.Add(Ui.Pill($"关联论文 {doc.PaperIds.Count}", Ui.Cool, Ui.CoolSoft));
        if (!string.IsNullOrWhiteSpace(doc.ResultId)) _pills.Children.Add(Ui.Pill("来自分析结果", Ui.Violet, Ui.VioletSoft));
        if (S.NoteStore.HasOutbox(doc.Revision)) _pills.Children.Add(Ui.Pill("待同步", Ui.Warn, Ui.WarnSoft));
        if (doc.Deleted) _pills.Children.Add(Ui.Pill("已删除", Ui.Danger, Ui.DangerSoft));
        _metaLabel.Text = $"创建于 {doc.CreatedAt:yyyy-MM-dd HH:mm} · 更新于 {doc.UpdatedAt:yyyy-MM-dd HH:mm:ss} · 设备 {ShortId(doc.DeviceId)}" +
                          (doc.PaperIds.Count > 0 ? " · 论文：" + string.Join("、", doc.PaperIds) : "");
        _btnResultJump.IsVisible = !string.IsNullOrWhiteSpace(doc.ResultId);
    }

    private void RenderAnnotations(NoteDocument doc)
    {
        _annotationsHost.Children.Clear();
        _annotationsTitle.Text = $"批注（{doc.Annotations.Count}）";
        if (doc.Annotations.Count == 0)
        {
            _annotationsHost.Children.Add(Ui.Caption("还没有批注。填写下方引句 / 位置与批注内容后点击“添加批注”。"));
            return;
        }
        foreach (var a in doc.Annotations)
            _annotationsHost.Children.Add(MakeAnnotationRow(a));
    }

    private View MakeAnnotationRow(NoteAnnotation a)
    {
        var anchorParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(a.Anchor.Quote)) anchorParts.Add("“" + Shorten(a.Anchor.Quote!, 90) + "”");
        if (a.Anchor.Page is not null) anchorParts.Add($"第 {a.Anchor.Page} 页");
        if (!string.IsNullOrWhiteSpace(a.Anchor.SectionPath)) anchorParts.Add("章节：" + a.Anchor.SectionPath);
        if (!string.IsNullOrWhiteSpace(a.Anchor.PaperId)) anchorParts.Add("论文：" + a.Anchor.PaperId);
        if (!string.IsNullOrWhiteSpace(a.Anchor.ResultId)) anchorParts.Add("结果：" + a.Anchor.ResultId);

        var stack = new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                new Label { Text = a.Comment, FontSize = 13, TextColor = Ui.Ink, LineBreakMode = LineBreakMode.WordWrap },
                Ui.Caption((anchorParts.Count > 0 ? string.Join(" · ", anchorParts) + " · " : "") + $"更新于 {a.UpdatedAt:MM-dd HH:mm}")
            }
        };
        var buttons = new HorizontalStackLayout
        {
            Spacing = 4,
            VerticalOptions = LayoutOptions.Start,
            Children =
            {
                Ui.Small(Ui.Ghost("编辑", (_, _) => BeginEditAnnotation(a))),
                Ui.Small(Ui.DangerButton("删除", async (_, _) => await DeleteAnnotationAsync(a)))
            }
        };
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 10
        };
        grid.Add(stack, 0, 0);
        grid.Add(buttons, 1, 0);
        return new Border
        {
            BackgroundColor = Ui.CardWarm,
            Stroke = Ui.Line,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(12, 9),
            Content = grid
        };
    }

    // ------------------------------------------------------------ 新建 / 保存 / 删除笔记

    private async Task CreateNoteAsync()
    {
        try
        {
            var kind = _filter == "all" ? NoteKinds.Note : _filter;
            var doc = await S.Notes.CreateAsync(kind, "未命名笔记", "");
            _current = doc;
            Host.ShowStatus("已新建笔记，可编辑标题与正文后点击“保存笔记”");
            await LoadListAsync(true);
            await LoadNoteAsync(doc.NoteId);
        }
        catch (Exception ex)
        {
            Host.ShowStatus("新建笔记失败：" + ex.Message, true);
            await Host.AlertAsync("新建失败", ex.Message);
        }
    }

    private async Task ImportSelectedResultAsync()
    {
        try
        {
            var idx = _resultPicker.SelectedIndex;
            if (idx < 0 || idx >= _results.Count)
            {
                await Host.AlertAsync("请选择结果", "当前没有可导入的分析结果，或尚未选择。");
                return;
            }
            var rec = _results[idx];
            var doc = await S.Notes.ImportResultAsync(rec.Id);
            Host.ShowStatus($"已从结果《{rec.DisplayTitle}》导入为笔记");
            await LoadListAsync(true);
            await LoadNoteAsync(doc.NoteId);
        }
        catch (Exception ex)
        {
            Host.ShowStatus("导入失败：" + ex.Message, true);
            await Host.AlertAsync("导入失败", ex.Message);
        }
    }

    private async Task SaveNoteAsync()
    {
        if (_current is null) return;
        try
        {
            var tags = (_tagsEntry.Text ?? "")
                .Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
            var updated = await S.Notes.UpdateAsync(_current.NoteId, _titleEntry.Text ?? "", _contentEditor.Text ?? "",
                tags: tags, baseRevision: _current.Revision);
            _current = updated;
            _saveStatus.Text = $"已保存 · {DateTime.Now:HH:mm:ss}（rev {ShortRev(updated.Revision)}）";
            _saveStatus.TextColor = Ui.Ok;
            Host.ShowStatus("笔记已保存");
            RenderNoteMeta(updated);
            await LoadListAsync(true);
        }
        catch (NoteConflictException ex)
        {
            _saveStatus.Text = "保存冲突：" + ex.Message;
            _saveStatus.TextColor = Ui.Danger;
            Host.ShowStatus("笔记保存冲突，请重新读取后再编辑", true);
            await Host.AlertAsync("保存冲突", ex.Message + "\n\n已为你重新读取最新版本，请确认后再次编辑。");
            await LoadNoteAsync(_current!.NoteId);
        }
        catch (Exception ex)
        {
            _saveStatus.Text = "保存失败：" + ex.Message;
            _saveStatus.TextColor = Ui.Danger;
            Host.ShowStatus("保存笔记失败：" + ex.Message, true);
            await Host.AlertAsync("保存失败", ex.Message);
        }
    }

    private async Task DeleteNoteAsync()
    {
        if (_current is null) return;
        var note = _current;
        try
        {
            var yes = await Host.ConfirmAsync("删除笔记", $"确定删除笔记《{note.DisplayTitle}》吗？删除会在同步时以墓碑形式通知其他设备（本地保留墓碑记录）。", "删除", "取消");
            if (!yes) return;
            await S.Notes.DeleteAsync(note.NoteId);
            Host.ShowStatus("已删除笔记：" + note.DisplayTitle);
            _current = null;
            ResetSelectionUi();
            await LoadListAsync(true);
            if (_summaries.Count > 0) await LoadNoteAsync(_summaries[0].NoteId);
        }
        catch (Exception ex)
        {
            Host.ShowStatus("删除笔记失败：" + ex.Message, true);
            await Host.AlertAsync("删除失败", ex.Message);
        }
    }

    private async Task RebuildIndexAsync()
    {
        try
        {
            var index = await S.Notes.RebuildIndexAsync();
            Host.ShowStatus($"笔记索引已重建：{index.Notes.Count} 条");
            await LoadListAsync(true);
        }
        catch (Exception ex)
        {
            Host.ShowStatus("重建索引失败：" + ex.Message, true);
            await Host.AlertAsync("重建索引失败", ex.Message);
        }
    }

    // ------------------------------------------------------------ 批注

    private void BeginEditAnnotation(NoteAnnotation a)
    {
        _editingAnnotationId = a.AnnotationId;
        _annoQuote.Text = a.Anchor.Quote ?? "";
        _annoPage.Text = a.Anchor.Page?.ToString() ?? "";
        _annoSection.Text = a.Anchor.SectionPath ?? "";
        _annoPaper.Text = a.Anchor.PaperId ?? "";
        _annoResult.Text = a.Anchor.ResultId ?? "";
        _annoComment.Text = a.Comment;
        _addAnnoBtn.Text = "保存批注修改";
        _cancelEditBtn.IsVisible = true;
        _annoComment.Focus();
    }

    private void ResetAnnotationForm()
    {
        _editingAnnotationId = null;
        _annoQuote.Text = "";
        _annoPage.Text = "";
        _annoSection.Text = "";
        _annoPaper.Text = "";
        _annoResult.Text = "";
        _annoComment.Text = "";
        _addAnnoBtn.Text = "添加批注";
        _cancelEditBtn.IsVisible = false;
    }

    private async Task SaveAnnotationAsync()
    {
        if (_current is null) return;
        try
        {
            var comment = (_annoComment.Text ?? "").Trim();
            if (comment.Length == 0)
            {
                await Host.AlertAsync("批注内容不能为空", "请在批注内容中填写要记录的内容。");
                return;
            }
            if (!string.IsNullOrWhiteSpace(_editingAnnotationId))
            {
                var updated = await S.Notes.UpdateAnnotationAsync(_current.NoteId, _editingAnnotationId!, comment);
                _current = updated;
                Host.ShowStatus("批注已更新");
                ResetAnnotationForm();
                RenderNoteMeta(updated);
                RenderAnnotations(updated);
                await LoadListAsync(true);
                return;
            }

            int? page = null;
            var pageText = (_annoPage.Text ?? "").Trim();
            if (pageText.Length > 0)
            {
                if (!int.TryParse(pageText, out var p) || p < 1)
                {
                    await Host.AlertAsync("页码无效", "页码应为正整数，或留空。");
                    return;
                }
                page = p;
            }
            var anchor = new NoteAnchor
            {
                Quote = (_annoQuote.Text ?? "").Trim(),
                Page = page,
                SectionPath = NullIfBlank(_annoSection.Text),
                PaperId = NullIfBlank(_annoPaper.Text),
                ResultId = NullIfBlank(_annoResult.Text)
            };
            var (note, _) = await S.Notes.AddAnnotationAsync(_current.NoteId, anchor, comment);
            _current = note;
            Host.ShowStatus("批注已添加");
            ResetAnnotationForm();
            RenderNoteMeta(note);
            RenderAnnotations(note);
            await LoadListAsync(true);
        }
        catch (Exception ex)
        {
            Host.ShowStatus("保存批注失败：" + ex.Message, true);
            await Host.AlertAsync("保存批注失败", ex.Message);
        }
    }

    private async Task DeleteAnnotationAsync(NoteAnnotation a)
    {
        if (_current is null) return;
        try
        {
            var yes = await Host.ConfirmAsync("删除批注", "确定删除这条批注吗？", "删除", "取消");
            if (!yes) return;
            var updated = await S.Notes.DeleteAnnotationAsync(_current.NoteId, a.AnnotationId);
            _current = updated;
            if (_editingAnnotationId == a.AnnotationId) ResetAnnotationForm();
            Host.ShowStatus("批注已删除");
            RenderNoteMeta(updated);
            RenderAnnotations(updated);
            await LoadListAsync(true);
        }
        catch (Exception ex)
        {
            Host.ShowStatus("删除批注失败：" + ex.Message, true);
            await Host.AlertAsync("删除批注失败", ex.Message);
        }
    }

    // ------------------------------------------------------------ 工具

    private static string? NullIfBlank(string? text)
    {
        var t = (text ?? "").Trim();
        return t.Length == 0 ? null : t;
    }

    private static string ShortRev(string? rev)
    {
        var r = rev ?? "";
        return r.Length <= 10 ? r : r[..10] + "…";
    }

    private static string ShortId(string? id)
    {
        var r = id ?? "";
        return r.Length <= 8 ? r : r[..8];
    }

    private static string Shorten(string text, int max)
    {
        var t = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }
}
