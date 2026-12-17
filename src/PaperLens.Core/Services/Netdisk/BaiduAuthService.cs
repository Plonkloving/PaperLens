using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using PaperLens.Core.Services;

namespace PaperLens.Core.Services.Netdisk;

public sealed class BaiduAuthException : Exception
{
    /// <summary>为 true 时必须让用户重新走授权流程（令牌失效/刷新令牌失效/未授权）。</summary>
    public bool NeedsReauthorize { get; }
    /// <summary>为 true 时属于可重试的临时错误（网络、超时、服务端 5xx）。</summary>
    public bool IsTransient { get; }
    public string? ErrorCode { get; }

    public BaiduAuthException(string message, bool needsReauthorize = false, bool isTransient = false, string? errorCode = null, Exception? inner = null)
        : base(message, inner)
    {
        NeedsReauthorize = needsReauthorize;
        IsTransient = isTransient;
        ErrorCode = errorCode;
    }
}

/// <summary>百度网盘 OAuth 授权状态（整体经 DPAPI 加密后写入 %LOCALAPPDATA%\PaperLens\secure\auth.dat）。</summary>
public sealed class BaiduAuthState
{
    public int SchemaVersion { get; set; } = 1;
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }
    public string Scope { get; set; } = "";
    public DateTime AuthorizedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>脱敏后的授权状态，用于界面显示（不包含任何令牌明文）。</summary>
public sealed class BaiduAuthStatus
{
    public bool HasAuthorization { get; set; }
    public bool IsExpired { get; set; }
    public bool NeedsRefresh { get; set; }
    public DateTime? ExpiresAtUtc { get; set; }
    public DateTime? AuthorizedAt { get; set; }
    public string Scope { get; set; } = "";
    public string Summary { get; set; } = "";
}

/// <summary>
/// 百度网盘 OAuth 授权码模式：生成授权页、用授权码换令牌、过期前/401 时自动用 refresh_token 刷新。
/// 令牌只写入本机 DPAPI 加密文件，绝不写入工作区、配置、日志或仓库；切换工作区不影响授权。
/// </summary>
public sealed class BaiduAuthService
{
    public const string OpenApiBase = "https://openapi.baidu.com";
    public const string DefaultScope = "basic,netdisk";
    private const int RefreshAheadSeconds = 300;

    private readonly string _authFile;
    private readonly FileLog? _log;
    private readonly HttpClient _http;
    private readonly Func<DateTime> _utcNow;
    private readonly object _gate = new();
    private BaiduAuthState? _cached;

    public BaiduAuthService(string? authFile = null, FileLog? log = null, HttpClient? http = null, Func<DateTime>? utcNow = null)
    {
        _authFile = string.IsNullOrWhiteSpace(authFile) ? AppPaths.SyncAuthFile : Path.GetFullPath(authFile);
        _log = log;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        if (http is null)
        {
            var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        }
        else
        {
            _http = http;
        }
    }

    public string AuthFile => _authFile;

    private DateTime NowUtc => _utcNow();

    // ---------------------------------------------------------------- 授权 URL 与回调解析

    /// <summary>构造百度网盘授权页 URL（用户登录并同意后，百度会跳转 redirect_uri?code=... 或展示 oob 授权码）。</summary>
    public static string BuildAuthorizeUrl(string appKey, string redirectUri = "oob", string? state = null, string scope = DefaultScope)
    {
        if (string.IsNullOrWhiteSpace(appKey)) throw new BaiduAuthException("缺少百度网盘 AppKey，请先在设置中填写。");
        var redirect = string.IsNullOrWhiteSpace(redirectUri) ? "oob" : redirectUri.Trim();
        var st = string.IsNullOrWhiteSpace(state) ? AppPaths.NewId() : state!.Trim();
        var enc = Uri.EscapeDataString;
        return $"{OpenApiBase}/oauth/2.0/authorize?response_type=code&client_id={enc(appKey.Trim())}" +
               $"&redirect_uri={enc(redirect)}&scope={enc(scope)}&state={enc(st)}&display=popup";
    }

