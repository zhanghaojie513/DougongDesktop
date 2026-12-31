using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Dougong.Agent;
using DougongDesktop.Ipc;

namespace DougongDesktop.Framework;

/// <summary>
/// 内置工具的共同基类：负责 JSON schema 与权限描述的样板。
/// </summary>
/// <remarks>
/// 刻意只放**只读**和**可撤销**的工具。写文件、执行 shell 命令是产品决策
/// （"这个 agent 能干什么"），不在框架层预设——见 SDK 的 host-layering-decision.md。
/// </remarks>
internal abstract class WorkspaceTool : IAgentTool
{
    protected WorkspaceTool(string workspace) => WorkspaceRoot = Path.GetFullPath(workspace);

    protected string WorkspaceRoot { get; }

    public abstract ToolDescriptor Descriptor { get; }

    public virtual ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Read, true, [], [], []);

    public virtual ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial);

    public abstract ValueTask<AgentToolResult> ExecuteAsync(
        ToolInvocation invocation, CancellationToken cancellationToken);

    /// <summary>
    /// 把相对路径解析成工作区内的绝对路径。
    /// </summary>
    /// <remarks>
    /// 解析后的路径必须仍在工作区内。这条不是可选的礼貌检查——
    /// 没有它，<c>../../etc/passwd</c> 就是一个能读任意文件的洞。
    /// </remarks>
    protected string Resolve(string relative)
    {
        var full = Path.GetFullPath(Path.Combine(WorkspaceRoot, relative));
        var root = WorkspaceRoot.TrimEnd(Path.DirectorySeparatorChar)
                   + Path.DirectorySeparatorChar;

        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(full, WorkspaceRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException(
                $"路径 '{relative}' 解析到工作区之外（{full}），已拒绝。");
        }

        return full;
    }

    protected static AgentToolResult Text(string content) =>
        new(JsonSerializer.SerializeToElement(new { content }));
}

internal sealed class ReadFileTool(string workspace) : WorkspaceTool(workspace)
{
    /// <summary>单次读取上限。超过就截断并说明——不静默截断。</summary>
    private const int MaxChars = 60_000;

    public override ToolDescriptor Descriptor { get; } = new(
        Id: "read_file",
        Name: "read_file",
        Version: "1.0",
        Description: "读取工作区内的一个文本文件。参数 path 为相对工作区根目录的路径。",
        InputSchema: JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new { path = new { type = "string", description = "相对工作区根目录的文件路径" } },
            required = new[] { "path" },
        }));

    public override async ValueTask<AgentToolResult> ExecuteAsync(
        ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var path = invocation.Arguments.GetProperty("path").GetString()
                   ?? throw new ArgumentException("path 不能为空。");

        var full = Resolve(path);
        if (!File.Exists(full))
            return Text($"文件不存在：{path}");

        var content = await File.ReadAllTextAsync(full, cancellationToken).ConfigureAwait(false);
        var truncated = content.Length > MaxChars;

        return Text(truncated
            ? content[..MaxChars] + $"\n\n[已截断：原文 {content.Length} 字符，只显示前 {MaxChars} 字符]"
            : content);
    }
}

internal sealed class ListDirectoryTool(string workspace) : WorkspaceTool(workspace)
{
    private const int MaxEntries = 500;

    public override ToolDescriptor Descriptor { get; } = new(
        Id: "list_directory",
        Name: "list_directory",
        Version: "1.0",
        Description: "列出工作区内一个目录的条目。参数 path 为相对工作区根目录的路径，省略表示根目录。",
        InputSchema: JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new { path = new { type = "string", description = "相对路径，默认为工作区根目录" } },
            required = Array.Empty<string>(),
        }));

    public override ValueTask<AgentToolResult> ExecuteAsync(
        ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var relative = invocation.Arguments.TryGetProperty("path", out var p)
            ? p.GetString() ?? "."
            : ".";

        var full = Resolve(relative);
        if (!Directory.Exists(full))
            return ValueTask.FromResult(Text($"目录不存在：{relative}"));

        var entries = new DirectoryInfo(full)
            .EnumerateFileSystemInfos()
            .OrderBy(e => e is DirectoryInfo ? 0 : 1)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxEntries)
            .Select(e => e is DirectoryInfo ? $"{e.Name}/" : $"{e.Name} ({e.Length()} 字节)")
            .ToArray();

        var suffix = entries.Length >= MaxEntries
            ? $"\n[只列出前 {MaxEntries} 项]"
            : string.Empty;

        return ValueTask.FromResult(Text(
            entries.Length == 0 ? "（空目录）" : string.Join('\n', entries) + suffix));
    }
}

file static class FileInfoExtensions
{
    public static long Length(this FileSystemInfo info) =>
        info is FileInfo file ? file.Length : 0;
}

/// 计划工具：直接用 SDK 的 <see cref="TodoWriteTool"/>。
/// </summary>
/// <remarks>
/// <b>这里原来手写了一个 <c>PlanToolAdapter</c>，已删除。</b>
/// 手写版与 SDK 的 <c>TodoWriteTool</c> 逐字重复——同样的 schema、
/// 同样的权限描述、同样的"全量替换"语义。重复实现的风险不是多写几行，
/// 而是**将来 SDK 改 schema 时我们这份不会跟着变**，模型按旧 schema 传参
/// 就会被校验拒绝，而错误信息看起来像是模型的问题。
/// <para>
/// SDK 的那个还能顺带被运行时识别成计划来源（投影出 <c>PlanUpdated</c> 事件），
/// 手写版只是"一个名字叫 todo_write 的普通工具"，计划根本不会出现在界面上。
/// </para>
/// </remarks>
public static class PlanTools
{
    /// <summary>构造计划工具。无参——SDK 的实现不需要工作区。</summary>
    public static IAgentTool Create() => new TodoWriteTool();
}

