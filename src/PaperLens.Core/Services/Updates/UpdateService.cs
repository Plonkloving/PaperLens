using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services.Updates;

public sealed class UpdateException : Exception
{
    public UpdateException(string message) : base(message) { }
    public UpdateException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// 应用内更新（检查 → 验签 → 下载 → SHA-256 校验 → 暂存 → 启动独立更新器应用）。
/// 发布清单 manifest.json 使用 RSA-PSS-SHA256 签名（manifest.json.sig），公钥（release_public.pem）内嵌于本程序集；
/// 私钥只保存在发布者本机，绝不入库、不进应用包。更新器 PaperLens.Updater.exe 与主程序同目录，
/// 由它在主程序退出后备份、应用全量/增量包并重启主程序（失败自动回滚）。
/// </summary>
public sealed class UpdateService
{
    public const string DefaultManifestFileName = "manifest.json";
    public const string UpdaterExeName = "PaperLens.Updater.exe";
    public const string MainExeName = "PaperLens.exe";
    private const string ManifestFileName = "manifest.json";
    private const string SignatureFileName = "manifest.json.sig";

    private static readonly Lazy<string> EmbeddedPublicKeyPem = new(() =>
    {
        try { return EmbeddedResources.ReadText("release_public.pem") ?? ""; }
        catch { return ""; }
    });

    private static readonly Regex AssetNameRegex = new(@"^[A-Za-z0-9][A-Za-z0-9._+-]{0,127}$", RegexOptions.Compiled);
    private static readonly Regex Sha256Regex = new(@"^[0-9a-fA-F]{64}$", RegexOptions.Compiled);

    private readonly AppPaths _paths;
    private readonly ConfigService _config;
    private readonly FileLog _log;
    private readonly HttpClient _http;
    private readonly string _publicKeyPem;
    private readonly string _currentVersion;

    public UpdateService(AppPaths paths, ConfigService config, FileLog log, HttpClient? http = null,
        string? currentVersion = null, string? publicKeyPem = null)
    {
        _paths = paths;
        _config = config;
        _log = log;
        _currentVersion = string.IsNullOrWhiteSpace(currentVersion) ? AppPaths.AppVersion : currentVersion!.Trim();
        _publicKeyPem = string.IsNullOrWhiteSpace(publicKeyPem) ? EmbeddedPublicKeyPem.Value : publicKeyPem!;
        if (http is null)
        {
            var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
            _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        }
        else
        {
            _http = http;
        }
    }

    public string CurrentVersion => _currentVersion;

    public string PublicKeyFingerprint
    {
        get
        {
            try { return FingerprintOfPem(_publicKeyPem); }
            catch { return ""; }
        }
    }

    public string StagedPointerFile => Path.Combine(_paths.UpdatesStageDir, "stage.json");

    // ---------------------------------------------------------------- 清单地址

    public static string GetManifestUrl(UpdateConfig? cfg)
    {
        if (cfg is not null && !string.IsNullOrWhiteSpace(cfg.ManifestUrl)) return cfg.ManifestUrl.Trim();
        var repo = cfg?.Repository?.Trim();
        if (string.IsNullOrWhiteSpace(repo)) repo = "Plonkloving/PaperLens";
        return $"https://github.com/{repo}/releases/latest/download/{ManifestFileName}";
    }

    // ---------------------------------------------------------------- 签名验证

    public static (bool Ok, string Message, string Fingerprint) VerifyManifestSignature(byte[] manifestBytes, byte[] signatureBytes, string? publicKeyPem = null)
    {
        try
        {
            var pem = string.IsNullOrWhiteSpace(publicKeyPem) ? EmbeddedPublicKeyPem.Value : publicKeyPem!;
            if (string.IsNullOrWhiteSpace(pem)) return (false, "未配置发布公钥，无法验证发布清单。", "");
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            var fingerprint = FingerprintOfDer(rsa.ExportSubjectPublicKeyInfo());
            if (signatureBytes is null || signatureBytes.Length == 0) return (false, "签名文件为空。", fingerprint);
            var ok = rsa.VerifyData(manifestBytes, signatureBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            return ok ? (true, "发布清单签名有效。", fingerprint) : (false, "RSA-PSS-SHA256 签名与发布清单不匹配。", fingerprint);
        }
        catch (Exception ex)
        {
            return (false, "无法验证签名：" + ex.Message, "");
        }
    }

    private static string FingerprintOfPem(string pem)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(pem);
        return FingerprintOfDer(rsa.ExportSubjectPublicKeyInfo());
    }

