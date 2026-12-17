using System.Text;
using System.Text.Json;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

public sealed class FollowUpException : Exception
{
    public FollowUpException(string message) : base(message) { }
    public FollowUpException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// 分析结果之后的继续提问、批判审读与复现实验设计。
/// 会话线程按结果保存于 results/{id}/chat.json；回答可一键保存为独立结果（Kind=repro）以便导出与再追问。
/// </summary>
public sealed class FollowUpService
{
    public const string ReproTemplateId = "followup-repro";
    public const string ReproTemplateName = "复现实验设计（CCFA）";

    private readonly AppPaths _paths;
    private readonly ConfigService _config;
    private readonly ResultService _results;
    private readonly PaperLibraryService _papers;
    private readonly LlmClient _llm;
    private readonly FileLog _log;
    private readonly CcfaPackService _pack;
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly object _fileGate = new();

    public FollowUpService(AppPaths paths, ConfigService config, ResultService results, PaperLibraryService papers,
        LlmClient llm, FileLog log, CcfaPackService? pack = null)
    {
        _paths = paths;
        _config = config;
        _results = results;
        _papers = papers;
        _llm = llm;
        _log = log;
        _pack = pack ?? CcfaPackService.Instance;
    }

    public string GetChatFile(string resultId)
    {
        AppPaths.EnsureSafeId(resultId);
        return Path.Combine(_paths.ResultsDir, resultId, "chat.json");
    }

    // ---------------------------------------------------------------- 会话读写

    public Task<ChatThread> GetThreadAsync(string resultId)
    {
        return Task.Run(() =>
        {
            AppPaths.EnsureSafeId(resultId);
            lock (_fileGate)
            {
                return LoadThreadUnsafe(resultId);
            }
        });
    }

    private ChatThread LoadThreadUnsafe(string resultId)
    {
        var file = GetChatFile(resultId);
        if (!File.Exists(file)) return new ChatThread { ResultId = resultId };
        try
        {
            var thread = JsonSerializer.Deserialize<ChatThread>(File.ReadAllText(file, Encoding.UTF8), ConfigService.JsonOpts) ?? new ChatThread();
            thread.ResultId = resultId;
            thread.Messages ??= new List<ChatEntryMessage>();
            return thread;
        }
        catch (Exception ex)
        {
            try
            {
                var backup = file + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}";
                File.Move(file, backup, overwrite: true);
                _log.Warn("chat.json 解析失败，已备份为 " + backup);
            }
            catch { /* ignore */ }
            _log.Warn($"读取追问会话失败（{resultId}）：{ex.Message}");
            return new ChatThread { ResultId = resultId };
        }
    }

