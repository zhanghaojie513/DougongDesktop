using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DougongDesktop.Ipc;

namespace DougongDesktop.Framework;

/// <summary>从外部 MCP 服务发现到的单个工具元数据。</summary>
public sealed record McpDiscoveredTool(
    string ServerId,
    string ServerName,
    string RemoteName,
    string ToolId,
    string Description,
    JsonElement InputSchema,
    IMcpTransportClient Client);

/// <summary>单个 MCP 客户端传输抽象（支持 stdio 与 Streamable HTTP / SSE）。</summary>
public interface IMcpTransportClient : IAsyncDisposable
{
    string ServerName { get; }
    Task<IReadOnlyList<McpRemoteToolInfo>> InitializeAndListToolsAsync(CancellationToken ct);
    Task<JsonElement> CallToolAsync(string remoteName, JsonElement arguments, CancellationToken ct);
}

public sealed record McpRemoteToolInfo(
    string Name,
    string Description,
    JsonElement InputSchema);

/// <summary>
/// 真实 MCP stdio 客户端（遵循 MCP 2024-11-05 JSON-RPC 2.0 换行分隔协议）：
/// 拉起本地子进程、执行 <c>initialize</c> / <c>notifications/initialized</c> / <c>tools/list</c> / <c>tools/call</c>。
/// </summary>
public sealed class McpStdioClient : IMcpTransportClient
{
    private readonly McpServerConfig _config;
    private readonly string _workspace;
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private Process? _process;
    private bool _initialized;
    private int _nextId;
    private bool _disposed;

    public McpStdioClient(McpServerConfig config, string workspace)
    {
        _config = config;
        _workspace = workspace;
    }

    public string ServerName => _config.Name;