/// <summary>
/// <c>ask_user_question</c> 工具（P8d D2）：向用户发起结构化澄清提问，
/// 经由宿主回调推送交互卡片并等待作答或超时。
/// </summary>
public sealed class AskUserQuestionTool : IAgentTool
{
    private readonly Func<UserQuestionRequest, CancellationToken, Task<UserQuestionResponse?>> _ask;
    private readonly string _sessionId;
    private readonly TimeSpan _timeout;
    private readonly HashSet<string> _answered = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    public AskUserQuestionTool(
        Func<UserQuestionRequest, CancellationToken, Task<UserQuestionResponse?>> ask,
        string sessionId = "",
        TimeSpan? timeout = null)
    {
        _ask = ask ?? throw new ArgumentNullException(nameof(ask));
        _sessionId = sessionId ?? string.Empty;
        _timeout = timeout ?? TimeSpan.FromMinutes(10);
    }

    public ToolDescriptor Descriptor { get; } = new(
        Id: "ask_user_question",
        Name: "ask_user_question",
        Version: "1.0",
        Description: "向用户提出一个或多个结构化澄清问题（支持单选、多选与自定义补充），等待用户作答后返回结构化结果。",
        InputSchema: JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new
            {
                questions = new
                {
                    type = "array",
                    description = "要向用户提出的问题列表（1~4 题）",
                    items = new
                    {
                        type = "object",
                        properties = new
                        {
                            id = new { type = "string", description = "问题标识（可选，默认 q1/q2...）" },
                            header = new { type = "string", description = "短标签（例如：技术栈、范围）" },
                            question = new { type = "string", description = "完整提问内容" },
                            multiSelect = new { type = "boolean", description = "是否允许多选，默认 false" },
                            allowCustom = new { type = "boolean", description = "是否允许自定义补充文本，默认 true" },
                            options = new
                            {
                                type = "array",
                                items = new
                                {
                                    type = "object",
                                    properties = new
                                    {
                                        label = new { type = "string" },
                                        description = new { type = "string" },
                                    },
                                    required = new[] { "label" },
                                },
                            },
                        },
                        required = new[] { "question" },
                    },
                },
            },
            required = new[] { "questions" },
        }));

    /// <summary>向用户提问本身不读写文件或执行外部命令，声明为无访问以避免先弹审批卡。</summary>
    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.None, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial);

    public async ValueTask<AgentToolResult> ExecuteAsync(
        ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var questions = ParseQuestions(invocation.Arguments);
        if (questions.Count == 0)
        {
            return new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                status = "invalid",
                reason = "questions 不能为空，至少需要提供一道包含 question 文本的问题。",
            }));
        }

        lock (_sync)
        {
            if (!_answered.Add(invocation.InvocationId))
            {
                return new AgentToolResult(JsonSerializer.SerializeToElement(new
                {
                    status = "duplicate",
                    reason = "该提问调用已处理，忽略重复触发。",
                }));
            }
        }

        var request = new UserQuestionRequest(
            RequestId: invocation.InvocationId,
            SessionId: _sessionId,
            TurnId: SessionRuntime.DecisionTurn(_sessionId) ?? string.Empty,
            InvocationId: invocation.InvocationId,
            Questions: questions,
            ExpiresAt: DateTimeOffset.Now + _timeout);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        UserQuestionResponse? response;
        try
        {
            response = await _ask(request, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                status = "timed_out",
                reason = $"等待用户作答超过 {_timeout.TotalMinutes:0.#} 分钟，已超时结束。",
            }));
        }
        catch (Exception ex)
        {
            return new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                status = "cancelled",
                reason = $"提问通道不可用（{ex.GetType().Name}）：{ex.Message}",
            }));
        }

        if (response is null || response.Cancelled)
        {
            return new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                status = "cancelled",
                reason = response?.CancelReason ?? "用户跳过了提问。",
            }));
        }

        return new AgentToolResult(JsonSerializer.SerializeToElement(new
        {
            status = "answered",
            answers = response.Answers.Select(a => new
            {
                questionId = a.QuestionId,
                selectedOptions = a.SelectedOptions,
                customText = a.CustomText,
            }),
        }));
    }

    /// <summary>解析工具参数，兼容标准 <c>questions</c> 数组与单题扁平简写。</summary>
    public static IReadOnlyList<UserQuestionPrompt> ParseQuestions(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
            return [];

        var list = new List<UserQuestionPrompt>();

        if (arguments.TryGetProperty("questions", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in arr.EnumerateArray())
            {
                index++;
                if (ParseSingleQuestion(item, index) is { } parsed)
                    list.Add(parsed);
            }

            return list;
        }

        // 兼容单题扁平写法（部分模型直接传 { question, header, options }）
        if (ParseSingleQuestion(arguments, 1) is { } single)
            list.Add(single);

        return list;
    }

    private static UserQuestionPrompt? ParseSingleQuestion(JsonElement el, int index)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;

        var question = TryGetString(el, "question");
        if (string.IsNullOrWhiteSpace(question)) return null;

        var id = TryGetString(el, "id");
        if (string.IsNullOrWhiteSpace(id)) id = $"q{index}";

        var header = TryGetString(el, "header");
        if (string.IsNullOrWhiteSpace(header)) header = $"问题 {index}";

        var multiSelect = el.TryGetProperty("multiSelect", out var ms) && ms.ValueKind == JsonValueKind.True;
        var allowCustom = !el.TryGetProperty("allowCustom", out var ac) || ac.ValueKind != JsonValueKind.False;

        var options = new List<UserQuestionOption>();
        if (el.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Array)
        {
            foreach (var opt in opts.EnumerateArray())
            {
                if (opt.ValueKind == JsonValueKind.String)
                {
                    var label = opt.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(label))
                        options.Add(new UserQuestionOption(label));
                }
                else if (opt.ValueKind == JsonValueKind.Object)
                {
                    var label = TryGetString(opt, "label")?.Trim();
                    if (!string.IsNullOrEmpty(label))
                        options.Add(new UserQuestionOption(label, TryGetString(opt, "description")));
                }
            }
        }

        return new UserQuestionPrompt(id.Trim(), header.Trim(), question.Trim(), options, multiSelect, allowCustom);
    }

    private static string? TryGetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
}

