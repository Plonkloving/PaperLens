using System.Text.Json.Serialization;

namespace PaperLens.Core.Models;

public sealed class UpdateManifestFull
{
    public string Asset { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

public sealed class UpdateManifestDelta
{
    public string FromVersion { get; set; } = "";
    public string Asset { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

/// <summary>发布清单 manifest.json（UTF-8 无 BOM），由 RSA-PSS-SHA256 签名生成 manifest.json.sig。</summary>
public sealed class UpdateManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string Version { get; set; } = "";
    public DateTime? PublishedAt { get; set; }
    public UpdateManifestFull Full { get; set; } = new();
    public List<UpdateManifestDelta> Deltas { get; set; } = new();
}

public enum UpdateStageStatus
{
    NotAvailable,
    Available,
    UpToDate,
    Downloaded,
    Failed
}

/// <summary>一次更新检查/下载的结果。</summary>
public sealed class UpdateCheckResult
{
    public bool Available { get; set; }
    public string CurrentVersion { get; set; } = "";
    public string LatestVersion { get; set; } = "";
    public UpdateManifest? Manifest { get; set; }
    public bool IsDelta { get; set; }
    public string AssetName { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string Message { get; set; } = "";
    /// <summary>核对签名所用的发布公钥指纹（SHA-256 前 16 位十六进制），证明清单来自持有发布私钥的人。</summary>
    public string SigningKeyFingerprint { get; set; } = "";
    /// <summary>清单签名（RSA-PSS-SHA256）是否验证通过。</summary>
    public bool SignatureVerified { get; set; }
    /// <summary>原始 manifest.json 字节的 SHA-256（小写十六进制），用于留痕。</summary>
    public string ManifestSha256 { get; set; } = "";
    /// <summary>manifest.json.sig 原始二进制签名的 Base64（随待应用记录保存）。</summary>
    public string ManifestSignatureBase64 { get; set; } = "";
}

/// <summary>已下载并校验通过的待应用更新包（updates-stage/stage.json）。</summary>
public sealed class StagedUpdate
{
    public int SchemaVersion { get; set; } = 1;
    public string FromVersion { get; set; } = "";
    public string ToVersion { get; set; } = "";
    public string PackagePath { get; set; } = "";
    public string PackageKind { get; set; } = "full";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string ManifestSignature { get; set; } = "";
    public string ManifestSha256 { get; set; } = "";
    public DateTime StagedAt { get; set; } = DateTime.Now;
}

public sealed class UpdateProgress
{
    public int Percent { get; set; }
    public string Step { get; set; } = "";
    public long BytesReceived { get; set; }
    public long TotalBytes { get; set; }
}

public sealed class UpdateApplyResult
{
    public bool Succeeded { get; set; }
    public string FromVersion { get; set; } = "";
    public string ToVersion { get; set; } = "";
    public string PackageKind { get; set; } = "full";
    public int FilesWritten { get; set; }
    public int FilesDeleted { get; set; }
    public string? BackupDir { get; set; }
    public string Message { get; set; } = "";
    public bool RolledBack { get; set; }
}
