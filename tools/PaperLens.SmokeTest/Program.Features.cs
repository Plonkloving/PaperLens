using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PaperLens.Core.Models;
using PaperLens.Core.Services;
using PaperLens.Core.Services.Netdisk;
using PaperLens.Core.Services.Updates;

namespace PaperLens.SmokeTest;

internal static partial class Program
{
    // ------------------------------------------------------------------ 通用辅助

    private static async Task<Exception?> CaptureAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string Sha256File(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    // ------------------------------------------------------------------ 9. CCFA 包

    private static Task TestCcfaPackAsync(Ctx c)
    {
        Console.WriteLine("\n[9] CCFA-Skills 默认提示词包、归因与参考文件");
        var pack = CcfaPackService.Instance;
        Check("CCFA 包版本为 v0.13.0", pack.Version == "0.13.0" && pack.PackLabel == "CCFA-Skills v0.13.0", pack.PackLabel);
        Check("CCFA 包来源与提交号固定",
            pack.Source == "https://github.com/mikubaka88/CCFA-Skills" && pack.Commit == "1789695887b62e2a04226e26ff5e127ec6212625",
            pack.Source + "@" + pack.Commit);
        Check("CCFA 许可证为 MIT 且标明版权人",
            pack.License == "MIT" && pack.LicenseHolder.Contains("Chaoyue Li") && pack.LicenseText.Contains("MIT License"),
            pack.License + " / " + pack.LicenseHolder);
        Check("CCFA 归因文本含版本、许可证与短提交号",
            pack.Attribution.Contains("CCFA-Skills v0.13.0") && pack.Attribution.Contains("MIT") && pack.Attribution.Contains("1789695887b6"),
            pack.Attribution);
        Check("CCFA 清单为 18 个技能 / 30 个源文件",
            pack.Info.Skills.Count == 18 && pack.Info.Skills.Select(s => s.Id).Distinct().Count() == 18 && pack.Files.Count == 30,
            $"skills={pack.Info.Skills.Count}, files={pack.Files.Count}");
        Check("CCFA 文件清单校验值均为 64 位 SHA-256 且大小为正",
            pack.Files.All(f => f.Path.Length > 0 && f.Size > 0 && f.Sha256.Length == 64 && f.Sha256.All(Uri.IsHexDigit)));
        Check("各默认提示词绑定的技能数量固定",
            pack.GetDefaultSkills("template1").Count == 5 && pack.GetDefaultSkills("template2").Count == 7 &&
            pack.GetDefaultSkills("compare").Count == 5 && pack.GetDefaultSkills(CcfaPackService.PromptAsk).Count == 4 &&
            pack.GetDefaultSkills(CcfaPackService.PromptCritique).Count == 6 && pack.GetDefaultSkills(CcfaPackService.PromptRepro).Count == 5,
            "t1/t2/compare/ask/critique/repro=" + string.Join("/", new[] { "template1", "template2", "compare", CcfaPackService.PromptAsk, CcfaPackService.PromptCritique, CcfaPackService.PromptRepro }.Select(pack.GetDefaultSkills).Select(l => l.Count)));
        Check("模板二技能集包含 visual-composer 与 research-engineer",
            pack.GetDefaultSkills("template2").Contains("ccf-visual-composer") && pack.GetDefaultSkills("template2").Contains("ccf-research-engineer"));
        Check("模板服务按模板返回 CCFA 技能集", c.Templates.GetCcfaSkills(TemplateIds.Template1).SequenceEqual(pack.GetDefaultSkills("template1")) &&
            c.Templates.GetCcfaSkills(TemplateIds.Template2).SequenceEqual(pack.GetDefaultSkills("template2")) &&
            c.Templates.GetCcfaSkills(AnalysisService.CompareTemplateId).SequenceEqual(pack.GetDefaultSkills("compare")) &&
            c.Templates.GetCcfaSkills(TemplateIds.Custom).Count == 0);

        var askPrompt = pack.GetPrompt(CcfaPackService.PromptAsk);
        var critPrompt = pack.GetPrompt(CcfaPackService.PromptCritique);
        var reproPrompt = pack.GetPrompt(CcfaPackService.PromptRepro);
        Check("追问提示词编译自 CCFA 且包含证据边界规则",
            askPrompt.Contains("CCFA-Skills v0.13.0") && askPrompt.Contains("回答用户的后续追问") && askPrompt.Contains("本次未联网检索") && askPrompt.Contains("ccf-integrity-auditor"),
            askPrompt.Length.ToString());
        Check("批判审读提示词要求区分逻辑缺陷与证据缺口",
            critPrompt.Contains("CCFA-Skills v0.13.0") && critPrompt.Contains("概念/证据审读") && critPrompt.Contains("不得编造外部文献") && critPrompt.Contains("ccf-idea-reviewer"));
        Check("复现设计提示词要求 10 节结构与不编造结果",
            reproPrompt.Contains("CCFA-Skills v0.13.0") && reproPrompt.Contains("复现实验设计") && reproPrompt.Contains("## 1. 复现目标与范围") && reproPrompt.Contains("不得编造数值") && reproPrompt.Contains("## 10."),
            reproPrompt.Length.ToString());
        var unknownPrompt = false;
        try { pack.GetPrompt("followup-unknown"); } catch (ArgumentException) { unknownPrompt = true; }
        Check("未知 CCFA 提示词键被拒绝", unknownPrompt);

        Check("内嵌模板默认原文为 CCFA 适配版",
            pack.GetTemplateDefault("template1.md").Contains("CCFA-Skills v0.13.0") &&
            pack.GetTemplateDefault("template1.md").Contains("审读范围与材料核验") &&
            pack.GetTemplateDefault("template2.md").Contains("`mermaid` 代码块") &&
            pack.GetTemplateDefault("template2.md").Contains("各阶段输入输出与特征变化表") &&
            pack.GetTemplateDefault("compare.md").Contains("冻结的对比契约"));
        Check("旧版 v1.0.0 模板迁移基线哈希已登记（3 份）",
            TemplateService.LegacyV1Hashes.Count == 3 &&
            TemplateService.LegacyV1Hashes.Values.All(h => h.Length == 64 && h.All(Uri.IsHexDigit)));

        var refDir = Path.Combine(c.Root, "ccfa-ref");
        pack.EnsureReferenceFiles(refDir);
        var refPack = Path.Combine(refDir, "ccfa-pack.json");
        var refLicense = Path.Combine(refDir, "LICENSE");
        Check("CCFA 参考文件释放到工作区 ccfa/", File.Exists(refPack) && File.Exists(refLicense) &&
            File.ReadAllText(refPack, Encoding.UTF8) == pack.PackJson && File.ReadAllText(refLicense, Encoding.UTF8) == pack.LicenseText);
        pack.EnsureReferenceFiles(refDir);
        Check("CCFA 参考文件重复释放保持幂等且无临时文件残留",
            !File.Exists(refPack + ".tmp") && !File.Exists(refLicense + ".tmp") && Directory.GetFiles(refDir).Length == 2);
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ 10. 追问 / 审读 / 复现

    private static async Task TestFollowUpAsync(Ctx c)
    {
        Console.WriteLine("\n[10] 结果追问、批判审读与复现实验设计");
        SetMock(c);
        var rec = new ResultRecord
        {
            Id = AppPaths.NewId(),
            Kind = "single",
            Title = "冒烟测试论文精读",
            PaperIds = new List<string> { c.TxtPaper.Id },
            PaperTitles = new List<string> { c.TxtPaper.Title },
            TemplateId = TemplateIds.Template1,
            TemplateName = "模板一 · 审读与证据核验",
            Model = "mock-analyst",
            IsMock = true,
            CcfaPackVersion = "0.13.0",
            CcfaSkills = CcfaPackService.Instance.GetDefaultSkills("template1").ToList(),
            InputChars = 120,
            ChunkCount = 1
        };
        const string resultMarkdown = "## 1. 审读范围与材料核验\n\n- 烟雾测试分析正文。\n\n## 9. 原文依据索引\n\n- 示例索引。";
        await c.Results.SaveAsync(rec, resultMarkdown);

        var fu = new FollowUpService(c.Paths, c.Config, c.Results, c.Papers, c.Llm, c.Log);
        Check("追问会话文件位于 results/{id}/chat.json", fu.GetChatFile(rec.Id) == Path.Combine(c.Paths.ResultsDir, rec.Id, "chat.json"));
        var badId = await CaptureAsync(() => fu.GetThreadAsync("../../evil"));
        Check("非法结果 ID 被拒绝（ArgumentException）", badId is ArgumentException, badId?.GetType().Name);

        var thread0 = await fu.GetThreadAsync(rec.Id);
        Check("新结果的追问会话为空", thread0.Messages.Count == 0 && thread0.ResultId == rec.Id);

        var emptyAsk = await CaptureAsync(() => fu.AskAsync(rec.Id, "   "));
        Check("空追问被拒绝（FollowUpException）", emptyAsk is FollowUpException && emptyAsk.Message.Contains("请输入要追问的内容。"), emptyAsk?.Message);
        var missingAsk = await CaptureAsync(() => fu.AskAsync(AppPaths.NewId(), "测试问题"));
        Check("对不存在结果的追问给出明确提示", missingAsk is FollowUpException && missingAsk.Message.Contains("分析结果不存在或已被删除"), missingAsk?.Message);

        // ---- 普通追问
        var ask = await fu.AskAsync(rec.Id, "该方法的核心主张有哪些证据？");
        Check("离线演示追问返回 Mock 回答",
            ask.Role == "assistant" && ask.Mode == "ask" && ask.Error is null && ask.IsMock &&
            ask.Content.Contains("离线演示（Mock）追问回答") && ask.Content.Contains("依据 1"),
            ask.Content.Length > 60 ? ask.Content[..60] : ask.Content);
        var thread1 = await fu.GetThreadAsync(rec.Id);
        Check("追问会话持久化 user + assistant 两条消息",
            thread1.Messages.Count == 2 && thread1.Messages[0].IsUser && thread1.Messages[0].Content == "该方法的核心主张有哪些证据？" &&
            thread1.Messages[1].Id == ask.Id && thread1.Messages[1].Mode == "ask");
        Check("会话文件已写入结果目录", File.Exists(Path.Combine(c.Paths.ResultsDir, rec.Id, "chat.json")));

        // ---- 批判审读
        var crit = await fu.AskAsync(rec.Id, "请审查主要缺陷与可改进之处", FollowUpMode.Critique);
        Check("批判审读返回 Mock 批判回答",
            crit.Mode == "critique" && crit.Error is null && crit.Content.Contains("离线演示（Mock）批判审读") && crit.Content.Contains("主要问题"),
            crit.Content.Length > 60 ? crit.Content[..60] : crit.Content);

        // ---- 复现实验设计
        var spec = new ReproSpec
        {
            GoalType = "最小可信复现",
            TargetVenue = "CVPR",
            TargetYear = "2026",
            GpuModel = "RTX 4090",
            GpuCount = "2",
            GpuMemoryGb = "24",
            GpuHours = "48",
            Framework = "PyTorch"
        };
        var repro = await fu.DesignReproductionAsync(rec.Id, spec, "优先验证主张 C-1");
        Check("复现实验设计返回 10 节 Mock 方案并回显约束",
            repro.Mode == "repro" && repro.Error is null && repro.ReproSpec is not null && repro.ReproSpec.GpuModel == "RTX 4090" &&
            repro.Content.Contains("离线演示（Mock）复现实验设计") && repro.Content.Contains("## 1. 复现目标与范围"),
            repro.Content.Length > 60 ? repro.Content[..60] : repro.Content);
        var reproThread = await fu.GetThreadAsync(rec.Id);
        var userRepro = reproThread.Messages.LastOrDefault(m => m.IsUser && m.Mode == "repro");
        Check("复现约束随用户消息持久化",
            userRepro is not null && userRepro.ReproSpec is not null && userRepro.ReproSpec.GoalType == "最小可信复现" &&
            userRepro.Content.Contains("复现实验约束：") && userRepro.Content.Contains("RTX 4090") && userRepro.Content.Contains("补充要求：优先验证主张 C-1"),
            userRepro?.Content);
        Check("追问会话累计 6 条消息（ask/critique/repro 各一轮）", reproThread.Messages.Count == 6, reproThread.Messages.Count.ToString());

        // ---- 无约束复现的默认问题文本
        var defaultRepro = await fu.DesignReproductionAsync(rec.Id, new ReproSpec());
        var defaultUser = (await fu.GetThreadAsync(rec.Id)).Messages.LastOrDefault(m => m.IsUser && m.Mode == "repro");
        Check("空复现约束使用默认问题文本且仍可生成方案",
            defaultRepro.Mode == "repro" && defaultRepro.Error is null && defaultUser is not null && defaultUser.Content.Contains("未提供额外约束"),
            defaultUser?.Content);

        // ---- 提示词装配与预算裁剪
        var reproContent = PromptComposer.BuildFollowUpUserContent(reproThread, rec, resultMarkdown, new[] { c.TxtPaper }, FollowUpMode.Repro, spec, "优先验证主张 C-1");
        Check("追问请求含 CCFA 提示词包元数据、笔记正文、原文节选与复现约束",
            reproContent.Contains("【分析结果元数据】") && reproContent.Contains("默认提示词包：CCFA-Skills v0.13.0（") &&
            reproContent.Contains("【分析笔记正文（可能因输入预算被中间截断）】") && reproContent.Contains("【论文原文节选（用于核对分析笔记") &&
            reproContent.Contains("【历史对话（较早或过长内容可能已省略）】") && reproContent.Contains("【复现实验约束】") && reproContent.Contains("【用户补充要求】"),
            reproContent.Length.ToString());
        var askContent = PromptComposer.BuildFollowUpUserContent(new ChatThread { ResultId = rec.Id }, rec, resultMarkdown, Array.Empty<PaperRecord>(), FollowUpMode.Ask, null, "问题");
        Check("缺少原文时明确说明材料范围受限并给出本轮问题",
            askContent.Contains("本地论文库未找到与该结果对应的原文") && askContent.Contains("【本轮问题】") && askContent.Contains("问题") && !askContent.Contains("【复现实验约束】"));
        var msgs = PromptComposer.BuildFollowUpMessages(reproThread, rec, resultMarkdown, new[] { c.TxtPaper }, CcfaPackService.Instance.GetPrompt(CcfaPackService.PromptRepro), FollowUpMode.Repro, spec, "补充");
        Check("追问消息由 system（CCFA 提示词）与 user 组成",
            msgs.Count == 2 && msgs[0].Role == "system" && msgs[0].Content.Contains("【任务类型】结果追问-repro") && msgs[0].Content.Contains("复现实验设计") &&
            msgs[1].Role == "user" && msgs[1].Content.Contains("默认提示词包：CCFA-Skills v0.13.0"),
            msgs.Count.ToString());

        var bigThread = new ChatThread { ResultId = rec.Id };
        for (var i = 0; i < 16; i++)
            bigThread.Messages.Add(new ChatEntryMessage { Role = i % 2 == 0 ? "user" : "assistant", Mode = "ask", Content = "历史消息" + i + new string('内', 1500) });
        var bigContent = PromptComposer.BuildFollowUpUserContent(bigThread, rec, resultMarkdown, Array.Empty<PaperRecord>(), FollowUpMode.Ask, null, new string('问', 20000) + "END");
        Check("追问输入按预算截断（问题/历史），并标注省略",
            bigContent.Contains(TextTruncate.Marker) && bigContent.Contains("已省略较早的") && bigContent.Length < 45000 &&
            !bigContent.Contains("历史消息0") && bigContent.Contains("END"),
            $"len={bigContent.Length}");

        // ---- 保存为独立结果
        var promoteAsk = await CaptureAsync(() => fu.PromoteToResultAsync(rec.Id, thread1.Messages[1].Id));
        Check("普通追问回答不能保存为独立结果",
            promoteAsk is FollowUpException && promoteAsk.Message.Contains("只有“复现实验设计”的回答可以保存为独立结果"), promoteAsk?.Message);
        var promoteUser = await CaptureAsync(() => fu.PromoteToResultAsync(rec.Id, reproThread.Messages.First(m => m.IsUser).Id));
        Check("用户消息不能保存为独立结果", promoteUser is FollowUpException && promoteUser.Message.Contains("只能把助手生成的回答保存为独立结果"), promoteUser?.Message);
        var promoteMissing = await CaptureAsync(() => fu.PromoteToResultAsync(rec.Id, "no-such-message"));
        Check("不存在的消息无法保存为结果", promoteMissing is FollowUpException && promoteMissing.Message.Contains("未找到要保存的会话消息"), promoteMissing?.Message);

        var promoted = await fu.PromoteToResultAsync(rec.Id, repro.Id);
        Check("复现回答可保存为独立结果（Kind=repro）",
            promoted.Kind == "repro" && promoted.IsRepro && promoted.TemplateId == FollowUpService.ReproTemplateId &&
            promoted.TemplateName == FollowUpService.ReproTemplateName && promoted.Title.StartsWith("复现实验设计："),
            promoted.Kind + " / " + promoted.TemplateId + " / " + promoted.Title);
        Check("独立复现结果记录来源结果、约束与 CCFA 技能",
            promoted.SourceResultIds.Count == 1 && promoted.SourceResultIds[0] == rec.Id && promoted.CcfaPackVersion == "0.13.0" &&
            promoted.CcfaSkills.SequenceEqual(CcfaPackService.Instance.GetDefaultSkills(CcfaPackService.PromptRepro)) &&
            promoted.CustomPrompt is not null && promoted.CustomPrompt.Contains("RTX 4090") && promoted.PaperIds.SequenceEqual(rec.PaperIds),
            promoted.CcfaSkills.Count.ToString());
        var promotedBundle = await c.Results.GetAsync(promoted.Id);
        Check("独立复现结果正文已落盘", promotedBundle is not null && promotedBundle.Markdown == repro.Content);
        Check("结果中心同时保留原结果与复现结果", (await c.Results.ListAsync()).Count(r => r.Id == rec.Id || r.Id == promoted.Id) == 2);

        // ---- 模型调用失败：仍写入会话并标记错误
        using (var srv = new MiniHttpServer((req, idx) => new HttpResp { Status = 401, Body = "{\"error\":{\"message\":\"Invalid API key\"}}" }))
        {
            var cfg = c.Config.Load();
            cfg.Model.PresetId = "custom";
            cfg.Model.BaseUrl = srv.BaseUrl;
            cfg.Model.Model = "smoke-model";
            cfg.Model.ApiKey = "sk-bad-key";
            cfg.Model.Temperature = 0.2;
            cfg.Model.MaxTokens = 256;
            cfg.Model.TimeoutSeconds = 10;
            cfg.Analysis.RetryCount = 0;
            c.Config.Save(cfg);
            try
            {
                var failed = await fu.AskAsync(rec.Id, "这次调用应当失败");
                Check("模型调用失败仍写入会话并附带错误信息",
                    failed.Error is not null && failed.Content.StartsWith("本次调用失败：") && failed.Content.Contains("认证失败"),
                    failed.Error ?? failed.Content);
                var promoteFailed = await CaptureAsync(() => fu.PromoteToResultAsync(rec.Id, failed.Id));
                Check("失败的助手消息不能保存为结果", promoteFailed is FollowUpException && promoteFailed.Message.Contains("该回答调用失败或内容为空"), promoteFailed?.Message);
                var afterFail = await fu.GetThreadAsync(rec.Id);
                Check("失败消息持久化到 chat.json", afterFail.Messages.Any(m => m.Id == failed.Id && m.Error is not null));
            }
            finally
            {
                SetMock(c);
            }
        }

        // ---- 模型配置不可用
        var originalConfig = File.ReadAllText(c.Paths.ConfigFile, Encoding.UTF8);
        try
        {
            File.WriteAllText(c.Paths.ConfigFile, "{\"schemaVersion\":1,\"model\":{\"presetId\":\"custom\",\"baseUrl\":\"\",\"model\":\"\"}}", new UTF8Encoding(false));
            var unavailable = await CaptureAsync(() => fu.AskAsync(rec.Id, "模型不可用时提问"));
            Check("模型配置不可用时追问给出明确错误", unavailable is FollowUpException && unavailable.Message.Contains("模型配置不可用"), unavailable?.Message);
        }
        finally
        {
            File.WriteAllText(c.Paths.ConfigFile, originalConfig, new UTF8Encoding(false));
        }

        // ---- 损坏、清空与备份
        var chatFile = fu.GetChatFile(rec.Id);
        File.WriteAllText(chatFile, "{broken-json", new UTF8Encoding(false));
        var recovered = await fu.GetThreadAsync(rec.Id);
        Check("损坏的 chat.json 被备份并回退为空会话",
            recovered.Messages.Count == 0 && Directory.GetFiles(Path.Combine(c.Paths.ResultsDir, rec.Id), "chat.json.corrupt-*").Length == 1);
        await fu.AskAsync(rec.Id, "清空前的最后一条");
        await fu.ClearThreadAsync(rec.Id);
        Check("清空会话生成 .cleared-*.bak 备份且会话为空",
            !File.Exists(chatFile) &&
            Directory.GetFiles(Path.Combine(c.Paths.ResultsDir, rec.Id), "chat.json.cleared-*.bak").Length == 1 &&
            (await fu.GetThreadAsync(rec.Id)).Messages.Count == 0);
    }

    // ------------------------------------------------------------------ 11. 工作区

    private static async Task TestWorkspaceAsync(Ctx c)
    {
        Console.WriteLine("\n[11] 工作区切换、引导文件与元数据");
        var baseDir = Path.Combine(c.Root, "workspace-tests");
        var wsRoot = Path.Combine(baseDir, "src");
        var paths = new AppPaths(wsRoot);
        var log = new FileLog(paths.LogsDir);
        var ws = new WorkspaceService(paths, log);

        var meta = ws.EnsureMeta();
        Check("EnsureMeta 创建工作区元数据", File.Exists(paths.WorkspaceMetaFile) && meta.WorkspaceId.Length == 32 && meta.App == "PaperLens");
        Check("EnsureMeta 幂等返回同一工作区 ID", ws.EnsureMeta().WorkspaceId == meta.WorkspaceId);

        File.WriteAllText(paths.WorkspaceMetaFile, "{not-json", new UTF8Encoding(false));
        var repaired = ws.EnsureMeta();
        Check("损坏的 workspace.meta.json 自动备份并重建",
            repaired.WorkspaceId.Length == 32 && repaired.WorkspaceId != meta.WorkspaceId &&
            Directory.GetFiles(wsRoot, "workspace.meta.json.corrupt-*").Length == 1);

        // ---- Inspect 统计
        var inspectRoot = Path.Combine(baseDir, "inspect");
        var inspectPaths = new AppPaths(inspectRoot);
        var inspectSvc = new WorkspaceService(inspectPaths, new FileLog(inspectPaths.LogsDir));
        inspectSvc.EnsureMeta();
        Directory.CreateDirectory(Path.Combine(inspectPaths.PapersDir, AppPaths.NewId()));
        File.WriteAllText(Path.Combine(inspectPaths.PapersDir, Directory.GetDirectories(inspectPaths.PapersDir)[0] is var paperDir ? Path.GetFileName(paperDir) : "", "paper.json"), "{}");
        Directory.CreateDirectory(Path.Combine(inspectPaths.ResultsDir, AppPaths.NewId()));
        File.WriteAllText(Path.Combine(inspectPaths.ResultsDir, Directory.GetDirectories(inspectPaths.ResultsDir)[0], "meta.json"), "{}");
        Directory.CreateDirectory(Path.Combine(inspectPaths.NotesDir, "cache", AppPaths.NewId()));
        File.WriteAllText(Path.Combine(inspectPaths.NotesDir, "cache", Directory.GetDirectories(Path.Combine(inspectPaths.NotesDir, "cache"))[0], Ulid.New() + ".json"), "{}");
        Directory.CreateDirectory(Path.Combine(inspectPaths.SyncDir, "outbox"));
        File.WriteAllText(Path.Combine(inspectPaths.SyncDir, "outbox", Ulid.New() + ".json"), "{}");
        File.WriteAllText(inspectPaths.TasksFile, "{\"schemaVersion\":1,\"tasks\":[{\"id\":\"1\"},{\"id\":\"2\"}]}", new UTF8Encoding(false));
        var info = inspectSvc.Inspect();
        Check("Inspect 统计论文、结果、笔记、待同步与任务数量",
            info.HasMeta && info.PaperCount == 1 && info.ResultCount == 1 && info.NoteCount == 1 && info.PendingSyncCount == 1 && info.TaskCount == 2,
            $"papers={info.PaperCount}, results={info.ResultCount}, notes={info.NoteCount}, pending={info.PendingSyncCount}, tasks={info.TaskCount}");
        Check("Inspect 返回目录规模、可用空间与模式说明",
            info.TotalBytes > 0 && info.FreeSpaceBytes > 0 && info.ModeSummary.Length > 0 && info.WorkspaceId.Length == 32,
            $"bytes={info.TotalBytes}, free={info.FreeSpaceBytes}, mode={info.ModeSummary}");

        // ---- 切换拒绝分支
        Check("工作区路径比较辅助", WorkspaceService.PathEquals(wsRoot, wsRoot + "\\") && !WorkspaceService.PathEquals(wsRoot, wsRoot + "-other") &&
            WorkspaceService.IsSubPath(Path.Combine(wsRoot, "child"), wsRoot) && !WorkspaceService.IsSubPath(wsRoot, Path.Combine(wsRoot, "child")));

        async Task ExpectSwitchError(string name, string target, WorkspaceSwitchMode mode, string expectedFragment, IReadOnlyList<string>? activeWork = null)
        {
            var ex = await CaptureAsync(() => ws.SwitchAsync(target, mode, activeWork: activeWork, writeGuide: false));
            Check(name, ex is WorkspaceSwitchException && ex.Message.Contains(expectedFragment), ex?.Message);
        }

        await ExpectSwitchError("拒绝空目标目录", "   ", WorkspaceSwitchMode.Migrate, "目标目录不能为空。");
        await ExpectSwitchError("拒绝相对路径", "relative\\data", WorkspaceSwitchMode.Migrate, "请输入完整的目标目录路径");
        await ExpectSwitchError("拒绝磁盘根目录", Path.GetPathRoot(wsRoot)!, WorkspaceSwitchMode.Migrate, "不能直接使用磁盘根目录作为工作区");
        await ExpectSwitchError("拒绝切换到当前目录", wsRoot, WorkspaceSwitchMode.Migrate, "目标目录就是当前工作区，无需切换。");
        await ExpectSwitchError("拒绝嵌套在子目录内", Path.Combine(wsRoot, "nested"), WorkspaceSwitchMode.Migrate, "目标目录位于当前工作区内部");
        await ExpectSwitchError("拒绝切换到父目录", baseDir, WorkspaceSwitchMode.Migrate, "当前工作区位于目标目录内部");
        await ExpectSwitchError("后台工作运行时拒绝切换", Path.Combine(baseDir, "busy-target"), WorkspaceSwitchMode.Migrate, "当前有正在进行的后台工作", new[] { "后台分析任务" });

        // ---- 源工作区准备数据
        var paperId = AppPaths.NewId();
        Directory.CreateDirectory(Path.Combine(paths.PapersDir, paperId));
        File.WriteAllText(Path.Combine(paths.PapersDir, paperId, "paper.json"), "{\"id\":\"" + paperId + "\"}", new UTF8Encoding(false));
        var resultId = AppPaths.NewId();
        Directory.CreateDirectory(Path.Combine(paths.ResultsDir, resultId));
        File.WriteAllText(Path.Combine(paths.ResultsDir, resultId, "meta.json"), "{}", new UTF8Encoding(false));
        File.WriteAllText(paths.TasksFile, "{\"schemaVersion\":1,\"tasks\":[]}", new UTF8Encoding(false));
        var logFile = Path.Combine(paths.LogsDir, "app-test.log");
        File.WriteAllText(logFile, "log-should-be-skipped", new UTF8Encoding(false));
        Directory.CreateDirectory(paths.UpdatesStageDir);
        File.WriteAllText(Path.Combine(paths.UpdatesStageDir, "stage-pkg.zip"), "zip-should-be-skipped");
        Directory.CreateDirectory(Path.Combine(paths.BackupsDir, "app-v1.0.0-x"));
        File.WriteAllText(Path.Combine(paths.BackupsDir, "app-v1.0.0-x", "old.dll"), "backup-should-be-skipped");
        File.WriteAllText(Path.Combine(wsRoot, "temp-file.tmp"), "tmp-should-be-skipped");

        // ---- 目标非空
        var nonEmpty = Path.Combine(baseDir, "non-empty");
        Directory.CreateDirectory(nonEmpty);
        File.WriteAllText(Path.Combine(nonEmpty, "keep.txt"), "existing");
        await ExpectSwitchError("复制迁移拒绝非空目标目录", nonEmpty, WorkspaceSwitchMode.Migrate, "目标目录已存在文件");
        await ExpectSwitchError("新建空工作区拒绝非空目录", nonEmpty, WorkspaceSwitchMode.NewEmpty, "新建空工作区要求目标目录为空");

        // ---- UseExisting
        var existingTarget = Path.Combine(baseDir, "existing-ws");
        Directory.CreateDirectory(existingTarget);
        File.WriteAllText(Path.Combine(existingTarget, "user-note.txt"), "existing-user-data");
        var useExisting = await ws.SwitchAsync(existingTarget, WorkspaceSwitchMode.UseExisting, writeGuide: false);
        Check("使用已有目录：保留原文件并补写工作区元数据",
            useExisting.Mode == WorkspaceSwitchMode.UseExisting && useExisting.RestartRequired == false &&
            useExisting.Message.Contains("已切换到目标目录已有工作区") && File.Exists(Path.Combine(existingTarget, "user-note.txt")) &&
            File.Exists(Path.Combine(existingTarget, "workspace.meta.json")) && useExisting.Root == existingTarget && useExisting.PreviousRoot == wsRoot,
            useExisting.Message);

        // ---- NewEmpty
        var newEmptyTarget = Path.Combine(baseDir, "new-empty-ws");
        var newEmpty = await ws.SwitchAsync(newEmptyTarget, WorkspaceSwitchMode.NewEmpty, writeGuide: false);
        Check("新建空工作区写入元数据且不改动源工作区",
            newEmpty.Mode == WorkspaceSwitchMode.NewEmpty && newEmpty.RestartRequired == false && newEmpty.Message.Contains("已在新目录创建空工作区") &&
            File.Exists(Path.Combine(newEmptyTarget, "workspace.meta.json")) && File.Exists(Path.Combine(paths.PapersDir, paperId, "paper.json")),
            newEmpty.Message);

        // ---- Migrate
        var migrated = Path.Combine(baseDir, "migrated-ws");
        var migrate = await ws.SwitchAsync(migrated, WorkspaceSwitchMode.Migrate, writeGuide: false);
        Check("复制迁移：复制业务文件并保留旧目录",
            migrate.Mode == WorkspaceSwitchMode.Migrate && migrate.RestartRequired == false && migrate.FilesCopied >= 4 && migrate.BytesCopied > 0 &&
            migrate.Message.Contains("旧目录保留未删除") &&
            File.Exists(Path.Combine(migrated, "papers", paperId, "paper.json")) &&
            File.Exists(Path.Combine(migrated, "results", resultId, "meta.json")) &&
            File.Exists(Path.Combine(migrated, "tasks.json")) && File.Exists(Path.Combine(wsRoot, "papers", paperId, "paper.json")),
            $"copied={migrate.FilesCopied}, bytes={migrate.BytesCopied}, msg={migrate.Message}");
        Check("复制迁移跳过 logs / updates-stage / backups / *.tmp",
            !Directory.Exists(Path.Combine(migrated, "logs")) && !Directory.Exists(Path.Combine(migrated, "updates-stage")) &&
            !Directory.Exists(Path.Combine(migrated, "backups")) && !File.Exists(Path.Combine(migrated, "temp-file.tmp")) &&
            File.Exists(logFile));
        var migratedMeta = new WorkspaceService(new AppPaths(migrated), log).EnsureMeta();
        Check("复制迁移保持同一工作区 ID", migratedMeta.WorkspaceId == repaired.WorkspaceId, migratedMeta.WorkspaceId);

        // ---- 引导文件与解析优先级
        var oldGuideEnv = Environment.GetEnvironmentVariable("PAPERLENS_WORKSPACE_GUIDE");
        var oldDataEnv = Environment.GetEnvironmentVariable("PAPERLENS_DATA_DIR");
        try
        {
            var guideFile = Path.Combine(baseDir, "guide", "workspace.json");
            var guidedTarget = Path.Combine(baseDir, "guided-ws");
            Environment.SetEnvironmentVariable("PAPERLENS_WORKSPACE_GUIDE", guideFile);
            Environment.SetEnvironmentVariable("PAPERLENS_DATA_DIR", null);
            ws.WriteGuide(guidedTarget);
            Check("引导文件路径可通过环境变量重定向", AppPaths.GuideFilePath == Path.GetFullPath(guideFile) && File.Exists(guideFile));
            var guide = WorkspaceService.ReadGuide();
            Check("引导文件记录 workspaceRoot", guide is not null && WorkspaceService.PathEquals(guide.WorkspaceRoot, guidedTarget), guide?.WorkspaceRoot);
            var guidedPaths = new AppPaths(guidedTarget);
            var guidedInfo = new WorkspaceService(guidedPaths, new FileLog(guidedPaths.LogsDir)).Inspect();
            Check("被引导到的工作区识别为自定义工作区",
                guidedInfo.IsGuided && WorkspaceService.PathEquals(guidedInfo.GuidedRoot ?? "", guidedTarget) && guidedInfo.ModeSummary.Contains("引导文件指定"),
                guidedInfo.ModeSummary);
            Check("默认目录解析优先使用引导文件", WorkspaceService.PathEquals(AppPaths.ResolveDefaultRoot(Array.Empty<string>()), guidedTarget), AppPaths.ResolveDefaultRoot(Array.Empty<string>()));

            var envDir = Path.Combine(baseDir, "env-ws");
            Environment.SetEnvironmentVariable("PAPERLENS_DATA_DIR", envDir);
            Check("环境变量 PAPERLENS_DATA_DIR 优先于引导文件", WorkspaceService.PathEquals(AppPaths.ResolveDefaultRoot(Array.Empty<string>()), envDir));
            var argDir = Path.Combine(baseDir, "arg-ws");
            Check("命令行 --data-dir 优先于环境变量与引导文件",
                WorkspaceService.PathEquals(AppPaths.ResolveDefaultRoot(new[] { "--data-dir", argDir }), argDir) &&
                WorkspaceService.PathEquals(AppPaths.ResolveDefaultRoot(new[] { "--data-dir=" + argDir }), argDir));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PAPERLENS_WORKSPACE_GUIDE", oldGuideEnv);
            Environment.SetEnvironmentVariable("PAPERLENS_DATA_DIR", oldDataEnv);
        }

        // 带 writeGuide 的切换会写入引导文件并标记需要重启
        var guideTarget2 = Path.Combine(baseDir, "guided-switch");
        var guideFile2 = Path.Combine(baseDir, "guide2", "workspace.json");
        try
        {
            Environment.SetEnvironmentVariable("PAPERLENS_WORKSPACE_GUIDE", guideFile2);
            var switched = await ws.SwitchAsync(guideTarget2, WorkspaceSwitchMode.NewEmpty);
            var guide2 = WorkspaceService.ReadGuide();
            Check("切换写入引导文件并要求重启生效",
                switched.RestartRequired && switched.Message.Contains("重启后生效") && guide2 is not null &&
                WorkspaceService.PathEquals(guide2.WorkspaceRoot, guideTarget2),
                guide2?.WorkspaceRoot);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PAPERLENS_WORKSPACE_GUIDE", oldGuideEnv);
        }
    }

    // ------------------------------------------------------------------ 12. 笔记

    private static async Task TestNotesAsync(Ctx c)
    {
        Console.WriteLine("\n[12] 笔记、批注、索引与待同步队列");
        var paths = new AppPaths(Path.Combine(c.Root, "notes-tests"));
        var log = new FileLog(paths.LogsDir);
        var results = new ResultService(paths, log);
        var store = new NoteStore(paths, log);
        var notes = new NoteService(paths, results, store, log);

        var ulids = Enumerable.Range(0, 24).Select(_ => Ulid.New()).ToList();
        var sortedUlids = ulids.OrderBy(u => u, StringComparer.Ordinal).ToList();
        Check("ULID 为标准 Crockford Base32（首字符 0-7）且严格单调递增",
            ulids.All(Ulid.IsValid) && ulids.All(u => u[0] >= '0' && u[0] <= '7') &&
            ulids.Distinct(StringComparer.Ordinal).Count() == ulids.Count && ulids.SequenceEqual(sortedUlids),
            $"{ulids[0]} .. {ulids[^1]}");

        var doc = await notes.CreateAsync(NoteKinds.Note, "  实验记录一  ", "## 笔记正文\n\n- 第一条",
            new[] { c.TxtPaper.Id, c.TxtPaper.Id.ToUpperInvariant() }, null, new[] { "复现", "复现", "实验" });
        Check("新建笔记：ID/修订号/字段规范化",
            doc.NoteId.Length == 32 && Ulid.IsValid(doc.Revision) && doc.Title == "实验记录一" && doc.Kind == NoteKinds.Note &&
            doc.PaperIds.Count == 1 && doc.Tags.SequenceEqual(new[] { "复现", "实验" }) && doc.ContentHash.Length == 64 && !doc.Deleted,
            $"{doc.Title}|{doc.PaperIds.Count}|{string.Join(",", doc.Tags)}");
        Check("新建笔记写入缓存、待同步队列与索引",
            File.Exists(store.GetRevisionFile(doc.NoteId, doc.Revision)) && store.HasOutbox(doc.Revision) && store.CountOutbox() == 1);
        var list1 = await notes.ListAsync();
        Check("列表返回摘要并标记待同步",
            list1.Count == 1 && list1[0].NoteId == doc.NoteId && list1[0].PendingSync && list1[0].KindLabel == "笔记" &&
            list1[0].Preview.Contains("笔记正文") && list1[0].Revision == doc.Revision,
            $"count={list1.Count}, pending={list1[0].PendingSync}, preview={list1[0].Preview}");
        Check("按修订号读取历史修订", (await notes.GetAsync(doc.NoteId, doc.Revision))?.Revision == doc.Revision);

        // ---- 乐观并发
        var conflict = await CaptureAsync(() => notes.UpdateAsync(doc.NoteId, contentMarkdown: "并发写入", baseRevision: Ulid.New()));
        Check("过期 baseRevision 触发 NoteConflictException 并带回当前修订",
            conflict is NoteConflictException nce && nce.CurrentRevision == doc.Revision && conflict.Message.Contains("笔记已在本地被更新为其他修订"),
            conflict?.GetType().Name + ":" + conflict?.Message);
        var doc2 = await notes.UpdateAsync(doc.NoteId, contentMarkdown: "## 第二版\n\n更新内容", baseRevision: doc.Revision);
        Check("正确 baseRevision 更新生成新修订并保留父子关系",
            doc2.Revision != doc.Revision && doc2.ParentRevision == doc.Revision && doc2.BaseRevision == doc.Revision &&
            doc2.Title == "实验记录一" && doc2.ContentMarkdown.Contains("第二版") && doc2.ContentHash != doc.ContentHash);
        Check("两次修订都在缓存与待同步队列中",
            store.CountOutbox() == 2 && store.ListRevisions(doc.NoteId).Count == 2 && (await notes.GetAsync(doc.NoteId))!.Revision == doc2.Revision);

        // ---- 批注
        var noAnchor = await CaptureAsync(() => notes.AddAnnotationAsync(doc.NoteId, new NoteAnchor(), "缺少定位"));
        Check("批注必须提供定位锚点", noAnchor is NoteException && noAnchor.Message.Contains("批注需要至少提供"), noAnchor?.Message);
        var emptyComment = await CaptureAsync(() => notes.AddAnnotationAsync(doc.NoteId, new NoteAnchor { Quote = "引句" }, "   "));
        Check("批注内容不能为空", emptyComment is NoteException && emptyComment.Message.Contains("批注内容不能为空"), emptyComment?.Message);
        var added = await notes.AddAnnotationAsync(doc.NoteId, new NoteAnchor { PaperId = c.TxtPaper.Id, Page = 3, Quote = "核心主张引句", SectionPath = "4.1" }, "需要补充基线对比");
        Check("添加批注：新修订包含批注与锚点",
            added.Annotation.AnnotationId.Length == 32 && added.Note.Annotations.Count == 1 &&
            added.Note.Annotations[0].Anchor.Page == 3 && added.Note.Annotations[0].Anchor.PaperId == c.TxtPaper.Id &&
            added.Note.Annotations[0].Anchor.Quote == "核心主张引句" && added.Note.Annotations[0].Comment == "需要补充基线对比");
        var updatedAnn = await notes.UpdateAnnotationAsync(doc.NoteId, added.Annotation.AnnotationId, "已补充说明");
        Check("编辑批注", updatedAnn.Annotations.Count == 1 && updatedAnn.Annotations[0].Comment == "已补充说明");
        var missingAnn = await CaptureAsync(() => notes.UpdateAnnotationAsync(doc.NoteId, AppPaths.NewId(), "x"));
        Check("编辑不存在的批注给出提示", missingAnn is NoteException && missingAnn.Message.Contains("未找到要编辑的批注"), missingAnn?.Message);
        var missingDel = await CaptureAsync(() => notes.DeleteAnnotationAsync(doc.NoteId, AppPaths.NewId()));
        Check("删除不存在的批注给出提示", missingDel is NoteException && missingDel.Message.Contains("未找到要删除的批注"), missingDel?.Message);
        var afterDelAnn = await notes.DeleteAnnotationAsync(doc.NoteId, added.Annotation.AnnotationId);
        Check("删除批注", afterDelAnn.Annotations.Count == 0 && afterDelAnn.Annotations.All(a => a.AnnotationId != added.Annotation.AnnotationId));

        // ---- 标签规范化
        var manyTags = await notes.CreateAsync(NoteKinds.Note, "标签测试", "正文",
            tags: Enumerable.Range(0, 25).Select(i => "标签" + i).Append(new string('长', 50)).ToList());
        Check("标签去重并限制最多 20 个、单个不超过 40 字", manyTags.Tags.Count == 20 && manyTags.Tags.All(t => t.Length <= 40 && t != new string('长', 50)));

        // ---- 导入分析结果
        var res1 = new ResultRecord { Id = AppPaths.NewId(), Kind = "single", Title = "导入的单篇分析", TemplateName = "模板一", PaperIds = new List<string> { c.TxtPaper.Id } };
        await results.SaveAsync(res1, "## 分析结果正文\n\n- 内容");
        var noteFromResult = await notes.ImportResultAsync(res1.Id);
        Check("导入分析结果为 analysis 笔记",
            noteFromResult.Kind == NoteKinds.Analysis && noteFromResult.ResultId == res1.Id &&
            noteFromResult.Tags.Contains("分析结果") && noteFromResult.Tags.Contains("单篇分析") &&
            noteFromResult.ContentMarkdown.Contains("分析结果正文") && noteFromResult.Title == "导入的单篇分析",
            $"{noteFromResult.Kind}|{string.Join(",", noteFromResult.Tags)}");
        var resRepro = new ResultRecord { Id = AppPaths.NewId(), Kind = "repro", Title = "复现实验设计：导入测试" };
        await results.SaveAsync(resRepro, "## 复现方案");
        var reproNote = await notes.ImportResultAsync(resRepro.Id, "自定义标题");
        Check("导入复现实验设计为 repro 笔记",
            reproNote.Kind == NoteKinds.Repro && reproNote.Title == "自定义标题" && reproNote.Tags.Contains("复现实验设计"));
        var missingImport = await CaptureAsync(() => notes.ImportResultAsync(AppPaths.NewId()));
        Check("导入不存在的结果给出提示", missingImport is NoteException && missingImport.Message.Contains("分析结果不存在或已被删除"), missingImport?.Message);

        // ---- 软删除
        var del = await notes.DeleteAsync(doc.NoteId);
        Check("软删除生成墓碑修订并清空正文/批注",
            del.Deleted && del.ContentMarkdown == "" && del.Annotations.Count == 0 &&
            del.Revision != afterDelAnn.Revision && del.ParentRevision == afterDelAnn.Revision);
        var idempotent = await notes.DeleteAsync(doc.NoteId);
        Check("重复删除幂等（修订号不变）", idempotent.Revision == del.Revision);
        var editDeleted = await CaptureAsync(() => notes.UpdateAsync(doc.NoteId, title: "x"));
        Check("已删除笔记拒绝编辑", editDeleted is NoteException && editDeleted.Message.Contains("该笔记已删除，不能继续编辑"), editDeleted?.Message);
        var annDeleted = await CaptureAsync(() => notes.AddAnnotationAsync(doc.NoteId, new NoteAnchor { Quote = "q" }, "c"));
        Check("已删除笔记拒绝新增批注", annDeleted is NoteException && annDeleted.Message.Contains("该笔记已删除，不能新增批注"), annDeleted?.Message);
        var visible = await notes.ListAsync();
        var all = await notes.ListAsync(includeDeleted: true);
        Check("默认列表隐藏墓碑，includeDeleted 可见",
            visible.All(n => n.NoteId != doc.NoteId) && all.Any(n => n.NoteId == doc.NoteId && n.Deleted));
        Check("删除修订对应远端墓碑路径",
            SyncService.BuildRemotePath(SyncService.BuildRemoteRoot("PaperLens"), del.NoteId, del.Revision, true).Contains("/tombstones/"));

        // ---- 非法标识
        var badNote = await CaptureAsync(() => notes.GetAsync("../bad"));
        Check("非法笔记 ID 被拒绝（NoteException）", badNote is NoteException && badNote.Message.Contains("非法的笔记标识"), badNote?.Message);
        var badRev = await CaptureAsync(() => notes.GetAsync(doc.NoteId, "not-a-ulid"));
        Check("非法修订号被拒绝（需为 26 位 ULID）", badRev is NoteException && badRev.Message.Contains("非法的修订号"), badRev?.Message);

        // ---- 索引重建
        var indexFile = Path.Combine(paths.NotesDir, "index.json");
        File.WriteAllText(indexFile, "{broken", new UTF8Encoding(false));
        var afterRebuild = await notes.ListAsync(includeDeleted: true);
        Check("索引损坏后自动备份并重建索引",
            File.Exists(indexFile) && Directory.GetFiles(paths.NotesDir, "index.json.corrupt-*").Length == 1 && afterRebuild.Count == 4,
            $"count={afterRebuild.Count}");
        var rebuilt = await notes.RebuildIndexAsync();
        Check("显式重建索引返回全部笔记", rebuilt.Notes.Count == 4 && rebuilt.Notes.Any(n => n.NoteId == doc.NoteId && n.Deleted));

        // ---- 远端修订接收 / 本地修订保存
        var now = DateTime.Now;
        var remoteDoc = new NoteDocument
        {
            NoteId = AppPaths.NewId(), Kind = NoteKinds.Note, Revision = Ulid.New(), Title = "来自远端的笔记",
            ContentMarkdown = "远端正文", CreatedAt = now, UpdatedAt = now, UpdatedAtUtc = DateTime.UtcNow
        };
        remoteDoc.RefreshHash();
        notes.AcceptRemoteRevision(remoteDoc);
        Check("AcceptRemoteRevision 写入缓存与索引但不进待同步队列",
            store.ReadLatestCached(remoteDoc.NoteId)?.Revision == remoteDoc.Revision && !store.HasOutbox(remoteDoc.Revision) &&
            (await notes.ListAsync()).Any(n => n.NoteId == remoteDoc.NoteId && !n.PendingSync));
        var localDoc = remoteDoc.Clone();
        localDoc.Revision = Ulid.New();
        localDoc.ParentRevision = remoteDoc.Revision;
        localDoc.BaseRevision = remoteDoc.Revision;
        localDoc.ContentMarkdown = "本地新修订";
        notes.SaveLocalRevision(localDoc);
        Check("SaveLocalRevision 入队并标记待同步",
            store.HasOutbox(localDoc.Revision) && (await notes.ListAsync()).Any(n => n.NoteId == remoteDoc.NoteId && n.PendingSync && n.Revision == localDoc.Revision));
        Check("笔记列表按更新时间倒序（最新在前）", (await notes.ListAsync())[0].NoteId == remoteDoc.NoteId);
    }

    // ------------------------------------------------------------------ 14. 更新服务

    private static async Task TestUpdateAsync(Ctx c)
    {
        Console.WriteLine("\n[14] 应用内更新：清单验签、版本选择、下载暂存与更新器启动");
        Check("版本比较支持 1–4 段与 v 前缀",
            UpdateService.CompareVersions("1.2.0", "1.1.0") > 0 && UpdateService.CompareVersions("v1.1.0", "1.1.0") == 0 &&
            UpdateService.CompareVersions("1.1.0", "1.2.0") < 0 && UpdateService.CompareVersions("1.10.0", "1.9.9") > 0 &&
            UpdateService.CompareVersions("1.1.0.1", "1.1.0") > 0 && UpdateService.IsNewerVersion("1.1.0.1", "1.1.0"));
        Check("更新包文件名安全校验",
            UpdateService.IsSafeAssetName("PaperLens-1.2.0-win-x64.zip") &&
            !UpdateService.IsSafeAssetName("../evil.zip") && !UpdateService.IsSafeAssetName("evil.exe") &&
            !UpdateService.IsSafeAssetName("sub/evil.zip") && !UpdateService.IsSafeAssetName("") && !UpdateService.IsSafeAssetName("a.zip.exe"));
        Check("默认清单地址指向 GitHub Release 最新下载",
            UpdateService.GetManifestUrl(new UpdateConfig { Repository = "Plonkloving/PaperLens" }) ==
            "https://github.com/Plonkloving/PaperLens/releases/latest/download/manifest.json" &&
            UpdateService.GetManifestUrl(new UpdateConfig { ManifestUrl = " https://example.com/m.json " }) == "https://example.com/m.json");

        using var rsa = RSA.Create(2048);
        var publicPem = rsa.ExportSubjectPublicKeyInfoPem();
        var expectedFingerprint = Convert.ToHexString(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo())).ToLowerInvariant()[..16];

        using var srv = new MiniStaticServer();
        const string deltaName = "PaperLens-1.2.0-delta-from-1.1.0.zip";
        const string fullName = "PaperLens-1.2.0-win-x64.zip";
        var deltaBytes = Encoding.UTF8.GetBytes("FAKE-DELTA-PACKAGE-1.2.0-payload");
        var fullBytes = Encoding.UTF8.GetBytes("FAKE-FULL-PACKAGE-1.2.0-payload");
        srv.Put("/releases/" + deltaName, deltaBytes);
        srv.Put("/releases/" + fullName, fullBytes);

        var manifest = new UpdateManifest
        {
            SchemaVersion = 1,
            Version = "1.2.0",
            PublishedAt = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc),
            Full = new UpdateManifestFull { Asset = fullName, Size = fullBytes.Length, Sha256 = UpdateService.ComputeSha256Hex(fullBytes) },
            Deltas = new List<UpdateManifestDelta>
            {
                new() { FromVersion = "1.1.0", Asset = deltaName, Size = deltaBytes.Length, Sha256 = UpdateService.ComputeSha256Hex(deltaBytes) }
            }
        };
        void PublishManifest(string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            var sig = rsa.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            srv.Put("/releases/manifest.json", bytes);
            srv.Put("/releases/manifest.json.sig", sig);
        }

        var manifestJson = JsonSerializer.Serialize(manifest, ConfigService.JsonOpts);
        PublishManifest(manifestJson);

        var upPaths = new AppPaths(Path.Combine(c.Root, "update-tests"));
        var upLog = new FileLog(upPaths.LogsDir);
        var upConfig = new ConfigService(upPaths, upLog);
        var upCfg = upConfig.Load();
        upCfg.Update.ManifestUrl = srv.Url("/releases/manifest.json");
        upConfig.Save(upCfg);

        using var http = new HttpClient();
        var svc = new UpdateService(upPaths, upConfig, upLog, http, currentVersion: "1.1.0", publicKeyPem: publicPem);
        Check("更新服务使用注入公钥并给出指纹", svc.PublicKeyFingerprint == expectedFingerprint, svc.PublicKeyFingerprint);
        Check("验签：有效签名通过", UpdateService.VerifyManifestSignature(Encoding.UTF8.GetBytes(manifestJson), rsa.SignData(Encoding.UTF8.GetBytes(manifestJson), HashAlgorithmName.SHA256, RSASignaturePadding.Pss), publicPem).Ok);
        var badSig = UpdateService.VerifyManifestSignature(Encoding.UTF8.GetBytes(manifestJson + " "), rsa.SignData(Encoding.UTF8.GetBytes(manifestJson), HashAlgorithmName.SHA256, RSASignaturePadding.Pss), publicPem);
        Check("验签：篡改清单后签名不匹配", !badSig.Ok && badSig.Message.Contains("RSA-PSS-SHA256 签名与发布清单不匹配") && badSig.Fingerprint == expectedFingerprint, badSig.Message);
        var emptySig = UpdateService.VerifyManifestSignature(Encoding.UTF8.GetBytes(manifestJson), Array.Empty<byte>(), publicPem);
        Check("验签：空签名被拒绝", !emptySig.Ok && emptySig.Message.Contains("签名文件为空"), emptySig.Message);

        // ---- 优先增量包
        var deltaCheck = await svc.CheckForUpdatesAsync();
        Check("存在匹配当前版本的增量包时优先选择增量更新",
            deltaCheck.Available && deltaCheck.SignatureVerified && deltaCheck.IsDelta && deltaCheck.LatestVersion == "1.2.0" &&
            deltaCheck.AssetName == deltaName && deltaCheck.Size == deltaBytes.Length &&
            deltaCheck.Sha256 == UpdateService.ComputeSha256Hex(deltaBytes) &&
            deltaCheck.DownloadUrl == srv.Url("/releases/" + deltaName) &&
            deltaCheck.SigningKeyFingerprint == expectedFingerprint && deltaCheck.Message.Contains("发现新版本 v1.2.0") && deltaCheck.Message.Contains("增量更新包"),
            deltaCheck.Message);

        var progressReports = new List<UpdateProgress>();
        var staged = await svc.DownloadAndStageAsync(deltaCheck, new DirectProgress<UpdateProgress>(p => progressReports.Add(p)));
        Check("下载并暂存增量包（校验大小与 SHA-256）",
            staged.PackageKind == "delta" && staged.FromVersion == "1.1.0" && staged.ToVersion == "1.2.0" &&
            staged.Sha256 == UpdateService.ComputeSha256Hex(deltaBytes) && staged.Size == deltaBytes.Length &&
            File.Exists(staged.PackagePath) && File.Exists(svc.StagedPointerFile) && staged.ManifestSignature.Length > 0,
            $"{staged.PackagePath}|{staged.PackageKind}");
        Check("更新下载进度从开始到完成", progressReports.Count >= 2 && progressReports[^1].Percent == 100 && progressReports[^1].Step.Contains("等待应用"), progressReports.Count.ToString());
        Check("GetStaged 返回适用于当前版本的待应用更新", svc.GetStaged()?.PackagePath == staged.PackagePath);
        var svcNewer = new UpdateService(upPaths, upConfig, upLog, http, currentVersion: "1.2.0", publicKeyPem: publicPem);
        Check("GetStaged 对版本不匹配的暂存记录返回 null", svcNewer.GetStaged() is null);
        svc.DiscardStaged();
        Check("DiscardStaged 清理暂存包与记录", svc.GetStaged() is null && !File.Exists(staged.PackagePath) && !File.Exists(svc.StagedPointerFile));

        // ---- 无匹配增量包时回退全量包
        var fullManifest = new UpdateManifest
        {
            SchemaVersion = 1,
            Version = "1.2.0",
            PublishedAt = manifest.PublishedAt,
            Full = manifest.Full,
            Deltas = new List<UpdateManifestDelta> { new() { FromVersion = "1.0.0", Asset = deltaName, Size = deltaBytes.Length, Sha256 = UpdateService.ComputeSha256Hex(deltaBytes) } }
        };
        PublishManifest(JsonSerializer.Serialize(fullManifest, ConfigService.JsonOpts));
        var fullCheck = await svc.CheckForUpdatesAsync();
        Check("无匹配增量包时回退全量更新包",
            fullCheck.Available && !fullCheck.IsDelta && fullCheck.AssetName == fullName && fullCheck.Size == fullBytes.Length &&
            fullCheck.Message.Contains("全量更新包") && fullCheck.DownloadUrl == srv.Url("/releases/" + fullName),
            fullCheck.Message);
        var stagedFull = await svc.DownloadAndStageAsync(fullCheck);
        Check("下载并暂存全量包标记 PackageKind=full", stagedFull.PackageKind == "full" && svc.GetStaged()?.PackageKind == "full" && File.Exists(stagedFull.PackagePath));
        svc.DiscardStaged();

        // ---- 已是最新 / 高于清单
        var upToDate = await svcNewer.CheckForUpdatesAsync();
        Check("当前版本等于清单版本时提示已是最新", !upToDate.Available && upToDate.Message.Contains("当前已是最新版本 v1.2.0"), upToDate.Message);
        var svcAhead = new UpdateService(upPaths, upConfig, upLog, http, currentVersion: "1.3.0", publicKeyPem: publicPem);
        var ahead = await svcAhead.CheckForUpdatesAsync();
        Check("当前版本高于清单版本时无需更新", !ahead.Available && ahead.Message.Contains("不低于发布清单版本"), ahead.Message);

        // ---- 签名 / 内容 / 格式异常
        srv.Put("/releases/manifest.json", Encoding.UTF8.GetBytes(manifestJson.Replace("\"1.2.0\"", "\"1.2.1\"")));
        var tampered = await svc.CheckForUpdatesAsync();
        Check("清单被篡改时拒绝更新",
            !tampered.Available && !tampered.SignatureVerified && tampered.Message.Contains("发布清单签名验证失败"),
            tampered.Message);
        srv.Put("/releases/manifest.json", Encoding.UTF8.GetBytes("not-json-at-all"));
        srv.Put("/releases/manifest.json.sig", rsa.SignData(Encoding.UTF8.GetBytes("not-json-at-all"), HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
        var invalidJson = await svc.CheckForUpdatesAsync();
        Check("清单不是合法 JSON 时给出格式错误", !invalidJson.Available && invalidJson.Message.Contains("发布清单格式无效"), invalidJson.Message);

        PublishManifest("{\"schemaVersion\":1,\"version\":\"\"}");
        var missingVersion = await svc.CheckForUpdatesAsync();
        Check("清单缺少 version 字段被拒绝", !missingVersion.Available && missingVersion.Message.Contains("缺少合法的 version 字段"), missingVersion.Message);

        PublishManifest("{\"schemaVersion\":1,\"version\":\"1.2.0\",\"full\":{\"asset\":\"../evil.zip\",\"size\":1,\"sha256\":\"" + new string('a', 64) + "\"}}");
        var unsafeAsset = await svc.CheckForUpdatesAsync();
        Check("清单包含不安全文件名时被拒绝", !unsafeAsset.Available && unsafeAsset.Message.Contains("full 包信息不完整或文件名不安全"), unsafeAsset.Message);

        // ---- 网络失败
        var deadPort = GetFreePort();
        upCfg = upConfig.Load();
        upCfg.Update.ManifestUrl = $"http://127.0.0.1:{deadPort}/releases/manifest.json";
        upConfig.Save(upCfg);
        var offlineCheck = await svc.CheckForUpdatesAsync();
        Check("更新服务器不可达时返回检查失败", !offlineCheck.Available && offlineCheck.Message.StartsWith("检查更新失败"), offlineCheck.Message);
        upCfg = upConfig.Load();
        upCfg.Update.ManifestUrl = srv.Url("/releases/manifest.json");
        upConfig.Save(upCfg);
        PublishManifest(manifestJson);

        // ---- 下载前置校验与校验失败
        var validCheck = await svc.CheckForUpdatesAsync();
        Check("恢复清单后可重新检查到增量更新", validCheck.Available && validCheck.IsDelta);
        var nullCheck = await CaptureAsync(() => svc.DownloadAndStageAsync(null!));
        Check("未先检查更新时拒绝下载", nullCheck is UpdateException && nullCheck.Message.Contains("没有可下载的更新"), nullCheck?.Message);

        UpdateCheckResult CloneCheck(Action<UpdateCheckResult>? mutate = null)
        {
            var copy = new UpdateCheckResult
            {
                Available = true, CurrentVersion = "1.1.0", LatestVersion = "1.2.0", Manifest = validCheck.Manifest,
                IsDelta = true, AssetName = validCheck.AssetName, DownloadUrl = validCheck.DownloadUrl,
                Size = validCheck.Size, Sha256 = validCheck.Sha256, SignatureVerified = true,
                SigningKeyFingerprint = expectedFingerprint
            };
            mutate?.Invoke(copy);
            return copy;
        }

        var unsigned = await CaptureAsync(() => svc.DownloadAndStageAsync(CloneCheck(c => c.SignatureVerified = false)));
        Check("未通过签名验证的清单拒绝下载更新包", unsigned is UpdateException && unsigned.Message.Contains("发布清单尚未通过签名验证"), unsigned?.Message);
        var unsafeDownload = await CaptureAsync(() => svc.DownloadAndStageAsync(CloneCheck(c => c.AssetName = "../evil.zip")));
        Check("下载前再次校验更新包文件名", unsafeDownload is UpdateException && unsafeDownload.Message.Contains("更新包文件名非法"), unsafeDownload?.Message);
        var badUrl = await CaptureAsync(() => svc.DownloadAndStageAsync(CloneCheck(c => c.DownloadUrl = "not a url")));
        Check("下载地址非法时拒绝下载", badUrl is UpdateException && badUrl.Message.Contains("更新包下载地址无效"), badUrl?.Message);
        var badSize = await CaptureAsync(() => svc.DownloadAndStageAsync(CloneCheck(c => c.Size = deltaBytes.Length + 7)));
        Check("下载大小与清单不符时丢弃并报错", badSize is UpdateException && badSize.Message.Contains("更新包大小不符") &&
            Directory.GetFiles(upPaths.UpdatesStageDir, "*.part").Length == 0, badSize?.Message);
        var badHash = await CaptureAsync(() => svc.DownloadAndStageAsync(CloneCheck(c => c.Sha256 = new string('0', 64))));
        Check("下载 SHA-256 不符时丢弃并报错", badHash is UpdateException && badHash.Message.Contains("SHA-256 校验失败") &&
            Directory.GetFiles(upPaths.UpdatesStageDir, "*.part").Length == 0 && svc.GetStaged() is null, badHash?.Message);

        // ---- 启动更新器（仅验证找不到更新器 / 更新包时的失败提示，避免真正拉起进程）
        var oldUpdaterEnv = Environment.GetEnvironmentVariable("PAPERLENS_UPDATER_PATH");
        var dummyPackage = Path.Combine(upPaths.Root, "dummy-package.zip");
        File.WriteAllText(dummyPackage, "dummy");
        try
        {
            Environment.SetEnvironmentVariable("PAPERLENS_UPDATER_PATH", Path.Combine(upPaths.Root, "missing-updater.exe"));
            var fakeStaged = new StagedUpdate
            {
                FromVersion = "1.1.0", ToVersion = "1.2.0", PackagePath = dummyPackage, PackageKind = "delta", Size = 5, Sha256 = new string('a', 64)
            };
            Check("缺少更新器程序时给出完整发布包提示",
                !svc.LaunchUpdater(fakeStaged, out var missingUpdaterMsg) && missingUpdaterMsg.Contains("未找到更新器程序 PaperLens.Updater.exe"),
                missingUpdaterMsg);
            var dummyUpdater = Path.Combine(upPaths.Root, "dummy-updater.exe");
            File.WriteAllText(dummyUpdater, "dummy");
            Environment.SetEnvironmentVariable("PAPERLENS_UPDATER_PATH", dummyUpdater);
            fakeStaged.PackagePath = Path.Combine(upPaths.Root, "no-such-package.zip");
            Check("更新包文件缺失时拒绝启动更新器",
                !svc.LaunchUpdater(fakeStaged, out var missingPackageMsg) && missingPackageMsg.Contains("暂存的更新包文件不存在"),
                missingPackageMsg);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PAPERLENS_UPDATER_PATH", oldUpdaterEnv);
        }
    }

    // ------------------------------------------------------------------ 15. 独立更新器

    private static string? FindUpdaterExe()
    {
        var env = Environment.GetEnvironmentVariable("PAPERLENS_UPDATER_PATH");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return Path.GetFullPath(env);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "dist", "PaperLens.Updater.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string CreateTestZip(string path, IEnumerable<(string Name, string Content)> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Delete(path);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
            using var stream = entry.Open();
            var bytes = new UTF8Encoding(false).GetBytes(content);
            stream.Write(bytes, 0, bytes.Length);
        }
        return path;
    }

    private static async Task<(int ExitCode, string Output)> RunUpdaterAsync(string exe, IEnumerable<string> args, int timeoutMs = 30000)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动更新器进程。");
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(true); } catch { /* ignore */ }
            return (-999, "timeout");
        }
        return (proc.ExitCode, await stdout.ConfigureAwait(false) + await stderr.ConfigureAwait(false));
    }

    private static string ReadLog(string path) => File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";

    private static async Task TestUpdaterAsync(Ctx c)
    {
        Console.WriteLine("\n[15] 独立更新器：全量/增量应用、校验、回滚与越界拒绝");
        var exe = FindUpdaterExe();
        if (exe is null)
        {
            Skip("更新器端到端测试", "未找到 PaperLens.Updater.exe（请先运行 scripts\\publish.ps1，或设置 PAPERLENS_UPDATER_PATH）");
            return;
        }
        Console.WriteLine("  更新器：" + exe);
        var root = Path.Combine(c.Root, "updater-tests");
        Directory.CreateDirectory(root);

        // ---- 全量包应用
        var appDir = Path.Combine(root, "app-full");
        Directory.CreateDirectory(Path.Combine(appDir, "data"));
        Directory.CreateDirectory(Path.Combine(appDir, "logs"));
        File.WriteAllText(Path.Combine(appDir, "PaperLens.exe"), "old-main-v1.0.0");
        File.WriteAllText(Path.Combine(appDir, "PaperLens.dll"), "old-dll-v1.0.0");
        File.WriteAllText(Path.Combine(appDir, "obsolete.txt"), "old-only");
        File.WriteAllText(Path.Combine(appDir, "data", "keep.json"), "{\"user\":\"keep\"}");
        File.WriteAllText(Path.Combine(appDir, "logs", "old.log"), "old-log");
        File.WriteAllText(Path.Combine(appDir, "portable.flag"), "");
        var fullPkg = CreateTestZip(Path.Combine(root, "pkgs-full", "full-1.1.0.zip"), new[]
        {
            ("PaperLens.exe", "new-main-v1.1.0"),
            ("PaperLens.dll", "new-dll-v1.1.0"),
            ("added.txt", "added-in-1.1.0"),
            ("data/keep.json", "SHOULD_NOT_OVERWRITE"),
            ("logs/old.log", "SHOULD_NOT_OVERWRITE"),
            ("portable.flag", "SHOULD_NOT_OVERWRITE")
        });
        var fullSha = Sha256File(fullPkg);
        var fullBackupRoot = Path.Combine(root, "backups-full");
        var fullLog = Path.Combine(root, "logs-full", "updater.log");
        var fullRun = await RunUpdaterAsync(exe, new[]
        {
            "--pid", "0", "--app-dir", appDir, "--package", fullPkg, "--sha256", fullSha,
            "--from", "1.0.0", "--to", "1.1.0", "--kind", "full", "--backup-root", fullBackupRoot,
            "--log", fullLog, "--settle-ms", "0", "--no-start", "--keep-zip"
        });
        var fullLogText = ReadLog(fullLog);
        Check("全量包应用成功（退出码 0）", fullRun.ExitCode == 0 && fullLogText.Contains("更新应用成功"), $"exit={fullRun.ExitCode}; log={fullLogText}");
        Check("全量包覆盖程序文件并新增文件",
            File.ReadAllText(Path.Combine(appDir, "PaperLens.exe")) == "new-main-v1.1.0" &&
            File.ReadAllText(Path.Combine(appDir, "PaperLens.dll")) == "new-dll-v1.1.0" &&
            File.ReadAllText(Path.Combine(appDir, "added.txt")) == "added-in-1.1.0" &&
            File.Exists(Path.Combine(appDir, "obsolete.txt")));
        Check("更新包不覆盖 data/、logs/ 与 portable.flag",
            File.ReadAllText(Path.Combine(appDir, "data", "keep.json")) == "{\"user\":\"keep\"}" &&
            File.ReadAllText(Path.Combine(appDir, "logs", "old.log")) == "old-log" &&
            File.ReadAllText(Path.Combine(appDir, "portable.flag")) == "");
        var fullBackups = Directory.GetDirectories(fullBackupRoot, "app-v1.0.0-*");
        Check("应用前备份安装目录（跳过 data/logs）",
            fullBackups.Length == 1 &&
            File.Exists(Path.Combine(fullBackups[0], "PaperLens.exe")) &&
            File.ReadAllText(Path.Combine(fullBackups[0], "PaperLens.exe")) == "old-main-v1.0.0" &&
            !Directory.Exists(Path.Combine(fullBackups[0], "data")) && !Directory.Exists(Path.Combine(fullBackups[0], "logs")),
            fullBackups.Length.ToString());
        Check("更新日志记录 SHA-256 校验与版本迁移",
            fullLogText.Contains("SHA-256 校验通过") && fullLogText.Contains("v1.0.0 → v1.1.0") && File.Exists(fullPkg));

        // ---- 增量包应用（delete.txt + 默认清理更新包与 stage.json）
        var appDir2 = Path.Combine(root, "app-delta");
        Directory.CreateDirectory(Path.Combine(appDir2, "sub"));
        Directory.CreateDirectory(Path.Combine(appDir2, "data"));
        File.WriteAllText(Path.Combine(appDir2, "PaperLens.exe"), "old-main");
        File.WriteAllText(Path.Combine(appDir2, "obsolete.txt"), "to-delete");
        File.WriteAllText(Path.Combine(appDir2, "sub", "removed.txt"), "to-delete-2");
        File.WriteAllText(Path.Combine(appDir2, "sub", "old2.txt"), "old2");
        File.WriteAllText(Path.Combine(appDir2, "data", "keep.json"), "{\"user\":\"keep\"}");
        var deltaStage = Path.Combine(root, "delta-stage");
        Directory.CreateDirectory(deltaStage);
        var deltaPkg = CreateTestZip(Path.Combine(deltaStage, "delta-1.1.0.zip"), new[]
        {
            ("PaperLens.exe", "new-main-incremental"),
            ("sub/new2.txt", "new2"),
            ("sub/old2.txt", "updated-old2"),
            ("data/keep.json", "SHOULD_NOT_OVERWRITE"),
            ("delete.txt", "# 删除清单注释\r\n\r\nobsolete.txt\r\n./sub/removed.txt\r\n../escape.txt\r\ndata/keep.json\r\n")
        });
        File.WriteAllText(Path.Combine(deltaStage, "stage.json"), "{}");
        var deltaSha = Sha256File(deltaPkg);
        var deltaBackupRoot = Path.Combine(root, "backups-delta");
        var deltaLog = Path.Combine(root, "logs-delta", "updater.log");
        var deltaRun = await RunUpdaterAsync(exe, new[]
        {
            "--pid", "0", "--app-dir", appDir2, "--package", deltaPkg, "--sha256", deltaSha,
            "--from", "1.0.0", "--to", "1.1.0", "--kind", "delta", "--backup-root", deltaBackupRoot,
            "--log", deltaLog, "--settle-ms", "0", "--no-start"
        });
        var deltaLogText = ReadLog(deltaLog);
        Check("增量包应用成功（退出码 0）", deltaRun.ExitCode == 0 && deltaLogText.Contains("更新应用成功"), $"exit={deltaRun.ExitCode}; log={deltaLogText}");
        Check("增量包更新文件并保留未涉及文件",
            File.ReadAllText(Path.Combine(appDir2, "PaperLens.exe")) == "new-main-incremental" &&
            File.ReadAllText(Path.Combine(appDir2, "sub", "new2.txt")) == "new2" &&
            File.ReadAllText(Path.Combine(appDir2, "sub", "old2.txt")) == "updated-old2" &&
            File.ReadAllText(Path.Combine(appDir2, "data", "keep.json")) == "{\"user\":\"keep\"}");
        Check("增量包按 delete.txt 删除废弃文件（忽略注释/越界/受保护目录）",
            !File.Exists(Path.Combine(appDir2, "obsolete.txt")) && !File.Exists(Path.Combine(appDir2, "sub", "removed.txt")) &&
            File.Exists(Path.Combine(appDir2, "data", "keep.json")) && !File.Exists(Path.Combine(root, "escape.txt")) &&
            deltaLogText.Contains("删除 2 个文件") && deltaLogText.Contains("包含非法路径"),
            deltaLogText);
        Check("增量包不包含 delete.txt 且不写入 data/",
            !File.Exists(Path.Combine(appDir2, "delete.txt")) && File.ReadAllText(Path.Combine(appDir2, "data", "keep.json")) == "{\"user\":\"keep\"}");
        Check("默认应用成功后清理更新包与 stage.json",
            !File.Exists(deltaPkg) && !File.Exists(Path.Combine(deltaStage, "stage.json")) && File.Exists(deltaLog));

        // ---- SHA-256 不匹配：拒绝应用（退出码 3）
        var appDir3 = Path.Combine(root, "app-badsha");
        Directory.CreateDirectory(appDir3);
        File.WriteAllText(Path.Combine(appDir3, "PaperLens.exe"), "untouched");
        var badShaLog = Path.Combine(root, "logs-badsha", "updater.log");
        var badShaRun = await RunUpdaterAsync(exe, new[]
        {
            "--pid", "0", "--app-dir", appDir3, "--package", fullPkg, "--sha256", new string('0', 64),
            "--from", "1.0.0", "--to", "1.1.0", "--kind", "full", "--backup-root", Path.Combine(root, "backups-badsha"),
            "--log", badShaLog, "--settle-ms", "0", "--no-start", "--keep-zip"
        });
        Check("更新包 SHA-256 不匹配时拒绝应用（退出码 3）",
            badShaRun.ExitCode == 3 && ReadLog(badShaLog).Contains("SHA-256 不匹配") &&
            File.ReadAllText(Path.Combine(appDir3, "PaperLens.exe")) == "untouched" && File.Exists(fullPkg),
            $"exit={badShaRun.ExitCode}; log={ReadLog(badShaLog)}");

        // ---- 缺少必需参数（退出码 5）
        var missingArgsRun = await RunUpdaterAsync(exe, new[] { "--app-dir", appDir3 });
        Check("缺少必需参数时退出码 5 且不改动文件",
            missingArgsRun.ExitCode == 5 && File.ReadAllText(Path.Combine(appDir3, "PaperLens.exe")) == "untouched",
            $"exit={missingArgsRun.ExitCode}");

        // ---- 等待主进程超时（退出码 2）
        var timeoutLog = Path.Combine(root, "logs-timeout", "updater.log");
        var timeoutRun = await RunUpdaterAsync(exe, new[]
        {
            "--pid", Environment.ProcessId.ToString(), "--wait-seconds", "1", "--settle-ms", "0",
            "--app-dir", appDir3, "--package", fullPkg, "--sha256", fullSha, "--from", "1.0.0", "--to", "1.1.0",
            "--kind", "full", "--backup-root", Path.Combine(root, "backups-timeout"), "--log", timeoutLog, "--no-start", "--keep-zip"
        });
        Check("主进程等待超时后放弃更新（退出码 2）",
            timeoutRun.ExitCode == 2 && ReadLog(timeoutLog).Contains("超时") &&
            File.ReadAllText(Path.Combine(appDir3, "PaperLens.exe")) == "untouched",
            $"exit={timeoutRun.ExitCode}; log={ReadLog(timeoutLog)}");

        // ---- 应用失败回滚（更新后缺少主程序，退出码 4）
        var appDir4 = Path.Combine(root, "app-rollback");
        Directory.CreateDirectory(appDir4);
        File.WriteAllText(Path.Combine(appDir4, "old.txt"), "old-content");
        var noExePkg = CreateTestZip(Path.Combine(root, "pkgs-noexe", "noexe.zip"), new[] { ("new.txt", "new-content") });
        var rollbackLog = Path.Combine(root, "logs-rollback", "updater.log");
        var rollbackRun = await RunUpdaterAsync(exe, new[]
        {
            "--pid", "0", "--app-dir", appDir4, "--package", noExePkg, "--sha256", Sha256File(noExePkg),
            "--from", "1.0.0", "--to", "1.1.0", "--kind", "full", "--backup-root", Path.Combine(root, "backups-rollback"),
            "--log", rollbackLog, "--settle-ms", "0", "--no-start", "--keep-zip"
        });
        var rollbackLogText = ReadLog(rollbackLog);
        Check("更新包缺少主程序时回滚（退出码 4）",
            rollbackRun.ExitCode == 4 && rollbackLogText.Contains("已回滚到更新前状态") && rollbackLogText.Contains("未找到主程序") &&
            !File.Exists(Path.Combine(appDir4, "new.txt")) && File.ReadAllText(Path.Combine(appDir4, "old.txt")) == "old-content",
            $"exit={rollbackRun.ExitCode}; log={rollbackLogText}");

        // ---- 越界路径更新包被拒绝（退出码 4）
        var appDir5 = Path.Combine(root, "app-traversal");
        Directory.CreateDirectory(appDir5);
        File.WriteAllText(Path.Combine(appDir5, "PaperLens.exe"), "old-safe");
        var traversalPkg = CreateTestZip(Path.Combine(root, "pkgs-traversal", "traversal.zip"), new[]
        {
            ("PaperLens.exe", "new-but-rejected"),
            ("../evil.txt", "evil")
        });
        var traversalLog = Path.Combine(root, "logs-traversal", "updater.log");
        var traversalRun = await RunUpdaterAsync(exe, new[]
        {
            "--pid", "0", "--app-dir", appDir5, "--package", traversalPkg, "--sha256", Sha256File(traversalPkg),
            "--from", "1.0.0", "--to", "1.1.0", "--kind", "full", "--backup-root", Path.Combine(root, "backups-traversal"),
            "--log", traversalLog, "--settle-ms", "0", "--no-start", "--keep-zip"
        });
        var traversalLogText = ReadLog(traversalLog);
        Check("包含越界路径的更新包被拒绝并回滚（退出码 4）",
            traversalRun.ExitCode == 4 && traversalLogText.Contains("越界路径") &&
            File.ReadAllText(Path.Combine(appDir5, "PaperLens.exe")) == "old-safe" &&
            !File.Exists(Path.Combine(appDir5, "evil.txt")) && !File.Exists(Path.Combine(root, "evil.txt")),
            $"exit={traversalRun.ExitCode}; log={traversalLogText}");
        Check("更新器日志始终写入指定文件", File.Exists(fullLog) && File.Exists(deltaLog) && File.Exists(badShaLog) && File.Exists(rollbackLog) && File.Exists(traversalLog));
    }
}
