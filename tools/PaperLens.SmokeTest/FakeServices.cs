using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace PaperLens.SmokeTest;

/// <summary>把发往指定主机的请求重定向到本机回环端口（用于模拟百度 OAuth 等固定域名的 HTTPS 接口）。</summary>
internal sealed class HostRedirectHandler : DelegatingHandler
{
    private readonly string _host;
    private readonly int _port;

    public HostRedirectHandler(string host, int port) : base(new HttpClientHandler())
    {
        _host = host;
        _port = port;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not null && request.RequestUri.Host.Equals(_host, StringComparison.OrdinalIgnoreCase))
        {
            var builder = new UriBuilder(request.RequestUri)
            {
                Scheme = Uri.UriSchemeHttp,
                Host = "127.0.0.1",
                Port = _port
            };
            request.RequestUri = builder.Uri;
        }
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>同步回调的 IProgress 实现（避免 Progress&lt;T&gt; 的异步投递造成断言时序不稳定）。</summary>
internal sealed class InlineProgress<T> : IProgress<T>
{
    private readonly Action<T> _handler;
    public InlineProgress(Action<T> handler) => _handler = handler;
    public void Report(T value) => _handler(value);
}

/// <summary>URL 查询串 / 表单体的轻量解析。</summary>
internal static class HttpQuery
{
    public static (string Path, Dictionary<string, string> Query) Split(string? target)
    {
        var text = target ?? "";
        var qIdx = text.IndexOf('?');
        var path = qIdx >= 0 ? text[..qIdx] : text;
        var query = qIdx >= 0 ? ParseUrlEncoded(text[(qIdx + 1)..]) : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return (path, query);
    }

    public static Dictionary<string, string> ParseUrlEncoded(string? text)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(text)) return dict;
        foreach (var pair in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            var key = idx >= 0 ? pair[..idx] : pair;
            var value = idx >= 0 ? pair[(idx + 1)..] : "";
            dict[Decode(key)] = Decode(value);
        }
        return dict;
    }

    private static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));
}

