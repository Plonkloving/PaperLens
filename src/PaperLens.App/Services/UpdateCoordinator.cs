using PaperLens.Core.Models;
using PaperLens.Core.Services;
using PaperLens.Core.Services.Updates;

namespace PaperLens.App.Services;

/// <summary>
/// 更新协调器：启动时按配置做一次低优先级检查（不阻塞界面），并把最近一次检查结果/错误暴露给设置页与侧栏。
/// 所有事件都可能在后台线程触发，订阅方需自行切回主线程。
/// </summary>
public sealed class UpdateCoordinator
{
    private readonly ConfigService _config;
    private readonly UpdateService _update;
    private readonly FileLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _startupChecked;

    public UpdateCheckResult? LastResult { get; private set; }
    public string LastError { get; private set; } = "";
    public DateTime? LastCheckedAt { get; private set; }
    public bool IsChecking { get; private set; }
    public bool LastWasManual { get; private set; }

    public event Action? StateChanged;

    public UpdateCoordinator(ConfigService config, UpdateService update, FileLog log)
    {
        _config = config;
        _update = update;
        _log = log;
    }

    /// <summary>启动后调用一次：仅在开启“启动时检查更新”时执行，后台进行，不抛出异常。</summary>
    public void TriggerStartupCheck()
    {
        if (_startupChecked) return;
        _startupChecked = true;
        try
        {
            var cfg = _config.Load();
            if (!cfg.Update.CheckOnStartup) return;
        }
        catch (Exception ex)
        {
            _log.Warn("读取更新配置失败，跳过启动检查：" + ex.Message);
            return;
        }
        _ = Task.Run(async () =>
        {
            try { await CheckAsync(false).ConfigureAwait(false); }
            catch (Exception ex) { _log.Warn("启动检查更新异常：" + ex.Message); }
        });
    }

    /// <summary>检查更新（串行）。业务失败保存在 LastError 并返回 null，不抛出。</summary>
    public async Task<UpdateCheckResult?> CheckAsync(bool manual = true, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            LastError = "已有检查在运行，请稍候。";
            StateChanged?.Invoke();
            return null;
        }
        IsChecking = true;
        LastWasManual = manual;
        LastError = "";
        StateChanged?.Invoke();
        try
        {
            var result = await _update.CheckForUpdatesAsync(progress, ct).ConfigureAwait(false);
            LastResult = result;
            LastCheckedAt = DateTime.Now;
            LastError = "";
            if (result.Available)
                _log.Info($"发现新版本：{result.LatestVersion}（当前 {result.CurrentVersion}，{(result.IsDelta ? "增量" : "全量")}包 {result.AssetName}，签名校验={result.SignatureVerified}）");
            else
                _log.Info($"检查更新完成：当前已是最新版本（{result.CurrentVersion} / 远端 {result.LatestVersion}）");
            return result;
        }
        catch (UpdateException ex)
        {
            LastError = ex.Message;
            LastCheckedAt = DateTime.Now;
            _log.Warn("检查更新失败：" + ex.Message);
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            LastError = "已取消检查更新。";
            return null;
        }
        catch (Exception ex)
        {
            LastError = "检查更新失败：" + ex.Message;
            LastCheckedAt = DateTime.Now;
            _log.Warn("检查更新异常：" + ex.Message);
            return null;
        }
        finally
        {
            IsChecking = false;
            _gate.Release();
            StateChanged?.Invoke();
        }
    }
}
