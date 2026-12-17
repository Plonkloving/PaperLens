using System.Text.RegularExpressions;

namespace PaperLens.Core.Services;

/// <summary>集中管理应用的数据目录结构；所有持久化文件都位于 Root 下。</summary>
public sealed class AppPaths
{
    public const string AppVersion = "1.0.0";
    public const string AppName = "PaperLens 论文精读工作台";

    public string Root { get; }

    public string ConfigFile => Path.Combine(Root, "config.json");
    public string PapersDir => Path.Combine(Root, "papers");
    public string ResultsDir => Path.Combine(Root, "results");
    public string TasksFile => Path.Combine(Root, "tasks.json");
    public string SkillsDir => Path.Combine(Root, "skills");
    public string BuiltinSkillsDir => Path.Combine(Root, "builtin-skills");
    public string TemplatesDir => Path.Combine(Root, "templates");
    public string ExportsDir => Path.Combine(Root, "exports");
    public string LogsDir => Path.Combine(Root, "logs");

    public AppPaths(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("数据目录不能为空。", nameof(root));
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(PapersDir);
        Directory.CreateDirectory(ResultsDir);
        Directory.CreateDirectory(SkillsDir);
        Directory.CreateDirectory(BuiltinSkillsDir);
        Directory.CreateDirectory(TemplatesDir);
        Directory.CreateDirectory(ExportsDir);
        Directory.CreateDirectory(LogsDir);
    }

    /// <summary>
    /// 数据目录解析优先级：命令行 --data-dir &gt; 环境变量 PAPERLENS_DATA_DIR &gt;
    /// %LOCALAPPDATA%\PaperLens。也可在程序目录放置 portable.flag 启用便携模式（exe 同级 data 目录）。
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

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PaperLens");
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
