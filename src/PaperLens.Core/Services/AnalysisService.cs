using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

public sealed class AnalysisException : Exception
{
    public AnalysisException(string message) : base(message) { }
    public AnalysisException(string message, Exception inner) : base(message, inner) { }
}

public sealed class AnalysisProgress
{
    public int Percent { get; set; }
    public string Step { get; set; } = "";
}

/// <summary>分析编排：单篇分析（模板一/模板二/自定义 + 技能 + 长文 map-reduce）与多篇对比（基于单篇结果）。</summary>
public sealed class AnalysisService
{
    public const int MaxCompareItems = 10;
    public const string CompareTemplateId = "compare";
    public const string CompareTemplateName = "跨论文对比分析";

    private readonly ConfigService _config;
    private readonly PaperLibraryService _papers;
    private readonly ResultService _results;
    private readonly TemplateService _templates;
    private readonly SkillService _skills;
    private readonly LlmClient _llm;
    private readonly FileLog _log;

    public AnalysisService(ConfigService config, PaperLibraryService papers, ResultService results,
        TemplateService templates, SkillService skills, LlmClient llm, FileLog log)
    {
        _config = config;
        _papers = papers;
        _results = results;
        _templates = templates;
        _skills = skills;
        _llm = llm;
        _log = log;
    }

    // ---------------------------------------------------------------- 单篇分析

    public async Task<ResultRecord> AnalyzeSingleAsync(
        string paperId,
        string? templateId,
        string? customPrompt,
        IProgress<AnalysisProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        Report(progress, 2, "读取模型配置");
        var cfg = _config.LoadRuntime();
        EnsureModelReady(cfg.Model);

        Report(progress, 4, "加载论文与模板");
        var paper = await _papers.GetAsync(paperId) ?? throw new AnalysisException("论文不存在或已被删除，请重新选择。");
        if (string.IsNullOrWhiteSpace(paper.FullText)) throw new AnalysisException("该论文没有可用的正文文本，无法分析。");

        var (tplId, tplName, tplPrompt, extraPrompt) = ResolveTemplate(templateId, customPrompt);

        // 1) 论文阅读技能（内置 + 数据目录 + 自定义目录 + 本机已安装）
        var selection = new SkillSelection();
        if (cfg.Analysis.UseSkills)
        {
            Report(progress, 6, "匹配论文阅读技能");
            var ctx = new SkillRunContext
            {
                TaskType = TaskType.SingleAnalysis,
                TemplateId = tplId,
                TemplateName = tplName,
                CustomPrompt = extraPrompt,
                Papers = new List<PaperRecord> { paper },
                PaperTitles = new List<string> { paper.Title }
            };
            selection = await _skills.RunForTaskAsync(cfg, ctx, ct);
            Report(progress, 8, selection.AnyUsed ? $"已调用 {selection.Results.Count} 个技能" : "无可用技能，按内置模板分析");
        }
        else
        {
            Report(progress, 8, "已在设置中关闭技能调用");
        }

        // 2) 判断是否需要分块
        var chunks = TextChunker.Split(paper, cfg.Model.MaxInputChars, cfg.Analysis.MaxChunks);
        var promptTokens = 0;
        var completionTokens = 0;
        string finalText;
        string finalModel;
        var chunkCount = 0;

        if (chunks.Count == 0)
        {
            Report(progress, 12, "构建分析提示词");
            var messages = PromptComposer.BuildSingleMessages(paper, tplId, tplName, tplPrompt, extraPrompt, selection.Results, cfg.Model.MaxInputChars);
            Report(progress, 25, "调用模型进行单篇分析");
            var resp = await _llm.CompleteAsync(cfg.Model, messages, ct, cfg.Analysis.RetryCount);
            promptTokens += resp.PromptTokens;
            completionTokens += resp.CompletionTokens;
            finalText = resp.Content;
            finalModel = string.IsNullOrWhiteSpace(resp.Model) ? cfg.Model.Model : resp.Model;
        }
        else
        {
            // map 阶段：逐块抽取证据笔记
            chunkCount = chunks.Count;
            var notes = new List<string>();
            for (var i = 0; i < chunks.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var percent = 10 + (int)(45.0 * i / chunks.Count);
                Report(progress, percent, $"分块证据抽取 {i + 1}/{chunks.Count}");
                var chunkMessages = PromptComposer.BuildChunkMessages(paper, chunks[i], extraPrompt, selection.Results);
                var chunkResp = await _llm.CompleteAsync(cfg.Model, chunkMessages, ct, cfg.Analysis.RetryCount);
                promptTokens += chunkResp.PromptTokens;
                completionTokens += chunkResp.CompletionTokens;
                notes.Add(chunkResp.Content);
            }

            // reduce 阶段：汇总证据并产出完整分析
            Report(progress, 60, "汇总分块证据并生成完整分析");
            var mergeMessages = PromptComposer.BuildMergeMessages(paper, tplId, tplName, tplPrompt, extraPrompt, selection.Results, notes, chunks.Count, cfg.Model.MaxInputChars);
            var mergeResp = await _llm.CompleteAsync(cfg.Model, mergeMessages, ct, cfg.Analysis.RetryCount);
            promptTokens += mergeResp.PromptTokens;
            completionTokens += mergeResp.CompletionTokens;
            finalText = mergeResp.Content;
            finalModel = string.IsNullOrWhiteSpace(mergeResp.Model) ? cfg.Model.Model : mergeResp.Model;
        }

        Report(progress, 90, "整理并保存分析结果");
        var markdown = CleanMarkdown(finalText);
        if (markdown.Length == 0) throw new AnalysisException("模型返回了空的分析内容，无法保存结果。");

        sw.Stop();
        var record = new ResultRecord
        {
            Id = AppPaths.NewId(),
            Kind = "single",
            Title = paper.ShortTitle,
            PaperIds = new List<string> { paper.Id },
            PaperTitles = new List<string> { paper.Title },
            TemplateId = tplId,
            TemplateName = tplName,
            // 自定义模板：用户提示词本身就是模板正文；内置模板：仅记录叠加的补充要求。
            CustomPrompt = tplId == TemplateIds.Custom
                ? tplPrompt.Trim()
                : (string.IsNullOrWhiteSpace(extraPrompt) ? null : extraPrompt!.Trim()),
            Model = finalModel,
            EndpointHost = cfg.Model.EndpointHost,
            CreatedAt = DateTime.Now,
            DurationMs = sw.ElapsedMilliseconds,
            InputChars = paper.FullText.Length,
            ChunkCount = chunkCount,
            IsMock = cfg.Model.IsMock,
            SkillsUsed = selection.AnyUsed,
            UsedSkills = selection.Results.Select(r => r.Skill.Id).ToList(),
            SkillNotes = selection.Notes,
            PromptTokens = promptTokens,
            CompletionTokens = completionTokens,
            CcfaPackVersion = tplId == TemplateIds.Custom ? null : _templates.PackVersion,
            CcfaSkills = tplId == TemplateIds.Custom ? new List<string>() : _templates.GetCcfaSkills(tplId).ToList()
        };
        await _results.SaveAsync(record, markdown, ct);
        Report(progress, 100, "已保存分析结果");
        _log.Info($"单篇分析完成：{record.DisplayTitle}｜{tplName}｜chars={record.InputChars}｜chunks={chunkCount}｜duration={record.DurationMs}ms｜mock={record.IsMock}｜ccfa={record.CcfaPackVersion ?? "-"}");
        return record;
    }

