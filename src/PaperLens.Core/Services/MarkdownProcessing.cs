using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PaperLens.Core.Services;

public sealed class MdListItem
{
    public int Level { get; set; }
    public bool Ordered { get; set; }
    public string Marker { get; set; } = "•";
    public string Text { get; set; } = "";
}

public sealed class MdBlock
{
    /// <summary>heading / paragraph / code / table / list / quote / rule</summary>
    public string Kind { get; set; } = "paragraph";
    public int Level { get; set; }
    public string Text { get; set; } = "";
    public string Language { get; set; } = "";
    public List<List<string>> Rows { get; set; } = new();
    public List<MdListItem> Items { get; set; } = new();
    public bool HasHeader { get; set; }
}

/// <summary>把 LLM 输出的 Markdown 解析为块结构，供 HTML 渲染与 Word 导出复用。</summary>
public static class MarkdownBlockParser
{
    private static readonly Regex HeadingRegex = new(@"^(#{1,6})\s+(.+?)\s*#*\s*$", RegexOptions.Compiled);
    private static readonly Regex RuleRegex = new(@"^\s{0,3}([-*_])(?:\s*\1){2,}\s*$", RegexOptions.Compiled);
    private static readonly Regex ListRegex = new(@"^(?<indent>[ \t]*)(?<marker>[-*+]|\d{1,3}[.)])\s+(?<text>.*)$", RegexOptions.Compiled);
    private static readonly Regex FenceRegex = new(@"^\s*(?<fence>```|~~~)\s*(?<lang>[^\s`]*)\s*$", RegexOptions.Compiled);
    private static readonly Regex TableDelimCell = new(@"^:?-{2,}:?$", RegexOptions.Compiled);