/// <summary>网页搜索与获取运行时配置（只留在 Framework 侧，密钥不跨 IPC 回传 UI）。</summary>
public sealed record WebPluginRuntimeSettings(
    string SearchProvider,
    int SearchCount,
    string? SearchBaseUrl,
    string? SearchApiKey,
    string FetchProvider,
    string? FetchBaseUrl,
    string? FetchApiKey);

/// <summary>
/// 内置插件「网页搜索与获取」的真实搜索工具（<c>web_search</c>）。
/// 支持免密钥 DuckDuckGo（默认自动）、Tavily Search API、Brave Search API 与自定义 Search API。
/// </summary>
public sealed class WebSearchTool : IAgentTool
{
    private static readonly Regex DdgLinkRegex = new(
        @"<a[^>]*class=""result__a""[^>]*href=""(?<href>[^""]+)""[^>]*>(?<title>.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex DdgSnippetRegex = new(
        @"class=""result__snippet""[^>]*>(?<snippet>.*?)</(?:a|div|span)>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex HtmlTagRegex = new("<[^>]+>", RegexOptions.Compiled);

    private readonly HttpClient _http;
    private readonly Func<WebPluginRuntimeSettings> _settingsAccessor;

    public WebSearchTool(HttpClient http, Func<WebPluginRuntimeSettings> settingsAccessor)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _settingsAccessor = settingsAccessor ?? throw new ArgumentNullException(nameof(settingsAccessor));
    }

    public ToolDescriptor Descriptor { get; } = new(
        Id: "web_search",
        Name: "web_search",
        Version: "1.0",
        Description: "使用已配置的网页搜索提供方检索互联网信息，返回标题、链接与摘要。",
        InputSchema: JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new
            {
                query = new { type = "string", description = "搜索关键词或查询语句" },
                count = new { type = "integer", description = "可选：返回条数（1-50），默认使用设置中的每次搜索结果数" },
            },
            required = new[] { "query" },
        }));

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Read, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromSeconds(30) };

    public async ValueTask<AgentToolResult> ExecuteAsync(
        ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var query = invocation.Arguments.TryGetProperty("query", out var qEl) && qEl.ValueKind == JsonValueKind.String
            ? qEl.GetString()?.Trim()
            : null;
        if (string.IsNullOrWhiteSpace(query))
            return JsonError("query 不能为空。");

        var settings = _settingsAccessor();
        var provider = string.IsNullOrWhiteSpace(settings.SearchProvider)
            ? "auto"
            : settings.SearchProvider.Trim().ToLowerInvariant();
        if (provider == "disabled")
            return JsonError("网页搜索已在「设置 → 内置插件 → 网页搜索与获取」中禁用。");

        var defaultCount = Math.Clamp(settings.SearchCount, 1, 50);
        var requestedCount = invocation.Arguments.TryGetProperty("count", out var cEl)
            && cEl.ValueKind == JsonValueKind.Number
            && cEl.TryGetInt32(out var c)
            ? Math.Clamp(c, 1, 50)
            : defaultCount;

        // auto 策略：若配置了自定义或第三方密钥则按顺序选用，否则使用免密钥 DuckDuckGo
        var effectiveProvider = provider == "auto" ? "duckduckgo" : provider;

        return effectiveProvider switch
        {
            "tavily" => await SearchTavilyAsync(query, requestedCount, settings, cancellationToken).ConfigureAwait(false),
            "brave" => await SearchBraveAsync(query, requestedCount, settings, cancellationToken).ConfigureAwait(false),
            "custom" => await SearchCustomAsync(query, requestedCount, settings, cancellationToken).ConfigureAwait(false),
            _ => await SearchDuckDuckGoAsync(query, requestedCount, cancellationToken).ConfigureAwait(false),
        };
    }

    private async Task<AgentToolResult> SearchDuckDuckGoAsync(string query, int count, CancellationToken ct)
    {
        var url = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query)}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; DougongDesktop/1.0)");
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var html = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            return JsonError($"DuckDuckGo 搜索失败（HTTP {(int)res.StatusCode}）。");

        var links = DdgLinkRegex.Matches(html);
        var snippets = DdgSnippetRegex.Matches(html);
        var items = new List<object>(Math.Min(count, links.Count));

        for (var i = 0; i < links.Count && items.Count < count; i++)
        {
            var rawHref = WebUtility.HtmlDecode(links[i].Groups["href"].Value);
            var resolvedUrl = DecodeDuckDuckGoUrl(rawHref);
            var title = CleanHtml(links[i].Groups["title"].Value);
            var snippet = i < snippets.Count ? CleanHtml(snippets[i].Groups["snippet"].Value) : string.Empty;
            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(resolvedUrl))
                continue;
            items.Add(new { title, url = resolvedUrl, snippet });
        }

        return new AgentToolResult(JsonSerializer.SerializeToElement(new
        {
            provider = "duckduckgo",
            query,
            count = items.Count,
            results = items,
        }));
    }

    private async Task<AgentToolResult> SearchTavilyAsync(
        string query, int count, WebPluginRuntimeSettings settings, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.SearchApiKey))
            return JsonError("Tavily Search API 未配置 API Key，请在「设置 → 内置插件 → 网页搜索与获取」中配置。");

        var endpoint = string.IsNullOrWhiteSpace(settings.SearchBaseUrl)
            ? "https://api.tavily.com/search"
            : settings.SearchBaseUrl.Trim();
        var body = JsonSerializer.Serialize(new
        {
            api_key = settings.SearchApiKey,
            query,
            max_results = count,
        });
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            return JsonError($"Tavily 搜索失败（HTTP {(int)res.StatusCode}）：{Truncate(text, 300)}");

        return new AgentToolResult(JsonSerializer.SerializeToElement(new
        {
            provider = "tavily",
            query,
            raw = Truncate(text, 40_000),
        }));
    }

    private async Task<AgentToolResult> SearchBraveAsync(
        string query, int count, WebPluginRuntimeSettings settings, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.SearchApiKey))
            return JsonError("Brave Search API 未配置 API Key，请在「设置 → 内置插件 → 网页搜索与获取」中配置。");

        var baseUrl = string.IsNullOrWhiteSpace(settings.SearchBaseUrl)
            ? "https://api.search.brave.com/res/v1/web/search"
            : settings.SearchBaseUrl.Trim().TrimEnd('/');
        var url = $"{baseUrl}?q={Uri.EscapeDataString(query)}&count={count}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("X-Subscription-Token", settings.SearchApiKey);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            return JsonError($"Brave 搜索失败（HTTP {(int)res.StatusCode}）：{Truncate(text, 300)}");

        return new AgentToolResult(JsonSerializer.SerializeToElement(new
        {
            provider = "brave",
            query,
            raw = Truncate(text, 40_000),
        }));
    }

    private async Task<AgentToolResult> SearchCustomAsync(
        string query, int count, WebPluginRuntimeSettings settings, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.SearchBaseUrl))
            return JsonError("自定义 Search API 未配置 Base URL。");

        var payload = JsonSerializer.Serialize(new { query, count });
        using var req = new HttpRequestMessage(HttpMethod.Post, settings.SearchBaseUrl.Trim())
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(settings.SearchApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.SearchApiKey);

        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            return JsonError($"自定义 Search API 失败（HTTP {(int)res.StatusCode}）：{Truncate(text, 300)}");

        return new AgentToolResult(JsonSerializer.SerializeToElement(new
        {
            provider = "custom",
            query,
            raw = Truncate(text, 40_000),
        }));
    }

    private static string DecodeDuckDuckGoUrl(string href)
    {
        var idx = href.IndexOf("uddg=", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return href;
        var encoded = href[(idx + 5)..];
        var amp = encoded.IndexOf('&');
        if (amp >= 0) encoded = encoded[..amp];
        return Uri.UnescapeDataString(encoded);
    }

    private static string CleanHtml(string html) =>
        Regex.Replace(WebUtility.HtmlDecode(HtmlTagRegex.Replace(html, " ")), @"\s+", " ").Trim();

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "\n…[已截断]";

    private static AgentToolResult JsonError(string message) =>
        new(JsonSerializer.SerializeToElement(new { error = message }));
}

