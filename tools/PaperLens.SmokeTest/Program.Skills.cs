using System.Diagnostics;
using System.Text;
using PaperLens.Core.Models;
using PaperLens.Core.Services;

namespace PaperLens.SmokeTest;

internal sealed class DirectProgress<T> : IProgress<T>
{
    private readonly Action<T> _handler;
    public DirectProgress(Action<T> handler) => _handler = handler;
    public void Report(T value) => _handler(value);
}

internal static partial class Program
{
    // ------------------------------------------------------------------ 4. 技能

    private static async Task TestSkillsAsync(Ctx c)
    {
        Console.WriteLine("\n[4] 论文阅读技能：扫描、匹配与执行");
        SetMock(c);
        var cfg = c.Config.Load();
        var list = await c.Skills.LoadSkillsAsync(cfg);
        var builtin = list.Where(s => s.Origin == SkillService.OriginBuiltin).ToList();
        Check("v1.0.0 旧内置技能已移除（不再扫描到 builtin.*）", builtin.Count == 0,
            string.Join(",", list.Select(s => s.Id + ":" + s.Origin)));
        Check("v1.0.0 内置技能目录已从工作区清理",
            SkillService.LegacyBuiltinFolderNames.All(f => !Directory.Exists(Path.Combine(c.Paths.BuiltinSkillsDir, f))));
        Check("默认提示词来源为 CCFA 技能包", c.Templates.PackVersion == "0.13.0" && c.Templates.PackAttribution.Contains("CCFA-Skills"));

        Check("MatchesTask 支持 single / single:templateX / compare 规则",
            SkillService.MatchesTask(new SkillDefinition { IsPaperReading = true, AppliesTo = new() { "single" } }, TaskType.SingleAnalysis, "custom") &&
            SkillService.MatchesTask(new SkillDefinition { IsPaperReading = true, AppliesTo = new() { "single:template2" } }, TaskType.SingleAnalysis, "template2") &&
            !SkillService.MatchesTask(new SkillDefinition { IsPaperReading = true, AppliesTo = new() { "single:template2" } }, TaskType.Comparison, "compare") &&
            SkillService.MatchesTask(new SkillDefinition { IsPaperReading = true, AppliesTo = new() { "compare" } }, TaskType.Comparison, "compare"));
        Check("未声明适用范围的论文阅读技能默认适用全部任务",
            SkillService.MatchesTask(new SkillDefinition { IsPaperReading = true }, TaskType.Comparison, "compare") &&
            SkillService.MatchesTask(new SkillDefinition { IsPaperReading = true }, TaskType.SingleAnalysis, "template1"));

        // ---- 本机已安装技能
        var hasInstalled = Directory.Exists(SkillService.InstalledSkillsRoot) &&
                           Directory.GetDirectories(SkillService.InstalledSkillsRoot).Any(d => File.Exists(Path.Combine(d, "SKILL.md")));
        if (hasInstalled)
        {
            var installed = list.Where(s => s.Origin == SkillService.OriginInstalled).ToList();
            Check("识别本机用户目录中已安装的技能", installed.Count >= 1, string.Join(",", installed.Select(s => s.Id)));
            var arxiv = installed.FirstOrDefault(s => s.Id.Contains("arxiv", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("arxiv", StringComparison.OrdinalIgnoreCase));
            Check("arxiv-reader 被识别为论文阅读相关技能（prompt 模式）", arxiv is not null && arxiv.IsPaperReading && arxiv.Mode == "prompt", arxiv?.Id + "/" + arxiv?.IsPaperReading);
            Check("已安装技能在模板二任务中被选中", c.Skills.SelectSkills(cfg, TaskType.SingleAnalysis, TemplateIds.Template2).Any(s => s.Origin == SkillService.OriginInstalled));
            Check("已安装技能保留名称与描述", arxiv is not null && arxiv.Name.Length > 0 && arxiv.Description.Length > 0, arxiv?.Name);

            var cfgOff = c.Config.Load();
            cfgOff.Skills.EnableInstalledSkills = false;
            var listOff = c.Skills.LoadSkills(cfgOff);
            Check("关闭本机已安装技能开关后不再包含 installed 技能", listOff.All(s => s.Origin != SkillService.OriginInstalled));
        }
        else
        {
            Skip("本机已安装技能识别", "~/.workbuddy-ai/skills 下未发现已安装技能");
        }

        // ---- 额外目录：prompt 模式、process 模式与失败示例
        var extraRoot = Path.Combine(c.Root, "extra-skills");
        var citeDir = Path.Combine(extraRoot, "citation-checker");
        var nomodeDir = Path.Combine(extraRoot, "no-mode-prompt");
        var echoDir = Path.Combine(extraRoot, "proc-echo");
        var failDir = Path.Combine(extraRoot, "proc-fail");
        Directory.CreateDirectory(citeDir);
        Directory.CreateDirectory(nomodeDir);
        Directory.CreateDirectory(echoDir);
        Directory.CreateDirectory(failDir);

        await File.WriteAllTextAsync(Path.Combine(citeDir, "skill.json"), """
            {
              "id": "extra.citation-checker",
              "name": "引文与出处核验",
              "version": "1.0.0",
              "description": "检查每条关键结论是否给出原文出处与页码/表号。",
              "mode": "prompt",
              "enabled": true,
              "paperReading": true,
              "appliesTo": ["single:template1", "compare"],
              "priority": 5,
              "tags": ["paper", "citation", "引文"]
            }
            """, new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(citeDir, "SKILL.md"), """
            ---
            name: citation-checker
            description: 引文与出处核验
            ---

            # 引文与出处核验

            【引文核验标记】对每条关键数字与结论，检查是否标注了原文位置（章节/表号/图号/公式号）；未标注的写明“出处缺失”。
            """, new UTF8Encoding(false));

        await File.WriteAllTextAsync(Path.Combine(nomodeDir, "skill.json"), """
            {
              "id": "extra.no-mode",
              "name": "省略 mode 的提示词技能",
              "version": "1.0.0",
              "description": "未声明 mode 时应默认按 prompt 模式处理。",
              "enabled": true,
              "paperReading": true,
              "appliesTo": ["single:template1"],
              "priority": 8
            }
            """, new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(nomodeDir, "SKILL.md"), """
            # 省略 mode 的提示词技能

            【无模式标记】默认按 prompt 模式加载。
            """, new UTF8Encoding(false));

        await File.WriteAllTextAsync(Path.Combine(echoDir, "skill.json"), """
            {
              "id": "extra.proc-echo",
              "name": "外部进程回声示例",
              "version": "1.0.0",
              "description": "process 模式示例：读取 stdin 的任务 JSON 并输出回显。",
              "mode": "process",
              "paperReading": true,
              "appliesTo": ["single:template2"],
              "priority": 6,
              "timeoutSeconds": 30,
              "command": "echo_skill.py",
              "passLlmEnv": true,
              "env": { "EXPECT_KEY": "sk-proc-test" }
            }
            """, new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(echoDir, "echo_skill.py"), """
            import json, os, sys
            raw = sys.stdin.read()
            data = json.loads(raw)
            titles = ",".join(data.get("paperTitles") or [])
            key = os.environ.get("LLM_API_KEY") or ""
            key_match = "1" if key and key == os.environ.get("EXPECT_KEY") else "0"
            print("PROC-OK|" + data["skill"]["id"] + "|" + data["taskType"] + "|" + data["templateId"] + "|" + titles + "|KEYMATCH=" + key_match + "|MODEL=" + os.environ.get("LLM_MODEL", ""))
            """, new UTF8Encoding(false));

        await File.WriteAllTextAsync(Path.Combine(failDir, "skill.json"), """
            {
              "id": "extra.proc-fail",
              "name": "外部进程失败示例",
              "version": "1.0.0",
              "description": "process 模式失败示例：非零退出码并输出 stderr。",
              "mode": "process",
              "paperReading": true,
              "appliesTo": ["single:template2"],
              "priority": 7,
              "timeoutSeconds": 15,
              "command": "python",
              "args": ["-c", "import sys; sys.stderr.write('boom-detail'); sys.exit(3)"]
            }
            """, new UTF8Encoding(false));

        var cfgEx = c.Config.Load();
        cfgEx.Skills.ExtraRoots = new List<string> { extraRoot };
        c.Config.Save(cfgEx);

        var loaded = c.Config.Load();
        var listEx = c.Skills.LoadSkills(loaded);
        var cite = listEx.FirstOrDefault(s => s.Id == "extra.citation-checker");
        Check("加载额外目录中的 prompt 模式技能", cite is not null && cite.Origin == SkillService.OriginExtra && cite.Mode == "prompt" && cite.PromptText.Contains("【引文核验标记】"),
            cite is null ? "未加载" : $"origin={cite.Origin}, mode={cite.Mode}, promptLen={cite.PromptText.Length}");
        Check("解析技能的优先级/标签/适用范围/版本",
            cite is not null && cite.Priority == 5 && cite.IsPaperReading && cite.Version == "1.0.0" &&
            cite.AppliesTo.Contains("single:template1") && cite.Tags.Contains("citation"),
            cite is null ? "null" : $"priority={cite.Priority}, applies={string.Join("|", cite.AppliesTo)}");
        var selT1Ex = c.Skills.SelectSkills(loaded, TaskType.SingleAnalysis, TemplateIds.Template1);
        Check("额外技能按优先级 5 排在模板一最前", selT1Ex.FirstOrDefault()?.Id == "extra.citation-checker", selT1Ex.FirstOrDefault()?.Id);
        Check("额外技能不适用于模板二", c.Skills.SelectSkills(loaded, TaskType.SingleAnalysis, TemplateIds.Template2).All(s => s.Id != "extra.citation-checker"));

        var procEcho = listEx.FirstOrDefault(s => s.Id == "extra.proc-echo");
        var procFail = listEx.FirstOrDefault(s => s.Id == "extra.proc-fail");
        Check("解析 process 模式技能字段", procEcho is not null && procEcho.Mode == "process" && procEcho.Command == "echo_skill.py" && procEcho.PassLlmEnv && procEcho.Origin == SkillService.OriginExtra,
            procEcho is null ? "null" : $"mode={procEcho.Mode}, cmd={procEcho.Command}");
        var noMode = listEx.FirstOrDefault(s => s.Id == "extra.no-mode");
        Check("未指定 mode 的技能默认按 prompt 模式处理", noMode is not null && noMode.Mode == "prompt" && noMode.PromptText.Contains("【无模式标记】"),
            noMode is null ? "未加载 extra.no-mode" : $"mode={noMode.Mode}, promptLen={noMode.PromptText.Length}");
        Check("prompt 模式额外技能按优先级排序（citation 5 → no-mode 8）",
            selT1Ex.Where(s => s.Origin == SkillService.OriginExtra).Select(s => s.Id).SequenceEqual(new[] { "extra.citation-checker", "extra.no-mode" }),
            string.Join(",", selT1Ex.Select(s => s.Id)));

        // ---- 禁用额外技能
        var cfgDis = c.Config.Load();
        cfgDis.Skills.DisabledSkillIds.Add("extra.citation-checker");
        c.Config.Save(cfgDis);
        var afterDis = c.Skills.LoadSkills(c.Config.Load());
        Check("DisabledSkillIds 中的技能被标记为禁用", afterDis.Any(s => s.Id == "extra.citation-checker" && !s.Enabled));
        Check("禁用技能不参与任务选择", c.Skills.SelectSkills(c.Config.Load(), TaskType.SingleAnalysis, TemplateIds.Template1).All(s => s.Id != "extra.citation-checker"));
        var cfgRe = c.Config.Load();
        cfgRe.Skills.DisabledSkillIds = new List<string>();
        c.Config.Save(cfgRe);

        var python = FindPython();
        if (python is null)
        {
            Skip("process 模式技能执行", "未找到 python 可执行文件");
        }
        else
        {
            Environment.SetEnvironmentVariable("PAPERLENS_PYTHON", python);
            var ctx = new SkillRunContext
            {
                TaskType = TaskType.SingleAnalysis,
                TemplateId = TemplateIds.Template2,
                TemplateName = TemplateService.Template2Name,
                Papers = new List<PaperRecord> { c.TxtPaper },
                PaperTitles = new List<string> { c.TxtPaper.Title }
            };
            var model = new ModelConfig { BaseUrl = "https://api.example.com/v1", Model = "proc-model", ApiKey = "sk-proc-test" };

            var echoRes = procEcho is null ? null : await c.Skills.RunSkillAsync(procEcho, ctx, model);
            Check("process 模式技能执行成功并读取 stdout",
                echoRes is not null && echoRes.Succeeded && echoRes.Output.StartsWith("PROC-OK|extra.proc-echo|single|template2|"),
                echoRes?.Message + " / " + echoRes?.Output);
            Check("stdin JSON 传入论文标题与任务信息", echoRes is not null && echoRes.Output.Contains(c.TxtPaper.Title));
            Check("passLlmEnv 注入 LLM_API_KEY 与 LLM_MODEL",
                echoRes is not null && echoRes.Output.Contains("KEYMATCH=1") && echoRes.Output.Contains("MODEL=proc-model"), echoRes?.Output);

            var failRes = procFail is null ? null : await c.Skills.RunSkillAsync(procFail, ctx, model);
            Check("process 技能非零退出码视为失败并带 stderr 尾部",
                failRes is not null && !failRes.Succeeded && failRes.Message.Contains("退出码 3") && failRes.Message.Contains("boom-detail"),
                failRes?.Message);

            var runAll = await c.Skills.RunForTaskAsync(loaded, ctx);
            Check("RunForTaskAsync 汇总成功技能且单个失败仅记为警告",
                runAll.Results.Any(r => r.Skill.Id == "extra.proc-echo") &&
                !runAll.Results.Any(r => r.Skill.Id == "extra.proc-fail") &&
                runAll.Warnings.Any(w => w.Contains("外部进程失败示例") && w.Contains("退出码 3") && w.Contains("boom-detail")),
                string.Join(" | ", runAll.Warnings));
            Check("SkillSelection.Notes 汇总已调用技能与未生效技能",
                (runAll.Notes ?? "").Contains("已调用") && (runAll.Notes ?? "").Contains("未生效") && (runAll.Notes ?? "").Contains("外部进程回声示例"),
                runAll.Notes);
        }

        // 清理额外目录配置，避免影响后续分析断言
        var cfgClean = c.Config.Load();
        cfgClean.Skills.ExtraRoots = new List<string>();
        cfgClean.Skills.DisabledSkillIds = new List<string>();
        c.Config.Save(cfgClean);
        Check("ExtraRoots 已持久化并可清除", c.Config.Load().Skills.ExtraRoots.Count == 0);
    }

    // ------------------------------------------------------------------ 5. 分析

    private static async Task TestAnalysisAsync(Ctx c)
    {
        Console.WriteLine("\n[5] 单篇分析与跨论文对比（mock://demo 离线演示）");
        SetMock(c);

        Check("自定义模板空提示词被拒绝", await ThrowsAnalysisAsync(() => c.Analysis.AnalyzeSingleAsync(c.TxtPaper.Id, TemplateIds.Custom, "")));
        Check("自定义模板过短提示词被拒绝", await ThrowsAnalysisAsync(() => c.Analysis.AnalyzeSingleAsync(c.TxtPaper.Id, TemplateIds.Custom, "太短")));
        Check("未知模板且未填写提示词时被拒绝", await ThrowsAnalysisAsync(() => c.Analysis.AnalyzeSingleAsync(c.TxtPaper.Id, "weird-template", "  ")));
        Check("分析不存在的论文给出明确错误", await ThrowsAnalysisAsync(() => c.Analysis.AnalyzeSingleAsync(AppPaths.NewId(), TemplateIds.Template1, null), "不存在或已被删除"));

        // ---- 模板一
        var progress = new List<AnalysisProgress>();
        var prog = new DirectProgress<AnalysisProgress>(p => { lock (progress) progress.Add(p); });
        var r1 = await c.Analysis.AnalyzeSingleAsync(c.TxtPaper.Id, TemplateIds.Template1, null, prog);
        lock (progress)
        {
            Check("分析进度回调收到多个阶段", progress.Count >= 4, $"count={progress.Count}");
            Check("进度百分比非递减且最终为 100",
                progress.Last().Percent == 100 && progress.Zip(progress.Skip(1), (a, b) => a.Percent <= b.Percent).All(x => x),
                string.Join(",", progress.Select(p => p.Percent)));
            Check("最后一步进度为已保存", progress.Last().Step.Contains("保存"), progress.Last().Step);
        }
        Check("模板一记录字段完整",
            r1.Kind == "single" && r1.TemplateId == "template1" && (r1.TemplateName ?? "").Contains("模板一") &&
            r1.PaperIds.SequenceEqual(new[] { c.TxtPaper.Id }) && r1.Model.Contains("mock") && r1.IsMock &&
            r1.InputChars == c.TxtPaper.FullText.Length && r1.EndpointHost == "mock://local" && r1.ChunkCount == 0,
            $"kind={r1.Kind}; tpl={r1.TemplateId}; model={r1.Model}; chars={r1.InputChars}/{c.TxtPaper.FullText.Length}");
        Check("模板一记录 CCFA 包版本与来源技能",
            r1.CcfaPackVersion == "0.13.0" && r1.CcfaSkills.Count == 5 &&
            r1.CcfaSkills.Contains("ccf-paper-reviewer") && r1.CcfaSkills.Contains("ccf-humanization") &&
            r1.CcfaSkills.Contains("ccf-common") && r1.CcfaSkills.Contains("ccf-integrity-auditor") &&
            r1.CcfaSkills.Contains("ccf-experiment-designer"),
            $"ver={r1.CcfaPackVersion}; skills={string.Join(",", r1.CcfaSkills)}");
        var b1 = await c.Results.GetAsync(r1.Id);
        Check("结果持久化：meta.json 与 content.md 均存在",
            b1 is not null && File.Exists(Path.Combine(c.Paths.ResultsDir, r1.Id, "meta.json")) && File.Exists(Path.Combine(c.Paths.ResultsDir, r1.Id, "content.md")));
        var diskMd = await File.ReadAllTextAsync(Path.Combine(c.Paths.ResultsDir, r1.Id, "content.md"));
        Check("content.md 与结果库读取内容一致", b1 is not null && b1.Markdown.Trim() == diskMd.Trim() && b1.Record.Id == r1.Id);
        Check("模板一正文包含全部 CCFA 审读章节",
            b1 is not null && new[]
            {
                "## 1. 审读范围与材料核验", "## 2. 总体结论与关键理由", "## 3. 摘要、问题与贡献拆解",
                "## 4. 方法机制与主张—证据矩阵", "## 5. 实验、证明与可复核性", "## 6. 主要问题与严重程度",
                "## 7. 新颖性与相关工作定位", "## 8. 作者关键问题与复现要点", "## 9. 原文依据索引"
            }.All(h => b1.Markdown.Contains(h)) && b1.Markdown.Contains("[A 原文明确]") && b1.Markdown.Contains("离线演示（Mock）输出"),
            b1 is null ? "null" : $"len={b1.Markdown.Length}");
        Check("模板一技能调用记录与 Notes 一致",
            r1.SkillsUsed == (r1.UsedSkills.Count > 0) &&
            (!r1.SkillsUsed || (r1.SkillNotes ?? "").Contains("已调用")) &&
            !r1.UsedSkills.Any(id => id.StartsWith("builtin.", StringComparison.Ordinal)),
            $"used={string.Join(",", r1.UsedSkills)}; notes={r1.SkillNotes}");

        // ---- 模板二
        var r2 = await c.Analysis.AnalyzeSingleAsync(c.TxtPaper.Id, TemplateIds.Template2, null);
        var b2 = await c.Results.GetAsync(r2.Id);
        Check("模板二记录字段完整", r2.TemplateId == "template2" && (r2.TemplateName ?? "").Contains("模板二") && r2.IsMock && r2.Kind == "single");
        Check("模板二记录 CCFA 包版本与 7 项来源技能",
            r2.CcfaPackVersion == "0.13.0" && r2.CcfaSkills.Count == 7 &&
            r2.CcfaSkills.Contains("ccf-visual-composer") && r2.CcfaSkills.Contains("ccf-research-engineer"),
            $"ver={r2.CcfaPackVersion}; skills={string.Join(",", r2.CcfaSkills)}");
        Check("模板二正文含 Mermaid 架构图与阶段输入输出表",
            b2 is not null && b2.Markdown.Contains("```mermaid") && b2.Markdown.Contains("## 10. 模型架构图（Mermaid）") &&
            b2.Markdown.Contains("flowchart LR") && b2.Markdown.Contains("## 11. 各阶段输入输出与特征变化表") &&
            b2.Markdown.Contains("## 12. 复现实验蓝图"),
            b2 is null ? "null" : $"len={b2.Markdown.Length}");
        Check("模板二正文保留模板一 9 节内容",
            b2 is not null && b2.Markdown.Contains("## 1. 审读范围与材料核验") && b2.Markdown.Contains("## 4. 方法机制与主张—证据矩阵") &&
            b2.Markdown.Contains("## 9. 原文依据索引") && b2.Markdown.Contains("离线演示（Mock）输出结束"));

        // ---- 自定义与叠加提示词
        var rCustom = await c.Analysis.AnalyzeSingleAsync(c.TxtPaper.Id, TemplateIds.Custom, "请围绕数据集构建与消融实验给出详细解读，并列出可复现步骤。");
        var bCustom = await c.Results.GetAsync(rCustom.Id);
        Check("自定义提示词分析记录",
            rCustom.TemplateId == "custom" && rCustom.TemplateName == "自定义提示词" && rCustom.IsMock &&
            (rCustom.CustomPrompt ?? "").Contains("可复现步骤") &&
            rCustom.CcfaPackVersion is null && rCustom.CcfaSkills.Count == 0,
            $"tpl={rCustom.TemplateId}, name={rCustom.TemplateName}, ccfa={rCustom.CcfaPackVersion}/[{string.Join(",", rCustom.CcfaSkills)}]");
        Check("自定义提示词正文已保存且带演示标注", bCustom is not null && bCustom.Markdown.Contains("针对自定义提示词的演示回答"));

        var r1e = await c.Analysis.AnalyzeSingleAsync(c.TxtPaper.Id, TemplateIds.Template1, "补充要求：请为每项改进标注原文依据。");
        Check("内置模板可叠加附加提示词（模板保持 template1）", r1e.TemplateId == "template1" && r1e.CustomPrompt == "补充要求：请为每项改进标注原文依据。", $"{r1e.TemplateId}/{r1e.CustomPrompt}");

        // ---- 关闭技能
        SetMock(c, useSkills: false);
        var rNoSkill = await c.Analysis.AnalyzeSingleAsync(c.TxtPaper.Id, TemplateIds.Template1, null);
        Check("关闭技能开关后分析不调用任何技能", !rNoSkill.SkillsUsed && rNoSkill.UsedSkills.Count == 0 && string.IsNullOrWhiteSpace(rNoSkill.SkillNotes), string.Join(",", rNoSkill.UsedSkills));
        SetMock(c);

        // ---- 分块 map-reduce
        var cfgChunk = c.Config.Load();
        cfgChunk.Model.MaxInputChars = 4000;
        cfgChunk.Analysis.MaxChunks = 8;
        c.Config.Save(cfgChunk);
        var rc = await c.Analysis.AnalyzeSingleAsync(c.LongPaper.Id, TemplateIds.Template2, null);
        var bc = await c.Results.GetAsync(rc.Id);
        Check("超长论文触发分块 map-reduce", rc.ChunkCount >= 2, $"chunkCount={rc.ChunkCount}, chars={rc.InputChars}");
        Check("分块后合并输出完整模板二正文",
            bc is not null && bc.Markdown.Contains("```mermaid") && bc.Markdown.Contains("flowchart LR") &&
            bc.Markdown.Contains("## 1. 审读范围与材料核验") && bc.Markdown.Contains("## 12. 复现实验蓝图") &&
            !bc.Markdown.Contains("分块证据笔记"),
            bc is null ? "null" : $"len={bc.Markdown.Length}");
        SetMock(c);

        // ---- 多篇对比
        Check("对比仅选 1 份结果被拒绝", await ThrowsAnalysisAsync(() => c.Analysis.CompareResultsAsync(new[] { r1.Id }, null), "至少需要选择 2 份"));
        Check("对比去重后不足 2 份被拒绝", await ThrowsAnalysisAsync(() => c.Analysis.CompareResultsAsync(new[] { r1.Id, r1.Id }, null), "至少需要选择 2 份"));
        Check("对比包含不存在的来源结果被拒绝", await ThrowsAnalysisAsync(() => c.Analysis.CompareResultsAsync(new[] { r1.Id, AppPaths.NewId() }, null), "不存在或已被删除"));

        var rCmp = await c.Analysis.CompareResultsAsync(new[] { r1.Id, r2.Id }, "请重点比较两篇论文在数据集、基线与真实性验证上的异同。");
        var bCmp = await c.Results.GetAsync(rCmp.Id);
        Check("多篇对比记录字段完整",
            rCmp.Kind == "comparison" && rCmp.IsComparison && rCmp.TemplateId == "compare" && rCmp.TemplateName == "跨论文对比分析" &&
            rCmp.SourceResultIds.Count == 2 && rCmp.Title.StartsWith("多篇对比") && rCmp.IsMock,
            $"kind={rCmp.Kind}; tpl={rCmp.TemplateId}; title={rCmp.Title}");
        Check("多篇对比记录保留来源结果 IDs", rCmp.SourceResultIds.Contains(r1.Id) && rCmp.SourceResultIds.Contains(r2.Id));
        Check("多篇对比正文含冻结契约、可比性矩阵与不可比项",
            bCmp is not null && bCmp.Markdown.Contains("## 1. 对比范围与冻结的对比契约") &&
            bCmp.Markdown.Contains("## 4. 证据与实验可比性矩阵") && bCmp.Markdown.Contains("## 5. 关键差异与不可比项") &&
            bCmp.Markdown.Contains("相对比较") && bCmp.Markdown.Contains("绝对成熟度") &&
            bCmp.Markdown.Contains("## 9. 原文依据索引"),
            bCmp is null ? "null" : $"len={bCmp.Markdown.Length}");
        Check("多篇对比记录 CCFA 包版本与 compare 来源技能",
            rCmp.CcfaPackVersion == "0.13.0" && rCmp.CcfaSkills.Count == 5 &&
            rCmp.CcfaSkills.Contains("ccf-paper-reviewer") && rCmp.CcfaSkills.Contains("ccf-experiment-designer"),
            $"ver={rCmp.CcfaPackVersion}; skills={string.Join(",", rCmp.CcfaSkills)}");
        Check("多篇对比技能调用记录不含旧内置技能",
            rCmp.SkillsUsed == (rCmp.UsedSkills.Count > 0) &&
            !rCmp.UsedSkills.Any(id => id.StartsWith("builtin.", StringComparison.Ordinal)),
            string.Join(",", rCmp.UsedSkills));
        Check("多篇对比记录自定义补充要求", (rCmp.CustomPrompt ?? "").Contains("真实性验证"), rCmp.CustomPrompt);
        Check("对比不能把多篇对比结果作为来源", await ThrowsAnalysisAsync(() => c.Analysis.CompareResultsAsync(new[] { r1.Id, rCmp.Id }, null), "多篇对比"));
        var eleven = Enumerable.Range(0, 11).Select(_ => AppPaths.NewId()).ToList();
        Check("对比超过 10 份上限被拒绝", await ThrowsAnalysisAsync(() => c.Analysis.CompareResultsAsync(eleven, null), "最多选择 10 份"));

        // ---- 结果库
        var all = await c.Results.ListAsync();
        Check("结果库列出全部历史（6 份单篇 + 1 份对比）", all.Count == 7 && all.Count(r => r.IsComparison) == 1 && all.Count(r => !r.IsComparison) == 6, $"count={all.Count}");
        Check("结果库按创建时间倒序（最新对比在最前）", all[0].Id == rCmp.Id, all[0].Id);
        Check("读取不存在的结果返回 null", await c.Results.GetAsync(AppPaths.NewId()) is null);

        var tmpRec = new ResultRecord
        {
            Id = AppPaths.NewId(), Kind = "single", Title = "待删除的临时结果", TemplateId = "custom",
            TemplateName = "自定义提示词", Model = "mock", EndpointHost = "mock://local"
        };
        await c.Results.SaveAsync(tmpRec, "# 临时\n\n内容");
        Check("临时结果保存后共 8 份", (await c.Results.ListAsync()).Count == 8);
        Check("删除结果成功且目录被移除", await c.Results.DeleteAsync(tmpRec.Id) && !Directory.Exists(Path.Combine(c.Paths.ResultsDir, tmpRec.Id)));
        Check("删除后结果库恢复为 7 份且读取为 null", (await c.Results.ListAsync()).Count == 7 && await c.Results.GetAsync(tmpRec.Id) is null);
        Check("重复删除结果返回 false", !await c.Results.DeleteAsync(tmpRec.Id));

        // ---- Markdown 清理
        Check("CleanMarkdown 去掉最外层 ```markdown 围栏", AnalysisService.CleanMarkdown("```markdown\n# 标题\n\n正文\n```") == "# 标题\n\n正文");
        Check("CleanMarkdown 保留正文内部的代码块围栏",
            AnalysisService.CleanMarkdown("```markdown\n# T\n\n```mermaid\ngraph TD\nA-->B\n```\n```").Contains("```mermaid"));
        Check("CleanMarkdown 处理 null 与空串", AnalysisService.CleanMarkdown(null) == "" && AnalysisService.CleanMarkdown("  \n ") == "");
    }

    private static async Task<bool> ThrowsAnalysisAsync(Func<Task> action, string? expectContains = null)
    {
        try
        {
            await action();
            return false;
        }
        catch (AnalysisException ex)
        {
            return expectContains is null || ex.Message.Contains(expectContains, StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
