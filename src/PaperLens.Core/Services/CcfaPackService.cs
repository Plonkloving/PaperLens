using System.Text;
using System.Text.Json;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

public sealed class CcfaPackSkill
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
}

public sealed class CcfaPackFile
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

/// <summary>ccfa-pack.json 的内容：CCFA-Skills 来源、版本、映射到默认提示词的技能与原文文件校验清单。</summary>
public sealed class CcfaPackInfo
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Source { get; set; } = "";
    public string Commit { get; set; } = "";
    public string License { get; set; } = "";
    public string LicenseHolder { get; set; } = "";
    public List<CcfaPackSkill> Skills { get; set; } = new();
    public Dictionary<string, List<string>> UsedByDefaults { get; set; } = new();
    public List<CcfaPackFile> Files { get; set; } = new();
}

/// <summary>
/// CCFA-Skills 默认提示词包：把 CCFA-Skills v0.13.0（MIT）的编排规则编译为 PaperLens 的默认模板与追问/复现提示词，
/// 不把整仓原文注入每次请求；同时提供来源、技能清单与文件校验值用于界面展示与审计。
/// </summary>
public sealed class CcfaPackService
{
    public const string DefaultSource = "https://github.com/mikubaka88/CCFA-Skills";
    public const string Template1File = "template1.md";
    public const string Template2File = "template2.md";
    public const string CompareFile = "compare.md";
    public const string PromptAsk = "followup-ask";
    public const string PromptCritique = "followup-critique";
    public const string PromptRepro = "followup-repro";

    private static readonly Lazy<CcfaPackService> LazyInstance = new(() => new CcfaPackService());
    public static CcfaPackService Instance => LazyInstance.Value;

    private readonly CcfaPackInfo _info;
    private readonly string _packJson;
    private readonly string _licenseText;

    public CcfaPackService()
    {
        _packJson = EmbeddedResources.ReadText(".CcfaSkills.ccfa-pack.json") ?? "{}";
        _licenseText = EmbeddedResources.ReadText(".CcfaSkills.LICENSE") ?? "";
        try
        {
            _info = JsonSerializer.Deserialize<CcfaPackInfo>(_packJson, ConfigService.JsonOpts) ?? new CcfaPackInfo();
        }
        catch
        {
            _info = new CcfaPackInfo();
        }
        if (string.IsNullOrWhiteSpace(_info.Name)) _info.Name = "CCFA-Skills";
        if (string.IsNullOrWhiteSpace(_info.Source)) _info.Source = DefaultSource;
    }

    public CcfaPackInfo Info => _info;
    public string Version => _info.Version;
    public string Source => _info.Source;
    public string Commit => _info.Commit;
    public string License => _info.License;
    public string LicenseHolder => _info.LicenseHolder;
    public string PackJson => _packJson;
    public string LicenseText => _licenseText;
    public IReadOnlyList<CcfaPackFile> Files => _info.Files;

    /// <summary>例如 “CCFA-Skills v0.13.0”。</summary>
    public string PackLabel => string.IsNullOrWhiteSpace(_info.Version) ? _info.Name : $"{_info.Name} v{_info.Version}";

    /// <summary>例如 “CCFA-Skills v0.13.0（MIT，commit 1789695887b6）”。</summary>
    public string Attribution => string.IsNullOrWhiteSpace(_info.Version)
        ? $"{_info.Name}（{_info.License}）"
        : $"{_info.Name} v{_info.Version}（{_info.License}，commit {(Commit.Length > 12 ? Commit[..12] : Commit)}）";

    public IReadOnlyList<string> GetDefaultSkills(string key)
    {
        if (_info.UsedByDefaults is not null && _info.UsedByDefaults.TryGetValue(key, out var list) && list is not null)
            return list;
        return Array.Empty<string>();
    }

    /// <summary>读取内嵌的默认模板原文（CCFA 适配版）。</summary>
    public string GetTemplateDefault(string fileName)
    {
        var text = EmbeddedResources.ReadText(".Templates." + fileName);
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException($"内置模板资源缺失：{fileName}，请重新安装应用。");
        return text;
    }

    /// <summary>读取内嵌的追问/批判/复现提示词（key: followup-ask / followup-critique / followup-repro）。</summary>
    public string GetPrompt(string key)
    {
        var safeKey = key switch
        {
            PromptAsk => PromptAsk,
            PromptCritique => PromptCritique,
            PromptRepro => PromptRepro,
            _ => throw new ArgumentException("未知的 CCFA 提示词键：" + key, nameof(key))
        };
        var text = EmbeddedResources.ReadText(".Prompts." + safeKey + ".md");
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException($"内置提示词资源缺失：{safeKey}，请重新安装应用。");
        return text;
    }

    /// <summary>把 CCFA 清单与许可证释放到工作区 ccfa/ 目录，便于离线查看来源与审计。</summary>
    public void EnsureReferenceFiles(string ccfaDir, FileLog? log = null)
    {
        try
        {
            Directory.CreateDirectory(ccfaDir);
            WriteIfChanged(Path.Combine(ccfaDir, "ccfa-pack.json"), _packJson);
            if (!string.IsNullOrWhiteSpace(_licenseText))
                WriteIfChanged(Path.Combine(ccfaDir, "LICENSE"), _licenseText);
        }
        catch (Exception ex)
        {
            log?.Warn("写入 CCFA 来源参考文件失败：" + ex.Message);
        }
    }

    private static void WriteIfChanged(string path, string content)
    {
        if (File.Exists(path))
        {
            try
            {
                if (File.ReadAllText(path, Encoding.UTF8) == content) return;
            }
            catch { /* 覆盖重写 */ }
        }
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}
