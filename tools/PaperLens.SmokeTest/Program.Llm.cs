using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using PaperLens.Core.Models;
using PaperLens.Core.Services;

namespace PaperLens.SmokeTest;

internal sealed class HttpReq
{
    public string Method = "";
    public string Path = "";
    public string Authorization = "";
    public string Body = "";
}

internal sealed class HttpResp
{
    public int Status = 200;
    public string Body = "";
    /// <summary>非空时按原始字节发送响应体（用于签名、更新包等二进制内容，避免 UTF-8 文本编解码破坏字节）。</summary>
    public byte[]? BodyBytes;
    public string ContentType = "application/json";
    public string? RetryAfter;
}

/// <summary>最小回环 HTTP/1.1 服务：用于验证 LlmClient 的请求构造、错误翻译、重试与参数兼容。</summary>
internal sealed class MiniHttpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Func<HttpReq, int, HttpResp> _handler;
    private readonly List<HttpReq> _requests = new();
    private int _calls;

    public MiniHttpServer(Func<HttpReq, int, HttpResp> handler)
    {
        _handler = handler;
        _listener.Start();
        _ = Task.Run(AcceptLoopAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public string BaseUrl => $"http://127.0.0.1:{Port}/v1";
    public int RequestCount => Volatile.Read(ref _calls);

    public List<HttpReq> Requests
    {
        get { lock (_requests) return _requests.ToList(); }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                var headerBuf = new MemoryStream();
                var one = new byte[1];
                while (true)
                {
                    var read = await stream.ReadAsync(one, 0, 1, _cts.Token);
                    if (read == 0) return;
                    headerBuf.WriteByte(one[0]);
                    if (headerBuf.Length >= 4)
                    {
                        var arr = headerBuf.GetBuffer();
                        var n = (int)headerBuf.Length;
                        if (arr[n - 4] == '\r' && arr[n - 3] == '\n' && arr[n - 2] == '\r' && arr[n - 1] == '\n') break;
                    }
                }
                var headerText = Encoding.ASCII.GetString(headerBuf.GetBuffer(), 0, (int)headerBuf.Length);
                var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                var req = new HttpReq();
                if (lines.Length > 0)
                {
                    var parts = lines[0].Split(' ');
                    if (parts.Length >= 2) { req.Method = parts[0]; req.Path = parts[1]; }
                }
                var contentLength = 0;
                foreach (var line in lines.Skip(1))
                {
                    var idx = line.IndexOf(':');
                    if (idx <= 0) continue;
                    var key = line[..idx].Trim();
                    var value = line[(idx + 1)..].Trim();
                    if (key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) int.TryParse(value, out contentLength);
                    else if (key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) req.Authorization = value;
                }
                if (contentLength > 0)
                {
                    var body = new byte[contentLength];
                    var got = 0;
                    while (got < contentLength)
                    {
                        var r = await stream.ReadAsync(body, got, contentLength - got, _cts.Token);
                        if (r == 0) break;
                        got += r;
                    }
                    req.Body = Encoding.UTF8.GetString(body, 0, got);
                }
                var index = Interlocked.Increment(ref _calls) - 1;
                lock (_requests) _requests.Add(req);
                var resp = _handler(req, index);
                var bodyBytes = resp.BodyBytes ?? Encoding.UTF8.GetBytes(resp.Body ?? "");
                var sb = new StringBuilder();
                sb.Append("HTTP/1.1 ").Append(resp.Status).Append(' ').Append(resp.Status == 200 ? "OK" : "Error").Append("\r\n");
                sb.Append("Content-Type: ").Append(resp.ContentType ?? "application/json").Append("\r\n");
                sb.Append("Content-Length: ").Append(bodyBytes.Length).Append("\r\n");
                if (!string.IsNullOrEmpty(resp.RetryAfter)) sb.Append("Retry-After: ").Append(resp.RetryAfter).Append("\r\n");
                sb.Append("Connection: close\r\n\r\n");
                var headBytes = Encoding.ASCII.GetBytes(sb.ToString());
                await stream.WriteAsync(headBytes, 0, headBytes.Length, _cts.Token);
                await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length, _cts.Token);
                await stream.FlushAsync(_cts.Token);
            }
        }
        catch
        {
            // 测试用服务：连接被客户端取消或关闭时忽略。
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { /* ignore */ }
        try { _listener.Stop(); } catch { /* ignore */ }
    }
}

