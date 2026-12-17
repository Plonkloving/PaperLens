using System.Text.Json.Serialization;
using PaperLens.Core.Services;

namespace PaperLens.Core.Models;

public enum FollowUpMode
{
    Ask,
    Critique,
    Repro
}

public static class FollowUpModes
{
    public static string ToKey(this FollowUpMode mode) => mode switch
    {
        FollowUpMode.Critique => "critique",
        FollowUpMode.Repro => "repro",
        _ => "ask"
    };

    public static string ToLabel(this FollowUpMode mode) => mode switch
    {
        FollowUpMode.Critique => "批判审读",
        FollowUpMode.Repro => "复现实验设计",
        _ => "继续追问"
    };

    public static FollowUpMode Parse(string? value)
    {
        return (value ?? "").Trim().ToLowerInvariant() switch
        {
            "critique" => FollowUpMode.Critique,
            "repro" => FollowUpMode.Repro,
            _ => FollowUpMode.Ask
        };
    }
}

/// <summary>复现实验的约束条件（用于生成有针对性的复现方案）。</summary>
public sealed class ReproSpec
{
    /// <summary>复现目标类型：如 复现核心结果 / 复现全部实验 / 最小可信复现 / 扩展到自有权重。</summary>
    public string GoalType { get; set; } = "";
    /// <summary>目标会议/期刊与年份，例如 “CVPR 2026”。</summary>
    public string TargetVenue { get; set; } = "";
    /// <summary>目标年份（可单独填写）。</summary>
    public string TargetYear { get; set; } = "";
    /// <summary>论文类型：方法改进 / 新任务 / 新数据集 / 评测分析 等。</summary>
    public string PaperType { get; set; } = "";
    public string GpuModel { get; set; } = "";
    public string GpuCount { get; set; } = "";
    public string GpuMemoryGb { get; set; } = "";
    public string GpuHours { get; set; } = "";
    public string Deadline { get; set; } = "";
    public string ExistingCode { get; set; } = "";
    public string ExistingWeights { get; set; } = "";
    public string ExistingData { get; set; } = "";
    public string Framework { get; set; } = "";
    public string OtherConstraints { get; set; } = "";

    [JsonIgnore]
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(GoalType) && string.IsNullOrWhiteSpace(TargetVenue) && string.IsNullOrWhiteSpace(TargetYear) &&
        string.IsNullOrWhiteSpace(PaperType) && string.IsNullOrWhiteSpace(GpuModel) && string.IsNullOrWhiteSpace(GpuCount) &&
        string.IsNullOrWhiteSpace(GpuMemoryGb) && string.IsNullOrWhiteSpace(GpuHours) && string.IsNullOrWhiteSpace(Deadline) &&
        string.IsNullOrWhiteSpace(ExistingCode) && string.IsNullOrWhiteSpace(ExistingWeights) && string.IsNullOrWhiteSpace(ExistingData) &&
        string.IsNullOrWhiteSpace(Framework) && string.IsNullOrWhiteSpace(OtherConstraints);

    /// <summary>把约束条件整理为提示词中的结构化条目；未填写的字段明确标注“未指定”。</summary>
    public string Describe()
    {
        static string V(string? s) => string.IsNullOrWhiteSpace(s) ? "未指定" : s.Trim();
        var venue = V(TargetVenue);
        var year = string.IsNullOrWhiteSpace(TargetYear) ? "" : "（" + TargetYear.Trim() + "）";
        var gpu = V(GpuModel);
        var count = string.IsNullOrWhiteSpace(GpuCount) ? "" : " × " + GpuCount.Trim();
        var mem = string.IsNullOrWhiteSpace(GpuMemoryGb) ? "" : "，单卡显存 " + GpuMemoryGb.Trim() + " GB";
        var hours = string.IsNullOrWhiteSpace(GpuHours) ? "" : "；可用总 GPU 时 " + GpuHours.Trim();
        return string.Join("\n", new[]
        {
            $"- 复现目标：{V(GoalType)}",
            $"- 目标会议/年份：{venue}{year}",
            $"- 论文类型：{V(PaperType)}",
            $"- 可用算力：{gpu}{count}{mem}{hours}",
            $"- 截止日期：{V(Deadline)}",
            $"- 已有代码：{V(ExistingCode)}",
            $"- 已有权重：{V(ExistingWeights)}",
            $"- 已有数据：{V(ExistingData)}",
            $"- 技术框架：{V(Framework)}",
            $"- 其他约束：{V(OtherConstraints)}"
        });
    }

    public ReproSpec Clone() => (ReproSpec)MemberwiseClone();
}

/// <summary>结果追问会话中的一条消息（持久化于 results/{id}/chat.json）。</summary>
public sealed class ChatEntryMessage
{
    public string Id { get; set; } = AppPaths.NewId();
    /// <summary>user 或 assistant。</summary>
    public string Role { get; set; } = "user";
    /// <summary>ask / critique / repro。</summary>
    public string Mode { get; set; } = "ask";
    public string Content { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string? Model { get; set; }
    public bool IsMock { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public string? Error { get; set; }
    public ReproSpec? ReproSpec { get; set; }

    [JsonIgnore]
    public bool IsUser => string.Equals(Role, "user", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string ModeLabel => FollowUpModes.Parse(Mode).ToLabel();
}

/// <summary>一篇分析结果的追问会话线程。</summary>
public sealed class ChatThread
{
    public int SchemaVersion { get; set; } = 1;
    public string ResultId { get; set; } = "";
    public List<ChatEntryMessage> Messages { get; set; } = new();
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}
