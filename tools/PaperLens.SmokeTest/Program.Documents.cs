using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using PaperLens.Core.Models;
using PaperLens.Core.Services;

namespace PaperLens.SmokeTest;

internal static partial class Program
{
    // ------------------------------------------------------------------ 1. 配置

    private static Task TestConfigAsync(Ctx c)
    {
        Console.WriteLine("\n[1] 模型配置、校验与持久化");
        var cfg = new AppConfig();
        cfg.Model.BaseUrl = "mock://demo";
        cfg.Model.Model = "mock-analyst";
        cfg.Model.ApiKey = "sk-smoke-SECRET-123456";
        c.Config.Save(cfg);

        var raw = File.ReadAllText(c.Paths.ConfigFile, Encoding.UTF8);
        Check("配置写入 config.json", raw.Contains("mock://demo") && raw.Contains("mock-analyst"));
        Check("配置文件不含明文密钥", !raw.Contains("sk-smoke-SECRET-123456"));
        Check("密钥以 DPAPI 密文保存", raw.Contains("\"apiKeyProtected\": \"dpapi:"));
        var rt = c.Config.LoadRuntime();
        Check("DPAPI 加密→解密往返得到原密钥", rt.Model.ApiKey == "sk-smoke-SECRET-123456", rt.Model.ApiKey);

        rt.Model.ApiKey = "";
        c.Config.Save(rt);
        Check("密钥框留空保存时保留旧密文", c.Config.LoadRuntime().Model.ApiKey == "sk-smoke-SECRET-123456");

        var bad = c.Config.Load();
        bad.Model.BaseUrl = "ftp://example.com/v1";
        var rejected = false;
        try { c.Config.Save(bad); } catch (ConfigException) { rejected = true; }
        Check("非法 API 地址保存被拒绝（ConfigException）", rejected);
        Check("拒绝保存后原配置未被破坏", File.ReadAllText(c.Paths.ConfigFile, Encoding.UTF8).Contains("mock://demo"));

        var invalid = new AppConfig();
        invalid.Model.BaseUrl = "https://api.example.com/v1";
        invalid.Model.Model = "";
        var errs = ConfigService.ValidateAll(invalid);
        Check("校验发现缺少模型名称", errs.Any(e => e.Contains("模型名称")));
        invalid.Model.Model = "demo-model";
        invalid.Model.MaxTokens = 10;
        invalid.Model.Temperature = 9;
        invalid.Analysis.RetryCount = 9;
        errs = ConfigService.ValidateAll(invalid);
        Check("校验发现 MaxTokens / Temperature / RetryCount 越界",
            errs.Any(e => e.Contains("Tokens")) && errs.Any(e => e.Contains("温度")) && errs.Any(e => e.Contains("重试")),
            string.Join(" / ", errs));

        var needKey = LlmClient.ValidateRuntime(new ModelConfig { BaseUrl = "https://api.example.com/v1", Model = "gpt-x", ApiKey = "" });
        Check("真实接口缺少密钥时校验报错", needKey.Any(e => e.Contains("密钥")), string.Join(" / ", needKey));
        var localOk = LlmClient.ValidateRuntime(new ModelConfig { BaseUrl = "http://127.0.0.1:8080/v1", Model = "m", ApiKey = "" });
        Check("本机回环接口允许无密钥", localOk.Count == 0, string.Join(" / ", localOk));
        var mockOk = LlmClient.ValidateRuntime(new ModelConfig { BaseUrl = "mock://demo", Model = "mock-analyst" });
        Check("Mock 演示模式无需密钥", mockOk.Count == 0, string.Join(" / ", mockOk));

        c.Config.ClearStoredKey();
        Check("清除已保存密钥后无法再解密出旧密钥", c.Config.LoadRuntime().Model.ApiKey == "");
        Check("清除密钥后磁盘无 apiKeyProtected 密文", !File.ReadAllText(c.Paths.ConfigFile, Encoding.UTF8).Contains("dpapi:"));

        // 损坏配置：自动备份并回退默认
        File.WriteAllText(c.Paths.ConfigFile, "{ this is not valid json", new UTF8Encoding(false));
        var fb = c.Config.Load();
        Check("损坏的 config.json 回退默认配置", fb.Model.BaseUrl == "mock://demo" && fb.Model.Model == "mock-analyst");
        Check("损坏配置已自动备份为 config.json.corrupt-*", Directory.GetFiles(c.Paths.Root, "config.json.corrupt-*").Length == 1);

        SetMock(c);
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ 2. 模板

    private static async Task TestTemplatesAsync(Ctx c)
    {
        Console.WriteLine("\n[2] 内置模板与模板覆盖");
        Check("模板一默认文件已释放到数据目录", File.Exists(Path.Combine(c.Paths.TemplatesDir, "template1.md")));
        Check("模板二默认文件已释放到数据目录", File.Exists(Path.Combine(c.Paths.TemplatesDir, "template2.md")));
        Check("对比提示词默认文件已释放到数据目录", File.Exists(Path.Combine(c.Paths.TemplatesDir, "compare.md")));

        var t1 = c.Templates.GetTemplate(TemplateIds.Template1);
        Check("模板一名称与描述完整", t1.Name.Contains("模板一") && t1.Description.Contains("CCFA"), $"name={t1.Name}, desc={t1.Description}");
        Check("模板一覆盖 CCFA 审读九节与主张—证据矩阵",
            t1.Prompt.Contains("CCFA-Skills v0.13.0") &&
            new[]
            {
                "## 1. 审读范围与材料核验", "## 2. 总体结论与关键理由", "## 3. 摘要、问题与贡献拆解",
                "## 4. 方法机制与主张—证据矩阵", "## 5. 实验、证明与可复核性", "## 6. 主要问题与严重程度",
                "## 7. 新颖性与相关工作定位", "## 8. 作者关键问题与复现要点", "## 9. 原文依据索引"
            }.All(h => t1.Prompt.Contains(h)));
        Check("模板一要求证据等级与来源定位", t1.Prompt.Contains("[A 原文明确]") && t1.Prompt.Contains("[B 表格计算]") &&
                                          t1.Prompt.Contains("[C 推断]") && t1.Prompt.Contains("[D 未说明]") && t1.Prompt.Contains("原文定位"));

        var t2 = c.Templates.GetTemplate(TemplateIds.Template2);
        Check("模板二在模板一基础上追加架构图、阶段表与复现蓝图",
            t2.Prompt.Contains("CCFA-Skills v0.13.0") && t2.Prompt.Contains("审读范围与材料核验") &&
            t2.Prompt.Contains("模型架构图（Mermaid）") && t2.Prompt.Contains("各阶段输入输出与特征变化表") &&
            t2.Prompt.Contains("复现实验蓝图"), "template2.md 缺少预期章节");
        Check("模板二要求 mermaid 代码块", t2.Prompt.Contains("`mermaid` 代码块") && t2.Prompt.Contains("flowchart"));
        Check("模板二要求明确各阶段输入输出与特征变化", t2.Prompt.Contains("输入（含形状）") && t2.Prompt.Contains("输出（含形状）") && t2.Prompt.Contains("特征变化与作用"));

        var cmp = await c.Templates.GetComparePromptAsync();
        Check("对比提示词复用 CCFA 跨论文对比方法",
            cmp.Contains("CCFA-Skills v0.13.0") && cmp.Contains("对比范围与冻结的对比契约") && cmp.Contains("总体对比结论") &&
            cmp.Contains("主张、问题与方法机制对齐") && cmp.Contains("证据与实验可比性矩阵") && cmp.Contains("关键差异与不可比项") &&
            cmp.Contains("问题与差异台账") && cmp.Contains("置信度与可比性说明") && cmp.Contains("研究启示与后续核验建议") &&
            cmp.Contains("原文依据索引"), "compare.md 缺少预期章节");
        Check("对比提示词要求相对比较/绝对成熟度分开并标注不可比",
            cmp.Contains("相对比较") && cmp.Contains("绝对成熟度") && cmp.Contains("不可比") && cmp.Contains("冻结"));
        Check("模板归属 CCFA 技能清单", c.Templates.GetCcfaSkills(TemplateIds.Template1).Contains("ccf-paper-reviewer") &&
                                     c.Templates.GetCcfaSkills(TemplateIds.Template2).Contains("ccf-visual-composer") &&
                                     c.Templates.GetCcfaSkills("compare").Contains("ccf-integrity-auditor") &&
                                     c.Templates.GetCcfaSkills(TemplateIds.Custom).Count == 0);

        var custom = c.Templates.GetTemplate(TemplateIds.Custom);
        Check("自定义模板无内置提示词", custom.Id == "custom" && custom.Prompt == "" && !custom.IsBuiltIn);

        // 数据目录同名文件覆盖内置模板
        var t1Path = Path.Combine(c.Paths.TemplatesDir, "template1.md");
        var original = File.ReadAllText(t1Path, Encoding.UTF8);
        File.WriteAllText(t1Path, "# 自定义覆盖模板\n\n输出标记：【模板覆盖生效】", new UTF8Encoding(false));
        Check("数据目录 template1.md 可覆盖内置模板", c.Templates.GetTemplate(TemplateIds.Template1).Prompt.Contains("模板覆盖生效"));
        Check("自定义模板在状态中被标记为 customized", c.Templates.GetStatus(TemplateIds.Template1).IsCustomized &&
                                              c.Templates.GetStatus(TemplateIds.Template1).Footer.Contains("已自定义"));
        var restored = c.Templates.RestoreDefault(TemplateIds.Template1);
        Check("恢复默认后重新读取 CCFA 模板内容且自定义版本已备份",
            c.Templates.GetTemplate(TemplateIds.Template1).Prompt.Contains("审读范围与材料核验") &&
            restored.Status == "default" && !string.IsNullOrEmpty(restored.BackupFile) &&
            File.Exists(Path.Combine(c.Paths.TemplatesDir, restored.BackupFile!)) &&
            File.ReadAllText(Path.Combine(c.Paths.TemplatesDir, restored.BackupFile!), Encoding.UTF8).Contains("模板覆盖生效"),
            $"backup={restored.BackupFile}");
        Check("RestoreDefault 写入 *.custom-backup-*.md 备份",
            Directory.GetFiles(c.Paths.TemplatesDir, "template1.custom-backup-*.md").Length == 1);
        File.WriteAllText(t1Path, original, new UTF8Encoding(false));
        Check("恢复后重新读取内置模板内容", c.Templates.GetTemplate(TemplateIds.Template1).Prompt.Contains("审读范围与材料核验"));
        Check("PreviewTemplate 返回模板全文", c.Templates.PreviewTemplate(TemplateIds.Template2).Contains("模型架构图（Mermaid）"));
        Check("未知模板 id 回退为自定义", c.Templates.GetTemplate("nope").Id == "custom");
    }

    // ------------------------------------------------------------------ 3. 论文导入解析

    private static async Task TestParsingAsync(Ctx c)
    {
        Console.WriteLine("\n[3] 论文导入与解析（TXT / MD / DOCX / PDF）");

        // ---- TXT
        var txtPath = Path.Combine(c.SamplesDir, "dual-temporal-survey.txt");
        var txt = """
            Dual-Temporal Remote Sensing Object Detection: A Survey

            Alice Zhang, Bob Li, Carol Wang

            2023

            Abstract: This paper studies dual-temporal remote sensing object detection and change-aware fusion for optical satellite images. We review datasets, backbones and evaluation protocols.

            Keywords: remote sensing; object detection; change detection

            1. Introduction
            Dual-temporal images are pairs of co-registered images acquired at different times. Object detection on such pairs requires detecting targets and judging changes.

            2. Method
            We propose a Siamese backbone with a cross-temporal fusion module to feed dual-temporal data into the detector.

            3. Experiments
            Experiments on LEVIR-CD and a self-built dataset show consistent improvements over single-temporal baselines.

            4. Conclusion
            Dual-temporal input improves change-aware detection when registration is reliable.
            """;
        await File.WriteAllTextAsync(txtPath, txt, new UTF8Encoding(false));
        c.TxtPaper = await ImportAsync(c, txtPath);
        Console.WriteLine($"    TXT → 标题：{c.TxtPaper.Title}｜作者：{c.TxtPaper.AuthorLine}｜年份：{c.TxtPaper.Year}｜章节：{c.TxtPaper.Sections.Count}");
        Check("TXT 导入成功且标题正确", c.TxtPaper.Title.Contains("Dual-Temporal Remote Sensing Object Detection"), c.TxtPaper.Title);
        Check("TXT 提取作者", c.TxtPaper.Authors.Count >= 2 && c.TxtPaper.AuthorLine.Contains("Alice"), c.TxtPaper.AuthorLine);
        Check("TXT 提取年份", c.TxtPaper.Year == "2023", c.TxtPaper.Year ?? "null");
        Check("TXT 提取摘要", (c.TxtPaper.Abstract ?? "").Contains("dual-temporal remote sensing"), c.TxtPaper.Abstract ?? "null");
        Check("TXT 拆分章节结构", c.TxtPaper.Sections.Count >= 2 && c.TxtPaper.Sections.Any(s => s.Heading.Contains("Introduction")),
            string.Join(" | ", c.TxtPaper.Sections.Select(s => s.Heading)));
        Check("TXT 正文与统计", c.TxtPaper.FullText.Contains("cross-temporal fusion module") && c.TxtPaper.WordCount > 50 && c.TxtPaper.FileType == "TXT");
        Check("TXT 解析备注", (c.TxtPaper.ParserNotes ?? "").Length > 0);

        // ---- Markdown（YAML front matter + 标题层级）
        var mdPath = Path.Combine(c.SamplesDir, "siamese-transformers.md");
        var md = """
            ---
            title: "Dual-Temporal Change Detection with Siamese Transformers"
            authors: "D. Chen, E. Liu"
            year: 2024
            arxiv: 2401.01234
            doi: 10.1109/TGRS.2024.1234567
            ---

            # 1. Introduction

            Change detection from bi-temporal images is formulated as a dense prediction task. We feed two dates into a shared transformer encoder.

            ## 2. Related Work

            Prior work concatenates channels or uses Siamese CNNs.

            ## 3. Method

            The two dates are tokenized separately and fused by cross-temporal attention.

            ## 4. Experiments

            We evaluate on LEVIR-CD and WHU-CD with F1 and IoU.
            """;
        await File.WriteAllTextAsync(mdPath, md, new UTF8Encoding(false));
        c.MdPaper = await ImportAsync(c, mdPath);
        Console.WriteLine($"    MD  → 标题：{c.MdPaper.Title}｜年份：{c.MdPaper.Year}｜arXiv：{c.MdPaper.ArxivId}｜DOI：{c.MdPaper.Doi}｜章节：{c.MdPaper.Sections.Count}");
        Check("MD front matter 标题", c.MdPaper.Title == "Dual-Temporal Change Detection with Siamese Transformers", c.MdPaper.Title);
        Check("MD front matter 元数据（年份/arXiv/DOI/作者）",
            c.MdPaper.Year == "2024" && c.MdPaper.ArxivId == "2401.01234" &&
            (c.MdPaper.Doi ?? "").Contains("10.1109/TGRS.2024.1234567") && c.MdPaper.Authors.Count == 2,
            $"year={c.MdPaper.Year}, arxiv={c.MdPaper.ArxivId}, doi={c.MdPaper.Doi}, authors={c.MdPaper.Authors.Count}");
        Check("MD 按标题层级拆分章节", c.MdPaper.Sections.Count >= 3 && c.MdPaper.Sections.Any(s => s.Heading.Contains("Method")),
            string.Join(" | ", c.MdPaper.Sections.Select(s => s.Heading)));
        Check("MD 正文不含 front matter", c.MdPaper.FullText.Contains("cross-temporal attention") && !c.MdPaper.FullText.Contains("title: \"Dual-Temporal"));

        // ---- DOCX
        var docxPath = Path.Combine(c.SamplesDir, "docx-sample.docx");
        BuildDocx(docxPath);
        c.DocxPaper = await ImportAsync(c, docxPath);
        Console.WriteLine($"    DOCX → 标题：{c.DocxPaper.Title}｜作者：{c.DocxPaper.AuthorLine}｜章节：{c.DocxPaper.Sections.Count}");
        Check("DOCX 标题样式识别标题", c.DocxPaper.Title.Contains("双时相遥感目标检测 DOCX 样本文档"), c.DocxPaper.Title);
        Check("DOCX 提取作者（不把标题误判为作者）",
            c.DocxPaper.Authors.Count == 3 && c.DocxPaper.AuthorLine.Contains("张三") && c.DocxPaper.Authors.Contains("李四") && c.DocxPaper.Authors.Contains("王五") &&
            !c.DocxPaper.Authors.Any(a => a.Contains("样本文档")),
            c.DocxPaper.AuthorLine);
        Check("DOCX 提取摘要", (c.DocxPaper.Abstract ?? "").Contains("跨时相融合模块"), c.DocxPaper.Abstract ?? "null");
        Check("DOCX 按 Heading 样式拆分章节", c.DocxPaper.Sections.Count >= 3 &&
            c.DocxPaper.Sections.Any(s => s.Heading.Contains("Method")) && c.DocxPaper.Sections.Any(s => s.Heading.Contains("Experiments")),
            string.Join(" | ", c.DocxPaper.Sections.Select(s => s.Heading)));
        Check("DOCX 正文与解析备注", c.DocxPaper.FullText.Contains("cross-temporal fusion module") && (c.DocxPaper.ParserNotes ?? "").Contains("DOCX") && c.DocxPaper.FileType == "DOCX");

        // ---- PDF（手写最小合法 PDF，经 PdfPig 提取）
        var pdfPath = Path.Combine(c.SamplesDir, "pdf-sample.pdf");
        File.WriteAllBytes(pdfPath, BuildPdf(new[]
        {
            "Dual-Temporal Remote Sensing Object Detection",
            "Alice Zhang, Bob Li",
            "Abstract",
            "This paper studies dual-temporal remote sensing object detection with change-aware fusion.",
            "1. Introduction",
            "Dual-temporal images are fed into a Siamese detector for object detection.",
            "2. Method",
            "We propose a cross-temporal fusion module for dual-temporal inputs.",
            "3. Experiments",
            "Experiments on the LEVIR-CD benchmark show improvements over baselines.",
            "4. Conclusion",
            "Dual-temporal input improves change-aware detection performance."
        }));
        c.PdfPaper = await ImportAsync(c, pdfPath);
        Console.WriteLine($"    PDF  → 标题：{c.PdfPaper.Title}｜页数：{c.PdfPaper.PageCount}｜章节：{c.PdfPaper.Sections.Count}");
        Check("PDF 导入并统计页数", c.PdfPaper.PageCount == 1 && c.PdfPaper.FileType == "PDF");
        Check("PDF 提取正文（PdfPig）", c.PdfPaper.FullText.Contains("Siamese detector") && c.PdfPaper.FullText.Contains("cross-temporal fusion module"));
        Check("PDF 识别标题与章节", c.PdfPaper.Title.Contains("Dual-Temporal") && c.PdfPaper.Sections.Count >= 2 && (c.PdfPaper.ParserNotes ?? "").Contains("PdfPig"),
            $"title={c.PdfPaper.Title}; sections={string.Join(" | ", c.PdfPaper.Sections.Select(s => s.Heading))}");

        // ---- 异常输入
        Check("不支持的扩展名被拒绝", await RejectsImportAsync(c, "malware.exe", new byte[] { 0x4d, 0x5a, 0x90 }));
        Check("空文本文件被拒绝", await RejectsImportAsync(c, "empty.txt", Array.Empty<byte>()));
        Check("损坏的 PDF 被拒绝并给出中文原因", await RejectsImportAsync(c, "broken.pdf", Encoding.ASCII.GetBytes("%PDF-1.4 broken")));
        Check("损坏的 DOCX 被拒绝", await RejectsImportAsync(c, "broken.docx", Encoding.ASCII.GetBytes("not a zip")));

        // ---- 长文本（用于分块测试）
        var sb = new StringBuilder();
        sb.AppendLine("Long Paper on Dual-Temporal Detection with Chunking");
        sb.AppendLine("Eve Zhou, Frank Wu");
        sb.AppendLine("2024");
        sb.AppendLine();
        sb.AppendLine("Abstract: A long synthetic paper used to exercise map-reduce chunking across multiple windows.");
        for (var sec = 1; sec <= 6; sec++)
        {
            sb.AppendLine();
            sb.AppendLine($"{sec}. Section {sec} of the Long Paper");
            for (var p = 0; p < 8; p++)
                sb.AppendLine($"Paragraph {p + 1} of section {sec}: dual-temporal observations are aligned and fused before detection, " +
                              "and the detector predicts boxes and change labels on the fused representation. " +
                              "This synthetic sentence is repeated to exceed the configured single-call input window.");
        }
        var longPath = Path.Combine(c.SamplesDir, "long-paper.txt");
        await File.WriteAllTextAsync(longPath, sb.ToString(), new UTF8Encoding(false));
        c.LongPaper = await ImportAsync(c, longPath);
        Check("长论文导入（用于分块）", c.LongPaper.CharCount > 4500, $"chars={c.LongPaper.CharCount}");

        // ---- 论文库持久化
        var list = await c.Papers.ListAsync();
        Check("论文库列出全部 5 篇论文", list.Count == 5, $"count={list.Count}");
        Check("论文记录持久化为 papers/{id}/paper.json", File.Exists(Path.Combine(c.Paths.PapersDir, c.TxtPaper.Id, "paper.json")));
        Check("论文原文副本已保存并可定位", File.Exists(c.Papers.GetOriginalFilePath(c.TxtPaper)) && File.Exists(c.Papers.GetOriginalFilePath(c.PdfPaper)));
        var got = await c.Papers.GetAsync(c.DocxPaper.Id);
        Check("按 ID 重新读取论文记录", got is not null && got.Title == c.DocxPaper.Title && got.FullText.Length == c.DocxPaper.FullText.Length);
        Check("读取不存在的论文返回 null", await c.Papers.GetAsync(AppPaths.NewId()) is null);

        // 删除
        var tmpPath = Path.Combine(c.SamplesDir, "to-delete.txt");
        await File.WriteAllTextAsync(tmpPath, "Temporary Paper\n\nAbstract: will be deleted.\n", new UTF8Encoding(false));
        var tmpRec = await ImportAsync(c, tmpPath);
        Check("导入待删除论文后共 6 篇", (await c.Papers.ListAsync()).Count == 6);
        var deleted = await c.Papers.DeleteAsync(tmpRec.Id);
        Check("删除论文成功且目录被移除", deleted && !Directory.Exists(Path.Combine(c.Paths.PapersDir, tmpRec.Id)));
        Check("删除后论文库恢复为 5 篇", (await c.Papers.ListAsync()).Count == 5);
        Check("重复删除返回 false", !await c.Papers.DeleteAsync(tmpRec.Id));
    }

    private static async Task<PaperRecord> ImportAsync(Ctx c, string path)
    {
        await using var fs = File.OpenRead(path);
        return await c.Papers.ImportAsync(fs, Path.GetFileName(path));
    }

    private static async Task<bool> RejectsImportAsync(Ctx c, string fileName, byte[] data)
    {
        try
        {
            using var ms = new MemoryStream(data);
            await c.Papers.ImportAsync(ms, fileName);
            return false;
        }
        catch (PaperImportException)
        {
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ 样本文件构造

    private static void BuildDocx(string path)
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        static XElement Para(XNamespace w, string text, string? style = null)
        {
            var p = new XElement(w + "p");
            if (style is not null)
                p.Add(new XElement(w + "pPr", new XElement(w + "pStyle", new XAttribute(w + "val", style))));
            var r = new XElement(w + "r",
                new XElement(w + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text));
            p.Add(r);
            return p;
        }

        var body = new XElement(w + "body",
            Para(w, "双时相遥感目标检测 DOCX 样本文档", "Title"),
            Para(w, "张三, 李四, 王五"),
            Para(w, "Abstract: 本文研究双时相遥感影像中的目标检测与变化感知，提出跨时相融合模块并验证其有效性。"),
            Para(w, "1 Introduction", "Heading1"),
            Para(w, "Dual-temporal images are fed into a Siamese detector for change-aware object detection."),
            Para(w, "2 Method", "Heading1"),
            Para(w, "We propose a cross-temporal fusion module and a change-aware detection head."),
            Para(w, "3 Experiments", "Heading1"),
            Para(w, "Experiments on the LEVIR-CD benchmark show clear improvements over single-temporal baselines."),
            Para(w, "4 Conclusion", "Heading1"),
            Para(w, "The proposed method improves detection performance with dual-temporal input."));

        var doc = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(w + "document", new XAttribute(XNamespace.Xmlns + "w", w.NamespaceName), body));

        var contentTypes = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                           "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                           "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                           "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
                           "</Types>";
        var rels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                   "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
                   "</Relationships>";

        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        AddZipEntry(zip, "[Content_Types].xml", contentTypes);
        AddZipEntry(zip, "_rels/.rels", rels);
        AddZipEntry(zip, "word/document.xml", doc.ToString(SaveOptions.DisableFormatting));
    }

    private static void AddZipEntry(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string EscapePdfText(string text)
        => text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

    /// <summary>构造一个单页、Helvetica 字体、逐行 Tj 的合法 PDF（含正确 xref 偏移）。</summary>
    private static byte[] BuildPdf(string[] lines)
    {
        var content = new StringBuilder();
        content.Append("BT\n/F1 11 Tf\n72 740 Td\n");
        foreach (var line in lines)
            content.Append('(').Append(EscapePdfText(line)).Append(") Tj\n0 -16 Td\n");
        content.Append("ET\n");
        var contentBytes = Encoding.ASCII.GetBytes(content.ToString());

        var objects = new List<byte[]>
        {
            Encoding.ASCII.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"),
            Encoding.ASCII.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            Encoding.ASCII.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>"),
            Concat(Encoding.ASCII.GetBytes($"<< /Length {contentBytes.Length} >>\nstream\n"), contentBytes, Encoding.ASCII.GetBytes("endstream")),
            Encoding.ASCII.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>")
        };

        using var ms = new MemoryStream();
        void Write(string s) => ms.Write(Encoding.ASCII.GetBytes(s));
        Write("%PDF-1.4\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            Write($"{i + 1} 0 obj\n");
            ms.Write(objects[i], 0, objects[i].Length);
            Write("\nendobj\n");
        }
        var xrefOffset = ms.Position;
        Write($"xref\n0 {objects.Count + 1}\n");
        Write("0000000000 65535 f \n");
        foreach (var off in offsets)
            Write($"{off:D10} 00000 n \n");
        Write($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return ms.ToArray();
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var total = parts.Sum(p => p.Length);
        var result = new byte[total];
        var pos = 0;
        foreach (var p in parts)
        {
            Buffer.BlockCopy(p, 0, result, pos, p.Length);
            pos += p.Length;
        }
        return result;
    }
}
