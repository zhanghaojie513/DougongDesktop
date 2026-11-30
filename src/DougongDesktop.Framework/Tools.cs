using System.Text.Json;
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
            TurnId: string.Empty,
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
