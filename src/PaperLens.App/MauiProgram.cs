using Microsoft.Extensions.Logging;
using PaperLens.App.Services;
using PaperLens.Core.Services;

namespace PaperLens.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        // 解析数据目录（--data-dir > PAPERLENS_DATA_DIR > portable.flag > %LOCALAPPDATA%\PaperLens）
        var args = Environment.GetCommandLineArgs();
        var paths = new AppPaths(AppPaths.ResolveDefaultRoot(args));
        var log = new FileLog(paths.LogsDir);
        log.Info($"==== 启动 {AppPaths.AppName} v{AppPaths.AppVersion}，数据目录：{paths.Root} ====");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            log.Error("未处理的异常（应用级）：" + (e.ExceptionObject?.ToString() ?? "未知"));
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            log.Warn("未观察到的任务异常：" + e.Exception?.GetBaseException().Message);
            e.SetObserved();
        };

        var templates = new TemplateService(paths, log);
        templates.EnsureDefaultFiles();

        var config = new ConfigService(paths, log);
        var skills = new SkillService(paths, log);
        var llm = new LlmClient(log);
        var papers = new PaperLibraryService(paths, log);
        var results = new ResultService(paths, log);
        var analysis = new AnalysisService(config, papers, results, templates, skills, llm, log);
        var tasks = new TaskService(paths, log, analysis);
        var exports = new ExportService(paths, log);

        var services = new AppServices(paths, log, config, templates, skills, llm, papers, results, analysis, tasks, exports);
        builder.Services.AddSingleton(services);
        return builder.Build();
    }
}