/// <summary>
/// 内置插件「网页搜索与获取」的远程网页获取工具（用于 Jina Reader API 与自定义 Fetch API；
/// 本机直接获取 <c>http</c> 直接复用 SDK 的 <see cref="WebFetchTool"/>）。
/// </summary>
public sealed class ConfiguredWebFetchTool : IAgentTool
{
    private const int MaxChars = 60_000;
    private readonly HttpClient _http;
    private readonly Func<WebPluginRuntimeSettings> _settingsAccessor;

    public ConfiguredWebFetchTool(HttpClient http, Func<WebPluginRuntimeSettings> settingsAccessor)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _settingsAccessor = settingsAccessor ?? throw new ArgumentNullException(nameof(settingsAccessor));
    }

    public ToolDescriptor Descriptor { get; } = new(
        Id: "web_fetch",
        Name: "web_fetch",
        Version: "1.0",
        Description: "使用已配置的网页获取提供方抓取指定 URL 的正文内容。",
        InputSchema: JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new
            {
                url = new { type = "string", description = "要抓取的完整 http(s):// 网页地址" },
            },
            required = new[] { "url" },
        }));

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Read, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromSeconds(30) };

    public async ValueTask<AgentToolResult> ExecuteAsync(
        ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var url = invocation.Arguments.TryGetProperty("url", out var uEl) && uEl.ValueKind == JsonValueKind.String
            ? uEl.GetString()?.Trim()
            : null;
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new AgentToolResult(JsonSerializer.SerializeToElement(new { error = "仅支持 http:// 或 https:// 网址。" }));
        }

        var settings = _settingsAccessor();
        var provider = (settings.FetchProvider ?? "http").Trim().ToLowerInvariant();
        if (provider == "disabled")
            return new AgentToolResult(JsonSerializer.SerializeToElement(new { error = "网页获取已在设置中禁用。" }));

        HttpRequestMessage req;
        if (provider == "jina")
        {
            var prefix = string.IsNullOrWhiteSpace(settings.FetchBaseUrl)
                ? "https://r.jina.ai/"
                : settings.FetchBaseUrl.TrimEnd('/') + "/";
            req = new HttpRequestMessage(HttpMethod.Get, prefix + uri.AbsoluteUri);
        }
        else if (provider == "custom")
        {
            if (string.IsNullOrWhiteSpace(settings.FetchBaseUrl))
                return new AgentToolResult(JsonSerializer.SerializeToElement(new { error = "自定义 Fetch API 未配置 Base URL。" }));
            req = new HttpRequestMessage(HttpMethod.Post, settings.FetchBaseUrl.Trim())
            {
                Content = new StringContent(JsonSerializer.Serialize(new { url = uri.AbsoluteUri }), Encoding.UTF8, "application/json"),
            };
        }
        else
        {
            req = new HttpRequestMessage(HttpMethod.Get, uri);
        }

        using (req)
        {
            if (!string.IsNullOrWhiteSpace(settings.FetchApiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.FetchApiKey);

            using var res = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            var text = await res.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
                return new AgentToolResult(JsonSerializer.SerializeToElement(new { error = $"抓取失败（HTTP {(int)res.StatusCode}）" }));

            var truncated = text.Length > MaxChars;
            var content = truncated ? text[..MaxChars] + $"\n\n[已截断：原文 {text.Length} 字符]" : text;
            return new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                provider,
                url = uri.AbsoluteUri,
                content,
            }));
        }
    }
}

/// <summary>
/// 内置插件「Agent 循环」的并行工具调用并发闸门包装器。
/// 每次派发实时读取最新的 <c>maxParallelToolCalls</c> 上限（热更新生效，无需重启宿主）。
/// </summary>
public sealed class ConcurrencyCappedDispatcher : IToolDispatcher
{
    private readonly IToolDispatcher _inner;
    private readonly Func<int> _getMaxParallel;
    private readonly object _gate = new();
    private readonly Queue<TaskCompletionSource<bool>> _waiters = new();
    private int _inFlight;