    public async Task<IReadOnlyList<McpRemoteToolInfo>> InitializeAndListToolsAsync(CancellationToken ct)
    {
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureInitializedLockedAsync(ct).ConfigureAwait(false);
            var listResult = await SendRequestLockedAsync("tools/list", new { }, ct).ConfigureAwait(false);
            return McpProtocolHelpers.ParseToolList(listResult);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task<JsonElement> CallToolAsync(string remoteName, JsonElement arguments, CancellationToken ct)
    {
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await EnsureInitializedLockedAsync(ct).ConfigureAwait(false);
            var argsObj = arguments.ValueKind == JsonValueKind.Object
                ? arguments
                : JsonDocument.Parse("{}").RootElement.Clone();
            return await SendRequestLockedAsync("tools/call", new
            {
                name = remoteName,
                arguments = argsObj,
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    private async Task EnsureInitializedLockedAsync(CancellationToken ct)
    {
        EnsureStarted();
        if (_initialized) return;

        _ = await SendRequestLockedAsync("initialize", new
        {
            protocolVersion = "2024-11-05",
            capabilities = new { },
            clientInfo = new { name = "dougong-desktop", version = "1.0.0" },
        }, ct).ConfigureAwait(false);

        await SendNotificationLockedAsync("notifications/initialized", new { }, ct).ConfigureAwait(false);
        _initialized = true;
    }

    private void EnsureStarted()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(McpStdioClient));
        if (_process is { HasExited: false }) return;
        _initialized = false;

        var parts = SplitCommandLine(_config.CommandOrUrl);
        if (parts.Count == 0)
            throw new InvalidOperationException($"MCP 服务 '{_config.Name}' 启动命令为空。");

        var exe = parts[0];
        if (string.Equals(exe, "node", StringComparison.OrdinalIgnoreCase))
            exe = DshPluginManager.ResolveNodeCommand();

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = Directory.Exists(_workspace) ? _workspace : Environment.CurrentDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        for (var i = 1; i < parts.Count; i++)
            psi.ArgumentList.Add(parts[i]);
        if (_config.Args is { Count: > 0 })
        {
            foreach (var arg in _config.Args)
            {
                if (arg is not null)
                    psi.ArgumentList.Add(arg);
            }
        }

        _process = Process.Start(psi)
            ?? throw new InvalidOperationException($"无法启动 MCP stdio 进程：{exe}");

        // 异步排空 stderr，防止子进程日志写满管道阻塞
        var proc = _process;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!proc.HasExited)
                {
                    var line = await proc.StandardError.ReadLineAsync().ConfigureAwait(false);
                    if (line is null) break;
                }
            }
            catch { }
        });
    }

    private async Task SendNotificationLockedAsync(string method, object? @params, CancellationToken ct)
    {
        if (_process is null || _process.HasExited)
            throw new InvalidOperationException($"MCP stdio 服务 '{_config.Name}' 已退出。");

        var payload = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method,
            @params,
        });
        await _process.StandardInput.WriteLineAsync(payload.AsMemory(), ct).ConfigureAwait(false);
        await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task<JsonElement> SendRequestLockedAsync(string method, object? @params, CancellationToken ct)
    {
        if (_process is null || _process.HasExited)
            throw new InvalidOperationException($"MCP stdio 服务 '{_config.Name}' 已退出。");

        var id = Interlocked.Increment(ref _nextId);
        var payload = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id,
            method,
            @params,
        });
        await _process.StandardInput.WriteLineAsync(payload.AsMemory(), ct).ConfigureAwait(false);
        await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);

        while (true)
        {
            var line = await _process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
                throw new InvalidOperationException($"MCP stdio 服务 '{_config.Name}' 在返回 '{method}' 结果前关闭了输出流。");

            var trimmed = line.Trim();
            if (trimmed.Length == 0 || !trimmed.StartsWith('{'))
                continue;

            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                if (!root.TryGetProperty("id", out var idEl))
                    continue; // 忽略服务端推送通知

                var matched = idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out var numId) && numId == id
                    || idEl.ValueKind == JsonValueKind.String && idEl.GetString() == id.ToString();
                if (!matched) continue;

                if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind != JsonValueKind.Null)
                {
                    var errMsg = errEl.TryGetProperty("message", out var m) ? m.GetString() : errEl.GetRawText();
                    throw new InvalidOperationException($"MCP '{_config.Name}' 返回错误：{errMsg}");
                }

                return root.TryGetProperty("result", out var resEl)
                    ? resEl.Clone()
                    : JsonDocument.Parse("{}").RootElement.Clone();
            }
            catch (JsonException)
            {
                // 跳过非 JSON 日志行
            }
        }
    }

    public static List<string> SplitCommandLine(string commandLine)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine)) return result;

        var current = new StringBuilder();
        char? quote = null;
        for (var i = 0; i < commandLine.Length; i++)
        {
            var c = commandLine[i];
            if (quote is { } q)
            {
                if (c == q) quote = null;
                // 只把 \" 和 \\ 当转义。Windows 路径里的 \Users、\Temp 必须原样保留，
                // 否则 `node "C:\Users\...\server.mjs"` 会被拆成不存在的路径，stdio 进程立刻退出。
                else if (c == '\\' && q == '"' && i + 1 < commandLine.Length
                         && commandLine[i + 1] is '"' or '\\')
                    current.Append(commandLine[++i]);
                else
                    current.Append(c);
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }
        if (current.Length > 0)
            result.Add(current.ToString());
        return result;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        try
        {
            if (_process is { HasExited: false } p)
                p.Kill(entireProcessTree: true);
        }
        catch { }
        try { _process?.Dispose(); } catch { }
        _ioGate.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// 真实 MCP Streamable HTTP / SSE 客户端：
/// 支持现代 MCP Streamable HTTP（POST JSON-RPC 返回 JSON 或 text/event-stream，保留 Mcp-Session-Id），
/// 并在必要时兼容旧版 SSE 端点握手。
/// </summary>
public sealed class McpHttpClient : IMcpTransportClient
{
    private readonly McpServerConfig _config;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private string? _sessionId;
    private int _nextId;

    // 旧版 MCP HTTP+SSE（2024-11-05 GET /sse -> event: endpoint -> POST messages + SSE 响应流）状态
    private bool _legacySseMode;
    private Uri? _legacyPostEndpoint;
    private CancellationTokenSource? _sseCts;
    private Task? _sseReaderTask;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _ssePending = new();

    public McpHttpClient(McpServerConfig config, HttpClient? httpClient = null)
    {
        _config = config;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public string ServerName => _config.Name;

    public async Task<IReadOnlyList<McpRemoteToolInfo>> InitializeAndListToolsAsync(CancellationToken ct)
    {
        var url = _config.CommandOrUrl.Trim();
        var preferLegacySse = Uri.TryCreate(url, UriKind.Absolute, out var parsedUri)
            && parsedUri.AbsolutePath.TrimEnd('/').EndsWith("/sse", StringComparison.OrdinalIgnoreCase);

        if (preferLegacySse)
        {
            try
            {
                await ConnectLegacySseAsync(parsedUri!, ct).ConfigureAwait(false);
            }
            catch
            {
                // 若 /sse 实际走 Streamable HTTP，自动回退直连 POST
                await CleanupLegacySseAsync().ConfigureAwait(false);
            }
        }

        if (!_legacySseMode)
        {
            try
            {
                _ = await PostRpcAsync("initialize", new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new { },
                    clientInfo = new { name = "dougong-desktop", version = "1.0.0" },
                }, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.MethodNotAllowed
                                                  or System.Net.HttpStatusCode.NotFound
                                                  or System.Net.HttpStatusCode.BadRequest)
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var fallbackUri)) throw;
                await ConnectLegacySseAsync(fallbackUri, ct).ConfigureAwait(false);
                _ = await PostRpcAsync("initialize", new
                {
                    protocolVersion = "2024-11-05",
                    capabilities = new { },
                    clientInfo = new { name = "dougong-desktop", version = "1.0.0" },
                }, ct).ConfigureAwait(false);
            }
        }
        else
        {
            _ = await PostRpcAsync("initialize", new
            {
                protocolVersion = "2024-11-05",
                capabilities = new { },
                clientInfo = new { name = "dougong-desktop", version = "1.0.0" },
            }, ct).ConfigureAwait(false);
        }

        await PostNotificationAsync("notifications/initialized", new { }, ct).ConfigureAwait(false);

        var listResult = await PostRpcAsync("tools/list", new { }, ct).ConfigureAwait(false);
        return McpProtocolHelpers.ParseToolList(listResult);
    }

    public async Task<JsonElement> CallToolAsync(string remoteName, JsonElement arguments, CancellationToken ct)
    {
        var argsObj = arguments.ValueKind == JsonValueKind.Object
            ? arguments
            : JsonDocument.Parse("{}").RootElement.Clone();
        return await PostRpcAsync("tools/call", new
        {
            name = remoteName,
            arguments = argsObj,
        }, ct).ConfigureAwait(false);
    }

    private async Task ConnectLegacySseAsync(Uri sseUri, CancellationToken ct)
    {
        await CleanupLegacySseAsync().ConfigureAwait(false);
        _sseCts = new CancellationTokenSource();
        using var req = new HttpRequestMessage(HttpMethod.Get, sseUri);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            res.Dispose();
            throw new HttpRequestException($"MCP SSE 握手返回 HTTP {(int)res.StatusCode}", null, res.StatusCode);
        }

        var endpointTcs = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var reader = new StreamReader(stream, Encoding.UTF8);
        var bgToken = _sseCts.Token;

        _sseReaderTask = Task.Run(async () =>
        {
            using (res)
            using (reader)
            {
                string? currentEvent = null;
                var dataLines = new List<string>();
                try
                {
                    while (!bgToken.IsCancellationRequested)
                    {
                        var line = await reader.ReadLineAsync(bgToken).ConfigureAwait(false);
                        if (line is null) break;
                        if (line.StartsWith("event:", StringComparison.Ordinal))
                        {
                            currentEvent = line[6..].Trim();
                        }
                        else if (line.StartsWith("data:", StringComparison.Ordinal))
                        {
                            dataLines.Add(line[5..].TrimStart());
                        }
                        else if (line.Length == 0 && dataLines.Count > 0)
                        {
                            var data = string.Join('\n', dataLines).Trim();
                            dataLines.Clear();
                            var evName = currentEvent;
                            currentEvent = null;

                            if (string.Equals(evName, "endpoint", StringComparison.OrdinalIgnoreCase))
                            {
                                if (Uri.TryCreate(sseUri, data, out var resolved))
                                    endpointTcs.TrySetResult(resolved);
                            }
                            else
                            {
                                DispatchLegacySseMessage(data);
                            }
                        }
                    }
                }
                catch (Exception ex) when (!bgToken.IsCancellationRequested)
                {
                    endpointTcs.TrySetException(ex);
                }
                finally
                {
                    endpointTcs.TrySetCanceled();
                    foreach (var kv in _ssePending)
                    {
                        if (_ssePending.TryRemove(kv.Key, out var pending))
                            pending.TrySetException(new IOException($"MCP SSE 流 '{_config.Name}' 已关闭。"));
                    }
                }
            }
        }, CancellationToken.None);

        _legacyPostEndpoint = await endpointTcs.Task.WaitAsync(ct).ConfigureAwait(false);
        _legacySseMode = true;
    }

    private void DispatchLegacySseMessage(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || !json.StartsWith('{')) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var idEl)) return;
            int id;
            if (idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out var n)) id = n;
            else if (idEl.ValueKind == JsonValueKind.String && int.TryParse(idEl.GetString(), out var s)) id = s;
            else return;

            if (!_ssePending.TryRemove(id, out var tcs)) return;
            if (root.TryGetProperty("error", out var err) && err.ValueKind != JsonValueKind.Null)
            {
                var msg = err.TryGetProperty("message", out var m) ? m.GetString() : err.GetRawText();
                tcs.TrySetException(new InvalidOperationException($"MCP '{_config.Name}' 返回错误：{msg}"));
                return;
            }
            var result = root.TryGetProperty("result", out var r)
                ? r.Clone()
                : JsonDocument.Parse("{}").RootElement.Clone();
            tcs.TrySetResult(result);
        }
        catch { }
    }

    private async Task CleanupLegacySseAsync()
    {
        _legacySseMode = false;
        _legacyPostEndpoint = null;
        if (_sseCts is not null)
        {
            try { _sseCts.Cancel(); } catch { }
            _sseCts.Dispose();
            _sseCts = null;
        }
        if (_sseReaderTask is not null)
        {
            try { await _sseReaderTask.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
            _sseReaderTask = null;
        }
    }

    private async Task PostNotificationAsync(string method, object? @params, CancellationToken ct)
    {
        using var req = BuildPostRequest(new { jsonrpc = "2.0", method, @params });
        try
        {
            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
            CaptureSessionId(res);
        }
        catch { /* 部分轻量 HTTP MCP 实现对通知返回 202/204 或忽略 */ }
    }

    private async Task<JsonElement> PostRpcAsync(string method, object? @params, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextId);
        TaskCompletionSource<JsonElement>? sseWaiter = null;
        if (_legacySseMode)
        {
            sseWaiter = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ssePending[id] = sseWaiter;
        }

        try
        {
            using var req = BuildPostRequest(new { jsonrpc = "2.0", id, method, @params });
            using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
            CaptureSessionId(res);

            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
                throw new HttpRequestException($"MCP HTTP 服务 '{_config.Name}' 返回 HTTP {(int)res.StatusCode}：{body}", null, res.StatusCode);

            var trimmedBody = body.TrimStart();
            if (_legacySseMode
                && (res.StatusCode == System.Net.HttpStatusCode.Accepted
                    || string.IsNullOrWhiteSpace(trimmedBody)
                    || (!trimmedBody.StartsWith('{') && !trimmedBody.StartsWith("data:", StringComparison.Ordinal) && !trimmedBody.StartsWith("event:", StringComparison.Ordinal))))
            {
                return await sseWaiter!.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            if (sseWaiter is not null) _ssePending.TryRemove(id, out _);

            var contentType = res.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (contentType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase)
                || body.TrimStart().StartsWith("data:", StringComparison.Ordinal)
                || body.TrimStart().StartsWith("event:", StringComparison.Ordinal))
            {
                var matched = ExtractSseRpcResult(body, id);
                if (matched is { } el) return el;
                throw new InvalidOperationException($"MCP SSE 响应中未找到 id={id} 的结果帧。");
            }

            return ParseRpcEnvelope(body, _config.Name);
        }
        catch
        {
            if (sseWaiter is not null) _ssePending.TryRemove(id, out _);
            throw;
        }
    }

    private HttpRequestMessage BuildPostRequest(object payload)
    {
        Uri uri;
        if (_legacySseMode && _legacyPostEndpoint is not null)
        {
            uri = _legacyPostEndpoint;
        }
        else
        {
            var url = _config.CommandOrUrl.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
                || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidOperationException($"MCP HTTP/SSE 地址无效：{url}");
            }
            uri = parsed;
        }

        var req = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (!string.IsNullOrWhiteSpace(_sessionId))
            req.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);

        return req;
    }

    private void CaptureSessionId(HttpResponseMessage res)
    {
        if (res.Headers.TryGetValues("Mcp-Session-Id", out var vals))
        {
            var first = vals.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(first)) _sessionId = first;
        }
    }

    private JsonElement? ExtractSseRpcResult(string sseBody, int expectedId)
    {
        var dataLines = new List<string>();
        foreach (var rawLine in sseBody.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                dataLines.Add(line[5..].TrimStart());
            }
            else if (line.Length == 0 && dataLines.Count > 0)
            {
                var chunk = string.Join('\n', dataLines).Trim();
                dataLines.Clear();
                if (TryParseMatchingEnvelope(chunk, expectedId, out var res))
                    return res;
            }
        }
        if (dataLines.Count > 0)
        {
            var chunk = string.Join('\n', dataLines).Trim();
            if (TryParseMatchingEnvelope(chunk, expectedId, out var res))
                return res;
        }
        return null;
    }

    private bool TryParseMatchingEnvelope(string json, int expectedId, out JsonElement result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(json) || !json.StartsWith('{')) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var idEl)) return false;
            var ok = idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out var n) && n == expectedId
                || idEl.ValueKind == JsonValueKind.String && idEl.GetString() == expectedId.ToString();
            if (!ok) return false;
            if (root.TryGetProperty("error", out var err) && err.ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException($"MCP '{_config.Name}' 返回错误：{err.GetRawText()}");
            result = root.TryGetProperty("result", out var r)
                ? r.Clone()
                : JsonDocument.Parse("{}").RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static JsonElement ParseRpcEnvelope(string body, string serverName)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind != JsonValueKind.Null)
        {
            var msg = errEl.TryGetProperty("message", out var m) ? m.GetString() : errEl.GetRawText();
            throw new InvalidOperationException($"MCP '{serverName}' 返回错误：{msg}");
        }
        return root.TryGetProperty("result", out var resEl)
            ? resEl.Clone()
            : JsonDocument.Parse("{}").RootElement.Clone();
    }

    public async ValueTask DisposeAsync()
    {
        await CleanupLegacySseAsync().ConfigureAwait(false);
        if (_ownsHttp) _http.Dispose();
    }
}