    public static List<MdBlock> Parse(string? markdown)
    {
        var blocks = new List<MdBlock>();
        if (string.IsNullOrWhiteSpace(markdown)) return blocks;
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var i = 0;
        var n = lines.Length;
        while (i < n)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (trimmed.Length == 0) { i++; continue; }

            // 1) 代码块
            var fm = FenceRegex.Match(line);
            if (fm.Success)
            {
                var fence = fm.Groups["fence"].Value;
                var lang = fm.Groups["lang"].Value;
                i++;
                var code = new List<string>();
                while (i < n && !lines[i].TrimStart().StartsWith(fence, StringComparison.Ordinal))
                {
                    code.Add(lines[i]);
                    i++;
                }
                if (i < n) i++; // 跳过结束围栏
                blocks.Add(new MdBlock { Kind = "code", Language = lang, Text = string.Join("\n", code).TrimEnd('\n') });
                continue;
            }

            // 2) 标题
            var hm = HeadingRegex.Match(line);
            if (hm.Success)
            {
                blocks.Add(new MdBlock { Kind = "heading", Level = hm.Groups[1].Value.Length, Text = hm.Groups[2].Value.Trim() });
                i++;
                continue;
            }

            // 3) 分隔线
            if (RuleRegex.IsMatch(line))
            {
                blocks.Add(new MdBlock { Kind = "rule" });
                i++;
                continue;
            }

            // 4) 表格（当前行含 | 且下一行是分隔行）
            if (line.Contains('|') && i + 1 < n && IsTableDelimiter(lines[i + 1]))
            {
                var header = SplitTableRow(line);
                var colCount = SplitTableRow(lines[i + 1]).Count;
                if (colCount < 2) colCount = header.Count;
                while (header.Count < colCount) header.Add("");
                if (header.Count > colCount) header = header.Take(colCount).ToList();
                var rows = new List<List<string>> { header };
                i += 2;
                while (i < n)
                {
                    var rowLine = lines[i];
                    if (rowLine.Trim().Length == 0 || !rowLine.Contains('|')) break;
                    if (HeadingRegex.IsMatch(rowLine) || ListRegex.IsMatch(rowLine) || rowLine.TrimStart().StartsWith('>')) break;
                    var cells = SplitTableRow(rowLine);
                    while (cells.Count < colCount) cells.Add("");
                    if (cells.Count > colCount) cells = cells.Take(colCount).ToList();
                    rows.Add(cells);
                    i++;
                }
                blocks.Add(new MdBlock { Kind = "table", Rows = rows, HasHeader = true });
                continue;
            }

            // 5) 引用块
            if (trimmed.StartsWith('>'))
            {
                var quoteLines = new List<string>();
                while (i < n)
                {
                    var ql = lines[i];
                    if (ql.TrimStart().StartsWith('>'))
                    {
                        quoteLines.Add(Regex.Replace(ql.TrimStart(), @"^>\s?", ""));
                        i++;
                    }
                    else if (ql.Trim().Length == 0) { break; }
                    else break;
                }
                blocks.Add(new MdBlock { Kind = "quote", Text = JoinSmart(quoteLines) });
                continue;
            }

            // 6) 列表
            if (ListRegex.IsMatch(line))
            {
                var items = new List<MdListItem>();
                while (i < n)
                {
                    var cur = lines[i];
                    var lm = ListRegex.Match(cur);
                    if (lm.Success)
                    {
                        var indent = lm.Groups["indent"].Value.Replace("\t", "    ").Length;
                        var markerRaw = lm.Groups["marker"].Value;
                        var ordered = char.IsDigit(markerRaw[0]);
                        var marker = ordered ? markerRaw.TrimEnd(')', '.') + ". " : "• ";
                        var text = lm.Groups["text"].Value.Trim();
                        var level = Math.Clamp(indent / 2, 0, 3);
                        items.Add(new MdListItem { Level = level, Ordered = ordered, Marker = marker, Text = text });
                        i++;
                        continue;
                    }
                    if (cur.Trim().Length == 0) break;
                    if (cur.Length > 0 && (cur[0] == ' ' || cur[0] == '\t') && items.Count > 0 && !HeadingRegex.IsMatch(cur.Trim()) && !cur.TrimStart().StartsWith('|'))
                    {
                        items[^1].Text = JoinSmart(new[] { items[^1].Text, cur.Trim() });
                        i++;
                        continue;
                    }
                    break;
                }
                blocks.Add(new MdBlock { Kind = "list", Items = items });
                continue;
            }

            // 7) 段落：累积到空行或下一个块起始
            var para = new List<string>();
            while (i < n)
            {
                var cur = lines[i];
                if (cur.Trim().Length == 0) break;
                if (para.Count > 0 && IsBlockStart(lines, i)) break;
                para.Add(cur.Trim());
                i++;
            }
            if (para.Count == 0) { i++; continue; }
            blocks.Add(new MdBlock { Kind = "paragraph", Text = JoinSmart(para) });
        }
        return blocks;
    }

    private static bool IsBlockStart(string[] lines, int i)
    {
        var line = lines[i];
        var t = line.Trim();
        if (t.StartsWith("```", StringComparison.Ordinal) || t.StartsWith("~~~", StringComparison.Ordinal)) return true;
        if (HeadingRegex.IsMatch(line) || RuleRegex.IsMatch(line)) return true;
        if (t.StartsWith('>')) return true;
        if (ListRegex.IsMatch(line)) return true;
        if (line.Contains('|') && i + 1 < lines.Length && IsTableDelimiter(lines[i + 1])) return true;
        return false;
    }

    private static bool IsTableDelimiter(string line)
    {
        var t = line.Trim();
        if (!t.Contains('|')) return false;
        t = t.Trim('|');
        var cells = t.Split('|');
        return cells.Length >= 2 && cells.All(c => TableDelimCell.IsMatch(c.Trim()));
    }

    public static List<string> SplitTableRow(string line)
    {
        var t = line.Trim();
        if (t.StartsWith('|')) t = t[1..];
        if (t.EndsWith('|') && !t.EndsWith("\\|", StringComparison.Ordinal)) t = t[..^1];
        var cells = new List<string>();
        var sb = new StringBuilder();
        for (var i = 0; i < t.Length; i++)
        {
            var c = t[i];
            if (c == '\\' && i + 1 < t.Length && t[i + 1] == '|') { sb.Append('|'); i++; continue; }
            if (c == '|') { cells.Add(sb.ToString().Trim()); sb.Clear(); continue; }
            sb.Append(c);
        }
        cells.Add(sb.ToString().Trim());
        return cells;
    }

    public static string JoinSmart(IEnumerable<string> lines)
    {
        var sb = new StringBuilder();
        foreach (var raw in lines)
        {
            var line = (raw ?? "").Trim();
            if (line.Length == 0) continue;
            if (sb.Length == 0) { sb.Append(line); continue; }
            var prev = sb[^1];
            var next = line[0];
            var prevCjk = prev >= 0x2E80;
            var nextCjk = next >= 0x2E80;
            if (prevCjk || nextCjk) sb.Append(line);
            else sb.Append(' ').Append(line);
        }
        return sb.ToString();
    }
}

public sealed class InlineToken
{
    public string Text { get; set; } = "";
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Code { get; set; }
    public string? Url { get; set; }
}

public static class InlineParser
{
    public static List<InlineToken> Parse(string? text)
    {
        var input = text ?? "";
        var tokens = new List<InlineToken>();
        ParseRecursive(input, 0, input.Length, false, false, false, null, tokens, 0);
        if (tokens.Count == 0) tokens.Add(new InlineToken { Text = input });
        return tokens;
    }

