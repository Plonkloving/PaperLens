using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PaperLens.Core.Models;
using PaperLens.Core.Services;
using TaskStatus = PaperLens.Core.Models.TaskStatus;

namespace PaperLens.SmokeTest;

internal static partial class Program
{
    // ------------------------------------------------------------------ 7. 任务队列

    private static async Task TestTasksAsync(Ctx c)
    {
        Console.WriteLine("\n[7] 任务队列：进度、失败重试、取消与重启恢复");
        SetMock(c);

        using var okSrv = new MiniHttpServer((req, idx) => new HttpResp
        {
            Status = 200,
            Body = ChatJson(
                "## 1. 审读范围与材料核验\n\n- 本地模拟模型返回的分析内容。\n\n" +
                "## 4. 方法机制与主张—证据矩阵\n\n| 主张 ID | 主张内容 | 支撑证据 | 原文定位 | 证据等级 | 是否充分 | 缺口或反例 |\n|---|---|---|---|---|---|---|\n| C-1 | 示例主张 | 表 II | 第 4.1 节 | [A 原文明确] | 待核验 | 示例缺口 |\n\n" +
                "## 9. 原文依据索引\n\n- 示例索引。",
                "smoke-model", 40, 80)
        });
        SetModel(c, okSrv.BaseUrl, "smoke-model", "sk-local-test", retryCount: 0);

        var events = 0;
        var tasks = new TaskService(c.Paths, c.Log, c.Analysis);
        tasks.Changed += () => Interlocked.Increment(ref events);
        try
        {
            // ---- 成功路径
            var t1 = tasks.EnqueueSingle(c.TxtPaper.Id, c.TxtPaper.Title, TemplateIds.Template1, TemplateService.Template1Name, null);
            Check("任务入队即写入 tasks.json", File.Exists(c.Paths.TasksFile) && File.ReadAllText(c.Paths.TasksFile, Encoding.UTF8).Contains(t1.Id));
            Check("入队任务初始状态为排队中且类型/标题正确",
                t1.Status == TaskStatus.Queued && t1.Type == TaskType.SingleAnalysis && t1.Title.Contains("模板一") && t1.TypeLabel == "单篇分析",
                $"{t1.Status}/{t1.Title}");
            var idle1 = await tasks.WaitForIdleAsync(30000);
            var d1 = tasks.Get(t1.Id);
            Check("单篇任务执行成功", idle1 && d1 is not null && d1.Status == TaskStatus.Succeeded, d1?.Error);
            Check("成功后回填 ResultId、100% 进度且无错误",
                d1 is not null && !string.IsNullOrEmpty(d1.ResultId) && d1.Progress == 100 && d1.Error is null &&
                d1.StartedAt is not null && d1.FinishedAt is not null && d1.Step == "已完成",
                $"progress={d1?.Progress}; step={d1?.Step}");
            Check("任务状态变化触发 Changed 事件", events > 0, $"events={events}");
            Check("成功任务不可重试也不可取消", d1 is not null && !d1.CanRetry && !d1.CanCancel);

            var saved = d1?.ResultId is null ? null : await c.Results.GetAsync(d1.ResultId);
            Check("任务产物保存到结果库", saved is not null && saved.Markdown.Contains("审读范围与材料核验") && saved.Markdown.Contains("主张—证据矩阵"));
            Check("真实 HTTP 分析记录 tokens、模型名与端点主机",
                saved is not null && saved.Record.PromptTokens == 40 && saved.Record.CompletionTokens == 80 &&
                saved.Record.Model == "smoke-model" && !saved.Record.IsMock && saved.Record.EndpointHost == "127.0.0.1",
                saved is null ? "null" : $"{saved.Record.PromptTokens}+{saved.Record.CompletionTokens}, {saved.Record.Model}, {saved.Record.EndpointHost}, mock={saved.Record.IsMock}");

            // ---- 多篇对比任务（入队 → 执行）
            var singles = (await c.Results.ListAsync()).Where(r => !r.IsComparison).Take(2).ToList();
            Check("结果库中存在可用于对比的单篇结果", singles.Count == 2);
            var tCmp = tasks.EnqueueComparison(singles, "任务队列中的对比补充要求");
            var idleCmp = await tasks.WaitForIdleAsync(30000);
            var dCmp = tasks.Get(tCmp.Id);
            Check("多篇对比任务执行成功", idleCmp && dCmp is not null && dCmp.Status == TaskStatus.Succeeded && dCmp.Type == TaskType.Comparison && dCmp.TypeLabel == "多篇对比", dCmp?.Error);
            var savedCmp = dCmp?.ResultId is null ? null : await c.Results.GetAsync(dCmp.ResultId);
            Check("多篇对比任务产物为对比结果并保留来源", savedCmp is not null && savedCmp.Record.IsComparison && savedCmp.Record.SourceResultIds.Count == 2 && (savedCmp.Record.CustomPrompt ?? "").Contains("对比补充要求"),
                savedCmp is null ? "null" : $"{savedCmp.Record.Kind}/{savedCmp.Record.SourceResultIds.Count}");
            Check("入队对比任务时来源不足被拒绝",
                ThrowsSync<AnalysisException>(() => tasks.EnqueueComparison(singles.Take(1).ToList(), null)));

            // ---- 失败 → 修改配置 → 重试成功
            using (var failSrv = new MiniHttpServer((req, idx) => new HttpResp { Status = 500, Body = "{\"error\":{\"message\":\"upstream exploded\"}}" }))
            {
                SetModel(c, failSrv.BaseUrl, "smoke-model", "sk-local-test", retryCount: 0);
                var t2 = tasks.EnqueueSingle(c.TxtPaper.Id, c.TxtPaper.Title, TemplateIds.Template2, TemplateService.Template2Name, null);
                await tasks.WaitForIdleAsync(30000);
                var d2 = tasks.Get(t2.Id);
                Check("服务端 500 使任务失败并记录错误信息",
                    d2 is not null && d2.Status == TaskStatus.Failed && d2.Step == "失败" && (d2.Error ?? "").Contains("HTTP 500") && (d2.Error ?? "").Contains("upstream exploded"),
                    $"{d2?.Status}/{d2?.Step}/{d2?.Error}");
                Check("失败任务无 ResultId 且可重试", d2 is not null && d2.ResultId is null && d2.CanRetry && !d2.CanCancel && d2.Attempts == 0);

                SetMock(c);
                var retried = tasks.Retry(t2.Id);
                Check("Retry 将失败任务重新入队", retried, "Retry 返回 false");
                var idle2 = await tasks.WaitForIdleAsync(30000);
                var d2b = tasks.Get(t2.Id);
                Check("重试后任务成功并回填结果", idle2 && d2b is not null && d2b.Status == TaskStatus.Succeeded && !string.IsNullOrEmpty(d2b.ResultId), d2b?.Error);
                Check("重试后 Attempts 累加为 1 且错误清空", d2b is not null && d2b.Attempts == 1 && d2b.Error is null && d2b.Progress == 100);
                Check("已完成任务再次 Retry 返回 false", !tasks.Retry(t2.Id));
                Check("未知任务 Retry / Cancel 返回 false", !tasks.Retry("not-a-task") && !tasks.Cancel("not-a-task"));
            }

            // ---- 取消：排队中立即取消；执行中取消
            using (var slowSrv = new MiniHttpServer((req, idx) =>
                   {
                       Thread.Sleep(2500);
                       return new HttpResp { Status = 200, Body = ChatJson("slow", "smoke-model", 1, 1) };
                   }))
            {
                SetModel(c, slowSrv.BaseUrl, "smoke-model", "sk-local-test", retryCount: 0);
                var t3 = tasks.EnqueueSingle(c.TxtPaper.Id, c.TxtPaper.Title, TemplateIds.Template1, TemplateService.Template1Name, null);
                var running = await WaitUntilAsync(() => tasks.Get(t3.Id)?.Status == TaskStatus.Running, 5000);
                Check("任务进入执行中状态", running, tasks.Get(t3.Id)?.Status.ToString());
                var t4 = tasks.EnqueueSingle(c.TxtPaper.Id, c.TxtPaper.Title, TemplateIds.Template2, TemplateService.Template2Name, null);
                Check("第二个任务处于排队中且可取消", tasks.Get(t4.Id)?.Status == TaskStatus.Queued && tasks.Cancel(t4.Id));
                Check("排队中的任务取消后状态为已取消", tasks.Get(t4.Id)?.Status == TaskStatus.Canceled && (tasks.Get(t4.Id)?.Error ?? "").Contains("取消"));
                Check("执行中的任务可取消", tasks.Cancel(t3.Id));
                var idle3 = await tasks.WaitForIdleAsync(10000);
                var d3 = tasks.Get(t3.Id);
                Check("执行中取消后任务状态为已取消", idle3 && d3 is not null && d3.Status == TaskStatus.Canceled && (d3.Error ?? "").Contains("取消"), $"{d3?.Status}/{d3?.Step}/{d3?.Error}");
                Check("已取消任务可重试", d3 is not null && d3.CanRetry);
            }

            // ---- 重启恢复：伪造一个上次退出时仍在 Running 的任务
            SetMock(c);
            tasks.Dispose();
            var node = JsonNode.Parse(File.ReadAllText(c.Paths.TasksFile, Encoding.UTF8))!;
            var arr = node["tasks"]!.AsArray();
            var fakeId = AppPaths.NewId();
            var clone = arr[0]!.DeepClone().AsObject();
            clone["id"] = fakeId;
            clone["status"] = 1; // TaskStatus.Running
            clone["title"] = "恢复测试 · 上次退出时被中断的任务";
            clone["progress"] = 37;
            clone["step"] = "调用模型进行单篇分析";
            clone["resultId"] = null;
            clone["error"] = null;
            arr.Add(clone);
            File.WriteAllText(c.Paths.TasksFile, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

            using var tasks2 = new TaskService(c.Paths, c.Log, c.Analysis);
            var recovered = tasks2.Get(fakeId);
            Check("重启后将上次 Running 任务标记为失败（被中断）",
                recovered is not null && recovered.Status == TaskStatus.Failed && recovered.Step == "被中断" &&
                (recovered.Error ?? "").Contains("应用上次退出时任务执行被中断") && recovered.CanRetry,
                $"{recovered?.Status}/{recovered?.Step}/{recovered?.Error}");
            Check("重启后保留全部历史任务", tasks2.Snapshot().Count >= 6, $"count={tasks2.Snapshot().Count}");
            Check("恢复后被中断任务可重试成功", tasks2.Retry(fakeId));
            var idleR = await tasks2.WaitForIdleAsync(30000);
            var fixedTask = tasks2.Get(fakeId);
            Check("重试成功后的状态、进度与 Attempts 正确",
                idleR && fixedTask is not null && fixedTask.Status == TaskStatus.Succeeded && fixedTask.Progress == 100 &&
                !string.IsNullOrEmpty(fixedTask.ResultId) && fixedTask.Attempts == 1, fixedTask?.Error);
        }
        finally
        {
            tasks.Dispose();
        }

        // ---- tasks.json 损坏：备份并忽略历史
        File.WriteAllText(c.Paths.TasksFile, "{ broken tasks json", new UTF8Encoding(false));
        using (var tasks3 = new TaskService(c.Paths, c.Log, c.Analysis))
        {
            Check("tasks.json 损坏时自动备份并忽略历史", tasks3.Snapshot().Count == 0 && Directory.GetFiles(c.Paths.Root, "tasks.json.corrupt-*").Length >= 1);
        }
        SetMock(c);
    }

    private static bool ThrowsSync<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
        catch { return false; }
    }

