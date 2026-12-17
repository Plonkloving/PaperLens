using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

public sealed class WorkspaceSwitchException : Exception
{
    public WorkspaceSwitchException(string message) : base(message) { }
    public WorkspaceSwitchException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// 本地工作区管理：用户可把数据保存目录切换到任意位置（写引导文件 + 重启生效）。
/// 默认切换方式为“复制迁移”（保留旧目录，不丢数据）；支持使用已有目录或新建空工作区。
/// 后台任务或同步进行中禁止切换，避免复制到一半的数据不一致。
/// </summary>
public sealed class WorkspaceService
{
    private readonly AppPaths _paths;
    private readonly FileLog _log;
    private readonly object _gate = new();

    public WorkspaceService(AppPaths paths, FileLog log)
    {
        _paths = paths;
        _log = log;
    }

    public AppPaths Paths => _paths;
    public string Root => _paths.Root;
    public string MetaFile => _paths.WorkspaceMetaFile;

    // ---------------------------------------------------------------- 元数据

    /// <summary>确保当前工作区存在 workspace.meta.json；损坏时备份并重建。</summary>
    public WorkspaceMeta EnsureMeta()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(MetaFile))
                {
                    var meta = JsonSerializer.Deserialize<WorkspaceMeta>(File.ReadAllText(MetaFile, Encoding.UTF8), ConfigService.JsonOpts);
                    if (meta is not null && !string.IsNullOrWhiteSpace(meta.WorkspaceId))
                    {
                        meta.App = "PaperLens";
                        return meta;
                    }
                }
            }
            catch (Exception ex)
            {
                var backup = MetaFile + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}";
                try { File.Move(MetaFile, backup, overwrite: true); } catch { /* ignore */ }
                _log.Warn($"workspace.meta.json 损坏，已备份为 {backup} 并重建：{ex.Message}");
            }
            var fresh = new WorkspaceMeta
            {
                SchemaVersion = 1,
                App = "PaperLens",
                WorkspaceId = AppPaths.NewId(),
                CreatedAt = DateTime.Now
            };
            WriteMeta(Root, fresh);
            return fresh;
        }
    }

    internal static void WriteMeta(string root, WorkspaceMeta meta)
    {
        Directory.CreateDirectory(root);
        var json = JsonSerializer.Serialize(meta, ConfigService.JsonOpts);
        var tmp = Path.Combine(root, "workspace.meta.json.tmp");
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, Path.Combine(root, "workspace.meta.json"), overwrite: true);
    }

    // ---------------------------------------------------------------- 检查

    public Task<WorkspaceInfo> InspectAsync(CancellationToken ct = default)
    {
        return Task.Run(() => Inspect(ct), ct);
    }

    public WorkspaceInfo Inspect(CancellationToken ct = default)
    {
        var root = Root;
        WorkspaceMeta? meta = null;
        var hasMeta = false;
        try
        {
            if (File.Exists(MetaFile))
            {
                meta = JsonSerializer.Deserialize<WorkspaceMeta>(File.ReadAllText(MetaFile, Encoding.UTF8), ConfigService.JsonOpts);
                hasMeta = meta is not null && !string.IsNullOrWhiteSpace(meta.WorkspaceId);
            }
        }
        catch { /* 损坏时按无元数据展示 */ }

        var guideRoot = AppPaths.ReadGuidedWorkspaceRoot();
        var defaultRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PaperLens");
        var portable = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
        var env = Environment.GetEnvironmentVariable("PAPERLENS_DATA_DIR");

        var info = new WorkspaceInfo
        {
            Root = root,
            GuideFile = AppPaths.GuideFilePath,
            GuidedRoot = guideRoot,
            IsGuided = !string.IsNullOrWhiteSpace(guideRoot) && PathEquals(guideRoot!, root),
            IsDefaultLocation = PathEquals(root, defaultRoot),
            IsPortable = portable,
            IsEnvOverride = !string.IsNullOrWhiteSpace(env),
            HasMeta = hasMeta,
            WorkspaceId = meta?.WorkspaceId ?? "",
            CreatedAt = meta?.CreatedAt ?? DateTime.MinValue
        };

        try
        {
            info.PaperCount = SafeCountDirs(_paths.PapersDir, "paper.json");
            info.ResultCount = SafeCountDirs(_paths.ResultsDir, "meta.json");
            var cacheDir = Path.Combine(_paths.NotesDir, "cache");
            if (Directory.Exists(cacheDir))
                foreach (var d in Directory.EnumerateDirectories(cacheDir))
                    if (Directory.EnumerateFiles(d, "*.json").Any()) info.NoteCount++;
            var outboxDir = Path.Combine(_paths.SyncDir, "outbox");
            if (Directory.Exists(outboxDir)) info.PendingSyncCount = Directory.EnumerateFiles(outboxDir, "*.json").Count();
            if (File.Exists(_paths.TasksFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_paths.TasksFile, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("tasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
                    info.TaskCount = tasks.GetArrayLength();
            }
            info.TotalBytes = MeasureSize(root, ct);
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(root) ?? root);
                if (drive.IsReady) info.FreeSpaceBytes = drive.AvailableFreeSpace;
            }
            catch { /* 无法获取磁盘空间时忽略 */ }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.Warn("统计工作区信息失败：" + ex.Message);
        }

        info.ModeSummary = info.IsPortable ? "便携模式（程序目录 portable.flag）"
            : info.IsEnvOverride ? "环境变量 PAPERLENS_DATA_DIR 或命令行 --data-dir 指定"
            : info.IsGuided ? "引导文件指定的自定义工作区"
            : "默认位置（%LOCALAPPDATA%\\PaperLens）";
        return info;
    }

    private static int SafeCountDirs(string dir, string marker)
    {
        if (!Directory.Exists(dir)) return 0;
        var n = 0;
        foreach (var d in Directory.EnumerateDirectories(dir))
            if (File.Exists(Path.Combine(d, marker))) n++;
        return n;
    }

    private static long MeasureSize(string root, CancellationToken ct)
    {
        long total = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                total += new FileInfo(f).Length;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* 忽略不可访问文件 */ }
        return total;
    }

    // ---------------------------------------------------------------- 切换

    /// <summary>
    /// 切换工作区。
    /// <paramref name="activeWork"/>：当前正在执行的后台工作（如“后台分析任务正在运行”）；非空时拒绝切换。
    /// <paramref name="writeGuide"/> 为 true 时写入引导文件（默认）；写入后调用方应重启应用使其生效（测试可传 false）。
    /// </summary>
    public async Task<WorkspaceSwitchResult> SwitchAsync(
        string targetDir,
        WorkspaceSwitchMode mode = WorkspaceSwitchMode.Migrate,
        IProgress<WorkspaceSwitchProgress>? progress = null,
        IReadOnlyList<string>? activeWork = null,
        bool writeGuide = true,
        CancellationToken ct = default)
    {
        if (activeWork is { Count: > 0 })
            throw new WorkspaceSwitchException("当前有正在进行的后台工作，暂时不能切换工作区：" + string.Join("；", activeWork) + "。请等待完成或取消后再试。");

        var target = NormalizeTarget(targetDir);
        var source = Root;
        if (PathEquals(target, source))
            throw new WorkspaceSwitchException("目标目录就是当前工作区，无需切换。");
        if (IsSubPath(target, source))
            throw new WorkspaceSwitchException("目标目录位于当前工作区内部，切换后会造成数据嵌套，请选择其他目录。");
        if (IsSubPath(source, target))
            throw new WorkspaceSwitchException("当前工作区位于目标目录内部，请选择其他目录。");

        Report(progress, 4, "检查目标目录");
        var modeLabel = mode switch
        {
            WorkspaceSwitchMode.UseExisting => "使用已有目录",
            WorkspaceSwitchMode.NewEmpty => "新建空工作区",
            _ => "复制迁移"
        };

        var copiedFiles = 0;
        var copiedBytes = 0L;
        switch (mode)
        {
            case WorkspaceSwitchMode.UseExisting:
                await Task.Run(() => PrepareExisting(target, ct), ct).ConfigureAwait(false);
                break;
            case WorkspaceSwitchMode.NewEmpty:
                await Task.Run(() => PrepareNewEmpty(target, ct), ct).ConfigureAwait(false);
                break;
            default:
                (copiedFiles, copiedBytes) = await MigrateAsync(source, target, progress, ct).ConfigureAwait(false);
                break;
        }

        if (writeGuide)
        {
            Report(progress, 96, "写入工作区引导文件");
            WriteGuide(target);
        }
        Report(progress, 100, writeGuide ? "切换完成，正在重启应用" : "切换完成");
        _log.Info($"工作区切换（{modeLabel}）：{source} → {target}；旧目录保留为 {source}；引导文件写入={writeGuide}");
        return new WorkspaceSwitchResult
        {
            Root = target,
            PreviousRoot = source,
            Mode = mode,
            FilesCopied = copiedFiles,
            BytesCopied = copiedBytes,
            RestartRequired = writeGuide,
            Message = mode switch
            {
                WorkspaceSwitchMode.Migrate => "已把当前工作区完整复制到新目录并校验；旧目录保留未删除，重启后使用新工作区。",
                WorkspaceSwitchMode.UseExisting => "已切换到目标目录已有工作区，重启后生效。",
                _ => "已在新目录创建空工作区，重启后生效；旧目录数据保留在原处。"
            }
        };
    }

    private static string NormalizeTarget(string targetDir)
    {
        if (string.IsNullOrWhiteSpace(targetDir)) throw new WorkspaceSwitchException("目标目录不能为空。");
        var raw = targetDir.Trim().Trim('"');
        if (!Path.IsPathRooted(raw)) throw new WorkspaceSwitchException("请输入完整的目标目录路径（例如 D:\\PaperLensData）。");
        string full;
        try { full = Path.GetFullPath(raw); }
        catch (Exception ex) { throw new WorkspaceSwitchException("目标目录路径无效：" + ex.Message, ex); }
        if (full.Length > 3) full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (full.Length <= 3) throw new WorkspaceSwitchException("不能直接使用磁盘根目录作为工作区，请选择其下的子目录。");
        return full;
    }

    private void PrepareExisting(string target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(target);
        var metaFile = Path.Combine(target, "workspace.meta.json");
        if (File.Exists(metaFile))
        {
            try
            {
                var meta = JsonSerializer.Deserialize<WorkspaceMeta>(File.ReadAllText(metaFile, Encoding.UTF8), ConfigService.JsonOpts);
                if (meta is not null && !string.IsNullOrWhiteSpace(meta.WorkspaceId)) return;
            }
            catch { /* 重建 */ }
        }
        WriteMeta(target, new WorkspaceMeta { SchemaVersion = 1, App = "PaperLens", WorkspaceId = AppPaths.NewId(), CreatedAt = DateTime.Now });
    }

    private static void PrepareNewEmpty(string target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            throw new WorkspaceSwitchException("新建空工作区要求目标目录为空或尚不存在；该目录已有内容，请清空后重试或选择“使用已有目录”。");
        Directory.CreateDirectory(target);
        WriteMeta(target, new WorkspaceMeta { SchemaVersion = 1, App = "PaperLens", WorkspaceId = AppPaths.NewId(), CreatedAt = DateTime.Now });
    }

    private async Task<(int FilesCopied, long BytesCopied)> MigrateAsync(string source, string target, IProgress<WorkspaceSwitchProgress>? progress, CancellationToken ct)
    {
        // 1) 目标必须为空或不存在。
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            throw new WorkspaceSwitchException("目标目录已存在文件；复制迁移需要空目录（或尚不存在的目录），以免覆盖已有数据。");
        Directory.CreateDirectory(target);
        var createdTarget = true;

        var files = new List<string>();
        try
        {
            Report(progress, 8, "扫描当前工作区文件");
            await Task.Run(() =>
            {
                // 确保源工作区有元数据；仅迁移业务数据，跳过日志、临时文件与更新暂存目录。
                DirectoryInfo srcInfo = new(source);
                foreach (var f in srcInfo.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(source, f.FullName);
                    if (ShouldSkip(rel, f.Name)) continue;
                    files.Add(rel);
                }
            }, ct).ConfigureAwait(false);

            var totalBytes = 0L;
            var copiedBytes = 0L;
            foreach (var rel in files)
            {
                var fi = new FileInfo(Path.Combine(source, rel));
                if (fi.Exists) totalBytes += fi.Length;
            }

            var copied = 0;
            Report(progress, 12, $"复制工作区文件（0/{files.Count}）");
            foreach (var rel in files)
            {
                ct.ThrowIfCancellationRequested();
                var srcPath = Path.Combine(source, rel);
                var dstDir = Path.GetDirectoryName(Path.Combine(target, rel))!;
                Directory.CreateDirectory(dstDir);
                File.Copy(srcPath, Path.Combine(target, rel), overwrite: false);
                copied++;
                try { copiedBytes += new FileInfo(srcPath).Length; } catch { /* ignore */ }
                if (copied % 8 == 0 || copied == files.Count)
                    Report(progress, 12 + (int)(78.0 * copied / Math.Max(1, files.Count)), $"复制工作区文件（{copied}/{files.Count}）");
                await Task.Yield();
            }

            // 2) 校验：每个源文件在目标存在且大小一致（workspace.meta.json 由下一步重新写入）。
            Report(progress, 92, "校验迁移后的文件完整性");
            await Task.Run(() =>
            {
                foreach (var rel in files)
                {
                    ct.ThrowIfCancellationRequested();
                    if (rel == "workspace.meta.json") continue;
                    var s = new FileInfo(Path.Combine(source, rel));
                    var d = new FileInfo(Path.Combine(target, rel));
                    if (!d.Exists || d.Length != s.Length)
                        throw new WorkspaceSwitchException($"迁移校验失败：{rel} 未完整复制。已保留源工作区，未改动引导文件。");
                }
                var meta = EnsureSourceMetaUnsafe(source);
                WriteMeta(target, new WorkspaceMeta
                {
                    SchemaVersion = 1,
                    App = "PaperLens",
                    WorkspaceId = meta.WorkspaceId,
                    CreatedAt = meta.CreatedAt
                });
            }, ct).ConfigureAwait(false);
            return (files.Count, copiedBytes);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 清理本次创建的目标目录（迁移前它必为空或不存在，删除不会影响用户既有数据）。
            if (createdTarget)
            {
                try { if (Directory.Exists(target)) Directory.Delete(target, recursive: true); } catch { /* ignore */ }
            }
            if (ex is WorkspaceSwitchException) throw;
            throw new WorkspaceSwitchException("迁移工作区失败：" + ex.Message, ex);
        }
    }

    private WorkspaceMeta EnsureSourceMetaUnsafe(string source)
    {
        try
        {
            var file = Path.Combine(source, "workspace.meta.json");
            if (File.Exists(file))
            {
                var meta = JsonSerializer.Deserialize<WorkspaceMeta>(File.ReadAllText(file, Encoding.UTF8), ConfigService.JsonOpts);
                if (meta is not null && !string.IsNullOrWhiteSpace(meta.WorkspaceId)) return meta;
            }
        }
        catch { /* rewrite */ }
        var fresh = new WorkspaceMeta { SchemaVersion = 1, App = "PaperLens", WorkspaceId = AppPaths.NewId(), CreatedAt = DateTime.Now };
        WriteMeta(source, fresh);
        return fresh;
    }

    private static bool ShouldSkip(string relativePath, string fileName)
    {
        var rel = relativePath.Replace('\\', '/');
        if (rel.StartsWith("logs/", StringComparison.OrdinalIgnoreCase)) return true;
        if (rel.StartsWith("updates-stage/", StringComparison.OrdinalIgnoreCase)) return true;
        if (rel.StartsWith("backups/", StringComparison.OrdinalIgnoreCase)) return true;
        if (fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return true;
        if (fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase) && rel.StartsWith("logs/", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>写入工作区引导文件（%LOCALAPPDATA%\PaperLens\workspace.json）。</summary>
    public void WriteGuide(string workspaceRoot)
    {
        var full = Path.GetFullPath(workspaceRoot);
        var guideFile = AppPaths.GuideFilePath;
        var dir = Path.GetDirectoryName(guideFile);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var guide = new WorkspaceGuide { SchemaVersion = 1, WorkspaceRoot = full, UpdatedAt = DateTime.Now };
        var json = JsonSerializer.Serialize(guide, ConfigService.JsonOpts);
        var tmp = guideFile + ".tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, guideFile, overwrite: true);
        _log.Info("已写入工作区引导文件：" + guideFile + " → " + full);
    }

    public static WorkspaceGuide? ReadGuide()
    {
        try
        {
            var file = AppPaths.GuideFilePath;
            if (!File.Exists(file)) return null;
            return JsonSerializer.Deserialize<WorkspaceGuide>(File.ReadAllText(file, Encoding.UTF8), ConfigService.JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>启动新实例指向切换后的工作区（旧实例由调用方退出）。</summary>
    public static bool TryStartNewInstance(string workspaceRoot)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return false;
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory
            };
            psi.ArgumentList.Add("--data-dir");
            psi.ArgumentList.Add(workspaceRoot);
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool PathEquals(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            var na = Path.GetFullPath(a.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var nb = Path.GetFullPath(b.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static bool IsSubPath(string child, string parent)
    {
        try
        {
            var c = Path.GetFullPath(child).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var p = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return c.StartsWith(p, StringComparison.OrdinalIgnoreCase) && c.Length > p.Length;
        }
        catch
        {
            return false;
        }
    }

    private static void Report(IProgress<WorkspaceSwitchProgress>? progress, int percent, string step)
    {
        try { progress?.Report(new WorkspaceSwitchProgress { Percent = Math.Clamp(percent, 0, 100), Step = step }); }
        catch { /* 进度回调异常不影响主流程 */ }
    }
}
