using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PaperLens.Core.Models;
using TaskStatus = PaperLens.Core.Models.TaskStatus;

namespace PaperLens.Core.Services;

/// <summary>
/// 后台任务队列：串行执行分析/对比任务，进度与状态持久化到 tasks.json；
/// 支持失败重试、取消，以及应用异常退出后的任务恢复提示。
/// </summary>
public sealed class TaskService : IDisposable
{
    private sealed class TaskStore
    {
        public int SchemaVersion { get; set; } = 1;
        public List<TaskItem> Tasks { get; set; } = new();
    }

    private sealed class InlineProgress : IProgress<AnalysisProgress>
    {
        private readonly Action<AnalysisProgress> _handler;
        public InlineProgress(Action<AnalysisProgress> handler) => _handler = handler;
        public void Report(AnalysisProgress value)
        {
            try { _handler(value); } catch { /* 进度回调异常不影响任务执行 */ }
        }
    }

    private readonly AppPaths _paths;
    private readonly FileLog _log;
    private readonly AnalysisService _analysis;
    private readonly object _gate = new();
    private readonly List<TaskItem> _items = new();
    private readonly Queue<string> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);
    private CancellationTokenSource _cts = new();
    private Task? _worker;
    private CancellationTokenSource? _currentCts;
    private string? _currentId;
    private bool _disposed;

    /// <summary>任务队列/状态发生变化时触发（可能在后台线程触发，界面需自行切回主线程）。</summary>
    public event Action? Changed;

    public TaskService(AppPaths paths, FileLog log, AnalysisService analysis)
    {
        _paths = paths;
        _log = log;
        _analysis = analysis;
        LoadFromDisk();
        // 启动后台工作线程，并自动恢复上次退出时仍处于“排队中”的任务。
        Start();
    }

    // ---------------------------------------------------------------- 加载与持久化

    private void LoadFromDisk()
    {
        if (!File.Exists(_paths.TasksFile)) return;
        try
        {
            var json = File.ReadAllText(_paths.TasksFile, Encoding.UTF8);
            var store = JsonSerializer.Deserialize<TaskStore>(json, ConfigService.JsonOpts);
            if (store?.Tasks is null) return;
            var now = DateTime.Now;
            foreach (var item in store.Tasks)
            {
                if (item is null) continue;
                if (string.IsNullOrWhiteSpace(item.Id) || !Regex.IsMatch(item.Id, "^[a-f0-9]{32}$"))
                    item.Id = AppPaths.NewId();
                if (item.Status == TaskStatus.Running)
                {
                    item.Status = TaskStatus.Failed;
                    item.Step = "被中断";
                    item.Error = "应用上次退出时任务执行被中断，可点击“重试”重新执行。";
                    item.FinishedAt ??= now;
                }
                _items.Add(item);
            }
        }
        catch (Exception ex)
        {
            try
            {
                var backup = _paths.TasksFile + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}";
                File.Move(_paths.TasksFile, backup, overwrite: true);
                _log.Warn("tasks.json 解析失败，已备份为 " + backup + " 并忽略历史任务。");
            }
            catch { /* ignore */ }
            _log.Warn("读取任务历史失败：" + ex.Message);
        }
    }

    private void SaveLocked()
    {
        try
        {
            var store = new TaskStore { SchemaVersion = 1, Tasks = _items.OrderBy(t => t.CreatedAt).ToList() };
            var json = JsonSerializer.Serialize(store, ConfigService.JsonOpts);
            var tmp = _paths.TasksFile + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, _paths.TasksFile, overwrite: true);
        }
        catch (Exception ex)
        {
            _log.Warn("保存 tasks.json 失败：" + ex.Message);
        }
    }

    private void Notify()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { _log?.Warn("任务变更通知处理异常：" + ex.Message); }
    }

    // ---------------------------------------------------------------- 对外查询

    public List<TaskItem> Snapshot()
    {
        lock (_gate)
        {
            var list = _items.OrderByDescending(t => t.CreatedAt).Select(Clone).ToList();
            foreach (var t in list)
            {
                if (t.Status == TaskStatus.Running)
                {
                    // 通过副本保留最新进度/步骤即可（已在共享对象上更新）
                }
            }
            return list;
        }
    }

    public TaskItem? Get(string taskId)
    {
        lock (_gate)
        {
            var item = _items.FirstOrDefault(t => t.Id == taskId);
            return item is null ? null : Clone(item);
        }
    }

    private static TaskItem Clone(TaskItem item)
    {
        return new TaskItem
        {
            Id = item.Id,
            Type = item.Type,
            Title = item.Title,
            Status = item.Status,
            Progress = item.Progress,
            Step = item.Step,
            Error = item.Error,
            Attempts = item.Attempts,
            PaperIds = new List<string>(item.PaperIds),
            PaperTitles = new List<string>(item.PaperTitles),
            TemplateId = item.TemplateId,
            TemplateName = item.TemplateName,
            CustomPrompt = item.CustomPrompt,
            SourceResultIds = new List<string>(item.SourceResultIds),
            ResultId = item.ResultId,
            CreatedAt = item.CreatedAt,
            StartedAt = item.StartedAt,
            FinishedAt = item.FinishedAt
        };
    }

    // ---------------------------------------------------------------- 入队

    public TaskItem EnqueueSingle(string paperId, string paperTitle, string? templateId, string? templateName, string? customPrompt)
    {
        if (string.IsNullOrWhiteSpace(paperId)) throw new ArgumentException("缺少论文标识。", nameof(paperId));
        var tplName = string.IsNullOrWhiteSpace(templateName) ? TemplateService.CustomName : templateName!.Trim();
        var item = new TaskItem
        {
            Id = AppPaths.NewId(),
            Type = TaskType.SingleAnalysis,
            Title = $"{Shorten(paperTitle, 40)} · {tplName}",
            TemplateId = string.IsNullOrWhiteSpace(templateId) ? TemplateIds.Custom : templateId!.Trim(),
            TemplateName = tplName,
            CustomPrompt = string.IsNullOrWhiteSpace(customPrompt) ? null : customPrompt!.Trim(),
            PaperIds = new List<string> { paperId },
            PaperTitles = new List<string> { paperTitle ?? "" }
        };
        return AddAndQueue(item);
    }

    public TaskItem EnqueueComparison(IReadOnlyList<ResultRecord> sources, string? customPrompt)
    {
        if (sources is null || sources.Count < 2)
            throw new AnalysisException("多篇对比至少需要选择 2 份单篇分析结果。");
        if (sources.Count > AnalysisService.MaxCompareItems)
            throw new AnalysisException($"一次对比最多选择 {AnalysisService.MaxCompareItems} 份单篇分析结果。");
        if (sources.Any(s => s.IsComparison))
            throw new AnalysisException("多篇对比只能选择“单篇分析”的历史结果。");

        var title = sources.Count <= 3
            ? "多篇对比：" + string.Join(" / ", sources.Select(s => Shorten(s.DisplayTitle, 16)))
            : $"多篇对比：{sources.Count} 篇（{Shorten(sources[0].DisplayTitle, 16)} 等）";
        var item = new TaskItem
        {
            Id = AppPaths.NewId(),
            Type = TaskType.Comparison,
            Title = title,
            TemplateId = AnalysisService.CompareTemplateId,
            TemplateName = AnalysisService.CompareTemplateName,
            CustomPrompt = string.IsNullOrWhiteSpace(customPrompt) ? null : customPrompt!.Trim(),
            PaperIds = sources.SelectMany(s => s.PaperIds).Distinct().ToList(),
            PaperTitles = sources.SelectMany(s => s.PaperTitles).Distinct().ToList(),
            SourceResultIds = sources.Select(s => s.Id).ToList()
        };
        return AddAndQueue(item);
    }

    private TaskItem AddAndQueue(TaskItem item)
    {
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(TaskService));
            _items.Add(item);
            SaveLocked();
            _queue.Enqueue(item.Id);
            _signal.Release();
            EnsureStartedLocked();
        }
        Notify();
        return Clone(item);
    }

    // ---------------------------------------------------------------- 重试 / 取消

    public bool Retry(string taskId)
    {
        bool queued = false;
        lock (_gate)
        {
            var item = _items.FirstOrDefault(t => t.Id == taskId);
            if (item is null || !item.CanRetry) return false;
            item.Attempts += 1;
            item.Status = TaskStatus.Queued;
            item.Progress = 0;
            item.Step = "等待重试";
            item.Error = null;
            item.ResultId = null;
            item.StartedAt = null;
            item.FinishedAt = null;
            SaveLocked();
            _queue.Enqueue(item.Id);
            _signal.Release();
            queued = true;
        }
        if (queued) Notify();
        return queued;
    }

    public bool Cancel(string taskId)
    {
        CancellationTokenSource? toCancel = null;
        var changed = false;
        lock (_gate)
        {
            var item = _items.FirstOrDefault(t => t.Id == taskId);
            if (item is null || !item.CanCancel) return false;
            if (item.Status == TaskStatus.Queued)
            {
                item.Status = TaskStatus.Canceled;
                item.Step = "已取消";
                item.Error = "任务已被用户取消。";
                item.FinishedAt = DateTime.Now;
                SaveLocked();
                changed = true;
            }
            else if (item.Status == TaskStatus.Running && _currentId == taskId)
            {
                toCancel = _currentCts;
                item.Step = "正在取消…";
                changed = true;
            }
        }
        if (toCancel is not null)
        {
            try { toCancel.Cancel(); } catch { /* ignore */ }
        }
        if (changed) Notify();
        return changed;
    }

    // ---------------------------------------------------------------- 后台执行

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed) return;
            EnsureStartedLocked();
            var pending = _items.Where(t => t.Status == TaskStatus.Queued).OrderBy(t => t.CreatedAt).Select(t => t.Id).ToList();
            foreach (var id in pending)
            {
                _queue.Enqueue(id);
                _signal.Release();
            }
        }
    }

    private void EnsureStartedLocked()
    {
        if (_worker is not null || _disposed) return;
        _cts = new CancellationTokenSource();
        _worker = Task.Run(() => WorkerLoopAsync(_cts.Token));
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await _signal.WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }

            while (!ct.IsCancellationRequested)
            {
                TaskItem? next = null;
                lock (_gate)
                {
                    while (_queue.Count > 0)
                    {
                        var id = _queue.Dequeue();
                        var item = _items.FirstOrDefault(t => t.Id == id);
                        if (item is not null && item.Status == TaskStatus.Queued && item.Id != _currentId)
                        {
                            next = item;
                            _currentId = item.Id;
                            break;
                        }
                    }
                }
                if (next is null) break;
                await RunItemAsync(next, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task RunItemAsync(TaskItem item, CancellationToken shutdown)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        lock (_gate)
        {
            if (item.Status != TaskStatus.Queued) { _currentId = null; return; }
            _currentCts = cts;
            item.Status = TaskStatus.Running;
            item.StartedAt = DateTime.Now;
            item.FinishedAt = null;
            item.Progress = 1;
            item.Step = "准备开始";
            item.Error = null;
            SaveLocked();
        }
        Notify();

        var progress = new InlineProgress(p =>
        {
            lock (_gate)
            {
                if (item.Status != TaskStatus.Running) return;
                item.Progress = Math.Clamp(p.Percent, 0, 99);
                item.Step = p.Step ?? "";
                SaveLocked();
            }
            Notify();
        });

        try
        {
            string resultId;
            if (item.Type == TaskType.SingleAnalysis)
            {
                var paperId = item.PaperIds.FirstOrDefault();
                if (string.IsNullOrWhiteSpace(paperId)) throw new AnalysisException("任务缺少论文标识。");
                var rec = await _analysis.AnalyzeSingleAsync(paperId, item.TemplateId, item.CustomPrompt, progress, cts.Token).ConfigureAwait(false);
                resultId = rec.Id;
            }
            else
            {
                var rec = await _analysis.CompareResultsAsync(item.SourceResultIds, item.CustomPrompt, progress, cts.Token).ConfigureAwait(false);
                resultId = rec.Id;
            }

            lock (_gate)
            {
                item.ResultId = resultId;
                item.Status = TaskStatus.Succeeded;
                item.Progress = 100;
                item.Step = "已完成";
                item.Error = null;
                item.FinishedAt = DateTime.Now;
                SaveLocked();
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            lock (_gate)
            {
                item.Status = TaskStatus.Failed;
                item.Step = "被中断";
                item.Error = "应用退出，任务执行被中断；可点击“重试”重新执行。";
                item.FinishedAt = DateTime.Now;
                SaveLocked();
            }
            _log.Warn($"任务被应用退出中断：{item.Id}");
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                item.Status = TaskStatus.Canceled;
                item.Step = "已取消";
                item.Error = "任务已被用户取消。";
                item.FinishedAt = DateTime.Now;
                SaveLocked();
            }
            _log.Info($"任务已取消：{item.Id}");
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                item.Status = TaskStatus.Failed;
                item.Step = "失败";
                item.Error = ex.Message;
                item.FinishedAt = DateTime.Now;
                SaveLocked();
            }
            _log.Warn($"任务失败（{item.Id}｜{item.Title}）：{ex.Message}");
        }
        finally
        {
            lock (_gate)
            {
                _currentCts = null;
                _currentId = null;
            }
            Notify();
        }
    }

    // ---------------------------------------------------------------- 辅助

    /// <summary>等待队列空闲（用于冒烟测试或退出前等待）。</summary>
    public async Task<bool> WaitForIdleAsync(int timeoutMs = 60000, CancellationToken ct = default)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (!_items.Any(t => t.Status is TaskStatus.Queued or TaskStatus.Running)) return true;
            }
            await Task.Delay(60, ct).ConfigureAwait(false);
        }
        return false;
    }

    private static string Shorten(string? text, int max)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return "未命名";
        return t.Length <= max ? t : t[..max] + "…";
    }

    public void Dispose()
    {
        Task? worker;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            worker = _worker;
            try { _cts.Cancel(); } catch { /* ignore */ }
            try { _currentCts?.Cancel(); } catch { /* ignore */ }
        }
        try { worker?.Wait(4000); } catch { /* ignore */ }
    }
}
