using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PaperLens.Core.Services;

namespace PaperLens.Core.Models;

/// <summary>轻量 ULID（26 位 Crockford Base32：48 位毫秒时间戳 + 80 位随机数），用于笔记修订号，可按时间排序。</summary>
public static class Ulid
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private static readonly object Gate = new();
    private static readonly byte[] RandomTail = new byte[8];
    private static bool _hasRandomTail;
    private static long _lastMs;
    private static int _lastSeq;

    public static string New()
    {
        lock (Gate)
        {
            var ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            // 保证同一毫秒内生成的修订号严格单调递增：同一毫秒共享高 64 位随机尾部、末 16 位写入递增序号；
            // 跨毫秒重新随机，依靠时间戳前缀（ULID 前 10 位）保证字典序仍严格递增。
            if (ms <= _lastMs)
            {
                ms = _lastMs;
                _lastSeq++;
                if (_lastSeq > 0xFFFF)
                {
                    ms++;
                    _lastSeq = 0;
                    _hasRandomTail = false;
                }
            }
            else
            {
                _lastSeq = 0;
                _hasRandomTail = false;
            }
            _lastMs = ms;
            if (!_hasRandomTail)
            {
                RandomNumberGenerator.Fill(RandomTail);
                _hasRandomTail = true;
            }

            var bytes = new byte[16];
            var t = ms;
            for (var i = 5; i >= 0; i--) { bytes[i] = (byte)(t & 0xFF); t >>= 8; }
            Buffer.BlockCopy(RandomTail, 0, bytes, 6, 8);
            bytes[14] = (byte)((_lastSeq >> 8) & 0xFF);
            bytes[15] = (byte)(_lastSeq & 0xFF);

            // 标准 ULID 编码：128 位按大端左补 2 个 0 位后，从高位到低位分成 26 个 5 位组（共 130 位）。
            var sb = new StringBuilder(26);
            var bitPos = -2;
            for (var g = 0; g < 26; g++)
            {
                var value = 0;
                for (var b = 0; b < 5; b++)
                {
                    var idx = bitPos + b;
                    var bit = idx >= 0 && idx < 128 ? (bytes[idx >> 3] >> (7 - (idx & 7))) & 1 : 0;
                    value = (value << 1) | bit;
                }
                sb.Append(Alphabet[value]);
                bitPos += 5;
            }
            return sb.ToString();
        }
    }

    public static bool IsValid(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != 26) return false;
        foreach (var c in value)
            if (Alphabet.IndexOf(c) < 0) return false;
        return true;
    }
}

public static class NoteKinds
{
    public const string Note = "note";
    public const string Annotation = "annotation";
    public const string Analysis = "analysis";
    public const string Repro = "repro";

    public static readonly string[] All = { Note, Annotation, Analysis, Repro };

    public static string Normalize(string? kind)
    {
        var k = (kind ?? "").Trim().ToLowerInvariant();
        return All.Contains(k) ? k : Note;
    }

    public static string Label(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
    {
        Annotation => "批注",
        Analysis => "分析笔记",
        Repro => "复现笔记",
        _ => "笔记"
    };
}

public static class SyncConflictPolicies
{
    public const string KeepBoth = "keepBoth";
    public const string LatestWins = "latestWins";

