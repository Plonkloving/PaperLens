using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

public sealed class CcfaPackRef
{
    public string Name { get; set; } = "CCFA-Skills";
    public string Version { get; set; } = "";
    public string Source { get; set; } = CcfaPackService.DefaultSource;
    public string Commit { get; set; } = "";
    public string License { get; set; } = "MIT";
}

public sealed class TemplateStateEntry
{
    public string FileName { get; set; } = "";
    /// <summary>当前 CCFA 默认模板的 SHA-256（统一 LF 换行后计算）。</summary>
    public string Sha256 { get; set; } = "";
    public string PackVersion { get; set; } = "";
    /// <summary>default（与 CCFA 默认一致）/ migrated（旧 v1.0.0 默认已自动替换并备份）/ customized（用户自定义，保留）。</summary>
    public string Status { get; set; } = "default";
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public string? BackupFile { get; set; }
}

public sealed class TemplatesState
{
    public int SchemaVersion { get; set; } = 1;
    public CcfaPackRef Pack { get; set; } = new();
    public Dictionary<string, TemplateStateEntry> Templates { get; set; } = new();
}

/// <summary>单个默认模板的状态（界面展示与测试用）。</summary>
public sealed class TemplateStatus
{
    public string TemplateId { get; set; } = "";
    public string FileName { get; set; } = "";
    public string PackLabel { get; set; } = "";
    public string PackVersion { get; set; } = "";
    public string Status { get; set; } = "default";
    public bool IsCustomized => Status == "customized";
    public string? BackupFile { get; set; }
    public string Footer { get; set; } = "";
}

