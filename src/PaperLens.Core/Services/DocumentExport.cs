using System.Diagnostics;
using System.Net;
using System.Text;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

public sealed class ComposedDocument
{
    public string Title { get; set; } = "";
    public List<KeyValuePair<string, string>> Meta { get; set; } = new();
    public List<string> Notes { get; set; } = new();
    public string BodyMarkdown { get; set; } = "";
}

/// <summary>把结果元数据与正文组合为统一的文档模型，供 Markdown / Word / PDF 三种导出复用。</summary>
public static class DocumentComposer
{
    public static ComposedDocument Compose(ResultRecord rec, string markdown)
    {
        var doc = new ComposedDocument
        {
            Title = rec.DisplayTitle,
            BodyMarkdown = (markdown ?? "").Trim()
        };
        if (rec.PaperTitles.Count > 0)
            doc.Meta.Add(new("论文", string.Join("；", rec.PaperTitles)));
        doc.Meta.Add(new("类型", rec.IsComparison ? "多篇对比" : $"单篇分析 · {rec.TemplateName ?? "自定义提示词"}"));
        doc.Meta.Add(new("模型", $"{rec.Model}（{rec.EndpointHost}）"));
        doc.Meta.Add(new("生成时间", rec.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss")));
        var info = $"{rec.DurationMs / 1000.0:0.0} 秒 · 输入 {rec.InputChars} 字符 · {Math.Max(1, rec.ChunkCount)} 块";
        if (rec.PromptTokens > 0 || rec.CompletionTokens > 0) info += $" · Tokens {rec.PromptTokens}+{rec.CompletionTokens}";
        doc.Meta.Add(new("运行信息", info));
        doc.Meta.Add(new("调用技能", rec.UsedSkills.Count > 0 ? string.Join("、", rec.UsedSkills) : "未调用技能"));
        if (rec.IsComparison && rec.SourceResultIds.Count > 0)
            doc.Meta.Add(new("来源结果", $"{rec.SourceResultIds.Count} 篇单篇分析"));

        if (rec.IsMock)
            doc.Notes.Add("离线演示（Mock）输出：当前未调用真实模型，内容仅用于演示分析流程、任务队列与导出功能。");
        if (!string.IsNullOrWhiteSpace(rec.SkillNotes))
            doc.Notes.Add("技能提示：" + rec.SkillNotes);

        return doc;
    }

    public static string ToMarkdown(ComposedDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {doc.Title}");
        sb.AppendLine();
        foreach (var kv in doc.Meta)
            sb.AppendLine($"> **{kv.Key}**：{kv.Value}");
        foreach (var note in doc.Notes)
            sb.AppendLine($"> **注意**：{note}");
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine();
        sb.AppendLine(doc.BodyMarkdown);
        sb.AppendLine();
        return sb.ToString();
    }
}

public static class HtmlDocumentBuilder
{
    private const string SharedCss = """
        * { box-sizing: border-box; }
        html { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
        body { margin: 0; background: #eef3f5; color: #182f42; font-family: "Segoe UI", "Microsoft YaHei", "PingFang SC", "Noto Sans CJK SC", sans-serif; }
        article.paperlens-doc { background: #ffffff; max-width: 1000px; margin: 22px auto; padding: 36px 46px 28px; border-radius: 10px; box-shadow: 0 6px 24px rgba(20, 41, 59, .08); }
        .doc-kicker { color: #006963; font-size: 12px; font-weight: 700; letter-spacing: .16em; text-transform: uppercase; margin-bottom: 8px; }
        h1.doc-title { margin: 0 0 14px; font-size: 26px; line-height: 1.35; color: #14293b; }
        .doc-meta { border-top: 1px solid #d9e4e8; border-bottom: 1px solid #d9e4e8; padding: 10px 0; margin-bottom: 16px; }
        .meta-row { display: flex; gap: 10px; font-size: 13px; line-height: 1.7; }
        .meta-label { flex: 0 0 72px; color: #006963; font-weight: 700; }
        .meta-value { flex: 1; color: #3c5366; word-break: break-word; }
        .doc-note { background: #fff7e6; border: 1px solid #efd394; color: #7a5200; padding: 8px 12px; border-radius: 6px; margin-top: 9px; font-size: 13px; line-height: 1.6; }
        .md { font-size: 15px; line-height: 1.78; color: #1d3345; word-wrap: break-word; }
        .md h1, .md h2, .md h3, .md h4, .md h5, .md h6 { color: #14293b; line-height: 1.4; margin: 1.35em 0 .55em; }
        .md h1 { font-size: 1.5em; }
        .md h2 { font-size: 1.28em; padding-bottom: 5px; border-bottom: 2px solid #b9d8d3; }
        .md h3 { font-size: 1.1em; color: #006963; }
        .md h4 { font-size: 1em; color: #1f4257; }
        .md p { margin: .55em 0; }
        .md ul, .md ol { margin: .4em 0 .6em 1.4em; padding: 0; }
        .md li { margin: .22em 0; }
        .md code { background: #eef3f6; color: #164455; padding: 1px 5px; border-radius: 4px; font-family: Consolas, "Cascadia Mono", "Courier New", monospace; font-size: .9em; }
        .md pre { background: #f4f8fa; border: 1px solid #d5e2e8; border-radius: 6px; padding: 11px 13px; overflow-x: auto; white-space: pre-wrap; word-break: break-word; line-height: 1.55; }
        .md pre code { background: transparent; padding: 0; font-size: .88em; }
        .md pre.mermaid { border-left: 4px solid #006963; background: #f6fbfa; }
        .diagram-note { background: #f1f8f6; border-left: 4px solid #006963; color: #006963; font-size: 13px; font-weight: 700; padding: 7px 12px; margin: 18px 0 6px; border-radius: 0 5px 5px 0; }
        .table-wrap { overflow-x: auto; margin: 12px 0 16px; }
        .md table { width: 100%; border-collapse: collapse; font-size: .9em; line-height: 1.55; }
        .md th { background: #1b4257; color: #ffffff; font-weight: 600; text-align: left; padding: 7px 9px; border: 1px solid #1b4257; vertical-align: top; }
        .md td { border: 1px solid #ccd9e0; padding: 7px 9px; vertical-align: top; }
        .md tbody tr:nth-child(even) td { background: #f3f7f9; }
        .md blockquote { margin: 11px 0; padding: 8px 14px; background: #f1f7f6; border-left: 4px solid #006963; border-radius: 0 6px 6px 0; color: #2b4354; }
        .md blockquote p { margin: 0; }
        .md hr { border: 0; border-top: 1px solid #d5e1e7; margin: 18px 0; }
        .md-list { margin: 8px 0 12px; }
        .md-li { display: flex; gap: 7px; line-height: 1.7; margin: 3px 0; }
        .md-marker { flex: 0 0 auto; color: #006963; font-weight: 700; min-width: 16px; }
        .doc-foot { margin-top: 28px; padding-top: 10px; border-top: 1px solid #d9e4e8; color: #7b8e9c; font-size: 12px; line-height: 1.6; }
        @media (max-width: 720px) { article.paperlens-doc { margin: 8px; padding: 20px 16px; border-radius: 6px; } h1.doc-title { font-size: 21px; } .meta-row { flex-direction: column; gap: 0; } .meta-label { flex: none; } .md { font-size: 14.5px; } }
        """;

    private const string PrintCss = """
        @page { size: A4; margin: 14mm 13mm 15mm; }
        body { background: #ffffff; font-size: 10.5pt; line-height: 1.62; }
        article.paperlens-doc { max-width: none; margin: 0; padding: 0; border-radius: 0; box-shadow: none; }
        h1.doc-title { font-size: 19pt; margin-bottom: 10px; }
        .doc-kicker { font-size: 8pt; }
        .meta-row { font-size: 8.8pt; line-height: 1.55; }
        .meta-label { flex-basis: 58px; }
        .doc-note { font-size: 8.8pt; padding: 6px 9px; margin-top: 6px; }
        .md { font-size: 10pt; line-height: 1.62; }
        .md h1 { font-size: 14pt; }
        .md h2 { font-size: 13pt; margin-top: 16pt; }
        .md h3 { font-size: 11.5pt; }
        .md table { font-size: 8.6pt; line-height: 1.45; }
        .md th, .md td { padding: 4pt 5pt; }
        .md pre { font-size: 8.2pt; padding: 6pt 8pt; }
        .md code { font-size: 8.8pt; }
        .md blockquote { font-size: 9.5pt; }
        .diagram-note { font-size: 8.8pt; margin-top: 10pt; padding: 5pt 8pt; }
        h1, h2, h3, h4, h5, h6 { page-break-after: avoid; }
        tr, pre, blockquote, .doc-note, .doc-meta { page-break-inside: avoid; }
        thead { display: table-header-group; }
        .table-wrap { overflow: visible; }
        .doc-foot { font-size: 8pt; margin-top: 16pt; padding-top: 6pt; }
        """;

    public static string BuildViewerHtml(ResultRecord rec, string markdown)
        => BuildHtml(DocumentComposer.Compose(rec, markdown), print: false);

    public static string BuildPrintHtml(ResultRecord rec, string markdown)
        => BuildHtml(DocumentComposer.Compose(rec, markdown), print: true);

    public static string BuildHtml(ComposedDocument doc, bool print)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"zh-CN\"><head><meta charset=\"utf-8\"/><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"/>");
        sb.Append("<title>").Append(WebUtility.HtmlEncode(doc.Title)).Append("</title>\n<style>\n");
        sb.Append(SharedCss);
        if (print) sb.Append(PrintCss);
        sb.Append("\n</style></head>\n<body class=\"").Append(print ? "print" : "viewer").Append("\">\n");
        sb.Append("<article class=\"paperlens-doc\">\n<header class=\"doc-head\">\n");
        sb.Append("<div class=\"doc-kicker\">PaperLens · 分析结果</div>\n");
        sb.Append("<h1 class=\"doc-title\">").Append(WebUtility.HtmlEncode(doc.Title)).Append("</h1>\n");
        sb.Append("<div class=\"doc-meta\">\n");
        foreach (var kv in doc.Meta)
        {
            sb.Append("<div class=\"meta-row\"><span class=\"meta-label\">").Append(WebUtility.HtmlEncode(kv.Key))
              .Append("</span><span class=\"meta-value\">").Append(WebUtility.HtmlEncode(kv.Value)).Append("</span></div>\n");
        }
        sb.Append("</div>\n");
        foreach (var note in doc.Notes)
            sb.Append("<div class=\"doc-note\">").Append(WebUtility.HtmlEncode(note)).Append("</div>\n");
        sb.Append("</header>\n<div class=\"md\">\n");
        sb.Append(MarkdownHtmlRenderer.RenderBody(doc.BodyMarkdown));
        sb.Append("</div>\n<footer class=\"doc-foot\">由 PaperLens 生成 · 分析内容由模型依据所提供论文文本生成，请结合原文核对；离线演示输出不代表真实论文分析结论。</footer>\n");
        sb.Append("</article>\n</body></html>");
        return sb.ToString();
    }
}

public sealed class ExportException : Exception
{
    public ExportException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>优先使用本机 Edge/Chrome 无头模式打印 HTML 为 PDF（完整中文字体支持）。</summary>
public static class PdfExporter
{
    public static string? FindBrowser()
    {
        var env = Environment.GetEnvironmentVariable("PAPERLENS_BROWSER");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env.Trim('"'))) return env.Trim('"');

