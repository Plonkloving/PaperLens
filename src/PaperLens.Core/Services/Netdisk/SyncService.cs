using System.Text;
using System.Text.Json;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services.Netdisk;

public sealed class SyncException : Exception
{
    public SyncException(string message) : base(message) { }
    public SyncException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>同步模式：Auto = 首次全量、之后增量；Full = 强制全量；Incremental = 强制增量。</summary>
public enum SyncMode
{
    Auto,
    Full,
    Incremental
}

public enum SyncPhase
{
    Idle,
    Preparing,
    Listing,
    Downloading,
    Merging,
    Uploading,
    Indexing,
    Done,
    Failed,
    NeedsReauthorize,
    Canceled
}

public sealed class SyncProgress
{
    public SyncPhase Phase { get; set; } = SyncPhase.Idle;
    public string Step { get; set; } = "";
    public int Current { get; set; }
    public int Total { get; set; }
    public double Percent { get; set; }
}

public sealed class SyncResult
{
    public bool Succeeded { get; set; }
    public bool Skipped { get; set; }
    public bool Canceled { get; set; }
    public bool IsFullSync { get; set; }
    public bool NeedsReauthorize { get; set; }
    public bool IsOffline { get; set; }
    public int Pushed { get; set; }
    public int Pulled { get; set; }
    public int Conflicts { get; set; }
    public int Failed { get; set; }
    public string Message { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public DateTime FinishedAt { get; set; }

    public string ModeLabel => IsFullSync ? "全量同步" : "增量同步";
}

/// <summary>供界面（侧栏、设置页）展示的同步状态快照，不含任何令牌明文。</summary>
public sealed class SyncStatusSnapshot
{
    public bool IsSyncing { get; set; }
    public SyncPhase Phase { get; set; }
    public string Step { get; set; } = "";
    public int Current { get; set; }
    public int Total { get; set; }
    public double Percent { get; set; }
    public int PendingCount { get; set; }
    public bool Enabled { get; set; }
    public bool AutoSync { get; set; }
    public string ConflictPolicy { get; set; } = SyncConflictPolicies.KeepBoth;
    public string ConflictPolicyLabel => ConflictPolicy == SyncConflictPolicies.LatestWins ? "最新修改优先（latestWins）" : "保留双方版本（keepBoth）";
    public bool NeedsReauthorize { get; set; }
    public bool IsOffline { get; set; }
    public bool HasAuthorization { get; set; }
    public string AuthSummary { get; set; } = "";
    public DateTime? LastSyncAt { get; set; }
    public DateTime? LastFullSyncAt { get; set; }
    public DateTime? LastIncrementalAt { get; set; }
    public int LastPushed { get; set; }
    public int LastPulled { get; set; }
    public int LastConflicts { get; set; }
    public string? LastError { get; set; }
    public string LastResult { get; set; } = "";
    /// <summary>一行摘要：同步中进度 / 待同步条数 / 最近同步时间 / 未授权等。</summary>
    public string Summary { get; set; } = "";
    public string DetailedSummary => string.IsNullOrWhiteSpace(LastResult) ? Summary : LastResult;
}

/// <summary>
/// 百度网盘同步引擎（xpan）：
///   远端布局：/apps/{AppName}/paperlens/v1/notes/{noteId}/{revision}.json
///             /apps/{AppName}/paperlens/v1/tombstones/{noteId}/{revision}.json（软删除墓碑）
///   首次（自动/全量）全量对齐；后续增量：列出远端修订 → 仅下载缺失修订 → 上传 outbox 修订（成功一个移除一个，
///   同步期间新产生的本地修订不受影响）→ 遇到本地未上传修订与远端最新修订分叉时按冲突策略处理：
///     keepBoth（默认）：远端版本另存为“冲突副本”笔记，本地内容基于远端最新生成合并修订，双方版本均保留；
///     latestWins：比较 updatedAtUtc（平局按修订号），较新一方生成/采用为共识修订。
///   网络/限流（-1/31034/429/5xx）按指数退避+抖动重试；令牌失效（-6/111/401）自动刷新一次后重试，
///   刷新令牌也失效时标记“需要重新授权”。
/// 令牌只在内存中经 BaiduAuthService 取得，本服务不落盘、不记录任何令牌。
/// </summary>
public sealed class SyncService
{
    public const long MaxRemoteDocBytes = 16L * 1024 * 1024;

    private readonly AppPaths _paths;
    private readonly ConfigService _config;
    private readonly NoteStore _store;
    private readonly BaiduAuthService _auth;
    private readonly BaiduNetdiskClient _client;
    private readonly FileLog _log;
    private readonly Func<int, TimeSpan>? _retryDelay;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly object _stateGate = new();
    private bool _isSyncing;
    private SyncProgress _progress = new();
    private bool _lastNeedsReauth;
    private bool _lastOffline;
    private SyncResult? _lastResult;

    public SyncService(AppPaths paths, ConfigService config, NoteStore store, BaiduAuthService auth,
        BaiduNetdiskClient client, FileLog log, Func<int, TimeSpan>? retryDelay = null)
    {
        _paths = paths;
        _config = config;
        _store = store;
        _auth = auth;
        _client = client;
        _log = log;
        _retryDelay = retryDelay;
    }

    public bool IsSyncing
    {
        get { lock (_stateGate) return _isSyncing; }
    }

    public SyncProgress CurrentProgress
    {
        get { lock (_stateGate) return CloneProgress(_progress); }
    }

    public SyncResult? LastResult
    {
        get { lock (_stateGate) return _lastResult; }
    }

    /// <summary>同步状态变化（开始、进度、结束、失败）时触发；界面可在任意线程收到。</summary>
    public event Action<SyncStatusSnapshot>? StatusChanged;
    /// <summary>细粒度进度。</summary>
    public event Action<SyncProgress>? ProgressChanged;

    // ---------------------------------------------------------------- 远端路径

    public static string BuildRemoteRoot(string appName)
    {
        var app = string.IsNullOrWhiteSpace(appName) ? "PaperLens" : appName.Trim();
        return $"/apps/{app}/paperlens/v1";
    }

