using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DougongDesktop.Framework;

/// <summary>
/// 思考过程（CoT）机器翻译服务（对齐 DSH <c>@deepseek-ai/dsh-experimental-translator</c>）：
/// 支持 Bing Edge 匿名端点（默认）、Google 匿名端点与可选当前模型翻译；
/// 原文与模型上下文保持完全不变，按会话 + 内容哈希复用缓存结果并支持长文本分块。
/// </summary>
public sealed class CotTranslationService : IDisposable
{
    public const string DefaultBingEndpoint = "https://edge.microsoft.com/translate/translatetext";
    public const string DefaultGoogleEndpoint = "https://translate.googleapis.com/translate_a/single";
    public const int DefaultMaxTextChars = 4000;
    public const int DefaultMaxResponseBytes = 512 * 1024;

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _bingEndpoint;
    private readonly string _googleEndpoint;
    private readonly int _maxTextChars;
    private readonly int _maxResponseBytes;
    private readonly ConcurrentDictionary<string, CotTranslationResult> _cache = new(StringComparer.Ordinal);

    public CotTranslationService(
        HttpClient? httpClient = null,
        string? bingEndpoint = null,
        string? googleEndpoint = null,
        int maxTextChars = DefaultMaxTextChars,
        int maxResponseBytes = DefaultMaxResponseBytes)
    {
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(12),
        };
        _bingEndpoint = string.IsNullOrWhiteSpace(bingEndpoint) ? DefaultBingEndpoint : bingEndpoint.Trim();
        _googleEndpoint = string.IsNullOrWhiteSpace(googleEndpoint) ? DefaultGoogleEndpoint : googleEndpoint.Trim();
        _maxTextChars = Math.Clamp(maxTextChars, 200, 16_000);
        _maxResponseBytes = Math.Clamp(maxResponseBytes, 8 * 1024, 4 * 1024 * 1024);
    }

    public sealed record CotTranslationResult(
        bool Ok,
        string? TranslatedText,
        string Provider,
        string TargetLanguage,
        bool FromCache,
        string? Error = null);

    public async Task<CotTranslationResult> TranslateAsync(
        string text,
        string? targetLanguage = "zh-Hans",
        string? provider = "auto",
        string? sessionId = null,
        Func<string, string, CancellationToken, Task<string?>>? llmFallback = null,
        CancellationToken cancellationToken = default)
    {
        var target = string.IsNullOrWhiteSpace(targetLanguage) ? "zh-Hans" : targetLanguage.Trim();
        var requestedProvider = NormalizeProvider(provider);

        if (string.IsNullOrWhiteSpace(text))
            return new CotTranslationResult(true, string.Empty, requestedProvider == "auto" ? "bing" : requestedProvider, target, false);

        var cacheKey = BuildCacheKey(sessionId, requestedProvider, target, text);
        if (_cache.TryGetValue(cacheKey, out var cached))
            return cached with { FromCache = true };

        var chunks = SplitIntoChunks(text, _maxTextChars);

        // 显式指定 provider 时严格走该通道；auto 时按 DSH 顺序：bing -> google -> 可选已配模型
        string[] routeOrder = requestedProvider switch
        {
            "bing" => ["bing"],
            "google" => ["google"],
            "llm" => ["llm"],
            _ => llmFallback is not null ? ["bing", "google", "llm"] : ["bing", "google"],
        };

        var errors = new List<string>();
        foreach (var route in routeOrder)
        {
            try
            {
                var translatedParts = new List<string>(chunks.Count);
                foreach (var chunk in chunks)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var part = route switch
                    {
                        "bing" => await TranslateBingChunkAsync(chunk, target, cancellationToken).ConfigureAwait(false),
                        "google" => await TranslateGoogleChunkAsync(chunk, target, cancellationToken).ConfigureAwait(false),
                        "llm" => await TranslateLlmChunkAsync(chunk, target, llmFallback, cancellationToken).ConfigureAwait(false),
                        _ => throw new InvalidOperationException($"不支持的翻译通道：{route}"),
                    };
                    translatedParts.Add(part);
                }

                var combined = string.Join("\n\n", translatedParts);
                var result = new CotTranslationResult(true, combined, route, target, false);
                if (_cache.Count > 512)
                    _cache.Clear();
                _cache[cacheKey] = result;
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"{route}: {ex.Message}");
            }
        }

        return new CotTranslationResult(
            Ok: false,
            TranslatedText: null,
            Provider: requestedProvider,
            TargetLanguage: target,
            FromCache: false,
            Error: errors.Count > 0 ? string.Join("；", errors) : "翻译服务暂不可用。");
    }

    private async Task<string> TranslateBingChunkAsync(string text, string targetLanguage, CancellationToken ct)
    {
        var to = NormalizeLanguage(targetLanguage, "bing");
        var uriBuilder = new UriBuilder(_bingEndpoint);
        var query = string.IsNullOrEmpty(uriBuilder.Query)
            ? $"to={Uri.EscapeDataString(to)}&isEnterpriseClient=false"
            : $"{uriBuilder.Query.TrimStart('?')}&to={Uri.EscapeDataString(to)}&isEnterpriseClient=false";
        uriBuilder.Query = query;

        using var req = new HttpRequestMessage(HttpMethod.Post, uriBuilder.Uri)
        {
            Content = new StringContent(JsonSerializer.Serialize(new[] { text }), Encoding.UTF8, "application/json"),
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"Bing 翻译返回 HTTP {(int)res.StatusCode}");

        var json = await ReadBoundedStringAsync(res, "bing", ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            throw new InvalidOperationException("Bing 返回了无效的 JSON 结构");

        var first = doc.RootElement[0];
        if (!first.TryGetProperty("translations", out var translations)
            || translations.ValueKind != JsonValueKind.Array
            || translations.GetArrayLength() == 0
            || !translations[0].TryGetProperty("text", out var textEl)
            || textEl.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException("Bing 返回缺少 translations[0].text 字段");
        }

        return textEl.GetString() ?? string.Empty;
    }

    private async Task<string> TranslateGoogleChunkAsync(string text, string targetLanguage, CancellationToken ct)
    {
        var tl = NormalizeLanguage(targetLanguage, "google");
        using var req = new HttpRequestMessage(HttpMethod.Post, _googleEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client"] = "gtx",
                ["sl"] = "auto",
                ["tl"] = tl,
                ["dt"] = "t",
                ["q"] = text,
            }),
        };

        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"Google 翻译返回 HTTP {(int)res.StatusCode}");

        var json = await ReadBoundedStringAsync(res, "google", ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            throw new InvalidOperationException("Google 返回了无效的 JSON 结构");

        var segments = doc.RootElement[0];
        if (segments.ValueKind != JsonValueKind.Array || segments.GetArrayLength() == 0)
            throw new InvalidOperationException("Google 返回缺少译文分段");

        var sb = new StringBuilder();
        foreach (var seg in segments.EnumerateArray())
        {
            if (seg.ValueKind == JsonValueKind.Array && seg.GetArrayLength() > 0 && seg[0].ValueKind == JsonValueKind.String)
                sb.Append(seg[0].GetString());
        }
        return sb.ToString();
    }

    private static async Task<string> TranslateLlmChunkAsync(
        string text,
        string targetLanguage,
        Func<string, string, CancellationToken, Task<string?>>? llmFallback,
        CancellationToken ct)
    {
        if (llmFallback is null)
            throw new InvalidOperationException("未配置可用模型连接，无法执行模型翻译。");
        var translated = await llmFallback(text, targetLanguage, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(translated))
            throw new InvalidOperationException("模型返回空译文。");
        return translated.Trim();
    }

    private async Task<string> ReadBoundedStringAsync(HttpResponseMessage response, string provider, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        var total = 0;
        while (true)
        {
            var n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n <= 0) break;
            total += n;
            if (total > _maxResponseBytes)
                throw new InvalidOperationException($"{provider} 翻译响应超过上限 {_maxResponseBytes} 字节");
            ms.Write(buf, 0, n);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static string NormalizeProvider(string? provider) =>
        (provider ?? "auto").Trim().ToLowerInvariant() switch
        {
            "bing" => "bing",
            "google" => "google",
            "llm" or "deepseek" or "model" => "llm",
            _ => "auto",
        };

    public static string NormalizeLanguage(string tag, string provider)
    {
        var lower = tag.Trim().ToLowerInvariant();
        if (lower is "zh" or "zh-cn" or "zh-sg" or "zh-hans")
            return provider == "google" ? "zh-CN" : "zh-Hans";
        if (lower is "zh-tw" or "zh-hk" or "zh-mo" or "zh-hant")
            return provider == "google" ? "zh-TW" : "zh-Hant";
        return tag.Trim();
    }

    public static IReadOnlyList<string> SplitIntoChunks(string text, int maxChars)
    {
        if (text.Length <= maxChars) return [text];

        var chunks = new List<string>();
        var paragraphs = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n");
        var current = new StringBuilder();

        void Flush()
        {
            if (current.Length > 0)
            {
                chunks.Add(current.ToString());
                current.Clear();
            }
        }

        foreach (var para in paragraphs)
        {
            if (para.Length > maxChars)
            {
                Flush();
                for (var i = 0; i < para.Length; i += maxChars)
                    chunks.Add(para.Substring(i, Math.Min(maxChars, para.Length - i)));
                continue;
            }

            if (current.Length > 0 && current.Length + 2 + para.Length > maxChars)
                Flush();

            if (current.Length > 0) current.Append("\n\n");
            current.Append(para);
        }

        Flush();
        return chunks;
    }

    private static string BuildCacheKey(string? sessionId, string provider, string target, string text)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return $"{sessionId ?? "_"}|{provider}|{target}|{hash}";
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