        var candidates = new List<string>();
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                 })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            candidates.Add(Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe"));
            candidates.Add(Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe"));
            candidates.Add(Path.Combine(root, "Chromium", "Application", "chrome.exe"));
        }
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Chromium", "Application", "chrome.exe"));
        return candidates.FirstOrDefault(File.Exists);
    }

    public static bool IsAvailable => FindBrowser() is not null;

    public static async Task ExportAsync(ResultRecord rec, string markdown, string pdfPath, CancellationToken ct = default)
    {
        var browser = FindBrowser() ?? throw new ExportException(
            "未找到 Microsoft Edge 或 Google Chrome，无法生成 PDF。请安装 Edge/Chrome，或设置环境变量 PAPERLENS_BROWSER 指向浏览器可执行文件（如 msedge.exe）。Word 与 Markdown 导出不受影响。");

        var html = HtmlDocumentBuilder.BuildPrintHtml(rec, markdown);
        var tempHtml = Path.Combine(Path.GetTempPath(), $"paperlens_{Guid.NewGuid():N}.html");
        var profileDir = Path.Combine(Path.GetTempPath(), $"paperlens_pdf_profile_{Guid.NewGuid():N}");
        Directory.CreateDirectory(profileDir);
        try
        {
            await File.WriteAllTextAsync(tempHtml, html, new UTF8Encoding(false), ct);
            var pdfDir = Path.GetDirectoryName(pdfPath);
            if (!string.IsNullOrEmpty(pdfDir)) Directory.CreateDirectory(pdfDir);
            if (File.Exists(pdfPath)) File.Delete(pdfPath);

            var psi = new ProcessStartInfo
            {
                FileName = browser,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--headless=new");
            psi.ArgumentList.Add("--disable-gpu");
            psi.ArgumentList.Add("--no-first-run");
            psi.ArgumentList.Add("--no-default-browser-check");
            psi.ArgumentList.Add("--disable-extensions");
            psi.ArgumentList.Add("--disable-background-networking");
            psi.ArgumentList.Add("--disable-sync");
            psi.ArgumentList.Add("--disable-features=msEdgeSidebarV2,Translate");
            psi.ArgumentList.Add($"--user-data-dir={profileDir}");
            psi.ArgumentList.Add("--no-pdf-header-footer");
            psi.ArgumentList.Add($"--print-to-pdf={pdfPath}");
            psi.ArgumentList.Add(new Uri(tempHtml).AbsoluteUri);

            using var proc = new Process { StartInfo = psi };
            if (!proc.Start()) throw new ExportException("无法启动浏览器进程以生成 PDF。");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                if (ct.IsCancellationRequested) throw;
                throw new ExportException("生成 PDF 超时（90 秒）。可尝试关闭其他浏览器窗口或检查杀毒软件拦截。");
            }
            var stderr = "";
            try { stderr = (await stderrTask).Trim(); } catch { /* ignore */ }
            try { await stdoutTask; } catch { /* ignore */ }

            // Chromium 子进程可能稍后才完成写文件，短暂重试等待。
            for (var i = 0; i < 10 && (!File.Exists(pdfPath) || new FileInfo(pdfPath).Length < 800); i++)
                await Task.Delay(150, ct);

            if (!File.Exists(pdfPath) || new FileInfo(pdfPath).Length < 800)
            {
                var detail = string.IsNullOrWhiteSpace(stderr) ? "" : " 浏览器输出：" + Shorten(stderr, 300);
                throw new ExportException($"浏览器未能生成 PDF（退出码 {proc.ExitCode}）。请确认 Edge/Chrome 可正常运行，或在“模型配置”外的导出设置中指定 PAPERLENS_BROWSER。{detail}");
            }

            // 校验 PDF 文件头
            var header = new byte[5];
            await using (var fs = new FileStream(pdfPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var read = await fs.ReadAsync(header, ct);
                if (read < 5 || Encoding.ASCII.GetString(header) != "%PDF-")
                    throw new ExportException("生成的 PDF 文件头无效，可能被安全软件拦截或浏览器版本不兼容。");
            }
        }
        finally
        {
            try { if (File.Exists(tempHtml)) File.Delete(tempHtml); } catch { /* ignore */ }
            try { if (Directory.Exists(profileDir)) Directory.Delete(profileDir, true); } catch { /* ignore */ }
        }
    }

    private static string Shorten(string text, int max)
    {
        var t = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }
}

