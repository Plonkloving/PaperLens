using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Layouts;
using PaperLens.Core.Models;
using PaperLens.Core.Services;
using PaperLens.Core.Services.Netdisk;
using PaperLens.Core.Services.Updates;
using Path = System.IO.Path;

namespace PaperLens.App.Views;

/// <summary>
/// 设置（Claude Desktop 风格卡片流）：工作区切换、百度网盘同步与授权、应用内增量更新、CCFA 提示词包来源与模板恢复、
/// 分析选项、论文阅读技能管理、数据与存储位置、安全说明。
/// </summary>
public sealed class SettingsView : BaseView
{
    private static readonly WorkspaceSwitchMode[] WsModes = { WorkspaceSwitchMode.Migrate, WorkspaceSwitchMode.UseExisting, WorkspaceSwitchMode.NewEmpty };
    private static readonly string[] WsModeLabels =
    {
        "迁移当前数据到新目录（推荐，保留旧目录）",
        "直接使用目标目录已有工作区（缺失元数据时补建）",
        "在目标目录新建空工作区（要求目录为空）"
    };
    private static readonly (string Id, string Name)[] TemplateItems =
    {
        ("template1", TemplateService.Template1Name),
        ("template2", TemplateService.Template2Name),
        ("compare", "多篇对比模板（compare）")
    };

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