internal static class McpProtocolHelpers
{
    private static readonly JsonElement DefaultObjectSchema =
        JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement.Clone();

    public static IReadOnlyList<McpRemoteToolInfo> ParseToolList(JsonElement result)
    {
        var list = new List<McpRemoteToolInfo>();
        if (result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("tools", out var toolsEl)
            || toolsEl.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var item in toolsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                ? n.GetString()?.Trim()
                : null;
            if (string.IsNullOrWhiteSpace(name)) continue;

            var desc = item.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String
                ? d.GetString() ?? string.Empty
                : string.Empty;
            var schema = item.TryGetProperty("inputSchema", out var s) && s.ValueKind == JsonValueKind.Object
                ? s.Clone()
                : DefaultObjectSchema;

            list.Add(new McpRemoteToolInfo(name, desc, schema));
        }
        return list;
    }

    public static string SanitizeSegment(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-')
                sb.Append(char.ToLowerInvariant(ch));
            else
                sb.Append('_');
        }
        var s = sb.ToString().Trim('_');
        return string.IsNullOrEmpty(s) ? "server" : s;
    }
}

/// <summary>
/// 会话级 MCP 桥接管理器：并行连接全部已启用 MCP 服务，发现远端工具并托管进程/HTTP 客户端生命周期。
/// 任一服务失败均做故障隔离，不阻塞会话启动。
/// </summary>
public sealed class McpSessionBridge : IAsyncDisposable
{
    private readonly List<IMcpTransportClient> _clients = [];
    private readonly List<McpDiscoveredTool> _tools = [];
    private readonly List<string> _diagnostics = [];