    public static string Normalize(string? policy)
    {
        var p = (policy ?? "").Trim();
        return string.Equals(p, LatestWins, StringComparison.OrdinalIgnoreCase) ? LatestWins : KeepBoth;
    }
}

/// <summary>批注定位锚点：可指向论文页/引句，或分析结果中的引句/章节。</summary>
public sealed class NoteAnchor
{
    public string? PaperId { get; set; }
    public string? ResultId { get; set; }
    public int? Page { get; set; }
    public string Quote { get; set; } = "";
    public string? SectionPath { get; set; }
}

/// <summary>绑定在笔记/分析结果上的一条批注。</summary>
public sealed class NoteAnnotation
{
    public string AnnotationId { get; set; } = AppPaths.NewId();
    public NoteAnchor Anchor { get; set; } = new();
    public string Comment { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// 可同步笔记（不可变修订模型）：每次修改产生新的 revision，旧修订保留在 notes/cache/{noteId}/{revision}.json，
/// 待同步队列 sync/outbox/ 记录未上传修订；删除为软删除（deleted=true）并同步墓碑。
/// </summary>
public sealed class NoteDocument
{
    public int SchemaVersion { get; set; } = 1;
    public string NoteId { get; set; } = AppPaths.NewId();
    public string Kind { get; set; } = NoteKinds.Note;
    public string Revision { get; set; } = Ulid.New();
    public string? ParentRevision { get; set; }
    public string? BaseRevision { get; set; }
    public string Title { get; set; } = "";
    public string ContentMarkdown { get; set; } = "";
    public List<string> PaperIds { get; set; } = new();
    public string? ResultId { get; set; }
    public List<NoteAnnotation> Annotations { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public string DeviceId { get; set; } = "";
    public bool Deleted { get; set; }
    /// <summary>正文+标题+批注的 SHA-256（十六进制），用于冲突判断与完整性校验。</summary>
    public string ContentHash { get; set; } = "";

    [JsonIgnore]
    public string KindLabel => NoteKinds.Label(Kind);

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? "未命名笔记" : Title;

    /// <summary>删除标记修订只保留元数据正文；计算内容哈希。</summary>
    public static string ComputeHash(string? title, string? content, IEnumerable<NoteAnnotation>? annotations)
    {
        var sb = new StringBuilder();
        sb.Append(title ?? "").Append('\u0001').Append(content ?? "").Append('\u0001');
        if (annotations is not null)
        {
            foreach (var a in annotations.OrderBy(a => a.AnnotationId, StringComparer.Ordinal))
            {
                var anchor = a.Anchor ?? new NoteAnchor();
                sb.Append(a.AnnotationId).Append('\u0002')
                  .Append(anchor.PaperId ?? "").Append('\u0002').Append(anchor.ResultId ?? "").Append('\u0002')
                  .Append(anchor.Page?.ToString() ?? "").Append('\u0002').Append(anchor.Quote ?? "").Append('\u0002')
                  .Append(anchor.SectionPath ?? "").Append('\u0002').Append(a.Comment ?? "").Append('\u0003');
            }
        }
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public void RefreshHash() => ContentHash = ComputeHash(Title, ContentMarkdown, Annotations);

    public NoteDocument Clone()
    {
        var json = JsonSerializer.Serialize(this, ConfigService.JsonOpts);
        return JsonSerializer.Deserialize<NoteDocument>(json, ConfigService.JsonOpts)!;
    }
}

/// <summary>notes/index.json 中的摘要条目。</summary>
public sealed class NoteSummary
{
    public string NoteId { get; set; } = "";
    public string Kind { get; set; } = NoteKinds.Note;
    public string Title { get; set; } = "";
    public string Revision { get; set; } = "";
    public string Preview { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public bool Deleted { get; set; }
    public List<string> PaperIds { get; set; } = new();
    public string? ResultId { get; set; }
    public int AnnotationCount { get; set; }
    public List<string> Tags { get; set; } = new();
    /// <summary>本地修订是否已进入待同步队列（true 表示尚未确认上传）。</summary>
    public bool PendingSync { get; set; }

    [JsonIgnore]
    public string KindLabel => NoteKinds.Label(Kind);

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? "未命名笔记" : Title;
}

public sealed class NoteIndex
{
    public int SchemaVersion { get; set; } = 1;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public List<NoteSummary> Notes { get; set; } = new();
}

/// <summary>待同步队列条目（sync/outbox/{revision}.json），与缓存中的修订内容一致。</summary>
public sealed class OutboxItem
{
    public int SchemaVersion { get; set; } = 1;
    public string NoteId { get; set; } = "";
    public string Revision { get; set; } = "";
    public DateTime QueuedAt { get; set; } = DateTime.Now;
    public NoteDocument Document { get; set; } = new();
}

/// <summary>同步游标与状态（sync/state.json）。</summary>
public sealed class SyncState
{
    public int SchemaVersion { get; set; } = 1;
    public DateTime? LastSyncAt { get; set; }
    public DateTime? LastFullSyncAt { get; set; }
    public DateTime? LastIncrementalAt { get; set; }
    public int LastPushed { get; set; }
    public int LastPulled { get; set; }
    public int LastConflicts { get; set; }
    public string? LastError { get; set; }
    public string? LastResult { get; set; }
}

/// <summary>本机设备标识（device.json），用于冲突平局裁决与修订来源记录。</summary>
public sealed class DeviceInfo
{
    public int SchemaVersion { get; set; } = 1;
    public string DeviceId { get; set; } = AppPaths.NewId();
    public string Name { get; set; } = Environment.MachineName;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