    private static void ParseRecursive(string s, int start, int end, bool bold, bool italic, bool code, string? url, List<InlineToken> output, int depth)
    {
        if (start >= end) return;
        if (depth > 6)
        {
            output.Add(new InlineToken { Text = s[start..end], Bold = bold, Italic = italic, Code = code, Url = url });
            return;
        }

        var buf = new StringBuilder();
        var i = start;
        void Flush()
        {
            if (buf.Length == 0) return;
            output.Add(new InlineToken { Text = buf.ToString(), Bold = bold, Italic = italic, Code = code, Url = url });
            buf.Clear();
        }

        while (i < end)
        {
            var c = s[i];

            if (c == '\\' && i + 1 < end && IsPunctuation(s[i + 1]))
            {
                buf.Append(s[i + 1]);
                i += 2;
                continue;
            }

            if (c == '`')
            {
                var tickLen = 1;
                while (i + tickLen < end && s[i + tickLen] == '`') tickLen++;
                var close = new string('`', tickLen);
                var closeIdx = s.IndexOf(close, i + tickLen, end - (i + tickLen), StringComparison.Ordinal);
                if (closeIdx > i)
                {
                    Flush();
                    var inner = s.Substring(i + tickLen, closeIdx - (i + tickLen));
                    if (inner.Length >= 2 && inner.StartsWith(' ') && inner.EndsWith(' ') && inner.Trim().Length > 0)
                        inner = inner.Trim();
                    output.Add(new InlineToken { Text = inner, Bold = bold, Italic = italic, Code = true, Url = url });
                    i = closeIdx + tickLen;
                    continue;
                }
            }

            if (c is '*' or '_')
            {
                var isDouble = i + 1 < end && s[i + 1] == c;
                if (isDouble)
                {
                    var marker = new string(c, 2);
                    var closeIdx = s.IndexOf(marker, i + 2, end - (i + 2), StringComparison.Ordinal);
                    if (closeIdx > i + 2)
                    {
                        Flush();
                        ParseRecursive(s, i + 2, closeIdx, true, italic, code, url, output, depth + 1);
                        i = closeIdx + 2;
                        continue;
                    }
                }
                else
                {
                    if (c == '_' && i > 0 && char.IsLetterOrDigit(s[i - 1]))
                    {
                        buf.Append(c);
                        i++;
                        continue;
                    }
                    var closeIdx = FindSingleMarker(s, i + 1, end, c);
                    if (closeIdx > i + 1 && !char.IsWhiteSpace(s[i + 1]))
                    {
                        Flush();
                        ParseRecursive(s, i + 1, closeIdx, bold, true, code, url, output, depth + 1);
                        i = closeIdx + 1;
                        continue;
                    }
                }
            }

            if (c == '!' && i + 1 < end && s[i + 1] == '[')
            {
                var closeBracket = s.IndexOf(']', i + 2, end - (i + 2));
                if (closeBracket > 0 && closeBracket + 1 < end && s[closeBracket + 1] == '(')
                {
                    var closeParen = s.IndexOf(')', closeBracket + 2, end - (closeBracket + 2));
                    if (closeParen > 0)
                    {
                        Flush();
                        var alt = s.Substring(i + 2, closeBracket - (i + 2));
                        output.Add(new InlineToken { Text = $"[图片：{alt}]", Bold = bold, Italic = italic, Url = url });
                        i = closeParen + 1;
                        continue;
                    }
                }
            }

            if (c == '[')
            {
                var closeBracket = s.IndexOf("](", i + 1, end - (i + 1), StringComparison.Ordinal);
                if (closeBracket > i)
                {
                    var closeParen = s.IndexOf(')', closeBracket + 2, end - (closeBracket + 2));
                    if (closeParen > closeBracket + 1)
                    {
                        var label = s.Substring(i + 1, closeBracket - (i + 1));
                        var target = s.Substring(closeBracket + 2, closeParen - (closeBracket + 2)).Trim();
                        var safe = target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                            ? target : null;
                        Flush();
                        if (label.Length > 0) ParseRecursive(label, 0, label.Length, bold, italic, code, safe, output, depth + 1);
                        if (label.Length == 0 && safe is not null)
                            output.Add(new InlineToken { Text = safe, Url = safe, Bold = bold, Italic = italic });
                        if (safe is null && label.Length > 0 && !target.StartsWith('#'))
                        {
                            // 非 http(s) 链接保留文本，不生成超链接。
                        }
                        i = closeParen + 1;
                        continue;
                    }
                }
            }

            if (c == '<' && i + 1 < end)
            {
                var gt = s.IndexOf('>', i + 1, end - (i + 1));
                if (gt > i && gt - i < 300)
                {
                    var inner = s.Substring(i + 1, gt - i - 1);
                    if (inner.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || inner.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        Flush();
                        output.Add(new InlineToken { Text = inner, Url = inner, Bold = bold, Italic = italic });
                        i = gt + 1;
                        continue;
                    }
                }
            }

            buf.Append(c);
            i++;
        }
        Flush();
    }

