using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PaperLens.Core.Models;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace PaperLens.Core.Services;

public sealed class PaperImportException : Exception
{
    public PaperImportException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>论文文件解析：PDF(PdfPig) / DOCX(OpenXML zip) / TXT / MD，抽取正文、章节结构与元数据。</summary>
public static class PaperParser
{
    static PaperParser()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static readonly string[] SupportedExtensions = { ".pdf", ".docx", ".txt", ".md" };

    public static PaperRecord ParseFile(string path, string originalFileName, string id)
    {
        var ext = Path.GetExtension(originalFileName).ToLowerInvariant();
        var record = new PaperRecord
        {
            Id = id,
            OriginalFileName = originalFileName,
            FileType = ext.TrimStart('.').ToUpperInvariant(),
            StoredFileName = Path.GetFileName(path),
            FileSizeBytes = new FileInfo(path).Length,
            ImportedAt = DateTime.Now
        };
        switch (ext)
        {
            case ".pdf": ParsePdf(path, record); break;
            case ".docx": ParseDocx(path, record); break;
            case ".txt": ParsePlainText(path, record, markdown: false); break;
            case ".md": ParsePlainText(path, record, markdown: true); break;
            default: throw new PaperImportException($"不支持的文件类型：{ext}（支持 PDF、DOCX、TXT、MD）。");
        }

        record.CharCount = record.FullText.Length;
        record.WordCount = TextStats.CountWords(record.FullText);
        if (record.Sections.Count == 0)
            record.Sections.Add(new PaperSection { Heading = "全文", Level = 1, Text = record.FullText });
        if (string.IsNullOrWhiteSpace(record.Title)) record.Title = Path.GetFileNameWithoutExtension(originalFileName);
        return record;
    }

    // --------------------------------------------------------------------- PDF

    private static void ParsePdf(string path, PaperRecord record)
    {
        var notes = new List<string> { "PDF 文本由 PdfPig 0.1.8 按阅读顺序提取" };
        var lines = new List<string>();
        var pagesWithText = 0;
        var emptyPages = 0;
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(path);
        }
        catch (Exception ex)
        {
            throw new PaperImportException("无法打开 PDF：" + FriendlyPdfError(ex), ex);
        }

        using (document)
        {
            try
            {
                record.PageCount = document.NumberOfPages;
            }
            catch
            {
                record.PageCount = 0;
            }

            string? pdfTitle = null, pdfAuthor = null;
            try { pdfTitle = document.Information?.Title; } catch { /* ignore */ }
            try { pdfAuthor = document.Information?.Author; } catch { /* ignore */ }

            for (var i = 1; i <= document.NumberOfPages; i++)
            {
                string pageText;
                try
                {
                    var page = document.GetPage(i);
                    pageText = SafeExtractPageText(page);
                }
                catch (Exception ex)
                {
                    notes.Add($"第 {i} 页提取失败：{ex.Message}");
                    emptyPages++;
                    continue;
                }

                var pageLines = CleanPdfLines(pageText);
                if (pageLines.Count == 0) { emptyPages++; continue; }
                pagesWithText++;
                lines.AddRange(pageLines);
            }

            if (record.PageCount == 0) record.PageCount = pagesWithText + emptyPages;
            if (pagesWithText == 0)
                throw new PaperImportException("该 PDF 中没有提取到可选择的文本，可能是扫描件/纯图片 PDF。请先进行 OCR 转换为可搜索 PDF 或 TXT 后再导入。");
            if (emptyPages > 0) notes.Add($"有 {emptyPages} 页未提取到文本（可能为图片页）");

            // 移除明显的重复页眉页脚数字孤行
            lines = RemoveIsolatedPageNumbers(lines);

            var firstPageLines = lines.Take(Math.Min(lines.Count, 120)).ToList();
            var meta = ExtractMetadata(lines, firstPageLines, pdfTitle, pdfAuthor, record.OriginalFileName, notes);
            record.Title = meta.Title;
            record.Authors = meta.Authors;
            record.Abstract = meta.Abstract;
            record.Year = meta.Year;
            record.Doi = meta.Doi;
            record.ArxivId = meta.ArxivId;

            record.Sections = SectionSplitter.SplitLines(lines, markdown: false);
            record.FullText = string.Join("\n", lines).Trim();
            if (record.Sections.Count == 0)
                record.Sections.Add(new PaperSection { Heading = "全文", Level = 1, Text = record.FullText });
            else
            {
                var covered = record.Sections.Sum(s => s.Text.Length);
                if (covered < record.FullText.Length * 0.5)
                    notes.Add("章节切分覆盖率偏低，正文仍完整保留");
            }
        }
        record.ParserNotes = string.Join("；", notes.Distinct());
    }

