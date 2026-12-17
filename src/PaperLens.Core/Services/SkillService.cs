using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

/// <summary>一次任务选中的技能及执行结果（失败只记录警告，不阻断分析）。</summary>
public sealed class SkillSelection
{
    public List<SkillRunResult> Results { get; set; } = new();
    public List<string> Warnings { get; set; } = new();

    public bool AnyUsed => Results.Count > 0;

    public string? Notes
    {
        get
        {
            if (Results.Count == 0 && Warnings.Count == 0) return null;
            var parts = new List<string>();
            if (Results.Count > 0) parts.Add("已调用：" + string.Join("、", Results.Select(r => r.Skill.Name)));
            if (Warnings.Count > 0) parts.Add("未生效：" + string.Join("；", Warnings));
            return string.Join("｜", parts);
        }
    }
}

public sealed class SkillRunContext
{
    public TaskType TaskType { get; set; } = TaskType.SingleAnalysis;
    public string TemplateId { get; set; } = "";
    public string TemplateName { get; set; } = "";
    public string? CustomPrompt { get; set; }
    public List<PaperRecord> Papers { get; set; } = new();
    public List<string> PaperTitles { get; set; } = new();
}

/// <summary>
/// 论文阅读技能中心：扫描内置、数据目录、额外目录与本机已安装（~/.workbuddy-ai/skills）的 skills。
/// 两种调用方式：prompt（把 SKILL.md 正文注入系统提示词）、process（外部命令 JSON stdin/stdout）。
/// </summary>
public sealed class SkillService
{
    public const string OriginBuiltin = "builtin";
    public const string OriginUserData = "user-data";
    public const string OriginExtra = "extra";
    public const string OriginInstalled = "installed";

    private static readonly string[] PaperKeywords =
    {
        "paper", "arxiv", "scholar", "literature", "citation", "bibtex", "abstract", "manuscript", "research",
        "论文", "文献", "精读", "学术", "综述", "读论文", "引文", "期刊", "会议"
    };

    private readonly AppPaths _paths;
    private readonly FileLog _log;

    /// <summary>v1.0.0 内置的旧默认提示词技能；升级到 CCFA 默认后从工作区 builtin-skills/ 清理，避免旧提示词继续注入。</summary>
    public static readonly string[] LegacyBuiltinFolderNames = { "benchmark-focus", "evidence-audit", "architecture-mapper" };

    public SkillService(AppPaths paths, FileLog log)
    {
        _paths = paths;
        _log = log;
        try { EnsureBuiltinFiles(); }
        catch (Exception ex) { _log.Warn("释放内置技能文件失败：" + ex.Message); }
        try { RemoveLegacyBuiltinSkills(); }
        catch (Exception ex) { _log.Warn("清理旧内置技能失败：" + ex.Message); }
    }

    /// <summary>移除 v1.0.0 遗留在工作区 builtin-skills/ 的旧默认提示词技能（用户自制/已安装技能不受影响）。</summary>
    public void RemoveLegacyBuiltinSkills()
    {
        foreach (var folder in LegacyBuiltinFolderNames)
        {
            var dir = Path.Combine(_paths.BuiltinSkillsDir, folder);
            if (!Directory.Exists(dir)) continue;
            try
            {
                Directory.Delete(dir, recursive: true);
                _log.Info("已移除 v1.0.0 旧内置提示词技能：" + folder + "（默认提示词已替换为 CCFA-Skills 编译版本）。");
            }
            catch (Exception ex)
            {
                _log.Warn($"移除旧内置技能目录失败（{folder}）：{ex.Message}");
            }
        }
    }

