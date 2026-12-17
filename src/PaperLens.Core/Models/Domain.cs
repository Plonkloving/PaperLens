using System.Text.Json.Serialization;

namespace PaperLens.Core.Models;

public enum TaskType
{
    SingleAnalysis,
    Comparison
}

public enum TaskStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Canceled
}

public enum ExportFormat
{
    Markdown,
    Word,
    Pdf
}

/// <summary>论文中识别出的一个章节。</summary>
public sealed class PaperSection
{
    public string Heading { get; set; } = "";
    public int Level { get; set; } = 1;
    public string Text { get; set; } = "";
}

/// <summary>导入并解析后的论文记录（持久化为 papers/{id}/paper.json）。</summary>
public sealed class PaperRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public List<string> Authors { get; set; } = new();
    public string? Year { get; set; }
    public string? Doi { get; set; }
    public string? ArxivId { get; set; }
    public string OriginalFileName { get; set; } = "";
    public string FileType { get; set; } = "";
    public string StoredFileName { get; set; } = "";
    public long FileSizeBytes { get; set; }
    public int PageCount { get; set; }
    public int WordCount { get; set; }
    public int CharCount { get; set; }
    public string? Abstract { get; set; }
    public List<PaperSection> Sections { get; set; } = new();
    public string FullText { get; set; } = "";
    public string? ParserNotes { get; set; }
    public DateTime ImportedAt { get; set; } = DateTime.Now;

    [JsonIgnore]
    public string ShortTitle => Title.Length > 40 ? Title[..40] + "…" : Title;

    [JsonIgnore]
    public string AuthorLine => Authors.Count == 0 ? "作者未识别" : string.Join(", ", Authors.Take(6)) + (Authors.Count > 6 ? " 等" : "");

    [JsonIgnore]
    public string MetaLine => $"{Year ?? "年份未识别"} · {PageCount} 页 · {WordCount} 词 · {Sections.Count} 个章节";

    [JsonIgnore]
    public string PickerLabel => $"{ShortTitle}（{Year ?? "?"}）";
}

/// <summary>内置或用户自定义的分析模板。</summary>
public sealed class AnalysisTemplate
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Prompt { get; set; } = "";
    public bool IsBuiltIn { get; set; }
}

public static class TemplateIds
{
    public const string Template1 = "template1";
    public const string Template2 = "template2";
    public const string Custom = "custom";
}

