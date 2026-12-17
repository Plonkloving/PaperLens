using PaperLens.Core.Services;

namespace PaperLens.App.Services;

/// <summary>应用级服务容器：把所有核心服务注入到界面层（数据目录、配置、论文库、技能、分析、任务、导出）。</summary>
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

    public AppServices(AppPaths paths, FileLog log, ConfigService config, TemplateService templates, SkillService skills,
        LlmClient llm, PaperLibraryService papers, ResultService results, AnalysisService analysis, TaskService tasks, ExportService exports)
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
    }
}
