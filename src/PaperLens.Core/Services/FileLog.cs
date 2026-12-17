using System.Text;
using System.Text.RegularExpressions;

namespace PaperLens.Core.Services;

/// <summary>轻量级文件日志。日志自身失败不会影响主流程，且绝不记录 API 密钥。</summary>
public sealed class FileLog
{
    private readonly string _logDir;
    private readonly object _gate = new();

    public FileLog(string logDir)
    {
        _logDir = logDir;
        try { Directory.CreateDirectory(_logDir); } catch { /* ignore */ }
    }

    public string CurrentLogFile => Path.Combine(_logDir, $"app-{DateTime.Now:yyyyMMdd}.log");

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);

    public void Error(string message, Exception? ex = null)
    {
        var detail = ex is null ? message : $"{message} :: {ex.GetType().Name}: {ex.Message}";
        Write("ERROR", detail);
    }

    private void Write(string level, string message)
    {
        try
        {
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {Redact(message)}{Environment.NewLine}";
            lock (_gate) File.AppendAllText(CurrentLogFile, line, new UTF8Encoding(false));
        }
        catch
        {
            // 日志失败不应影响业务。
        }
    }

    /// <summary>避免意外把 Bearer 令牌、OAuth 授权码/token、AppSecret/API Key 等敏感信息写入日志。</summary>
    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var result = Regex.Replace(text, @"(Bearer\s+)[^\s""',;]+", "$1***", RegexOptions.IgnoreCase);
        // URL 查询参数中的敏感字段（access_token=...、refresh_token=...、client_secret=...、code=...、appkey=...）
        result = Regex.Replace(result, @"(?i)\b(access_token|refresh_token|client_secret|client_id|appkey|app_key|app_secret|appsecret|secret_key|api_key|apikey|authorization_code|code)=([^&\s""']+)", "$1=***");
        // JSON 字符串字段（"access_token": "..." 等）
        result = Regex.Replace(result, "(?i)(\"(?:access_token|refresh_token|client_secret|appsecret|app_secret|secret_key|api_key|apikey|authorization)\"\\s*:\\s*\")[^\"]*(\")", "$1***$2");
        // 百度网盘 dlink 的 sign 参数（下载签名）
        result = Regex.Replace(result, @"(?i)\b(sign)=([^&\s""']+)", "$1=***");
        return result;
    }
}
