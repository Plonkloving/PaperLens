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
                cfg.Notes ??= new NotesConfig();
                cfg.Sync ??= new SyncConfig();
                cfg.Update ??= new UpdateConfig();
                cfg.Model.ApiKey = UnprotectSecret(cfg.Model.ApiKeyProtected, out var warning);
                if (warning is not null) _log?.Warn(warning);
                cfg.Sync.AppSecretKey = UnprotectSecret(cfg.Sync.AppSecretKeyProtected, out var syncWarning);
                if (syncWarning is not null) _log?.Warn("百度网盘 AppSecretKey 解密失败（可能来自其他 Windows 用户或计算机），请重新填写：" + syncWarning);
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
    public void Save(AppConfig cfg, bool clearKey = false, bool clearSyncSecret = false)
    {
        if (cfg is null) throw new ConfigException("配置对象为空。");
        cfg.Model ??= new ModelConfig();
        cfg.Analysis ??= new AnalysisConfig();
        cfg.Skills ??= new SkillsConfig();
        cfg.Notes ??= new NotesConfig();
        cfg.Sync ??= new SyncConfig();
        cfg.Update ??= new UpdateConfig();

        var errors = ValidateAll(cfg);
        if (errors.Count > 0) throw new ConfigException("配置校验失败：" + string.Join("；", errors));

        cfg.Model.BaseUrl = cfg.Model.BaseUrl.Trim();
        cfg.Model.Model = cfg.Model.Model.Trim();
        cfg.Sync.AppName = string.IsNullOrWhiteSpace(cfg.Sync.AppName) ? "PaperLens" : cfg.Sync.AppName.Trim();
        cfg.Sync.AppKey = (cfg.Sync.AppKey ?? "").Trim();
        cfg.Sync.ConflictPolicy = SyncConflictPolicies.Normalize(cfg.Sync.ConflictPolicy);
        cfg.Sync.RedirectUri = string.IsNullOrWhiteSpace(cfg.Sync.RedirectUri) ? "oob" : cfg.Sync.RedirectUri.Trim();
        cfg.Sync.Provider = string.IsNullOrWhiteSpace(cfg.Sync.Provider) ? "baidunetdisk" : cfg.Sync.Provider.Trim();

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

            if (clearSyncSecret)
            {
                cfg.Sync.AppSecretKeyProtected = "";
                cfg.Sync.AppSecretKey = "";
            }
            else if (!string.IsNullOrEmpty(cfg.Sync.AppSecretKey))
            {
                cfg.Sync.AppSecretKeyProtected = ProtectSecret(cfg.Sync.AppSecretKey);
            }
            else
            {
                var existing = ReadStoredProtectedSyncSecret();
                if (!string.IsNullOrEmpty(existing)) cfg.Sync.AppSecretKeyProtected = existing;
            }

            var json = JsonSerializer.Serialize(cfg, JsonOpts);
            var tmp = _paths.ConfigFile + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, _paths.ConfigFile, overwrite: true);
        }
        _log?.Info($"配置已保存（endpoint={cfg.Model.EndpointHost}, model={cfg.Model.Model}, mock={cfg.Model.IsMock}）；应用密钥保持 DPAPI 加密落盘，未写入日志。");
    }

    public void ClearStoredSyncSecret()
    {
        lock (_gate)
        {
            var cfg = Load();
            cfg.Sync.AppSecretKey = "";
            cfg.Sync.AppSecretKeyProtected = "";
            var json = JsonSerializer.Serialize(cfg, JsonOpts);
            File.WriteAllText(_paths.ConfigFile, json, new UTF8Encoding(false));
        }
        _log?.Info("已清除保存的百度网盘 AppSecretKey。");
    }

    private string ReadStoredProtectedSyncSecret()
    {
        try
        {
            if (!File.Exists(_paths.ConfigFile)) return "";
            var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(_paths.ConfigFile, Encoding.UTF8), JsonOpts);
            return cfg?.Sync?.AppSecretKeyProtected ?? "";
        }
        catch
        {
            return "";
        }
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
        if (cfg.Notes is not null && (cfg.Notes.MaxTitleChars is < 20 or > 400))
            errors.Add("笔记标题长度上限需在 20–400 之间。");
        ValidateSync(cfg.Sync, errors);
        ValidateUpdate(cfg.Update, errors);
        return errors;
    }

    public static void ValidateSync(SyncConfig? sync, List<string> errors)
    {
        if (sync is null) return;
        var rawPolicy = (sync.ConflictPolicy ?? "").Trim();
        if (rawPolicy.Length > 0 && !string.Equals(rawPolicy, SyncConflictPolicies.KeepBoth, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(rawPolicy, SyncConflictPolicies.LatestWins, StringComparison.OrdinalIgnoreCase))
            errors.Add("同步冲突策略只能为 keepBoth 或 latestWins。");
        if (string.IsNullOrWhiteSpace(sync.AppName) || !System.Text.RegularExpressions.Regex.IsMatch(sync.AppName.Trim(), "^[A-Za-z0-9][A-Za-z0-9._-]{0,39}$"))
            errors.Add("百度网盘应用名（AppName）需为 1–40 位字母、数字、点、下划线或连字符，且为远端 /apps/{应用名}/ 目录名。");
        if (sync.MaxRetries is < 0 or > 10) errors.Add("同步重试次数需在 0–10 之间。");
        var redirect = (sync.RedirectUri ?? "").Trim();
        if (redirect.Length > 0 && !string.Equals(redirect, "oob", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(redirect, UriKind.Absolute, out var ruri) || (ruri.Scheme != Uri.UriSchemeHttp && ruri.Scheme != Uri.UriSchemeHttps))
                errors.Add("OAuth 回调地址（RedirectUri）需为 oob 或本机 http/https 回环地址。");
        }
        if (sync.Enabled)
        {
            if (string.IsNullOrWhiteSpace(sync.AppKey)) errors.Add("启用百度网盘同步需填写 AppKey（在百度网盘开放平台创建应用获得）。");
            if (string.IsNullOrWhiteSpace(sync.AppSecretKey) && string.IsNullOrWhiteSpace(sync.AppSecretKeyProtected))
                errors.Add("启用百度网盘同步需填写 AppSecretKey（将使用 Windows DPAPI 加密保存）。");
        }
        if (!string.IsNullOrWhiteSpace(sync.AppKey) && sync.AppKey.Trim().Length > 128) errors.Add("AppKey 长度异常。");
        if (!string.IsNullOrWhiteSpace(sync.AppSecretKey) && sync.AppSecretKey.Trim().Length > 256) errors.Add("AppSecretKey 长度异常。");
    }

    public static void ValidateUpdate(UpdateConfig? update, List<string> errors)
    {
        if (update is null) return;
        var repo = (update.Repository ?? "").Trim();
        if (repo.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(repo, "^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$"))
            errors.Add("更新仓库需为 owner/name 格式（例如 Plonkloving/PaperLens）。");
        var url = (update.ManifestUrl ?? "").Trim();
        if (url.Length > 0 && (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
            errors.Add("自定义更新清单地址需为 http/https 完整 URL。");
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
