using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PaperLens.Core.Models;

namespace PaperLens.Core.Services;

public sealed class LlmException : Exception
{
    public int? StatusCode { get; }
    public string? Detail { get; }
    public bool IsTransient { get; }

    public LlmException(string message, int? statusCode = null, string? detail = null, bool isTransient = false, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
        Detail = detail;
        IsTransient = isTransient;
    }
}

/// <summary>OpenAI 兼容 /chat/completions 客户端：超时、错误翻译、重试与密钥保护。</summary>
public sealed class LlmClient
{
    private static readonly HttpClient Http = CreateHttpClient();
    private readonly FileLog? _log;

    public LlmClient(FileLog? log = null)
    {
        _log = log;
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static string BuildChatUrl(string baseUrl)
    {
        var url = (baseUrl ?? "").Trim().TrimEnd('/');
        if (url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return url;
        return url + "/chat/completions";
    }

    public static bool IsLocalEndpoint(string baseUrl)
    {
        if (baseUrl.StartsWith("mock://", StringComparison.OrdinalIgnoreCase)) return true;
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)) return false;
        var host = uri.Host.ToLowerInvariant();
        return host is "localhost" or "127.0.0.1" or "::1" or "[::1]" or "0.0.0.0" || host.StartsWith("192.168.");
    }

    public static List<string> ValidateRuntime(ModelConfig cfg, bool requireKey = true)
    {
        var errors = ConfigService.ValidateModel(cfg);
        if (errors.Count > 0) return errors;
        if (requireKey && !cfg.IsMock && string.IsNullOrWhiteSpace(cfg.ApiKey) && !IsLocalEndpoint(cfg.BaseUrl))
            errors.Add("尚未配置 API 密钥：请在“模型配置”中填写，或设置环境变量 PAPERLENS_API_KEY。");
        return errors;
    }