/// <summary>
/// 本机回环模拟的百度网盘开放平台：OAuth 令牌（授权码 / 刷新令牌）、listall、meta(dlink)、
/// precreate / superfile2 分片上传 / create 合并与下载链路，全部按真实客户端使用的参数与响应格式回应。
/// </summary>
internal sealed class FakeBaiduCloud : IDisposable
{
    private readonly MiniHttpServer _srv;
    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Path, SortedDictionary<int, string> Parts)> _uploads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _dlinks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _validTokens = new(StringComparer.Ordinal);
    private int _tokenSeq;
    private int _uploadSeq;
    private int _dlinkSeq;
    private int _tokenCalls;
    private int _listCalls;
    private int _metaCalls;
    private int _downloadCalls;
    private int _precreateCalls;
    private int _partCalls;
    private int _createCalls;
    private string _lastIssuedToken = "";

    public FakeBaiduCloud()
    {
        _srv = new MiniHttpServer((req, _) => Handle(req));
    }

    public int Port => _srv.Port;
    public string ApiBase => $"http://127.0.0.1:{_srv.Port}";
    public int TokenCalls => Volatile.Read(ref _tokenCalls);
    public int ListCalls => Volatile.Read(ref _listCalls);
    public int MetaCalls => Volatile.Read(ref _metaCalls);
    public int DownloadCalls => Volatile.Read(ref _downloadCalls);
    public int PrecreateCalls => Volatile.Read(ref _precreateCalls);
    public int PartCalls => Volatile.Read(ref _partCalls);
    public int CreateCalls => Volatile.Read(ref _createCalls);
    public string LastIssuedToken { get { lock (_gate) return _lastIssuedToken; } }
    public int TokenExpiresIn { get; set; } = 2592000;
    /// <summary>按 grant_type 拦截令牌请求（返回 null 表示正常发放令牌）。</summary>
    public Func<string, HttpResp?>? TokenFault { get; set; }
    /// <summary>按 (access_token, 第几次 listall 调用) 拦截列举请求。</summary>
    public Func<string, int, HttpResp?>? ListFault { get; set; }
    /// <summary>按远端路径拦截 precreate（模拟空间不足等上传失败）。</summary>
    public Func<string, HttpResp?>? PrecreateFault { get; set; }
    /// <summary>创建目录（isdir=1）时返回的 errno；null 表示返回 0。</summary>
    public int? CreateDirErrno { get; set; }

    public HttpClient NewAuthHttp() => new(new HostRedirectHandler("openapi.baidu.com", _srv.Port), disposeHandler: true);
    public HttpClient NewApiHttp() => new() { Timeout = TimeSpan.FromSeconds(30) };

    public List<string> RemotePaths
    {
        get { lock (_gate) return _files.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(); }
    }

    public bool HasRemote(string path)
    {
        lock (_gate) return _files.ContainsKey(path);
    }

    public byte[]? GetRemote(string path)
    {
        lock (_gate) return _files.TryGetValue(path, out var bytes) ? bytes : null;
    }

    public void PutRemote(string path, byte[] bytes)
    {
        lock (_gate) _files[path] = bytes;
    }

    public void InvalidateToken(string token)
    {
        lock (_gate) _validTokens.Remove(token);
    }

    private bool IsValidToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        lock (_gate) return _validTokens.Contains(token);
    }

    private static HttpResp JsonResp(object payload, int status = 200) =>
        new() { Status = status, Body = JsonSerializer.Serialize(payload), ContentType = "application/json" };

    private static HttpResp Error(int errno, string message) => JsonResp(new { errno, errmsg = message });

    public static HttpResp RawJson(int status, string body) =>
        new() { Status = status, Body = body, ContentType = "application/json" };

    private HttpResp Handle(HttpReq req)
    {
        try
        {
            var (route, query) = HttpQuery.Split(req.Path);
            if (string.Equals(route, "/oauth/2.0/token", StringComparison.OrdinalIgnoreCase))
                return HandleToken(query);
            if (string.Equals(route, "/rest/2.0/xpan/multimedia", StringComparison.OrdinalIgnoreCase) && query.GetValueOrDefault("method") == "listall")
                return HandleList(query);
            if (string.Equals(route, "/rest/2.0/xpan/file", StringComparison.OrdinalIgnoreCase))
            {
                return query.GetValueOrDefault("method") switch
                {
                    "meta" => HandleMeta(query),
                    "precreate" => HandlePrecreate(req, query),
                    "create" => HandleCreate(req, query),
                    "delete" => HandleDelete(req, query),
                    _ => Error(-1, "unsupported xpan method")
                };
            }
            if (string.Equals(route, "/rest/2.0/pcs/superfile2", StringComparison.OrdinalIgnoreCase))
                return HandlePart(req, query);
            if (route.StartsWith("/dl/", StringComparison.OrdinalIgnoreCase))
                return HandleDownload(route);
            return new HttpResp { Status = 404, Body = "{\"errno\":-1,\"errmsg\":\"unknown route\"}", ContentType = "application/json" };
        }
        catch (Exception ex)
        {
            return JsonResp(new { errno = -1, errmsg = "fake server error: " + ex.Message }, 500);
        }
    }

    private HttpResp HandleToken(Dictionary<string, string> query)
    {
        Interlocked.Increment(ref _tokenCalls);
        var grant = query.GetValueOrDefault("grant_type", "");
        var fault = TokenFault?.Invoke(grant);
        if (fault is not null) return fault;
        lock (_gate)
        {
            _tokenSeq++;
            var token = "tok-" + _tokenSeq;
            _validTokens.Add(token);
            _lastIssuedToken = token;
            return JsonResp(new
            {
                access_token = token,
                refresh_token = "ref-" + _tokenSeq,
                expires_in = TokenExpiresIn,
                scope = "basic netdisk"
            });
        }
    }

    private HttpResp HandleList(Dictionary<string, string> query)
    {
        var call = Interlocked.Increment(ref _listCalls) - 1;
        var token = query.GetValueOrDefault("access_token", "");
        if (!IsValidToken(token)) return Error(-6, "invalid token");
        var fault = ListFault?.Invoke(token, call);
        if (fault is not null) return fault;
        var dir = (query.GetValueOrDefault("path", "")).TrimEnd('/');
        object[] list;
        lock (_gate)
        {
            list = _files
                .Where(kv => kv.Key.StartsWith(dir + "/", StringComparison.Ordinal))
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => (object)new { fs_id = 1L, path = kv.Key, size = (long)kv.Value.Length, isdir = 0, server_mtime = 0L, md5 = "" })
                .ToArray();
        }
        return JsonResp(new { errno = 0, list });
    }

    private HttpResp HandleMeta(Dictionary<string, string> query)
    {
        Interlocked.Increment(ref _metaCalls);
        if (!IsValidToken(query.GetValueOrDefault("access_token", ""))) return Error(-6, "invalid token");
        var path = query.GetValueOrDefault("path", "");
        string link;
        lock (_gate)
        {
            if (!_files.ContainsKey(path)) return Error(31066, "not found");
            _dlinkSeq++;
            link = "dl-" + _dlinkSeq;
            _dlinks[link] = path;
        }
        return JsonResp(new { errno = 0, dlink = $"http://127.0.0.1:{_srv.Port}/dl/{link}" });
    }

    private HttpResp HandleDownload(string route)
    {
        Interlocked.Increment(ref _downloadCalls);
        var link = route["/dl/".Length..];
        string? path;
        lock (_gate) _dlinks.TryGetValue(link, out path);
        if (path is null) return new HttpResp { Status = 404, Body = "not found", ContentType = "text/plain" };
        var bytes = GetRemote(path);
        if (bytes is null) return new HttpResp { Status = 404, Body = "not found", ContentType = "text/plain" };
        return new HttpResp { Status = 200, BodyBytes = bytes, ContentType = "application/json" };
    }

    private HttpResp HandlePrecreate(HttpReq req, Dictionary<string, string> query)
    {
        Interlocked.Increment(ref _precreateCalls);
        if (!IsValidToken(query.GetValueOrDefault("access_token", ""))) return Error(-6, "invalid token");
        var form = HttpQuery.ParseUrlEncoded(req.Body);
        var path = form.GetValueOrDefault("path", "");
        var fault = PrecreateFault?.Invoke(path);
        if (fault is not null) return fault;
        lock (_gate)
        {
            _uploadSeq++;
            var uploadId = "up-" + _uploadSeq;
            _uploads[uploadId] = (path, new SortedDictionary<int, string>());
            return JsonResp(new { errno = 0, uploadid = uploadId, return_type = 1 });
        }
    }

    private HttpResp HandlePart(HttpReq req, Dictionary<string, string> query)
    {
        Interlocked.Increment(ref _partCalls);
        if (!IsValidToken(query.GetValueOrDefault("access_token", ""))) return Error(-6, "invalid token");
        var uploadId = query.GetValueOrDefault("uploadid", "");
        int.TryParse(query.GetValueOrDefault("partseq", "0"), out var partSeq);
        var content = ExtractMultipartBody(req.Body);
        lock (_gate)
        {
            if (!_uploads.TryGetValue(uploadId, out var upload)) return Error(-1, "unknown uploadid");
            upload.Parts[partSeq] = content;
        }
        return JsonResp(new { errno = 0, md5 = "fake-md5" });
    }

    private HttpResp HandleCreate(HttpReq req, Dictionary<string, string> query)
    {
        Interlocked.Increment(ref _createCalls);
        if (!IsValidToken(query.GetValueOrDefault("access_token", ""))) return Error(-6, "invalid token");
        var form = HttpQuery.ParseUrlEncoded(req.Body);
        if (form.GetValueOrDefault("isdir") == "1")
        {
            var dirErrno = CreateDirErrno;
            return dirErrno is null || dirErrno.Value == 0 ? JsonResp(new { errno = 0 }) : Error(dirErrno.Value, "injected create dir failure");
        }
        var path = form.GetValueOrDefault("path", "");
        var uploadId = form.GetValueOrDefault("uploadid", "");
        lock (_gate)
        {
            if (!_uploads.TryGetValue(uploadId, out var upload)) return Error(-1, "unknown uploadid");
            var sb = new StringBuilder();
            foreach (var part in upload.Parts) sb.Append(part.Value);
            _files[path] = Encoding.UTF8.GetBytes(sb.ToString());
        }
        return JsonResp(new { errno = 0 });
    }

    private HttpResp HandleDelete(HttpReq req, Dictionary<string, string> query)
    {
        if (!IsValidToken(query.GetValueOrDefault("access_token", ""))) return Error(-6, "invalid token");
        var form = HttpQuery.ParseUrlEncoded(req.Body);
        var path = form.GetValueOrDefault("path", "");
        lock (_gate)
        {
            if (!_files.Remove(path)) return Error(31066, "not found");
        }
        return JsonResp(new { errno = 0 });
    }

    private static string ExtractMultipartBody(string body)
    {
        var start = body.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (start < 0) return body;
        start += 4;
        var end = body.LastIndexOf("\r\n--", StringComparison.Ordinal);
        if (end < start) end = body.Length;
        return body[start..end];
    }

    public void Dispose()
    {
        try { _srv.Dispose(); } catch { /* ignore */ }
    }
}

