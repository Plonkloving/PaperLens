using System.Text;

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

    /// <summary>避免意外把 Bearer 令牌写入日志。</summary>
    private static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var idx = text.IndexOf("Bearer ", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return text;
        var rest = text[(idx + 7)..];
        var end = rest.IndexOfAny(new[] { ' ', '"', '\'', '\r', '\n' });
        if (end < 0) return text[..(idx + 7)] + "***";
        return text[..(idx + 7)] + "***" + rest[end..];
    }
}
