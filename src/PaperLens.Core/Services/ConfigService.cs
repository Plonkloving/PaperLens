using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

public sealed class ConfigException : Exception
{
    public ConfigException(string message) : base(message) { }
    public ConfigException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>config.json 的读写、校验与 API 密钥的 DPAPI 加密持久化。</summary>
public sealed class ConfigService
{
    private readonly AppPaths _paths;
    private readonly FileLog _log;
    private readonly object _gate = new();

    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public ConfigService(AppPaths paths, FileLog log)
    {
        _paths = paths;
        _log = log;
    }

    public AppConfig Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_paths.ConfigFile)) return new AppConfig();
            try
            {
                var json = File.ReadAllText(_paths.ConfigFile, Encoding.UTF8);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOpts) ?? new AppConfig();
                cfg.Model ??= new ModelConfig();
                cfg.Analysis ??= new AnalysisConfig();
                cfg.Skills ??= new SkillsConfig();
                cfg.Model.ApiKey = UnprotectSecret(cfg.Model.ApiKeyProtected, out var warning);
                if (warning is not null) _log?.Warn(warning);
                return cfg;
            }
            catch (JsonException ex)
            {
                var backup = _paths.ConfigFile + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}";
                try { File.Move(_paths.ConfigFile, backup, overwrite: true); } catch { /* ignore */ }
                _log?.Error("config.json 解析失败，已备份为 " + backup + " 并回退为默认配置。", ex);
                return new AppConfig();
            }
            catch (IOException ex)
            {
                _log?.Error("读取 config.json 失败，使用默认配置。", ex);
                return new AppConfig();
            }
        }
    }

    /// <summary>返回含真实密钥的运行期配置：优先使用已保存密钥，其次环境变量 PAPERLENS_API_KEY。</summary>
    public AppConfig LoadRuntime()
    {
        var cfg = Load();
        if (string.IsNullOrWhiteSpace(cfg.Model.ApiKey))
        {
            var env = Environment.GetEnvironmentVariable("PAPERLENS_API_KEY");
            if (!string.IsNullOrWhiteSpace(env)) cfg.Model.ApiKey = env.Trim();
        }
        var envUrl = Environment.GetEnvironmentVariable("PAPERLENS_BASE_URL");
        if (string.IsNullOrWhiteSpace(cfg.Model.BaseUrl) && !string.IsNullOrWhiteSpace(envUrl))
            cfg.Model.BaseUrl = envUrl.Trim();
        return cfg;
    }

    /// <summary>
    /// 保存配置。密钥非空时用 DPAPI(CurrentUser) 加密后写入 apiKeyProtected；
    /// 密钥留空时保留此前已保存的密文（除非 clearKey=true）。
    /// </summary>
    public void Save(AppConfig cfg, bool clearKey = false)
    {
        if (cfg is null) throw new ConfigException("配置对象为空。");
        cfg.Model ??= new ModelConfig();
        cfg.Analysis ??= new AnalysisConfig();
        cfg.Skills ??= new SkillsConfig();

        var errors = ValidateAll(cfg);
        if (errors.Count > 0) throw new ConfigException("配置校验失败：" + string.Join("；", errors));

        cfg.Model.BaseUrl = cfg.Model.BaseUrl.Trim();
        cfg.Model.Model = cfg.Model.Model.Trim();

        lock (_gate)
        {
            if (clearKey)
            {
                cfg.Model.ApiKeyProtected = "";
                cfg.Model.ApiKey = "";
            }
            else if (!string.IsNullOrEmpty(cfg.Model.ApiKey))
            {
                cfg.Model.ApiKeyProtected = ProtectSecret(cfg.Model.ApiKey);
            }
            else
            {
                // 保留磁盘上已有密文，避免“密钥框留空保存”清除密钥。
                var existing = ReadStoredProtectedKey();
                if (!string.IsNullOrEmpty(existing)) cfg.Model.ApiKeyProtected = existing;
            }

            var json = JsonSerializer.Serialize(cfg, JsonOpts);
            var tmp = _paths.ConfigFile + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, _paths.ConfigFile, overwrite: true);
        }
        _log?.Info($"配置已保存（endpoint={cfg.Model.EndpointHost}, model={cfg.Model.Model}, mock={cfg.Model.IsMock}）。");
    }

    public void ClearStoredKey()
    {
        lock (_gate)
        {
            var cfg = Load();
            cfg.Model.ApiKey = "";
            cfg.Model.ApiKeyProtected = "";
            var json = JsonSerializer.Serialize(cfg, JsonOpts);
            File.WriteAllText(_paths.ConfigFile, json, new UTF8Encoding(false));
        }
        _log?.Info("已清除保存的 API 密钥。");
    }

    private string ReadStoredProtectedKey()
    {
        try
        {
            if (!File.Exists(_paths.ConfigFile)) return "";
            var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(_paths.ConfigFile, Encoding.UTF8), JsonOpts);
            return cfg?.Model?.ApiKeyProtected ?? "";
        }
        catch
        {
            return "";
        }
    }

    public static string ProtectSecret(string plain)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(plain);
            var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            return "dpapi:" + Convert.ToBase64String(encrypted);
        }
        catch (Exception ex)
        {
            throw new ConfigException("无法加密 API 密钥（Windows DPAPI 失败）。", ex);
        }
    }

    public static string UnprotectSecret(string? protectedValue, out string? warning)
    {
        warning = null;
        if (string.IsNullOrWhiteSpace(protectedValue)) return "";
        try
        {
            var raw = protectedValue.StartsWith("dpapi:", StringComparison.Ordinal)
                ? protectedValue["dpapi:".Length..]
                : protectedValue;
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(raw), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex)
        {
            warning = "已保存的 API 密钥无法解密（可能来自其他 Windows 用户或计算机），请在配置页重新输入。原因：" + ex.GetType().Name;
            return "";
        }
    }

    public static List<string> ValidateAll(AppConfig cfg)
    {
        var errors = ValidateModel(cfg.Model);
        if (cfg.Analysis is not null)
        {
            if (cfg.Analysis.MaxChunks is < 1 or > 32) errors.Add("分块上限需在 1–32 之间。");
            if (cfg.Analysis.RetryCount is < 0 or > 5) errors.Add("自动重试次数需在 0–5 之间。");
        }
        return errors;
    }

    public static List<string> ValidateModel(ModelConfig m)
    {
        var errors = new List<string>();
        if (m is null) { errors.Add("模型配置缺失。"); return errors; }

        var url = (m.BaseUrl ?? "").Trim();
        if (url.Length == 0) errors.Add("API 地址不能为空。");
        else if (url.StartsWith("mock://", StringComparison.OrdinalIgnoreCase))
        {
            if (url.Length <= "mock://".Length) errors.Add("Mock 地址应形如 mock://demo。");
        }
        else if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            errors.Add("API 地址必须是 http/https 开头的完整 URL（或 mock://demo 离线演示）。");

        if (string.IsNullOrWhiteSpace(m.Model)) errors.Add("模型名称不能为空。");
        if (double.IsNaN(m.Temperature) || m.Temperature < 0 || m.Temperature > 2) errors.Add("温度需在 0–2 之间。");
        if (m.MaxTokens is < 64 or > 128000) errors.Add("最大输出 Tokens 需在 64–128000 之间。");
        if (m.TimeoutSeconds is < 10 or > 900) errors.Add("请求超时需在 10–900 秒之间。");
        if (m.MaxInputChars is < 4000 or > 400000) errors.Add("单次输入上限需在 4000–400000 字符之间。");
        return errors;
    }
}
