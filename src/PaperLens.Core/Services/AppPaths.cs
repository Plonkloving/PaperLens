using System.Text.RegularExpressions;

namespace PaperLens.Core.Services;

/// <summary>集中管理应用的数据目录结构；所有持久化文件都位于 Root 下。</summary>
public sealed class AppPaths
{
    public const string AppVersion = "1.1.0";
    public const string AppName = "PaperLens 论文精读工作台";

    public string Root { get; }

    public string ConfigFile => Path.Combine(Root, "config.json");
    public string PapersDir => Path.Combine(Root, "papers");
    public string ResultsDir => Path.Combine(Root, "results");
    public string NotesDir => Path.Combine(Root, "notes");
    public string SyncDir => Path.Combine(Root, "sync");
    public string TasksFile => Path.Combine(Root, "tasks.json");
    public string SkillsDir => Path.Combine(Root, "skills");
    public string BuiltinSkillsDir => Path.Combine(Root, "builtin-skills");
    public string TemplatesDir => Path.Combine(Root, "templates");
    public string ExportsDir => Path.Combine(Root, "exports");
    public string LogsDir => Path.Combine(Root, "logs");
    public string WorkspaceMetaFile => Path.Combine(Root, "workspace.meta.json");
    public string DeviceFile => Path.Combine(Root, "device.json");
    public string CcfaDir => Path.Combine(Root, "ccfa");
    public string UpdatesStageDir => Path.Combine(Root, "updates-stage");
    public string BackupsDir => Path.Combine(Root, "backups");

    /// <summary>
    /// 工作区引导文件（不随工作区移动）：%LOCALAPPDATA%\PaperLens\workspace.json。
    /// 可用环境变量 PAPERLENS_WORKSPACE_GUIDE 重定向（便于测试或多配置隔离）。
    /// </summary>
    public static string GuideFilePath
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("PAPERLENS_WORKSPACE_GUIDE");
            if (!string.IsNullOrWhiteSpace(env))
            {
                try { return Path.GetFullPath(env.Trim()); } catch { /* 回退默认位置 */ }
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PaperLens", "workspace.json");
        }
    }

    /// <summary>百度网盘授权文件位置：固定位于 %LOCALAPPDATA%\PaperLens\secure\auth.dat，切换工作区不会丢失授权。</summary>
    public static string SyncAuthFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PaperLens", "secure", "auth.dat");

    public AppPaths(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("数据目录不能为空。", nameof(root));
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(PapersDir);
        Directory.CreateDirectory(ResultsDir);
        Directory.CreateDirectory(NotesDir);
        Directory.CreateDirectory(SyncDir);
        Directory.CreateDirectory(SkillsDir);
        Directory.CreateDirectory(BuiltinSkillsDir);
        Directory.CreateDirectory(TemplatesDir);
        Directory.CreateDirectory(ExportsDir);
        Directory.CreateDirectory(LogsDir);
    }

    /// <summary>
    /// 数据目录解析优先级：命令行 --data-dir &gt; 环境变量 PAPERLENS_DATA_DIR &gt;
    /// 程序目录 portable.flag（便携模式，exe 同级 data 目录）&gt;
    /// 工作区引导文件 %LOCALAPPDATA%\PaperLens\workspace.json &gt; %LOCALAPPDATA%\PaperLens。
    /// </summary>
    public static string ResolveDefaultRoot(string[]? args = null)
    {
        var list = args ?? Array.Empty<string>();
        for (var i = 0; i < list.Length; i++)
        {
            if (string.Equals(list[i], "--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < list.Length)
                return list[i + 1];
            if (list[i].StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
                return list[i]["--data-dir=".Length..];
        }

        var env = Environment.GetEnvironmentVariable("PAPERLENS_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(env)) return env;

        var portableFlag = Path.Combine(AppContext.BaseDirectory, "portable.flag");
        if (File.Exists(portableFlag))
            return Path.Combine(AppContext.BaseDirectory, "data");

        var guided = ReadGuidedWorkspaceRoot();
        if (!string.IsNullOrWhiteSpace(guided)) return guided;

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PaperLens");
    }

    /// <summary>读取工作区引导文件中的 workspaceRoot；文件缺失、损坏或路径非法时返回 null（回退默认目录）。</summary>
    public static string? ReadGuidedWorkspaceRoot()
    {
        try
        {
            var guide = GuideFilePath;
            if (!File.Exists(guide)) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(guide, System.Text.Encoding.UTF8));
            var root = doc.RootElement.TryGetProperty("workspaceRoot", out var el) && el.ValueKind == System.Text.Json.JsonValueKind.String
                ? el.GetString()?.Trim()
                : null;
            if (string.IsNullOrWhiteSpace(root)) return null;
            return Path.IsPathRooted(root) ? Path.GetFullPath(root) : null;
        }
        catch
        {
            return null;
        }
    }

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>所有由外部输入拼接路径的 Id 必须是 32 位小写十六进制，杜绝路径穿越。</summary>
    public static void EnsureSafeId(string id, string paramName = "id")
    {
        if (string.IsNullOrEmpty(id) || !Regex.IsMatch(id, "^[a-f0-9]{32}$"))
            throw new ArgumentException("非法的标识符。", paramName);
    }

    public static string SafeFileName(string? name, int maxLength = 80)
    {
        var text = (name ?? "").Trim();
        foreach (var c in Path.GetInvalidFileNameChars())
            text = text.Replace(c, '_');
        text = Regex.Replace(text, @"\s+", " ").Trim(' ', '.');
        if (text.Length > maxLength) text = text[..maxLength].Trim();
        return string.IsNullOrWhiteSpace(text) ? "result" : text;
    }
}