    /// <summary>用户可能粘贴纯授权码，或粘贴完整回调 URL（...?code=xxx&amp;state=...）；统一提取 code。</summary>
    public static string ParseAuthorizationCode(string input)
    {
        var text = (input ?? "").Trim().Trim('"');
        if (text.Length == 0) return "";
        if (text.Contains("code=", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (Uri.TryCreate(text, UriKind.Absolute, out var uri))
                {
                    var query = uri.Query.TrimStart('?');
                    foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var idx = pair.IndexOf('=');
                        if (idx <= 0) continue;
                        if (string.Equals(pair[..idx], "code", StringComparison.OrdinalIgnoreCase))
                            return Uri.UnescapeDataString(pair[(idx + 1)..]).Trim();
                    }
                }
            }
            catch { /* 按普通文本继续处理 */ }
            var pos = text.IndexOf("code=", StringComparison.OrdinalIgnoreCase);
            if (pos >= 0)
            {
                var rest = text[(pos + 5)..];
                var amp = rest.IndexOfAny(new[] { '&', '#', ' ', '\r', '\n' });
                if (amp >= 0) rest = rest[..amp];
                return Uri.UnescapeDataString(rest).Trim();
            }
        }
        return text;
    }

    // ---------------------------------------------------------------- 状态读取

    public BaiduAuthState? LoadState()
    {
        lock (_gate)
        {
            if (_cached is not null) return Clone(_cached);
            try
            {
                if (!File.Exists(_authFile)) return null;
                var raw = File.ReadAllText(_authFile, Encoding.UTF8).Trim();
                if (raw.Length == 0) return null;
                if (!raw.StartsWith("dpapi:", StringComparison.Ordinal))
                    throw new InvalidOperationException("授权文件格式不是受保护的密文。");
                var json = ConfigService.UnprotectSecret(raw, out var warning);
                if (!string.IsNullOrEmpty(warning)) throw new InvalidOperationException(warning);
                var state = JsonSerializer.Deserialize<BaiduAuthState>(json, ConfigService.JsonOpts);
                if (state is null || string.IsNullOrWhiteSpace(state.AccessToken)) return null;
                _cached = state;
                return Clone(state);
            }
            catch (Exception ex)
            {
                _log?.Warn("读取百度网盘授权文件失败（需要重新授权）：" + ex.Message);
                return null;
            }
        }
    }

    public BaiduAuthStatus GetStatus()
    {
        var state = LoadState();
        var now = NowUtc;
        if (state is null || string.IsNullOrWhiteSpace(state.AccessToken))
        {
            return new BaiduAuthStatus
            {
                HasAuthorization = false,
                IsExpired = true,
                NeedsRefresh = false,
                Summary = "未授权或授权已失效，需要完成百度网盘授权登录。"
            };
        }
        var expired = state.ExpiresAtUtc <= now;
        var needsRefresh = state.ExpiresAtUtc <= now.AddSeconds(RefreshAheadSeconds);
        return new BaiduAuthStatus
        {
            HasAuthorization = true,
            IsExpired = expired,
            NeedsRefresh = needsRefresh,
            ExpiresAtUtc = state.ExpiresAtUtc,
            AuthorizedAt = state.AuthorizedAt,
            Scope = state.Scope,
            Summary = expired
                ? "访问令牌已过期，将在同步时尝试自动刷新；如刷新令牌失效需重新授权。"
                : needsRefresh
                    ? $"访问令牌即将过期（{state.ExpiresAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}），下次同步将自动刷新。"
                    : $"已授权（权限：{state.Scope}；访问令牌有效期至 {state.ExpiresAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}）。"
        };
    }

    private void SaveState(BaiduAuthState state)
    {
        lock (_gate)
        {
            state.UpdatedAt = NowUtc;
            var json = JsonSerializer.Serialize(state, ConfigService.JsonOpts);
            var protectedText = ConfigService.ProtectSecret(json);
            var dir = Path.GetDirectoryName(_authFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _authFile + ".tmp";
            File.WriteAllText(tmp, protectedText, new UTF8Encoding(false));
            File.Move(tmp, _authFile, overwrite: true);
            _cached = state;
        }
    }

    public void ClearAuthorization()
    {
        lock (_gate)
        {
            _cached = null;
            try
            {
                if (File.Exists(_authFile)) File.Delete(_authFile);
            }
            catch (Exception ex)
            {
                _log?.Warn("清除百度网盘授权文件失败：" + ex.Message);
            }
        }
        _log?.Info("已清除本机百度网盘授权（auth.dat）。");
    }

    // ---------------------------------------------------------------- 授权码换令牌 / 刷新

    public async Task<BaiduAuthStatus> ExchangeCodeAsync(string appKey, string secretKey, string codeOrUrl, string redirectUri = "oob", CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(appKey)) throw new BaiduAuthException("缺少百度网盘 AppKey。");
        if (string.IsNullOrWhiteSpace(secretKey)) throw new BaiduAuthException("缺少百度网盘 AppSecretKey。");
        var code = ParseAuthorizationCode(codeOrUrl);
        if (string.IsNullOrWhiteSpace(code)) throw new BaiduAuthException("授权码为空：请粘贴百度返回的授权码或完整回调地址。");
        var redirect = string.IsNullOrWhiteSpace(redirectUri) ? "oob" : redirectUri.Trim();
        var url = $"{OpenApiBase}/oauth/2.0/token?grant_type=authorization_code&code={Uri.EscapeDataString(code)}" +
                  $"&client_id={Uri.EscapeDataString(appKey.Trim())}&client_secret={Uri.EscapeDataString(secretKey.Trim())}" +
                  $"&redirect_uri={Uri.EscapeDataString(redirect)}";
        var token = await RequestTokenAsync(url, "授权码换取令牌", ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token.AccessToken)) throw new BaiduAuthException("百度网盘未返回访问令牌，请重新授权。", needsReauthorize: true);
        var now = NowUtc;
        var state = new BaiduAuthState
        {
            SchemaVersion = 1,
            AccessToken = token.AccessToken!,
            RefreshToken = token.RefreshToken ?? "",
            ExpiresAtUtc = now.AddSeconds(token.ExpiresIn > 0 ? token.ExpiresIn : 2592000),
            Scope = string.IsNullOrWhiteSpace(token.Scope) ? DefaultScope : token.Scope!,
            AuthorizedAt = now,
            UpdatedAt = now
        };
        SaveState(state);
        _log?.Info($"百度网盘授权成功：scope={state.Scope}，有效期至 {state.ExpiresAtUtc:O}（令牌已加密保存，未写入日志）。");
        return GetStatus();
    }

    public async Task<BaiduAuthStatus> RefreshAsync(string appKey, string secretKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(appKey)) throw new BaiduAuthException("缺少百度网盘 AppKey。", needsReauthorize: true);
        if (string.IsNullOrWhiteSpace(secretKey)) throw new BaiduAuthException("缺少百度网盘 AppSecretKey。", needsReauthorize: true);
        var current = LoadState();
        if (current is null || string.IsNullOrWhiteSpace(current.RefreshToken))
        {
            ClearAuthorization();
            throw new BaiduAuthException("没有可用的刷新令牌，请重新完成百度网盘授权登录。", needsReauthorize: true);
        }
        var url = $"{OpenApiBase}/oauth/2.0/token?grant_type=refresh_token&refresh_token={Uri.EscapeDataString(current.RefreshToken)}" +
                  $"&client_id={Uri.EscapeDataString(appKey.Trim())}&client_secret={Uri.EscapeDataString(secretKey.Trim())}";
        TokenResponse token;
        try
        {
            token = await RequestTokenAsync(url, "刷新访问令牌", ct).ConfigureAwait(false);
        }
        catch (BaiduAuthException ex) when (ex.NeedsReauthorize)
        {
            // 刷新令牌过期/被撤销：清除本机授权，提示重新授权。
            ClearAuthorization();
            throw new BaiduAuthException("百度网盘授权已失效（刷新令牌过期或被撤销），请重新授权登录：" + ex.Message, needsReauthorize: true, errorCode: ex.ErrorCode, inner: ex);
        }
        if (string.IsNullOrWhiteSpace(token.AccessToken))
        {
            ClearAuthorization();
            throw new BaiduAuthException("刷新访问令牌失败：百度网盘未返回新令牌，请重新授权。", needsReauthorize: true);
        }
        var now = NowUtc;
        var next = new BaiduAuthState
        {
            SchemaVersion = 1,
            AccessToken = token.AccessToken!,
            RefreshToken = string.IsNullOrWhiteSpace(token.RefreshToken) ? current.RefreshToken : token.RefreshToken!,
            ExpiresAtUtc = now.AddSeconds(token.ExpiresIn > 0 ? token.ExpiresIn : 2592000),
            Scope = string.IsNullOrWhiteSpace(token.Scope) ? current.Scope : token.Scope!,
            AuthorizedAt = current.AuthorizedAt,
            UpdatedAt = now
        };
        SaveState(next);
        _log?.Info($"百度网盘访问令牌已自动刷新，新有效期至 {next.ExpiresAtUtc:O}。");
        return GetStatus();
    }

    /// <summary>获取可用的访问令牌：临期或 forceRefresh 时自动刷新；刷新失败且必须重新授权时抛出 NeedsReauthorize。</summary>
    public async Task<string> GetValidTokenAsync(string appKey, string secretKey, bool forceRefresh = false, CancellationToken ct = default)
    {
        var state = LoadState();
        if (state is null || string.IsNullOrWhiteSpace(state.AccessToken))
            throw new BaiduAuthException("尚未完成百度网盘授权登录，请先在设置中授权。", needsReauthorize: true);
        var now = NowUtc;
        var expiring = state.ExpiresAtUtc <= now.AddSeconds(RefreshAheadSeconds);
        if (forceRefresh || expiring)
        {
            try
            {
                await RefreshAsync(appKey, secretKey, ct).ConfigureAwait(false);
                var refreshed = LoadState();
                if (refreshed is not null && !string.IsNullOrWhiteSpace(refreshed.AccessToken)) return refreshed.AccessToken;
                throw new BaiduAuthException("刷新后未获得访问令牌，请重新授权。", needsReauthorize: true);
            }
            catch (BaiduAuthException ex) when (!ex.NeedsReauthorize && !forceRefresh && state.ExpiresAtUtc > now)
            {
                _log?.Warn("自动刷新令牌暂时失败（网络或服务异常），暂用尚未过期的访问令牌重试：" + ex.Message);
                return state.AccessToken;
            }
        }
        return state.AccessToken;
    }

    // ---------------------------------------------------------------- HTTP 细节

    private sealed class TokenResponse
    {
        public string? AccessToken { get; set; }
        public string? RefreshToken { get; set; }
        public int ExpiresIn { get; set; }
        public string? Scope { get; set; }
    }

    private async Task<TokenResponse> RequestTokenAsync(string url, string action, CancellationToken ct)
    {
        string body;
        int status;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));
            using var resp = await _http.GetAsync(url, timeoutCts.Token).ConfigureAwait(false);
            status = (int)resp.StatusCode;
            body = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException("百度网盘授权请求已取消。", ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new BaiduAuthException($"{action}失败：无法连接百度网盘授权服务，请检查网络或代理后重试。", isTransient: true, inner: ex);
        }

        string? error = null, errorDesc = null;
        string? access = null, refresh = null, scope = null;
        var expiresIn = 0;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            error = GetString(root, "error");
            errorDesc = GetString(root, "error_description") ?? GetString(root, "error_msg");
            access = GetString(root, "access_token");
            refresh = GetString(root, "refresh_token");
            scope = GetString(root, "scope");
            expiresIn = GetInt(root, "expires_in");
        }
        catch (JsonException ex)
        {
            throw new BaiduAuthException($"{action}失败：百度网盘返回了无法解析的响应（HTTP {status}）。", isTransient: status >= 500, inner: ex);
        }

        if (!string.IsNullOrWhiteSpace(error) || status >= 400 || string.IsNullOrWhiteSpace(access))
        {
            var code = (error ?? "").ToLowerInvariant();
            var needsReauth = code is "invalid_grant" or "expired_token" or "invalid_token" or "unauthorized_client" or "access_denied" or "invalid_client";
            var transient = !needsReauth && (status >= 500 || status == 429 || string.IsNullOrWhiteSpace(error) && status == 0);
            var message = string.IsNullOrWhiteSpace(errorDesc) ? (string.IsNullOrWhiteSpace(error) ? "响应缺少访问令牌" : error) : $"{error}：{errorDesc}";
            throw new BaiduAuthException($"{action}失败（HTTP {status}）：{message}", needsReauth, transient, error);
        }

        return new TokenResponse
        {
            AccessToken = access,
            RefreshToken = refresh,
            ExpiresIn = expiresIn,
            Scope = scope
        };
    }

    private static string? GetString(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var v)) return null;
        return v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    private static int GetInt(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var s)) return s;
        return 0;
    }

    private static BaiduAuthState Clone(BaiduAuthState s) => new()
    {
        SchemaVersion = s.SchemaVersion,
        AccessToken = s.AccessToken,
        RefreshToken = s.RefreshToken,
        ExpiresAtUtc = s.ExpiresAtUtc,
        Scope = s.Scope,
        AuthorizedAt = s.AuthorizedAt,
        UpdatedAt = s.UpdatedAt
    };
}