    public ConcurrencyCappedDispatcher(IToolDispatcher inner, Func<int> getMaxParallel)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _getMaxParallel = getMaxParallel ?? throw new ArgumentNullException(nameof(getMaxParallel));
    }

    public int CurrentInFlight
    {
        get { lock (_gate) return _inFlight; }
    }

    public int CurrentLimit => Math.Max(1, _getMaxParallel());

    public IDisposable Register(IAgentTool tool) => _inner.Register(tool);

    public IReadOnlyList<ToolDescriptor> Tools => _inner.Tools;

    public async ValueTask<ToolDispatchResult> DispatchAsync(
        ToolInvocation invocation,
        CancellationToken cancellationToken = default)
    {
        await AcquireSlotAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await _inner.DispatchAsync(invocation, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ReleaseSlot();
        }
    }

    private Task AcquireSlotAsync(CancellationToken ct)
    {
        TaskCompletionSource<bool> waiter;
        lock (_gate)
        {
            var limit = Math.Max(1, _getMaxParallel());
            if (_inFlight < limit)
            {
                _inFlight++;
                return Task.CompletedTask;
            }

            waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Enqueue(waiter);
        }

        if (!ct.CanBeCanceled)
            return waiter.Task;

        return waiter.Task.WaitAsync(ct);
    }

    private void ReleaseSlot()
    {
        TaskCompletionSource<bool>? toWake = null;
        lock (_gate)
        {
            _inFlight = Math.Max(0, _inFlight - 1);
            var limit = Math.Max(1, _getMaxParallel());
            while (_inFlight < limit && _waiters.Count > 0)
            {
                var candidate = _waiters.Dequeue();
                if (!candidate.Task.IsCompleted)
                {
                    _inFlight++;
                    toWake = candidate;
                    break;
                }
            }
        }

        toWake?.TrySetResult(true);
    }
}

/// <summary>
/// 实验性插件「会话搜索」：包装 SDK <see cref="SessionSearch.SearchAsync"/>，
/// 允许 Agent 在历史会话目录中检索过往对话片段。
/// </summary>
public sealed class SessionSearchTool(string sessionDirectory) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "session_search",
        Name: "session_search",
        Version: "1.0",
        Description: "搜索本地历史会话中的关键词，返回匹配的会话 ID、角色与上下文片段。",
        InputSchema: JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new
            {
                query = new { type = "string", description = "要检索的关键词（不区分大小写）" },
                limit = new { type = "integer", description = "最多返回条数（1-30，默认 10）" },
            },
            required = new[] { "query" },
        }));

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Read, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromSeconds(20) };

    public async ValueTask<AgentToolResult> ExecuteAsync(
        ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var query = invocation.Arguments.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String
            ? q.GetString()?.Trim()
            : null;
        if (string.IsNullOrWhiteSpace(query))
            return new AgentToolResult(JsonSerializer.SerializeToElement(new { error = "query 不能为空。" }));

        var limit = invocation.Arguments.TryGetProperty("limit", out var l)
            && l.ValueKind == JsonValueKind.Number
            && l.TryGetInt32(out var parsed)
            ? Math.Clamp(parsed, 1, 30)
            : 10;

        var result = await SessionSearch.SearchAsync(sessionDirectory, query, limit, cancellationToken)
            .ConfigureAwait(false);

        return new AgentToolResult(JsonSerializer.SerializeToElement(new
        {
            query,
            scannedSessions = result.SessionsScanned,
            truncated = result.Truncated,
            hits = result.Hits.Select(h => new
            {
                sessionId = h.SessionId,
                role = h.Speaker,
                snippet = h.Snippet,
            }),
        }));
    }
}

/// <summary>
/// 实验性插件「变更请求与工作树」：在工作区内执行 Git 状态/差异/Worktree 管理以及可选 <c>gh</c>/<c>glab</c> 变更请求查询。
/// </summary>
public sealed class GitForgeWorktreeTool(string workspace) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "git_worktree_forge",
        Name: "git_worktree_forge",
        Version: "1.0",
        Description: "查看工作区 Git 状态与差异、列出/创建/移除独立 worktree，或调用本机 gh/glab 查看 PR/MR。",
        InputSchema: JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new
            {
                action = new
                {
                    type = "string",
                    description = "操作：status | diff | worktree_list | worktree_add | worktree_remove | pr_list | mr_list",
                },
                path = new { type = "string", description = "worktree_add / worktree_remove 时的目录路径" },
                branch = new { type = "string", description = "worktree_add 时可选的新分支名" },
            },
            required = new[] { "action" },
        }));

    public ToolPermission DescribePermission(JsonElement arguments)
    {
        var action = arguments.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String
            ? a.GetString()?.Trim().ToLowerInvariant()
            : "status";
        var isWrite = action is "worktree_add" or "worktree_remove";
        return new ToolPermission(isWrite ? ToolAccess.Execute : ToolAccess.Read, !isWrite, [], [], []);
    }

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromSeconds(30) };

    public async ValueTask<AgentToolResult> ExecuteAsync(
        ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var action = invocation.Arguments.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String
            ? a.GetString()?.Trim().ToLowerInvariant() ?? "status"
            : "status";
        var pathArg = invocation.Arguments.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()?.Trim()
            : null;
        var branchArg = invocation.Arguments.TryGetProperty("branch", out var b) && b.ValueKind == JsonValueKind.String
            ? b.GetString()?.Trim()
            : null;

        var (file, args) = action switch
        {
            "status" => ("git", new[] { "status", "--short", "--branch" }),
            "diff" => ("git", new[] { "diff", "--stat" }),
            "worktree_list" => ("git", new[] { "worktree", "list", "--porcelain" }),
            "worktree_add" => string.IsNullOrWhiteSpace(pathArg)
                ? (string.Empty, Array.Empty<string>())
                : (string.IsNullOrWhiteSpace(branchArg)
                    ? ("git", new[] { "worktree", "add", pathArg })
                    : ("git", new[] { "worktree", "add", "-b", branchArg, pathArg })),
            "worktree_remove" => string.IsNullOrWhiteSpace(pathArg)
                ? (string.Empty, Array.Empty<string>())
                : ("git", new[] { "worktree", "remove", pathArg }),
            "pr_list" => ("gh", new[] { "pr", "list", "--limit", "10" }),
            "mr_list" => ("glab", new[] { "mr", "list", "--per-page", "10" }),
            _ => (string.Empty, Array.Empty<string>()),
        };

        if (string.IsNullOrEmpty(file))
            return new AgentToolResult(JsonSerializer.SerializeToElement(new { error = $"无效操作或缺少 path 参数：{action}" }));

        return await RunCliAsync(file, args, workspace, TimeSpan.FromSeconds(25), 40_000, cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task<AgentToolResult> RunCliAsync(
        string binary,
        string[] args,
        string workingDirectory,
        TimeSpan timeout,
        int maxBytes,
        CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = binary,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in args) psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc is null)
                return new AgentToolResult(JsonSerializer.SerializeToElement(new { error = $"无法启动 {binary}。" }));

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);

            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            if (stdout.Length > maxBytes) stdout = stdout[..maxBytes] + "\n…[已截断]";
            if (stderr.Length > maxBytes) stderr = stderr[..maxBytes] + "\n…[已截断]";

            return new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                binary,
                exitCode = proc.ExitCode,
                stdout,
                stderr,
            }));
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                error = $"本机未安装 `{binary}` CLI（或不在 PATH 中）。请先安装并登录后再使用此能力。",
            }));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                error = $"`{binary}` 执行超时（>{(int)timeout.TotalSeconds}s）。",
            }));
        }
    }
}