    public static string BuildRemotePath(string root, string noteId, string revision, bool deleted)
    {
        var kind = deleted ? "tombstones" : "notes";
        return $"{root.TrimEnd('/')}/{kind}/{noteId}/{revision}.json";
    }

    // ---------------------------------------------------------------- 状态快照

    public SyncStatusSnapshot GetSnapshot()
    {
        AppConfig cfg;
        try { cfg = _config.Load(); } catch { cfg = new AppConfig(); }
        SyncState state;
        try { state = _store.LoadSyncState(); } catch { state = new SyncState(); }
        var pending = 0;
        try { pending = _store.CountOutbox(); } catch { /* ignore */ }
        BaiduAuthStatus auth;
        try { auth = _auth.GetStatus(); } catch { auth = new BaiduAuthStatus(); }
        lock (_stateGate)
        {
            return BuildSnapshot(cfg.Sync, state, pending, auth, _isSyncing, _progress, _lastNeedsReauth, _lastOffline);
        }
    }

    private static SyncStatusSnapshot BuildSnapshot(SyncConfig sync, SyncState state, int pending, BaiduAuthStatus auth,
        bool isSyncing, SyncProgress progress, bool needsReauth, bool offline)
    {
        string summary;
        if (isSyncing)
            summary = string.IsNullOrWhiteSpace(progress.Step) ? "正在同步…" : $"{progress.Step}（{Math.Round(progress.Percent)}%）";
        else if (!sync.Enabled)
            summary = "同步未启用";
        else if (!auth.HasAuthorization)
            summary = "未授权：请完成百度网盘授权";
        else if (needsReauth)
            summary = "同步授权已失效，请重新授权";
        else if (offline)
            summary = $"离线 · 待同步 {pending} 条";
        else if (pending > 0)
            summary = $"待同步 {pending} 条";
        else if (state.LastSyncAt.HasValue)
            summary = $"已同步 {state.LastSyncAt.Value:MM-dd HH:mm}";
        else
            summary = "尚未同步";

        return new SyncStatusSnapshot
        {
            IsSyncing = isSyncing,
            Phase = progress.Phase,
            Step = progress.Step,
            Current = progress.Current,
            Total = progress.Total,
            Percent = progress.Percent,
            PendingCount = pending,
            Enabled = sync.Enabled,
            AutoSync = sync.AutoSync,
            ConflictPolicy = SyncConflictPolicies.Normalize(sync.ConflictPolicy),
            NeedsReauthorize = needsReauth,
            IsOffline = offline,
            HasAuthorization = auth.HasAuthorization,
            AuthSummary = auth.Summary ?? "",
            LastSyncAt = state.LastSyncAt,
            LastFullSyncAt = state.LastFullSyncAt,
            LastIncrementalAt = state.LastIncrementalAt,
            LastPushed = state.LastPushed,
            LastPulled = state.LastPulled,
            LastConflicts = state.LastConflicts,
            LastError = state.LastError,
            LastResult = state.LastResult ?? "",
            Summary = summary
        };
    }

    private static SyncProgress CloneProgress(SyncProgress p) => new()
    {
        Phase = p.Phase,
        Step = p.Step,
        Current = p.Current,
        Total = p.Total,
        Percent = p.Percent
    };

    private void Report(IProgress<SyncProgress>? progress, SyncPhase phase, string step, int current, int total, double percent)
    {
        var p = new SyncProgress
        {
            Phase = phase,
            Step = step,
            Current = current,
            Total = total,
            Percent = Math.Clamp(percent, 0, 100)
        };
        lock (_stateGate) _progress = p;
        NotifyProgress(progress, p);
        RaiseStatus();
    }

    private void NotifyProgress(IProgress<SyncProgress>? progress, SyncProgress p)
    {
        var copy = CloneProgress(p);
        try { progress?.Report(copy); } catch (Exception ex) { _log.Warn("同步进度回调异常：" + ex.Message); }
        try { ProgressChanged?.Invoke(copy); } catch (Exception ex) { _log.Warn("同步进度事件处理异常：" + ex.Message); }
    }

    private void RaiseStatus()
    {
        try
        {
            StatusChanged?.Invoke(GetSnapshot());
        }
        catch (Exception ex)
        {
            _log.Warn("同步状态事件处理异常：" + ex.Message);
        }
    }

    // ---------------------------------------------------------------- 对外入口

