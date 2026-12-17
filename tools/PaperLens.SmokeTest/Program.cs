using System.Diagnostics;
using System.Text;
using PaperLens.Core.Models;
using PaperLens.Core.Services;

namespace PaperLens.SmokeTest;

/// <summary>
/// PaperLens 核心服务的端到端冒烟测试（控制台程序，不属于交付应用）。
/// 覆盖：配置与 DPAPI、模板、论文解析（TXT/MD/DOCX/PDF）、论文库、
/// 技能扫描与执行、单篇/多篇分析、任务队列（重试/取消/恢复）、
/// 导出（Markdown/Word/PDF）以及基于本机回环 HTTP 服务的 LLM 客户端行为。
/// 用法：dotnet run --project tools/PaperLens.SmokeTest -c Release
/// 指定 --keep 可保留临时数据目录以便查看。
/// </summary>
internal static partial class Program
{
    private static int _passed;
    private static int _failed;
    private static int _skipped;
    private static readonly List<string> Failures = new();

    internal sealed class Ctx
    {
        public AppPaths Paths = null!;
        public FileLog Log = null!;
        public ConfigService Config = null!;
        public TemplateService Templates = null!;
        public SkillService Skills = null!;
        public LlmClient Llm = null!;
        public PaperLibraryService Papers = null!;
        public ResultService Results = null!;
        public AnalysisService Analysis = null!;
        public ExportService Exports = null!;
        public string Root => Paths.Root;
        public string SamplesDir = "";
        public PaperRecord TxtPaper = null!;
        public PaperRecord MdPaper = null!;
        public PaperRecord DocxPaper = null!;
        public PaperRecord PdfPaper = null!;
        public PaperRecord LongPaper = null!;
    }

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        _ = args.Any(a => a == "--keep");
        try
        {
            MainAsync(args).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _failed++;
            Failures.Add("未捕获异常：" + ex.GetType().Name + "：" + ex.Message);
            Console.WriteLine("[FATAL] " + ex);
        }