/// <summary>一次分析产出的结果元数据；正文 Markdown 单独保存为 content.md。</summary>
public sealed class ResultRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>single 或 comparison。</summary>
    public string Kind { get; set; } = "single";
    public string Title { get; set; } = "";
    public List<string> PaperIds { get; set; } = new();
    public List<string> PaperTitles { get; set; } = new();
    public string? TemplateId { get; set; }
    public string? TemplateName { get; set; }
    public string? CustomPrompt { get; set; }
    public string Model { get; set; } = "";
    public string EndpointHost { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public long DurationMs { get; set; }
    public int InputChars { get; set; }
    public int ChunkCount { get; set; }
    public bool IsMock { get; set; }
    public bool SkillsUsed { get; set; }
    public List<string> UsedSkills { get; set; } = new();
    public string? SkillNotes { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public List<string> SourceResultIds { get; set; } = new();

    [JsonIgnore]
    public bool IsComparison => string.Equals(Kind, "comparison", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string KindLabel => IsComparison ? "多篇对比" : "单篇分析";

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? "未命名结果" : Title;

    [JsonIgnore]
    public string MetaLine
    {
        get
        {
            var tpl = IsComparison ? "跨论文对比" : (TemplateName ?? "自定义提示词");
            return $"{KindLabel} · {tpl} · {Model} · {CreatedAt:yyyy-MM-dd HH:mm}";
        }
    }
}

/// <summary>后台分析任务（持久化为 tasks.json）。</summary>
public sealed class TaskItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public TaskType Type { get; set; } = TaskType.SingleAnalysis;
    public string Title { get; set; } = "";
    public TaskStatus Status { get; set; } = TaskStatus.Queued;
    public int Progress { get; set; }
    public string Step { get; set; } = "";
    public string? Error { get; set; }
    public int Attempts { get; set; }
    public List<string> PaperIds { get; set; } = new();
    public List<string> PaperTitles { get; set; } = new();
    public string? TemplateId { get; set; }
    public string? TemplateName { get; set; }
    public string? CustomPrompt { get; set; }
    public List<string> SourceResultIds { get; set; } = new();
    public string? ResultId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    [JsonIgnore]
    public string TypeLabel => Type == TaskType.SingleAnalysis ? "单篇分析" : "多篇对比";

    [JsonIgnore]
    public string StatusLabel => Status switch
    {
        TaskStatus.Queued => "排队中",
        TaskStatus.Running => "执行中",
        TaskStatus.Succeeded => "已完成",
        TaskStatus.Failed => "失败",
        TaskStatus.Canceled => "已取消",
        _ => Status.ToString()
    };

    [JsonIgnore]
    public double ProgressFraction => Math.Clamp(Progress / 100.0, 0, 1);

    [JsonIgnore]
    public bool CanRetry => Status is TaskStatus.Failed or TaskStatus.Canceled;

    [JsonIgnore]
    public bool CanCancel => Status is TaskStatus.Queued or TaskStatus.Running;
}

/// <summary>运行期模型参数（API 密钥只在内存中出现，落盘时由 ConfigService 用 DPAPI 加密）。</summary>
public sealed class ModelConfig
{
    public string PresetId { get; set; } = "mock";
    public string BaseUrl { get; set; } = "mock://demo";
    public string Model { get; set; } = "mock-analyst";
    public string ApiKeyProtected { get; set; } = "";
    public double Temperature { get; set; } = 0.2;
    public int MaxTokens { get; set; } = 4096;
    public int TimeoutSeconds { get; set; } = 180;
    /// <summary>一次直接送入模型的正文最大字符数；超过时自动分块 map-reduce。</summary>
    public int MaxInputChars { get; set; } = 48000;

    [JsonIgnore]
    public string ApiKey { get; set; } = "";

    [JsonIgnore]
    public bool IsMock => BaseUrl.StartsWith("mock://", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string EndpointHost
    {
        get
        {
            if (IsMock) return "mock://local";
            return Uri.TryCreate(BaseUrl, UriKind.Absolute, out var u) ? u.Host : BaseUrl;
        }
    }
}

public sealed class AnalysisConfig
{
    public bool UseSkills { get; set; } = true;
    public int MaxChunks { get; set; } = 8;
    /// <summary>单次分析内对可重试网络错误（429/5xx）的额外重试次数。</summary>
    public int RetryCount { get; set; } = 2;
}

public sealed class SkillsConfig
{
    public bool EnableInstalledSkills { get; set; } = true;
    public List<string> DisabledSkillIds { get; set; } = new();
    public List<string> ExtraRoots { get; set; } = new();
}

public sealed class AppConfig
{
    public int SchemaVersion { get; set; } = 1;
    public ModelConfig Model { get; set; } = new();
    public AnalysisConfig Analysis { get; set; } = new();
    public SkillsConfig Skills { get; set; } = new();
}

public sealed class SkillDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>builtin / user-data / installed / extra。</summary>
    public string Origin { get; set; } = "installed";
    /// <summary>prompt（把技能指引注入系统提示词）或 process（以子进程方式调用外部技能）。</summary>
    public string Mode { get; set; } = "prompt";
    public bool Enabled { get; set; } = true;
    public bool IsPaperReading { get; set; }
    public List<string> AppliesTo { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public int Priority { get; set; } = 100;
    public int TimeoutSeconds { get; set; } = 120;
    public string SkillDir { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string PromptText { get; set; } = "";
    // process 模式字段
    public string Command { get; set; } = "";
    public List<string> Args { get; set; } = new();
    public Dictionary<string, string> Env { get; set; } = new();
    public bool PassLlmEnv { get; set; }
    public string? OutputFile { get; set; }

    [JsonIgnore]
    public string OriginLabel => Origin switch
    {
        "builtin" => "系统内置",
        "user-data" => "应用数据目录",
        "extra" => "自定义目录",
        _ => "用户已安装"
    };

    [JsonIgnore]
    public string ModeLabel => Mode == "process" ? "外部进程调用" : "提示词注入";
}

public sealed class SkillRunResult
{
    public SkillDefinition Skill { get; set; } = new();
    public bool Succeeded { get; set; }
    public string Output { get; set; } = "";
    public string Message { get; set; } = "";
    public long DurationMs { get; set; }
}

public sealed class ChatMessage
{
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
}

public sealed class LlmResponse
{
    public string Content { get; set; } = "";
    public string Model { get; set; } = "";
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public long LatencyMs { get; set; }
    public string? FinishReason { get; set; }
}

public sealed class ExportOutcome
{
    public string FilePath { get; set; } = "";
    public ExportFormat Format { get; set; }
    public long SizeBytes { get; set; }
}
