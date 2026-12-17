using System.Text;
using System.Text.Json;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

/// <summary>论文库：导入（落盘原始文件 + 解析 JSON）、查询、删除。存储于 data/papers/{id}/。</summary>
public sealed class PaperLibraryService
{
    public const long MaxFileBytes = 200L * 1024 * 1024;
    private readonly AppPaths _paths;
    private readonly FileLog _log;
    private readonly object _gate = new();

    public PaperLibraryService(AppPaths paths, FileLog log)
    {
        _paths = paths;
        _log = log;
    }

    public async Task<PaperRecord> ImportAsync(Stream source, string originalFileName, CancellationToken ct = default)
    {
        if (source is null) throw new PaperImportException("文件流为空。");
        var fileName = Path.GetFileName((originalFileName ?? "").Trim());
        if (string.IsNullOrWhiteSpace(fileName)) fileName = "paper";
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (!PaperParser.SupportedExtensions.Contains(ext))
            throw new PaperImportException($"不支持的文件类型：{ext}。支持：{string.Join("、", PaperParser.SupportedExtensions)}。");

        var id = AppPaths.NewId();
        AppPaths.EnsureSafeId(id);
        var dir = Path.Combine(_paths.PapersDir, id);
        var storedPath = Path.Combine(dir, "source" + ext);
        Directory.CreateDirectory(dir);

        try
        {
            // 1) 保存原始文件并限制大小
            long total = 0;
            await using (var fs = new FileStream(storedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    total += read;
                    if (total > MaxFileBytes) throw new PaperImportException("文件超过 200 MB 上限，已取消导入。");
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }
            if (total == 0) throw new PaperImportException("文件内容为空（0 字节）。");

            // 2) 解析
            var record = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var parsed = PaperParser.ParseFile(storedPath, fileName, id);
                parsed.FileSizeBytes = total;
                parsed.StoredFileName = Path.GetFileName(storedPath);
                return parsed;
            }, ct);

            // 3) 原子写入 paper.json
            var json = JsonSerializer.Serialize(record, ConfigService.JsonOpts);
            var tmp = Path.Combine(dir, "paper.json.tmp");
            await File.WriteAllTextAsync(tmp, json, new UTF8Encoding(false), ct);
            File.Move(tmp, Path.Combine(dir, "paper.json"), overwrite: true);

            _log.Info($"导入论文成功：{record.Title}（{record.PageCount} 页，{record.Sections.Count} 节，{record.CharCount} 字符）");
            return record;
        }
        catch (OperationCanceledException)
        {
            TryDeleteDirectory(dir);
            throw;
        }
        catch (PaperImportException)
        {
            TryDeleteDirectory(dir);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(dir);
            _log.Error($"导入论文失败：{fileName}", ex);
            throw new PaperImportException($"导入失败：{ex.Message}", ex);
        }
    }

    public Task<List<PaperRecord>> ListAsync()
    {
        return Task.Run(() =>
        {
            var list = new List<PaperRecord>();
            lock (_gate)
            {
                if (!Directory.Exists(_paths.PapersDir)) return list;
                foreach (var dir in Directory.EnumerateDirectories(_paths.PapersDir))
                {
                    var meta = Path.Combine(dir, "paper.json");
                    if (!File.Exists(meta)) continue;
                    try
                    {
                        var rec = JsonSerializer.Deserialize<PaperRecord>(File.ReadAllText(meta, Encoding.UTF8), ConfigService.JsonOpts);
                        if (rec is not null && !string.IsNullOrEmpty(rec.Id)) list.Add(rec);
                    }
                    catch (Exception ex)
                    {
                        _log.Warn($"跳过损坏的论文记录 {meta}：{ex.Message}");
                    }
                }
            }
            return list.OrderByDescending(p => p.ImportedAt).ToList();
        });
    }

    public Task<PaperRecord?> GetAsync(string id)
    {
        return Task.Run(() =>
        {
            try
            {
                AppPaths.EnsureSafeId(id);
                lock (_gate)
                {
                    var meta = Path.Combine(_paths.PapersDir, id, "paper.json");
                    if (!File.Exists(meta)) return null;
                    return JsonSerializer.Deserialize<PaperRecord>(File.ReadAllText(meta, Encoding.UTF8), ConfigService.JsonOpts);
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"读取论文记录失败（{id}）：{ex.Message}");
                return null;
            }
        });
    }

    public Task<bool> DeleteAsync(string id)
    {
        return Task.Run(() =>
        {
            AppPaths.EnsureSafeId(id);
            var dir = Path.Combine(_paths.PapersDir, id);
            lock (_gate)
            {
                if (!Directory.Exists(dir)) return false;
                Directory.Delete(dir, recursive: true);
            }
            _log.Info($"已删除论文：{id}");
            return true;
        });
    }

    public string GetOriginalFilePath(PaperRecord record)
    {
        AppPaths.EnsureSafeId(record.Id);
        return Path.Combine(_paths.PapersDir, record.Id, record.StoredFileName);
    }

    private static void TryDeleteDirectory(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* ignore */ }
    }
}