    // ---------------------------------------------------------------- 多篇对比

    public async Task<ResultRecord> CompareResultsAsync(
        IReadOnlyList<string> resultIds,
        string? customPrompt,
        IProgress<AnalysisProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        Report(progress, 2, "读取模型配置");
        var cfg = _config.LoadRuntime();
        EnsureModelReady(cfg.Model);

        var ids = (resultIds ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ids.Count < 2) throw new AnalysisException("多篇对比至少需要选择 2 份单篇分析结果。");
        if (ids.Count > MaxCompareItems) throw new AnalysisException($"一次对比最多选择 {MaxCompareItems} 份单篇分析结果，当前选择了 {ids.Count} 份。");

        Report(progress, 6, "加载所选单篇分析结果");
        var items = new List<(ResultRecord Record, string Markdown)>();
        var missing = new List<string>();
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            var bundle = await _results.GetAsync(id);
            if (bundle is null) { missing.Add(id); continue; }
            if (bundle.Record.IsComparison)
                throw new AnalysisException($"《{bundle.Record.DisplayTitle}》本身是多篇对比结果，请选择单篇分析结果进行对比。");
            if (string.IsNullOrWhiteSpace(bundle.Markdown))
                throw new AnalysisException($"《{bundle.Record.DisplayTitle}》的正文为空，无法参与对比。");
            items.Add((bundle.Record, bundle.Markdown));
        }
        if (missing.Count > 0) throw new AnalysisException($"有 {missing.Count} 份分析结果不存在或已被删除，请刷新结果列表后重试。");

        // 技能
        var selection = new SkillSelection();
        if (cfg.Analysis.UseSkills)
        {
            Report(progress, 10, "匹配论文阅读技能");
            var ctx = new SkillRunContext
            {
                TaskType = TaskType.Comparison,
                TemplateId = CompareTemplateId,
                TemplateName = CompareTemplateName,
                CustomPrompt = customPrompt,
                PaperTitles = items.SelectMany(i => i.Record.PaperTitles).Distinct().ToList()
            };
            selection = await _skills.RunForTaskAsync(cfg, ctx, ct);
            Report(progress, 14, selection.AnyUsed ? $"已调用 {selection.Results.Count} 个技能" : "无可用技能，按内置对比方法分析");
        }

        Report(progress, 20, "构建多篇对比提示词");
        var comparePrompt = await _templates.GetComparePromptAsync();
        var messages = PromptComposer.BuildComparisonMessages(items, comparePrompt, customPrompt, selection.Results, cfg.Model.MaxInputChars);

        Report(progress, 40, $"调用模型进行跨论文对比（{items.Count} 份结果）");
        var resp = await _llm.CompleteAsync(cfg.Model, messages, ct, cfg.Analysis.RetryCount);

