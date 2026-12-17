using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PaperLens.Core.Services;

namespace PaperLens.Core.Services.Netdisk;

public sealed class BaiduApiException : Exception
{
    public int Errno { get; }
    public string ErrMsg { get; }
    public int? HttpStatus { get; }

    public BaiduApiException(string message, int errno, string? errMsg = null, int? httpStatus = null, Exception? inner = null)
        : base(message, inner)
    {
        Errno = errno;
        ErrMsg = errMsg ?? "";
        HttpStatus = httpStatus;
    }

    /// <summary>令牌无效/过期，需要刷新或重新授权（errno -6 / 111 或 HTTP 401）。</summary>
    public bool NeedsReauth => Errno is -6 or 111 || HttpStatus == 401;
    public bool IsRateLimited => Errno == 31034 || HttpStatus == 429;
    public bool IsNotFound => Errno is 31066 or -9;
    public bool IsPermissionDenied => Errno == 42213;
    public bool IsNoSpace => Errno == -10;
    public bool IsTransient => IsRateLimited || Errno == -1 || HttpStatus is 429 or >= 500;
}

public sealed class BaiduRemoteFile
{
    public long FsId { get; set; }
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public bool IsDir { get; set; }
    public long ServerMtime { get; set; }
    public string? Md5 { get; set; }
    public string? Dlink { get; set; }
}

/// <summary>
/// 百度网盘开放接口客户端（xpan）：
/// listall 分页列举（limit ≤1000）、file/meta 获取 dlink、下载（拼接 access_token 且 User-Agent=pan.baidu.com）、
/// precreate/superfile2/create 分片上传（<4MB 单分片=整体 MD5，>4MB 按 4MB 切块，空 block_list 以 ["0"] 表示）、delete。
/// 错误码统一翻译为 BaiduApiException；不在日志中记录令牌或带 token 的 URL。
/// </summary>
public sealed class BaiduNetdiskClient
{
    public const int ListLimit = 1000;
    public const int BlockSize = 4 * 1024 * 1024;
    public const string DefaultApiBase = "https://pan.baidu.com";
    public const string DefaultUploadBase = "https://d.pcs.baidu.com";

    private readonly HttpClient _http;
    private readonly string _apiBase;
    private readonly string _uploadBase;

    public BaiduNetdiskClient(HttpClient? http = null, string? apiBase = null, string? uploadBase = null)
    {
        if (http is null)
        {
            var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        }
        else
        {
            _http = http;
        }
        _apiBase = (apiBase ?? DefaultApiBase).TrimEnd('/');
        _uploadBase = string.IsNullOrWhiteSpace(uploadBase)
            ? (_apiBase.Contains("pan.baidu.com", StringComparison.OrdinalIgnoreCase) ? DefaultUploadBase : _apiBase)
            : uploadBase!.TrimEnd('/');
    }

    public string ApiBase => _apiBase;
    public string UploadBase => _uploadBase;

    // ---------------------------------------------------------------- 列举 / 元数据