/// <summary>结果导出服务：Markdown / Word(.docx) / PDF。</summary>
public sealed class ExportService
{
    private readonly AppPaths _paths;
    private readonly FileLog _log;

    public ExportService(AppPaths paths, FileLog log)
    {
        _paths = paths;
        _log = log;
    }

    public async Task<ExportOutcome> ExportAsync(ResultRecord rec, string markdown, ExportFormat format, string? targetPath = null, CancellationToken ct = default)
    {
        if (rec is null) throw new ArgumentNullException(nameof(rec));
        var ext = format switch
        {
            ExportFormat.Markdown => ".md",
            ExportFormat.Word => ".docx",
            ExportFormat.Pdf => ".pdf",
            _ => ".md"
        };
        var composed = DocumentComposer.Compose(rec, markdown);
        var path = string.IsNullOrWhiteSpace(targetPath) ? BuildDefaultPath(rec, ext) : targetPath!;
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            var dir = Path.GetDirectoryName(path)!;
            var stem = Path.GetFileNameWithoutExtension(path);
            var n = 2;
            while (File.Exists(path))
            {
                path = Path.Combine(dir, $"{stem}_{n}{ext}");
                n++;
            }
        }
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        try
        {
            switch (format)
            {
                case ExportFormat.Markdown:
                    await File.WriteAllTextAsync(fullPath, DocumentComposer.ToMarkdown(composed), new UTF8Encoding(false), ct);
                    break;
                case ExportFormat.Word:
                    DocxExporter.Write(composed, MarkdownBlockParser.Parse(composed.BodyMarkdown), fullPath);
                    break;
                case ExportFormat.Pdf:
                    await PdfExporter.ExportAsync(rec, markdown, fullPath, ct);
                    break;
                default:
                    throw new ExportException("未知的导出格式。");
            }

            var info = new FileInfo(fullPath);
            if (!info.Exists || info.Length == 0) throw new ExportException("导出文件为空，导出失败。");
            _log.Info($"导出成功：{format} → {fullPath}（{info.Length} 字节）");
            return new ExportOutcome { FilePath = fullPath, Format = format, SizeBytes = info.Length };
        }
        catch (ExportException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ExportException($"无法写入导出文件：{ex.Message}（可能文件正被 Word/其他程序占用，或没有目录写入权限）。", ex);
        }
        catch (Exception ex)
        {
            _log.Error("导出失败", ex);
            throw new ExportException("导出失败：" + ex.Message, ex);
        }
    }

    public string BuildDefaultPath(ResultRecord rec, string ext)
    {
        Directory.CreateDirectory(_paths.ExportsDir);
        return Path.Combine(_paths.ExportsDir, $"{AppPaths.SafeFileName(rec.Title)}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
    }
}