        Report(progress, 90, "整理并保存对比结果");
        var markdown = CleanMarkdown(resp.Content);
        if (markdown.Length == 0) throw new AnalysisException("模型返回了空的对比内容，无法保存结果。");

        var paperIds = items.SelectMany(i => i.Record.PaperIds).Distinct().ToList();
        var paperTitles = items.SelectMany(i => i.Record.PaperTitles).Distinct().ToList();
        var sourceTitles = items.Select(i => i.Record.DisplayTitle).ToList();
        var title = BuildCompareTitle(sourceTitles);

        sw.Stop();
        var record = new ResultRecord
        {
            Id = AppPaths.NewId(),
            Kind = "comparison",
            Title = title,
            PaperIds = paperIds,
            PaperTitles = paperTitles,
            TemplateId = CompareTemplateId,
            TemplateName = CompareTemplateName,
            CustomPrompt = string.IsNullOrWhiteSpace(customPrompt) ? null : customPrompt!.Trim(),
            Model = string.IsNullOrWhiteSpace(resp.Model) ? cfg.Model.Model : resp.Model,
            EndpointHost = cfg.Model.EndpointHost,
            CreatedAt = DateTime.Now,
            DurationMs = sw.ElapsedMilliseconds,
            InputChars = items.Sum(i => i.Markdown.Length),
            ChunkCount = 0,
            IsMock = cfg.Model.IsMock,
            SkillsUsed = selection.AnyUsed,
            UsedSkills = selection.Results.Select(r => r.Skill.Id).ToList(),
            SkillNotes = selection.Notes,
            PromptTokens = resp.PromptTokens,
            CompletionTokens = resp.CompletionTokens,
            SourceResultIds = ids,
            CcfaPackVersion = _templates.PackVersion,
            CcfaSkills = _templates.GetCcfaSkills("compare").ToList()
        };
        await _results.SaveAsync(record, markdown, ct);
        Report(progress, 100, "已保存对比结果");
        _log.Info($"多篇对比完成：{record.DisplayTitle}｜sources={ids.Count}｜chars={record.InputChars}｜duration={record.DurationMs}ms｜mock={record.IsMock}｜ccfa={record.CcfaPackVersion ?? "-"}");
        return record;
    }

    // ---------------------------------------------------------------- 辅助

    private static void EnsureModelReady(ModelConfig model)
    {
        var errors = LlmClient.ValidateRuntime(model);
        if (errors.Count > 0) throw new AnalysisException("模型配置不可用：" + string.Join("；", errors));
    }

    private (string Id, string Name, string Prompt, string? ExtraPrompt) ResolveTemplate(string? templateId, string? customPrompt)
    {
        var custom = (customPrompt ?? "").Trim();
        var raw = (templateId ?? "").Trim().ToLowerInvariant();
        if (raw == TemplateIds.Custom || (raw != TemplateIds.Template1 && raw != TemplateIds.Template2))
        {
            if (custom.Length == 0) throw new AnalysisException("使用“自定义提示词”时，请先填写要发送给模型的分析要求。");
            if (custom.Length < 10) throw new AnalysisException("自定义提示词过短（至少 10 个字符），请更具体地描述分析要求。");
            return (TemplateIds.Custom, TemplateService.CustomName, custom, null);
        }
        var tpl = _templates.GetTemplate(raw);
        if (string.IsNullOrWhiteSpace(tpl.Prompt))
            throw new AnalysisException($"内置模板 {raw} 内容为空，请检查数据目录 templates/ 或重新安装应用。");
        return (tpl.Id, tpl.Name, tpl.Prompt, custom.Length == 0 ? null : custom);
    }

    private static string BuildCompareTitle(IReadOnlyList<string> sourceTitles)
    {
        string Short(string s) => s.Length > 16 ? s[..16] + "…" : s;
        if (sourceTitles.Count <= 3) return "多篇对比：" + string.Join(" / ", sourceTitles.Select(Short));
        return $"多篇对比：{sourceTitles.Count} 篇（{Short(sourceTitles[0])} 等）";
    }

    /// <summary>去掉模型偶尔包裹在最外层的 ```markdown 代码围栏，统一换行。</summary>
    public static string CleanMarkdown(string? raw)
    {
        var text = (raw ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (text.Length == 0) return "";
        var lines = text.Split('\n');
        if (lines.Length >= 3 && Regex.IsMatch(lines[0].Trim(), @"^```[A-Za-z0-9_-]*\s*$") && lines[^1].Trim() == "```")
        {
            var fenceCount = lines.Count(l => l.Trim().StartsWith("```", StringComparison.Ordinal));
            if (fenceCount == 2)
                text = string.Join("\n", lines.Skip(1).Take(lines.Length - 2)).Trim();
        }
        return text;
    }

    private static void Report(IProgress<AnalysisProgress>? progress, int percent, string step)
    {
        try { progress?.Report(new AnalysisProgress { Percent = Math.Clamp(percent, 0, 100), Step = step }); }
        catch { /* 进度回调异常不影响主流程 */ }
    }
}