    /// <summary>自动同步入口：仅在已启用且开启自动同步（以及可选的“分析后同步”）时执行；否则返回 null。</summary>
    public async Task<SyncResult?> TryAutoSyncAsync(bool afterAnalysis = false, CancellationToken ct = default)
    {
        AppConfig cfg;
        try { cfg = _config.Load(); }
        catch (Exception ex)
        {
            _log.Warn("读取同步配置失败，跳过自动同步：" + ex.Message);
            return null;
        }
        if (!cfg.Sync.Enabled || !cfg.Sync.AutoSync) return null;
        if (afterAnalysis && !cfg.Sync.SyncAfterAnalysis) return null;
        return await SyncAsync(SyncMode.Auto, null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 执行一次同步。业务失败（未授权、离线、API 错误、取消）以同步结果返回而不抛出；
    /// 仅当调用方取消时可能抛出 <see cref="OperationCanceledException"/>（本方法内部捕获并返回取消结果，但等待锁的取消会抛出）。
    /// </summary>
    public async Task<SyncResult> SyncAsync(SyncMode mode = SyncMode.Auto, IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        var startedAt = DateTime.Now;
        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        SyncResult result;
        try
        {
            lock (_stateGate)
            {
                _isSyncing = true;
                _lastNeedsReauth = false;
                _lastOffline = false;
                _progress = new SyncProgress { Phase = SyncPhase.Preparing, Step = "准备同步…", Percent = 0 };
            }
            RaiseStatus();
            try
            {
                result = await RunSyncCoreAsync(mode, progress, startedAt, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                result = CompleteCanceled(mode, startedAt, progress);
            }
            catch (SyncException ex)
            {
                result = CompleteFailure(startedAt, ex.Message, needsReauth: false, offline: false, failed: 1, isFull: false, pushed: 0, pulled: 0, conflicts: 0, progress);
            }
        }
        finally
        {
            try
            {
                lock (_stateGate) _isSyncing = false;
                RaiseStatus();
            }
            finally
            {
                // 必须释放互斥锁，否则第一次同步结束后后续同步会永久等待。
                _syncLock.Release();
            }
        }
        return result;
    }

    private SyncResult CompleteCanceled(SyncMode mode, DateTime startedAt, IProgress<SyncProgress>? progress)
    {
        var now = DateTime.Now;
        var state = _store.LoadSyncState();
        state.LastError = "同步已取消。";
        state.LastResult = "同步已取消。";
        try { _store.SaveSyncState(state); } catch (Exception ex) { _log.Warn("保存同步状态失败：" + ex.Message); }
        var p = new SyncProgress { Phase = SyncPhase.Canceled, Step = "同步已取消", Percent = 0 };
        lock (_stateGate)
        {
            _lastNeedsReauth = false;
            _lastOffline = false;
            _progress = p;
        }
        NotifyProgress(progress, p);
        _log.Warn("同步已由用户取消（已上传的修订已从待同步队列移除，其余保留待下次同步）。");
        return new SyncResult
        {
            Succeeded = false,
            Canceled = true,
            IsFullSync = mode != SyncMode.Incremental,
            Message = "同步已取消。",
            StartedAt = startedAt,
            FinishedAt = now
        };
    }

    private SyncResult CompleteFailure(DateTime startedAt, string message, bool needsReauth, bool offline, int failed,
        bool isFull, int pushed, int pulled, int conflicts, IProgress<SyncProgress>? progress)
    {
        var now = DateTime.Now;
        var state = _store.LoadSyncState();
        state.LastPushed = pushed;
        state.LastPulled = pulled;
        state.LastConflicts = conflicts;
        state.LastResult = message;
        state.LastError = message;
        try { _store.SaveSyncState(state); } catch (Exception ex) { _log.Warn("保存同步状态失败：" + ex.Message); }
        var phase = needsReauth ? SyncPhase.NeedsReauthorize : SyncPhase.Failed;
        var p = new SyncProgress
        {
            Phase = phase,
            Step = needsReauth ? "需要重新授权" : offline ? "离线，同步未完成" : "同步失败",
            Percent = 0
        };
        lock (_stateGate)
        {
            _lastNeedsReauth = needsReauth;
            _lastOffline = offline;
            _progress = p;
        }
        NotifyProgress(progress, p);
        _log.Warn($"同步失败：{message}");
        return new SyncResult
        {
            Succeeded = false,
            IsFullSync = isFull,
            NeedsReauthorize = needsReauth,
            IsOffline = offline,
            Pushed = pushed,
            Pulled = pulled,
            Conflicts = conflicts,
            Failed = Math.Max(failed, 1),
            Message = message,
            StartedAt = startedAt,
            FinishedAt = now
        };
    }

    // ---------------------------------------------------------------- 核心流程

    private async Task<SyncResult> RunSyncCoreAsync(SyncMode mode, IProgress<SyncProgress>? progress, DateTime startedAt, CancellationToken ct)
    {
        Report(progress, SyncPhase.Preparing, "检查同步配置与授权…", 0, 0, 2);
        var cfg = _config.LoadRuntime();
        var sync = cfg.Sync;
        if (!sync.Enabled)
        {
            const string msg = "百度网盘同步未启用：请先在“设置”中开启同步并填写 AppKey / AppSecretKey。";
            var p = new SyncProgress { Phase = SyncPhase.Idle, Step = "同步未启用", Percent = 0 };
            lock (_stateGate) _progress = p;
            NotifyProgress(progress, p);
            _log.Info("未执行同步：" + msg);
            return new SyncResult
            {
                Succeeded = false,
                Skipped = true,
                Message = msg,
                StartedAt = startedAt,
                FinishedAt = DateTime.Now
            };
        }
        var cfgErrors = new List<string>();
        ConfigService.ValidateSync(sync, cfgErrors);
        if (cfgErrors.Count > 0)
        {
            var msg = "同步配置无效：" + string.Join("；", cfgErrors);
            _log.Error(msg);
            return CompleteFailure(startedAt, msg, false, false, 1, mode == SyncMode.Full, 0, 0, 0, progress);
        }

        var state = _store.LoadSyncState();
        var isFull = mode == SyncMode.Full || (mode == SyncMode.Auto && state.LastFullSyncAt is null);
        var slot = new TokenSlot();
        var root = BuildRemoteRoot(sync.AppName);
        var createdDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pushed = 0;
        var pulled = 0;
        var conflicts = 0;

        SyncResult Finish(bool succeeded, string message, bool needsReauthorize, bool offline, int failed, bool canceled = false)
        {
            var now = DateTime.Now;
            if (succeeded)
            {
                state.LastSyncAt = now;
                if (isFull) state.LastFullSyncAt = now; else state.LastIncrementalAt = now;
            }
            state.LastPushed = pushed;
            state.LastPulled = pulled;
            state.LastConflicts = conflicts;
            state.LastResult = message;
            state.LastError = succeeded ? null : message;
            try { _store.RebuildIndex(); } catch (Exception ex) { _log.Warn("同步结束重建笔记索引失败：" + ex.Message); }
            try { _store.SaveSyncState(state); } catch (Exception ex) { _log.Warn("保存同步状态失败：" + ex.Message); }

            var phase = canceled ? SyncPhase.Canceled : succeeded ? SyncPhase.Done : needsReauthorize ? SyncPhase.NeedsReauthorize : SyncPhase.Failed;
            var step = succeeded ? "同步完成" : canceled ? "同步已取消" : needsReauthorize ? "需要重新授权" : offline ? "离线，同步未完成" : "同步失败";
            var finalProgress = new SyncProgress { Phase = phase, Step = step, Percent = succeeded ? 100 : 0 };
            lock (_stateGate)
            {
                _lastNeedsReauth = needsReauthorize;
                _lastOffline = offline;
                _progress = finalProgress;
                _lastResult = null; // 结果按需从状态读取
            }
            var result = new SyncResult
            {
                Succeeded = succeeded,
                Canceled = canceled,
                IsFullSync = isFull,
                NeedsReauthorize = needsReauthorize,
                IsOffline = offline,
                Pushed = pushed,
                Pulled = pulled,
                Conflicts = conflicts,
                Failed = failed,
                Message = message,
                StartedAt = startedAt,
                FinishedAt = now
            };
            lock (_stateGate) _lastResult = result;
            NotifyProgress(progress, finalProgress);
            _log.Info($"{(isFull ? "全量" : "增量")}同步{(succeeded ? "完成" : "未完成")}：{message}（上传 {pushed}，下载 {pulled}，冲突 {conflicts}，失败 {failed}，耗时 {(now - startedAt).TotalSeconds:F1}s）");
            return result;
        }

        try
        {
            // 0) 访问令牌
            Report(progress, SyncPhase.Preparing, "获取百度网盘访问令牌…", 0, 0, 4);
            try
            {
                slot.Token = await AcquireTokenAsync(sync, forceRefresh: false, ct).ConfigureAwait(false);
            }
            catch (SyncAuthException aex)
            {
                // 未授权 / 刷新令牌失效 / 授权服务临时不可用：统一转为同步失败结果（不再向调用方泄漏内部异常）
                throw new SyncFailureException(aex.Message, aex.NeedsReauthorize, isOffline: aex.IsTransient && !aex.NeedsReauthorize, aex);
            }

            // 1) 列出远端修订
            Report(progress, SyncPhase.Listing, "列出远端修订…", 0, 0, 8);
            var notesDir = root + "/notes";
            var tombDir = root + "/tombstones";
            var noteFiles = await WithRetryAsync((tok, c) => ListDirAsync(tok, notesDir, c), "列出远端笔记", sync, slot, progress, ct).ConfigureAwait(false);
            var tombFiles = await WithRetryAsync((tok, c) => ListDirAsync(tok, tombDir, c), "列出远端墓碑", sync, slot, progress, ct).ConfigureAwait(false);
            var remoteByNote = GroupRemote(noteFiles, notesDir, tombFiles, tombDir);
            var remoteTotal = remoteByNote.Values.Sum(v => v.Count);
            _log.Info($"同步开始（{(isFull ? "全量" : "增量")}）：远端修订 {remoteTotal} 个，本地待上传 {_store.CountOutbox()} 条。");

            // 2) 下载缺失修订
            var downloads = SelectDownloads(remoteByNote, isFull);
            Report(progress, SyncPhase.Downloading,
                downloads.Count == 0 ? "远端没有需要下载的新修订" : $"下载远端修订（{downloads.Count} 个）…",
                0, downloads.Count, 14);
            for (var i = 0; i < downloads.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var rr = downloads[i];
                Report(progress, SyncPhase.Downloading, $"下载远端修订 {i + 1}/{downloads.Count}…", i + 1, downloads.Count,
                    14 + 30.0 * (i + 1) / Math.Max(1, downloads.Count));
                var bytes = await WithRetryAsync(
                    (tok, c) => _client.DownloadAsync(tok, rr.Path, MaxRemoteDocBytes, c),
                    $"下载远端修订 {rr.NoteId}/{rr.Revision}", sync, slot, progress, ct).ConfigureAwait(false);
                var doc = ParseRemoteDocument(bytes, rr);
                _store.WriteCachedRevision(doc, overwrite: false);
                pulled++;
                _log.Info($"已下载远端修订：{rr.NoteId}/{rr.Revision}（{(rr.IsTombstone ? "墓碑" : "笔记")}，{bytes.Length} 字节）。");
            }
            if (downloads.Count > 0) _store.RebuildIndex();

            // 3) 冲突检测与合并
            Report(progress, SyncPhase.Merging, "检测本地与远端分叉…", 0, 0, 46);
            var uploads = new List<NoteDocument>();
            var uploadSeen = new HashSet<string>(StringComparer.Ordinal);
            var outboxNow = _store.LoadOutbox();
            var deviceId = _store.GetDeviceId();
            foreach (var group in outboxNow.GroupBy(o => o.NoteId, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                var noteId = group.Key;
                var items = group.OrderBy(o => o.QueuedAt).ThenBy(o => o.Revision, StringComparer.Ordinal).ToList();
                remoteByNote.TryGetValue(noteId, out var remoteList);
                var remoteLatest = remoteList?.OrderByDescending(r => r.Revision, StringComparer.Ordinal).FirstOrDefault();
                if (remoteLatest is null)
                {
                    // 远端还没有这个笔记：直接上传本地待同步修订链
                    AddUploads(uploads, uploadSeen, items.Select(o => o.Document));
                    continue;
                }

                var outboxRevs = new HashSet<string>(items.Select(o => o.Revision), StringComparer.Ordinal);
                var remoteRevSet = new HashSet<string>(remoteList!.Select(r => r.Revision), StringComparer.Ordinal);
                if (outboxRevs.Contains(remoteLatest.Revision))
                {
                    // 上次上传已部分成功：已存在于远端的修订移除出队，其余继续上传
                    foreach (var it in items.Where(it => remoteRevSet.Contains(it.Revision)))
                        _store.RemoveOutbox(it.Revision);
                    AddUploads(uploads, uploadSeen, items.Where(it => !remoteRevSet.Contains(it.Revision)).Select(o => o.Document));
                    continue;
                }

                var earliest = items[0];
                var baseRev = !string.IsNullOrWhiteSpace(earliest.Document.BaseRevision)
                    ? earliest.Document.BaseRevision
                    : earliest.Document.ParentRevision;
                if (!string.IsNullOrWhiteSpace(baseRev) && string.Equals(baseRev, remoteLatest.Revision, StringComparison.Ordinal))
                {
                    // 本地修订正是基于远端最新修订的延续：无分叉，直接上传
                    AddUploads(uploads, uploadSeen, items.Select(o => o.Document));
                    continue;
                }

                // ---- 分叉冲突：本地有未上传修订，远端也有不同的最新修订
                var localLatest = items.OrderBy(o => o.Revision, StringComparer.Ordinal).Last().Document;
                var remoteDoc = _store.ReadRevision(noteId, remoteLatest.Revision);
                if (remoteDoc is null)
                {
                    // 理论上远端最新修订已在前一步下载；兜底再下载一次
                    var bytes = await WithRetryAsync(
                        (tok, c) => _client.DownloadAsync(tok, remoteLatest.Path, MaxRemoteDocBytes, c),
                        $"下载远端修订 {noteId}/{remoteLatest.Revision}", sync, slot, progress, ct).ConfigureAwait(false);
                    remoteDoc = ParseRemoteDocument(bytes, remoteLatest);
                    _store.WriteCachedRevision(remoteDoc, overwrite: false);
                    pulled++;
                }

                if (remoteDoc.Deleted == localLatest.Deleted &&
                    !string.IsNullOrEmpty(localLatest.ContentHash) &&
                    string.Equals(remoteDoc.ContentHash ?? "", localLatest.ContentHash, StringComparison.OrdinalIgnoreCase))
                {
                    // 内容完全一致：视为已收敛，丢弃本地未上传修订
                    conflicts++;
                    DropRejectedLocalRevisions(items, remoteDoc.Revision);
                    _log.Info($"同步冲突（内容一致已收敛）：{noteId}｜本地 {localLatest.Revision} 与远端 {remoteDoc.Revision} 内容哈希相同。");
                    continue;
                }

                conflicts++;
                var policy = SyncConflictPolicies.Normalize(sync.ConflictPolicy);
                if (policy == SyncConflictPolicies.LatestWins)
                {
                    var localWins = localLatest.UpdatedAtUtc > remoteDoc.UpdatedAtUtc ||
                                    (localLatest.UpdatedAtUtc == remoteDoc.UpdatedAtUtc &&
                                     string.CompareOrdinal(localLatest.Revision, remoteDoc.Revision) > 0);
                    if (localWins)
                    {
                        var merged = BuildMergedRevision(localLatest, remoteDoc.Revision, deviceId);
                        _store.WriteCachedRevision(merged);
                        _store.EnqueueOutbox(merged);
                        RemoveSupersededOutbox(items, merged.Revision);
                        AddUploads(uploads, uploadSeen, new[] { merged });
                        _log.Info($"同步冲突（latestWins）：本地修订较新，已基于远端 {remoteDoc.Revision} 生成合并修订 {noteId}/{merged.Revision}（原本地 {localLatest.Revision}）。");
                    }
                    else
                    {
                        DropRejectedLocalRevisions(items, remoteDoc.Revision);
                        _log.Info($"同步冲突（latestWins）：远端修订较新，已采用远端 {noteId}/{remoteDoc.Revision}（丢弃本地未上传 {localLatest.Revision}）。");
                    }
                }
                else
                {
                    // keepBoth：远端版本另存为冲突副本（墓碑无正文可存，跳过），本地内容基于远端最新生成合并修订
                    if (!remoteDoc.Deleted)
                    {
                        var copy = BuildConflictCopy(remoteDoc, deviceId);
                        _store.WriteCachedRevision(copy);
                        _store.EnqueueOutbox(copy);
                        AddUploads(uploads, uploadSeen, new[] { copy });
                        _log.Info($"同步冲突（keepBoth）：远端版本已另存为冲突副本《{copy.Title}》（{copy.NoteId}）。");
                    }
                    var mergedKeep = BuildMergedRevision(localLatest, remoteDoc.Revision, deviceId);
                    _store.WriteCachedRevision(mergedKeep);
                    _store.EnqueueOutbox(mergedKeep);
                    RemoveSupersededOutbox(items, mergedKeep.Revision);
                    AddUploads(uploads, uploadSeen, new[] { mergedKeep });
                    _log.Info($"同步冲突（keepBoth）：本地版本已基于远端 {remoteDoc.Revision} 生成合并修订 {noteId}/{mergedKeep.Revision}（原本地 {localLatest.Revision}）。");
                }
            }
            if (conflicts > 0) _store.RebuildIndex();

            // 4) 全量同步：核对本地最新修订是否都已上传（含修复缺失）
            if (isFull)
            {
                foreach (var doc in _store.LoadLatestCachedAll())
                {
                    ct.ThrowIfCancellationRequested();
                    if (_store.HasOutbox(doc.Revision)) continue;
                    if (uploadSeen.Contains(doc.Revision)) continue;
                    remoteByNote.TryGetValue(doc.NoteId, out var remoteList);
                    if (remoteList is not null && remoteList.Any(r => string.Equals(r.Revision, doc.Revision, StringComparison.Ordinal)))
                        continue;
                    _store.EnqueueOutbox(doc);
                    AddUploads(uploads, uploadSeen, new[] { doc });
                }
            }

            // 5) 上传
            Report(progress, SyncPhase.Uploading,
                uploads.Count == 0 ? "没有需要上传的修订" : $"上传本地修订（{uploads.Count} 个）…",
                0, uploads.Count, 50);
            if (uploads.Count > 0)
            {
                foreach (var dir in new[] { root, root + "/notes", root + "/tombstones" })
                {
                    ct.ThrowIfCancellationRequested();
                    if (!createdDirs.Add(dir)) continue;
                    await WithRetryAsync((tok, c) => EnsureDirAsync(tok, dir, c), "创建远端目录", sync, slot, progress, ct).ConfigureAwait(false);
                }
            }
            for (var i = 0; i < uploads.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var doc = uploads[i];
                Report(progress, SyncPhase.Uploading, $"上传修订 {i + 1}/{uploads.Count}…", i + 1, uploads.Count,
                    50 + 38.0 * (i + 1) / Math.Max(1, uploads.Count));
                var remotePath = BuildRemotePath(root, doc.NoteId, doc.Revision, doc.Deleted);
                var dir = remotePath[..remotePath.LastIndexOf('/')];
                if (!_store.HasOutbox(doc.Revision)) _store.EnqueueOutbox(doc);
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(doc, ConfigService.JsonOpts));
                try
                {
                    if (createdDirs.Add(dir))
                    {
                        await WithRetryAsync((tok, c) => EnsureDirAsync(tok, dir, c), "创建远端目录", sync, slot, progress, ct).ConfigureAwait(false);
                    }
                    await WithRetryAsync(async (tok, c) =>
                    {
                        await _client.UploadFileAsync(tok, remotePath, bytes, c).ConfigureAwait(false);
                        return true;
                    }, $"上传修订 {doc.NoteId}/{doc.Revision}", sync, slot, progress, ct).ConfigureAwait(false);
                }
                catch (SyncFailureException ex) when (ex.NeedsReauthorize)
                {
                    throw;
                }
                catch (SyncFailureException ex)
                {
                    // 保留该修订及其后的待同步队列，下次同步继续
                    var remaining = uploads.Count - i;
                    var msg = $"上传失败（{doc.NoteId}/{doc.Revision}）：{ex.Message}";
                    _log.Warn(msg + $"；已保留待同步队列（剩余 {remaining} 个修订）。");
                    return Finish(false, msg, needsReauthorize: false, offline: ex.IsOffline, failed: remaining);
                }
                // 只移除刚刚成功上传的那一个修订；同步期间新产生的本地修订不受影响
                _store.RemoveOutbox(doc.Revision);
                pushed++;
                _log.Info($"已上传修订：{doc.NoteId}/{doc.Revision}（{(doc.Deleted ? "墓碑" : "笔记")}，{bytes.Length} 字节）。");
            }

            // 6) 收尾
            Report(progress, SyncPhase.Indexing, "保存同步状态并重建笔记索引…", 0, 0, 95);
            var summary = $"同步完成（{(isFull ? "全量" : "增量")}）：上传 {pushed}，下载 {pulled}，冲突 {conflicts}";
            return Finish(true, summary, needsReauthorize: false, offline: false, failed: 0);
        }
        catch (SyncFailureException ex)
        {
            var msg = ex.Message;
            _log.Warn($"同步中断：{msg}");
            return Finish(false, msg, ex.NeedsReauthorize, ex.IsOffline, failed: Math.Max(1, 0));
        }
    }

    // ---------------------------------------------------------------- 远端枚举与解析

    private sealed class RemoteRevision
    {
        public string NoteId { get; set; } = "";
        public string Revision { get; set; } = "";
        public string Path { get; set; } = "";
        public bool IsTombstone { get; set; }
    }

    private Dictionary<string, List<RemoteRevision>> GroupRemote(List<BaiduRemoteFile> noteFiles, string notesDir,
        List<BaiduRemoteFile> tombFiles, string tombDir)
    {
        var map = new Dictionary<string, List<RemoteRevision>>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void AddRange(IEnumerable<BaiduRemoteFile> files, string baseDir, bool tomb)
        {
            foreach (var f in files)
            {
                if (f is null || f.IsDir) continue;
                var rr = ParseRemotePath(f.Path, baseDir, tomb);
                if (rr is null) continue;
                if (!seen.Add(rr.NoteId + "/" + rr.Revision)) continue;
                if (!map.TryGetValue(rr.NoteId, out var list))
                {
                    list = new List<RemoteRevision>();
                    map[rr.NoteId] = list;
                }
                list.Add(rr);
            }
        }
        AddRange(noteFiles, notesDir, false);
        AddRange(tombFiles, tombDir, true);
        return map;
    }

    private RemoteRevision? ParseRemotePath(string path, string baseDir, bool tomb)
    {
        var p = (path ?? "").Replace('\\', '/').TrimEnd('/');
        var dir = baseDir.TrimEnd('/') + "/";
        if (!p.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
        {
            // 个别情况下 listall 返回的路径大小写不同；按不区分大小写截取
            var idx = p.IndexOf(dir, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            p = p[(idx + dir.Length)..];
        }
        else
        {
            p = p[dir.Length..];
        }
        var parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return null;
        var noteId = parts[0].Trim();
        var file = parts[1];
        if (!file.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return null;
        var rev = file[..^5];
        if (!IsHex32(noteId) || !Ulid.IsValid(rev)) return null;
        return new RemoteRevision
        {
            NoteId = noteId.ToLowerInvariant(),
            Revision = rev,
            Path = baseDir.TrimEnd('/') + "/" + noteId.ToLowerInvariant() + "/" + rev + ".json",
            IsTombstone = tomb
        };
    }

    private static bool IsHex32(string? value)
    {
        if (value is null || value.Length != 32) return false;
        foreach (var c in value)
        {
            var ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    private List<RemoteRevision> SelectDownloads(Dictionary<string, List<RemoteRevision>> remoteByNote, bool isFull)
    {
        var list = new List<RemoteRevision>();
        foreach (var pair in remoteByNote)
        {
            var revs = pair.Value;
            IEnumerable<RemoteRevision> candidates = isFull
                ? revs
                : new[] { revs.OrderByDescending(r => r.Revision, StringComparer.Ordinal).First() };
            foreach (var r in candidates)
            {
                try
                {
                    var file = _store.GetRevisionFile(r.NoteId, r.Revision);
                    if (!File.Exists(file)) list.Add(r);
                }
                catch (Exception ex)
                {
                    _log.Warn($"跳过无法解析的远端修订路径 {r.Path}：{ex.Message}");
                }
            }
        }
        return list
            .OrderBy(r => r.NoteId, StringComparer.Ordinal)
            .ThenBy(r => r.Revision, StringComparer.Ordinal)
            .ToList();
    }

    private NoteDocument ParseRemoteDocument(byte[] bytes, RemoteRevision rr)
    {
        NoteDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<NoteDocument>(Encoding.UTF8.GetString(bytes), ConfigService.JsonOpts);
        }
        catch (JsonException ex)
        {
            throw new SyncFailureException($"远端修订文件不是合法的笔记 JSON（{rr.NoteId}/{rr.Revision}）：{ex.Message}", false, false, ex);
        }
        if (doc is null)
            throw new SyncFailureException($"远端修订文件为空（{rr.NoteId}/{rr.Revision}）。", false, false);

        // 以路径中的标识为准，避免文件内容中的字段被篡改或缺失
        doc.NoteId = rr.NoteId;
        doc.Revision = rr.Revision;
        doc.Kind = NoteKinds.Normalize(doc.Kind);
        doc.Title ??= "";
        doc.ContentMarkdown ??= "";
        doc.PaperIds ??= new List<string>();
        doc.Tags ??= new List<string>();
        doc.Annotations ??= new List<NoteAnnotation>();
        doc.DeviceId ??= "";
        foreach (var a in doc.Annotations)
        {
            if (a is null) continue;
            a.Anchor ??= new NoteAnchor();
            a.Comment ??= "";
        }
        if (doc.UpdatedAtUtc == default && doc.UpdatedAt != default)
            doc.UpdatedAtUtc = DateTime.SpecifyKind(doc.UpdatedAt, DateTimeKind.Local).ToUniversalTime();
        var stored = doc.ContentHash ?? "";
        doc.RefreshHash();
        if (!string.IsNullOrEmpty(stored) && !string.Equals(stored, doc.ContentHash, StringComparison.OrdinalIgnoreCase))
            _log.Warn($"远端修订 {rr.NoteId}/{rr.Revision} 的 contentHash 与内容不一致，已按内容重算。");
        return doc;
    }

    // ---------------------------------------------------------------- 合并与冲突辅助

    private static void AddUploads(List<NoteDocument> uploads, HashSet<string> seen, IEnumerable<NoteDocument> docs)
    {
        foreach (var d in docs)
        {
            if (d is null || string.IsNullOrWhiteSpace(d.NoteId) || string.IsNullOrWhiteSpace(d.Revision)) continue;
            if (seen.Add(d.Revision)) uploads.Add(d);
        }
    }

    private void RemoveSupersededOutbox(List<OutboxItem> items, string keepRevision)
    {
        foreach (var it in items)
        {
            if (string.Equals(it.Revision, keepRevision, StringComparison.Ordinal)) continue;
            _store.RemoveOutbox(it.Revision);
        }
    }

    /// <summary>策略判定丢弃本地未上传修订：移出 outbox，并删除修订号大于远端修订的本地缓存（避免其仍被当作最新修订）。</summary>
    private void DropRejectedLocalRevisions(List<OutboxItem> items, string remoteRevision)
    {
        foreach (var it in items)
        {
            _store.RemoveOutbox(it.Revision);
            if (string.CompareOrdinal(it.Revision, remoteRevision) > 0)
                TryDeleteCachedRevision(it.NoteId, it.Revision);
        }
    }

    private void TryDeleteCachedRevision(string noteId, string revision)
    {
        try
        {
            var file = _store.GetRevisionFile(noteId, revision);
            if (File.Exists(file)) File.Delete(file);
        }
        catch (Exception ex)
        {
            _log.Warn($"清理被冲突策略丢弃的本地修订失败（{noteId}/{revision}）：{ex.Message}");
        }
    }

    /// <summary>以远端最新修订为父/基线、本地最新内容为准，生成新的合并修订（新 ULID 晚于双方，保证各端收敛）。</summary>
    private static NoteDocument BuildMergedRevision(NoteDocument localLatest, string remoteRevision, string deviceId)
    {
        var now = DateTime.Now;
        var merged = localLatest.Clone();
        merged.SchemaVersion = 1;
        merged.Revision = Ulid.New();
        merged.ParentRevision = remoteRevision;
        merged.BaseRevision = remoteRevision;
        merged.UpdatedAt = now;
        merged.UpdatedAtUtc = DateTime.UtcNow;
        merged.DeviceId = deviceId;
        merged.Deleted = localLatest.Deleted;
        if (merged.Deleted)
        {
            merged.ContentMarkdown = "";
            merged.Annotations = new List<NoteAnnotation>();
        }
        merged.RefreshHash();
        return merged;
    }

    /// <summary>把远端版本另存为一条独立的“冲突副本”笔记（保留双方版本策略）。</summary>
    private static NoteDocument BuildConflictCopy(NoteDocument remoteDoc, string deviceId)
    {
        var now = DateTime.Now;
        var copy = remoteDoc.Clone();
        copy.SchemaVersion = 1;
        copy.NoteId = AppPaths.NewId();
        copy.Revision = Ulid.New();
        copy.ParentRevision = null;
        copy.BaseRevision = null;
        copy.Deleted = false;
        copy.Title = ConflictCopyTitle(remoteDoc.DisplayTitle);
        var tags = (remoteDoc.Tags ?? new List<string>())
            .Where(t => !string.Equals(t, "冲突副本", StringComparison.Ordinal))
            .Take(19)
            .ToList();
        tags.Add("冲突副本");
        copy.Tags = tags;
        copy.CreatedAt = now;
        copy.UpdatedAt = now;
        copy.UpdatedAtUtc = DateTime.UtcNow;
        copy.DeviceId = deviceId;
        copy.RefreshHash();
        return copy;
    }

    public static string ConflictCopyTitle(string originalTitle)
    {
        const string suffix = "（冲突副本：远端版本）";
        var baseTitle = string.IsNullOrWhiteSpace(originalTitle) ? "未命名笔记" : originalTitle.Trim();
        if (baseTitle.EndsWith(suffix, StringComparison.Ordinal)) return baseTitle;
        var maxBase = Math.Max(10, 200 - suffix.Length);
        if (baseTitle.Length > maxBase) baseTitle = baseTitle[..maxBase];
        return baseTitle + suffix;
    }

    // ---------------------------------------------------------------- 授权与重试

    private sealed class TokenSlot
    {
        public string Token { get; set; } = "";
        public int AuthRefreshCount { get; set; }
    }

    private sealed class SyncAuthException : Exception
    {
        public bool NeedsReauthorize { get; }
        public bool IsTransient { get; }
        public SyncAuthException(string message, bool needsReauthorize, bool isTransient, Exception? inner = null)
            : base(message, inner)
        {
            NeedsReauthorize = needsReauthorize;
            IsTransient = isTransient;
        }
    }

    private sealed class SyncFailureException : Exception
    {
        public bool NeedsReauthorize { get; }
        public bool IsOffline { get; }
        public SyncFailureException(string message, bool needsReauthorize, bool isOffline, Exception? inner = null)
            : base(message, inner)
        {
            NeedsReauthorize = needsReauthorize;
            IsOffline = isOffline;
        }
    }

    private async Task<string> AcquireTokenAsync(SyncConfig sync, bool forceRefresh, CancellationToken ct)
    {
        try
        {
            var token = await _auth.GetValidTokenAsync(sync.AppKey, sync.AppSecretKey, forceRefresh, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(token))
                throw new SyncAuthException("百度网盘未返回有效访问令牌，请重新授权。", needsReauthorize: true, isTransient: false);
            return token;
        }
        catch (BaiduAuthException ex)
        {
            throw new SyncAuthException(ex.Message, ex.NeedsReauthorize, ex.IsTransient, ex);
        }
    }

    private async Task<List<BaiduRemoteFile>> ListDirAsync(string token, string dir, CancellationToken ct)
    {
        try
        {
            return await _client.ListAllAsync(token, dir, recursive: true, ct).ConfigureAwait(false);
        }
        catch (BaiduApiException ex) when (ex.IsNotFound || ex.Errno == -7)
        {
            // 目录尚未创建（首次同步）视为空目录
            return new List<BaiduRemoteFile>();
        }
    }

    private async Task<bool> EnsureDirAsync(string token, string dir, CancellationToken ct)
    {
        try
        {
            await _client.EnsureDirectoryAsync(token, dir, ct).ConfigureAwait(false);
            return true;
        }
        catch (BaiduApiException ex) when (ex.NeedsReauth) { throw; }
        catch (BaiduApiException ex) when (ex.IsTransient) { throw; }
        catch (BaiduApiException ex)
        {
            // 非鉴权、非临时性的目录创建失败：记录后继续上传（precreate 的 autoinit=1 可能自动创建目录）
            _log.Warn($"创建远端目录失败（忽略，继续上传）：{dir}｜{ex.Message}");
            return false;
        }
    }

    private TimeSpan ComputeDelay(int attempt)
    {
        if (_retryDelay is not null) return _retryDelay(attempt);
        var baseMs = 1500d * Math.Pow(2, Math.Max(0, attempt - 1));
        var capped = Math.Min(60000d, baseMs);
        var jitter = 0.8 + Random.Shared.NextDouble() * 0.4; // ±20% 抖动，避免多端同时重试造成拥塞
        return TimeSpan.FromMilliseconds(Math.Round(capped * jitter));
    }

    private static (bool Retryable, bool NeedsReauth, bool Offline, string Message) Classify(Exception ex)
    {
        switch (ex)
        {
            case BaiduApiException b:
                return (b.IsTransient, b.NeedsReauth, b.Errno == -1 && b.HttpStatus is null, b.Message);
            case SyncAuthException a:
                return (a.IsTransient, a.NeedsReauthorize, a.IsTransient, a.Message);
            case BaiduAuthException ba:
                return (ba.IsTransient, ba.NeedsReauthorize, ba.IsTransient, ba.Message);
            case HttpRequestException h:
                return (true, false, true, "网络请求失败：" + h.Message);
            case IOException io:
                return (true, false, true, "网络读写失败：" + io.Message);
            case OperationCanceledException:
                return (true, false, true, "请求超时或连接中断。");
            default:
                return (false, false, false, ex.Message);
        }
    }

    /// <summary>
    /// 统一重试包装：临时错误（限流 31034、网络/超时、5xx）按指数退避+抖动最多重试 MaxRetries 次；
    /// 令牌失效（errno -6/111/401）自动强制刷新一次令牌后重试（不消耗重试次数）；刷新也失效则标记需重新授权。
    /// </summary>
    private async Task<T> WithRetryAsync<T>(Func<string, CancellationToken, Task<T>> action, string what,
        SyncConfig sync, TokenSlot slot, IProgress<SyncProgress>? progress, CancellationToken ct)
    {
        var maxRetries = Math.Clamp(sync.MaxRetries, 0, 10);
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await action(slot.Token, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var (retryable, needsReauth, offline, message) = Classify(ex);
                if (needsReauth)
                {
                    if (slot.AuthRefreshCount < 1)
                    {
                        slot.AuthRefreshCount++;
                        _log.Warn($"{what}遇到令牌失效，尝试自动刷新访问令牌后重试…");
                        try
                        {
                            slot.Token = await AcquireTokenAsync(sync, forceRefresh: true, ct).ConfigureAwait(false);
                            attempt--; // 令牌刷新不计入重试次数
                            continue;
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (SyncAuthException aex)
                        {
                            if (aex.NeedsReauthorize)
                                throw new SyncFailureException(aex.Message, needsReauthorize: true, isOffline: false, inner: aex);
                            if (!aex.IsTransient)
                                throw new SyncFailureException(aex.Message, needsReauthorize: false, isOffline: false, inner: aex);
                            retryable = true;
                            offline = true;
                            message = aex.Message;
                        }
                    }
                    else
                    {
                        throw new SyncFailureException(message, needsReauthorize: true, isOffline: false, inner: ex);
                    }
                }
                if (!retryable || attempt >= maxRetries)
                    throw new SyncFailureException(message, needsReauthorize: false, isOffline: offline, inner: ex);

                var delay = ComputeDelay(attempt + 1);
                _log.Warn($"{what}失败（第 {attempt + 1}/{maxRetries} 次重试前等待 {(int)delay.TotalMilliseconds}ms）：{message}");
                if (delay > TimeSpan.Zero)
                {
                    try { await Task.Delay(delay, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                }
            }
        }
    }
}