/// <summary>本机回环静态文件服务：按路径返回内存中的 UTF-8 文本 / JSON / 伪更新包字节，用于更新检查与下载测试。</summary>
internal sealed class MiniStaticServer : IDisposable
{
    private readonly MiniHttpServer _srv;
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private int _calls;

    public MiniStaticServer()
    {
        _srv = new MiniHttpServer(Handle);
    }

    public int Port => _srv.Port;
    public string BaseUrl => $"http://127.0.0.1:{_srv.Port}";
    public int Calls => Volatile.Read(ref _calls);

    public void Put(string path, byte[] bytes)
    {
        lock (_files) _files[path.StartsWith('/') ? path : "/" + path] = bytes;
    }

    public void PutText(string path, string text) => Put(path, Encoding.UTF8.GetBytes(text));

    public void Remove(string path)
    {
        lock (_files) _files.Remove(path.StartsWith('/') ? path : "/" + path);
    }

    public string Url(string path) => BaseUrl + (path.StartsWith('/') ? path : "/" + path);

    private HttpResp Handle(HttpReq req, int index)
    {
        Interlocked.Increment(ref _calls);
        var (route, _) = HttpQuery.Split(req.Path);
        byte[]? data;
        lock (_files) _files.TryGetValue(route, out data);
        if (data is null) return new HttpResp { Status = 404, Body = "not found", ContentType = "text/plain" };
        return new HttpResp
        {
            Status = 200,
            BodyBytes = data,
            ContentType = route.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "application/zip" : "application/json"
        };
    }

    public void Dispose()
    {
        try { _srv.Dispose(); } catch { /* ignore */ }
    }
}