/// <summary>
/// 实验性插件「时间线」：为长程任务维护结构化里程碑任务树与实时进度百分比。
/// </summary>
public sealed class TimelineTaskTreeTool : IAgentTool
{
    private readonly object _gate = new();
    private string _title = string.Empty;
    private List<(string Name, string Status)> _items = [];

    public ToolDescriptor Descriptor { get; } = new(
        Id: "timeline_update",
        Name: "timeline_update",
        Version: "1.0",
        Description: "更新当前长程任务的时间线任务树（含节点状态 pending/in_progress/completed/blocked）并返回总体进度。",
        InputSchema: JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new
            {
                title = new { type = "string", description = "长程任务总标题" },
                items = new
                {
                    type = "array",
                    description = "任务节点数组，每项含 name 与 status (pending|in_progress|completed|blocked)",
                },
            },
        }));

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.None, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial);

    public ValueTask<AgentToolResult> ExecuteAsync(
        ToolInvocation invocation, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (invocation.Arguments.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String)
                _title = t.GetString()?.Trim() ?? _title;

            if (invocation.Arguments.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                var next = new List<(string, string)>();
                foreach (var el in arr.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    var name = el.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString()?.Trim()
                        : null;
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var status = el.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String
                        ? s.GetString()?.Trim().ToLowerInvariant() ?? "pending"
                        : "pending";
                    next.Add((name, status));
                }
                _items = next;
            }

            var total = _items.Count;
            var done = _items.Count(i => i.Status == "completed");
            var percent = total > 0 ? (int)Math.Round(done * 100.0 / total) : 0;

            return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                title = _title,
                completed = done,
                total,
                progressPercent = percent,
                items = _items.Select(i => new { name = i.Name, status = i.Status }),
            })));
        }
    }
}

/// <summary>
/// 实验性插件「开发者工具」：返回当前会话的磁盘 JSONL 记录数、体积、上下文窗口与已启用工具清单。
/// </summary>
public sealed class SessionDiagnosticsTool(
    string workspace,
    string sessionDirectory,
    string sessionId,
    string modelName,
    int contextWindowTokens,
    Func<IReadOnlyList<string>> getToolNames) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "session_diagnostics",
        Name: "session_diagnostics",
        Version: "1.0",
        Description: "读取当前会话的开发者诊断数据（JSONL 存储体积、行数、模型上下文窗口与已注册工具清单）。",
        InputSchema: JsonSerializer.SerializeToElement(new { type = "object", properties = new { } }));

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Read, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial);

    public ValueTask<AgentToolResult> ExecuteAsync(
        ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var storePath = Path.Combine(sessionDirectory, $"{sessionId}.jsonl");
        long bytes = 0;
        int lines = 0;
        if (File.Exists(storePath))
        {
            var fi = new FileInfo(storePath);
            bytes = fi.Length;
            lines = File.ReadLines(storePath).Count();
        }

        var tools = getToolNames();
        return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new
        {
            sessionId,
            workspace,
            model = modelName,
            contextWindowTokens,
            storePath,
            storeBytes = bytes,
            storeRecords = lines,
            toolCount = tools.Count,
            tools,
        })));
    }
}

