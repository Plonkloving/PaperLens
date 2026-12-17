using System.Reflection;
using System.Text;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

/// <summary>内置模板的读取与用户覆盖机制：优先使用数据目录 templates/ 下的同名文件，缺失时回退内嵌资源。</summary>
public sealed class TemplateService
{
    private readonly AppPaths _paths;
    private readonly FileLog _log;

    public TemplateService(AppPaths paths, FileLog log)
    {
        _paths = paths;
        _log = log;
    }

    public void EnsureDefaultFiles()
    {
        CopyIfMissing("template1.md");
        CopyIfMissing("template2.md");
        CopyIfMissing("compare.md");
    }

    private void CopyIfMissing(string fileName)
    {
        try
        {
            var target = Path.Combine(_paths.TemplatesDir, fileName);
            if (File.Exists(target) && new FileInfo(target).Length > 0) return;
            var content = ReadEmbedded(fileName);
            if (content is null)
            {
                _log?.Warn($"未找到内嵌模板资源：{fileName}");
                return;
            }
            File.WriteAllText(target, content, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            _log?.Error("写入默认模板失败：" + fileName, ex);
        }
    }

    private static string? ReadEmbedded(string fileName)
    {
        var asm = Assembly.GetExecutingAssembly();
        var resource = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(".Templates." + fileName, StringComparison.OrdinalIgnoreCase) || n.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase));
        if (resource is null) return null;
        using var stream = asm.GetManifestResourceStream(resource);
        if (stream is null) return null;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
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
        return ReadEmbedded(fileName) ?? throw new InvalidOperationException($"内置模板资源缺失：{fileName}，请重新安装应用。");
    }

    public static string Template1Name => "模板一 · 深度精读与实证核验";
    public static string Template2Name => "模板二 · 深度精读 + 架构重绘";
    public static string CustomName => "自定义提示词";

    public static string Template1Description => "数据集与基准、基础模型及改进方式、已知技术原理与实现、真实性验证、消融实验对照表、局限性与未来方向。";
    public static string Template2Description => "包含模板一全部内容，并追加 Mermaid 模型架构图、各阶段输入输出与特征变化表。";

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
                    Prompt = LoadPrompt("template1.md"),
                    IsBuiltIn = true
                };
            case TemplateIds.Template2:
                return new AnalysisTemplate
                {
                    Id = TemplateIds.Template2,
                    Name = Template2Name,
                    Description = Template2Description,
                    Prompt = LoadPrompt("template2.md"),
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
        return Task.FromResult(LoadPrompt("compare.md"));
    }

    public string PreviewTemplate(string id)
    {
        var t = GetTemplate(id);
        return t.Prompt;
    }
}
