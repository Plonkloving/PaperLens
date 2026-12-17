using System.Globalization;
using PaperLens.Core.Models;
using PaperLens.Core.Services;

namespace PaperLens.App.Views;

/// <summary>模型配置：服务预设、API 地址、密钥（DPAPI 加密存储）、模型名称与生成参数，支持连接测试。</summary>
public sealed class ModelConfigView : BaseView
{
    private sealed record Preset(string Name, string BaseUrl, string Model);

    private static readonly List<Preset> Presets = new()
    {
        new("离线演示（Mock · 无需密钥）", "mock://demo", "mock-analyst"),
        new("OpenAI 官方", "https://api.openai.com/v1", "gpt-4o-mini"),
        new("DeepSeek 官方", "https://api.deepseek.com/v1", "deepseek-chat"),
        new("阿里云百炼 · 通义千问（兼容模式）", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus"),
        new("智谱 AI · GLM（兼容模式）", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash"),
        new("自定义（手动填写）", "", "")
    };

    private readonly Picker _presetPicker = new();
    private readonly Entry _baseUrl = Ui.Input("例如 https://api.openai.com/v1 或 mock://demo");
    private readonly Entry _apiKey = Ui.Input("粘贴 API 密钥（保存后加密存储）", password: true);
    private readonly Entry _model = Ui.Input("例如 gpt-4o-mini / deepseek-chat / qwen-plus");
    private readonly Entry _temperature = Ui.Input("0.2");
    private readonly Entry _maxTokens = Ui.Input("4096");
    private readonly Entry _timeout = Ui.Input("180");
    private readonly Entry _maxInputChars = Ui.Input("48000");
    private readonly CheckBox _showKey = new() { Color = Ui.Accent, VerticalOptions = LayoutOptions.Center };
    private readonly Label _keyHint = Ui.Caption("");
    private readonly Border _banner;
    private readonly Label _bannerLabel;
    private readonly Button _saveBtn;
    private readonly Button _testBtn;
    private AppConfig _saved = new();
    private bool _loading;

    public ModelConfigView(IAppHost host) : base(host)
    {
        _presetPicker.ItemsSource = Presets.Select(p => p.Name).ToList();
        _presetPicker.FontSize = 14;
        _presetPicker.TextColor = Ui.Ink;
        _presetPicker.BackgroundColor = Ui.InputBg;
        _presetPicker.SelectedIndexChanged += OnPresetChanged;
        _showKey.CheckedChanged += (_, e) => _apiKey.IsPassword = !e.Value;

        _saveBtn = Ui.Primary("保存配置", OnSaveClicked);
        _testBtn = Ui.Secondary("测试连接", OnTestClicked);
        var clearBtn = Ui.DangerButton("清除已保存密钥", OnClearKeyClicked);
        var reloadBtn = Ui.Ghost("重置为已保存的配置", (_, _) => { LoadForm(); SetBanner("已重置为上次保存的配置。", Ui.Muted, Color.FromArgb("#EEF2F5")); });

        _banner = Ui.Banner("", Ui.Muted, Color.FromArgb("#EEF2F5"), out _bannerLabel);
        _bannerLabel.FontSize = 13;

        var keyRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            }
        };
        keyRow.Add(_apiKey, 0, 0);
        keyRow.Add(new HorizontalStackLayout
        {
            Spacing = 5, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(10, 0, 0, 0),
            Children = { _showKey, new Label { Text = "显示", FontSize = 12.5, TextColor = Ui.Muted, VerticalOptions = LayoutOptions.Center } }
        }, 1, 0);

        var apiRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(new GridLength(12)),
                new ColumnDefinition(GridLength.Star)
            }
        };
        apiRow.Add(Ui.Field("API 地址（Base URL）", _baseUrl, "需为 OpenAI 兼容接口；程序会自动补全 /chat/completions。"), 0, 0);
        apiRow.Add(Ui.Field("模型名称", _model, "以服务商控制台显示的模型 ID 为准。"), 2, 0);

        var paramRow = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(new GridLength(12)),
                new ColumnDefinition(GridLength.Star)
            }
        };
        paramRow.Add(Ui.Field("采样温度（0–2）", _temperature, "越低越稳定严谨；论文分析推荐 0.1–0.3。"), 0, 0);
        paramRow.Add(Ui.Field("最大输出 Tokens（64–128000）", _maxTokens, "模板一/模板二输出较长，建议 ≥ 4096。"), 2, 0);

        var paramRow2 = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(new GridLength(12)),
                new ColumnDefinition(GridLength.Star)
            }
        };
        paramRow2.Add(Ui.Field("请求超时（秒，10–900）", _timeout, "长文分析可能耗时较长，建议 180–300 秒。"), 0, 0);
        paramRow2.Add(Ui.Field("单次输入字符上限（4000–400000）", _maxInputChars, "论文正文超过该值时自动分块地图-归约分析；模板二/长论文建议 48000 起。"), 2, 0);

        var form = new VerticalStackLayout
        {
            Spacing = 14,
            Children =
            {
                Ui.H2("接口与密钥"),
                Ui.Field("服务预设", _presetPicker, "选择预设会自动填入 API 地址与模型名称；预设仅包含公开的接口地址与示例模型名，不含任何密钥。"),
                apiRow,
                Ui.Field("API 密钥", keyRow),
                _keyHint
            }
        };

        var paramsCard = new VerticalStackLayout
        {
            Spacing = 14,
            Children =
            {
                Ui.H2("生成与输入参数"),
                paramRow,
                paramRow2
            }
        };

        var actions = new VerticalStackLayout
        {
            Spacing = 12,
            Children =
            {
                new HorizontalStackLayout
                {
                    Spacing = 10,
                    Children = { _saveBtn, _testBtn, clearBtn, reloadBtn }
                },
                _banner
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
                    Header("模型配置", "接入任意 OpenAI 兼容的对话补全接口（OpenAI、DeepSeek、通义千问、智谱、本地推理服务等），或使用离线演示模式先体验完整流程。"),
                    Ui.Card(form),
                    Ui.Card(paramsCard),
                    Ui.Card(actions)
                }
            }
        };

        LoadForm();
    }

    public override void OnActivated()
    {
        // 若用户未在编辑（无未保存改动）则不强刷新；此处仅在密钥提示与已保存状态变化时刷新提示，避免覆盖正在填写的内容。
        UpdateKeyHint();
    }

    private void LoadForm()
    {
        _loading = true;
        try
        {
            _saved = S.Config.Load();
            var m = _saved.Model;
            var idx = FindPresetIndex(m.BaseUrl);
            _presetPicker.SelectedIndex = idx;
            _baseUrl.Text = m.BaseUrl;
            _model.Text = m.Model;
            _apiKey.Text = "";
            _apiKey.IsPassword = true;
            _showKey.IsChecked = false;
            _temperature.Text = m.Temperature.ToString("0.##", CultureInfo.InvariantCulture);
            _maxTokens.Text = m.MaxTokens.ToString(CultureInfo.InvariantCulture);
            _timeout.Text = m.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
            _maxInputChars.Text = m.MaxInputChars.ToString(CultureInfo.InvariantCulture);
            UpdateKeyHint();
            SetBanner($"当前保存的配置：{m.EndpointHost} · 模型 {m.Model} · {(m.IsMock ? "离线演示模式（Mock，不访问网络）" : "在线模型")}", Ui.Muted, Color.FromArgb("#EEF2F5"));
        }
        finally
        {
            _loading = false;
        }
    }

    private static int FindPresetIndex(string baseUrl)
    {
        var url = (baseUrl ?? "").Trim().TrimEnd('/');
        for (var i = 0; i < Presets.Count; i++)
            if (Presets[i].BaseUrl.Length > 0 && string.Equals(Presets[i].BaseUrl.TrimEnd('/'), url, StringComparison.OrdinalIgnoreCase))
                return i;
        return Presets.Count - 1;
    }

    private void OnPresetChanged(object? sender, EventArgs e)
    {
        if (_loading) return;
        var idx = _presetPicker.SelectedIndex;
        if (idx < 0 || idx >= Presets.Count) return;
        var p = Presets[idx];
        if (p.BaseUrl.Length == 0)
        {
            SetBanner("自定义模式：请手动填写 API 地址与模型名称（需为 OpenAI 兼容接口）。", Ui.Muted, Color.FromArgb("#EEF2F5"));
            return;
        }
        _baseUrl.Text = p.BaseUrl;
        if (string.IsNullOrWhiteSpace(_model.Text) || Presets.Any(x => x.Model == _model.Text.Trim()))
            _model.Text = p.Model;
        SetBanner($"已填入预设：{p.Name}。密钥不会随预设改变；请按需填写并点击“保存配置”。", Ui.Muted, Color.FromArgb("#EEF2F5"));
    }

    private void UpdateKeyHint()
    {
        var hasStored = !string.IsNullOrWhiteSpace(_saved?.Model?.ApiKeyProtected);
        var env = Environment.GetEnvironmentVariable("PAPERLENS_API_KEY");
        string text;
        if (hasStored) text = "已保存密钥（Windows DPAPI 当前用户加密）。密钥框留空保存将保持不变。";
        else if (!string.IsNullOrWhiteSpace(env)) text = "检测到环境变量 PAPERLENS_API_KEY，未保存密钥时优先使用环境变量；在此填写并保存会覆盖环境变量。";
        else text = "尚未保存密钥。密钥只在保存时经 DPAPI 加密写入本机 config.json，不会写入日志、源码或配置文件示例。本地/内网端点可留空。";
        _keyHint.Text = text;
    }

    private static bool TryParseDouble(string? text, out double value)
    {
        var s = (text ?? "").Trim();
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
               || double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    private AppConfig BuildForm()
    {
        var cfg = S.Config.Load();
        var m = cfg.Model;
        m.BaseUrl = (_baseUrl.Text ?? "").Trim();
        m.Model = (_model.Text ?? "").Trim();
        // 密钥框留空：置空内存密钥，由 ConfigService.Save 保留磁盘上的既有密文；填写则保存时加密覆盖。
        m.ApiKey = (_apiKey.Text ?? "").Trim();
        if (!TryParseDouble(_temperature.Text, out var temp)) throw new ConfigException("采样温度必须是数字（0–2）。");
        m.Temperature = temp;
        if (!int.TryParse((_maxTokens.Text ?? "").Trim(), out var maxTokens)) throw new ConfigException("最大输出 Tokens 必须是整数（64–128000）。");
        m.MaxTokens = maxTokens;
        if (!int.TryParse((_timeout.Text ?? "").Trim(), out var timeout)) throw new ConfigException("请求超时必须是整数秒（10–900）。");
        m.TimeoutSeconds = timeout;
        if (!int.TryParse((_maxInputChars.Text ?? "").Trim(), out var maxChars)) throw new ConfigException("单次输入字符上限必须是整数（4000–400000）。");
        m.MaxInputChars = maxChars;
        m.PresetId = _presetPicker.SelectedIndex >= 0 && _presetPicker.SelectedIndex < Presets.Count
            ? (_presetPicker.SelectedIndex == 0 ? "mock" : _presetPicker.SelectedIndex == Presets.Count - 1 ? "custom" : $"p{_presetPicker.SelectedIndex}")
            : "custom";
        var errors = ConfigService.ValidateAll(cfg);
        if (errors.Count > 0) throw new ConfigException(string.Join("；", errors));
        return cfg;
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        try
        {
            var cfg = BuildForm();
            S.Config.Save(cfg);
            LoadForm();
            SetBanner("配置已保存并生效。密钥已使用 Windows DPAPI 加密存储；未填写密钥时保留原有密钥。", Ui.Ok, Ui.OkSoft);
            Host.ShowStatus("模型配置已保存");
        }
        catch (ConfigException ex)
        {
            SetBanner("保存失败：" + ex.Message, Ui.Danger, Ui.DangerSoft);
            await Host.AlertAsync("保存失败", ex.Message);
        }
        catch (Exception ex)
        {
            SetBanner("保存失败：" + ex.Message, Ui.Danger, Ui.DangerSoft);
            await Host.AlertAsync("保存失败", ex.Message);
        }
    }

    private async void OnTestClicked(object? sender, EventArgs e)
    {
        _testBtn.IsEnabled = false;
        SetBanner("正在测试连接（发送一个极短的探针请求）…", Ui.Muted, Color.FromArgb("#EEF2F5"));
        try
        {
            ModelConfig model;
            try
            {
                var cfg = BuildForm();
                model = cfg.Model;
            }
            catch (ConfigException ex)
            {
                // 尚未保存的表单也允许先测试：放宽参数范围校验，仅检查地址与模型名。
                model = new ModelConfig
                {
                    BaseUrl = (_baseUrl.Text ?? "").Trim(),
                    Model = (_model.Text ?? "").Trim(),
                    ApiKey = (_apiKey.Text ?? "").Trim(),
                    Temperature = 0,
                    MaxTokens = 64,
                    TimeoutSeconds = Math.Min(60, Math.Max(10, int.TryParse((_timeout.Text ?? "").Trim(), out var t) ? t : 60)),
                    MaxInputChars = 48000
                };
                if (string.IsNullOrWhiteSpace(model.BaseUrl) || string.IsNullOrWhiteSpace(model.Model))
                    throw new ConfigException("请先填写 API 地址与模型名称。" + ex.Message);
            }

            if (string.IsNullOrWhiteSpace(model.ApiKey))
            {
                var savedKey = S.Config.Load().Model.ApiKey; // 已保存密钥解密值
                if (string.IsNullOrWhiteSpace(savedKey)) savedKey = Environment.GetEnvironmentVariable("PAPERLENS_API_KEY") ?? "";
                model.ApiKey = savedKey.Trim();
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Min(Math.Max(model.TimeoutSeconds, 10), 60) + 5));
            var resp = await S.Llm.TestConnectionAsync(model, cts.Token);
            var reply = string.IsNullOrWhiteSpace(resp.Content) ? "（空回复，但接口响应正常）" : resp.Content;
            if (reply.Length > 60) reply = reply[..60] + "…";
            SetBanner($"连接成功 ✓ 模型：{model.Model} · 地址：{model.BaseUrl} · 延迟：{resp.LatencyMs} ms · 响应：{reply}", Ui.Ok, Ui.OkSoft);
            Host.ShowStatus("模型连接测试成功");
        }
        catch (LlmException ex)
        {
            SetBanner("连接失败：" + ex.Message, Ui.Danger, Ui.DangerSoft);
            Host.ShowStatus("模型连接测试失败", true);
        }
        catch (OperationCanceledException)
        {
            SetBanner("连接测试超时或被取消。请检查网络、API 地址或适当增大超时时间。", Ui.Danger, Ui.DangerSoft);
        }
        catch (Exception ex)
        {
            SetBanner("连接失败：" + ex.Message, Ui.Danger, Ui.DangerSoft);
        }
        finally
        {
            _testBtn.IsEnabled = true;
        }
    }

    private async void OnClearKeyClicked(object? sender, EventArgs e)
    {
        try
        {
            var yes = await Host.ConfirmAsync("清除已保存密钥", "确定清除本机保存的 API 密钥吗？清除后需要重新填写密钥才能继续使用在线模型（离线演示模式不受影响）。", "清除", "取消");
            if (!yes) return;
            S.Config.ClearStoredKey();
            LoadForm();
            SetBanner("已清除保存的 API 密钥。", Ui.Warn, Ui.WarnSoft);
            Host.ShowStatus("已清除保存的 API 密钥");
        }
        catch (Exception ex)
        {
            await Host.AlertAsync("操作失败", ex.Message);
        }
    }

    private void SetBanner(string text, Color fg, Color bg)
    {
        _bannerLabel.Text = text;
        _bannerLabel.TextColor = fg;
        _banner.BackgroundColor = bg;
    }
}