    public static string InstalledSkillsRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".workbuddy-ai", "skills");

    public static string LegacyInstalledSkillsRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codebuddy", "skills");

    // ---------------------------------------------------------------- 内置技能释放

    /// <summary>把内嵌资源中的 builtin-skills 释放到数据目录（缺失或为空时），便于用户在界面查看/复制扩展。</summary>
    public void EnsureBuiltinFiles()
    {
        var asm = Assembly.GetExecutingAssembly();
        var prefix = ".Resources.Skills.";
        foreach (var resource in asm.GetManifestResourceNames())
        {
            var idx = resource.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            var rel = resource[(idx + prefix.Length)..];
            var parts = rel.Split('.');
            // 形如 <folder>.<file>.<ext>
            if (parts.Length < 3) continue;
            var fileName = string.Join(".", parts[^2..]);
            var folder = string.Join(".", parts[..^2]);
            if (folder.Length == 0 || folder.Contains('/') || folder.Contains('\\') || folder.Contains("..")) continue;
            if (!fileName.Equals("skill.json", StringComparison.OrdinalIgnoreCase) &&
                !fileName.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)) continue;

            try
            {
                var dir = Path.Combine(_paths.BuiltinSkillsDir, folder);
                Directory.CreateDirectory(dir);
                var target = Path.Combine(dir, fileName);
                if (File.Exists(target) && new FileInfo(target).Length > 0) continue;
                using var stream = asm.GetManifestResourceStream(resource);
                if (stream is null) continue;
                using var reader = new StreamReader(stream, Encoding.UTF8);
                File.WriteAllText(target, reader.ReadToEnd(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                _log.Warn($"释放内置技能资源失败：{rel}，{ex.Message}");
            }
        }
    }

    // ---------------------------------------------------------------- 扫描与解析

    public Task<List<SkillDefinition>> LoadSkillsAsync(AppConfig cfg, CancellationToken ct = default)
    {
        return Task.Run(() => LoadSkills(cfg), ct);
    }

    public List<SkillDefinition> LoadSkills(AppConfig cfg)
    {
        cfg ??= new AppConfig();
        cfg.Skills ??= new SkillsConfig();
        var disabled = new HashSet<string>(cfg.Skills.DisabledSkillIds ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        var map = new Dictionary<string, SkillDefinition>(StringComparer.OrdinalIgnoreCase);

        // 1) 系统内置
        ScanRoot(_paths.BuiltinSkillsDir, OriginBuiltin, map, isContainer: true);
        // 2) 应用数据目录 skills/（同 Id 可覆盖内置）
        ScanRoot(_paths.SkillsDir, OriginUserData, map, isContainer: true);
        // 3) 用户配置的额外目录
        foreach (var raw in cfg.Skills.ExtraRoots ?? new List<string>())
        {
            var root = ResolveRoot(raw);
            if (root is null) continue;
            ScanRoot(root, OriginExtra, map, isContainer: true);
        }
        // 4) 本机已安装的技能（WorkBuddy / CodeBuddy 技能目录）
        if (cfg.Skills.EnableInstalledSkills)
        {
            foreach (var root in new[] { InstalledSkillsRoot, LegacyInstalledSkillsRoot })
            {
                if (!Directory.Exists(root)) continue;
                ScanRoot(root, OriginInstalled, map, isContainer: true);
            }
        }

        foreach (var skill in map.Values)
        {
            if (skill.Origin == OriginInstalled && !cfg.Skills.EnableInstalledSkills) skill.Enabled = false;
            if (disabled.Contains(skill.Id)) skill.Enabled = false;
        }

        return map.Values
            .OrderBy(s => s.Priority)
            .ThenBy(s => OriginRank(s.Origin))
            .ThenBy(s => s.Name, StringComparer.CurrentCulture)
            .ToList();
    }

    private string? ResolveRoot(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return null;
        if (text.StartsWith("~", StringComparison.Ordinal))
            text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), text.TrimStart('~', '/', '\\'));
        if (!Path.IsPathRooted(text)) text = Path.Combine(_paths.Root, text);
        try { return Path.GetFullPath(text); }
        catch { return null; }
    }

    private static int OriginRank(string origin) => origin switch
    {
        OriginBuiltin => 0,
        OriginUserData => 1,
        OriginExtra => 2,
        _ => 3
    };

    private void ScanRoot(string root, string origin, Dictionary<string, SkillDefinition> map, bool isContainer)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            var dirs = new List<string>();
            if (isContainer)
            {
                // 容器目录：每个子目录一个技能；若根目录本身含 SKILL.md/skill.json 也视为技能。
                if (HasSkillFile(root)) dirs.Add(root);
                dirs.AddRange(Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase));
            }
            else
            {
                dirs.Add(root);
            }

            foreach (var dir in dirs)
            {
                var skill = TryLoadSkill(dir, origin);
                if (skill is null) continue;
                // 内置/数据目录/额外目录允许同 Id 覆盖；已安装技能不覆盖已有定义。
                if (origin == OriginInstalled && map.ContainsKey(skill.Id)) continue;
                map[skill.Id] = skill;
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"扫描技能目录失败：{root}，{ex.Message}");
        }
    }

    private static bool HasSkillFile(string dir)
        => File.Exists(Path.Combine(dir, "skill.json")) || File.Exists(Path.Combine(dir, "SKILL.md"));

    private sealed class SkillJsonDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Version { get; set; }
        public string? Description { get; set; }
        public string? Mode { get; set; }
        public bool? Enabled { get; set; }
        public bool? PaperReading { get; set; }
        public List<string>? AppliesTo { get; set; }
        public List<string>? Tags { get; set; }
        public int? Priority { get; set; }
        public int? TimeoutSeconds { get; set; }
        public string? Prompt { get; set; }
        public string? Command { get; set; }
        public List<string>? Args { get; set; }
        public Dictionary<string, string>? Env { get; set; }
        public bool? PassLlmEnv { get; set; }
        public string? OutputFile { get; set; }
    }

    private SkillDefinition? TryLoadSkill(string dir, string origin)
    {
        try
        {
            var jsonPath = Path.Combine(dir, "skill.json");
            var mdPath = Path.Combine(dir, "SKILL.md");
            var hasJson = File.Exists(jsonPath);
            var hasMd = File.Exists(mdPath);
            if (!hasJson && !hasMd) return null;

            SkillJsonDto? dto = null;
            if (hasJson)
            {
                dto = JsonSerializer.Deserialize<SkillJsonDto>(File.ReadAllText(jsonPath, Encoding.UTF8), ConfigService.JsonOpts);
            }

            var (front, body) = hasMd ? ReadSkillMarkdown(mdPath) : (new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), "");
            var folder = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var folderSlug = SanitizeSlug(folder);

            var id = (dto?.Id ?? front.GetValueOrDefault("id") ?? "").Trim();
            if (id.Length == 0)
            {
                var ns = origin switch
                {
                    OriginBuiltin => "builtin",
                    OriginUserData => "local",
                    OriginExtra => "extra",
                    _ => "installed"
                };
                id = $"{ns}.{folderSlug}";
            }

            var name = (dto?.Name ?? front.GetValueOrDefault("display_name") ?? front.GetValueOrDefault("name") ?? folder).Trim();
            if (name.Length == 0) name = folder;
            var description = (dto?.Description ?? front.GetValueOrDefault("description_zh") ?? front.GetValueOrDefault("description") ?? "").Trim();

            var mode = (dto?.Mode ?? "prompt").Trim().ToLowerInvariant();
            if (mode != "process") mode = "prompt";

            var promptText = (dto?.Prompt ?? "").Trim();
            if (promptText.Length == 0) promptText = (body ?? "").Trim();
            if (mode == "prompt" && promptText.Length > 9000)
                promptText = TextTruncate.TrimMiddle(promptText, 9000);

            var tags = dto?.Tags != null ? new List<string>(dto.Tags) : new List<string>();
            if (tags.Count == 0 && front.TryGetValue("tags", out var tagLine))
                tags.AddRange(tagLine.Split(new[] { ',', '，', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries));

            var isPaper = dto?.PaperReading ?? DetectPaperReading(id + " " + name + " " + description + " " + string.Join(" ", tags) + " " + folder);

            var def = new SkillDefinition
            {
                Id = id,
                Name = name,
                Version = (dto?.Version ?? front.GetValueOrDefault("version") ?? "").Trim(),
                Description = description,
                Origin = origin,
                Mode = mode,
                Enabled = dto?.Enabled ?? true,
                IsPaperReading = isPaper,
                AppliesTo = dto?.AppliesTo != null ? new List<string>(dto.AppliesTo) : new List<string>(),
                Tags = tags,
                Priority = dto?.Priority ?? (origin == OriginBuiltin ? 10 : 50),
                TimeoutSeconds = Math.Clamp(dto?.TimeoutSeconds ?? 120, 3, 600),
                SkillDir = dir,
                FilePath = hasJson ? jsonPath : mdPath,
                PromptText = promptText,
                Command = (dto?.Command ?? "").Trim(),
                Args = dto?.Args != null ? new List<string>(dto.Args) : new List<string>(),
                Env = dto?.Env != null ? new Dictionary<string, string>(dto.Env) : new Dictionary<string, string>(),
                PassLlmEnv = dto?.PassLlmEnv ?? false,
                OutputFile = string.IsNullOrWhiteSpace(dto?.OutputFile) ? null : dto!.OutputFile!.Trim()
            };
            return def;
        }
        catch (Exception ex)
        {
            _log.Warn($"解析技能失败（目录 {dir}）：{ex.Message}，已跳过。");
            return null;
        }
    }

    private static string SanitizeSlug(string folder)
    {
        var slug = Regex.Replace((folder ?? "").ToLowerInvariant(), @"[^a-z0-9._-]+", "-").Trim('-', '.');
        if (slug.Length == 0) slug = "skill";
        return slug.Length > 48 ? slug[..48] : slug;
    }

    private static bool DetectPaperReading(string text)
    {
        var lower = (text ?? "").ToLowerInvariant();
        foreach (var k in PaperKeywords)
            if (lower.Contains(k, StringComparison.Ordinal)) return true;
        return lower.Contains("read") || lower.Contains("pdf") || lower.Contains("latex");
    }

    /// <summary>解析 SKILL.md：--- YAML frontmatter --- 与正文。仅支持简单 key: value。</summary>
    private static (Dictionary<string, string> Front, string Body) ReadSkillMarkdown(string path)
    {
        var front = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var text = File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n").Replace('\r', '\n');
        if (!text.StartsWith("---", StringComparison.Ordinal))
            return (front, text.Trim());
        var end = text.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end < 0) return (front, text.Trim());
        var yaml = text[3..end];
        var bodyStart = text.IndexOf('\n', end + 1);
        var body = bodyStart >= 0 && bodyStart < text.Length ? text[(bodyStart + 1)..].Trim() : "";

        foreach (var rawLine in yaml.Split('\n'))
        {
            var line = rawLine.TrimEnd();
            if (line.Length == 0 || line.StartsWith(" ") || line.StartsWith("\t") || line.StartsWith("#")) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
                value = value[1..^1];
            if (value.Length == 0 || value == "|" || value == ">") continue;
            front[key] = value;
        }
        return (front, body);
    }

    // ---------------------------------------------------------------- 任务匹配

    public static bool MatchesTask(SkillDefinition skill, TaskType type, string templateId)
    {
        var rules = skill.AppliesTo ?? new List<string>();
        if (rules.Count == 0)
        {
            // 未声明适用范围的论文阅读技能默认适用于全部论文任务。
            return skill.IsPaperReading;
        }
        foreach (var raw in rules)
        {
            var rule = (raw ?? "").Trim().ToLowerInvariant();
            if (rule.Length == 0) continue;
            if (rule is "*" or "all" or "any") return true;
            if (type == TaskType.Comparison)
            {
                if (rule is "compare" or "comparison" or "compare:*") return true;
                continue;
            }
            if (rule == "single" || rule == "single:*") return true;
            var tpl = (templateId ?? "").ToLowerInvariant();
            if (rule == "single:" + tpl) return true;
            if (rule == "template:" + tpl) return true;
        }
        return false;
    }

    /// <summary>按优先级返回本次任务应调用的、已启用且与论文阅读相关的技能。</summary>
    public List<SkillDefinition> SelectSkills(AppConfig cfg, TaskType type, string templateId)
    {
        return LoadSkills(cfg)
            .Where(s => s.Enabled && s.IsPaperReading && MatchesTask(s, type, templateId))
            .OrderBy(s => s.Priority)
            .ThenBy(s => OriginRank(s.Origin))
            .ThenBy(s => s.Name, StringComparer.CurrentCulture)
            .ToList();
    }

    // ---------------------------------------------------------------- 执行

    public async Task<SkillSelection> RunForTaskAsync(AppConfig cfg, SkillRunContext ctx, CancellationToken ct = default)
    {
        var selection = new SkillSelection();
        var skills = SelectSkills(cfg, ctx.TaskType, ctx.TemplateId);
        foreach (var skill in skills)
        {
            ct.ThrowIfCancellationRequested();
            SkillRunResult result;
            try
            {
                result = await RunSkillAsync(skill, ctx, cfg.Model, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = new SkillRunResult { Skill = skill, Succeeded = false, Message = ex.Message };
                _log.Warn($"技能执行异常（{skill.Id}）：{ex.Message}");
            }

            if (result.Succeeded)
            {
                selection.Results.Add(result);
                _log.Info($"技能已生效：{skill.Id}（{skill.Mode}，{result.Output.Length} 字符，{result.DurationMs} ms）");
            }
            else
            {
                var warn = $"{skill.Name}（{result.Message}）";
                selection.Warnings.Add(warn);
                _log.Warn($"技能未生效：{skill.Id}：{result.Message}");
            }
        }
        return selection;
    }

    public async Task<SkillRunResult> RunSkillAsync(SkillDefinition skill, SkillRunContext ctx, ModelConfig? model, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (skill.Mode == "process")
                return await RunProcessAsync(skill, ctx, model, sw, ct);

            // prompt 模式：把 SKILL.md 正文注入系统提示词。
            if (string.IsNullOrWhiteSpace(skill.PromptText))
                return new SkillRunResult { Skill = skill, Succeeded = false, Message = "技能文件为空，无提示词可注入。", DurationMs = sw.ElapsedMilliseconds };
            return new SkillRunResult
            {
                Skill = skill,
                Succeeded = true,
                Output = skill.PromptText.Trim(),
                Message = "提示词已注入",
                DurationMs = sw.ElapsedMilliseconds
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SkillRunResult { Skill = skill, Succeeded = false, Message = ex.Message, DurationMs = sw.ElapsedMilliseconds };
        }
    }

    private async Task<SkillRunResult> RunProcessAsync(SkillDefinition skill, SkillRunContext ctx, ModelConfig? model, Stopwatch sw, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(skill.Command))
            return new SkillRunResult { Skill = skill, Succeeded = false, Message = "process 模式技能未配置 command。", DurationMs = sw.ElapsedMilliseconds };

        var psi = new ProcessStartInfo
        {
            WorkingDirectory = Directory.Exists(skill.SkillDir) ? skill.SkillDir : _paths.Root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            // 子进程 stdin/stdout 统一使用无 BOM 的 UTF-8，避免中文 Windows 上按系统 ANSI 代码页编码导致子进程解码失败。
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        var (fileName, args) = ResolveCommand(skill);
        psi.FileName = fileName;
        foreach (var a in args) psi.ArgumentList.Add(ExpandTokens(a, skill, ctx));

        // 环境变量
        foreach (var kv in skill.Env)
            psi.Environment[kv.Key] = ExpandTokens(kv.Value, skill, ctx);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        if (skill.PassLlmEnv && model is not null)
        {
            if (!string.IsNullOrWhiteSpace(model.ApiKey)) psi.Environment["LLM_API_KEY"] = model.ApiKey.Trim();
            if (!model.IsMock && !string.IsNullOrWhiteSpace(model.BaseUrl)) psi.Environment["LLM_BASE_URL"] = model.BaseUrl.Trim();
            if (!string.IsNullOrWhiteSpace(model.Model)) psi.Environment["LLM_MODEL"] = model.Model.Trim();
        }

        var timeout = Math.Clamp(skill.TimeoutSeconds, 3, 600);
        using var process = new Process { StartInfo = psi };
        if (!process.Start())
            return new SkillRunResult { Skill = skill, Succeeded = false, Message = "无法启动外部技能进程。", DurationMs = sw.ElapsedMilliseconds };

        // 写入 JSON 输入后关闭 stdin
        var payload = JsonSerializer.Serialize(new
        {
            skill = new { id = skill.Id, name = skill.Name, mode = skill.Mode },
            taskType = ctx.TaskType == TaskType.Comparison ? "compare" : "single",
            templateId = ctx.TemplateId,
            templateName = ctx.TemplateName,
            prompt = ctx.CustomPrompt ?? "",
            paperIds = ctx.Papers.Select(p => p.Id).ToArray(),
            paperTitles = ctx.Papers.Count > 0 ? ctx.Papers.Select(p => p.Title).ToArray() : ctx.PaperTitles.ToArray(),
            papers = ctx.Papers.Select(p => new { id = p.Id, title = p.Title, authors = p.Authors, year = p.Year, doi = p.Doi, arxivId = p.ArxivId, p.Abstract }).ToArray()
        }, ConfigService.JsonOpts);

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        try
        {
            await process.StandardInput.WriteAsync(payload.AsMemory(), ct);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // 子进程可能不读取 stdin 就退出，忽略。
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeout));
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKill(process);
            return new SkillRunResult { Skill = skill, Succeeded = false, Message = $"执行超时（{timeout} 秒），已终止进程。", DurationMs = sw.ElapsedMilliseconds };
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        var stdout = await SafeAwait(stdoutTask);
        var stderr = await SafeAwait(stderrTask);

        if (process.ExitCode != 0)
        {
            var tail = Tail(stderr.Trim().Length > 0 ? stderr.Trim() : stdout.Trim(), 300);
            return new SkillRunResult { Skill = skill, Succeeded = false, Message = $"外部技能退出码 {process.ExitCode}：{tail}", Output = stdout.Trim(), DurationMs = sw.ElapsedMilliseconds };
        }

        var output = "";
        if (!string.IsNullOrWhiteSpace(skill.OutputFile))
        {
            var outPath = Path.IsPathRooted(skill.OutputFile!) ? skill.OutputFile! : Path.Combine(psi.WorkingDirectory, skill.OutputFile!);
            if (File.Exists(outPath))
                output = (await File.ReadAllTextAsync(outPath, Encoding.UTF8, ct)).Trim();
            if (output.Length == 0) output = stdout.Trim();
            if (output.Length == 0)
            {
                var tail = Tail(stderr.Trim(), 300);
                return new SkillRunResult { Skill = skill, Succeeded = false, Message = $"外部技能未生成输出文件（{skill.OutputFile}）。{tail}", DurationMs = sw.ElapsedMilliseconds };
            }
        }
        else
        {
            output = stdout.Trim();
        }

        if (output.Length == 0)
            return new SkillRunResult { Skill = skill, Succeeded = false, Message = "外部技能未返回任何输出内容。", DurationMs = sw.ElapsedMilliseconds };

        if (output.Length > 16000) output = TextTruncate.TrimMiddle(output, 16000);
        return new SkillRunResult { Skill = skill, Succeeded = true, Output = output, Message = "外部技能执行成功", DurationMs = sw.ElapsedMilliseconds };
    }

    private static (string FileName, List<string> Args) ResolveCommand(SkillDefinition skill)
    {
        var command = skill.Command.Trim();
        var args = new List<string>();
        var lower = command.ToLowerInvariant();
        string script;
        if (command.Contains('/') || command.Contains('\\'))
        {
            script = Path.IsPathRooted(command) ? command : Path.Combine(skill.SkillDir, command);
            script = Path.GetFullPath(script);
        }
        else script = command;

        if (lower.EndsWith(".py", StringComparison.Ordinal))
        {
            var python = Environment.GetEnvironmentVariable("PAPERLENS_PYTHON");
            if (string.IsNullOrWhiteSpace(python)) python = "python";
            args.Add(script);
            args.AddRange(skill.Args);
            return (python, args);
        }
        if (lower.EndsWith(".ps1", StringComparison.Ordinal))
        {
            args.Add("-NoProfile"); args.Add("-ExecutionPolicy"); args.Add("Bypass"); args.Add("-File"); args.Add(script);
            args.AddRange(skill.Args);
            return ("powershell", args);
        }
        if (lower.EndsWith(".cmd", StringComparison.Ordinal) || lower.EndsWith(".bat", StringComparison.Ordinal))
        {
            args.Add("/c"); args.Add(script);
            args.AddRange(skill.Args);
            return ("cmd.exe", args);
        }
        args.AddRange(skill.Args);
        return (script, args);
    }

    private static string ExpandTokens(string input, SkillDefinition skill, SkillRunContext ctx)
    {
        if (string.IsNullOrEmpty(input) || input.IndexOf('{') < 0) return input ?? "";
        return input
            .Replace("{skillDir}", skill.SkillDir ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("{templateId}", ctx.TemplateId ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("{taskType}", ctx.TaskType == TaskType.Comparison ? "compare" : "single", StringComparison.OrdinalIgnoreCase);
    }

    private static void TryKill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* ignore */ }
        try { p.WaitForExit(2000); } catch { /* ignore */ }
    }

    private static async Task<string> SafeAwait(Task<string> task)
    {
        try { return await task.WaitAsync(TimeSpan.FromSeconds(3)); }
        catch { return ""; }
    }

    private static string Tail(string text, int max)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return text.Length <= max ? text : "…" + text[^max..];
    }
}
