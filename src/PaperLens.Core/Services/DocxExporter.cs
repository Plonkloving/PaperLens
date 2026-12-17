using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace PaperLens.Core.Services;

/// <summary>
/// 纯 OpenXML 的 .docx 生成器（无第三方 Word 库依赖）：支持标题、段落、行内粗体/斜体/代码/链接文本、
/// 引用、分隔线、列表、多列表格（表头底纹）、代码块与 Mermaid 源码块。
/// </summary>
public static class DocxExporter
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const int TotalWidthTwips = 9186;

    public static void Write(ComposedDocument doc, IReadOnlyList<MdBlock> blocks, string path)
    {
        var body = new XElement(W + "body");

        // 标题与元数据头
        body.Add(MakeParagraph(new[] { MakeRun(doc.Title, bold: true, sizeHalf: 36, color: "14293B") }, styleId: "Title", spacingBefore: 0, spacingAfter: 100, line: 300));
        foreach (var kv in doc.Meta)
        {
            body.Add(MakeParagraph(new[]
            {
                MakeRun(kv.Key + "：", bold: true, color: "006963", sizeHalf: 17),
                MakeRun(kv.Value, color: "44586A", sizeHalf: 17)
            }, spacingBefore: 0, spacingAfter: 35, line: 280));
        }
        foreach (var note in doc.Notes)
        {
            body.Add(MakeParagraph(new[] { MakeRun(note, bold: true, color: "7A5200", sizeHalf: 18) },
                spacingBefore: 70, spacingAfter: 30, line: 280, shadingFill: "FFF7E6", indLeft: 110, indRight: 110));
        }
        body.Add(MakeRuleParagraph());

        foreach (var block in blocks) AddBlock(body, block);

        body.Add(new XElement(W + "sectPr",
            new XElement(W + "pgSz", new XAttribute(W + "w", "11906"), new XAttribute(W + "h", "16838")),
            new XElement(W + "pgMar",
                new XAttribute(W + "top", "1440"),
                new XAttribute(W + "right", "1361"),
                new XAttribute(W + "bottom", "1440"),
                new XAttribute(W + "left", "1361"),
                new XAttribute(W + "header", "708"),
                new XAttribute(W + "footer", "708"),
                new XAttribute(W + "gutter", "0")),
            new XElement(W + "cols", new XAttribute(W + "space", "708"))));

        var document = new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(W + "document",
                new XAttribute(XNamespace.Xmlns + "w", W.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "r", "http://schemas.openxmlformats.org/officeDocument/2006/relationships"),
                body));

        var core = BuildCore(doc.Title);
        var app = BuildApp();
        var contentTypes = BuildContentTypes();

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        WriteXml(zip, "[Content_Types].xml", contentTypes);
        WriteXml(zip, "_rels/.rels", BuildRootRels());
        WriteXml(zip, "word/document.xml", document);
        WriteXml(zip, "word/styles.xml", BuildStyles());
        WriteXml(zip, "word/_rels/document.xml.rels", BuildDocumentRels());
        WriteXml(zip, "docProps/core.xml", core);
        WriteXml(zip, "docProps/app.xml", app);
    }

    // ------------------------------------------------------------------ blocks

    private static void AddBlock(XElement body, MdBlock block)
    {
        switch (block.Kind)
        {
            case "heading":
            {
                var level = Math.Clamp(block.Level, 1, 4);
                var styleId = "Heading" + level;
                var runs = BuildInlineRuns(block.Text, null, null, forceBold: false);
                body.Add(MakeParagraph(runs.Count > 0 ? runs : new[] { MakeRun(block.Text) }, styleId: styleId, spacingBefore: -1, spacingAfter: -1));
                break;
            }
            case "paragraph":
            {
                var runs = BuildInlineRuns(block.Text, null, null);
                body.Add(MakeParagraph(runs.Count > 0 ? runs : new[] { MakeRun("") }, spacingBefore: 0, spacingAfter: 110, line: 320));
                break;
            }
            case "code":
            {
                var isMermaid = string.Equals(block.Language, "mermaid", StringComparison.OrdinalIgnoreCase);
                if (isMermaid)
                {
                    body.Add(MakeParagraph(new[] { MakeRun("模型架构图（Mermaid 源码；可在支持 Mermaid 的 Markdown 编辑器中渲染）", bold: true, color: "006963", sizeHalf: 18) },
                        spacingBefore: 140, spacingAfter: 20, line: 280, shadingFill: "F1F8F6", indLeft: 110, indRight: 110, borderLeftColor: "006963"));
                }
                var lines = (block.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                if (lines.Length == 0) lines = new[] { "" };
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = SanitizeXml(lines[i]).Replace("\t", "    ");
                    var runs = new[] { MakeRun(line.Length == 0 ? " " : line, code: true, sizeHalf: 18, color: "1F3345") };
                    body.Add(MakeParagraph(runs,
                        styleId: "CodeBlock",
                        spacingBefore: i == 0 ? (isMermaid ? 0 : 100) : 0,
                        spacingAfter: i == lines.Length - 1 ? 120 : 0,
                        line: 250));
                }
                break;
            }
            case "quote":
            {
                var runs = BuildInlineRuns(block.Text, 20, "2B4354");
                body.Add(MakeParagraph(runs.Count > 0 ? runs : new[] { MakeRun("") }, styleId: "Quote", spacingBefore: 80, spacingAfter: 140, line: 300));
                break;
            }
            case "rule":
                body.Add(MakeRuleParagraph());
                break;
            case "list":
            {
                foreach (var item in block.Items)
                {
                    var level = Math.Clamp(item.Level, 0, 3);
                    var runs = new List<XElement> { MakeRun(item.Marker, bold: true, color: "006963", sizeHalf: 21) };
                    runs.AddRange(BuildInlineRuns(item.Text, null, null));
                    body.Add(MakeParagraph(runs, spacingBefore: 0, spacingAfter: 35, line: 300,
                        indLeft: 360 + level * 320, hanging: 250));
                }
                body.Add(MakeSpacer(40));
                break;
            }
            case "table":
                body.Add(BuildTable(block.Rows, block.HasHeader));
                body.Add(MakeSpacer(80));
                break;
            default:
                if (!string.IsNullOrWhiteSpace(block.Text))
                {
                    var runs = BuildInlineRuns(block.Text, null, null);
                    body.Add(MakeParagraph(runs.Count > 0 ? runs : new[] { MakeRun("") }));
                }
                break;
        }
    }

    private static List<XElement> BuildInlineRuns(string? text, int? sizeHalf, string? color, bool forceBold = false)
    {
        var runs = new List<XElement>();
        foreach (var token in InlineParser.Parse(text))
        {
            var content = token.Text ?? "";
            if (!string.IsNullOrEmpty(token.Url) && !content.Equals(token.Url, StringComparison.OrdinalIgnoreCase))
                content += "（" + token.Url + "）";
            runs.Add(MakeRun(content, bold: token.Bold || forceBold, italic: token.Italic, code: token.Code, color: color, sizeHalf: sizeHalf));
        }
        return runs;
    }

    private static XElement BuildTable(List<List<string>> rows, bool hasHeader)
    {
        var cols = Math.Max(1, rows.Count == 0 ? 1 : rows.Max(r => r.Count));
        var colWidth = Math.Max(360, TotalWidthTwips / cols);

        var tblPr = new XElement(W + "tblPr",
            new XElement(W + "tblW", new XAttribute(W + "w", "5000"), new XAttribute(W + "type", "pct")),
            new XElement(W + "tblBorders",
                Border("top"), Border("left"), Border("bottom"), Border("right"), Border("insideH"), Border("insideV")),
            new XElement(W + "tblLayout", new XAttribute(W + "type", "fixed")),
            new XElement(W + "tblCellMar",
                new XElement(W + "top", new XAttribute(W + "w", "50"), new XAttribute(W + "type", "dxa")),
                new XElement(W + "left", new XAttribute(W + "w", "85"), new XAttribute(W + "type", "dxa")),
                new XElement(W + "bottom", new XAttribute(W + "w", "50"), new XAttribute(W + "type", "dxa")),
                new XElement(W + "right", new XAttribute(W + "w", "85"), new XAttribute(W + "type", "dxa"))),
            new XElement(W + "tblLook",
                new XAttribute(W + "val", "04A0"),
                new XAttribute(W + "firstRow", "1"),
                new XAttribute(W + "lastRow", "0"),
                new XAttribute(W + "firstColumn", "0"),
                new XAttribute(W + "lastColumn", "0"),
                new XAttribute(W + "noHBand", "0"),
                new XAttribute(W + "noVBand", "1")));

        var grid = new XElement(W + "tblGrid", Enumerable.Range(0, cols).Select(_ => new XElement(W + "gridCol", new XAttribute(W + "w", colWidth))));
        var table = new XElement(W + "tbl", tblPr, grid);

        for (var r = 0; r < rows.Count; r++)
        {
            var isHeaderRow = hasHeader && r == 0;
            var trPr = new XElement(W + "trPr", new XElement(W + "cantSplit"));
            if (isHeaderRow) trPr.Add(new XElement(W + "tblHeader"));
            var tr = new XElement(W + "tr", trPr);
            for (var c = 0; c < cols; c++)
            {
                var cellText = c < rows[r].Count ? rows[r][c] : "";
                var tcPr = new XElement(W + "tcPr",
                    new XElement(W + "tcW", new XAttribute(W + "w", colWidth), new XAttribute(W + "type", "dxa")),
                    new XElement(W + "shd", new XAttribute(W + "val", "clear"), new XAttribute(W + "color", "auto"),
                        new XAttribute(W + "fill", isHeaderRow ? "E3EEF0" : (r % 2 == 0 ? "F7FAFB" : "FFFFFF"))),
                    new XElement(W + "vAlign", new XAttribute(W + "val", "top")));
                var runs = BuildInlineRuns(cellText, 18, isHeaderRow ? "14293B" : "1D3345", forceBold: isHeaderRow);
                if (runs.Count == 0) runs.Add(MakeRun("", sizeHalf: 18));
                var p = new XElement(W + "p",
                    new XElement(W + "pPr", new XElement(W + "spacing",
                        new XAttribute(W + "before", "0"), new XAttribute(W + "after", "0"),
                        new XAttribute(W + "line", "250"), new XAttribute(W + "lineRule", "auto"))),
                    runs);
                tr.Add(new XElement(W + "tc", tcPr, p));
            }
            table.Add(tr);
        }
        return table;
    }

    private static XElement Border(string edge) =>
        new(W + edge, new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"),
            new XAttribute(W + "space", "0"), new XAttribute(W + "color", "BCCCD6"));

    // ------------------------------------------------------------- paragraphs

    private static XElement MakeRun(string text, bool bold = false, bool italic = false, bool code = false, string? color = null, int? sizeHalf = null, bool shadeInline = false)
    {
        var rPr = new XElement(W + "rPr");
        if (code) rPr.Add(new XElement(W + "rFonts",
            new XAttribute(W + "ascii", "Consolas"), new XAttribute(W + "hAnsi", "Consolas"),
            new XAttribute(W + "cs", "Consolas"), new XAttribute(W + "eastAsia", "Microsoft YaHei")));
        if (bold) rPr.Add(new XElement(W + "b"));
        if (italic) rPr.Add(new XElement(W + "i"));
        if (!string.IsNullOrEmpty(color)) rPr.Add(new XElement(W + "color", new XAttribute(W + "val", color)));
        if (sizeHalf.HasValue)
        {
            rPr.Add(new XElement(W + "sz", new XAttribute(W + "val", sizeHalf.Value)));
            rPr.Add(new XElement(W + "szCs", new XAttribute(W + "val", sizeHalf.Value)));
        }
        if (code || shadeInline)
            rPr.Add(new XElement(W + "shd", new XAttribute(W + "val", "clear"), new XAttribute(W + "color", "auto"), new XAttribute(W + "fill", "EEF3F6")));

        var content = SanitizeXml(text ?? "");
        var t = new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), content);
        return new XElement(W + "r", rPr.HasElements ? rPr : null, t);
    }

    private static XElement MakeParagraph(
        IEnumerable<XElement> runs,
        string? styleId = null,
        int spacingBefore = 0,
        int spacingAfter = 100,
        int? line = 320,
        string? shadingFill = null,
        int? indLeft = null,
        int? indRight = null,
        int? hanging = null,
        string? borderBottomColor = null,
        string? borderLeftColor = null,
        string? align = null,
        bool keepNext = false)
    {
        var pPr = new XElement(W + "pPr");
        if (!string.IsNullOrEmpty(styleId)) pPr.Add(new XElement(W + "pStyle", new XAttribute(W + "val", styleId)));
        if (keepNext) pPr.Add(new XElement(W + "keepNext"));
        if (!string.IsNullOrEmpty(borderBottomColor) || !string.IsNullOrEmpty(borderLeftColor))
        {
            var pBdr = new XElement(W + "pBdr");
            if (!string.IsNullOrEmpty(borderLeftColor))
                pBdr.Add(new XElement(W + "left", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "18"),
                    new XAttribute(W + "space", "6"), new XAttribute(W + "color", borderLeftColor)));
            if (!string.IsNullOrEmpty(borderBottomColor))
                pBdr.Add(new XElement(W + "bottom", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "8"),
                    new XAttribute(W + "space", "4"), new XAttribute(W + "color", borderBottomColor)));
            pPr.Add(pBdr);
        }
        if (!string.IsNullOrEmpty(shadingFill))
            pPr.Add(new XElement(W + "shd", new XAttribute(W + "val", "clear"), new XAttribute(W + "color", "auto"), new XAttribute(W + "fill", shadingFill)));
        // -1 表示交给样式定义的间距
        if (spacingBefore >= 0 || spacingAfter >= 0 || line.HasValue)
        {
            var spacing = new XElement(W + "spacing");
            if (spacingBefore >= 0) spacing.Add(new XAttribute(W + "before", spacingBefore));
            if (spacingAfter >= 0) spacing.Add(new XAttribute(W + "after", spacingAfter));
            if (line.HasValue)
            {
                spacing.Add(new XAttribute(W + "line", line.Value));
                spacing.Add(new XAttribute(W + "lineRule", "auto"));
            }
            pPr.Add(spacing);
        }
        if (indLeft.HasValue || indRight.HasValue || hanging.HasValue)
        {
            var ind = new XElement(W + "ind");
            if (indLeft.HasValue) ind.Add(new XAttribute(W + "left", indLeft.Value));
            if (indRight.HasValue) ind.Add(new XAttribute(W + "right", indRight.Value));
            if (hanging.HasValue)
            {
                ind.Add(new XAttribute(W + "hanging", hanging.Value));
                ind.Add(new XAttribute(W + "firstLine", 0));
            }
            pPr.Add(ind);
        }
        if (!string.IsNullOrEmpty(align)) pPr.Add(new XElement(W + "jc", new XAttribute(W + "val", align)));
        return new XElement(W + "p", pPr.HasElements ? pPr : null, runs);
    }

    private static XElement MakeRuleParagraph() =>
        new(W + "p",
            new XElement(W + "pPr",
                new XElement(W + "pBdr", new XElement(W + "bottom", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "8"),
                    new XAttribute(W + "space", "1"), new XAttribute(W + "color", "B9D8D3"))),
                new XElement(W + "spacing", new XAttribute(W + "before", "60"), new XAttribute(W + "after", "80"), new XAttribute(W + "line", "120"), new XAttribute(W + "lineRule", "exact"))),
            new XElement(W + "r", new XElement(W + "t", "")));

    private static XElement MakeSpacer(int after) =>
        new(W + "p", new XElement(W + "pPr", new XElement(W + "spacing",
            new XAttribute(W + "before", "0"), new XAttribute(W + "after", after), new XAttribute(W + "line", "120"), new XAttribute(W + "lineRule", "exact"))));

    private static string SanitizeXml(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch == '\t' || ch == '\n' || ch == '\r' || (ch >= 0x20 && ch <= 0xD7FF) || (ch >= 0xE000 && ch <= 0xFFFD))
                sb.Append(ch);
            else if (char.IsSurrogate(ch))
                sb.Append(ch);
            // 其余控制字符直接丢弃（0x0B 垂直制表符转为换行）
            else if (ch == '\v') sb.Append('\n');
        }
        return sb.ToString();
    }

    // ----------------------------------------------------------------- styles

    private static XElement MakeStyle(string styleId, string name, bool isDefault = false, string? basedOn = "Normal", string? next = "Normal",
        bool qFormat = true, int? sz = null, string? color = null, bool bold = false,
        int? before = null, int? after = null, int? line = null, string? shading = null,
        int? indLeft = null, int? indRight = null, string? borderLeft = null, string? borderBottom = null,
        int? outline = null, bool mono = false)
    {
        var style = new XElement(W + "style",
            new XAttribute(W + "type", "paragraph"),
            new XAttribute(W + "styleId", styleId));
        if (isDefault) style.Add(new XAttribute(W + "default", "1"));
        style.Add(new XElement(W + "name", new XAttribute(W + "val", name)));
        if (!string.IsNullOrEmpty(basedOn)) style.Add(new XElement(W + "basedOn", new XAttribute(W + "val", basedOn)));
        if (!string.IsNullOrEmpty(next)) style.Add(new XElement(W + "next", new XAttribute(W + "val", next)));
        if (qFormat) style.Add(new XElement(W + "qFormat"));

        if (before.HasValue || after.HasValue || line.HasValue || shading != null || indLeft.HasValue || indRight.HasValue || borderLeft != null || borderBottom != null || outline.HasValue)
        {
            var pPr = new XElement(W + "pPr");
            if (outline.HasValue && styleId.StartsWith("Heading", StringComparison.Ordinal)) pPr.Add(new XElement(W + "keepNext"));
            if (borderLeft != null || borderBottom != null)
            {
                var pBdr = new XElement(W + "pBdr");
                if (borderLeft != null) pBdr.Add(new XElement(W + "left", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "18"), new XAttribute(W + "space", "8"), new XAttribute(W + "color", borderLeft)));
                if (borderBottom != null) pBdr.Add(new XElement(W + "bottom", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "8"), new XAttribute(W + "space", "4"), new XAttribute(W + "color", borderBottom)));
                pPr.Add(pBdr);
            }
            if (shading != null) pPr.Add(new XElement(W + "shd", new XAttribute(W + "val", "clear"), new XAttribute(W + "color", "auto"), new XAttribute(W + "fill", shading)));
            if (before.HasValue || after.HasValue || line.HasValue)
            {
                var sp = new XElement(W + "spacing");
                if (before.HasValue) sp.Add(new XAttribute(W + "before", before));
                if (after.HasValue) sp.Add(new XAttribute(W + "after", after));
                if (line.HasValue)
                {
                    sp.Add(new XAttribute(W + "line", line));
                    sp.Add(new XAttribute(W + "lineRule", "auto"));
                }
                pPr.Add(sp);
            }
            if (indLeft.HasValue || indRight.HasValue)
            {
                var ind = new XElement(W + "ind");
                if (indLeft.HasValue) ind.Add(new XAttribute(W + "left", indLeft));
                if (indRight.HasValue) ind.Add(new XAttribute(W + "right", indRight));
                pPr.Add(ind);
            }
            if (outline.HasValue) pPr.Add(new XElement(W + "outlineLvl", new XAttribute(W + "val", outline)));
            if (pPr.HasElements) style.Add(pPr);
        }

        if (sz.HasValue || color != null || bold || mono)
        {
            var rPr = new XElement(W + "rPr");
            if (mono) rPr.Add(new XElement(W + "rFonts",
                new XAttribute(W + "ascii", "Consolas"), new XAttribute(W + "hAnsi", "Consolas"),
                new XAttribute(W + "cs", "Consolas"), new XAttribute(W + "eastAsia", "Microsoft YaHei")));
            if (bold) rPr.Add(new XElement(W + "b"));
            if (color != null) rPr.Add(new XElement(W + "color", new XAttribute(W + "val", color)));
            if (sz.HasValue)
            {
                rPr.Add(new XElement(W + "sz", new XAttribute(W + "val", sz)));
                rPr.Add(new XElement(W + "szCs", new XAttribute(W + "val", sz)));
            }
            style.Add(rPr);
        }
        return style;
    }

    private static XDocument BuildStyles()
    {
        var styles = new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(W + "styles",
                new XAttribute(XNamespace.Xmlns + "w", W.NamespaceName),
                new XElement(W + "docDefaults",
                    new XElement(W + "rPrDefault",
                        new XElement(W + "rPr",
                            new XElement(W + "rFonts",
                                new XAttribute(W + "ascii", "Calibri"), new XAttribute(W + "hAnsi", "Calibri"),
                                new XAttribute(W + "eastAsia", "Microsoft YaHei"), new XAttribute(W + "cs", "Calibri")),
                            new XElement(W + "sz", new XAttribute(W + "val", "21")),
                            new XElement(W + "szCs", new XAttribute(W + "val", "21")))),
                    new XElement(W + "pPrDefault",
                        new XElement(W + "pPr",
                            new XElement(W + "spacing", new XAttribute(W + "after", "120"), new XAttribute(W + "line", "320"), new XAttribute(W + "lineRule", "auto"))))),
                MakeStyle("Normal", "Normal", isDefault: true, basedOn: null, next: null, qFormat: false),
                MakeStyle("Title", "Title", basedOn: "Normal", sz: 36, color: "14293B", bold: true, before: 0, after: 100, line: 300),
                MakeStyle("Heading1", "heading 1", sz: 30, color: "14293B", bold: true, before: 280, after: 120, line: 300, outline: 0),
                MakeStyle("Heading2", "heading 2", sz: 26, color: "006963", bold: true, before: 240, after: 100, line: 290, borderBottom: "B9D8D3", outline: 1),
                MakeStyle("Heading3", "heading 3", sz: 22, color: "1F4257", bold: true, before: 200, after: 80, line: 280, outline: 2),
                MakeStyle("Heading4", "heading 4", sz: 21, color: "1F4257", bold: true, before: 160, after: 60, line: 280, outline: 3),
                MakeStyle("CodeBlock", "Code Block", before: 0, after: 0, line: 250, shading: "F4F8FA", indLeft: 100, indRight: 100, sz: 18, color: "1F3345", mono: true),
                MakeStyle("Quote", "Quote", before: 80, after: 140, line: 300, indLeft: 360, borderLeft: "006963", sz: 20, color: "2B4354")
            ));
        return styles;
    }

    // ------------------------------------------------------------ package xml

    private static XDocument BuildContentTypes()
    {
        XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
        return new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(ct + "Types",
                new XElement(ct + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(ct + "Override", new XAttribute("PartName", "/word/document.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml")),
                new XElement(ct + "Override", new XAttribute("PartName", "/word/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml")),
                new XElement(ct + "Override", new XAttribute("PartName", "/docProps/core.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.core-properties+xml")),
                new XElement(ct + "Override", new XAttribute("PartName", "/docProps/app.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.extended-properties+xml"))));
    }

    private static XDocument BuildRootRels()
    {
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        return new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(rel + "Relationships",
                new XElement(rel + "Relationship", new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                    new XAttribute("Target", "word/document.xml")),
                new XElement(rel + "Relationship", new XAttribute("Id", "rId2"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties"),
                    new XAttribute("Target", "docProps/core.xml")),
                new XElement(rel + "Relationship", new XAttribute("Id", "rId3"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties"),
                    new XAttribute("Target", "docProps/app.xml"))));
    }

    private static XDocument BuildDocumentRels()
    {
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        return new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(rel + "Relationships",
                new XElement(rel + "Relationship", new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"),
                    new XAttribute("Target", "styles.xml"))));
    }

    private static XDocument BuildCore(string title)
    {
        XNamespace cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        XNamespace dcterms = "http://purl.org/dc/terms/";
        XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";
        var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        return new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(cp + "coreProperties",
                new XAttribute(XNamespace.Xmlns + "cp", cp.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "dc", dc.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "dcterms", dcterms.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "xsi", xsi.NamespaceName),
                new XElement(dc + "title", SanitizeXml(title)),
                new XElement(dc + "creator", "PaperLens"),
                new XElement(cp + "lastModifiedBy", "PaperLens"),
                new XElement(dcterms + "created", new XAttribute(xsi + "type", "dcterms:W3CDTF"), now),
                new XElement(dcterms + "modified", new XAttribute(xsi + "type", "dcterms:W3CDTF"), now)));
    }

    private static XDocument BuildApp()
    {
        XNamespace ep = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";
        return new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(ep + "Properties",
                new XElement(ep + "Application", "PaperLens"),
                new XElement(ep + "DocSecurity", "0"),
                new XElement(ep + "ScaleCrop", "false")));
    }

    private static void WriteXml(ZipArchive zip, string entryName, XDocument document)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = false,
            OmitXmlDeclaration = false,
            CloseOutput = false
        });
        document.Save(writer);
        writer.Flush();
    }
}
