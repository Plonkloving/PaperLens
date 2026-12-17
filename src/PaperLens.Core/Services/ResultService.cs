using System.Text;
using System.Text.Json;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

public sealed class ResultBundle
{
    public ResultRecord Record { get; set; } = new();
    public string Markdown { get; set; } = "";
}

/// <summary>结果中心：每个结果保存于 data/results/{id}/（meta.json + content.md）。</summary>
public sealed class ResultService
{
    private readonly AppPaths _paths;
    private readonly FileLog _log;
    private readonly object _gate = new();

    public ResultService(AppPaths paths, FileLog log)
    {
        _paths = paths;
        _log = log;
    }

    public async Task SaveAsync(ResultRecord record, string markdown, CancellationToken ct = default)
    {
        if (record is null) throw new ArgumentNullException(nameof(record));
        AppPaths.EnsureSafeId(record.Id);
        var dir = Path.Combine(_paths.ResultsDir, record.Id);
        Directory.CreateDirectory(dir);

        var metaJson = JsonSerializer.Serialize(record, ConfigService.JsonOpts);
        var metaTmp = Path.Combine(dir, "meta.json.tmp");
        var mdTmp = Path.Combine(dir, "content.md.tmp");
        await File.WriteAllTextAsync(metaTmp, metaJson, new UTF8Encoding(false), ct);
        await File.WriteAllTextAsync(mdTmp, markdown ?? "", new UTF8Encoding(false), ct);
        lock (_gate)
        {
            File.Move(mdTmp, Path.Combine(dir, "content.md"), overwrite: true);
            File.Move(metaTmp, Path.Combine(dir, "meta.json"), overwrite: true);
        }
        _log.Info($"结果已保存：{record.KindLabel}｜{record.DisplayTitle}（{record.Id}）");
    }

    public Task<List<ResultRecord>> ListAsync()
    {
        return Task.Run(() =>
        {
            var list = new List<ResultRecord>();
            lock (_gate)
            {
                if (!Directory.Exists(_paths.ResultsDir)) return list;
                foreach (var dir in Directory.EnumerateDirectories(_paths.ResultsDir))
                {
                    var meta = Path.Combine(dir, "meta.json");
                    if (!File.Exists(meta)) continue;
                    try
                    {
                        var rec = JsonSerializer.Deserialize<ResultRecord>(File.ReadAllText(meta, Encoding.UTF8), ConfigService.JsonOpts);
                        if (rec is not null && !string.IsNullOrEmpty(rec.Id)) list.Add(rec);
                    }
                    catch (Exception ex)
                    {
                        _log.Warn($"跳过损坏的结果记录 {meta}：{ex.Message}");
                    }
                }
            }
            return list.OrderByDescending(r => r.CreatedAt).ToList();
        });
    }

    public Task<ResultBundle?> GetAsync(string id)
    {
        return Task.Run(() =>
        {
            try
            {
                AppPaths.EnsureSafeId(id);
                ResultBundle? bundle = null;
                lock (_gate)
                {
                    var dir = Path.Combine(_paths.ResultsDir, id);
                    var meta = Path.Combine(dir, "meta.json");
                    var content = Path.Combine(dir, "content.md");
                    if (!File.Exists(meta)) return null;
                    var rec = JsonSerializer.Deserialize<ResultRecord>(File.ReadAllText(meta, Encoding.UTF8), ConfigService.JsonOpts);
                    if (rec is null) return null;
                    var md = File.Exists(content) ? File.ReadAllText(content, Encoding.UTF8) : "";
                    bundle = new ResultBundle { Record = rec, Markdown = md };
                }
                return bundle;
            }
            catch (Exception ex)
            {
                _log.Warn($"读取结果失败（{id}）：{ex.Message}");
                return null;
            }
        });
    }

    public Task<bool> DeleteAsync(string id)
    {
        return Task.Run(() =>
        {
            AppPaths.EnsureSafeId(id);
            lock (_gate)
            {
                var dir = Path.Combine(_paths.ResultsDir, id);
                if (!Directory.Exists(dir)) return false;
                Directory.Delete(dir, recursive: true);
            }
            _log.Info($"已删除结果：{id}");
            return true;
        });
    }
}