/// <summary>
/// 内置模板的读取、CCFA 默认迁移与用户覆盖机制：
/// 优先使用工作区 templates/ 下的同名文件，缺失时回退内嵌资源。
/// 首次启动（或从 v1.0.0 升级）时：缺失则释放 CCFA 默认模板；旧 v1.0.0 默认模板自动备份为 *.v1-backup.md 并替换；
/// 用户改过的模板保留并标记“已自定义（默认来源 CCFA v0.13.0）”，可一键恢复 CCFA 默认。
/// </summary>
public sealed class TemplateService
{
    public static readonly Dictionary<string, string> LegacyV1Hashes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["template1.md"] = "d626ab84bdb4f5d05dd23f70f2b762cec1c6d2e493321f66784c72ab6a34bfcf",
        ["template2.md"] = "cab025529a3ea169b2095f0d0476b9431b5fe888dd2ee05af644d7543a93621b",
        ["compare.md"] = "6e7aaa5aba1053416adf6d9980aae4463469597b19ea6e3c2a01a94e463de512"
    };

    private static readonly (string Id, string FileName)[] DefaultTemplates =
    {
        ("template1", CcfaPackService.Template1File),
        ("template2", CcfaPackService.Template2File),
        ("compare", CcfaPackService.CompareFile)
    };

    private readonly AppPaths _paths;
    private readonly FileLog _log;
    private readonly CcfaPackService _pack;
    private readonly object _gate = new();
    private TemplatesState _state = new();

    public TemplateService(AppPaths paths, FileLog log, CcfaPackService? pack = null)
    {
        _paths = paths;
        _log = log;
        _pack = pack ?? CcfaPackService.Instance;
    }

    public string TemplatesStateFile => Path.Combine(_paths.TemplatesDir, "templates.json");
    public CcfaPackInfo PackInfo => _pack.Info;
    public string PackVersion => _pack.Version;
    public string PackSource => _pack.Source;
    public string PackCommit => _pack.Commit;
    public string PackAttribution => _pack.Attribution;

    public void EnsureDefaultFiles()
    {
        lock (_gate)
        {
            var state = LoadState();
            var migrated = new List<string>();
            var customized = new List<string>();
            foreach (var (id, fileName) in DefaultTemplates)
            {
                var existingEntry = state.Templates.TryGetValue(id, out var old) ? old : null;
                var entry = EnsureOne(fileName, existingEntry);
                state.Templates[id] = entry;
                if (entry.Status == "migrated") migrated.Add(fileName + " → " + (entry.BackupFile ?? "(无备份)"));
                if (entry.Status == "customized") customized.Add(fileName);
            }
            state.Pack = new CcfaPackRef
            {
                Name = _pack.Info.Name,
                Version = _pack.Version,
                Source = _pack.Source,
                Commit = _pack.Commit,
                License = _pack.License
            };
            SaveState(state);
            _state = state;

            _pack.EnsureReferenceFiles(_paths.CcfaDir, _log);
            if (migrated.Count > 0)
                _log.Info($"已将 v1.0.0 旧默认模板自动替换为 {_pack.Attribution} 默认模板，并备份旧文件：{string.Join("；", migrated)}");
            if (customized.Count > 0)
                _log.Info($"检测到自定义模板（已保留，默认来源 {_pack.PackLabel}，可在设置页恢复默认）：{string.Join("、", customized)}");
        }
    }

    private TemplateStateEntry EnsureOne(string fileName, TemplateStateEntry? previous)
    {
        var embedded = _pack.GetTemplateDefault(fileName);
        var defaultHash = HashNormalized(embedded);
        var target = Path.Combine(_paths.TemplatesDir, fileName);
        var entry = new TemplateStateEntry
        {
            FileName = fileName,
            Sha256 = defaultHash,
            PackVersion = _pack.Version,
            Status = "default",
            UpdatedAt = DateTime.Now,
            BackupFile = previous?.BackupFile
        };

        try
        {
            if (!File.Exists(target) || new FileInfo(target).Length == 0)
            {
                WriteAtomic(target, embedded);
                entry.Status = "default";
                return entry;
            }

            var existing = File.ReadAllText(target, Encoding.UTF8);
            var existingHash = HashNormalized(existing);
            if (existingHash == defaultHash)
            {
                entry.Status = "default";
                return entry;
            }

            if (LegacyV1Hashes.TryGetValue(fileName, out var legacyHash) && string.Equals(existingHash, legacyHash, StringComparison.OrdinalIgnoreCase))
            {
                // 旧 v1.0.0 默认模板：备份后替换为 CCFA 默认。
                var backupName = Path.GetFileNameWithoutExtension(fileName) + ".v1-backup.md";
                var backupPath = Path.Combine(_paths.TemplatesDir, backupName);
                File.WriteAllText(backupPath, existing, new UTF8Encoding(false));
                WriteAtomic(target, embedded);
                entry.Status = "migrated";
                entry.BackupFile = backupName;
                return entry;
            }

            // 用户自定义内容：保留，不覆盖。
            entry.Status = "customized";
            return entry;
        }
        catch (Exception ex)
        {
            _log?.Warn($"处理默认模板失败（{fileName}）：{ex.Message}");
            entry.Status = "customized";
            return entry;
        }
    }

    private TemplatesState LoadState()
    {
        try
        {
            if (!File.Exists(TemplatesStateFile)) return new TemplatesState();
            var state = JsonSerializer.Deserialize<TemplatesState>(File.ReadAllText(TemplatesStateFile, Encoding.UTF8), ConfigService.JsonOpts);
            if (state is null) return new TemplatesState();
            state.Templates ??= new Dictionary<string, TemplateStateEntry>();
            state.Pack ??= new CcfaPackRef();
            return state;
        }
        catch (Exception ex)
        {
            try
            {
                var backup = TemplatesStateFile + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}";
                File.Move(TemplatesStateFile, backup, overwrite: true);
                _log?.Warn("templates.json 解析失败，已备份为 " + backup + " 并重建。");
            }
            catch { /* ignore */ }
            _log?.Warn("读取 templates.json 失败：" + ex.Message);
            return new TemplatesState();
        }
    }

    private void SaveState(TemplatesState state)
    {
        try
        {
            var json = JsonSerializer.Serialize(state, ConfigService.JsonOpts);
            WriteAtomic(TemplatesStateFile, json);
        }
        catch (Exception ex)
        {
            _log?.Warn("保存 templates.json 失败：" + ex.Message);
        }
    }

    public static string HashNormalized(string text)
    {
        var normalized = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>读取指定模板的当前状态；若尚未执行 EnsureDefaultFiles，则按磁盘内容即时判断。</summary>
    public TemplateStatus GetStatus(string templateId)
    {
        var id = NormalizeTemplateId(templateId);
        var fileName = DefaultTemplates.First(t => t.Id == id).FileName;
        var embedded = _pack.GetTemplateDefault(fileName);
        var defaultHash = HashNormalized(embedded);
        var target = Path.Combine(_paths.TemplatesDir, fileName);
        TemplateStateEntry? entry = null;
        lock (_gate)
        {
            if (_state.Templates.Count == 0) _state = LoadState();
            _state.Templates.TryGetValue(id, out entry);
        }
        string status;
        if (!File.Exists(target) || new FileInfo(target).Length == 0) status = "default";
        else
        {
            try
            {
                var hash = HashNormalized(File.ReadAllText(target, Encoding.UTF8));
                status = hash == defaultHash ? "default" : "customized";
            }
            catch
            {
                status = "customized";
            }
        }
        return new TemplateStatus
        {
            TemplateId = id,
            FileName = fileName,
            PackLabel = _pack.PackLabel,
            PackVersion = _pack.Version,
            Status = status,
            BackupFile = entry?.BackupFile,
            Footer = status == "customized"
                ? $"已自定义（默认来源 {_pack.PackLabel}，可恢复默认）"
                : $"默认模板来源：{_pack.Attribution}"
        };
    }

    /// <summary>恢复指定模板为 CCFA 默认；若当前为自定义内容，先备份为 *.custom-backup-时间戳.md。</summary>
    public TemplateStatus RestoreDefault(string templateId)
    {
        var id = NormalizeTemplateId(templateId);
        var fileName = DefaultTemplates.First(t => t.Id == id).FileName;
        var embedded = _pack.GetTemplateDefault(fileName);
        var target = Path.Combine(_paths.TemplatesDir, fileName);
        lock (_gate)
        {
            var state = LoadState();
            var entry = new TemplateStateEntry
            {
                FileName = fileName,
                Sha256 = HashNormalized(embedded),
                PackVersion = _pack.Version,
                Status = "default",
                UpdatedAt = DateTime.Now
            };
            try
            {
                if (File.Exists(target))
                {
                    var existing = File.ReadAllText(target, Encoding.UTF8);
                    if (HashNormalized(existing) != entry.Sha256)
                    {
                        var backupName = $"{Path.GetFileNameWithoutExtension(fileName)}.custom-backup-{DateTime.Now:yyyyMMddHHmmss}.md";
                        File.WriteAllText(Path.Combine(_paths.TemplatesDir, backupName), existing, new UTF8Encoding(false));
                        entry.BackupFile = backupName;
                    }
                }
                WriteAtomic(target, embedded);
            }
            catch (Exception ex)
            {
                throw new IOException("恢复默认模板失败：" + ex.Message, ex);
            }
            state.Templates[id] = entry;
            state.Pack = new CcfaPackRef { Name = _pack.Info.Name, Version = _pack.Version, Source = _pack.Source, Commit = _pack.Commit, License = _pack.License };
            SaveState(state);
            _state = state;
        }
        _log?.Info($"已恢复 CCFA 默认模板：{fileName}（{_pack.PackLabel}）。");
        return GetStatus(id);
    }

    private static string NormalizeTemplateId(string? templateId)
    {
        var raw = (templateId ?? "").Trim().ToLowerInvariant();
        return raw is "template1" or "template2" or "compare" ? raw : "template1";
    }

    private string LoadPrompt(string fileName)
    {
        try
        {
            var path = Path.Combine(_paths.TemplatesDir, fileName);
            if (File.Exists(path))
            {
                var text = File.ReadAllText(path, Encoding.UTF8);
                if (!string.IsNullOrWhiteSpace(text)) return text;
            }
        }
        catch (Exception ex)
        {
            _log?.Warn($"读取模板覆盖文件失败，回退内嵌版本：{fileName}，{ex.Message}");
        }
        return _pack.GetTemplateDefault(fileName);
    }

    public static string Template1Name => "模板一 · 审读与证据核验";
    public static string Template2Name => "模板二 · 审读与复现蓝图";
    public static string CustomName => "自定义提示词";

    public static string Template1Description => "CCFA 单篇科学审读：证据基线、总体结论、主张—证据矩阵、实验与消融复核、主要问题、新颖性定位、复现要点与原文依据索引。";
    public static string Template2Description => "包含模板一全部 9 节，并追加 Mermaid 模型架构图、各阶段输入输出与特征变化表、可执行的复现实验蓝图。";

    public AnalysisTemplate GetTemplate(string? id)
    {
        switch (id)
        {
            case TemplateIds.Template1:
                return new AnalysisTemplate
                {
                    Id = TemplateIds.Template1,
                    Name = Template1Name,
                    Description = Template1Description,
                    Prompt = LoadPrompt(CcfaPackService.Template1File),
                    IsBuiltIn = true
                };
            case TemplateIds.Template2:
                return new AnalysisTemplate
                {
                    Id = TemplateIds.Template2,
                    Name = Template2Name,
                    Description = Template2Description,
                    Prompt = LoadPrompt(CcfaPackService.Template2File),
                    IsBuiltIn = true
                };
            default:
                return new AnalysisTemplate
                {
                    Id = TemplateIds.Custom,
                    Name = CustomName,
                    Description = "完全使用用户填写的提示词进行分析（仍需遵守证据纪律）。",
                    Prompt = "",
                    IsBuiltIn = false
                };
        }
    }

    public Task<string> GetComparePromptAsync()
    {
        return Task.FromResult(LoadPrompt(CcfaPackService.CompareFile));
    }

    public string PreviewTemplate(string id)
    {
        var t = GetTemplate(id);
        return t.Prompt;
    }

    /// <summary>模板/对比提示词默认编译自哪些 CCFA 技能（自定义模板为空）。</summary>
    public IReadOnlyList<string> GetCcfaSkills(string? templateId)
    {
        var key = (templateId ?? "").Trim().ToLowerInvariant();
        return key switch
        {
            TemplateIds.Template1 => _pack.GetDefaultSkills("template1"),
            TemplateIds.Template2 => _pack.GetDefaultSkills("template2"),
            "compare" => _pack.GetDefaultSkills("compare"),
            _ => Array.Empty<string>()
        };
    }
}
