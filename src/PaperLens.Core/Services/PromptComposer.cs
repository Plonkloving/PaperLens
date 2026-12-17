using System.Text;
using System.Text.RegularExpressions;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

public sealed class PaperChunk
{
    public int Index { get; set; }
    public int Total { get; set; }
    public string Text { get; set; } = "";
    public string Headings { get; set; } = "";
}

/// <summary>把论文正文按章节/长度切块，便于长论文的 map-reduce 分析。</summary>
public static class TextChunker
{
    public static List<PaperChunk> Split(PaperRecord paper, int maxInputChars, int maxChunks)
    {
        maxInputChars = Math.Clamp(maxInputChars, 4000, 400000);
        maxChunks = Math.Clamp(maxChunks, 1, 32);
        var full = Normalize(paper.FullText);
        if (full.Length <= maxInputChars) return new List<PaperChunk>();

        var chunkSize = Math.Max(maxInputChars, (int)Math.Ceiling(full.Length / (double)maxChunks));
        var sections = paper.Sections.Where(s => !string.IsNullOrWhiteSpace(s.Text)).ToList();
        var sectionChars = sections.Sum(s => s.Text.Length);
        var chunks = new List<PaperChunk>();

        if (sections.Count > 0 && sectionChars >= full.Length * 0.6)
        {
            var current = new StringBuilder();
            var headings = new List<string>();
            void Flush()
            {
                if (current.Length == 0) return;
                chunks.Add(new PaperChunk { Text = current.ToString().Trim(), Headings = headings.Count > 0 ? string.Join("；", headings.Distinct().Take(8)) : "（无章节标题）" });
                current.Clear();
                headings.Clear();
            }

            foreach (var sec in sections)
            {
                var heading = string.IsNullOrWhiteSpace(sec.Heading) ? "未命名章节" : sec.Heading.Trim();
                var body = Normalize(sec.Text);
                var header = $"### 章节：{heading}\n";
                if (current.Length > 0 && current.Length + header.Length + Math.Min(body.Length, 200) > chunkSize) Flush();
                if (body.Length + header.Length <= chunkSize)
                {
                    current.Append(header).Append(body).Append("\n\n");
                    headings.Add(heading);
                    continue;
                }
                // 超长章节：按段落/换行切分。
                var pieces = SplitLongText(body, Math.Max(1000, chunkSize - header.Length));
                foreach (var piece in pieces)
                {
                    if (current.Length > 0) Flush();
                    current.Append(header).Append(piece).Append("\n\n");
                    headings.Add(heading);
                    Flush();
                }
            }
            Flush();
        }
        else
        {
            var pieces = SplitLongText(full, chunkSize);
            chunks = pieces.Select(p => new PaperChunk { Text = p, Headings = "（整篇文本，章节未可靠识别）" }).ToList();
        }

        // 保险：如果仍超过最大块数，合并相邻块；若块数不足但每块远小于上限也无需处理。
        if (chunks.Count > maxChunks)
        {
            var merged = new List<PaperChunk>();
            var groupSize = (int)Math.Ceiling(chunks.Count / (double)maxChunks);
            for (var i = 0; i < chunks.Count; i += groupSize)
            {
                var group = chunks.Skip(i).Take(groupSize).ToList();
                merged.Add(new PaperChunk
                {
                    Text = string.Join("\n\n", group.Select(g => g.Text)),
                    Headings = string.Join("；", group.Select(g => g.Headings).Distinct().Take(8))
                });
            }
            chunks = merged;
        }

        for (var i = 0; i < chunks.Count; i++)
        {
            chunks[i].Index = i + 1;
            chunks[i].Total = chunks.Count;
        }
        return chunks;
    }

    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\u0000", "").Trim();
    }

    private static List<string> SplitLongText(string text, int size)
    {
        var result = new List<string>();
        if (text.Length <= size) { result.Add(text); return result; }
        var start = 0;
        while (start < text.Length)
        {
            var remaining = text.Length - start;
            if (remaining <= size) { result.Add(text[start..]); break; }
            var window = text.Substring(start, size);
            // 优先在段落、换行、句号处断开。
            var cut = window.LastIndexOf("\n\n", StringComparison.Ordinal);
            if (cut < size / 2) cut = window.LastIndexOf('\n');
            if (cut < size / 2) cut = window.LastIndexOfAny(new[] { '。', '.', '；', ';', '！', '?' });
            if (cut < size / 2) cut = size - 1;
            result.Add(text.Substring(start, cut + 1));
            start += cut + 1;
        }
        return result;
    }
}