    public async Task<List<BaiduRemoteFile>> ListAllAsync(string accessToken, string remoteDir, bool recursive = true, CancellationToken ct = default)
    {
        EnsureToken(accessToken);
        var result = new List<BaiduRemoteFile>();
        var start = 0;
        for (var page = 0; page < 1000; page++)
        {
            ct.ThrowIfCancellationRequested();
            var url = $"{_apiBase}/rest/2.0/xpan/multimedia?method=listall&access_token={Uri.EscapeDataString(accessToken)}" +
                      $"&path={Uri.EscapeDataString(remoteDir)}&recursion={(recursive ? 1 : 0)}&start={start}&limit={ListLimit}";
            using var doc = await GetJsonAsync(url, "列出网盘文件", ct).ConfigureAwait(false);
            var root = doc.RootElement;
            ThrowIfErrno(root, "列出网盘文件");

            var count = 0;
            if (root.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    count++;
                    result.Add(ParseFile(item));
                }
            }
            if (count < ListLimit) break;
            start += ListLimit;
        }
        return result;
    }

    /// <summary>获取远端文件下载链接（dlink，约 8 小时有效）；文件不存在时返回 null。</summary>
    public async Task<string?> GetDlinkAsync(string accessToken, string remotePath, CancellationToken ct = default)
    {
        EnsureToken(accessToken);
        var url = $"{_apiBase}/rest/2.0/xpan/file?method=meta&access_token={Uri.EscapeDataString(accessToken)}" +
                  $"&path={Uri.EscapeDataString(remotePath)}&dlink=1";
        using var doc = await GetJsonAsync(url, "查询远端文件", ct).ConfigureAwait(false);
        var root = doc.RootElement;
        if (TryGetInt(root, "errno", out var errno) && errno is 31066 or -9) return null;
        ThrowIfErrno(root, "查询远端文件");
        var dlink = GetString(root, "dlink");
        if (string.IsNullOrWhiteSpace(dlink) && root.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
            dlink = GetString(list[0], "dlink");
        return string.IsNullOrWhiteSpace(dlink) ? null : dlink;
    }

    public async Task<byte[]> DownloadAsync(string accessToken, string remotePath, long maxBytes = 32L * 1024 * 1024, CancellationToken ct = default)
    {
        EnsureToken(accessToken);
        var dlink = await GetDlinkAsync(accessToken, remotePath, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(dlink))
            throw new BaiduApiException("远端文件不存在（errno=31066）。", 31066, "not found");
        var url = dlink + (dlink.Contains('?') ? "&" : "?") + "access_token=" + Uri.EscapeDataString(accessToken);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", "pan.baidu.com");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new BaiduApiException("下载远端文件失败：网络异常或超时。", -1, ex.Message, null, ex);
        }
        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                var status = (int)resp.StatusCode;
                throw new BaiduApiException($"下载远端文件失败（HTTP {status}）。", status is 429 or >= 500 ? -1 : -7, $"HTTP {status}", status);
            }
            var declared = resp.Content.Headers.ContentLength;
            if (declared.HasValue && declared.Value > maxBytes)
                throw new BaiduApiException("远端文件超过允许的大小上限。", -8, "too large");
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (ms.Length + read > maxBytes) throw new BaiduApiException("远端文件超过允许的大小上限。", -8, "too large");
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }
    }

    // ---------------------------------------------------------------- 目录

    /// <summary>确保远端目录存在（method=create，isdir=1）；目录已存在（errno 31061/-8）视为成功。</summary>
    public async Task EnsureDirectoryAsync(string accessToken, string remotePath, CancellationToken ct = default)
    {
        EnsureToken(accessToken);
        if (string.IsNullOrWhiteSpace(remotePath) || !remotePath.StartsWith('/'))
            throw new ArgumentException("远端路径必须以 / 开头。", nameof(remotePath));
        var url = $"{_apiBase}/rest/2.0/xpan/file?method=create&access_token={Uri.EscapeDataString(accessToken)}";
        var form = new Dictionary<string, string>
        {
            ["path"] = remotePath,
            ["isdir"] = "1",
            ["size"] = "0",
            ["block_list"] = "[]"
        };
        using var doc = await PostFormAsync(url, form, "创建远端目录", ct).ConfigureAwait(false);
        var root = doc.RootElement;
        if (TryGetInt(root, "errno", out var errno) && errno is 31061 or -8) return;
        ThrowIfErrno(root, "创建远端目录");
    }

    // ---------------------------------------------------------------- 上传

    public static List<string> BuildBlockList(byte[] content)
    {
        var blocks = new List<string>();
        if (content is null || content.Length == 0)
        {
            // 空文件的 block_list 在百度接口中以 ["0"] 表示。
            blocks.Add("0");
            return blocks;
        }
        for (var offset = 0; offset < content.Length; offset += BlockSize)
        {
            var len = Math.Min(BlockSize, content.Length - offset);
            blocks.Add(Md5Hex(content.AsSpan(offset, len)));
        }
        return blocks;
    }

    public static string Md5Hex(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[16];
        MD5.HashData(data, hash);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task UploadFileAsync(string accessToken, string remotePath, byte[] content, CancellationToken ct = default)
    {
        EnsureToken(accessToken);
        if (string.IsNullOrWhiteSpace(remotePath) || !remotePath.StartsWith('/'))
            throw new ArgumentException("远端路径必须以 / 开头。", nameof(remotePath));
        content ??= Array.Empty<byte>();
        var size = (long)content.Length;
        var blockList = BuildBlockList(content);
        var blockJson = JsonSerializer.Serialize(blockList);

        // 1) precreate
        var precreateUrl = $"{_apiBase}/rest/2.0/xpan/file?method=precreate&access_token={Uri.EscapeDataString(accessToken)}";
        var preForm = new Dictionary<string, string>
        {
            ["path"] = remotePath,
            ["size"] = size.ToString(),
            ["isdir"] = "0",
            ["autoinit"] = "1",
            ["rtype"] = "3",
            ["block_list"] = blockJson
        };
        using var preDoc = await PostFormAsync(precreateUrl, preForm, "预上传（precreate）", ct).ConfigureAwait(false);
        var preRoot = preDoc.RootElement;
        ThrowIfErrno(preRoot, "预上传（precreate）");
        var uploadId = GetString(preRoot, "uploadid") ?? "";
        var returnType = TryGetInt(preRoot, "return_type", out var rt) ? rt : 0;
        if (string.IsNullOrWhiteSpace(uploadId) && returnType != 2)
            throw new BaiduApiException("预上传失败：百度网盘未返回 uploadid。", 31023, "missing uploadid");

        // return_type=2 表示秒传成功，无需再上传分片与合并。
        if (returnType == 2) return;

        // 2) superfile2 分片上传
        var partIndex = 0;
        if (content.Length == 0)
        {
            // 空文件仍按单个 0 字节分片处理，部分服务端要求至少一个分片。
            await UploadPartAsync(accessToken, remotePath, uploadId, 0, Array.Empty<byte>(), ct).ConfigureAwait(false);
        }
        else
        {
            for (var offset = 0; offset < content.Length; offset += BlockSize)
            {
                var len = Math.Min(BlockSize, content.Length - offset);
                var part = new byte[len];
                Buffer.BlockCopy(content, offset, part, 0, len);
                await UploadPartAsync(accessToken, remotePath, uploadId, partIndex, part, ct).ConfigureAwait(false);
                partIndex++;
            }
        }

        // 3) create 合并分片
        var createUrl = $"{_apiBase}/rest/2.0/xpan/file?method=create&access_token={Uri.EscapeDataString(accessToken)}";
        var createForm = new Dictionary<string, string>
        {
            ["path"] = remotePath,
            ["size"] = size.ToString(),
            ["isdir"] = "0",
            ["rtype"] = "3",
            ["uploadid"] = uploadId,
            ["block_list"] = blockJson
        };
        using var createDoc = await PostFormAsync(createUrl, createForm, "合并分片（create）", ct).ConfigureAwait(false);
        ThrowIfErrno(createDoc.RootElement, "合并分片（create）");
    }

    private async Task UploadPartAsync(string accessToken, string remotePath, string uploadId, int partSeq, byte[] part, CancellationToken ct)
    {
        var url = $"{_uploadBase}/rest/2.0/pcs/superfile2?method=upload&access_token={Uri.EscapeDataString(accessToken)}" +
                  $"&type=tmpfile&path={Uri.EscapeDataString(remotePath)}&uploadid={Uri.EscapeDataString(uploadId)}&partseq={partSeq}";
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(part);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(fileContent, "file", "part");
        HttpResponseMessage resp;
        try
        {
            resp = await _http.PostAsync(url, form, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new BaiduApiException("上传分片失败：网络异常或超时。", -1, ex.Message, null, ex);
        }
        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonDocument? doc = null;
            try { doc = JsonDocument.Parse(body); } catch { /* 非 JSON 响应 */ }
            using (doc)
            {
                if (doc is not null)
                {
                    var root = doc.RootElement;
                    if (TryGetErrno(root, out var errno) && errno != 0)
                        throw CreateApiException(errno, GetErrMsg(root), "上传分片（superfile2）");
                }
                if (!resp.IsSuccessStatusCode)
                {
                    var status = (int)resp.StatusCode;
                    throw new BaiduApiException($"上传分片失败（HTTP {status}）。", status is 429 or >= 500 ? -1 : status, $"HTTP {status}", status);
                }
                if (doc is null)
                    throw new BaiduApiException("上传分片失败：服务端返回了无法解析的响应。", -1, "invalid json");
            }
        }
    }

    // ---------------------------------------------------------------- 删除

    public async Task<bool> DeleteAsync(string accessToken, string remotePath, CancellationToken ct = default)
    {
        EnsureToken(accessToken);
        var url = $"{_apiBase}/rest/2.0/xpan/file?method=delete&access_token={Uri.EscapeDataString(accessToken)}";
        using var doc = await PostFormAsync(url, new Dictionary<string, string> { ["path"] = remotePath }, "删除远端文件", ct).ConfigureAwait(false);
        var root = doc.RootElement;
        if (TryGetInt(root, "errno", out var errno) && errno is 31066 or -9) return false;
        ThrowIfErrno(root, "删除远端文件");
        return true;
    }

    // ---------------------------------------------------------------- HTTP 辅助

    private static void EnsureToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new BaiduApiException("缺少百度网盘访问令牌。", -6, "missing access token");
    }

    private async Task<JsonDocument> GetJsonAsync(string url, string action, CancellationToken ct)
    {
        HttpResponseMessage resp;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            resp = await _http.GetAsync(url, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new BaiduApiException($"{action}失败：无法连接百度网盘接口，请检查网络或代理。", -1, ex.Message, null, ex);
        }
        using (resp)
        {
            var status = (int)resp.StatusCode;
            string body;
            try { body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new BaiduApiException($"{action}失败：读取响应失败。", -1, ex.Message, status, ex); }
            JsonDocument? doc;
            try { doc = JsonDocument.Parse(body); }
            catch (JsonException ex)
            {
                throw new BaiduApiException($"{action}失败：服务端返回 HTTP {status} 且不是合法 JSON。", -1, "invalid json", status, ex);
            }
            if (!resp.IsSuccessStatusCode)
            {
                try
                {
                    if (TryGetErrno(doc.RootElement, out var errno) && errno != 0)
                    {
                        var ex2 = CreateApiException(errno, GetErrMsg(doc.RootElement), action, status, doc.RootElement);
                        doc.Dispose();
                        throw ex2;
                    }
                }
                catch (BaiduApiException) { throw; }
                doc.Dispose();
                throw new BaiduApiException($"{action}失败（HTTP {status}）。", status is 429 or >= 500 ? -1 : status, $"HTTP {status}", status);
            }
            return doc;
        }
    }

    private async Task<JsonDocument> PostFormAsync(string url, Dictionary<string, string> form, string action, CancellationToken ct)
    {
        HttpResponseMessage resp;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            using var content = new FormUrlEncodedContent(form);
            resp = await _http.PostAsync(url, content, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new BaiduApiException($"{action}失败：无法连接百度网盘接口，请检查网络或代理。", -1, ex.Message, null, ex);
        }
        using (resp)
        {
            var status = (int)resp.StatusCode;
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JsonDocument? doc;
            try { doc = JsonDocument.Parse(body); }
            catch (JsonException ex)
            {
                throw new BaiduApiException($"{action}失败：服务端返回 HTTP {status} 且不是合法 JSON。", -1, "invalid json", status, ex);
            }
            if (!resp.IsSuccessStatusCode)
            {
                if (TryGetErrno(doc.RootElement, out var errno) && errno != 0)
                {
                    var ex2 = CreateApiException(errno, GetErrMsg(doc.RootElement), action);
                    doc.Dispose();
                    throw ex2;
                }
                var ex3 = new BaiduApiException($"{action}失败（HTTP {status}）。", status is 429 or >= 500 ? -1 : status, $"HTTP {status}", status);
                doc.Dispose();
                throw ex3;
            }
            return doc;
        }
    }

    private static BaiduRemoteFile ParseFile(JsonElement item)
    {
        var path = GetString(item, "path") ?? "";
        var isDir = TryGetInt(item, "isdir", out var dir) && dir == 1;
        if (!isDir && path.EndsWith("/", StringComparison.Ordinal)) isDir = true;
        return new BaiduRemoteFile
        {
            FsId = TryGetLong(item, "fs_id", out var fsid) ? fsid : 0,
            Path = path,
            Size = TryGetLong(item, "size", out var size) ? size : 0,
            IsDir = isDir,
            ServerMtime = TryGetLong(item, "server_mtime", out var mtime) ? mtime : 0,
            Md5 = GetString(item, "md5"),
            Dlink = GetString(item, "dlink")
        };
    }

    private static void ThrowIfErrno(JsonElement root, string action)
    {
        if (TryGetErrno(root, out var errno) && errno != 0)
            throw CreateApiException(errno, GetErrMsg(root), action);
    }

    private static bool TryGetErrno(JsonElement root, out int errno)
    {
        errno = 0;
        if (root.ValueKind != JsonValueKind.Object) return false;
        if (root.TryGetProperty("errno", out var e) && TryReadInt(e, out errno)) return true;
        if (root.TryGetProperty("error_code", out var ec) && TryReadInt(ec, out errno)) return true;
        return false;
    }

    private static BaiduApiException CreateApiException(int errno, string errMsg, string action, int? httpStatus = null, JsonElement? root = null)
    {
        var msg = errno switch
        {
            -6 or 111 => $"百度网盘鉴权失败（errno={errno}）：访问令牌无效或已过期，需刷新令牌或重新授权。",
            31034 => "百度网盘接口触发频率限制（errno=31034）：将按退避策略自动重试。",
            31066 => "远端文件或目录不存在（errno=31066）。",
            42213 => "无权访问该网盘路径（errno=42213）：请确认应用已获得网盘权限，且数据位于 /apps/{应用名}/ 目录下。",
            -10 => "百度网盘容量不足（errno=-10），无法继续上传。",
            31023 => $"请求参数错误（errno=31023）：{errMsg}",
            _ => $"{action}失败（errno={errno}）：{(string.IsNullOrWhiteSpace(errMsg) ? "未知错误" : errMsg)}"
        };
        return new BaiduApiException(msg, errno, errMsg, httpStatus);
    }

    private static string GetErrMsg(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return "";
        return GetString(root, "errmsg") ?? GetString(root, "error_msg") ?? GetString(root, "show_msg") ?? GetString(root, "msg") ?? "";
    }

    private static string? GetString(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var v)) return null;
        return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null;
    }

    private static bool TryGetInt(JsonElement item, string name, out int value)
    {
        value = 0;
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var v)) return false;
        return TryReadInt(v, out value);
    }

    private static bool TryReadInt(JsonElement v, out int value)
    {
        value = 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out value)) return true;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out value)) return true;
        return false;
    }

    private static bool TryGetLong(JsonElement item, string name, out long value)
    {
        value = 0;
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var v)) return false;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out value)) return true;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out value)) return true;
        return false;
    }
}