internal static partial class Program
{
    private static string ChatJson(string content, string model, int promptTokens, int completionTokens)
        => JsonSerializer.Serialize(new
        {
            id = "chatcmpl-smoke",
            @object = "chat.completion",
            model,
            choices = new[]
            {
                new { index = 0, message = new { role = "assistant", content }, finish_reason = "stop" }
            },
            usage = new { prompt_tokens = promptTokens, completion_tokens = completionTokens, total_tokens = promptTokens + completionTokens }
        });

    private static List<ChatMessage> SampleMessages() => new()
    {
        new ChatMessage { Role = "system", Content = "你是论文分析助手。" },
        new ChatMessage { Role = "user", Content = "请分析这篇论文。" }
    };

    private static async Task TestLlmHttpAsync(Ctx c)
    {
        Console.WriteLine("\n[6] LLM 客户端（本机回环 HTTP 模拟 OpenAI 兼容接口）");
        SetMock(c);

        // ---- 正常调用
        using (var srv = new MiniHttpServer((req, idx) =>
               {
                   var body = idx == 0
                       ? ChatJson("## 1. 论文概览与问题设定\n\n由本地 HTTP 模拟服务返回的分析内容。", "smoke-model", 12, 34)
                       : ChatJson("OK", "smoke-model", 7, 1);
                   return new HttpResp { Status = 200, Body = body };
               }))
        {
            var cfg = new ModelConfig
            {
                PresetId = "custom", BaseUrl = srv.BaseUrl, Model = "smoke-model", ApiKey = "sk-local-test",
                Temperature = 0.2, MaxTokens = 256, TimeoutSeconds = 10, MaxInputChars = 48000
            };
            var resp = await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 0);
            Check("CompleteAsync 返回并解析模型内容", resp.Content.Contains("本地 HTTP 模拟服务返回的分析内容"));
            Check("解析 usage tokens 与模型名", resp.PromptTokens == 12 && resp.CompletionTokens == 34 && resp.Model == "smoke-model" && resp.FinishReason == "stop",
                $"pt={resp.PromptTokens}, ct={resp.CompletionTokens}, model={resp.Model}, finish={resp.FinishReason}");
            var req = srv.Requests[0];
            Check("请求路径自动拼接 /v1/chat/completions", req.Method == "POST" && req.Path == "/v1/chat/completions", req.Method + " " + req.Path);
            Check("请求携带 Bearer 密钥", req.Authorization == "Bearer sk-local-test", req.Authorization);
            Check("请求体包含 model / stream=false / temperature / max_tokens",
                req.Body.Contains("\"model\":\"smoke-model\"") && req.Body.Contains("\"stream\":false") &&
                req.Body.Contains("\"temperature\":0.2") && req.Body.Contains("\"max_tokens\":256"), req.Body.Length > 200 ? req.Body[..200] : req.Body);

            var probe = await c.Llm.TestConnectionAsync(cfg);
            Check("TestConnectionAsync 发送探针并成功返回", probe.Content.Length > 0 && srv.RequestCount == 2);
            var probeReq = srv.Requests[1];
            Check("连接测试使用 max_tokens=16 的极短探针", probeReq.Body.Contains("\"max_tokens\":16") && probeReq.Body.Contains("connectivity probe"), probeReq.Body.Length > 240 ? probeReq.Body[..240] : probeReq.Body);

            // BaseUrl 已带 /chat/completions 时不再重复拼接
            var fullCfg = new ModelConfig
            {
                BaseUrl = srv.BaseUrl + "/chat/completions", Model = "smoke-model", ApiKey = "sk-local-test",
                Temperature = 0.2, MaxTokens = 256, TimeoutSeconds = 10
            };
            await c.Llm.CompleteAsync(fullCfg, SampleMessages(), retryCount: 0);
            Check("BaseUrl 已含 /chat/completions 时不重复拼接", srv.Requests[2].Path == "/v1/chat/completions", srv.Requests[2].Path);
        }