public static class TextStats
{
    private static readonly Regex TokenRegex = new(@"[A-Za-z0-9]+(?:[-'][A-Za-z0-9]+)*|[\u4e00-\u9fff]", RegexOptions.Compiled);

    public static int CountWords(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return TokenRegex.Matches(text).Count;
    }
}

/// <summary>按内置模板/自定义提示词拼装 system + user 消息，注入技能指引与论文上下文。</summary>
public static class PromptComposer
{
    public static string BuildSkillBlock(IReadOnlyList<SkillRunResult> skills)
    {
        if (skills.Count == 0) return "";
        var sb = new StringBuilder();
        sb.AppendLine("# 已启用的论文阅读技能（优先遵循；若与本提示的证据纪律冲突，以本提示为准）");
        sb.AppendLine();
        foreach (var r in skills)
        {
            sb.AppendLine($"## 技能：{r.Skill.Name}（{r.Skill.Id}，{r.Skill.OriginLabel}）");
            if (!string.IsNullOrWhiteSpace(r.Skill.Description)) sb.AppendLine($"> {r.Skill.Description}");
            var output = (r.Output ?? "").Trim();
            if (output.Length > 0) sb.AppendLine(output);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static string BuildPaperHeader(PaperRecord paper)
    {
        var sb = new StringBuilder();
        sb.AppendLine("【论文元数据】");
        sb.AppendLine($"标题：{paper.Title}");
        sb.AppendLine($"作者：{string.Join(", ", paper.Authors)}");
        sb.AppendLine($"年份：{paper.Year ?? "未识别"}   DOI：{paper.Doi ?? "未识别"}   arXiv：{paper.ArxivId ?? "未识别"}");
        sb.AppendLine($"原文件：{paper.OriginalFileName}（{paper.FileType}，{paper.PageCount} 页，约 {paper.WordCount} 词 / {paper.CharCount} 字符）");
        if (!string.IsNullOrWhiteSpace(paper.Abstract))
            sb.AppendLine($"摘要：{TextTruncate.TrimMiddle(paper.Abstract, 1600)}");
        sb.AppendLine();
        sb.AppendLine("【章节结构】");
        if (paper.Sections.Count > 0)
        {
            foreach (var s in paper.Sections.Take(60))
                sb.AppendLine($"- {"".PadLeft(Math.Max(0, Math.Min(4, s.Level - 1)) * 2)}{s.Heading}（约 {s.Text.Length} 字符）");
        }
        else sb.AppendLine("- 未识别到章节结构，正文整体作为一段提供。");
        return sb.ToString();
    }

    private static string SystemPrefix(string taskType, string templateId, string templateName)
        => $"【任务类型】{taskType}\n【模板】{templateId}（{templateName}）\n\n";

    private static string AdditionalBlock(string? additional)
        => string.IsNullOrWhiteSpace(additional) ? "" : $"\n\n【用户补充要求】\n{additional.Trim()}";

    /// <summary>单次调用（论文正文未超过输入上限时）。</summary>
    public static List<ChatMessage> BuildSingleMessages(
        PaperRecord paper,
        string templateId,
        string templateName,
        string templatePrompt,
        string? additionalPrompt,
        IReadOnlyList<SkillRunResult> skills,
        int maxInputChars)
    {
        var system = SystemPrefix("单篇分析", templateId, templateName) + templatePrompt.Trim() + "\n\n" + BuildSkillBlock(skills);
        var body = TextChunker.Normalize(paper.FullText);
        if (body.Length > maxInputChars)
            body = TextTruncate.TrimMiddle(body, maxInputChars);
        var user = BuildPaperHeader(paper)
            + "\n【论文正文】\n" + body
            + AdditionalBlock(additionalPrompt);
        return new List<ChatMessage>
        {
            new() { Role = "system", Content = system },
            new() { Role = "user", Content = user }
        };
    }

    public static List<ChatMessage> BuildChunkMessages(
        PaperRecord paper,
        PaperChunk chunk,
        string? additionalPrompt,
        IReadOnlyList<SkillRunResult> skills)
    {
        var system =
            "【任务阶段】分块证据抽取\n" +
            "你是一名严谨的论文证据抽取助手。下面是论文正文的一个片段（第 " + chunk.Index + "/" + chunk.Total + " 块）。" +
            "请只抽取该片段中与下列维度直接相关的原文证据，输出中文 Markdown 要点；不要做最终评价，不要补充片段之外的知识：\n" +
            "1. 研究问题、任务定义与核心贡献；\n" +
            "2. 数据集与基准（名称、规模、影像与标注规格、划分、预处理/对齐、指标、基线）；\n" +
            "3. 基础模型及改进（模块名称、位置、基础做法与改动、设计目的）；\n" +
            "4. 已知技术的原理与实现细节（注意力、特征融合、预训练、损失等）；\n" +
            "5. 双时相输入组织方式、各阶段张量形状与特征变化（若论文涉及）；\n" +
            "6. 训练与实验设置（框架、优化器、学习率、batch、epoch、随机种子、硬件、增强）；\n" +
            "7. 关键数值结果与消融实验（保留表号、数字与对比对象）；\n" +
            "8. 代码、权重、数据公开声明或链接；局限性与资助/利益冲突声明。\n\n" +
            "每条要点用 [A 原文明确]/[B 表格计算]/[C 推断]/[D 未说明] 标注证据等级；尽量附短引句、章节号或表号定位；本块没有的信息写“本块未见”，不要编造。\n\n" +
            BuildSkillBlock(skills);
        var user = $"论文：{paper.Title}（{paper.Year ?? "年份未知"}）\n本块：第 {chunk.Index}/{chunk.Total} 块；涉及章节：{chunk.Headings}\n\n--- 正文片段开始 ---\n{chunk.Text}\n--- 正文片段结束 ---"
            + AdditionalBlock(additionalPrompt);
        return new List<ChatMessage>
        {
            new() { Role = "system", Content = system },
            new() { Role = "user", Content = user }
        };
    }

    public static List<ChatMessage> BuildMergeMessages(
        PaperRecord paper,
        string templateId,
        string templateName,
        string templatePrompt,
        string? additionalPrompt,
        IReadOnlyList<SkillRunResult> skills,
        IReadOnlyList<string> chunkNotes,
        int chunkCount,
        int maxInputChars)
    {
        var system = SystemPrefix("单篇分析", templateId, templateName) + templatePrompt.Trim() + "\n\n" + BuildSkillBlock(skills);
        var header = BuildPaperHeader(paper);
        var intro =
            $"\n【长文处理说明】论文正文共 {paper.FullText.Length} 字符，超过单次输入上限（{maxInputChars} 字符），系统已将其分为 {chunkCount} 块并逐块抽取证据笔记（见下）。" +
            "请仅基于上述元数据、章节结构、摘要与以下分块证据笔记，完成模板要求的全部分析。若某一细节在证据笔记中缺失，写“提供文本中未见说明”，不得虚构或凭常识补全。\n\n";
        var notesHeader = "【分块证据笔记】\n";
        var additional = AdditionalBlock(additionalPrompt);

        var remaining = Math.Max(4000, maxInputChars - system.Length - header.Length - intro.Length - notesHeader.Length - additional.Length - 800);
        var perNote = Math.Max(1200, remaining / Math.Max(1, chunkNotes.Count));
        var sb = new StringBuilder();
        for (var i = 0; i < chunkNotes.Count; i++)
        {
            sb.AppendLine($"### 第 {i + 1} 块证据笔记");
            sb.AppendLine(TextTruncate.TrimMiddle(chunkNotes[i], perNote));
            sb.AppendLine();
        }
        var notes = sb.ToString();
        if (notes.Length > remaining) notes = TextTruncate.TrimMiddle(notes, remaining);

        var user = header + intro + notesHeader + notes + additional;
        return new List<ChatMessage>
        {
            new() { Role = "system", Content = system },
            new() { Role = "user", Content = user }
        };
    }

    public static List<ChatMessage> BuildComparisonMessages(
        IReadOnlyList<(ResultRecord Record, string Markdown)> items,
        string comparePrompt,
        string? additionalPrompt,
        IReadOnlyList<SkillRunResult> skills,
        int maxInputChars)
    {
        var system = SystemPrefix("多篇对比", "compare", "跨论文对比分析") + comparePrompt.Trim() + "\n\n" + BuildSkillBlock(skills);
        var sb = new StringBuilder();
        sb.AppendLine("【参与对比的单篇分析结果】");
        sb.AppendLine("下列材料为各论文的单篇分析结果摘要（按 A/B/C… 编号）；请严格基于这些材料完成对比，保留其对原文位置的引用，不得补充材料之外的事实。");
        sb.AppendLine();
        for (var i = 0; i < items.Count; i++)
        {
            var label = ((char)('A' + i)).ToString();
            var rec = items[i].Record;
            sb.AppendLine($"=== 论文{label} ===");
            sb.AppendLine($"标题：{rec.Title}");
            sb.AppendLine($"论文：{string.Join("；", rec.PaperTitles)}");
            sb.AppendLine($"单篇分析模板：{rec.TemplateName ?? "自定义"}；分析模型：{rec.Model}；生成时间：{rec.CreatedAt:yyyy-MM-dd HH:mm}；输入字符数：{rec.InputChars}；分块数：{rec.ChunkCount}");
            sb.AppendLine($"--- 内容开始 ---");
            sb.AppendLine(items[i].Markdown.Trim());
            sb.AppendLine($"--- 内容结束 ---");
            sb.AppendLine();
        }
        sb.AppendLine("【映射关系】");
        for (var i = 0; i < items.Count; i++)
        {
            var label = ((char)('A' + i)).ToString();
            sb.AppendLine($"- 论文{label} = 《{items[i].Record.DisplayTitle}》");
        }
        var additional = AdditionalBlock(additionalPrompt);
        var raw = sb.ToString();

        // 按份数平均分配正文预算，并用中间截断保留头尾。
        var budget = (int)(maxInputChars * 0.92);
        var per = Math.Max(3500, budget / Math.Max(1, items.Count));
        var user = TruncateEachResultBlock(raw, items, per) + additional;

        return new List<ChatMessage>
        {
            new() { Role = "system", Content = system },
            new() { Role = "user", Content = user }
        };
    }

    private static string TruncateEachResultBlock(string raw, IReadOnlyList<(ResultRecord Record, string Markdown)> items, int perItemBudget)
    {
        if (raw.Length <= perItemBudget * items.Count + 4000) return raw;
        var sb = new StringBuilder();
        sb.AppendLine("【参与对比的单篇分析结果】");
        sb.AppendLine("下列材料为各论文的单篇分析结果摘要（按 A/B/C… 编号）；过长内容已按输入预算做中间截断（保留开头与结尾）。请严格基于这些材料完成对比，保留其对原文位置的引用，不得补充材料之外的事实。");
        sb.AppendLine();
        for (var i = 0; i < items.Count; i++)
        {
            var label = ((char)('A' + i)).ToString();
            var rec = items[i].Record;
            sb.AppendLine($"=== 论文{label} ===");
            sb.AppendLine($"标题：{rec.Title}");
            sb.AppendLine($"论文：{string.Join("；", rec.PaperTitles)}");
            sb.AppendLine($"单篇分析模板：{rec.TemplateName ?? "自定义"}；分析模型：{rec.Model}；生成时间：{rec.CreatedAt:yyyy-MM-dd HH:mm}；输入字符数：{rec.InputChars}；分块数：{rec.ChunkCount}");
            sb.AppendLine("--- 内容开始 ---");
            sb.AppendLine(TextTruncate.TrimMiddle(items[i].Markdown.Trim(), perItemBudget));
            sb.AppendLine("--- 内容结束 ---");
            sb.AppendLine();
        }
        sb.AppendLine("【映射关系】");
        for (var i = 0; i < items.Count; i++)
        {
            var label = ((char)('A' + i)).ToString();
            sb.AppendLine($"- 论文{label} = 《{items[i].Record.DisplayTitle}》");
        }
        return sb.ToString();
    }
}

public static class TextTruncate
{
    public const string Marker = "\n…（中间内容因输入长度限制被截断；如需完整内容请增大“单次输入字符上限”或减少参与对比的论文数）…\n";

    public static string TrimMiddle(string? text, int maxChars)
    {
        text ??= "";
        if (maxChars <= 0) return "";
        if (text.Length <= maxChars) return text;
        if (maxChars <= Marker.Length + 80) return text[..Math.Min(text.Length, maxChars)];
        var keep = maxChars - Marker.Length;
        var head = (int)(keep * 0.68);
        var tail = keep - head;
        return text[..head] + Marker + text[^tail..];
    }
}