        Console.WriteLine();
        Console.WriteLine($"==== 冒烟测试汇总：通过 {_passed}，失败 {_failed}，跳过 {_skipped} ====");
        if (_failed > 0)
        {
            foreach (var f in Failures) Console.WriteLine("  [FAIL] " + f);
            return 1;
        }
        return 0;
    }

    private static async Task MainAsync(string[] args)
    {
        var keep = args.Contains("--keep");
        var root = Path.Combine(Path.GetTempPath(), "paperlens-smoke-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        var paths = new AppPaths(root);
        var ctx = new Ctx
        {
            Paths = paths,
            Log = new FileLog(paths.LogsDir),
            Config = new ConfigService(paths, new FileLog(paths.LogsDir)),
            Templates = new TemplateService(paths, new FileLog(paths.LogsDir)),
            Skills = new SkillService(paths, new FileLog(paths.LogsDir)),
            Llm = new LlmClient(new FileLog(paths.LogsDir)),
            Papers = new PaperLibraryService(paths, new FileLog(paths.LogsDir)),
            Results = new ResultService(paths, new FileLog(paths.LogsDir)),
            Exports = new ExportService(paths, new FileLog(paths.LogsDir)),
            SamplesDir = Path.Combine(root, "samples")
        };
        // 各服务共享同一个 FileLog 也可以；这里为每个服务单独实例化仅用于避免测试间状态耦合。
        var sharedLog = new FileLog(paths.LogsDir);
        ctx.Log = sharedLog;
        ctx.Config = new ConfigService(paths, sharedLog);
        ctx.Templates = new TemplateService(paths, sharedLog);
        ctx.Skills = new SkillService(paths, sharedLog);
        ctx.Llm = new LlmClient(sharedLog);
        ctx.Papers = new PaperLibraryService(paths, sharedLog);
        ctx.Results = new ResultService(paths, sharedLog);
        ctx.Exports = new ExportService(paths, sharedLog);
        ctx.Analysis = new AnalysisService(ctx.Config, ctx.Papers, ctx.Results, ctx.Templates, ctx.Skills, ctx.Llm, sharedLog);
        ctx.Templates.EnsureDefaultFiles();
        Directory.CreateDirectory(ctx.SamplesDir);

        Console.WriteLine("PaperLens 冒烟测试");
        Console.WriteLine("数据目录：" + root);
        Console.WriteLine("Python：" + (FindPython() ?? "未找到（process 模式技能测试会被跳过）"));

        await TestConfigAsync(ctx);
        await TestTemplatesAsync(ctx);
        await TestParsingAsync(ctx);
        await TestSkillsAsync(ctx);
        await TestAnalysisAsync(ctx);
        await TestLlmHttpAsync(ctx);
        await TestTasksAsync(ctx);
        await TestExportsAsync(ctx);
        await TestCcfaPackAsync(ctx);
        await TestFollowUpAsync(ctx);
        await TestWorkspaceAsync(ctx);
        await TestNotesAsync(ctx);
        await TestNetdiskSyncAsync(ctx);
        await TestUpdateAsync(ctx);
        await TestUpdaterAsync(ctx);

        if (!keep)
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 文件仍被占用时忽略 */ }
        }
    }

    // ------------------------------------------------------------------ harness helpers

    private static void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine("  [PASS] " + name);
        }
        else
        {
            _failed++;
            var msg = string.IsNullOrWhiteSpace(detail) ? name : $"{name} —— {detail}";
            Failures.Add(msg);
            Console.WriteLine("  [FAIL] " + msg);
        }
    }

    private static void Skip(string name, string reason)
    {
        _skipped++;
        Console.WriteLine($"  [SKIP] {name}（{reason}）");
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (predicate()) return true;
            await Task.Delay(30);
        }
        return predicate();
    }

    /// <summary>把配置设为指定的 OpenAI 兼容接口（或 mock://demo）并保存。</summary>
    private static void SetModel(Ctx c, string baseUrl, string model, string apiKey, int retryCount = 2, bool useSkills = true)
    {
        var cfg = c.Config.Load();
        cfg.Model.BaseUrl = baseUrl;
        cfg.Model.Model = model;
        cfg.Model.ApiKey = apiKey;
        cfg.Model.ApiKeyProtected = "";
        if (apiKey.Length > 0) cfg.Model.ApiKeyProtected = "";
        cfg.Analysis.RetryCount = retryCount;
        cfg.Analysis.UseSkills = useSkills;
        // 通过 clearKey 再写入的方式确保密钥密文与内存一致
        if (apiKey.Length == 0) c.Config.Save(cfg, clearKey: true);
        else c.Config.Save(cfg);
        // 防止内存中的 ApiKey 被序列化：Save 只写 ApiKeyProtected（ApiKey 标记 JsonIgnore）
    }

    private static void SetMock(Ctx c, bool useSkills = true)
    {
        var cfg = c.Config.Load();
        cfg.Model.PresetId = "mock";
        cfg.Model.BaseUrl = "mock://demo";
        cfg.Model.Model = "mock-analyst";
        cfg.Model.ApiKey = "";
        cfg.Model.Temperature = 0.2;
        cfg.Model.MaxTokens = 4096;
        cfg.Model.TimeoutSeconds = 180;
        cfg.Model.MaxInputChars = 48000;
        cfg.Analysis.UseSkills = useSkills;
        cfg.Analysis.MaxChunks = 8;
        cfg.Analysis.RetryCount = 2;
        c.Config.Save(cfg, clearKey: true);
    }

    private static string? FindPython()
    {
        var env = Environment.GetEnvironmentVariable("PAPERLENS_PYTHON");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var exe in new[] { "python.exe", "python" })
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim().Trim('"'), exe);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { /* ignore invalid PATH entries */ }
            }
        }
        return null;
    }
}