    private static int FindSingleMarker(string s, int start, int end, char marker)
    {
        for (var j = start; j < end; j++)
        {
            if (s[j] != marker) continue;
            if (marker == '*' && j + 1 < end && s[j + 1] == '*') { j++; continue; }
            if (marker == '_' && j + 1 < end && s[j + 1] == '_') { j++; continue; }
            if (marker == '_' && j > 0 && char.IsLetterOrDigit(s[j - 1])) continue;
            return j;
        }
        return -1;
    }

    private static bool IsPunctuation(char c) => "\\`*_{}[]()#+-.!|>~".IndexOf(c) >= 0;
}

public static class MarkdownHtmlRenderer
{
    public static string RenderBody(string? markdown)
    {
        var blocks = MarkdownBlockParser.Parse(markdown);
        var sb = new StringBuilder();
        foreach (var block in blocks) RenderBlock(sb, block);
        return sb.ToString();
    }

    private static void RenderBlock(StringBuilder sb, MdBlock block)
    {
        switch (block.Kind)
        {
            case "heading":
            {
                var lv = Math.Clamp(block.Level, 1, 6);
                sb.Append($"<h{lv}>").Append(RenderInline(block.Text)).Append($"</h{lv}>\n");
                break;
            }
            case "paragraph":
                sb.Append("<p>").Append(RenderInline(block.Text)).Append("</p>\n");
                break;
            case "code":
            {
                var lang = (block.Language ?? "").Trim();
                var isMermaid = lang.Equals("mermaid", StringComparison.OrdinalIgnoreCase);
                if (isMermaid)
                    sb.Append("<div class=\"diagram-note\">模型架构图（Mermaid 源码；可在支持 Mermaid 的 Markdown 编辑器中渲染）</div>\n");
                sb.Append("<pre class=\"").Append(isMermaid ? "mermaid" : "code-block").Append("\"><code");
                if (lang.Length > 0) sb.Append(" class=\"language-").Append(WebUtility.HtmlEncode(lang)).Append('"');
                sb.Append('>').Append(WebUtility.HtmlEncode(block.Text)).Append("</code></pre>\n");
                break;
            }
            case "table":
            {
                sb.Append("<div class=\"table-wrap\"><table>\n");
                for (var r = 0; r < block.Rows.Count; r++)
                {
                    var row = block.Rows[r];
                    if (r == 0 && block.HasHeader)
                    {
                        sb.Append("<thead><tr>");
                        foreach (var c in row) sb.Append("<th>").Append(RenderInline(c)).Append("</th>");
                        sb.Append("</tr></thead>\n<tbody>\n");
                    }
                    else
                    {
                        if (r == 0) sb.Append("<tbody>\n"); // 没有表头时主体从第一行开始
                        sb.Append("<tr>");
                        foreach (var c in row) sb.Append("<td>").Append(RenderInline(c)).Append("</td>");
                        sb.Append("</tr>\n");
                    }
                }
                if (block.Rows.Count > 0) sb.Append("</tbody></table></div>\n");
                break;
            }
            case "list":
            {
                sb.Append("<div class=\"md-list\">\n");
                foreach (var item in block.Items)
                {
                    var indent = Math.Clamp(item.Level, 0, 3) * 22;
                    sb.Append("<div class=\"md-li\" style=\"margin-left:").Append(indent).Append("px\"><span class=\"md-marker\">")
                      .Append(WebUtility.HtmlEncode(item.Marker)).Append("</span><span>")
                      .Append(RenderInline(item.Text)).Append("</span></div>\n");
                }
                sb.Append("</div>\n");
                break;
            }
            case "quote":
                sb.Append("<blockquote><p>").Append(RenderInline(block.Text)).Append("</p></blockquote>\n");
                break;
            case "rule":
                sb.Append("<hr/>\n");
                break;
            default:
                if (!string.IsNullOrWhiteSpace(block.Text))
                    sb.Append("<p>").Append(RenderInline(block.Text)).Append("</p>\n");
                break;
        }
    }

    public static string RenderInline(string? text)
    {
        var tokens = InlineParser.Parse(text);
        var sb = new StringBuilder();
        foreach (var t in tokens)
        {
            var body = WebUtility.HtmlEncode(t.Text);
            if (t.Code) body = "<code>" + body + "</code>";
            if (t.Italic) body = "<em>" + body + "</em>";
            if (t.Bold) body = "<strong>" + body + "</strong>";
            if (!string.IsNullOrEmpty(t.Url))
                body = $"<a href=\"{WebUtility.HtmlEncode(t.Url)}\" target=\"_blank\" rel=\"noopener noreferrer\">{body}</a>";
            sb.Append(body);
        }
        return sb.ToString();
    }
}