    // 工作区
    private readonly Label _wsInfoLabel = new() { FontSize = 12.5, TextColor = Ui.InkSoft, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Picker _wsModePicker = new() { FontSize = 13, TextColor = Ui.Ink, BackgroundColor = Ui.InputBg, HeightRequest = 40 };
    private readonly Label _wsStatus = Ui.Caption("");
    private readonly ProgressBar _wsProgress = new() { Progress = 0, HeightRequest = 6, BackgroundColor = Ui.ProgressBg, ProgressColor = Ui.Accent, IsVisible = false };

    // 百度网盘同步
    private readonly CheckBox _syncEnabled = new() { Color = Ui.Accent, VerticalOptions = LayoutOptions.Center };
    private readonly CheckBox _syncAuto = new() { Color = Ui.Accent, VerticalOptions = LayoutOptions.Center };
    private readonly CheckBox _syncAfterAnalysis = new() { Color = Ui.Accent, VerticalOptions = LayoutOptions.Center };
    private readonly Entry _syncAppName = Ui.Input("PaperLens");
    private readonly Entry _syncAppKey = Ui.Input("百度网盘开放平台 AppKey");
    private readonly Entry _syncSecret = Ui.Input("AppSecretKey（留空保留已保存值）", password: true);
    private readonly Entry _syncRedirect = Ui.Input("oob 或 http://127.0.0.1:port/callback");
    private readonly Picker _syncConflict = new() { FontSize = 13, TextColor = Ui.Ink, BackgroundColor = Ui.InputBg, HeightRequest = 40 };
    private readonly Entry _syncMaxRetries = Ui.Input("4");
    private readonly Label _syncSaveStatus = Ui.Caption("");
    private readonly Label _syncAuthLabel = new() { FontSize = 12.5, TextColor = Ui.InkSoft, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _syncStatusLabel = new() { FontSize = 12.5, TextColor = Ui.InkSoft, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _syncResultLabel = new() { FontSize = 12.5, TextColor = Ui.Muted, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _syncProgressLabel = Ui.Caption("");
    private readonly ProgressBar _syncProgress = new() { Progress = 0, HeightRequest = 6, BackgroundColor = Ui.ProgressBg, ProgressColor = Ui.Accent };
    private readonly Entry _authCode = Ui.Input("粘贴授权码或完整回调 URL");
    private readonly Label _authUrlLabel = new() { FontSize = 11.5, TextColor = Ui.AccentDark, LineBreakMode = LineBreakMode.CharacterWrap, IsVisible = false };
    private readonly Label _authStatus = Ui.Caption("");

    // 更新
    private readonly Entry _updRepo = Ui.Input("owner/repo");
    private readonly Entry _updManifest = Ui.Input("自定义 manifest.json 地址（可选）");
    private readonly CheckBox _updStartup = new() { Color = Ui.Accent, VerticalOptions = LayoutOptions.Center };
    private readonly Label _updCurrent = new() { FontSize = 12.5, TextColor = Ui.InkSoft, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _updStatus = new() { FontSize = 12.5, TextColor = Ui.Muted, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _updDetail = new() { FontSize = 12.5, TextColor = Ui.InkSoft, LineBreakMode = LineBreakMode.WordWrap };
    private readonly Label _updStagedLabel = new() { FontSize = 12.5, TextColor = Ui.InkSoft, LineBreakMode = LineBreakMode.WordWrap };
    private readonly ProgressBar _updProgress = new() { Progress = 0, HeightRequest = 6, BackgroundColor = Ui.ProgressBg, ProgressColor = Ui.Accent, IsVisible = false };
    private readonly Label _updProgressLabel = Ui.Caption("");

    // CCFA 提示词包
    private readonly Label _ccfaInfo = new() { FontSize = 12.5, TextColor = Ui.InkSoft, LineBreakMode = LineBreakMode.WordWrap };
    private readonly VerticalStackLayout _templateHost = new() { Spacing = 8 };

    private UpdateCheckResult? _lastCheck;

    public SettingsView(IAppHost host) : base(host)
    {
        _building = true;
        _wsModePicker.ItemsSource = WsModeLabels.ToList();
        _wsModePicker.SelectedIndex = 0;
        _syncConflict.ItemsSource = new List<string>
        {
            "保留双方版本（keepBoth，推荐）",
            "最新修改优先（latestWins）"
        };
        _syncConflict.SelectedIndex = 0;

        Content = new ScrollView
        {
            Orientation = ScrollOrientation.Vertical,
            Content = new VerticalStackLayout
            {
                Spacing = 16,
                Padding = new Thickness(0, 0, 6, 10),
                Children =
                {
                    Header("设置", "管理本地工作区切换、百度网盘同步与授权、应用内增量更新、CCFA 提示词包来源、分析选项、论文阅读技能、数据目录与安全说明。"),
                    Ui.Card(BuildWorkspaceCard()),
                    Ui.Card(BuildSyncCard()),
                    Ui.Card(BuildUpdateCard()),
                    Ui.Card(BuildCcfaCard()),
                    Ui.Card(BuildAnalysisCard()),
                    Ui.Card(BuildSkillsCard()),
                    Ui.Card(BuildDataCard()),
                    Ui.Card(BuildAboutCard())
                }
            }
        };

        S.Sync.StatusChanged += snap => MainThread.BeginInvokeOnMainThread(() =>
        {
            try { ApplySyncSnapshot(snap); }
            catch (Exception ex) { S.Log.Warn("刷新同步状态显示失败：" + ex.Message); }
        });
        S.Updates.StateChanged += () => MainThread.BeginInvokeOnMainThread(RefreshUpdateUi);

        LoadOptions();
        RenderTemplates();
        RefreshUpdateUi();
        ApplySyncSnapshot(S.Sync.GetSnapshot());
        _building = false;
    }

    public override void OnActivated()
    {
        LoadOptions();
        _ = ReloadSkillsAsync();
        _ = RefreshWorkspaceAsync();
        ApplySyncSnapshot(S.Sync.GetSnapshot());
        RenderTemplates();
        RefreshUpdateUi();
    }

    // ============================================================ 工作区

    private View BuildWorkspaceCard()
    {
        var switchBtn = Ui.Primary("选择目录并切换工作区", async (_, _) => await SwitchWorkspaceAsync());
        var openBtn = Ui.Ghost("打开当前工作区", (_, _) => Ui.OpenFolder(S.Paths.Root));
        var guideBtn = Ui.Ghost("查看引导文件", async (_, _) =>
        {
            try
            {
                var guide = AppPaths.GuideFilePath;
                if (File.Exists(guide)) Ui.OpenFile(guide);
                else
                {
                    Host.ShowStatus("尚无工作区引导文件，当前使用默认/命令行数据目录");
                    await Host.AlertAsync("引导文件位置", "尚未写入工作区引导文件。\n\n引导文件位置：\n" + guide + "\n\n在下方选择目录并切换工作区成功后会自动写入；也可通过 --data-dir 或环境变量 PAPERLENS_DATA_DIR 临时覆盖。");
                }
            }
            catch (Exception ex)
            {
                await Host.AlertAsync("无法打开引导文件", ex.Message);
            }
        });
        var guideFolderBtn = Ui.Ghost("打开引导文件所在目录", (_, _) =>
        {
            try { Ui.OpenFolder(Path.GetDirectoryName(AppPaths.GuideFilePath) ?? S.Paths.Root); }
            catch (Exception ex) { Host.ShowStatus("打开目录失败：" + ex.Message, true); }
        });

        return new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Ui.H2("工作区"),
                Ui.Sub("工作区即本地保存目录（论文、结果、笔记、技能、模板与导出）。可自由切换：迁移（复制当前数据到新目录，默认保留旧目录）、使用已有目录、或新建空工作区；切换会拒绝正在进行的分析/同步，成功后写入引导文件并自动重启生效。"),
                _wsInfoLabel,
                Ui.Field("切换方式", _wsModePicker),
                new FlexLayout
                {
                    Wrap = FlexWrap.Wrap, Direction = FlexDirection.Row, AlignItems = FlexAlignItems.Center,
                    Children = { Gap(switchBtn), Gap(openBtn), Gap(guideBtn), Gap(guideFolderBtn) }
                },
                _wsProgress,
                _wsStatus,
                Ui.Caption("引导文件：%LOCALAPPDATA%\\PaperLens\\workspace.json（可用环境变量 PAPERLENS_WORKSPACE_GUIDE 重定向）。解析优先级：--data-dir > PAPERLENS_DATA_DIR > exe 同级 portable.flag > workspace.json 引导 > 默认 %LOCALAPPDATA%\\PaperLens。百度网盘授权保存在本机 %LOCALAPPDATA%\\PaperLens\\secure\\auth.dat，不随工作区移动。")
            }
        };
    }

    private async Task RefreshWorkspaceAsync()
    {
        try
        {
            var info = await S.Workspace.InspectAsync();
            _wsInfoLabel.Text =
                $"当前工作区：{info.Root}\n" +
                $"来源：{info.ModeSummary} · 元数据：{(info.HasMeta ? "已建立" : "未建立")} · 工作区 ID：{ShortId(info.WorkspaceId)}\n" +
                $"内容：论文 {info.PaperCount} · 结果 {info.ResultCount} · 笔记 {info.NoteCount}（待同步 {info.PendingSyncCount}） · 任务 {info.TaskCount}\n" +
                $"占用：{FormatBytes(info.TotalBytes)} · 磁盘可用：{FormatBytes(info.FreeSpaceBytes)}" +
                (info.IsGuided && !string.IsNullOrWhiteSpace(info.GuidedRoot) ? $"\n引导文件指向：{info.GuidedRoot}" : "");
        }
        catch (Exception ex)
        {
            _wsInfoLabel.Text = "读取工作区信息失败：" + ex.Message;
        }
    }

    private async Task SwitchWorkspaceAsync()
    {
        try
        {
            if (S.Sync.IsSyncing)
            {
                await Host.AlertAsync("暂时不能切换", "百度网盘同步正在进行中，请等待同步结束后再切换工作区。");
                return;
            }
            var active = S.Tasks.Snapshot()
                .Where(t => t.Status is PaperLens.Core.Models.TaskStatus.Queued or PaperLens.Core.Models.TaskStatus.Running)
                .Select(t => t.Title).ToList();
            if (active.Count > 0)
            {
                await Host.AlertAsync("暂时不能切换", "当前有正在执行或排队的分析任务：\n" + string.Join("\n", active) + "\n\n请等待完成或取消后再切换工作区。");
                return;
            }
            var target = await S.FolderPicker.PickFolderAsync(S.Paths.Root, "选择工作区目录");
            if (string.IsNullOrWhiteSpace(target)) return;
            var idx = Math.Clamp(_wsModePicker.SelectedIndex, 0, WsModes.Length - 1);
            var mode = WsModes[idx];
            var yes = await Host.ConfirmAsync("切换工作区",
                $"切换方式：{WsModeLabels[idx]}\n目标目录：{target}\n当前目录：{S.Paths.Root}\n\n" +
                (mode == WorkspaceSwitchMode.Migrate
                    ? "将把当前工作区数据复制到目标目录（默认保留旧目录数据），校验通过后写入引导文件并自动重启应用。"
                    : mode == WorkspaceSwitchMode.UseExisting
                        ? "将直接使用目标目录已有数据（缺失工作区元数据时自动补建），写入引导文件并自动重启应用。"
                        : "要求目标目录为空，将创建全新工作区，写入引导文件并自动重启应用。"),
                "切换并重启", "取消");
            if (!yes) return;
            _wsProgress.IsVisible = true;
            _wsProgress.Progress = 0;
            _wsStatus.Text = "正在切换工作区…";
            _wsStatus.TextColor = Ui.Muted;
            Host.ShowStatus("正在切换工作区…");
            var progress = new Progress<WorkspaceSwitchProgress>(p =>
            {
                _wsProgress.Progress = Math.Clamp(p.Percent / 100.0, 0, 1);
                _wsStatus.Text = $"{p.Percent}% · {p.Step}";
            });
            var result = await S.Workspace.SwitchAsync(target, mode, progress, active);
            _wsProgress.Progress = 1;
            _wsStatus.Text = $"切换成功：{result.Root}（复制 {result.FilesCopied} 个文件，{FormatBytes(result.BytesCopied)}）· {result.Message}";
            _wsStatus.TextColor = Ui.Ok;
            Host.ShowStatus("工作区切换成功，正在重启应用…");
            S.Log.Info($"工作区切换成功：{result.PreviousRoot} → {result.Root}（{result.Mode}，{result.FilesCopied} 个文件，{result.BytesCopied} 字节）");
            var started = WorkspaceService.TryStartNewInstance(result.Root);
            if (started)
            {
                await Task.Delay(450);
                Application.Current?.Quit();
            }
            else
            {
                await Host.AlertAsync("工作区已切换", "已写入工作区引导文件，但未能自动启动新实例。\n\n请手动关闭并重新启动应用，使新工作区生效。\n\n" + result.Message);
            }
        }
        catch (WorkspaceSwitchException ex)
        {
            _wsStatus.Text = "切换失败：" + ex.Message;
            _wsStatus.TextColor = Ui.Danger;
            Host.ShowStatus("切换工作区失败：" + ex.Message, true);
            await Host.AlertAsync("切换工作区失败", ex.Message);
        }
        catch (Exception ex)
        {
            _wsStatus.Text = "切换失败：" + ex.Message;
            _wsStatus.TextColor = Ui.Danger;
            Host.ShowStatus("切换工作区失败：" + ex.Message, true);
            await Host.AlertAsync("切换工作区失败", ex.Message);
        }
        finally
        {
            _wsProgress.IsVisible = false;
        }
    }

    // ============================================================ 百度网盘同步

    private View BuildSyncCard()
    {
        var opt1 = OptionRow(_syncEnabled, "启用百度网盘同步（笔记与批注通过网盘同步保存；本地保留修订缓存，支持离线编辑）");
        var opt2 = OptionRow(_syncAuto, "自动同步（首次全量，之后按远端变更增量下载 / 上传待同步队列）");
        var opt3 = OptionRow(_syncAfterAnalysis, "分析任务完成后自动同步（需同时开启自动同步）");

        var grid1 = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(new GridLength(12)), new ColumnDefinition(GridLength.Star) },
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) },
            RowSpacing = 4
        };
        grid1.Add(Ui.Field("应用名（远端 /apps/{AppName}/ 目录）", _syncAppName), 0, 0);
        grid1.Add(Ui.Field("冲突策略", _syncConflict, "keepBoth：保留双方版本（远端版本生成冲突副本）；latestWins：按更新时间最新优先。"), 2, 0);
        grid1.Add(Ui.Field("AppKey（百度网盘开放平台应用 AppKey）", _syncAppKey), 0, 1);
        grid1.Add(Ui.Field("AppSecretKey（仅本机 DPAPI 加密保存，留空保留已存值）", _syncSecret), 2, 1);
        grid1.Add(Ui.Field("OAuth 重定向地址（RedirectUri）", _syncRedirect, "默认 oob（手动粘贴授权码）；也可填本机回环地址。"), 0, 2);
        grid1.Add(Ui.Field("失败自动重试次数（0–10）", _syncMaxRetries, "仅对网络错误、限流（31034）、5xx 等瞬时错误按退避重试；鉴权失效会先尝试刷新令牌一次。"), 2, 2);

        var saveBtn = Ui.Primary("保存同步设置", async (_, _) => await SaveSyncAsync());
        var authBox = Ui.SoftCard(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                new Label { Text = "百度网盘授权", FontSize = 13.5, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink },
                Ui.Caption("需自备 AppKey / AppSecretKey（本应用不内置任何网盘密钥）。在百度网盘开放平台创建应用后，点击“打开授权页”登录并同意授权，再把页面显示的授权码（或完整回调 URL）粘贴到下方，点击“完成授权”。"),
                _syncAuthLabel,
                new FlexLayout
                {
                    Wrap = FlexWrap.Wrap, Direction = FlexDirection.Row, AlignItems = FlexAlignItems.Center,
                    Children =
                    {
                        Gap(Ui.Small(Ui.Primary("打开授权页", async (_, _) => await OpenAuthorizePageAsync()))),
                        Gap(Ui.Small(Ui.Secondary("完成授权", async (_, _) => await CompleteAuthorizationAsync()))),
                        Gap(Ui.Small(Ui.Ghost("刷新令牌", async (_, _) => await RefreshTokenAsync()))),
                        Gap(Ui.Small(Ui.DangerButton("清除授权", async (_, _) => await ClearAuthorizationAsync())))
                    }
                },
                _authUrlLabel,
                _authCode,
                _authStatus,
                Ui.Caption("令牌仅通过 Windows DPAPI 加密保存在本机 %LOCALAPPDATA%\\PaperLens\\secure\\auth.dat（不随工作区移动，不写入日志、不进入仓库）；上方的 AppSecretKey 仅以 DPAPI 加密形式写入 config.json。")
            }
        }, Ui.CardWarm, new Thickness(14, 12));

        var syncBox = Ui.SoftCard(new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                new Label { Text = "同步状态", FontSize = 13.5, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink },
                _syncStatusLabel,
                _syncProgress,
                _syncProgressLabel,
                new FlexLayout
                {
                    Wrap = FlexWrap.Wrap, Direction = FlexDirection.Row, AlignItems = FlexAlignItems.Center,
                    Children =
                    {
                        Gap(Ui.Small(Ui.Primary("立即全量同步", async (_, _) => await RunSyncAsync(SyncMode.Full)))),
                        Gap(Ui.Small(Ui.Secondary("增量同步", async (_, _) => await RunSyncAsync(SyncMode.Incremental)))),
                        Gap(Ui.Small(Ui.Ghost("打开同步目录", (_, _) => Ui.OpenFolder(S.Paths.SyncDir)))),
                        Gap(Ui.Small(Ui.Ghost("打开笔记目录", (_, _) => Ui.OpenFolder(S.Paths.NotesDir))))
                    }
                },
                _syncResultLabel
            }
        }, Ui.CardWarm, new Thickness(14, 12));

        return new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Ui.H2("百度网盘同步"),
                Ui.Sub("本地仍保留完整的笔记修订缓存与待同步队列（sync/outbox），重启或离线期间不丢失；同步时从远端增量拉取缺失修订、上传本地待同步修订，并按所选冲突策略收敛分叉。"),
                opt1, opt2, opt3,
                grid1,
                new HorizontalStackLayout { Spacing = 10, Children = { saveBtn, _syncSaveStatus } },
                authBox,
                syncBox
            }
        };
    }

    private static View OptionRow(CheckBox box, string text)
    {
        return new HorizontalStackLayout
        {
            Spacing = 8,
            Children =
            {
                box,
                new Label { Text = text, FontSize = 13, TextColor = Ui.Ink, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }
            }
        };
    }

    private void LoadSyncForm(AppConfig cfg)
    {
        var s = cfg.Sync ?? new SyncConfig();
        _syncEnabled.IsChecked = s.Enabled;
        _syncAuto.IsChecked = s.AutoSync;
        _syncAfterAnalysis.IsChecked = s.SyncAfterAnalysis;
        _syncAppName.Text = string.IsNullOrWhiteSpace(s.AppName) ? "PaperLens" : s.AppName;
        _syncAppKey.Text = s.AppKey ?? "";
        _syncSecret.Text = "";
        _syncRedirect.Text = string.IsNullOrWhiteSpace(s.RedirectUri) ? "oob" : s.RedirectUri;
        _syncConflict.SelectedIndex = string.Equals(s.ConflictPolicy, SyncConflictPolicies.LatestWins, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _syncMaxRetries.Text = s.MaxRetries.ToString();
        _syncSaveStatus.Text = !string.IsNullOrWhiteSpace(s.AppSecretKeyProtected)
            ? "AppSecretKey：已保存（DPAPI 加密）；留空保存不会清除"
            : "AppSecretKey：尚未保存";
        _syncSaveStatus.TextColor = Ui.Muted;
    }

    private async Task SaveSyncAsync()
    {
        try
        {
            var cfg = S.Config.Load();
            cfg.Sync.Enabled = _syncEnabled.IsChecked;
            cfg.Sync.AutoSync = _syncAuto.IsChecked;
            cfg.Sync.SyncAfterAnalysis = _syncAfterAnalysis.IsChecked;
            cfg.Sync.AppName = ((_syncAppName.Text ?? "").Trim().Length == 0 ? "PaperLens" : (_syncAppName.Text ?? "").Trim());
            cfg.Sync.AppKey = (_syncAppKey.Text ?? "").Trim();
            var redirect = (_syncRedirect.Text ?? "").Trim();
            cfg.Sync.RedirectUri = redirect.Length == 0 ? "oob" : redirect;
            cfg.Sync.ConflictPolicy = _syncConflict.SelectedIndex == 1 ? SyncConflictPolicies.LatestWins : SyncConflictPolicies.KeepBoth;
            if (!int.TryParse((_syncMaxRetries.Text ?? "").Trim(), out var retries))
                throw new ConfigException("失败重试次数必须是整数（0–10）。");
            cfg.Sync.MaxRetries = retries;
            var secret = (_syncSecret.Text ?? "").Trim();
            if (secret.Length > 0) cfg.Sync.AppSecretKey = secret;

            var errors = new List<string>();
            ConfigService.ValidateSync(cfg.Sync, errors);
            if (errors.Count > 0) throw new ConfigException(string.Join("；", errors));

            S.Config.Save(cfg);
            _syncSecret.Text = "";
            _syncSaveStatus.Text = secret.Length > 0 ? "已保存同步设置（AppSecretKey 已用 DPAPI 加密保存）" : "已保存同步设置（密钥沿用已保存值）";
            _syncSaveStatus.TextColor = Ui.Ok;
            Host.ShowStatus("百度网盘同步设置已保存");
            ApplySyncSnapshot(S.Sync.GetSnapshot());
        }
        catch (Exception ex)
        {
            _syncSaveStatus.Text = "保存失败：" + ex.Message;
            _syncSaveStatus.TextColor = Ui.Danger;
            Host.ShowStatus("保存同步设置失败：" + ex.Message, true);
            await Host.AlertAsync("保存同步设置失败", ex.Message);
        }
    }

    private void ApplySyncSnapshot(SyncStatusSnapshot snap)
    {
        var lines = new List<string>();
        lines.Add("状态：" + (string.IsNullOrWhiteSpace(snap.Summary) ? "尚未同步" : snap.Summary));
        lines.Add($"同步开关：{(snap.Enabled ? "已启用" : "未启用")} · 自动同步：{(snap.AutoSync ? "开启" : "关闭")} · 冲突策略：{snap.ConflictPolicyLabel} · 待同步队列：{snap.PendingCount} 项");
        if (snap.LastSyncAt is not null)
            lines.Add($"上次同步：{snap.LastSyncAt:yyyy-MM-dd HH:mm:ss}（推送 {snap.LastPushed} · 拉取 {snap.LastPulled} · 冲突 {snap.LastConflicts}）");
        if (!string.IsNullOrWhiteSpace(snap.LastError)) lines.Add("最近错误：" + snap.LastError);
        _syncStatusLabel.Text = string.Join("\n", lines);
        _syncStatusLabel.TextColor = snap.NeedsReauthorize || (!string.IsNullOrWhiteSpace(snap.LastError) && !snap.IsSyncing) ? Ui.Danger : Ui.InkSoft;

        try
        {
            var auth = S.BaiduAuth.GetStatus();
            _syncAuthLabel.Text = "授权状态：" + auth.Summary;
        }
        catch (Exception ex)
        {
            _syncAuthLabel.Text = "读取授权状态失败：" + ex.Message;
        }

        if (snap.IsSyncing)
        {
            _syncProgress.Progress = Math.Clamp(snap.Percent / 100.0, 0, 1);
            _syncProgressLabel.Text = $"{snap.Percent:0}% · {snap.Step}";
        }
        else
        {
            _syncProgress.Progress = 0;
            if (_syncProgressLabel.Text.StartsWith("准备") || _syncProgressLabel.Text.Contains("% · ", StringComparison.Ordinal))
                _syncProgressLabel.Text = "";
        }
    }

    private async Task OpenAuthorizePageAsync()
    {
        try
        {
            var cfg = S.Config.Load();
            var appKey = (cfg.Sync.AppKey ?? "").Trim();
            if (appKey.Length == 0)
            {
                await Host.AlertAsync("缺少 AppKey", "请先填写百度网盘开放平台应用的 AppKey 与 AppSecretKey，并点击“保存同步设置”，再打开授权页。");
                return;
            }
            var redirect = string.IsNullOrWhiteSpace(cfg.Sync.RedirectUri) ? "oob" : cfg.Sync.RedirectUri.Trim();
            var url = BaiduAuthService.BuildAuthorizeUrl(appKey, redirect);
            _authUrlLabel.Text = url;
            _authUrlLabel.IsVisible = true;
            try { await Clipboard.Default.SetTextAsync(url); } catch { /* 剪贴板不可用忽略 */ }
            Ui.OpenUrl(url);
            _authStatus.Text = "已尝试打开浏览器并复制授权链接；若浏览器未打开，请复制上方链接到浏览器访问。";
            _authStatus.TextColor = Ui.Muted;
            Host.ShowStatus("已生成授权链接（已复制到剪贴板）");
        }
        catch (Exception ex)
        {
            _authStatus.Text = "生成授权链接失败：" + ex.Message;
            _authStatus.TextColor = Ui.Danger;
            await Host.AlertAsync("生成授权链接失败", ex.Message);
        }
    }

    private async Task CompleteAuthorizationAsync()
    {
        try
        {
            var cfg = S.Config.Load();
            var appKey = (cfg.Sync.AppKey ?? "").Trim();
            var secret = (cfg.Sync.AppSecretKey ?? "").Trim();
            if (appKey.Length == 0 || secret.Length == 0)
            {
                await Host.AlertAsync("缺少应用密钥", "请先填写 AppKey 与 AppSecretKey 并点击“保存同步设置”。AppSecretKey 留空保存时会沿用已加密保存的值。");
                return;
            }
            var code = (_authCode.Text ?? "").Trim();
            if (code.Length == 0)
            {
                await Host.AlertAsync("缺少授权码", "请将百度授权页显示的授权码或完整回调 URL 粘贴到输入框中。");
                return;
            }
            var redirect = string.IsNullOrWhiteSpace(cfg.Sync.RedirectUri) ? "oob" : cfg.Sync.RedirectUri.Trim();
            _authStatus.Text = "正在用授权码换取访问令牌…";
            _authStatus.TextColor = Ui.Muted;
            var status = await S.BaiduAuth.ExchangeCodeAsync(appKey, secret, code, redirect);
            _authCode.Text = "";
            _authStatus.Text = "授权成功：" + status.Summary;
            _authStatus.TextColor = Ui.Ok;
            Host.ShowStatus("百度网盘授权成功");
            ApplySyncSnapshot(S.Sync.GetSnapshot());
        }
        catch (BaiduAuthException ex)
        {
            _authStatus.Text = "授权失败：" + ex.Message;
            _authStatus.TextColor = Ui.Danger;
            Host.ShowStatus("百度网盘授权失败：" + ex.Message, true);
            await Host.AlertAsync("授权失败", ex.Message);
        }
        catch (Exception ex)
        {
            _authStatus.Text = "授权失败：" + ex.Message;
            _authStatus.TextColor = Ui.Danger;
            Host.ShowStatus("百度网盘授权失败：" + ex.Message, true);
            await Host.AlertAsync("授权失败", ex.Message);
        }
    }

    private async Task RefreshTokenAsync()
    {
        try
        {
            var cfg = S.Config.Load();
            var appKey = (cfg.Sync.AppKey ?? "").Trim();
            var secret = (cfg.Sync.AppSecretKey ?? "").Trim();
            if (appKey.Length == 0 || secret.Length == 0)
            {
                await Host.AlertAsync("缺少应用密钥", "请先填写 AppKey 与 AppSecretKey 并点击“保存同步设置”。");
                return;
            }
            _authStatus.Text = "正在刷新访问令牌…";
            _authStatus.TextColor = Ui.Muted;
            var status = await S.BaiduAuth.RefreshAsync(appKey, secret);
            _authStatus.Text = "刷新成功：" + status.Summary;
            _authStatus.TextColor = Ui.Ok;
            Host.ShowStatus("百度网盘令牌已刷新");
            ApplySyncSnapshot(S.Sync.GetSnapshot());
        }
        catch (BaiduAuthException ex)
        {
            _authStatus.Text = "刷新令牌失败：" + ex.Message;
            _authStatus.TextColor = Ui.Danger;
            Host.ShowStatus("刷新令牌失败：" + ex.Message, true);
            await Host.AlertAsync("刷新令牌失败", ex.Message);
        }
        catch (Exception ex)
        {
            _authStatus.Text = "刷新令牌失败：" + ex.Message;
            _authStatus.TextColor = Ui.Danger;
            await Host.AlertAsync("刷新令牌失败", ex.Message);
        }
    }

    private async Task ClearAuthorizationAsync()
    {
        try
        {
            var yes = await Host.ConfirmAsync("清除授权", "确定清除本机保存的百度网盘授权令牌吗？清除后需重新授权才能同步（本地笔记不受影响）。", "清除", "取消");
            if (!yes) return;
            S.BaiduAuth.ClearAuthorization();
            _authStatus.Text = "已清除本机保存的百度网盘授权。";
            _authStatus.TextColor = Ui.Muted;
            Host.ShowStatus("已清除百度网盘授权");
            ApplySyncSnapshot(S.Sync.GetSnapshot());
        }
        catch (Exception ex)
        {
            _authStatus.Text = "清除授权失败：" + ex.Message;
            _authStatus.TextColor = Ui.Danger;
            await Host.AlertAsync("清除授权失败", ex.Message);
        }
    }

    private async Task RunSyncAsync(SyncMode mode)
    {
        if (S.Sync.IsSyncing)
        {
            Host.ShowStatus("同步正在进行中，请稍候", true);
            return;
        }
        try
        {
            _syncProgressLabel.Text = mode == SyncMode.Full ? "准备全量同步…" : "准备增量同步…";
            _syncResultLabel.Text = "";
            _syncResultLabel.TextColor = Ui.Muted;
            var progress = new Progress<SyncProgress>(p =>
            {
                _syncProgress.Progress = Math.Clamp(p.Percent / 100.0, 0, 1);
                _syncProgressLabel.Text = $"{p.Percent:0}% · {p.Step}";
            });
            Host.ShowStatus(mode == SyncMode.Full ? "开始全量同步…" : "开始增量同步…");
            var result = await S.Sync.SyncAsync(mode, progress);
            _syncResultLabel.Text = $"[{DateTime.Now:HH:mm:ss}] {result.Message}" +
                                   (result.Succeeded ? $"（推送 {result.Pushed} · 拉取 {result.Pulled} · 冲突 {result.Conflicts}）" : "");
            _syncResultLabel.TextColor = result.Succeeded ? Ui.Ok : result.Canceled ? Ui.Muted : Ui.Danger;
            Host.ShowStatus(result.Succeeded ? "同步完成" : "同步未完成：" + result.Message, !result.Succeeded && !result.Canceled);
            ApplySyncSnapshot(S.Sync.GetSnapshot());
            if (result.NeedsReauthorize)
                await Host.AlertAsync("需要重新授权", "百度网盘授权已失效或已被撤销，请重新点击“打开授权页”并完成授权。\n\n" + result.Message);
        }
        catch (Exception ex)
        {
            _syncResultLabel.Text = "同步异常：" + ex.Message;
            _syncResultLabel.TextColor = Ui.Danger;
            Host.ShowStatus("同步失败：" + ex.Message, true);
            await Host.AlertAsync("同步失败", ex.Message);
        }
    }

    // ============================================================ 应用内更新

    private View BuildUpdateCard()
    {
        var grid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(new GridLength(12)), new ColumnDefinition(GridLength.Star) },
            RowSpacing = 4
        };
        grid.Add(Ui.Field("GitHub 发布仓库（owner/repo）", _updRepo, "默认 Plonkloving/PaperLens；更新清单地址为 https://github.com/{repo}/releases/latest/download/manifest.json"), 0, 0);
        grid.Add(Ui.Field("自定义清单地址（可选）", _updManifest, "填写后会覆盖默认地址，需为 https 地址并配合本应用内置公钥验签。"), 2, 0);

        var saveBtn = Ui.Ghost("保存更新设置", async (_, _) => await SaveUpdateAsync());
        var checkBtn = Ui.Primary("检查更新", async (_, _) => await CheckUpdateAsync());
        var downloadBtn = Ui.Secondary("下载并暂存", async (_, _) => await DownloadStageAsync());
        var applyBtn = Ui.Primary("应用更新并重启", async (_, _) => await ApplyUpdateAsync());
        var discardBtn = Ui.DangerButton("丢弃暂存", async (_, _) => await DiscardStagedAsync());

        return new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Ui.H2("应用内增量更新"),
                Ui.Sub("从 GitHub Releases 读取带签名的 manifest.json，校验 RSA-PSS/SHA-256 签名后下载全量或增量包到 updates-stage/；点击“应用更新并重启”会退出应用，由同目录的 PaperLens.Updater.exe 备份当前版本、校验并替换文件（增量包按 delete.txt 删除旧文件），失败自动回滚，成功后重新启动主程序。"),
                grid,
                OptionRow(_updStartup, "启动时后台检查更新（不阻塞启动，发现新版本会在侧栏与状态栏提示）"),
                _updCurrent,
                new FlexLayout
                {
                    Wrap = FlexWrap.Wrap, Direction = FlexDirection.Row, AlignItems = FlexAlignItems.Center,
                    Children = { Gap(saveBtn), Gap(checkBtn), Gap(downloadBtn), Gap(applyBtn), Gap(discardBtn) }
                },
                _updProgress,
                _updProgressLabel,
                _updStatus,
                _updDetail,
                _updStagedLabel,
                Ui.Caption("安全说明：更新器与主程序都只信任内置公钥对应的发布私钥签名（RSA-PSS + SHA-256）；签名不通过、大小或 SHA-256 不匹配的更新包会被拒绝。发布私钥只保存在发布者本机，不进入仓库、安装包或日志。更新失败时更新器会用备份回滚。")
            }
        };
    }

    private void RefreshUpdateUi()
    {
        try
        {
            _updCurrent.Text = $"当前版本：v{S.Update.CurrentVersion} · 内置验签公钥指纹：{S.Update.PublicKeyFingerprint}";
            var staged = S.Update.GetStaged();
            _updStagedLabel.Text = staged is null
                ? "暂存区：暂无待应用的更新包。"
                : $"暂存区：v{staged.FromVersion} → v{staged.ToVersion} · {(string.Equals(staged.PackageKind, "delta", StringComparison.OrdinalIgnoreCase) ? "增量包" : "全量包")} · {UpdateService.FormatSize(staged.Size)} · SHA-256 {ShortHash(staged.Sha256)} · 暂存于 {staged.StagedAt:yyyy-MM-dd HH:mm:ss}";
            var r = S.Updates.LastResult;
            if (r is not null && _lastCheck is null) _lastCheck = r;
            if (S.Updates.IsChecking)
            {
                _updStatus.Text = "正在检查更新…";
                _updStatus.TextColor = Ui.Muted;
            }
            else if (!string.IsNullOrWhiteSpace(S.Updates.LastError))
            {
                _updStatus.Text = "更新检查失败：" + S.Updates.LastError;
                _updStatus.TextColor = Ui.Danger;
            }
            else if (r is not null)
            {
                _updStatus.Text = $"最近检查：{S.Updates.LastCheckedAt:yyyy-MM-dd HH:mm:ss} · {r.Message}";
                _updStatus.TextColor = r.Available ? Ui.Ok : Ui.Muted;
                ShowCheckDetail(r);
            }
        }
        catch (Exception ex)
        {
            _updStatus.Text = "读取更新状态失败：" + ex.Message;
            _updStatus.TextColor = Ui.Danger;
        }
    }

    private void ShowCheckDetail(UpdateCheckResult r)
    {
        if (!r.Available)
        {
            _updDetail.Text = string.IsNullOrWhiteSpace(r.Message) ? $"当前版本 v{r.CurrentVersion} 已是最新版本。" : r.Message;
            return;
        }
        _updDetail.Text =
            $"发现新版本 v{r.LatestVersion}（当前 v{r.CurrentVersion}）\n" +
            $"清单验签：{(r.SignatureVerified ? "通过（RSA-PSS / SHA-256）" : "未通过")} · 公钥指纹 {r.SigningKeyFingerprint}\n" +
            $"更新包：{r.AssetName}（{(r.IsDelta ? "增量包" : "全量包")}，{UpdateService.FormatSize(r.Size)}）\n" +
            $"SHA-256：{r.Sha256}\n" +
            $"下载地址：{r.DownloadUrl}\n" +
            (string.IsNullOrWhiteSpace(r.Message) ? "" : r.Message);
    }

    private void LoadUpdateForm(AppConfig cfg)
    {
        var u = cfg.Update ?? new UpdateConfig();
        _updRepo.Text = string.IsNullOrWhiteSpace(u.Repository) ? "Plonkloving/PaperLens" : u.Repository;
        _updManifest.Text = u.ManifestUrl ?? "";
        _updStartup.IsChecked = u.CheckOnStartup;
    }

    private async Task SaveUpdateAsync()
    {
        try
        {
            var cfg = S.Config.Load();
            cfg.Update.Repository = ((_updRepo.Text ?? "").Trim().Length == 0 ? "Plonkloving/PaperLens" : (_updRepo.Text ?? "").Trim());
            cfg.Update.ManifestUrl = (_updManifest.Text ?? "").Trim();
            cfg.Update.CheckOnStartup = _updStartup.IsChecked;
            var errors = new List<string>();
            ConfigService.ValidateUpdate(cfg.Update, errors);
            if (errors.Count > 0) throw new ConfigException(string.Join("；", errors));
            S.Config.Save(cfg);
            _updStatus.Text = "更新设置已保存。";
            _updStatus.TextColor = Ui.Ok;
            Host.ShowStatus("更新设置已保存");
        }
        catch (Exception ex)
        {
            _updStatus.Text = "保存更新设置失败：" + ex.Message;
            _updStatus.TextColor = Ui.Danger;
            Host.ShowStatus("保存更新设置失败：" + ex.Message, true);
            await Host.AlertAsync("保存更新设置失败", ex.Message);
        }
    }

    private async Task CheckUpdateAsync()
    {
        try
        {
            _updStatus.Text = "正在检查更新（获取并验证 manifest.json）…";
            _updStatus.TextColor = Ui.Muted;
            _updDetail.Text = "";
            Host.ShowStatus("正在检查更新…");
            var r = await S.Updates.CheckAsync(true);
            _lastCheck = r;
            if (r is null)
            {
                _updStatus.Text = "检查更新失败：" + (string.IsNullOrWhiteSpace(S.Updates.LastError) ? "未知错误" : S.Updates.LastError);
                _updStatus.TextColor = Ui.Danger;
                Host.ShowStatus("检查更新失败", true);
                return;
            }
            _updStatus.Text = $"检查完成：{r.Message}";
            _updStatus.TextColor = r.Available ? Ui.Ok : Ui.Muted;
            ShowCheckDetail(r);
            Host.ShowStatus(r.Available ? $"发现新版本 v{r.LatestVersion}" : "当前已是最新版本");
        }
        catch (Exception ex)
        {
            _updStatus.Text = "检查更新失败：" + ex.Message;
            _updStatus.TextColor = Ui.Danger;
            Host.ShowStatus("检查更新失败：" + ex.Message, true);
        }
    }

    private async Task DownloadStageAsync()
    {
        var check = _lastCheck ?? S.Updates.LastResult;
        if (check is null || !check.Available)
        {
            await Host.AlertAsync("请先检查更新", "尚未发现可用更新。请先点击“检查更新”，确认存在新版本并已通过签名验证。");
            return;
        }
        try
        {
            _updProgress.IsVisible = true;
            _updProgress.Progress = 0;
            _updProgressLabel.Text = "准备下载更新包…";
            Host.ShowStatus($"开始下载更新包：{check.AssetName}");
            var progress = new Progress<UpdateProgress>(p =>
            {
                _updProgress.Progress = Math.Clamp(p.Percent / 100.0, 0, 1);
                _updProgressLabel.Text = $"{p.Percent}% · {p.Step}" +
                                         (p.TotalBytes > 0 ? $"（{UpdateService.FormatSize(p.BytesReceived)} / {UpdateService.FormatSize(p.TotalBytes)}）" : "");
            });
            var staged = await S.Update.DownloadAndStageAsync(check, progress);
            _updProgress.Progress = 1;
            _updStatus.Text = $"更新包已下载并暂存：v{staged.FromVersion} → v{staged.ToVersion}（{(string.Equals(staged.PackageKind, "delta", StringComparison.OrdinalIgnoreCase) ? "增量包" : "全量包")}），大小与 SHA-256 已校验通过。";
            _updStatus.TextColor = Ui.Ok;
            Host.ShowStatus("更新包已暂存，可点击“应用更新并重启”");
            RefreshUpdateUi();
        }
        catch (UpdateException ex)
        {
            _updStatus.Text = "下载更新包失败：" + ex.Message;
            _updStatus.TextColor = Ui.Danger;
            Host.ShowStatus("下载更新包失败：" + ex.Message, true);
            await Host.AlertAsync("下载更新包失败", ex.Message);
        }
        catch (Exception ex)
        {
            _updStatus.Text = "下载更新包失败：" + ex.Message;
            _updStatus.TextColor = Ui.Danger;
            Host.ShowStatus("下载更新包失败：" + ex.Message, true);
            await Host.AlertAsync("下载更新包失败", ex.Message);
        }
        finally
        {
            _updProgress.IsVisible = false;
            _updProgressLabel.Text = "";
        }
    }

    private async Task ApplyUpdateAsync()
    {
        try
        {
            var staged = S.Update.GetStaged();
            if (staged is null)
            {
                await Host.AlertAsync("没有待应用的更新", "暂存区中没有可应用的更新包。请先“检查更新”并“下载并暂存”。\n\n（若已切换过版本或更新包已被清理，需要重新下载。）");
                return;
            }
            var yes = await Host.ConfirmAsync("应用更新并重启",
                $"即将应用更新：v{staged.FromVersion} → v{staged.ToVersion}（{(string.Equals(staged.PackageKind, "delta", StringComparison.OrdinalIgnoreCase) ? "增量包" : "全量包")}，{UpdateService.FormatSize(staged.Size)}）。\n\n" +
                "应用将退出，由 PaperLens.Updater.exe 等待进程结束后备份当前版本、校验并替换程序文件，随后自动重新启动。若替换失败会自动回滚。\n\n继续吗？",
                "应用并重启", "取消");
            if (!yes) return;
            if (S.Update.LaunchUpdater(staged, out var message))
            {
                Host.ShowStatus("已启动更新器，正在退出应用以完成更新…");
                S.Log.Info("已启动更新器：" + message);
                await Task.Delay(400);
                Application.Current?.Quit();
            }
            else
            {
                _updStatus.Text = "无法启动更新器：" + message;
                _updStatus.TextColor = Ui.Danger;
                Host.ShowStatus("无法启动更新器：" + message, true);
                await Host.AlertAsync("无法启动更新器", message + "\n\n请确认应用安装目录下存在 PaperLens.Updater.exe，且当前目录可写。");
            }
        }
        catch (Exception ex)
        {
            _updStatus.Text = "应用更新失败：" + ex.Message;
            _updStatus.TextColor = Ui.Danger;
            Host.ShowStatus("应用更新失败：" + ex.Message, true);
            await Host.AlertAsync("应用更新失败", ex.Message);
        }
    }

    private async Task DiscardStagedAsync()
    {
        try
        {
            var staged = S.Update.GetStaged();
            if (staged is null)
            {
                Host.ShowStatus("暂存区没有待应用的更新包");
                RefreshUpdateUi();
                return;
            }
            var yes = await Host.ConfirmAsync("丢弃暂存", $"确定丢弃已暂存的更新包 v{staged.FromVersion} → v{staged.ToVersion} 吗？需要时可重新下载。", "丢弃", "取消");
            if (!yes) return;
            S.Update.DiscardStaged();
            _lastCheck = null;
            _updStatus.Text = "已丢弃暂存的更新包。";
            _updStatus.TextColor = Ui.Muted;
            Host.ShowStatus("已丢弃暂存更新包");
            RefreshUpdateUi();
        }
        catch (Exception ex)
        {
            _updStatus.Text = "丢弃暂存失败：" + ex.Message;
            _updStatus.TextColor = Ui.Danger;
            await Host.AlertAsync("丢弃暂存失败", ex.Message);
        }
    }

    // ============================================================ CCFA 提示词包

    private View BuildCcfaCard()
    {
        var openBtn = Ui.Ghost("打开 CCFA 提示词包目录", (_, _) => Ui.OpenFolder(S.Paths.CcfaDir));
        var restoreAllBtn = Ui.Secondary("全部恢复默认模板", async (_, _) => await RestoreAllTemplatesAsync());
        var openTplBtn = Ui.Ghost("打开模板目录", (_, _) => Ui.OpenFolder(S.Paths.TemplatesDir));

        return new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Ui.H2("CCFA 提示词包与默认模板"),
                Ui.Sub("默认分析提示词与追问/复现提示词已全部替换为开源项目 CCFA-Skills（mikubaka88/CCFA-Skills，MIT）的编排适配版本：保留其角色分工与证据纪律，按本系统模板结构映射编译为内置模板与提示词资源（不把整仓原文塞进每次请求）。"),
                _ccfaInfo,
                new FlexLayout
                {
                    Wrap = FlexWrap.Wrap, Direction = FlexDirection.Row, AlignItems = FlexAlignItems.Center,
                    Children = { Gap(openBtn), Gap(openTplBtn), Gap(restoreAllBtn) }
                },
                Ui.Divider(2),
                _templateHost
            }
        };
    }

    private void RenderTemplates()
    {
        try
        {
            var pack = S.Ccfa;
            _ccfaInfo.Text =
                $"提示词包：{pack.PackLabel}\n" +
                $"来源：{pack.Source}\n" +
                $"提交：{pack.Commit} · 许可证：{pack.License}（{pack.LicenseHolder}）\n" +
                $"清单：{pack.Files.Count} 个文件（18 个核心技能、默认模板与追问提示词在构建时编译进程序集）\n" +
                $"归因：{pack.Attribution}\n" +
                $"当前响应记录将写入 CCFA 包版本与调用技能列表；在数据目录 ccfa/ 下保留可查阅的参考技能文件。";

            _templateHost.Children.Clear();
            foreach (var (id, name) in TemplateItems)
            {
                try
                {
                    var st = S.Templates.GetStatus(id);
                    _templateHost.Children.Add(MakeTemplateRow(id, name, st));
                }
                catch (Exception ex)
                {
                    _templateHost.Children.Add(Ui.Caption($"读取模板 {id} 状态失败：{ex.Message}", Ui.Danger));
                }
            }
        }
        catch (Exception ex)
        {
            _ccfaInfo.Text = "读取 CCFA 提示词包信息失败：" + ex.Message;
        }
    }

    private View MakeTemplateRow(string id, string name, TemplateStatus st)
    {
        var left = new VerticalStackLayout
        {
            Spacing = 3,
            Children =
            {
                new HorizontalStackLayout
                {
                    Spacing = 6,
                    Children =
                    {
                        new Label { Text = name, FontSize = 13.5, FontAttributes = FontAttributes.Bold, TextColor = Ui.Ink, VerticalOptions = LayoutOptions.Center },
                        Ui.Pill(st.IsCustomized ? "已自定义" : "默认", st.IsCustomized ? Ui.Warn : Ui.Ok, st.IsCustomized ? Ui.WarnSoft : Ui.OkSoft),
                        Ui.Pill(st.FileName, Ui.Muted, Ui.NeutralSoft2)
                    }
                },
                Ui.Caption(st.Footer),
                Ui.Caption("状态：" + st.Status + " · 包版本 v" + st.PackVersion +
                           (string.IsNullOrWhiteSpace(st.BackupFile) ? "" : " · 最近备份：" + Path.GetFileName(st.BackupFile)))
            }
        };
        var btn = Ui.Small(Ui.Ghost("恢复默认", async (_, _) => await RestoreTemplateAsync(id, name)));
        var grid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 10
        };
        grid.Add(left, 0, 0);
        grid.Add(btn, 1, 0);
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

    private async Task RestoreTemplateAsync(string id, string name)
    {
        try
        {
            var st = S.Templates.GetStatus(id);
            if (!st.IsCustomized)
            {
                Host.ShowStatus($"{name} 当前已是 CCFA 默认模板");
                return;
            }
            var yes = await Host.ConfirmAsync("恢复默认模板", $"确定把《{name}》恢复为 CCFA 默认模板吗？\n\n当前自定义内容会先备份为 templates/ 下的 *.custom-backup-时间戳.md。", "恢复默认", "取消");
            if (!yes) return;
            var after = S.Templates.RestoreDefault(id);
            Host.ShowStatus($"已恢复默认模板：{name}" + (string.IsNullOrWhiteSpace(after.BackupFile) ? "" : $"，原内容备份为 {Path.GetFileName(after.BackupFile)}"));
            RenderTemplates();
        }
        catch (Exception ex)
        {
            Host.ShowStatus("恢复默认模板失败：" + ex.Message, true);
            await Host.AlertAsync("恢复默认模板失败", ex.Message);
        }
    }

    private async Task RestoreAllTemplatesAsync()
    {
        try
        {
            var custom = TemplateItems.Select(t => (t.Id, t.Name, St: S.Templates.GetStatus(t.Id))).Where(x => x.St.IsCustomized).ToList();
            if (custom.Count == 0)
            {
                Host.ShowStatus("三个默认模板当前均为 CCFA 默认内容");
                return;
            }
            var yes = await Host.ConfirmAsync("全部恢复默认模板", $"以下模板已被自定义，将恢复为 CCFA 默认内容（自定义内容会先备份）：\n\n" + string.Join("\n", custom.Select(c => "· " + c.Name)) + "\n\n继续吗？", "全部恢复", "取消");
            if (!yes) return;
            var backups = new List<string>();
            foreach (var c in custom)
            {
                var st = S.Templates.RestoreDefault(c.Id);
                if (!string.IsNullOrWhiteSpace(st.BackupFile)) backups.Add(Path.GetFileName(st.BackupFile!));
            }
            Host.ShowStatus($"已恢复 {custom.Count} 个默认模板" + (backups.Count > 0 ? $"，备份：{string.Join("、", backups)}" : ""));
            RenderTemplates();
        }
        catch (Exception ex)
        {
            Host.ShowStatus("恢复默认模板失败：" + ex.Message, true);
            await Host.AlertAsync("恢复默认模板失败", ex.Message);
        }
    }

    // ============================================================ 分析选项

    private View BuildAnalysisCard()
    {
        var useSkillsRow = OptionRow(_useSkills, "分析时优先调用论文阅读技能（CCFA 默认技能 + 数据目录 + 自定义目录 + 已安装）");
        var installedRow = OptionRow(_enableInstalled, "启用本机已安装的技能（~/.workbuddy-ai/skills 中与论文阅读相关的 skills）");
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

        return new VerticalStackLayout
        {
            Spacing = 11,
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
    }

    // ============================================================ 技能管理

    private View BuildSkillsCard()
    {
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

        return new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Ui.H2("论文阅读技能"),
                Ui.Sub($"扫描顺序：内置技能（{S.Paths.BuiltinSkillsDir}）→ 数据目录（{S.Paths.SkillsDir}）→ 自定义目录 → 本机已安装（{SkillService.InstalledSkillsRoot}）。同 Id 的定义后者覆盖前者（已安装技能不覆盖已有定义）。"),
                Ui.Sub("扩展方式：① 把带有 SKILL.md 的文件夹放入数据目录 skills/ 或自定义目录即可以提示词注入方式生效；② 需要真正执行外部程序时，在 skill.json 中设置 mode=process 并填写 command / args / timeoutSeconds / outputFile，可选 passLlmEnv=true 注入 LLM_API_KEY、LLM_BASE_URL、LLM_MODEL；输入以 JSON 经 stdin 传入，输出取 stdout 或 outputFile。"),
                new FlexLayout
                {
                    Wrap = FlexWrap.Wrap, Direction = FlexDirection.Row, AlignItems = FlexAlignItems.Center,
                    Children =
                    {
                        Gap(rescanBtn),
                        Gap(Ui.Small(Ui.Ghost("打开数据目录 skills/", (_, _) => Ui.OpenFolder(S.Paths.SkillsDir)))),
                        Gap(Ui.Small(Ui.Ghost("打开 CCFA 默认技能目录", (_, _) => Ui.OpenFolder(Path.Combine(S.Paths.CcfaDir, "skills"))))),
                        Gap(_skillStatus)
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
    }

    // ============================================================ 数据与存储

    private View BuildDataCard()
    {
        return new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Ui.H2("数据与存储"),
                _dataPath,
                Ui.Caption("数据目录（工作区）解析优先级：命令行参数 --data-dir > 环境变量 PAPERLENS_DATA_DIR > exe 同级存在 portable.flag 时使用 exe 同级 data/ > 工作区引导文件 workspace.json > %LOCALAPPDATA%\\PaperLens。可在上方“工作区”卡片中切换并自动重启。"),
                new FlexLayout
                {
                    Wrap = FlexWrap.Wrap, Direction = FlexDirection.Row, AlignItems = FlexAlignItems.Center,
                    Children =
                    {
                        Gap(Ui.Small(Ui.Ghost("打开工作区", (_, _) => Ui.OpenFolder(S.Paths.Root)))),
                        Gap(Ui.Small(Ui.Ghost("打开结果目录", (_, _) => Ui.OpenFolder(S.Paths.ResultsDir)))),
                        Gap(Ui.Small(Ui.Ghost("打开笔记目录", (_, _) => Ui.OpenFolder(S.Paths.NotesDir)))),
                        Gap(Ui.Small(Ui.Ghost("打开导出目录", (_, _) => Ui.OpenFolder(S.Paths.ExportsDir)))),
                        Gap(Ui.Small(Ui.Ghost("打开日志目录", (_, _) => Ui.OpenFolder(S.Paths.LogsDir)))),
                        Gap(Ui.Small(Ui.Ghost("打开模板目录", (_, _) => Ui.OpenFolder(S.Paths.TemplatesDir)))),
                        Gap(Ui.Small(Ui.Ghost("打开备份目录", (_, _) => Ui.OpenFolder(S.Paths.BackupsDir))))
                    }
                },
                Ui.Caption("离线演示模式（mock://demo）无需网络与密钥，便于先体验导入、模板、任务、结果导出、追问与复现设计全流程；接入真实模型请在“模型配置”中填写 API 地址、密钥与模型名称。")
            }
        };
    }

    private View BuildAboutCard()
    {
        return new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                Ui.H2("安全与关于"),
                Ui.Body($"{AppPaths.AppName} v{AppPaths.AppVersion} · .NET 8 · .NET MAUI（Windows 未打包桌面应用）· Claude Desktop 风格界面", 13, Ui.InkSoft, bold: true),
                Ui.Sub("· API 密钥：仅在保存时使用 Windows DPAPI（当前用户）加密写入数据目录 config.json 的 apiKeyProtected 字段；密钥框留空保存不会清除已有密钥；日志自动对 Bearer 令牌脱敏。也可通过环境变量 PAPERLENS_API_KEY / PAPERLENS_BASE_URL 提供，无需写入磁盘。"),
                Ui.Sub("· 百度网盘：AppKey / AppSecretKey 由用户自备，Secret 仅以 DPAPI 加密形式保存；授权令牌（access_token / refresh_token）单独加密保存在 %LOCALAPPDATA%\\PaperLens\\secure\\auth.dat；仓库与安装包不包含任何密钥或令牌。"),
                Ui.Sub("· 应用内更新：内置发布公钥（RSA-3072，RSA-PSS + SHA-256）用于验证 manifest.json 签名；发布私钥只保存在发布者本机，绝不提交到仓库或打包进应用。"),
                Ui.Sub("· 分析流程：任务队列串行执行；每个任务在调用模型前先运行匹配的论文阅读技能，再把论文元数据、章节结构与正文（或分块证据笔记）送入模型；结果保存为 results/{id}/meta.json 与 content.md。追问会话保存在 results/{id}/chat.json；笔记与批注保存在 notes/ 修订缓存并进入 sync/outbox 待同步队列。"),
                Ui.Sub("· 导出：Markdown 直接生成；Word 由内置 OpenXML 生成器写出 .docx；PDF 通过本机 Edge / Chrome 无头打印生成（可用环境变量 PAPERLENS_BROWSER 指定浏览器路径）。")
            }
        };
    }

    // ============================================================ 表单加载与基础操作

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
            _dataPath.Text = "当前工作区（数据目录）：" + S.Paths.Root;
            LoadSyncForm(cfg);
            LoadUpdateForm(cfg);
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
            SkillService.OriginUserData => (Ui.Cool, Ui.CoolSoft),
            SkillService.OriginExtra => (Ui.Violet, Ui.VioletSoft),
            _ => (Ui.Warn, Ui.WarnSoft)
        };
        nameRow.Add(Ui.Pill(s.OriginLabel, ofg, obg));
        nameRow.Add(Ui.Pill(s.ModeLabel, Ui.InkSoft, Ui.NeutralSoft2));
        nameRow.Add(Ui.Pill(s.IsPaperReading ? "论文阅读相关" : "非论文相关", s.IsPaperReading ? Ui.Ok : Ui.Muted, s.IsPaperReading ? Ui.OkSoft : Ui.NeutralSoft));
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
                IsVisible = false, BackgroundColor = Ui.CodeBg, Stroke = Ui.Line, StrokeThickness = 1,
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
            BackgroundColor = Ui.CardWarm, Stroke = Ui.Line, StrokeThickness = 1,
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
            "followup" or "followup:*" or "chat" => "结果追问 / 复现",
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

    // ------------------------------------------------------------ 小工具

    private static View Gap(View v)
    {
        v.Margin = new Thickness(0, 0, 8, 6);
        return v;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
        return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.00") + " GB";
    }

    private static string ShortHash(string? sha)
    {
        var s = sha ?? "";
        return s.Length <= 16 ? s : s[..16] + "…";
    }

    private static string ShortId(string? id)
    {
        var s = id ?? "";
        return s.Length <= 8 ? s : s[..8];
    }
}