        // ---- 401 认证失败：不重试
        using (var srv = new MiniHttpServer((req, idx) => new HttpResp { Status = 401, Body = "{\"error\":{\"message\":\"Invalid API key provided\"}}" }))
        {
            var cfg = LocalCfg(srv.BaseUrl, "sk-bad");
            LlmException? err = null;
            try { await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 2); } catch (LlmException ex) { err = ex; }
            Check("401 被翻译为认证失败提示", err is not null && err.Message.Contains("认证失败（HTTP 401）") && err.StatusCode == 401 && !err.IsTransient, err?.Message);
            Check("401 不触发自动重试（仅请求 1 次）", srv.RequestCount == 1, $"calls={srv.RequestCount}");
        }

        // ---- 429 限流：指数退避后自动重试成功
        using (var srv = new MiniHttpServer((req, idx) => idx == 0
                   ? new HttpResp { Status = 429, Body = "{\"error\":{\"message\":\"Rate limit reached\"}}", RetryAfter = "1" }
                   : new HttpResp { Status = 200, Body = ChatJson("重试成功", "smoke-model", 5, 6) }))
        {
            var cfg = LocalCfg(srv.BaseUrl, "sk-local-test");
            var sw = Stopwatch.StartNew();
            var resp = await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 1);
            sw.Stop();
            Check("429 退避后重试成功", resp.Content == "重试成功" && srv.RequestCount == 2, $"calls={srv.RequestCount}, content={resp.Content}");
            Check("自动重试前有退避等待（≥1.4s）", sw.ElapsedMilliseconds >= 1400, $"{sw.ElapsedMilliseconds}ms");
        }

        // ---- 429 超过重试次数：抛出带友好信息的可重试异常
        using (var srv = new MiniHttpServer((req, idx) => new HttpResp { Status = 429, Body = "{\"error\":{\"message\":\"Rate limit reached\"}}", RetryAfter = "2" }))
        {
            var cfg = LocalCfg(srv.BaseUrl, "sk-local-test");
            LlmException? err = null;
            try { await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 0); } catch (LlmException ex) { err = ex; }
            Check("429 超出重试次数后抛出限流异常",
                err is not null && err.Message.Contains("HTTP 429") && err.IsTransient && err.Message.Contains("建议等待 2 秒"), err?.Message);
        }

        // ---- 500：标记为可重试（IsTransient）
        using (var srv = new MiniHttpServer((req, idx) => new HttpResp { Status = 500, Body = "{\"error\":{\"message\":\"upstream exploded\"}}" }))
        {
            var cfg = LocalCfg(srv.BaseUrl, "sk-local-test");
            LlmException? err = null;
            try { await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 0); } catch (LlmException ex) { err = ex; }
            Check("500 翻译为服务暂不可用且标记可重试", err is not null && err.Message.Contains("HTTP 500") && err.IsTransient && err.Message.Contains("upstream exploded"), err?.Message);
        }

        // ---- 400 temperature 不兼容：自动去掉参数重发
        using (var srv = new MiniHttpServer((req, idx) => idx == 0
                   ? new HttpResp { Status = 400, Body = "{\"error\":{\"message\":\"Unsupported value: 'temperature' does not support 0.2 with this model.\"}}" }
                   : new HttpResp { Status = 200, Body = ChatJson("兼容成功", "reasoning-model", 3, 2) }))
        {
            var cfg = LocalCfg(srv.BaseUrl, "sk-local-test");
            cfg.Model = "reasoning-model";
            var resp = await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 0);
            var reqs = srv.Requests;
            Check("400 temperature 不兼容时自动改参重发成功", resp.Content == "兼容成功" && reqs.Count == 2, $"calls={reqs.Count}");
            Check("首次请求带 temperature，重发请求省略 temperature",
                reqs.Count == 2 && reqs[0].Body.Contains("\"temperature\"") && !reqs[1].Body.Contains("\"temperature\""),
                reqs.Count == 2 ? reqs[1].Body : "");
        }

        // ---- 400 max_tokens 不兼容：改用 max_completion_tokens
        using (var srv = new MiniHttpServer((req, idx) => idx == 0
                   ? new HttpResp { Status = 400, Body = "{\"error\":{\"message\":\"Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead.\"}}" }
                   : new HttpResp { Status = 200, Body = ChatJson("参数兼容成功", "o-model", 3, 2) }))
        {
            var cfg = LocalCfg(srv.BaseUrl, "sk-local-test");
            cfg.Model = "o-model";
            var resp = await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 0);
            var reqs = srv.Requests;
            Check("400 max_tokens 不兼容时改用 max_completion_tokens 重发",
                resp.Content == "参数兼容成功" && reqs.Count == 2 &&
                reqs[0].Body.Contains("\"max_tokens\"") && !reqs[0].Body.Contains("\"max_completion_tokens\"") &&
                reqs[1].Body.Contains("\"max_completion_tokens\"") && !reqs[1].Body.Contains("\"max_tokens\""),
                reqs.Count == 2 ? reqs[1].Body : $"calls={reqs.Count}");
        }

        // ---- 连接失败
        string deadUrl;
        using (var dead = new MiniHttpServer((req, idx) => new HttpResp { Status = 200, Body = "{}" }))
            deadUrl = dead.BaseUrl;
        {
            var cfg = LocalCfg(deadUrl, "sk-local-test");
            cfg.TimeoutSeconds = 10;
            LlmException? err = null;
            try { await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 0); } catch (LlmException ex) { err = ex; }
            Check("连接失败时给出中文网络错误且标记可重试", err is not null && err.Message.Contains("无法连接模型服务") && err.IsTransient, err?.Message);
        }

        // ---- 非 JSON 响应
        using (var srv = new MiniHttpServer((req, idx) => new HttpResp { Status = 200, Body = "<html><body>bad gateway</body></html>", ContentType = "text/html" }))
        {
            var cfg = LocalCfg(srv.BaseUrl, "sk-local-test");
            LlmException? err = null;
            try { await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 0); } catch (LlmException ex) { err = ex; }
            Check("非 JSON 响应翻译为无法解析错误", err is not null && err.Message.Contains("无法解析"), err?.Message);
        }

        // ---- 空内容
        using (var srv = new MiniHttpServer((req, idx) => new HttpResp { Status = 200, Body = ChatJson("", "smoke-model", 4, 0) }))
        {
            var cfg = LocalCfg(srv.BaseUrl, "sk-local-test");
            LlmException? err = null;
            try { await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 0); } catch (LlmException ex) { err = ex; }
            Check("模型返回空内容时给出明确错误", err is not null && err.Message.Contains("空内容"), err?.Message);
        }

        // ---- 200 但带 error 对象
        using (var srv = new MiniHttpServer((req, idx) => new HttpResp { Status = 200, Body = "{\"error\":{\"message\":\"quota exceeded for project\"}}" }))
        {
            var cfg = LocalCfg(srv.BaseUrl, "sk-local-test");
            LlmException? err = null;
            try { await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 0); } catch (LlmException ex) { err = ex; }
            Check("200 响应内含 error 对象时抛出错误信息", err is not null && err.Message.Contains("quota exceeded for project"), err?.Message);
        }

        // ---- 数组形式 content（部分兼容实现）与 text completion 形式
        using (var srv = new MiniHttpServer((req, idx) => new HttpResp
               {
                   Status = 200,
                   Body = idx == 0
                       ? "{\"model\":\"m\",\"choices\":[{\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"数组片段A\"},{\"type\":\"text\",\"text\":\"数组片段B\"}]}}]}"
                       : "{\"model\":\"m\",\"choices\":[{\"text\":\"text补全内容\"}]}"
               }))
        {
            var cfg = LocalCfg(srv.BaseUrl, "sk-local-test");
            var a = await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 0);
            var b = await c.Llm.CompleteAsync(cfg, SampleMessages(), retryCount: 0);
            Check("兼容 content 为文本片段数组的响应", a.Content == "数组片段A数组片段B", a.Content);
            Check("兼容 choices[0].text 形式的响应", b.Content == "text补全内容", b.Content);
        }

        SetMock(c);
    }

    private static ModelConfig LocalCfg(string baseUrl, string apiKey) => new()
    {
        PresetId = "custom",
        BaseUrl = baseUrl,
        Model = "smoke-model",
        ApiKey = apiKey,
        Temperature = 0.2,
        MaxTokens = 256,
        TimeoutSeconds = 10,
        MaxInputChars = 48000
    };
}