    private static string SafeExtractPageText(Page page)
    {
        try
        {
            return ContentOrderTextExtractor.GetText(page) ?? "";
        }
        catch
        {
            try { return page.Text ?? ""; } catch { return ""; }
        }
    }

    private static string FriendlyPdfError(Exception ex)
    {
        var msg = ex.Message ?? "";
        if (msg.Contains("password", StringComparison.OrdinalIgnoreCase) || msg.Contains("encrypt", StringComparison.OrdinalIgnoreCase))
            return "PDF 受密码保护或已加密，请先解除限制后再导入。";
        if (msg.Contains("header", StringComparison.OrdinalIgnoreCase) || msg.Contains("find", StringComparison.OrdinalIgnoreCase))
            return "文件不是有效的 PDF 或已损坏。";
        return string.IsNullOrWhiteSpace(ex.Message) ? "PDF 解析失败。" : ex.Message;
    }

    private static List<string> CleanPdfLines(string raw)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return result;
        var split = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var rawLine in split)
        {
            var line = rawLine.Replace("\t", " ").Trim();
            if (line.Length == 0) continue;
            // 折叠行内多余空格（保留拉丁词间单空格；中文字符间空格稍后去除）
            line = Regex.Replace(line, @"[ ]{2,}", " ");
            line = Regex.Replace(line, @"(?<=[\u4e00-\u9fff，。；：、！？）】》])\s+(?=[\u4e00-\u9fff，。；：、！？（【《])", "");
            line = Regex.Replace(line, @"\s+(?=[，。；：、！？）】》])", "");
            if (line.Length == 0) continue;

            // 连字符断行合并（英文）
            if (result.Count > 0)
            {
                var prev = result[^1];
                if (prev.EndsWith('-') && prev.Length > 1 && char.IsLower(line[0]) && !char.IsLetterOrDigit(prev[^2]))
                {
                    result[^1] = prev[..^1] + line;
                    continue;
                }
            }
            result.Add(line);
        }
        return result;
    }

    private static List<string> RemoveIsolatedPageNumbers(List<string> lines)
    {
        // 只移除完全由 1-3 位数字组成、且前后为结构性文本的孤立行（页脚/页眉页码）。
        var result = new List<string>(lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            var t = lines[i].Trim();
            if (t.Length is >= 1 and <= 3 && t.All(char.IsDigit))
            {
                var prevIsHeadingOrEmpty = i == 0 || lines[i - 1].Trim().Length == 0 || SectionSplitter.TryDetectHeading(lines[i - 1].Trim(), out _, out _);
                var nextLooksNormal = i + 1 < lines.Count && lines[i + 1].Trim().Length > 20;
                if (prevIsHeadingOrEmpty && nextLooksNormal) continue;
            }
            result.Add(lines[i]);
        }
        return result;
    }

    // -------------------------------------------------------------------- DOCX

    private static void ParseDocx(string path, PaperRecord record)
    {
        var notes = new List<string> { "DOCX 由 OpenXML document.xml 解析" };
        XDocument doc;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry("word/document.xml");
            if (entry is null) throw new PaperImportException("DOCX 文件结构不完整：缺少 word/document.xml。");
            using var stream = entry.Open();
            doc = XDocument.Load(stream);
        }
        catch (PaperImportException) { throw; }
        catch (Exception ex)
        {
            throw new PaperImportException("无法打开 DOCX 文件（可能已损坏或不是有效的 .docx）。" + ex.Message, ex);
        }

        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var body = doc.Root?.Element(w + "body");
        if (body is null) throw new PaperImportException("DOCX 正文为空。");

        var paragraphs = new List<(string Text, int? HeadingLevel)>();
        foreach (var node in body.Elements())
        {
            if (node.Name == w + "p")
            {
                var text = ExtractParagraphText(node, w);
                if (string.IsNullOrWhiteSpace(text)) continue;
                var level = DetectDocxHeadingLevel(node, w);
                foreach (var subLine in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var t = subLine.Trim();
                    if (t.Length > 0) paragraphs.Add((t, level));
                }
            }
            else if (node.Name == w + "tbl")
            {
                foreach (var tr in node.Elements(w + "tr"))
                {
                    var cells = new List<string>();
                    foreach (var tc in tr.Elements(w + "tc"))
                    {
                        var cellText = string.Join(" ", tc.Elements(w + "p").Select(p => ExtractParagraphText(p, w).Replace("\n", " ").Trim()).Where(s => s.Length > 0));
                        cells.Add(cellText);
                    }
                    if (cells.Count > 0)
                    {
                        var row = "| " + string.Join(" | ", cells) + " |";
                        if (!row.Replace("|", "").Trim().Equals("")) paragraphs.Add((row, null));
                    }
                }
            }
        }

        if (paragraphs.Count == 0) throw new PaperImportException("DOCX 中没有可提取的文本内容。");

        // core.xml 元数据
        string? coreTitle = null, coreAuthor = null, createdDate = null;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var coreEntry = zip.GetEntry("docProps/core.xml");
            if (coreEntry is not null)
            {
                using var s = coreEntry.Open();
                var core = XDocument.Load(s);
                XNamespace dc = "http://purl.org/dc/elements/1.1/";
                XNamespace cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
                XNamespace dcterms = "http://purl.org/dc/terms/";
                coreTitle = core.Root?.Element(dc + "title")?.Value;
                coreAuthor = core.Root?.Element(dc + "creator")?.Value;
                createdDate = core.Root?.Element(dcterms + "created")?.Value;
            }
        }
        catch { /* 元数据缺失不影响正文解析 */ }

        var lines = paragraphs.Select(p => p.Text).ToList();
        var styledTitle = paragraphs.FirstOrDefault(p => p.HeadingLevel == 0).Text; // Title 样式用 0 表示
        var abstractText = ExtractAbstractFromParagraphs(paragraphs);
        var title = IsMeaningfulTitle(coreTitle) ? coreTitle!.Trim() : (IsMeaningfulTitle(styledTitle) ? styledTitle.Trim() : FindTitleFromLines(lines));
        title = CleanTitle(title);
        record.Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(record.OriginalFileName) : title;

        var authors = SplitAuthors(coreAuthor);
        if (authors.Count == 0)
        {
            var idx = lines.FindIndex(l => CleanTitle(l).Equals(record.Title, StringComparison.OrdinalIgnoreCase));
            // 跳过标题行本身，只从后续行识别作者，避免把标题误当作作者。
            authors = ExtractAuthorsFromLines(lines, idx < 0 ? 0 : idx + 1, Math.Max(0, idx) + 8);
        }
        record.Authors = authors;

        record.Abstract = abstractText ?? ExtractAbstractFromLines(lines);
        var allText = string.Join("\n", lines);
        record.Doi = FindDoi(allText);
        record.ArxivId = FindArxivId(allText);
        record.Year = ExtractYear(lines, createdDate, record.OriginalFileName);
        record.PageCount = 0; // DOCX 无固定页数；显示为 0 页
        record.Sections = BuildSectionsFromParagraphs(paragraphs);
        record.FullText = allText.Trim();
        record.ParserNotes = string.Join("；", notes);
    }

    private static string ExtractParagraphText(XElement p, XNamespace w)
    {
        var sb = new StringBuilder();
        foreach (var node in p.Descendants())
        {
            if (node.Name == w + "t") sb.Append(node.Value);
            else if (node.Name == w + "tab") sb.Append(' ');
            else if (node.Name == w + "br" || node.Name == w + "cr") sb.Append('\n');
        }
        return sb.ToString().Trim();
    }

    /// <summary>返回 null=正文，0=Title 样式，1..6=标题级别。</summary>
    private static int? DetectDocxHeadingLevel(XElement p, XNamespace w)
    {
        var pPr = p.Element(w + "pPr");
        if (pPr is null) return null;

        var outline = pPr.Element(w + "outlineLvl")?.Attribute(w + "val")?.Value;
        var style = pPr.Element(w + "pStyle")?.Attribute(w + "val")?.Value ?? "";
        var normalized = style.Trim();

        if (normalized.Equals("Title", StringComparison.OrdinalIgnoreCase) || normalized == "标题") return 0;
        var m = Regex.Match(normalized, @"^(?:heading|标题)\s*([1-6])$", RegexOptions.IgnoreCase);
        if (m.Success) return int.Parse(m.Groups[1].Value);
        if (Regex.IsMatch(normalized, "^[1-6]$"))
        {
            if (int.TryParse(outline, out var ol) && ol <= 5) return int.Parse(normalized);
        }
        if (int.TryParse(outline, out var ol2) && ol2 is >= 0 and <= 5) return ol2 + 1;
        return null;
    }

    private static string? ExtractAbstractFromParagraphs(List<(string Text, int? HeadingLevel)> paragraphs)
    {
        for (var i = 0; i < paragraphs.Count; i++)
        {
            var match = Regex.Match(paragraphs[i].Text, @"^\s*(abstract|摘要)\s*[:：.—–-]?\s*(?<rest>.*)$", RegexOptions.IgnoreCase);
            if (!match.Success) continue;
            var sb = new StringBuilder();
            var rest = match.Groups["rest"].Value.Trim();
            if (rest.Length > 30) sb.Append(rest);
            for (var j = i + 1; j < paragraphs.Count && j < i + 12; j++)
            {
                var t = paragraphs[j].Text.Trim();
                if (t.Length == 0) continue;
                if (paragraphs[j].HeadingLevel is >= 1) break;
                if (Regex.IsMatch(t, @"^(index terms|keywords?|关键词)\b", RegexOptions.IgnoreCase)) break;
                if (SectionSplitter.TryDetectHeading(t, out _, out _)) break;
                sb.Append(' ').Append(t);
                if (sb.Length > 2200) break;
            }
            var text = sb.ToString().Trim();
            if (text.Length >= 40) return TextTruncate.TrimMiddle(text, 2000);
        }
        return null;
    }

    private static List<PaperSection> BuildSectionsFromParagraphs(List<(string Text, int? HeadingLevel)> paragraphs)
    {
        var sections = new List<PaperSection>();
        var front = new StringBuilder();
        var currentHeading = "";
        var currentLevel = 1;
        var current = new StringBuilder();
        var hasAnyHeading = false;

        void FlushCurrent()
        {
            if (currentHeading.Length == 0) return;
            var text = current.ToString().Trim();
            if (text.Length > 0)
                sections.Add(new PaperSection { Heading = currentHeading, Level = currentLevel, Text = text });
            current.Clear();
        }
        void FlushFront()
        {
            var text = front.ToString().Trim();
            if (text.Length > 0)
                sections.Add(new PaperSection { Heading = "前置内容（标题/摘要/作者）", Level = 0, Text = text });
            front.Clear();
        }

        foreach (var para in paragraphs)
        {
            if (para.HeadingLevel is >= 1 and <= 6)
            {
                if (front.Length > 0) FlushFront();
                FlushCurrent();
                hasAnyHeading = true;
                currentHeading = para.Text.Trim();
                currentLevel = para.HeadingLevel.Value;
            }
            else if (currentHeading.Length == 0)
            {
                front.AppendLine(para.Text);
            }
            else
            {
                current.AppendLine(para.Text);
            }
        }
        FlushCurrent();
        FlushFront();

        if (!hasAnyHeading)
        {
            // 样式未标标题：退回正则行切分。
            var lines = paragraphs.Select(p => p.Text).ToList();
            var regexSections = SectionSplitter.SplitLines(lines, markdown: false);
            return regexSections.Count > 0 ? regexSections : new List<PaperSection> { new() { Heading = "全文", Level = 1, Text = string.Join("\n", lines) } };
        }
        return sections;
    }

    // -------------------------------------------------------------- TXT / MD

    private static void ParsePlainText(string path, PaperRecord record, bool markdown)
    {
        string text;
        try
        {
            text = ReadTextAutoEncoding(path);
        }
        catch (Exception ex)
        {
            throw new PaperImportException("无法读取文本文件（请确认编码为 UTF-8 / GB18030）。" + ex.Message, ex);
        }
        if (string.IsNullOrWhiteSpace(text)) throw new PaperImportException("文件内容为空。");

        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var notes = new List<string> { markdown ? "Markdown 文本解析" : "纯文本解析（编码自动识别）" };

        string? fmTitle = null, fmAuthors = null, fmYear = null, fmArxiv = null, fmDoi = null;
        if (markdown && text.TrimStart().StartsWith("---", StringComparison.Ordinal))
        {
            var first = text.IndexOf('\n');
            if (first > 0)
            {
                var end = text.IndexOf("\n---", first, StringComparison.Ordinal);
                if (end > first)
                {
                    var fm = text.Substring(first + 1, end - first - 1);
                    foreach (var line in fm.Split('\n'))
                    {
                        var idx = line.IndexOf(':');
                        if (idx <= 0) continue;
                        var k = line[..idx].Trim().ToLowerInvariant();
                        var v = line[(idx + 1)..].Trim().Trim('"', '\'');
                        if (v.Length == 0) continue;
                        switch (k)
                        {
                            case "title": fmTitle = v; break;
                            case "author":
                            case "authors": fmAuthors = v; break;
                            case "year":
                            case "date": fmYear = v; break;
                            case "arxiv":
                            case "arxiv_id":
                            case "arxiv-id": fmArxiv = v.Replace("arXiv:", "", StringComparison.OrdinalIgnoreCase).Trim(); break;
                            case "doi": fmDoi = v; break;
                        }
                    }
                    text = text[(end + 4)..].TrimStart('\n', '-');
                }
            }
        }

        var lines = text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0) throw new PaperImportException("文件内容为空。");

        var markdownHeadings = new List<(int Index, int Level, string Heading)>();
        if (markdown)
        {
            for (var i = 0; i < lines.Count; i++)
            {
                var m = Regex.Match(lines[i], @"^(#{1,6})\s+(.+?)\s*#*\s*$");
                if (m.Success) markdownHeadings.Add((i, m.Groups[1].Value.Length, m.Groups[2].Value.Trim()));
            }
        }

        string? titleFromH1 = null;
        if (markdown && markdownHeadings.Count > 0 && markdownHeadings[0].Level == 1)
            titleFromH1 = markdownHeadings[0].Heading;

        var title = fmTitle ?? titleFromH1 ?? FindTitleFromLines(lines);
        record.Title = CleanTitle(title);
        if (string.IsNullOrWhiteSpace(record.Title)) record.Title = Path.GetFileNameWithoutExtension(record.OriginalFileName);

        var authors = SplitAuthors(fmAuthors);
        if (authors.Count == 0)
        {
            var titleIdx = lines.FindIndex(l => l.Replace("#", "").Trim().Equals(record.Title, StringComparison.OrdinalIgnoreCase));
            authors = ExtractAuthorsFromLines(lines, titleIdx < 0 ? 0 : titleIdx, (titleIdx < 0 ? 0 : titleIdx) + 6);
        }
        record.Authors = authors;

        var abstractText = ExtractAbstractFromLines(lines);
        if (!string.IsNullOrWhiteSpace(abstractText))
            record.Abstract = abstractText;
        else if (markdown)
            record.Abstract = ExtractAbstractFromMarkdownSections(lines);

        record.Doi = fmDoi ?? FindDoi(text);
        record.ArxivId = fmArxiv ?? FindArxivId(text);
        record.Year = ExtractYear(lines, fmYear, record.OriginalFileName);
        record.PageCount = 0;

        if (markdown)
        {
            record.Sections = SectionSplitter.SplitLines(lines, markdown: true);
        }
        else
        {
            // 纯文本：去掉常见 Markdown 标记后按标题行切分。
            record.Sections = SectionSplitter.SplitLines(lines, markdown: false);
        }
        record.FullText = string.Join("\n", lines).Trim();
        if (record.Sections.Count == 0)
            record.Sections.Add(new PaperSection { Heading = "全文", Level = 1, Text = record.FullText });
        record.ParserNotes = string.Join("；", notes);
    }

    private static string ReadTextAutoEncoding(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding("GB18030").GetString(bytes);
        }
    }

    private static string? ExtractAbstractFromMarkdownSections(List<string> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var m = Regex.Match(lines[i], @"^(#{1,6})\s*(abstract|摘要)\s*$", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var level = m.Groups[1].Value.Length;
            var sb = new StringBuilder();
            for (var j = i + 1; j < lines.Count; j++)
            {
                var hm = Regex.Match(lines[j], @"^(#{1,6})\s+");
                if (hm.Success && hm.Groups[1].Value.Length <= level) break;
                sb.AppendLine(lines[j]);
                if (sb.Length > 2200) break;
            }
            var text = sb.ToString().Trim();
            if (text.Length >= 30) return TextTruncate.TrimMiddle(text, 2000);
        }
        return null;
    }

    // -------------------------------------------------------------- 元数据工具

    private readonly record struct Metadata(string Title, List<string> Authors, string? Abstract, string? Year, string? Doi, string? ArxivId);

    private static Metadata ExtractMetadata(List<string> lines, List<string> firstPageLines, string? pdfTitle, string? pdfAuthor, string fileName, List<string> notes)
    {
        var title = IsMeaningfulTitle(pdfTitle) ? CleanTitle(pdfTitle!) : CleanTitle(FindTitleFromLines(firstPageLines));
        if (string.IsNullOrWhiteSpace(title)) title = Path.GetFileNameWithoutExtension(fileName);

        var linesList = firstPageLines;
        var titleIdx = linesList.FindIndex(l => CleanTitle(l).Equals(title, StringComparison.OrdinalIgnoreCase));
        var authors = ExtractAuthorsFromLines(linesList, titleIdx + 1, (titleIdx < 0 ? 0 : titleIdx) + 10);
        if (authors.Count == 0) authors = SplitAuthors(pdfAuthor);
        if (authors.Count == 0) notes.Add("未能可靠识别作者列表");

        var abstractText = ExtractAbstractFromLines(lines) ?? ExtractAbstractFromLines(linesList);
        var doi = FindDoi(string.Join("\n", linesList.Take(80)));
        var arxiv = FindArxivId(string.Join("\n", linesList.Take(60)));
        var year = ExtractYear(linesList, null, fileName);
        return new Metadata(title, authors, abstractText, year, doi, arxiv);
    }

    private static bool IsMeaningfulTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        var t = title.Trim();
        if (t.Length is < 6 or > 300) return false;
        var lower = t.ToLowerInvariant();
        foreach (var bad in new[] { "untitled", "microsoft word", ".doc", ".pdf", "manuscript", "unknown", "template", "normal.dot", "paper title", "running head", "draft" })
            if (lower.Contains(bad)) return false;
        if (!t.Any(char.IsLetter)) return false;
        return true;
    }

    private static string CleanTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        var t = Regex.Replace(title, @"\s+", " ").Trim();
        t = t.Trim('|', '-', '_', ' ');
        return t;
    }

    private static readonly Regex[] NonTitleLinePatterns =
    {
        new(@"^arxiv[:\s]", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\b(doi|dx\.doi|https?://|www\.|@)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\b(preprint|proceedings|conference|workshop|journal|symposium|copyright|©|published as|accepted|under review|received|revised|available online|sciencedirect|contents lists|homepage|issn|isbn|vol\.|no\.|pp\.)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"^(published|presented|submitted|camera[- ]ready|this cvpr|this paper|the code|code is available)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"^(figure|fig\.|table|tab\.)\s*\d+", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"^\d{4}\s", RegexOptions.Compiled)
    };

    private static string FindTitleFromLines(IReadOnlyList<string> lines)
    {
        var scanned = 0;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (Regex.IsMatch(line, @"^(abstract|摘要|index terms|keywords?)\b", RegexOptions.IgnoreCase)) break;
            if (scanned >= 16) break;
            scanned++;
            if (line.Length is < 10 or > 300) continue;
            if (line.Count(char.IsLetter) < 8) continue;
            if (NonTitleLinePatterns.Any(p => p.IsMatch(line))) continue;
            if (line.EndsWith('.')) continue; // 标题通常不以句号结尾
            if (line.StartsWith("(") || line.StartsWith("[")) continue;
            if (Regex.IsMatch(line, @"\b(university|institute|department|laboratory|school of|college of)\b", RegexOptions.IgnoreCase)) continue;
            return line;
        }
        return "";
    }

    private static readonly Regex AffiliationKeywords = new(@"\b(university|institute|department|laborator(y|ies)|school|college|academy|faculty|center|centre|corporation|inc\.?|ltd|abstract|introduction|keywords|email|e-mail|corresponding author|is with|are with|received|accepted|published|copyright|©)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static List<string> ExtractAuthorsFromLines(IReadOnlyList<string> lines, int start, int endExclusive)
    {
        var authors = new List<string>();
        for (var i = Math.Max(0, start); i < Math.Min(lines.Count, endExclusive); i++)
        {
            var line = lines[i].Trim();
            if (line.Length is < 3 or > 260) continue;
            if (Regex.IsMatch(line, @"^(abstract|摘要|index terms|keywords?)\b", RegexOptions.IgnoreCase)) break;
            if (SectionSplitter.TryDetectHeading(line, out _, out _)) break;
            if (Regex.IsMatch(line, @"[@]|\bdoi\b|https?://", RegexOptions.IgnoreCase)) continue;
            if (Affiliations.Count(line) > 0) continue;
            var parsed = SplitAuthors(line);
            if (parsed.Count > 0) authors.AddRange(parsed);
            if (authors.Count >= 12) break;
            // 只取连续的一到两行作者行，避免把摘要后的正文当成作者。
            if (authors.Count > 0 && i > start + 3) break;
        }
        return authors.Distinct().Take(12).ToList();
    }

    private static readonly Regex Affiliations = new(@"\b(university|institute|department|laborator|school|college|academy|faculty|center|centre|corp|inc\.|ltd|abstract|keywords|email|@|with the|is with|are with)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static List<string> SplitAuthors(string? raw)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return result;
        if (raw.Length > 600) raw = raw[..600];
        var cleaned = Regex.Replace(raw, @"[\u2709\u260e\*†‡§¶]", " ");
        cleaned = Regex.Replace(cleaned, @"(?<=[A-Za-z\u4e00-\u9fff])\d+(?=\s|,|;|$)", ""); // 上标编号
        var parts = Regex.Split(cleaned, @"\s*(?:,|;|、| and )\s*", RegexOptions.IgnoreCase);
        foreach (var part in parts)
        {
            var name = part.Trim().Trim('.', ' ');
            if (name.Length is < 2 or > 60) continue;
            if (!name.Any(char.IsLetter)) continue;
            if (Affiliations.IsMatch(name)) continue;
            if (name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 6) continue;
            result.Add(name);
        }
        return result.Distinct().Take(12).ToList();
    }

    private static string? ExtractAbstractFromLines(IReadOnlyList<string> lines)
    {
        for (var i = 0; i < lines.Count && i < 200; i++)
        {
            var line = lines[i].Trim();
            var m = Regex.Match(line, @"^(abstract|摘要)\b\s*[:：.—–-]*\s*(?<rest>.*)$", RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var sb = new StringBuilder();
            var rest = m.Groups["rest"].Value.Trim();
            if (rest.Length >= 25) sb.Append(rest);
            for (var j = i + 1; j < lines.Count && j < i + 20; j++)
            {
                var t = lines[j].Trim();
                if (t.Length == 0) continue;
                if (Regex.IsMatch(t, @"^(index terms|keywords?|关键词|1\.?\s+introduction|i\.\s+introduction|introduction|引言|绪论)\b", RegexOptions.IgnoreCase)) break;
                if (SectionSplitter.TryDetectHeading(t, out _, out _)) break;
                if (Regex.IsMatch(t, @"^(received|accepted|published|copyright|©|this work was supported|funded by)\b", RegexOptions.IgnoreCase)) break;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(t);
                if (sb.Length > 2400) break;
            }
            var text = sb.ToString().Trim();
            if (text.Length >= 40 && text.Any(char.IsLetter)) return TextTruncate.TrimMiddle(text, 2000);
        }
        return null;
    }

    private static string? FindDoi(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var m = Regex.Match(text, @"\b10\.\d{4,9}/[-._;()/:A-Za-z0-9]+\b");
        if (!m.Success) return null;
        return m.Value.TrimEnd('.', ',', ';', ')');
    }

    private static string? FindArxivId(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var m = Regex.Match(text, @"arXiv[:\s]+(\d{4}\.\d{4,5})(v\d+)?", RegexOptions.IgnoreCase);
        if (!m.Success)
            m = Regex.Match(text, @"\b(\d{4}\.\d{4,5})(v\d+)?\b");
        return m.Success ? m.Groups[1].Value + (m.Groups[2].Success ? m.Groups[2].Value : "") : null;
    }

    private static string? ExtractYear(IReadOnlyList<string> lines, string? createdDate, string fileName)
    {
        if (!string.IsNullOrWhiteSpace(createdDate) && Regex.Match(createdDate, @"\b(19|20)\d{2}\b") is { Success: true } dm)
            return dm.Value;

        var head = string.Join("\n", lines.Take(90));
        var maxYear = DateTime.Now.Year + 1;
        foreach (Match m in Regex.Matches(head, @"\b(19|20)\d{2}\b"))
        {
            if (int.TryParse(m.Value, out var y) && y >= 1970 && y <= maxYear) return m.Value;
        }
        var fm = Regex.Match(fileName, @"\b(19|20)\d{2}\b");
        return fm.Success ? fm.Value : null;
    }
}

/// <summary>从行序列中识别章节标题并切分章节。</summary>
public static class SectionSplitter
{
    private static readonly Regex NumberedHeading = new(@"^(?<num>\d{1,2}(?:\.\d{1,2}){0,2})\.?\s+(?<title>\S.*)$", RegexOptions.Compiled);
    private static readonly Regex RomanHeading = new(@"^(?<num>[IVX]{1,5})\.\s+(?<title>[A-Z][^\n]{1,90})$", RegexOptions.Compiled);
    private static readonly Regex CanonicalHeading = new(@"^(?:(?:\d{1,2}(?:\.\d{1,2}){0,2})\.?\s+)?(?<title>introduction|related works?|background|methods?|methodology|proposed (?:method|approach|framework|network|model|algorithm)|materials and methods|experimental setup|experiments?(?: and results)?|results?(?: and (?:discussion|analysis))?|discussion|conclusions?(?: and future works?)?|future works?|limitations?|acknowledg(?:e)?ments?|references|bibliography|appendix|引言|绪论|研究背景|相关工作|方法|方法论|实验结果?|实验与分析|结论|参考文献|致谢)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex StopWords = new(@"\b(we|our|this|these|is|are|was|were|be|been|have|has|had|which|that|can|may|not|but|for|with|from|will|would|should|could)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool TryDetectHeading(string line, out string heading, out int level)
    {
        heading = "";
        level = 0;
        var t = line.Trim();
        if (t.Length < 3 || t.Length > 110) return false;
        if (Regex.IsMatch(t, @"^(figure|fig\.|table|tab\.|algorithm|eq\.|equation)\s*\d+", RegexOptions.IgnoreCase)) return false;

        var nm = NumberedHeading.Match(t);
        if (nm.Success)
        {
            var title = nm.Groups["title"].Value.Trim();
            if (LooksLikeTitle(title) && title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 14)
            {
                if (char.IsUpper(title[0]) || char.IsDigit(title[0]) || title[0] >= 0x4e00)
                {
                    var num = nm.Groups["num"].Value;
                    heading = num + ". " + title;
                    level = Math.Clamp(num.Split('.').Length, 1, 4);
                    return true;
                }
            }
        }

        var cm = CanonicalHeading.Match(t);
        if (cm.Success)
        {
            heading = Regex.Replace(t, @"\s+", " ");
            level = 1;
            return true;
        }

        var rm = RomanHeading.Match(t);
        if (rm.Success)
        {
            var title = rm.Groups["title"].Value.Trim();
            if (LooksLikeTitle(title) && title.Split(' ').Length <= 10)
            {
                heading = t;
                level = 1;
                return true;
            }
        }
        return false;
    }

    private static bool LooksLikeTitle(string title)
    {
        if (title.Length is < 2 or > 98) return false;
        if (title.EndsWith('.') || title.EndsWith(',') || title.EndsWith(';')) return false;
        if (title.Contains(". ", StringComparison.Ordinal)) return false;
        if (title.Contains("et al", StringComparison.OrdinalIgnoreCase)) return false;
        if (title.Contains("  ")) return false;
        if (StopWords.Matches(title).Count >= 3) return false;
        if (Regex.IsMatch(title, @"[=@#\$\^_\\/\[\]{}<>|]")) return false;
        return true;
    }

    public static List<PaperSection> SplitLines(IReadOnlyList<string> lines, bool markdown)
    {
        var sections = new List<PaperSection>();
        var front = new List<string>();
        var currentHeading = "";
        var currentLevel = 1;
        var current = new List<string>();
        var inFence = false;
        var firstH1Seen = false;

        void FlushCurrent()
        {
            if (currentHeading.Length == 0) return;
            var text = string.Join("\n", current).Trim();
            if (text.Length > 0) sections.Add(new PaperSection { Heading = currentHeading, Level = currentLevel, Text = text });
            current.Clear();
        }
        void FlushFront()
        {
            var text = string.Join("\n", front).Trim();
            if (text.Length > 0) sections.Add(new PaperSection { Heading = "前置内容（标题/摘要/作者）", Level = 0, Text = text });
            front.Clear();
        }

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var trimmed = line.Trim();
            if (trimmed.Length == 0) { if (currentHeading.Length > 0) current.Add(""); continue; }

            if (markdown)
            {
                if (trimmed.StartsWith("```", StringComparison.Ordinal)) { inFence = !inFence; }
                if (!inFence)
                {
                    var hm = Regex.Match(trimmed, @"^(#{1,6})\s+(.+?)\s*#*\s*$");
                    if (hm.Success)
                    {
                        var level = hm.Groups[1].Value.Length;
                        var title = hm.Groups[2].Value.Trim();
                        if (level == 1 && !firstH1Seen && currentHeading.Length == 0)
                        {
                            // 第一个 H1 通常是论文标题，作为前置内容处理，不作为章节。
                            firstH1Seen = true;
                            front.Add(title);
                            continue;
                        }
                        if (currentHeading.Length > 0 || front.Count > 0) FlushFront();
                        FlushCurrent();
                        currentHeading = title;
                        currentLevel = Math.Clamp(level, 1, 4);
                        continue;
                    }
                }
            }
            else
            {
                if (TryDetectHeading(trimmed, out var heading, out var level))
                {
                    if (currentHeading.Length > 0 || front.Count > 0) { if (front.Count > 0 && currentHeading.Length == 0) FlushFront(); }
                    if (currentHeading.Length == 0 && front.Count > 0) FlushFront();
                    FlushCurrent();
                    currentHeading = heading;
                    currentLevel = level;
                    continue;
                }
            }

            if (currentHeading.Length == 0) front.Add(line);
            else current.Add(line);
        }

        FlushCurrent();
        if (front.Count > 0) FlushFront();
        return sections;
    }
}
