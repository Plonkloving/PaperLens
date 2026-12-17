using Microsoft.Extensions.Logging;
using PaperLens.App.Services;
using PaperLens.Core.Services;
using PaperLens.Core.Services.Netdisk;
using PaperLens.Core.Services.Updates;

namespace PaperLens.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        // 解析数据目录（--data-dir > PAPERLENS_DATA_DIR > portable.flag > workspace.json 引导 > %LOCALAPPDATA%\PaperLens）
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

        // CCFA 提示词包、工作区、追问/复现
        var ccfa = CcfaPackService.Instance;
        var workspace = new WorkspaceService(paths, log);
        try { workspace.EnsureMeta(); }
        catch (Exception ex) { log.Warn("写入工作区元数据失败：" + ex.Message); }
        var followUp = new FollowUpService(paths, config, results, papers, llm, log, ccfa);

        // 笔记与百度网盘同步（授权信息固定存放在本机 %LOCALAPPDATA%\PaperLens\secure\auth.dat，不随工作区移动）
        var noteStore = new NoteStore(paths, log);
        var notes = new NoteService(paths, results, noteStore, log);
        var baiduAuth = new BaiduAuthService(AppPaths.SyncAuthFile, log);
        var netdisk = new BaiduNetdiskClient();
        var sync = new SyncService(paths, config, noteStore, baiduAuth, netdisk, log);

        // 应用内增量更新
        var update = new UpdateService(paths, config, log);
        var updates = new UpdateCoordinator(config, update, log);
        var folderPicker = new FolderPickerService(log);

        var services = new AppServices(paths, log, config, templates, skills, llm, papers, results, analysis, tasks, exports,
            ccfa, workspace, followUp, noteStore, notes, baiduAuth, netdisk, sync, update, updates, folderPicker);
        builder.Services.AddSingleton(services);
        return builder.Build();
    }
}