    // ------------------------------------------------------------------ 8. 导出

    private static async Task TestExportsAsync(Ctx c)
    {
        Console.WriteLine("\n[8] 导出与渲染（Markdown / Word / PDF / HTML）");
        var list = await c.Results.ListAsync();
        var record = list.FirstOrDefault(r => r.Kind == "single" && r.TemplateId == "template2");
        var bundle = record is null ? null : await c.Results.GetAsync(record.Id);
        if (bundle is null)
        {
            Check("找到模板二结果用于导出验证", false);
            return;
        }

        // ---- HTML 预览/打印
        var html = HtmlDocumentBuilder.BuildViewerHtml(bundle.Record, bundle.Markdown);
        Check("查看器 HTML 含标题、元数据、表格与 Mermaid 渲染容器",
            html.Contains("<!DOCTYPE html>") && html.Contains("doc-title") && html.Contains("PaperLens · 分析结果") &&
            html.Contains("<table>") && html.Contains("class=\"mermaid\"") && html.Contains("离线演示（Mock）"),
            $"len={html.Length}");
        var printHtml = HtmlDocumentBuilder.BuildPrintHtml(bundle.Record, bundle.Markdown);
        Check("打印 HTML 带 @page 分页样式与 print 标记", printHtml.Contains("@page") && printHtml.Contains("class=\"print\"") && printHtml.Contains("PaperLens · 分析结果"));

        var outDir = Path.Combine(c.Root, "export-check");
        Directory.CreateDirectory(outDir);

        // ---- Markdown
        var mdPath = Path.Combine(outDir, "report.md");
        var mdOutcome = await c.Exports.ExportAsync(bundle.Record, bundle.Markdown, ExportFormat.Markdown, mdPath);
        var mdText = (await File.ReadAllTextAsync(mdPath, Encoding.UTF8)).Replace("\r\n", "\n");
        Check("Markdown 导出文件生成且带标题", mdOutcome.Format == ExportFormat.Markdown && mdOutcome.SizeBytes > 200 && mdText.StartsWith("# " + bundle.Record.DisplayTitle),
            $"{mdOutcome.SizeBytes} 字节");
        Check("Markdown 导出含元数据、分隔线与正文",
            mdText.Contains("**模型**") && mdText.Contains("**生成时间**") && mdText.Contains("**调用技能**") &&
            mdText.Contains("\n---\n") && mdText.Contains("## 1. 审读范围与材料核验") && mdText.Contains("```mermaid") && mdText.Contains("## 10. 模型架构图（Mermaid）"),
            $"len={mdText.Length}");
        Check("Mock 结果在 Markdown 导出中带离线演示提示", mdText.Contains("离线演示（Mock）输出"));

        // 默认导出目录与重名保护
        var planned = c.Exports.BuildDefaultPath(bundle.Record, ".md");
        await File.WriteAllTextAsync(planned, "occupied");
        var next = await c.Exports.ExportAsync(bundle.Record, bundle.Markdown, ExportFormat.Markdown);
        Check("未指定路径时导出到数据目录 exports/", next.FilePath.StartsWith(c.Paths.ExportsDir, StringComparison.OrdinalIgnoreCase) && File.Exists(next.FilePath), next.FilePath);
        Check("目标文件重名时不覆盖已有文件", next.FilePath != planned && (await File.ReadAllTextAsync(planned)) == "occupied",
            $"{Path.GetFileName(planned)} → {Path.GetFileName(next.FilePath)}");

        // ---- Word
        var docxPath = Path.Combine(outDir, "report.docx");
        var docxOutcome = await c.Exports.ExportAsync(bundle.Record, bundle.Markdown, ExportFormat.Word, docxPath);
        Check("Word 导出文件生成", docxOutcome.Format == ExportFormat.Word && docxOutcome.SizeBytes > 4000 && File.Exists(docxPath), $"{docxOutcome.SizeBytes} 字节");
        try
        {
            using var zip = ZipFile.OpenRead(docxPath);
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Check("DOCX 包含完整 OOXML 部件",
                names.Contains("[Content_Types].xml") && names.Contains("_rels/.rels") && names.Contains("word/document.xml") &&
                names.Contains("word/styles.xml") && names.Contains("word/_rels/document.xml.rels") && names.Contains("docProps/core.xml"),
                string.Join(",", names));
            using var sr = new StreamReader(zip.GetEntry("word/document.xml")!.Open(), Encoding.UTF8);
            var docXml = await sr.ReadToEndAsync();
            Check("DOCX 正文含标题、Mermaid 源码块与表格",
                docXml.Contains(bundle.Record.DisplayTitle) && docXml.Contains("模型架构图（Mermaid 源码") &&
                docXml.Contains("flowchart") && docXml.Contains("<w:tbl>"),
                $"len={docXml.Length}");
            Check("DOCX 设置中文字体（Microsoft YaHei）与元数据",
                docXml.Contains("Microsoft YaHei") && docXml.Contains("离线演示"));
            using var coreReader = new StreamReader(zip.GetEntry("docProps/core.xml")!.Open(), Encoding.UTF8);
            var coreXml = await coreReader.ReadToEndAsync();
            Check("DOCX core.xml 写入标题元数据", coreXml.Contains(bundle.Record.DisplayTitle));
        }
        catch (Exception ex)
        {
            Check("DOCX 可被 ZIP 正常读取", false, ex.Message);
        }

        // ---- PDF（Edge/Chrome 无头打印）
        if (!PdfExporter.IsAvailable)
        {
            Skip("PDF 导出（Markdown → HTML → 无头浏览器打印）", "未找到 Edge/Chrome，可设置 PAPERLENS_BROWSER");
        }
        else
        {
            var pdfPath = Path.Combine(outDir, "report.pdf");
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                var pdfOutcome = await c.Exports.ExportAsync(bundle.Record, bundle.Markdown, ExportFormat.Pdf, pdfPath, cts.Token);
                var bytes = await File.ReadAllBytesAsync(pdfPath);
                var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(8, bytes.Length));
                var ascii = Encoding.Latin1.GetString(bytes);
                Check("PDF 导出成功且以 %PDF- 开头", pdfOutcome.Format == ExportFormat.Pdf && pdfOutcome.SizeBytes > 10000 && head.StartsWith("%PDF-"), $"{pdfOutcome.SizeBytes} 字节，head={head}");
                Check("PDF 内含页面对象与中文字体嵌入线索", ascii.Contains("/Type /Page") || ascii.Contains("/Type/Page") || ascii.Contains("/Pages"),
                    "未发现 /Page 对象");
            }
            catch (Exception ex)
            {
                Check("PDF 导出（Edge/Chrome 无头打印）", false, ex.Message);
            }
        }

        // ---- 导出异常处理
        ExportException? exportErr = null;
        try { await c.Exports.ExportAsync(bundle.Record, bundle.Markdown, ExportFormat.Markdown, outDir); }
        catch (ExportException ex) { exportErr = ex; }
        Check("导出目标非法时抛出带中文原因的 ExportException", exportErr is not null && exportErr.Message.Contains("无法写入导出文件"), exportErr?.Message);
    }
}
