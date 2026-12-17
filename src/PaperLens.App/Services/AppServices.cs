using PaperLens.Core.Services;
using PaperLens.Core.Services.Netdisk;
using PaperLens.Core.Services.Updates;

namespace PaperLens.App.Services;

/// <summary>应用级服务容器：把所有核心服务注入到界面层（数据目录、配置、论文库、技能、分析、任务、导出、工作区、CCFA、追问、笔记同步、更新）。</summary>
public sealed class AppServices
{
    public AppPaths Paths { get; }
    public FileLog Log { get; }
    public ConfigService Config { get; }
    public TemplateService Templates { get; }
    public SkillService Skills { get; }
    public LlmClient Llm { get; }
    public PaperLibraryService Papers { get; }
    public ResultService Results { get; }
    public AnalysisService Analysis { get; }
    public TaskService Tasks { get; }
    public ExportService Exports { get; }
    public CcfaPackService Ccfa { get; }
    public WorkspaceService Workspace { get; }
    public FollowUpService FollowUp { get; }
    public NoteStore NoteStore { get; }
    public NoteService Notes { get; }
    public BaiduAuthService BaiduAuth { get; }
    public BaiduNetdiskClient Netdisk { get; }
    public SyncService Sync { get; }
    public UpdateService Update { get; }
    public UpdateCoordinator Updates { get; }
    public FolderPickerService FolderPicker { get; }

    public AppServices(AppPaths paths, FileLog log, ConfigService config, TemplateService templates, SkillService skills,
        LlmClient llm, PaperLibraryService papers, ResultService results, AnalysisService analysis, TaskService tasks, ExportService exports,
        CcfaPackService ccfa, WorkspaceService workspace, FollowUpService followUp, NoteStore noteStore, NoteService notes,
        BaiduAuthService baiduAuth, BaiduNetdiskClient netdisk, SyncService sync, UpdateService update, UpdateCoordinator updates,
        FolderPickerService folderPicker)
    {
        Paths = paths;
        Log = log;
        Config = config;
        Templates = templates;
        Skills = skills;
        Llm = llm;
        Papers = papers;
        Results = results;
        Analysis = analysis;
        Tasks = tasks;
        Exports = exports;
        Ccfa = ccfa;
        Workspace = workspace;
        FollowUp = followUp;
        NoteStore = noteStore;
        Notes = notes;
        BaiduAuth = baiduAuth;
        Netdisk = netdisk;
        Sync = sync;
        Update = update;
        Updates = updates;
        FolderPicker = folderPicker;
    }
}