    private static string FingerprintOfDer(byte[] spki)
    {
        var hash = SHA256.HashData(spki);
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    public static string ComputeSha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    // ---------------------------------------------------------------- 版本比较

    private static int[]? ParseVersionParts(string? value)
    {
        var text = (value ?? "").Trim().TrimStart('v', 'V');
        if (!Regex.IsMatch(text, @"^\d{1,4}(\.\d{1,4}){0,3}$")) return null;
        var parts = text.Split('.');
        var result = new int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out result[i])) return null;
        }
        return result;
    }

    /// <summary>比较两个点分版本号：a&gt;b 返回正数，相等返回 0，a&lt;b 返回负数。无法解析的版本视为最小。</summary>
    public static int CompareVersions(string? a, string? b)
    {
        var pa = ParseVersionParts(a);
        var pb = ParseVersionParts(b);
        if (pa is null && pb is null) return 0;
        if (pa is null) return -1;
        if (pb is null) return 1;
        for (var i = 0; i < 4; i++)
        {
            var c = pa[i].CompareTo(pb[i]);
            if (c != 0) return c;
        }
        return 0;
    }

    public static bool IsNewerVersion(string latest, string current) => CompareVersions(latest, current) > 0;

    public static bool IsSafeAssetName(string? assetName)
    {
        var name = (assetName ?? "").Trim();
        if (name.Length == 0 || !AssetNameRegex.IsMatch(name)) return false;
        if (name.Contains("..", StringComparison.Ordinal)) return false;
        return name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsValidSha256(string? sha) => sha is not null && Sha256Regex.IsMatch(sha.Trim());

    // ---------------------------------------------------------------- 检查更新

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        var cfg = _config.Load();
        var manifestUrl = GetManifestUrl(cfg.Update);
        var result = new UpdateCheckResult
        {
            CurrentVersion = CurrentVersion,
            SigningKeyFingerprint = PublicKeyFingerprint
        };
        void Report(int percent, string step) =>
            progress?.Report(new UpdateProgress { Percent = Math.Clamp(percent, 0, 100), Step = step });

        Report(3, "读取发布清单…");
        byte[] manifestBytes;
        byte[] sigBytes;
        try
        {
            manifestBytes = await GetSmallAsync(manifestUrl, 8 * 1024 * 1024, "读取发布清单", ct).ConfigureAwait(false);
            sigBytes = await GetSmallAsync(manifestUrl + ".sig", 64 * 1024, "读取发布清单签名", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            result.Message = "检查更新失败：" + FriendlyError(ex, manifestUrl);
            _log.Warn("检查更新失败：" + result.Message);
            return result;
        }

        Report(40, "验证发布清单签名…");
        result.ManifestSha256 = ComputeSha256Hex(manifestBytes);
        result.ManifestSignatureBase64 = Convert.ToBase64String(sigBytes);
        var (sigOk, sigMsg, fingerprint) = VerifyManifestSignature(manifestBytes, sigBytes, _publicKeyPem);
        if (!string.IsNullOrEmpty(fingerprint)) result.SigningKeyFingerprint = fingerprint;
        if (!sigOk)
        {
            result.SignatureVerified = false;
            result.Message = "发布清单签名验证失败，已拒绝该更新（可能是下载被篡改或非官方发布）：" + sigMsg;
            _log.Warn(result.Message);
            return result;
        }
        result.SignatureVerified = true;

        Report(55, "解析发布清单…");
        UpdateManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<UpdateManifest>(Encoding.UTF8.GetString(manifestBytes), ConfigService.JsonOpts);
        }
        catch (JsonException ex)
        {
            result.Message = "发布清单格式无效：" + ex.Message;
            return result;
        }
        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version) || ParseVersionParts(manifest.Version) is null)
        {
            result.Message = "发布清单内容无效：缺少合法的 version 字段。";
            return result;
        }
        manifest.Version = manifest.Version.Trim();
        result.LatestVersion = manifest.Version;
        result.Manifest = manifest;

        if (manifest.Full is null || !IsSafeAssetName(manifest.Full.Asset) || !IsValidSha256(manifest.Full.Sha256) || manifest.Full.Size < 0)
        {
            result.Message = "发布清单内容无效：full 包信息不完整或文件名不安全。";
            return result;
        }

        var cmp = CompareVersions(manifest.Version, CurrentVersion);
        if (cmp <= 0)
        {
            result.Message = cmp == 0
                ? $"当前已是最新版本 v{CurrentVersion}。"
                : $"当前版本 v{CurrentVersion} 不低于发布清单版本 v{manifest.Version}，无需更新。";
            Report(100, "已是最新版本");
            return result;
        }

        // 优先选择与当前版本匹配的增量包，否则使用全量包
        UpdateManifestDelta? delta = null;
        if (manifest.Deltas is not null)
        {
            delta = manifest.Deltas.FirstOrDefault(d =>
                d is not null &&
                string.Equals(d.FromVersion?.Trim(), CurrentVersion, StringComparison.OrdinalIgnoreCase) &&
                IsSafeAssetName(d.Asset) && IsValidSha256(d.Sha256) && d.Size >= 0);
        }
        var isDelta = delta is not null;
        result.IsDelta = isDelta;
        result.AssetName = isDelta ? delta!.Asset.Trim() : manifest.Full.Asset.Trim();
        result.Size = isDelta ? delta!.Size : manifest.Full.Size;
        result.Sha256 = (isDelta ? delta!.Sha256 : manifest.Full.Sha256).Trim().ToLowerInvariant();
        try
        {
            var baseUri = new Uri(manifestUrl);
            result.DownloadUrl = new Uri(baseUri, result.AssetName).AbsoluteUri;
        }
        catch (UriFormatException ex)
        {
            result.Message = "发布清单地址无效：" + ex.Message;
            return result;
        }
        result.Available = true;
        result.Message = $"发现新版本 v{manifest.Version}（{(isDelta ? "增量更新包" : "全量更新包")}，{FormatSize(result.Size)}）。";
        Report(100, "已获取更新信息");
        _log.Info($"检查更新：当前 v{CurrentVersion}，最新 v{manifest.Version}，{(isDelta ? "增量" : "全量")}包 {result.AssetName}（{FormatSize(result.Size)}），签名指纹 {result.SigningKeyFingerprint}。");
        return result;
    }

    private async Task<byte[]> GetSmallAsync(string url, int maxBytes, string action, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new UpdateException($"{action}失败：地址无效（{url}）。");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var resp = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new UpdateException($"{action}失败（HTTP {(int)resp.StatusCode}）。");
            var declared = resp.Content.Headers.ContentLength;
            if (declared.HasValue && declared.Value > maxBytes)
                throw new UpdateException($"{action}失败：响应超过大小上限。");
            await using var stream = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buffer = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (ms.Length + read > maxBytes) throw new UpdateException($"{action}失败：响应超过大小上限。");
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException ex)
        {
            throw new UpdateException($"{action}失败：请求超时。", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException($"{action}失败：无法连接更新服务器（{ex.Message}）。", ex);
        }
    }

    private static string FriendlyError(Exception ex, string url)
    {
        var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
        return ex is UpdateException ? ex.Message : $"无法连接 {host}（{ex.Message}）。";
    }

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / 1024.0 / 1024.0:F1} MB";
    }

    // ---------------------------------------------------------------- 下载并暂存

    public async Task<StagedUpdate> DownloadAndStageAsync(UpdateCheckResult check, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        if (check is null || !check.Available || check.Manifest is null)
            throw new UpdateException("没有可下载的更新：请先检查更新并确认存在新版本。");
        if (!check.SignatureVerified) throw new UpdateException("发布清单尚未通过签名验证，拒绝下载更新包。");
        if (!IsSafeAssetName(check.AssetName)) throw new UpdateException("更新包文件名非法。");
        if (!Uri.TryCreate(check.DownloadUrl, UriKind.Absolute, out var uri))
            throw new UpdateException("更新包下载地址无效。");

        Directory.CreateDirectory(_paths.UpdatesStageDir);
        DiscardStaged();
        var partPath = Path.Combine(_paths.UpdatesStageDir, check.AssetName + ".part");
        var finalPath = Path.Combine(_paths.UpdatesStageDir, check.AssetName);

        void Report(int percent, string step, long received, long total) =>
            progress?.Report(new UpdateProgress { Percent = Math.Clamp(percent, 0, 100), Step = step, BytesReceived = received, TotalBytes = total });

        Report(2, "连接更新服务器…", 0, check.Size);
        try
        {
            using var resp = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new UpdateException($"下载更新包失败（HTTP {(int)resp.StatusCode}）。");
            var total = resp.Content.Headers.ContentLength ?? check.Size;
            var received = 0L;
            string actualHash;
            {
                // 下载流与文件句柄必须在 File.Move 之前释放（Windows 上占用中的文件无法移动）。
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                var lastPercent = -1;
                int read;
                while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    sha.AppendData(buffer, 0, read);
                    received += read;
                    var pct = total > 0 ? (int)Math.Min(85, received * 85 / total) : 40;
                    if (pct != lastPercent)
                    {
                        lastPercent = pct;
                        Report(2 + pct, $"下载更新包… {FormatSize(received)} / {FormatSize(total)}", received, total);
                    }
                }
                await fs.FlushAsync(ct).ConfigureAwait(false);
                actualHash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            }

            Report(88, "校验更新包 SHA-256…", received, total);
            if (check.Size > 0 && received != check.Size)
                throw new UpdateException($"更新包大小不符（期望 {check.Size} 字节，实际 {received} 字节），已丢弃。");
            if (!string.Equals(actualHash, check.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("更新包 SHA-256 校验失败，已丢弃（可能下载不完整或被篡改）。");

            File.Move(partPath, finalPath, overwrite: true);
            var staged = new StagedUpdate
            {
                SchemaVersion = 1,
                FromVersion = CurrentVersion,
                ToVersion = check.LatestVersion,
                PackagePath = finalPath,
                PackageKind = check.IsDelta ? "delta" : "full",
                Size = received,
                Sha256 = actualHash,
                ManifestSignature = check.ManifestSignatureBase64 ?? "",
                ManifestSha256 = check.ManifestSha256 ?? "",
                StagedAt = DateTime.Now
            };
            var json = JsonSerializer.Serialize(staged, ConfigService.JsonOpts);
            var tmp = StagedPointerFile + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, StagedPointerFile, overwrite: true);
            Report(100, "更新包已下载并通过校验，等待应用", received, total);
            _log.Info($"更新包已暂存：v{staged.FromVersion} → v{staged.ToVersion}（{(staged.PackageKind == "delta" ? "增量" : "全量")}，{FormatSize(staged.Size)}，SHA-256 {staged.Sha256[..16]}…，签名指纹 {check.SigningKeyFingerprint}）。");
            return staged;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDelete(partPath);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            TryDelete(partPath);
            throw new UpdateException("下载更新包失败：网络异常或超时（" + ex.Message + "）。", ex);
        }
        catch
        {
            TryDelete(partPath);
            throw;
        }
    }

    public static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }

    // ---------------------------------------------------------------- 待应用记录

    /// <summary>读取已下载并通过校验、且仍适用于当前版本的待应用更新。</summary>
    public StagedUpdate? GetStaged()
    {
        try
        {
            if (!File.Exists(StagedPointerFile)) return null;
            var staged = JsonSerializer.Deserialize<StagedUpdate>(File.ReadAllText(StagedPointerFile, Encoding.UTF8), ConfigService.JsonOpts);
            if (staged is null) return null;
            if (!string.Equals(staged.FromVersion, CurrentVersion, StringComparison.OrdinalIgnoreCase)) return null;
            if (CompareVersions(staged.ToVersion, CurrentVersion) <= 0) return null;
            if (!File.Exists(staged.PackagePath)) return null;
            return staged;
        }
        catch (Exception ex)
        {
            _log.Warn("读取待应用更新记录失败：" + ex.Message);
            return null;
        }
    }

    /// <summary>丢弃已暂存的更新包与待应用记录。</summary>
    public void DiscardStaged()
    {
        try
        {
            if (File.Exists(StagedPointerFile)) File.Delete(StagedPointerFile);
            if (File.Exists(StagedPointerFile + ".tmp")) File.Delete(StagedPointerFile + ".tmp");
            if (Directory.Exists(_paths.UpdatesStageDir))
            {
                foreach (var file in Directory.EnumerateFiles(_paths.UpdatesStageDir, "*.zip"))
                {
                    try { File.Delete(file); } catch { /* ignore */ }
                }
                foreach (var file in Directory.EnumerateFiles(_paths.UpdatesStageDir, "*.part"))
                {
                    try { File.Delete(file); } catch { /* ignore */ }
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warn("清理暂存更新失败：" + ex.Message);
        }
    }

    // ---------------------------------------------------------------- 启动更新器

    /// <summary>
    /// 启动独立更新器 PaperLens.Updater.exe：由它等待主进程退出、备份、应用全量/增量包并重启主程序。
    /// 调用成功后主程序应尽快退出（Application.Quit / Environment.Exit）。
    /// </summary>
    public bool LaunchUpdater(StagedUpdate staged, out string message)
    {
        if (staged is null) throw new ArgumentNullException(nameof(staged));
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var updaterPath = Path.Combine(baseDir, UpdaterExeName);
        var envOverride = Environment.GetEnvironmentVariable("PAPERLENS_UPDATER_PATH");
        if (!string.IsNullOrWhiteSpace(envOverride)) updaterPath = envOverride.Trim();
        if (!File.Exists(updaterPath))
        {
            message = $"未找到更新器程序 {UpdaterExeName}（{updaterPath}）。请确认使用的是完整发布包。";
            return false;
        }
        if (!File.Exists(staged.PackagePath))
        {
            message = "暂存的更新包文件不存在，请重新检查更新并下载。";
            return false;
        }
        var mainExe = Path.Combine(baseDir, MainExeName);
        try
        {
            Directory.CreateDirectory(_paths.LogsDir);
            var psi = new ProcessStartInfo
            {
                FileName = updaterPath,
                WorkingDirectory = baseDir,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--pid"); psi.ArgumentList.Add(Environment.ProcessId.ToString());
            psi.ArgumentList.Add("--app-dir"); psi.ArgumentList.Add(baseDir);
            psi.ArgumentList.Add("--package"); psi.ArgumentList.Add(staged.PackagePath);
            psi.ArgumentList.Add("--sha256"); psi.ArgumentList.Add(staged.Sha256);
            psi.ArgumentList.Add("--from"); psi.ArgumentList.Add(staged.FromVersion);
            psi.ArgumentList.Add("--to"); psi.ArgumentList.Add(staged.ToVersion);
            psi.ArgumentList.Add("--kind"); psi.ArgumentList.Add(staged.PackageKind);
            psi.ArgumentList.Add("--exe"); psi.ArgumentList.Add(mainExe);
            psi.ArgumentList.Add("--backup-root"); psi.ArgumentList.Add(_paths.BackupsDir);
            psi.ArgumentList.Add("--log"); psi.ArgumentList.Add(Path.Combine(_paths.LogsDir, $"updater-{DateTime.Now:yyyyMMdd-HHmmss}.log"));
            var proc = Process.Start(psi);
            if (proc is null)
            {
                message = "无法启动更新器进程。";
                return false;
            }
            message = $"已启动更新器（PID {proc.Id}），主程序退出后将在后台应用 v{staged.ToVersion} 并重启。";
            _log.Info($"已启动更新器：{updaterPath}（更新包 {Path.GetFileName(staged.PackagePath)}，v{staged.FromVersion} → v{staged.ToVersion}）。");
            return true;
        }
        catch (Exception ex)
        {
            message = "启动更新器失败：" + ex.Message;
            _log.Error(message, ex);
            return false;
        }
    }
}
