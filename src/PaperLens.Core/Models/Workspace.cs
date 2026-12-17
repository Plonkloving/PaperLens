namespace PaperLens.Core.Models;

/// <summary>工作区元数据（{workspaceRoot}/workspace.meta.json）。</summary>
public sealed class WorkspaceMeta
{
    public int SchemaVersion { get; set; } = 1;
    public string App { get; set; } = "PaperLens";
    public string WorkspaceId { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

/// <summary>工作区引导文件（%LOCALAPPDATA%\PaperLens\workspace.json，不随工作区移动）。</summary>
public sealed class WorkspaceGuide
{
    public int SchemaVersion { get; set; } = 1;
    public string WorkspaceRoot { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

public enum WorkspaceSwitchMode
{
    /// <summary>默认：把当前工作区复制迁移到新目录（保留旧目录），校验后写引导文件并重启。</summary>
    Migrate,
    /// <summary>直接使用目标目录已有工作区（缺失元数据时补建）。</summary>
    UseExisting,
    /// <summary>在目标目录新建空工作区（要求目标目录为空）。</summary>
    NewEmpty
}

public sealed class WorkspaceSwitchProgress
{
    public int Percent { get; set; }
    public string Step { get; set; } = "";
}

public sealed class WorkspaceInfo
{
    public string Root { get; set; } = "";
    public string GuideFile { get; set; } = "";
    public string? GuidedRoot { get; set; }
    public bool IsGuided { get; set; }
    public bool IsDefaultLocation { get; set; }
    public bool IsPortable { get; set; }
    public bool IsEnvOverride { get; set; }
    public bool HasMeta { get; set; }
    public string WorkspaceId { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public int PaperCount { get; set; }
    public int ResultCount { get; set; }
    public int NoteCount { get; set; }
    public int PendingSyncCount { get; set; }
    public int TaskCount { get; set; }
    public long TotalBytes { get; set; }
    public long FreeSpaceBytes { get; set; }
    public string ModeSummary { get; set; } = "";
}

public sealed class WorkspaceSwitchResult
{
    public string Root { get; set; } = "";
    public string PreviousRoot { get; set; } = "";
    public WorkspaceSwitchMode Mode { get; set; }
    public int FilesCopied { get; set; }
    public long BytesCopied { get; set; }
    public bool RestartRequired { get; set; }
    public string Message { get; set; } = "";
}