/// <summary>
/// 实验性插件「Codex 子智能体 / Claude Code 子智能体」：通过本机 <c>codex</c> 或 <c>claude</c> CLI 委派单个任务。
/// </summary>
public sealed class ExternalCliSubagentTool(
    string toolId,
    string binaryName,
    string description,
    string workspace,
    Func<int> getTimeoutMs,
    Func<int> getMaxOutputBytes) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: toolId,
        Name: toolId,
        Version: "1.0",
        Description: description,
        InputSchema: JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new
            {
                prompt = new { type = "string", description = "委派给外部子智能体的任务说明" },
            },
            required = new[] { "prompt" },
        }));

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Execute, false, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromMilliseconds(Math.Max(15_000, getTimeoutMs())) };

    public async ValueTask<AgentToolResult> ExecuteAsync(
        ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var prompt = invocation.Arguments.TryGetProperty("prompt", out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()?.Trim()
            : null;
        if (string.IsNullOrWhiteSpace(prompt))
            return new AgentToolResult(JsonSerializer.SerializeToElement(new { error = "prompt 不能为空。" }));

        var args = string.Equals(binaryName, "codex", StringComparison.OrdinalIgnoreCase)
            ? new[] { "exec", prompt }
            : new[] { "-p", prompt };

        return await GitForgeWorktreeTool.RunCliAsync(
            binaryName,
            args,
            workspace,
            TimeSpan.FromMilliseconds(Math.Max(15_000, getTimeoutMs())),
            Math.Max(4_096, getMaxOutputBytes()),
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// 实验性插件「自动授权审查」：包装审批链，仅在开关开启时对安全的只读/常规构建测试调用自动放行，
/// 任何高风险或破坏性命令（rm -rf / sudo / git push --force / 越权写等）一律回退人工审批（fail-closed）。
/// </summary>
public sealed class AutoReviewToolApprover(
    IToolApprover inner,
    Func<bool> isEnabled) : IToolApprover
{
    private static readonly string[] HighRiskTokens =
    [
        "rm -rf", "rm -fr", "sudo ", "mkfs", "dd if=", "chmod 777",
        "git push --force", "git push -f", "git reset --hard", "git clean -f",
        "curl ", "wget ", "shutdown", "reboot", "kill -9", "pkill ",
        "drop table", "truncate ", "format ",
    ];

    public async ValueTask<ToolApprovalDecision> RequestApprovalAsync(
        ToolApprovalRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!isEnabled())
            return await inner.RequestApprovalAsync(request, cancellationToken).ConfigureAwait(false);

        if (IsSafeForAutoApprove(request))
        {
            Console.Error.WriteLine($"[auto-review] 自动放行安全工具调用：{request.Tool.Id}");
            return ToolApprovalDecision.Allow("自动授权审查通过：工作区内低风险操作");
        }

        Console.Error.WriteLine($"[auto-review] 高风险或需人工确认，转交用户审批：{request.Tool.Id}");
        return await inner.RequestApprovalAsync(request, cancellationToken).ConfigureAwait(false);
    }

    public static bool IsSafeForAutoApprove(ToolApprovalRequest request)
    {
        if (!request.Permission.IsKnown) return false;
        if (request.Permission.Access is ToolAccess.None or ToolAccess.Read)
            return true;

        if (request.Tool.MayHaveIrreversibleEffects)
            return false;

        var rawArgs = request.NormalizedArguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? string.Empty
            : request.NormalizedArguments.GetRawText();

        if (HighRiskTokens.Any(t => rawArgs.Contains(t, StringComparison.OrdinalIgnoreCase)))
            return false;

        // 工作区内常规文件写入/编辑可逆且无越界路径时允许自动放行；未知执行类工具始终交由人工审批
        return request.Permission.Access == ToolAccess.Write
            && !rawArgs.Contains("..", StringComparison.Ordinal);
    }
}

/// <summary>
/// 实验性插件「Office 只读预览」：免外部依赖读取 <c>.docx</c> / <c>.xlsx</c> / <c>.pptx</c> OpenXML 文本内容。
/// </summary>
public static class OfficeDocumentExtractor
{
    private const int MaxChars = 120_000;

    public static bool IsSupportedExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".docx" or ".xlsx" or ".pptx";
    }

    public static string? TryExtractText(string fullPath)
    {
        if (!IsSupportedExtension(fullPath) || !File.Exists(fullPath))
            return null;

        try
        {
            using var zip = ZipFile.OpenRead(fullPath);
            var ext = Path.GetExtension(fullPath).ToLowerInvariant();
            var sb = new StringBuilder();

            if (ext == ".docx")
            {
                var doc = zip.GetEntry("word/document.xml");
                if (doc is null) return null;
                using var stream = doc.Open();
                var xdoc = XDocument.Load(stream);
                foreach (var p in xdoc.Descendants().Where(e => e.Name.LocalName == "p"))
                {
                    var line = string.Concat(p.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
                    if (!string.IsNullOrWhiteSpace(line))
                        sb.AppendLine(line);
                    if (sb.Length >= MaxChars) break;
                }
            }
            else if (ext == ".xlsx")
            {
                var shared = new List<string>();
                var ss = zip.GetEntry("xl/sharedStrings.xml");
                if (ss is not null)
                {
                    using var ssStream = ss.Open();
                    var sx = XDocument.Load(ssStream);
                    foreach (var si in sx.Descendants().Where(e => e.Name.LocalName == "si"))
                        shared.Add(string.Concat(si.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value)));
                }

                foreach (var sheet in zip.Entries
                    .Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)
                                && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
                {
                    sb.AppendLine($"## {Path.GetFileNameWithoutExtension(sheet.FullName)}");
                    using var stream = sheet.Open();
                    var xdoc = XDocument.Load(stream);
                    foreach (var row in xdoc.Descendants().Where(e => e.Name.LocalName == "row"))
                    {
                        var cells = new List<string>();
                        foreach (var c in row.Elements().Where(e => e.Name.LocalName == "c"))
                        {
                            var typeAttr = c.Attribute("t")?.Value;
                            var val = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value ?? string.Empty;
                            if (typeAttr == "s" && int.TryParse(val, out var idx) && idx >= 0 && idx < shared.Count)
                                val = shared[idx];
                            else if (typeAttr == "inlineStr")
                                val = string.Concat(c.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
                            cells.Add(val);
                        }
                        if (cells.Any(x => !string.IsNullOrWhiteSpace(x)))
                            sb.AppendLine(string.Join("\t", cells));
                        if (sb.Length >= MaxChars) break;
                    }
                    sb.AppendLine();
                    if (sb.Length >= MaxChars) break;
                }
            }
            else if (ext == ".pptx")
            {
                var slideIndex = 0;
                foreach (var slide in zip.Entries
                    .Where(e => e.FullName.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase)
                                && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
                {
                    slideIndex++;
                    sb.AppendLine($"## Slide {slideIndex}");
                    using var stream = slide.Open();
                    var xdoc = XDocument.Load(stream);
                    foreach (var p in xdoc.Descendants().Where(e => e.Name.LocalName == "p"))
                    {
                        var line = string.Concat(p.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
                        if (!string.IsNullOrWhiteSpace(line))
                            sb.AppendLine(line);
                        if (sb.Length >= MaxChars) break;
                    }
                    sb.AppendLine();
                    if (sb.Length >= MaxChars) break;
                }
            }

            var text = sb.ToString().Trim();
            if (text.Length == 0) return "(空文档或不包含可提取的文本内容)";
            return text.Length > MaxChars ? text[..MaxChars] + "\n\n…[内容过长已截断]" : text;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// 实验性插件「会话导入」：从导出的 ZIP 归档中安全解析对话 JSON/JSONL 并写入本地会话存储目录。
/// </summary>
public static class ChatZipImporter
{
    public static async Task<(IReadOnlyList<string> ImportedIds, string? Error)> ImportFromZipAsync(
        string zipPath,
        string sessionDirectory,
        string workspace,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            return ([], "未找到指定的 ZIP 文件。");

        Directory.CreateDirectory(sessionDirectory);
        var imported = new List<string>();

        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var entry in zip.Entries)
            {
                if (entry.Length <= 0 || entry.Length > 32 * 1024 * 1024) continue;
                var name = entry.FullName;
                if (name.Contains("..", StringComparison.Ordinal)) continue;
                if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;

                using var stream = entry.Open();
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var raw = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(raw);

                var conversations = ExtractConversations(doc.RootElement, Path.GetFileNameWithoutExtension(entry.Name));
                foreach (var (title, messages) in conversations)
                {
                    if (messages.Count == 0) continue;
                    var sessionId = $"imp-{Guid.NewGuid():N}"[..16];
                    var storePath = Path.Combine(sessionDirectory, $"{sessionId}.jsonl");
                    await using var store = await JsonlAgentStore.OpenAsync(storePath, sessionId, ct).ConfigureAwait(false);
                    long sequence = 0;
                    foreach (var (role, text) in messages)
                    {
                        var kind = role == "user" ? StoreRecordKind.UserInput : StoreRecordKind.ModelResponse;
                        var payload = JsonSerializer.SerializeToElement(text);
                        await store.CommitAsync(new StoreRecord(++sequence, kind, payload), ct)
                            .ConfigureAwait(false);
                    }

                    SessionIndexStore.SaveMetadata(sessionDirectory, new SessionIndexStore.SessionMetadata(
                        Id: sessionId,
                        Title: string.IsNullOrWhiteSpace(title) ? "导入的会话" : title.Trim(),
                        Workspace: workspace,
                        UpdatedAt: DateTimeOffset.Now,
                        ItemCount: messages.Count));
                    imported.Add(sessionId);
                }
            }

            if (imported.Count == 0)
                return ([], "ZIP 中未解析到可导入的对话 JSON（支持含 title + messages/mapping 的标准导出格式）。");

            return (imported, null);
        }
        catch (Exception ex)
        {
            return (imported, $"导入 ZIP 失败：{ex.Message}");
        }
    }

    private static List<(string Title, List<(string Role, string Content)> Messages)> ExtractConversations(
        JsonElement root, string fallbackTitle)
    {
        var result = new List<(string, List<(string, string)>)>();
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
            {
                if (ParseSingleConversation(item, fallbackTitle) is { Messages.Count: > 0 } conv)
                    result.Add(conv);
            }
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (ParseSingleConversation(root, fallbackTitle) is { Messages.Count: > 0 } conv)
                result.Add(conv);
        }
        return result;
    }

    private static (string Title, List<(string Role, string Content)> Messages)? ParseSingleConversation(
        JsonElement obj, string fallbackTitle)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        var title = obj.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String
            ? t.GetString() ?? fallbackTitle
            : fallbackTitle;
        var messages = new List<(string, string)>();

        if (obj.TryGetProperty("messages", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in arr.EnumerateArray())
                TryAddMessage(m, messages);
        }
        else if (obj.TryGetProperty("mapping", out var map) && map.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in map.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Object
                    && prop.Value.TryGetProperty("message", out var msgObj))
                {
                    TryAddMessage(msgObj, messages);
                }
            }
        }

        return (title, messages);
    }

    private static void TryAddMessage(JsonElement m, List<(string, string)> sink)
    {
        if (m.ValueKind != JsonValueKind.Object) return;
        var role = m.TryGetProperty("role", out var r) && r.ValueKind == JsonValueKind.String
            ? r.GetString()?.Trim().ToLowerInvariant()
            : null;
        if (string.IsNullOrWhiteSpace(role) && m.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object
            && a.TryGetProperty("role", out var ar) && ar.ValueKind == JsonValueKind.String)
        {
            role = ar.GetString()?.Trim().ToLowerInvariant();
        }
        if (role is not ("user" or "assistant")) return;

        string? content = null;
        if (m.TryGetProperty("content", out var c))
        {
            if (c.ValueKind == JsonValueKind.String) content = c.GetString();
            else if (c.ValueKind == JsonValueKind.Object && c.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                content = string.Join("\n", parts.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()));
        }
        if (!string.IsNullOrWhiteSpace(content))
            sink.Add((role, content.Trim()));
    }
}

/// <summary>
/// L2 DSH Sidecar 插件工具代理：把 Node Cordis Sidecar 中通过 <c>ctx.tools.register(defineTool(...))</c>
/// 注册的 DSH 工具包装为标准 Dougong SDK <see cref="IAgentTool"/>，统一受 Dougong 权限预设与审批链管控。
/// </summary>
public sealed class DshSidecarTool(
    DshSidecarToolDescriptor descriptor,
    DshSidecarBridge sidecar,
    string sessionId,
    string workspace) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: descriptor.Name,
        Name: descriptor.Name,
        Version: "1.0",
        Description: $"[DSH 插件 {descriptor.BundleName}] {descriptor.Description}",
        InputSchema: descriptor.InputSchema);

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Execute, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromMinutes(3) };

    public async ValueTask<AgentToolResult> ExecuteAsync(
        ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var output = await sidecar.ExecuteToolAsync(
            descriptor.Name,
            invocation.Arguments,
            sessionId,
            workspace,
            cancellationToken).ConfigureAwait(false);
        return new AgentToolResult(output);
    }
}
