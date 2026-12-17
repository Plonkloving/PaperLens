using Microsoft.Maui.Controls.Shapes;
using PaperLens.Core.Models;
using PaperLens.Core.Services;

namespace PaperLens.App.Views;

/// <summary>设置：分析选项、论文阅读技能管理（扫描/开关/自定义目录）、数据与存储位置、安全说明。</summary>
public sealed class SettingsView : BaseView
{
    private readonly CheckBox _useSkills = new() { Color = Ui.Accent, VerticalOptions = LayoutOptions.Center };
    private readonly CheckBox _enableInstalled = new() { Color = Ui.Accent, VerticalOptions = LayoutOptions.Center };
    private readonly Entry _maxChunks = Ui.Input("8");
    private readonly Entry _retryCount = Ui.Input("2");
    private readonly Label _analysisStatus = Ui.Caption("");
    private readonly Label _skillStatus = Ui.Caption("");
    private readonly VerticalStackLayout _skillHost = new() { Spacing = 8 };
    private readonly Entry _extraEntry = Ui.Input("例如 D:\\my-skills 或 skills（相对数据目录）");
    private readonly VerticalStackLayout _extraHost = new() { Spacing = 4 };
    private readonly Label _dataPath = new() { FontSize = 12.5, TextColor = Ui.InkSoft, LineBreakMode = LineBreakMode.WordWrap };
    private bool _building;