    /// <summary>发送一次完整的对话补全请求（非流式）。</summary>
    public async Task<LlmResponse> CompleteAsync(ModelConfig cfg, IReadOnlyList<ChatMessage> messages, CancellationToken ct = default, int? retryCount = null)
    {
        if (cfg is null) throw new LlmException("模型配置为空。");
        if (messages is null || messages.Count == 0) throw new LlmException("请求消息为空。");

        var validation = ValidateRuntime(cfg);
        if (validation.Count > 0) throw new LlmException(string.Join("；", validation));

        if (cfg.IsMock)
        {
            var swMock = Stopwatch.StartNew();
            await Task.Delay(180, ct);
            var mock = MockResponder.Build(cfg, messages);
            swMock.Stop();
            return new LlmResponse
            {
                Content = mock,
                Model = cfg.Model + " (mock)",
                PromptTokens = 0,
                CompletionTokens = 0,
                LatencyMs = swMock.ElapsedMilliseconds,
                FinishReason = "stop"
            };
        }

        var maxRetries = Math.Max(0, retryCount ?? 2);
        LlmException? last = null;
        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await SendOnceAsync(cfg, messages, ct);
            }
            catch (LlmException ex) when (ex.IsTransient && attempt < maxRetries)
            {
                last = ex;
                var delayMs = 1500 * (int)Math.Pow(2, attempt);
                _log?.Warn($"模型请求暂时失败，{delayMs} ms 后自动重试（第 {attempt + 1}/{maxRetries} 次）：{ex.Message}");
                await Task.Delay(delayMs, ct);
            }
        }
        throw last ?? new LlmException("模型请求失败。");
    }

    private async Task<LlmResponse> SendOnceAsync(ModelConfig cfg, IReadOnlyList<ChatMessage> messages, CancellationToken ct)
    {
        var url = BuildChatUrl(cfg.BaseUrl);
        var sw = Stopwatch.StartNew();
        var omitTemperature = false;
        var useMaxCompletionTokens = false;

        for (var paramFix = 0; paramFix < 3; paramFix++)
        {
            var payload = new Dictionary<string, object?>
            {
                ["model"] = cfg.Model,
                ["messages"] = messages.Select(m => new Dictionary<string, string> { ["role"] = m.Role, ["content"] = m.Content }).ToArray(),
                ["stream"] = false
            };
            if (!omitTemperature) payload["temperature"] = cfg.Temperature;
            if (useMaxCompletionTokens) payload["max_completion_tokens"] = cfg.MaxTokens;
            else payload["max_tokens"] = cfg.MaxTokens;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(cfg.TimeoutSeconds));
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (!string.IsNullOrWhiteSpace(cfg.ApiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey.Trim());
            request.Content = new StringContent(JsonSerializer.Serialize(payload), new UTF8Encoding(false), "application/json");

            HttpResponseMessage response;
            try
            {
                response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException("请求已取消。", ct);
            }
            catch (OperationCanceledException ex)
            {
                throw new LlmException($"请求超时（{cfg.TimeoutSeconds} 秒）：模型服务未在限定时间内返回。可适当调大超时或减少输入长度。", null, null, false, ex);
            }
            catch (HttpRequestException ex)
            {
                throw new LlmException($"无法连接模型服务：{ex.Message}。请检查 API 地址、网络或代理设置。", null, null, true, ex);
            }

            using (response)
            {
                string body;
                try
                {
                    body = await response.Content.ReadAsStringAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new LlmException($"读取响应超时（{cfg.TimeoutSeconds} 秒）。", (int)response.StatusCode);
                }

                if (!response.IsSuccessStatusCode)
                {
                    var (message, retryAfter) = ExtractError(response, body);
                    var status = (int)response.StatusCode;

                    // 个别推理模型不接受 temperature / max_tokens，自动兼容一次。
                    if (status == 400 && message.Contains("temperature", StringComparison.OrdinalIgnoreCase) && !omitTemperature)
                    {
                        omitTemperature = true;
                        continue;
                    }
                    if (status == 400 && message.Contains("max_tokens", StringComparison.OrdinalIgnoreCase) && !useMaxCompletionTokens)
                    {
                        useMaxCompletionTokens = true;
                        continue;
                    }

                    var transient = status is 408 or 429 or >= 500;
                    var friendly = status switch
                    {
                        400 => $"请求被模型服务拒绝（HTTP 400）：{message}",
                        401 => $"认证失败（HTTP 401）：API 密钥无效或已过期。{message}",
                        403 => $"访问被拒绝（HTTP 403）：密钥无权访问该模型或接口。{message}",
                        404 => $"接口或模型不存在（HTTP 404）：请检查 API 地址是否包含正确的 /v1 路径以及模型名称是否正确。{message}",
                        422 => $"请求参数不被接受（HTTP 422）：{message}",
                        429 => $"请求被限流或额度不足（HTTP 429）：{message}",
                        >= 500 => $"模型服务暂时不可用（HTTP {status}）：{message}",
                        _ => $"模型接口返回错误（HTTP {status}）：{message}"
                    };
                    var delayHint = retryAfter.HasValue ? $"（建议等待 {Math.Ceiling(retryAfter.Value.TotalSeconds)} 秒后重试）" : "";
                    throw new LlmException(friendly + delayHint, status, body.Length > 800 ? body[..800] : body, transient);
                }

                LlmResponse parsed;
                try
                {
                    parsed = ParseResponse(body, cfg, sw);
                }
                catch (JsonException ex)
                {
                    throw new LlmException("模型服务返回了无法解析的响应（不是标准 OpenAI 兼容 JSON）。请检查 API 地址是否指向兼容接口。", (int)response.StatusCode, Truncate(body, 500), false, ex);
                }
                parsed.LatencyMs = sw.ElapsedMilliseconds;
                _log?.Info($"模型调用成功：model={parsed.Model}, latency={parsed.LatencyMs} ms, tokens={parsed.PromptTokens}+{parsed.CompletionTokens}");
                return parsed;
            }
        }

        throw new LlmException("请求参数兼容处理失败，无法完成模型调用。");
    }

    private static LlmResponse ParseResponse(string body, ModelConfig cfg, Stopwatch sw)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new LlmException("模型服务返回的 JSON 结构不符合预期。");

        var model = root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? cfg.Model : cfg.Model;
        var content = new StringBuilder();
        string? finishReason = null;

        if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
        {
            var choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String)
                finishReason = fr.GetString();

            if (choice.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object)
            {
                if (msg.TryGetProperty("content", out var c))
                {
                    if (c.ValueKind == JsonValueKind.String) content.Append(c.GetString());
                    else if (c.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var part in c.EnumerateArray())
                        {
                            if (part.ValueKind == JsonValueKind.String) content.Append(part.GetString());
                            else if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                                content.Append(t.GetString());
                        }
                    }
                }
                if (content.Length == 0 && msg.TryGetProperty("refusal", out var refusal) && refusal.ValueKind == JsonValueKind.String)
                    throw new LlmException("模型拒绝了本次请求：" + Truncate(refusal.GetString() ?? "", 300));
            }
            else if (choice.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                content.Append(textEl.GetString());
        }
        else if (root.TryGetProperty("error", out var err))
        {
            throw new LlmException("模型服务返回错误：" + ExtractErrorMessage(err), null, Truncate(body, 600));
        }

        var text = content.ToString().Trim();
        if (text.Length == 0)
        {
            var reason = string.IsNullOrEmpty(finishReason) ? "" : $"（finish_reason={finishReason}）";
            throw new LlmException($"模型返回了空内容{reason}。若为推理模型，请确认服务已开启最终回答输出；也可尝试更换模型或增大最大输出 Tokens。");
        }

        var promptTokens = 0;
        var completionTokens = 0;
        if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            promptTokens = ReadInt(usage, "prompt_tokens");
            completionTokens = ReadInt(usage, "completion_tokens");
        }

        return new LlmResponse
        {
            Content = text,
            Model = model,
            PromptTokens = promptTokens,
            CompletionTokens = completionTokens,
            LatencyMs = sw.ElapsedMilliseconds,
            FinishReason = finishReason
        };
    }

    private static int ReadInt(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var s)) return s;
        return 0;
    }

    private static (string Message, TimeSpan? RetryAfter) ExtractError(HttpResponseMessage response, string body)
    {
        TimeSpan? retryAfter = null;
        var ra = response.Headers.RetryAfter;
        if (ra is not null)
        {
            if (ra.Delta.HasValue) retryAfter = ra.Delta;
            else if (ra.Date.HasValue) retryAfter = ra.Date.Value - DateTimeOffset.UtcNow;
        }

        var message = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
                message = ExtractErrorMessage(err);
            else if (doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                message = m.GetString() ?? "";
            else if (doc.RootElement.ValueKind == JsonValueKind.String)
                message = doc.RootElement.GetString() ?? "";
        }
        catch
        {
            message = Truncate(body, 300);
        }
        if (string.IsNullOrWhiteSpace(message)) message = Truncate(body, 300);
        return (Truncate(message, 400), retryAfter);
    }

    private static string ExtractErrorMessage(JsonElement err)
    {
        if (err.ValueKind == JsonValueKind.String) return err.GetString() ?? "";
        if (err.ValueKind == JsonValueKind.Object)
        {
            if (err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) return m.GetString() ?? "";
            return Truncate(err.GetRawText(), 300);
        }
        return Truncate(err.GetRawText(), 300);
    }

    private static string Truncate(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var t = s.Replace("\r", " ").Replace("\n", " ").Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }

    /// <summary>连接测试：发送一个极短的探针请求，返回结果或抛出带明确原因的 LlmException。</summary>
    public async Task<LlmResponse> TestConnectionAsync(ModelConfig cfg, CancellationToken ct = default)
    {
        var validation = ValidateRuntime(cfg);
        if (validation.Count > 0) throw new LlmException(string.Join("；", validation));

        if (cfg.IsMock)
        {
            await Task.Delay(120, ct);
            return new LlmResponse { Content = "OK（Mock 演示模式）", Model = cfg.Model + " (mock)", LatencyMs = 120 };
        }

        var probe = new ModelConfig
        {
            PresetId = cfg.PresetId,
            BaseUrl = cfg.BaseUrl,
            Model = cfg.Model,
            ApiKey = cfg.ApiKey,
            Temperature = 0,
            MaxTokens = 16,
            TimeoutSeconds = Math.Min(cfg.TimeoutSeconds, 45),
            MaxInputChars = cfg.MaxInputChars
        };
        return await ProbeAsync(probe, ct);
    }

    private async Task<LlmResponse> ProbeAsync(ModelConfig probe, CancellationToken ct)
    {
        // 探针不需要通过 MaxTokens 范围校验，直接走独立的精简请求。
        var url = BuildChatUrl(probe.BaseUrl);
        var payload = new Dictionary<string, object?>
        {
            ["model"] = probe.Model,
            ["messages"] = new[]
            {
                new Dictionary<string, string> { ["role"] = "system", ["content"] = "You are a connectivity probe. Reply with the single word: OK" },
                new Dictionary<string, string> { ["role"] = "user", ["content"] = "ping" }
            },
            ["temperature"] = 0,
            ["max_tokens"] = 16,
            ["stream"] = false
        };
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(probe.TimeoutSeconds));
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(probe.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", probe.ApiKey.Trim());
        request.Content = new StringContent(JsonSerializer.Serialize(payload), new UTF8Encoding(false), "application/json");

        var sw = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException("连接测试已取消。", ct);
        }
        catch (OperationCanceledException ex)
        {
            throw new LlmException($"连接超时（{probe.TimeoutSeconds} 秒）：请检查 API 地址是否可达。", null, null, false, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new LlmException($"无法连接到 API：{ex.Message}。请检查 API 地址、DNS、代理或本地服务是否已启动。", null, null, false, ex);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            if (!response.IsSuccessStatusCode)
            {
                var (message, _) = ExtractError(response, body);
                var code = (int)response.StatusCode;
                var friendly = code switch
                {
                    401 => "认证失败（HTTP 401）：请检查 API 密钥是否正确。",
                    403 => "访问被拒绝（HTTP 403）：该密钥无权访问此接口或模型。",
                    404 => "接口不存在（HTTP 404）：请检查 API 地址是否包含 /v1，或模型名称是否正确。",
                    429 => "请求被限流（HTTP 429）：密钥可用，但配额/频率受限。",
                    _ => $"接口返回 HTTP {code}。"
                };
                throw new LlmException(friendly + " 详情：" + message, code, Truncate(body, 500));
            }

            // 只要能拿到 200 且为 JSON，即视为连接成功；部分服务对极小 max_tokens 会返回空内容但不影响连通性。
            var reply = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                {
                    var msg = choices[0].GetProperty("message");
                    if (msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String) reply = c.GetString() ?? "";
                }
            }
            catch (Exception ex)
            {
                throw new LlmException("接口返回 200，但响应不是合法的 OpenAI 兼容 JSON，请核对 API 地址。", 200, Truncate(body, 500), false, ex);
            }

            sw.Stop();
            return new LlmResponse
            {
                Content = reply.Trim(),
                Model = probe.Model,
                LatencyMs = sw.ElapsedMilliseconds
            };
        }
    }
}