    public IReadOnlyList<McpDiscoveredTool> Tools => _tools;
    public IReadOnlyList<string> Diagnostics => _diagnostics;

    public static async Task<McpSessionBridge> ConnectAsync(
        IReadOnlyList<McpServerConfig> servers,
        string workspace,
        TimeSpan? perServerTimeout = null,
        CancellationToken ct = default)
    {
        var bridge = new McpSessionBridge();
        var enabled = servers.Where(s => s.Enabled && !string.IsNullOrWhiteSpace(s.CommandOrUrl)).ToList();
        if (enabled.Count == 0) return bridge;

        var timeout = perServerTimeout ?? TimeSpan.FromSeconds(8);

        // 真正并行连接所有已启用的 MCP 服务（多服务超时不累加）
        var probes = await Task.WhenAll(enabled.Select(async srv =>
        {
            IMcpTransportClient client = string.Equals(srv.Transport, "sse", StringComparison.OrdinalIgnoreCase)
                || string.Equals(srv.Transport, "http", StringComparison.OrdinalIgnoreCase)
                || srv.CommandOrUrl.TrimStart().StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || srv.CommandOrUrl.TrimStart().StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? new McpHttpClient(srv)
                : new McpStdioClient(srv, workspace);

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeout);
                var remoteTools = await client.InitializeAndListToolsAsync(cts.Token).ConfigureAwait(false);
                return (Server: srv, Client: (IMcpTransportClient?)client, Tools: remoteTools, Error: (string?)null);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[mcp] 连接服务 '{srv.Name}' 失败（已跳过，不阻塞会话）：{ex.Message}");
                await client.DisposeAsync().ConfigureAwait(false);
                return (Server: srv, Client: (IMcpTransportClient?)null, Tools: (IReadOnlyList<McpRemoteToolInfo>)[], Error: $"MCP '{srv.Name}' 连接失败：{ex.Message}");
            }
        })).ConfigureAwait(false);

        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var probe in probes)
        {
            if (probe.Error is not null || probe.Client is null)
            {
                if (probe.Error is not null) bridge._diagnostics.Add(probe.Error);
                continue;
            }

            bridge._clients.Add(probe.Client);
            var serverSlug = McpProtocolHelpers.SanitizeSegment(probe.Server.Name);
            foreach (var rt in probe.Tools)
            {
                var toolSlug = McpProtocolHelpers.SanitizeSegment(rt.Name);
                var toolId = $"mcp__{serverSlug}__{toolSlug}";
                var suffix = 2;
                while (!usedIds.Add(toolId))
                    toolId = $"mcp__{serverSlug}__{toolSlug}_{suffix++}";

                bridge._tools.Add(new McpDiscoveredTool(
                    ServerId: probe.Server.Id,
                    ServerName: probe.Server.Name,
                    RemoteName: rt.Name,
                    ToolId: toolId,
                    Description: string.IsNullOrWhiteSpace(rt.Description)
                        ? $"[MCP:{probe.Server.Name}] 调用远端工具 {rt.Name}"
                        : $"[MCP:{probe.Server.Name}] {rt.Description}",
                    InputSchema: rt.InputSchema,
                    Client: probe.Client));
            }
        }

        return bridge;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var c in _clients)
        {
            try { await c.DisposeAsync().ConfigureAwait(false); } catch { }
        }
        _clients.Clear();
    }
}