    public SettingsView(IAppHost host) : base(host)
    {
        // ---------------- 分析选项
        var useSkillsRow = new HorizontalStackLayout
        {
            Spacing = 8,
            Children =
            {
                _useSkills,
                new Label { Text = "分析时优先调用论文阅读技能（内置 + 数据目录 + 自定义目录 + 已安装）", FontSize = 13.5, TextColor = Ui.Ink, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }
            }
        };
        var installedRow = new HorizontalStackLayout
        {
            Spacing = 8,
            Children =
            {
                _enableInstalled,
                new Label { Text = "启用本机已安装的技能（~/.workbuddy-ai/skills 中与论文阅读相关的 skills）", FontSize = 13.5, TextColor = Ui.Ink, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }
            }
        };
        var optGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(new GridLength(12)),
                new ColumnDefinition(GridLength.Star)
            }
        };
        optGrid.Add(Ui.Field("长文分块上限（1–32）", _maxChunks, "论文正文超过“单次输入字符上限”时按章节/长度切块并 map-reduce，最多保留的块数；超过时相邻块会被合并。"), 0, 0);
        optGrid.Add(Ui.Field("网络瞬时错误自动重试次数（0–5）", _retryCount, "对 HTTP 429 / 5xx / 408 与连接错误按指数退避自动重试；认证失败、参数错误不重试。"), 2, 0);

        var analysisCard = new VerticalStackLayout
        {
            Spacing = 12,
            Children =
            {
                Ui.H2("分析选项"),
                useSkillsRow,
                installedRow,
                Ui.Caption("提示词注入型技能会把 SKILL.md 正文作为系统提示词的补充指引（遵循“优先遵循、与证据纪律冲突时以主提示为准”）；外部进程型技能在调用模型前运行并把输出注入提示词。单个技能失败只记录警告，不阻断分析。"),
                optGrid,
                new HorizontalStackLayout
                {
                    Spacing = 10,
                    Children = { Ui.Primary("保存分析选项", OnSaveAnalysisClicked), _analysisStatus }
                }
            }
        };

        // ---------------- 技能管理
        var rescanBtn = Ui.Small(Ui.Secondary("重新扫描技能", (_, _) => _ = ReloadSkillsAsync()));
        var addExtraBtn = Ui.Small(Ui.Secondary("添加目录", OnAddExtraClicked));
        var extraGrid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = 8
        };
        extraGrid.Add(_extraEntry, 0, 0);
        extraGrid.Add(addExtraBtn, 1, 0);
        var skillsCard = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Ui.H2("论文阅读技能"),
                Ui.Sub($"扫描顺序：内置技能（{S.Paths.BuiltinSkillsDir}）→ 数据目录（{S.Paths.SkillsDir}）→ 自定义目录 → 本机已安装（{SkillService.InstalledSkillsRoot}）。同 Id 的定义后者覆盖前者（已安装技能不覆盖已有定义）。"),
                Ui.Sub("扩展方式：① 把带有 SKILL.md 的文件夹放入数据目录 skills/ 或自定义目录即可以提示词注入方式生效；② 需要真正执行外部程序时，在 skill.json 中设置 mode=process 并填写 command / args / timeoutSeconds / outputFile，可选 passLlmEnv=true 注入 LLM_API_KEY、LLM_BASE_URL、LLM_MODEL；输入以 JSON 经 stdin 传入，输出取 stdout 或 outputFile。"),
                new HorizontalStackLayout
                {
                    Spacing = 8,
                    Children =
                    {
                        rescanBtn,
                        Ui.Small(Ui.Ghost("打开数据目录 skills/", (_, _) => Ui.OpenFolder(S.Paths.SkillsDir))),
                        Ui.Small(Ui.Ghost("打开内置技能目录", (_, _) => Ui.OpenFolder(S.Paths.BuiltinSkillsDir))),
                        _skillStatus
                    }
                },
                Ui.Divider(2),
                _skillHost,
                Ui.Divider(2),
                new Label { Text = "自定义技能目录（ExtraRoots）", FontSize = 13, FontAttributes = FontAttributes.Bold, TextColor = Ui.InkSoft },
                extraGrid,
                _extraHost
            }
        };

        // ---------------- 数据与存储
        var dataCard = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Ui.H2("数据与存储"),
                _dataPath,
                Ui.Caption("数据目录解析优先级：命令行参数 --data-dir > 环境变量 PAPERLENS_DATA_DIR > exe 同级存在 portable.flag 时使用 exe 同级 data/ > %LOCALAPPDATA%\\PaperLens。修改后需重启应用生效。"),
                new HorizontalStackLayout
                {
                    Spacing = 8,
                    Children =
                    {
                        Ui.Small(Ui.Ghost("打开数据目录", (_, _) => Ui.OpenFolder(S.Paths.Root))),
                        Ui.Small(Ui.Ghost("打开导出目录", (_, _) => Ui.OpenFolder(S.Paths.ExportsDir))),
                        Ui.Small(Ui.Ghost("打开日志目录", (_, _) => Ui.OpenFolder(S.Paths.LogsDir))),
                        Ui.Small(Ui.Ghost("打开模板目录", (_, _) => Ui.OpenFolder(S.Paths.TemplatesDir)))
                    }
                },
                Ui.Caption("离线演示模式（mock://demo）无需网络与密钥，便于先体验导入、模板、任务、结果导出全流程；接入真实模型请在“模型配置”中填写 API 地址、密钥与模型名称。")
            }
        };

        // ---------------- 关于与安全说明
        var aboutCard = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Ui.H2("安全与关于"),
                Ui.Body($"{AppPaths.AppName} v{AppPaths.AppVersion} · .NET 8 · .NET MAUI（Windows 未打包桌面应用）", 13, Ui.InkSoft, bold: true),
                Ui.Sub("· API 密钥：仅在保存时使用 Windows DPAPI（当前用户）加密写入数据目录 config.json 的 apiKeyProtected 字段；密钥框留空保存不会清除已有密钥；日志自动对 Bearer 令牌脱敏。也可通过环境变量 PAPERLENS_API_KEY / PAPERLENS_BASE_URL 提供，无需写入磁盘。"),
                Ui.Sub("· 分析流程：任务队列串行执行；每个任务在调用模型前先运行匹配的论文阅读技能，再把论文元数据、章节结构与正文（或分块证据笔记）送入模型；结果保存为 results/{id}/meta.json 与 content.md。"),
                Ui.Sub("· 导出：Markdown 直接生成；Word 由内置 OpenXML 生成器写出 .docx；PDF 通过本机 Edge / Chrome 无头打印生成（可用环境变量 PAPERLENS_BROWSER 指定浏览器路径）。")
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
                    Header("设置", "管理分析选项、论文阅读技能（内置与已安装 skills）、数据目录与安全说明。"),
                    Ui.Card(analysisCard),
                    Ui.Card(skillsCard),
                    Ui.Card(dataCard),
                    Ui.Card(aboutCard)
                }
            }
        };

        LoadOptions();
    }

    public override void OnActivated()
    {
        LoadOptions();
        _ = ReloadSkillsAsync();
    }

    private void LoadOptions()
    {
        try
        {
            _building = true;
            var cfg = S.Config.Load();
            _useSkills.IsChecked = cfg.Analysis.UseSkills;
            _enableInstalled.IsChecked = cfg.Skills.EnableInstalledSkills;
            _maxChunks.Text = cfg.Analysis.MaxChunks.ToString();
            _retryCount.Text = cfg.Analysis.RetryCount.ToString();
            _dataPath.Text = "当前数据目录：" + S.Paths.Root;
            RebuildExtraRoots(cfg);
        }
        catch (Exception ex)
        {
            _analysisStatus.Text = "读取配置失败：" + ex.Message;
            _analysisStatus.TextColor = Ui.Danger;
        }
        finally
        {
            _building = false;
        }
    }

    private async void OnSaveAnalysisClicked(object? sender, EventArgs e)
    {
        try
        {
            var cfg = S.Config.Load();
            if (!int.TryParse((_maxChunks.Text ?? "").Trim(), out var maxChunks)) throw new ConfigException("长文分块上限必须是整数（1–32）。");
            if (!int.TryParse((_retryCount.Text ?? "").Trim(), out var retry)) throw new ConfigException("自动重试次数必须是整数（0–5）。");
            cfg.Analysis.UseSkills = _useSkills.IsChecked;
            cfg.Analysis.MaxChunks = maxChunks;
            cfg.Analysis.RetryCount = retry;
            cfg.Skills.EnableInstalledSkills = _enableInstalled.IsChecked;
            var errors = ConfigService.ValidateAll(cfg);
            if (errors.Count > 0) throw new ConfigException(string.Join("；", errors));
            S.Config.Save(cfg);
            _analysisStatus.Text = "已保存并生效";
            _analysisStatus.TextColor = Ui.Ok;
            Host.ShowStatus("分析选项已保存");
            await ReloadSkillsAsync();
        }
        catch (Exception ex)
        {
            _analysisStatus.Text = "保存失败：" + ex.Message;
            _analysisStatus.TextColor = Ui.Danger;
            await Host.AlertAsync("保存失败", ex.Message);
        }
    }

    // ------------------------------------------------------------ 技能列表

    private async Task ReloadSkillsAsync()
    {
        try
        {
            var cfg = S.Config.Load();
            var skills = await Task.Run(() => S.Skills.LoadSkills(cfg));
            _building = true;
            try
            {
                _skillHost.Children.Clear();
                if (skills.Count == 0)
                {
                    _skillHost.Children.Add(Ui.Sub("未扫描到任何技能。可把带 SKILL.md 的技能目录放入数据目录 skills/ 后点击“重新扫描技能”。"));
                    return;
                }
                foreach (var s in skills)
                    _skillHost.Children.Add(MakeSkillRow(s, cfg));
            }
            finally
            {
                _building = false;
            }
        }
        catch (Exception ex)
        {
            _skillStatus.Text = "扫描技能失败：" + ex.Message;
            _skillStatus.TextColor = Ui.Danger;
        }
    }

    private View MakeSkillRow(SkillDefinition s, AppConfig cfg)
    {
        var nameRow = new HorizontalStackLayout { Spacing = 6 };
        nameRow.Add(new Label { Text = s.Name, FontSize = 14, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink, VerticalOptions = LayoutOptions.Center });
        var (ofg, obg) = s.Origin switch
        {
            SkillService.OriginBuiltin => (Ui.AccentDark, Ui.AccentSoft),
            SkillService.OriginUserData => (Color.FromArgb("#2F5D8A"), Color.FromArgb("#E5EEF7")),
            SkillService.OriginExtra => (Color.FromArgb("#5B4B8A"), Color.FromArgb("#EEE8F8")),
            _ => (Ui.Warn, Ui.WarnSoft)
        };
        nameRow.Add(Ui.Pill(s.OriginLabel, ofg, obg));
        nameRow.Add(Ui.Pill(s.ModeLabel, Ui.InkSoft, Color.FromArgb("#E8EEF3")));
        nameRow.Add(Ui.Pill(s.IsPaperReading ? "论文阅读相关" : "非论文相关", s.IsPaperReading ? Ui.Ok : Ui.Muted, s.IsPaperReading ? Ui.OkSoft : Color.FromArgb("#ECEFF1")));
        if (s.Origin == SkillService.OriginInstalled && !cfg.Skills.EnableInstalledSkills)
            nameRow.Add(Ui.Pill("已全局停用", Ui.Danger, Ui.DangerSoft));

        var desc = Ui.Sub(string.IsNullOrWhiteSpace(s.Description) ? "（无描述）" : s.Description);
        var metaText = $"ID：{s.Id}" + (string.IsNullOrWhiteSpace(s.Version) ? "" : $" · v{s.Version}") + $" · 优先级 {s.Priority} · 适用范围：{DescribeAppliesTo(s)}";
        if (s.Mode == "process")
            metaText += $" · 命令：{s.Command} {string.Join(" ", s.Args)} · 超时 {s.TimeoutSeconds} 秒" + (s.PassLlmEnv ? " · 注入 LLM 环境变量" : "");
        var meta = Ui.Caption(metaText);

        var info = new VerticalStackLayout { Spacing = 3, Children = { nameRow, desc, meta } };

        if (!string.IsNullOrWhiteSpace(s.PromptText))
        {
            var promptLabel = new Label
            {
                Text = s.PromptText.Length > 4000 ? s.PromptText[..4000] + "…" : s.PromptText,
                FontSize = 12, TextColor = Ui.InkSoft, LineBreakMode = LineBreakMode.WordWrap, IsVisible = false
            };
            var toggle = Ui.Small(Ui.Ghost("查看提示词内容"));
            var box = new Border
            {
                IsVisible = false, BackgroundColor = Color.FromArgb("#F7F9FA"), Stroke = Ui.Line, StrokeThickness = 1,
                StrokeShape = new RoundRectangle { CornerRadius = 8 }, Padding = new Thickness(10),
                Content = new ScrollView { HeightRequest = 200, Content = promptLabel }
            };
            toggle.Clicked += (_, _) =>
            {
                promptLabel.IsVisible = !promptLabel.IsVisible;
                box.IsVisible = promptLabel.IsVisible;
                toggle.Text = promptLabel.IsVisible ? "收起提示词内容" : "查看提示词内容";
            };
            info.Children.Add(new HorizontalStackLayout { Spacing = 6, Children = { toggle } });
            info.Children.Add(box);
        }
        else if (s.Mode == "process")
        {
            info.Children.Add(Ui.Caption("外部进程型技能：stdin 传入 JSON（skill / taskType / templateId / prompt / papers…），stdout 或 outputFile 作为输出注入提示词。", Ui.Muted));
        }

        var installedGloballyOff = s.Origin == SkillService.OriginInstalled && !cfg.Skills.EnableInstalledSkills;
        var toggleSwitch = new Switch
        {
            IsToggled = s.Enabled,
            IsEnabled = !installedGloballyOff,
            OnColor = Ui.Accent,
            VerticalOptions = LayoutOptions.Start,
            HorizontalOptions = LayoutOptions.End
        };
        toggleSwitch.Toggled += (_, e) =>
        {
            if (_building) return;
            SetSkillEnabled(s, e.Value);
        };

        var grid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 10
        };
        grid.Add(info, 0, 0);
        grid.Add(toggleSwitch, 1, 0);
        return new Border
        {
            BackgroundColor = Colors.White, Stroke = Ui.Line, StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 }, Padding = new Thickness(14, 12), Content = grid
        };
    }

    private void SetSkillEnabled(SkillDefinition s, bool enabled)
    {
        try
        {
            var cfg = S.Config.Load();
            cfg.Skills ??= new SkillsConfig();
            var disabled = new List<string>(cfg.Skills.DisabledSkillIds ?? new List<string>());
            disabled.RemoveAll(id => string.Equals(id, s.Id, StringComparison.OrdinalIgnoreCase));
            if (!enabled) disabled.Add(s.Id);
            cfg.Skills.DisabledSkillIds = disabled.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            S.Config.Save(cfg);
            _skillStatus.Text = $"已{(enabled ? "启用" : "停用")}技能：{s.Name}";
            _skillStatus.TextColor = Ui.Muted;
            Host.ShowStatus(_skillStatus.Text);
        }
        catch (Exception ex)
        {
            _skillStatus.Text = "保存技能开关失败：" + ex.Message;
            _skillStatus.TextColor = Ui.Danger;
            Host.ShowStatus(_skillStatus.Text, true);
            _ = ReloadSkillsAsync();
        }
    }

    private static string DescribeAppliesTo(SkillDefinition s)
    {
        if (s.AppliesTo.Count == 0) return s.IsPaperReading ? "全部论文任务（未声明范围）" : "全部任务（未声明范围）";
        var parts = s.AppliesTo.Select(raw => (raw ?? "").Trim().ToLowerInvariant() switch
        {
            "*" or "all" or "any" => "全部任务",
            "single" or "single:*" => "任一篇分析",
            "single:template1" or "template:template1" => "模板一",
            "single:template2" or "template:template2" => "模板二",
            "single:custom" or "template:custom" => "自定义提示词",
            "compare" or "comparison" or "compare:*" => "多篇对比",
            var other => other
        });
        return string.Join("、", parts.Distinct());
    }

    // ------------------------------------------------------------ 自定义技能目录

    private void RebuildExtraRoots(AppConfig cfg)
    {
        _extraHost.Children.Clear();
        var roots = cfg.Skills.ExtraRoots ?? new List<string>();
        if (roots.Count == 0)
        {
            _extraHost.Children.Add(Ui.Caption("尚未添加自定义技能目录。"));
            return;
        }
        foreach (var root in roots)
        {
            var captured = root;
            var row = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
                ColumnSpacing = 8
            };
            row.Add(new Label { Text = "• " + captured, FontSize = 12.5, TextColor = Ui.InkSoft, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }, 0, 0);
            row.Add(Ui.Small(Ui.DangerButton("移除", (_, _) => RemoveExtraRoot(captured))), 1, 0);
            _extraHost.Children.Add(row);
        }
    }

    private async void OnAddExtraClicked(object? sender, EventArgs e)
    {
        try
        {
            var text = (_extraEntry.Text ?? "").Trim();
            if (text.Length == 0)
            {
                await Host.AlertAsync("请填写目录", "请输入技能目录路径（绝对路径，或相对数据目录的路径）。");
                return;
            }
            var cfg = S.Config.Load();
            cfg.Skills.ExtraRoots ??= new List<string>();
            if (cfg.Skills.ExtraRoots.Any(r => string.Equals(r.Trim(), text, StringComparison.OrdinalIgnoreCase)))
            {
                Host.ShowStatus("该目录已在列表中");
                return;
            }
            cfg.Skills.ExtraRoots.Add(text);
            S.Config.Save(cfg);
            _extraEntry.Text = "";
            RebuildExtraRoots(cfg);
            Host.ShowStatus("已添加自定义技能目录：" + text);
            await ReloadSkillsAsync();
        }
        catch (Exception ex)
        {
            await Host.AlertAsync("添加失败", ex.Message);
        }
    }

    private void RemoveExtraRoot(string root)
    {
        try
        {
            var cfg = S.Config.Load();
            cfg.Skills.ExtraRoots ??= new List<string>();
            cfg.Skills.ExtraRoots.RemoveAll(r => string.Equals(r.Trim(), root.Trim(), StringComparison.OrdinalIgnoreCase));
            S.Config.Save(cfg);
            RebuildExtraRoots(cfg);
            Host.ShowStatus("已移除自定义技能目录：" + root);
            _ = ReloadSkillsAsync();
        }
        catch (Exception ex)
        {
            Host.ShowStatus("移除失败：" + ex.Message, true);
        }
    }
}