    private void SaveThreadUnsafe(ChatThread thread)
    {
        thread.UpdatedAt = DateTime.Now;
        var file = GetChatFile(thread.ResultId);
        var dir = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(thread, ConfigService.JsonOpts);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, file, overwrite: true);
    }

    public Task ClearThreadAsync(string resultId)
    {
        return Task.Run(() =>
        {
            AppPaths.EnsureSafeId(resultId);
            lock (_fileGate)
            {
                var file = GetChatFile(resultId);
                if (File.Exists(file))
                {
                    var backup = file + $".cleared-{DateTime.Now:yyyyMMddHHmmss}.bak";
                    File.Move(file, backup, overwrite: true);
                    _log.Info($"已清空追问会话（{resultId}），旧会话备份为 {Path.GetFileName(backup)}");
                }
            }
        });
    }

    // ---------------------------------------------------------------- 追问 / 批判 / 复现

    public Task<ChatEntryMessage> AskAsync(string resultId, string question, FollowUpMode mode = FollowUpMode.Ask,
        IProgress<AnalysisProgress>? progress = null, CancellationToken ct = default)
    {
        if (mode == FollowUpMode.Repro)
            return DesignReproductionAsync(resultId, new ReproSpec(), question, progress, ct);
        var q = (question ?? "").Trim();
        if (q.Length == 0) throw new FollowUpException("请输入要追问的内容。");
        return RunAsync(resultId, mode, q, null, progress, ct);
    }

    public Task<ChatEntryMessage> DesignReproductionAsync(string resultId, ReproSpec spec, string? extraNotes = null,
        IProgress<AnalysisProgress>? progress = null, CancellationToken ct = default)
    {
        var constraint = (spec ?? new ReproSpec()).Clone();
        var extra = (extraNotes ?? "").Trim();
        if (extra.Length > FollowUpLimits.MaxSpecChars) extra = extra[..FollowUpLimits.MaxSpecChars];
        var question = constraint.IsEmpty && extra.Length == 0
            ? "（未提供额外约束：按论文默认设置设计最小可信复现路径，并对缺失设置给出明确假设与核验办法）"
            : extra;
        return RunAsync(resultId, FollowUpMode.Repro, question, constraint, progress, ct);
    }

    private async Task<ChatEntryMessage> RunAsync(string resultId, FollowUpMode mode, string question, ReproSpec? spec,
        IProgress<AnalysisProgress>? progress, CancellationToken ct)
    {
        AppPaths.EnsureSafeId(resultId);
        await _runGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Report(progress, 3, "读取分析结果");
            var bundle = await _results.GetAsync(resultId).ConfigureAwait(false);
            if (bundle is null) throw new FollowUpException("分析结果不存在或已被删除，无法继续提问。");
            if (string.IsNullOrWhiteSpace(bundle.Markdown)) throw new FollowUpException("该分析结果正文为空，无法据此回答追问。");

            var cfg = _config.LoadRuntime();
            var modelErrors = LlmClient.ValidateRuntime(cfg.Model);
            if (modelErrors.Count > 0) throw new FollowUpException("模型配置不可用：" + string.Join("；", modelErrors));

            Report(progress, 8, "加载论文原文节选与会话");
            var papers = new List<PaperRecord>();
            foreach (var pid in bundle.Record.PaperIds.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var p = await _papers.GetAsync(pid).ConfigureAwait(false);
                if (p is not null) papers.Add(p);
            }

            ChatThread thread;
            lock (_fileGate)
            {
                thread = LoadThreadUnsafe(resultId);
            }

            var promptKey = mode switch
            {
                FollowUpMode.Critique => CcfaPackService.PromptCritique,
                FollowUpMode.Repro => CcfaPackService.PromptRepro,
                _ => CcfaPackService.PromptAsk
            };
            var prompt = _pack.GetPrompt(promptKey);
            var messages = PromptComposer.BuildFollowUpMessages(thread, bundle.Record, bundle.Markdown, papers, prompt, mode, spec, question);

            var key = mode.ToKey();
            var userContent = mode == FollowUpMode.Repro
                ? "复现实验约束：\n" + (spec ?? new ReproSpec()).Describe() + (question.Length > 0 ? "\n补充要求：" + question : "")
                : question;
            var userMsg = new ChatEntryMessage
            {
                Id = AppPaths.NewId(),
                Role = "user",
                Mode = key,
                Content = userContent,
                CreatedAt = DateTime.Now,
                ReproSpec = mode == FollowUpMode.Repro ? spec?.Clone() : null
            };

            Report(progress, 25, mode == FollowUpMode.Repro ? "调用模型设计复现实验" : "调用模型回答追问");
            ChatEntryMessage assistantMsg;
            try
            {
                var resp = await _llm.CompleteAsync(cfg.Model, messages, ct, cfg.Analysis.RetryCount).ConfigureAwait(false);
                var cleaned = AnalysisService.CleanMarkdown(resp.Content);
                assistantMsg = new ChatEntryMessage
                {
                    Id = AppPaths.NewId(),
                    Role = "assistant",
                    Mode = key,
                    Content = string.IsNullOrWhiteSpace(cleaned) ? resp.Content.Trim() : cleaned,
                    CreatedAt = DateTime.Now,
                    Model = string.IsNullOrWhiteSpace(resp.Model) ? cfg.Model.Model : resp.Model,
                    IsMock = cfg.Model.IsMock,
                    PromptTokens = resp.PromptTokens,
                    CompletionTokens = resp.CompletionTokens,
                    ReproSpec = mode == FollowUpMode.Repro ? spec?.Clone() : null
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 失败也写入会话，便于用户看到失败原因并重试；不丢失已输入的问题。
                assistantMsg = new ChatEntryMessage
                {
                    Id = AppPaths.NewId(),
                    Role = "assistant",
                    Mode = key,
                    Content = "本次调用失败：" + ex.Message,
                    CreatedAt = DateTime.Now,
                    Model = cfg.Model.Model,
                    IsMock = cfg.Model.IsMock,
                    Error = ex.Message,
                    ReproSpec = mode == FollowUpMode.Repro ? spec?.Clone() : null
                };
                _log.Warn($"结果追问失败（{resultId}，{mode.ToKey()}）：{ex.Message}");
            }

            Report(progress, 92, "保存会话");
            lock (_fileGate)
            {
                // 重新读取以避免覆盖其他会话写入（本服务内已串行化，仍以磁盘最新为基线）。
                var latest = LoadThreadUnsafe(resultId);
                latest.Messages.Add(userMsg);
                latest.Messages.Add(assistantMsg);
                SaveThreadUnsafe(latest);
            }
            Report(progress, 100, assistantMsg.Error is null ? "已生成回答" : "调用失败，已记录错误");
            if (assistantMsg.Error is null)
                _log.Info($"结果追问完成：{mode.ToKey()}｜result={resultId}｜chars={assistantMsg.Content.Length}｜mock={assistantMsg.IsMock}");
            return assistantMsg;
        }
        finally
        {
            _runGate.Release();
        }
    }

    // ---------------------------------------------------------------- 提升为独立结果

    public async Task<ResultRecord> PromoteToResultAsync(string resultId, string messageId, CancellationToken ct = default)
    {
        AppPaths.EnsureSafeId(resultId);
        if (string.IsNullOrWhiteSpace(messageId)) throw new FollowUpException("缺少要保存的会话消息标识。");
        var thread = await GetThreadAsync(resultId).ConfigureAwait(false);
        var msg = thread.Messages.FirstOrDefault(m => string.Equals(m.Id, messageId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (msg is null) throw new FollowUpException("未找到要保存的会话消息（可能已被清空会话）。");
        if (msg.IsUser) throw new FollowUpException("只能把助手生成的回答保存为独立结果。");
        if (!string.IsNullOrWhiteSpace(msg.Error) || string.IsNullOrWhiteSpace(msg.Content))
            throw new FollowUpException("该回答调用失败或内容为空，无法保存为结果。");
        var mode = FollowUpModes.Parse(msg.Mode);
        if (mode != FollowUpMode.Repro)
            throw new FollowUpException("只有“复现实验设计”的回答可以保存为独立结果；普通追问回答已保留在会话中。");

        var source = await _results.GetAsync(resultId).ConfigureAwait(false);
        if (source is null) throw new FollowUpException("原分析结果不存在或已被删除。");

        var src = source.Record;
        var title = "复现实验设计：" + (src.DisplayTitle.Length > 36 ? src.DisplayTitle[..36] + "…" : src.DisplayTitle);
        var record = new ResultRecord
        {
            Id = AppPaths.NewId(),
            Kind = "repro",
            Title = title,
            PaperIds = new List<string>(src.PaperIds),
            PaperTitles = new List<string>(src.PaperTitles),
            TemplateId = ReproTemplateId,
            TemplateName = ReproTemplateName,
            CustomPrompt = msg.ReproSpec is null ? null : msg.ReproSpec.Describe(),
            Model = string.IsNullOrWhiteSpace(msg.Model) ? src.Model : msg.Model!,
            EndpointHost = src.EndpointHost,
            CreatedAt = DateTime.Now,
            DurationMs = 0,
            InputChars = msg.Content.Length,
            ChunkCount = 0,
            IsMock = msg.IsMock,
            SkillsUsed = false,
            UsedSkills = new List<string>(),
            SkillNotes = null,
            PromptTokens = msg.PromptTokens,
            CompletionTokens = msg.CompletionTokens,
            SourceResultIds = new List<string> { resultId },
            CcfaPackVersion = string.IsNullOrWhiteSpace(src.CcfaPackVersion) ? _pack.Version : src.CcfaPackVersion,
            CcfaSkills = _pack.GetDefaultSkills(CcfaPackService.PromptRepro).ToList()
        };
        await _results.SaveAsync(record, msg.Content, ct).ConfigureAwait(false);
        _log.Info($"复现实验设计已保存为独立结果：{title}（{record.Id}，来源 {resultId}）");
        return record;
    }

    private static void Report(IProgress<AnalysisProgress>? progress, int percent, string step)
    {
        try { progress?.Report(new AnalysisProgress { Percent = Math.Clamp(percent, 0, 100), Step = step }); }
        catch { /* 进度回调异常不影响主流程 */ }
    }
}
