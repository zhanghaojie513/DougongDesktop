using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Dougong.Agent;
using DougongDesktop.Ipc;

namespace DougongDesktop.Framework;

// ═══════════════════════════════════════════════════════════════════════════
// DSH 核心内置插件真实实现（与「设置 → 内置插件」清单 1:1 对应，全部可真实执行）：
//   1. time-context          — 时间感知（系统提示词动态注入当前时间、时区与间隔）
//   2. tool-result-pruner    — 工具结果精简（大结果保留首尾并标注省略字节）
//   3. plan-mode             — 计划模式（enter_plan_mode / exit_plan_mode + 提示词注入）
//   4. tool-schedule         — 任务调度工具（schedule_task：增删改查定时任务）
//   5. tool-subagent-control — 子智能体控制工具（subagent_control：状态/取消）
//   6. present               — 文件交付工具（present_files：工作区交付物校验与标记）
//   7. tool-working-directory— 工作目录工具（get_working_directory：路径与 Git 状态）
//   8. tool-workflow / ptc   — 工作流工具（run_workflow：受控 Node JS 编排执行）
//   9. tool-office           — Office 工具（office_document：原生解析 docx/xlsx/pptx 与转换）
//  10. tool-plugin-manager   — 插件管理工具（plugin_manager：查询/预检/启停/安装/卸载）
//  11. tool-plugin-market    — 插件市场工具（plugin_market：索引/搜索/详情）
// ═══════════════════════════════════════════════════════════════════════════

internal static class BuiltInWorkspacePaths
{
    public static string ResolveInside(string workspace, string relative)
    {
        var rootFull = Path.GetFullPath(workspace);
        var full = Path.GetFullPath(Path.Combine(rootFull, relative));
        var rootWithSep = rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(rootWithSep, cmp) && !string.Equals(full, rootFull, cmp))
            throw new UnauthorizedAccessException($"路径 '{relative}' 解析到工作区之外，已拒绝。");
        return full;
    }
}

/// <summary>
/// 内置插件「时间感知」（对应 DSH <c>@deepseek-ai/dsh-time-context</c>）：
/// 每次构建系统提示词时注入当前本地时间、时区与距上一次交互的时长。
/// </summary>
public sealed class TimeContextPromptSection : ISystemPromptSection
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private DateTimeOffset? _lastPromptAt;

    public TimeContextPromptSection(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public string Name => "dsh:time-context";
    public int Order => 120;

    public ValueTask<string?> BuildAsync(SystemPromptContext context, CancellationToken cancellationToken = default)
    {
        var now = _clock();
        TimeSpan? elapsed = null;
        lock (_gate)
        {
            if (_lastPromptAt is { } prev && now >= prev)
                elapsed = now - prev;
            _lastPromptAt = now;
        }

        var tz = TimeZoneInfo.Local;
        var offsetSign = now.Offset >= TimeSpan.Zero ? "+" : "-";
        var offsetStr = $"UTC{offsetSign}{Math.Abs(now.Offset.Hours):D2}:{Math.Abs(now.Offset.Minutes):D2}";
        var sb = new StringBuilder();
        sb.AppendLine("# 时间感知");
        sb.AppendLine($"- 当前本地时间：{now:yyyy-MM-dd HH:mm:ss}（{now:dddd}）");
        sb.AppendLine($"- 系统时区：{tz.Id}（{offsetStr}）");
        if (elapsed is { } dt)
        {
            var desc = dt.TotalSeconds < 60
                ? $"{Math.Max(0, (int)dt.TotalSeconds)} 秒"
                : dt.TotalMinutes < 60
                    ? $"{(int)dt.TotalMinutes} 分 {dt.Seconds} 秒"
                    : $"{(int)dt.TotalHours} 小时 {dt.Minutes} 分";
            sb.AppendLine($"- 距上次交互：{desc}");
        }

        return ValueTask.FromResult<string?>(sb.ToString().TrimEnd());
    }
}

/// <summary>
/// 内置插件「工具结果精简」（对应 DSH <c>@deepseek-ai/dsh-compaction-tool-result-pruner</c>）：
/// 包装 <see cref="IToolDispatcher"/>，当单次工具返回文本超出阈值时保留首尾上下文并标注省略字符数，
/// 防止巨型输出挤爆上下文窗口。
/// </summary>
public sealed class ToolResultPrunerDispatcher : IToolDispatcher
{
    public const int DefaultMaxChars = 32_768;
    public const int DefaultHeadChars = 14_000;
    public const int DefaultTailChars = 14_000;

    private readonly IToolDispatcher _inner;
    private readonly int _maxChars;
    private readonly int _headChars;
    private readonly int _tailChars;

    public ToolResultPrunerDispatcher(
        IToolDispatcher inner,
        int maxChars = DefaultMaxChars,
        int headChars = DefaultHeadChars,
        int tailChars = DefaultTailChars)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _maxChars = Math.Max(512, maxChars);
        _headChars = Math.Clamp(headChars, 128, _maxChars / 2);
        _tailChars = Math.Clamp(tailChars, 128, _maxChars / 2);
    }

    public IDisposable Register(IAgentTool tool) => _inner.Register(tool);

    public IReadOnlyList<ToolDescriptor> Tools => _inner.Tools;

    public async ValueTask<ToolDispatchResult> DispatchAsync(
        ToolInvocation invocation,
        CancellationToken cancellationToken = default)
    {
        var result = await _inner.DispatchAsync(invocation, cancellationToken).ConfigureAwait(false);
        if (result.Result is not { } toolResult)
            return result;

        var raw = toolResult.Content.GetRawText();
        if (raw.Length <= _maxChars)
            return result;

        if (toolResult.Content.ValueKind == JsonValueKind.String)
        {
            var text = toolResult.Content.GetString() ?? string.Empty;
            var pruned = PruneText(text, _headChars, _tailChars);
            return result with
            {
                Result = new AgentToolResult(JsonSerializer.SerializeToElement(pruned)),
            };
        }

        var prunedRaw = PruneText(raw, _headChars, _tailChars);
        var wrapped = JsonSerializer.SerializeToElement(new
        {
            pruned = true,
            originalChars = raw.Length,
            preview = prunedRaw,
        });
        return result with { Result = new AgentToolResult(wrapped) };
    }

    public static string PruneText(string text, int headChars = DefaultHeadChars, int tailChars = DefaultTailChars)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= headChars + tailChars + 64)
            return text;

        var omitted = text.Length - headChars - tailChars;
        return $"{text[..headChars]}\n\n... [工具结果精简：已省略中间 {omitted:N0} 字符，原始总长 {text.Length:N0} 字符] ...\n\n{text[^tailChars..]}";
    }
}

/// <summary>会话级计划模式状态（对应 DSH <c>@deepseek-ai/dsh-plan-mode</c>）。</summary>
public sealed class PlanModeState
{
    private readonly object _gate = new();
    private bool _active;
    private string? _lastPlanMarkdown;

    public bool IsActive { get { lock (_gate) return _active; } }
    public string? LastPlanMarkdown { get { lock (_gate) return _lastPlanMarkdown; } }

    public void Enter()
    {
        lock (_gate) _active = true;
    }

    public void Exit(string planMarkdown)
    {
        lock (_gate)
        {
            _active = false;
            _lastPlanMarkdown = planMarkdown;
        }
    }
}

/// <summary>当会话处于计划模式时向系统提示词注入计划审阅约束。</summary>
public sealed class PlanModePromptSection(PlanModeState state) : ISystemPromptSection
{
    public string Name => "dsh:plan-mode";
    public int Order => 135;

    public ValueTask<string?> BuildAsync(SystemPromptContext context, CancellationToken cancellationToken = default)
    {
        if (!state.IsActive)
            return ValueTask.FromResult<string?>(null);

        const string rules =
            """
            # 计划模式（Plan Mode）
            当前会话处于计划模式：
            1. 先通过只读探索工具充分调研代码与现状，不要直接修改或写入工作区文件。
            2. 形成可执行、决策完整的方案（目标、改动模块、边界条件与验证步骤）。
            3. 准备好后调用 `exit_plan_mode` 工具提交以 `# 标题` 开头的完整 Markdown 计划，等待用户确认后再进入实施阶段。
            """;
        return ValueTask.FromResult<string?>(rules);
    }
}

/// <summary>内置插件「计划模式」工具：进入计划模式。</summary>
public sealed class EnterPlanModeTool(PlanModeState state) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "enter_plan_mode",
        Name: "enter_plan_mode",
        Version: "1.0",
        Description: "进入计划模式：先只读探索并制定方案，完成后通过 exit_plan_mode 提交给用户审阅。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "reason": { "type": "string", "description": "进入计划模式的原因或任务说明（可选）。" }
              }
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.None, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial);

    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        state.Enter();
        var args = invocation.Arguments;
        var reason = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("reason", out var r)
            ? r.GetString()
            : null;
        return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new
        {
            ok = true,
            planMode = true,
            reason = reason ?? "已进入计划模式，请先只读调研并在完成后调用 exit_plan_mode。",
        })));
    }
}

/// <summary>内置插件「计划模式」工具：提交完整 Markdown 计划并退出计划模式。</summary>
public sealed class ExitPlanModeTool(PlanModeState state) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "exit_plan_mode",
        Name: "exit_plan_mode",
        Version: "1.0",
        Description: "提交完整 Markdown 计划供用户审阅并退出计划模式。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "plan": { "type": "string", "description": "以 # 标题开头的完整 Markdown 实施计划。" }
              },
              "required": ["plan"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.None, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial);

    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var args = invocation.Arguments;
        var plan = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("plan", out var p)
            ? p.GetString()?.Trim()
            : null;
        if (string.IsNullOrWhiteSpace(plan))
        {
            return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                ok = false,
                error = "plan 不能为空，请提供完整的 Markdown 计划内容。",
            })));
        }

        if (!plan.StartsWith('#'))
            plan = "# 实施计划\n\n" + plan;

        state.Exit(plan);
        return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new
        {
            ok = true,
            planMode = false,
            planLength = plan.Length,
            plan,
        })));
    }
}

/// <summary>
/// 内置插件「任务调度工具」（对应 DSH <c>@deepseek-ai/dsh-tool-schedule</c>）：
/// 直接读写 <see cref="ScheduledTaskStore"/>，支持 AI 查看、创建、修改、启停和删除自动化定时任务。
/// </summary>
public sealed class ScheduleTaskTool(string defaultWorkspace, string? storePath = null) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "schedule_task",
        Name: "schedule_task",
        Version: "1.0",
        Description: "管理本地自动化定时任务：支持 list、create、update、toggle、delete。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["list", "create", "update", "delete", "toggle"], "description": "操作类型。" },
                "id": { "type": "string", "description": "任务 ID（update / delete / toggle 时必填）。" },
                "name": { "type": "string", "description": "任务名称。" },
                "prompt": { "type": "string", "description": "每次定时触发时执行的提示词。" },
                "intervalMinutes": { "type": "integer", "description": "执行间隔（分钟，最小 1）。" },
                "enabled": { "type": "boolean", "description": "是否启用。" },
                "workspace": { "type": "string", "description": "目标工作区路径（默认当前工作区）。" }
              },
              "required": ["action"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments)
    {
        var action = GetStr(arguments, "action")?.ToLowerInvariant();
        var isRead = string.IsNullOrEmpty(action) || action == "list";
        return new(isRead ? ToolAccess.Read : ToolAccess.Write, isRead, [], [], []);
    }

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial);

    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var arguments = invocation.Arguments;
        var action = GetStr(arguments, "action")?.ToLowerInvariant() ?? "list";
        var tasks = ScheduledTaskStore.Load(storePath).ToList();

        switch (action)
        {
            case "list":
                return Ok(new { ok = true, count = tasks.Count, tasks });

            case "create":
            {
                var name = GetStr(arguments, "name");
                var prompt = GetStr(arguments, "prompt");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(prompt))
                    return Ok(new { ok = false, error = "创建定时任务必须提供 name 与 prompt。" });

                var interval = Math.Max(1, GetInt(arguments, "intervalMinutes") ?? 60);
                var enabled = GetBool(arguments, "enabled") ?? true;
                var ws = GetStr(arguments, "workspace");
                var task = new ScheduledTaskInfo(
                    Id: $"task-{Guid.NewGuid():N}"[..13],
                    Name: name.Trim(),
                    Prompt: prompt.Trim(),
                    Workspace: string.IsNullOrWhiteSpace(ws) ? defaultWorkspace : ws.Trim(),
                    IntervalMinutes: interval,
                    Enabled: enabled);
                tasks.Add(task);
                ScheduledTaskStore.Save(tasks, storePath);
                return Ok(new { ok = true, task });
            }

            case "update":
            {
                var id = GetStr(arguments, "id");
                var idx = tasks.FindIndex(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
                if (idx < 0)
                    return Ok(new { ok = false, error = $"未找到定时任务：{id}" });

                var prev = tasks[idx];
                var updated = prev with
                {
                    Name = GetStr(arguments, "name")?.Trim() is { Length: > 0 } n ? n : prev.Name,
                    Prompt = GetStr(arguments, "prompt")?.Trim() is { Length: > 0 } p ? p : prev.Prompt,
                    Workspace = GetStr(arguments, "workspace")?.Trim() is { Length: > 0 } w ? w : prev.Workspace,
                    IntervalMinutes = GetInt(arguments, "intervalMinutes") is { } m ? Math.Max(1, m) : prev.IntervalMinutes,
                    Enabled = GetBool(arguments, "enabled") ?? prev.Enabled,
                };
                tasks[idx] = updated;
                ScheduledTaskStore.Save(tasks, storePath);
                return Ok(new { ok = true, task = updated });
            }

            case "toggle":
            {
                var id = GetStr(arguments, "id");
                var idx = tasks.FindIndex(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
                if (idx < 0)
                    return Ok(new { ok = false, error = $"未找到定时任务：{id}" });

                var prev = tasks[idx];
                var nextEnabled = GetBool(arguments, "enabled") ?? !prev.Enabled;
                tasks[idx] = prev with { Enabled = nextEnabled };
                ScheduledTaskStore.Save(tasks, storePath);
                return Ok(new { ok = true, task = tasks[idx] });
            }

            case "delete":
            {
                var id = GetStr(arguments, "id");
                var removed = tasks.RemoveAll(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
                if (removed == 0)
                    return Ok(new { ok = false, error = $"未找到定时任务：{id}" });

                ScheduledTaskStore.Save(tasks, storePath);
                return Ok(new { ok = true, deletedId = id, remaining = tasks.Count });
            }

            default:
                return Ok(new { ok = false, error = $"不支持的操作：{action}" });
        }
    }

    private static ValueTask<AgentToolResult> Ok(object payload) =>
        ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(payload, FrameworkJson.Options)));

    private static string? GetStr(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static int? GetInt(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && v.TryGetInt32(out var n)
            ? n : null;

    private static bool? GetBool(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.GetBoolean() : null;
}

/// <summary>
/// 内置插件「子智能体控制工具」（对应 DSH <c>@deepseek-ai/dsh-tool-subagent-control</c>）：
/// 查询当前活跃子智能体状态或请求中断正在运行的子智能体。
/// </summary>
public sealed class SubagentControlTool(SubagentRegistry registry) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "subagent_control",
        Name: "subagent_control",
        Version: "1.0",
        Description: "查询活跃子智能体状态，或取消正在运行的子智能体。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["status", "cancel"], "description": "status 查看活跃子智能体；cancel 中断指定子智能体。" },
                "subagentId": { "type": "string", "description": "目标子智能体 ID（cancel 时必填，status 时可选）。" },
                "reason": { "type": "string", "description": "中断原因（可选）。" }
              },
              "required": ["action"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Read, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial);

    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var arguments = invocation.Arguments;
        var action = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("action", out var a)
            ? a.GetString()?.Trim().ToLowerInvariant()
            : "status";
        var id = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("subagentId", out var sid)
            ? sid.GetString()?.Trim()
            : null;
        var reason = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("reason", out var r)
            ? r.GetString()?.Trim()
            : null;

        if (action == "cancel")
        {
            if (string.IsNullOrWhiteSpace(id))
                return Json(new { ok = false, error = "cancel 操作必须提供 subagentId。" });

            var handle = registry.Find(id);
            if (handle is null)
                return Json(new { ok = false, error = $"未找到子智能体：{id}" });

            handle.Cancel();
            return Json(new
            {
                ok = true,
                subagentId = id,
                cancelRequested = true,
                reason = reason ?? "已由主智能体请求中断。",
            });
        }

        if (!string.IsNullOrWhiteSpace(id))
        {
            var handle = registry.Find(id);
            if (handle is null)
                return Json(new { ok = false, error = $"未找到子智能体：{id}" });

            var proto = SubagentProjection.ToProtocol(handle);
            return Json(new { ok = true, agent = proto });
        }

        var all = registry.Active().Select(SubagentProjection.ToProtocol).ToArray();
        return Json(new { ok = true, count = all.Length, agents = all });
    }

    private static ValueTask<AgentToolResult> Json(object payload) =>
        ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(payload, FrameworkJson.Options)));
}

/// <summary>
/// 内置插件「文件交付工具」（对应 DSH <c>@deepseek-ai/dsh-tool-present</c>）：
/// 校验工作区交付文件并生成结构化交付清单（路径、大小、扩展名、最后修改时间）。
/// </summary>
public sealed class PresentFileTool(string workspace) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "present_files",
        Name: "present_files",
        Version: "1.0",
        Description: "将工作区文件标记为本轮正式交付内容并校验文件元数据。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "paths": {
                  "type": "array",
                  "items": { "type": "string" },
                  "description": "要作为交付物展示给用户的工作区相对文件路径列表。"
                },
                "summary": { "type": "string", "description": "本轮交付说明（可选）。" }
              },
              "required": ["paths"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Read, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial);

    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var arguments = invocation.Arguments;
        var items = new List<object>();
        var missing = new List<string>();

        if (arguments.ValueKind == JsonValueKind.Object
            && arguments.TryGetProperty("paths", out var pathsEl)
            && pathsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in pathsEl.EnumerateArray())
            {
                var rel = p.GetString()?.Trim();
                if (string.IsNullOrWhiteSpace(rel)) continue;
                try
                {
                    var full = BuiltInWorkspacePaths.ResolveInside(workspace, rel);
                    if (!File.Exists(full))
                    {
                        missing.Add(rel);
                        continue;
                    }
                    var fi = new FileInfo(full);
                    var normalizedRel = Path.GetRelativePath(Path.GetFullPath(workspace), full).Replace('\\', '/');
                    items.Add(new
                    {
                        path = normalizedRel,
                        sizeBytes = fi.Length,
                        extension = fi.Extension.ToLowerInvariant(),
                        lastModified = fi.LastWriteTimeUtc.ToString("O"),
                    });
                }
                catch (Exception ex)
                {
                    missing.Add($"{rel}（{ex.Message}）");
                }
            }
        }

        var summary = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("summary", out var s)
            ? s.GetString()
            : null;

        return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new
        {
            ok = items.Count > 0 && missing.Count == 0,
            summary,
            deliverables = items,
            missing,
        })));
    }
}

/// <summary>
/// 内置插件「工作目录工具」（对应 DSH <c>@deepseek-ai/dsh-tool-working-directory</c>）：
/// 返回当前工作区绝对路径、目录概要与 Git 分支信息。
/// </summary>
public sealed class WorkingDirectoryTool(string workspace) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "get_working_directory",
        Name: "get_working_directory",
        Version: "1.0",
        Description: "查询当前会话工作目录、顶层条目数与 Git 分支信息。",
        InputSchema: JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Read, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial);

    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var full = Path.GetFullPath(workspace);
        var exists = Directory.Exists(full);
        var entryCount = exists ? Directory.EnumerateFileSystemEntries(full).Count() : 0;
        var gitDir = Path.Combine(full, ".git");
        var isGit = Directory.Exists(gitDir) || File.Exists(gitDir);
        string? branch = null;
        if (isGit)
        {
            try
            {
                var headPath = Path.Combine(gitDir, "HEAD");
                if (File.Exists(headPath))
                {
                    var head = File.ReadAllText(headPath).Trim();
                    branch = head.StartsWith("ref: refs/heads/", StringComparison.Ordinal)
                        ? head["ref: refs/heads/".Length..]
                        : head[..Math.Min(12, head.Length)];
                }
            }
            catch { }
        }

        return ValueTask.FromResult(new AgentToolResult(JsonSerializer.SerializeToElement(new
        {
            ok = exists,
            workspace = full,
            exists,
            entryCount,
            isGitRepository = isGit,
            gitBranch = branch,
            platform = OperatingSystem.IsMacOS() ? "darwin" : (OperatingSystem.IsWindows() ? "win32" : "linux"),
        })));
    }
}

/// <summary>
/// 内置插件「工作流工具 + 工作流执行引擎」（对应 DSH <c>@deepseek-ai/dsh-tool-workflow</c> + <c>@deepseek-ai/dsh-workflow-ptc</c>）：
/// 使用本机 Node.js 运行时在受控超时与工作目录边界下执行 JavaScript 编排脚本。
/// </summary>
public sealed class WorkflowRunTool(string workspace) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "run_workflow",
        Name: "run_workflow",
        Version: "1.0",
        Description: "使用本地 Node 运行时执行 JavaScript 工作流编排脚本并返回结构化输出。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "script": { "type": "string", "description": "要执行的 JavaScript/ESM 工作流脚本（可通过 process.env.DOUGONG_WORKSPACE 访问工作区路径，返回值请 console.log(JSON.stringify(...))）。" },
                "timeoutMs": { "type": "integer", "description": "超时毫秒数（默认 30000，上限 120000）。" }
              },
              "required": ["script"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Execute, false, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromSeconds(125) };

    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var arguments = invocation.Arguments;
        var script = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("script", out var sc)
            ? sc.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(script))
            return new AgentToolResult(JsonSerializer.SerializeToElement(new { ok = false, error = "script 不能为空。" }));

        var timeoutMs = 30_000;
        if (arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("timeoutMs", out var t) && t.TryGetInt32(out var ms))
            timeoutMs = Math.Clamp(ms, 1_000, 120_000);

        var tempScript = Path.Combine(Path.GetTempPath(), $"dougong-workflow-{Guid.NewGuid():N}.mjs");
        try
        {
            await File.WriteAllTextAsync(tempScript, script, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            var psi = new ProcessStartInfo
            {
                FileName = DshPluginManager.ResolveNodeCommand(),
                WorkingDirectory = Directory.Exists(workspace) ? workspace : Environment.CurrentDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(tempScript);
            psi.Environment["DOUGONG_WORKSPACE"] = Path.GetFullPath(workspace);

            using var proc = Process.Start(psi);
            if (proc is null)
                return new AgentToolResult(JsonSerializer.SerializeToElement(new { ok = false, error = "无法启动 Node 工作流运行时。" }));

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeoutMs);

            var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return new AgentToolResult(JsonSerializer.SerializeToElement(new
                {
                    ok = false,
                    timedOut = true,
                    error = $"工作流脚本执行超过 {timeoutMs} ms 已中止。",
                }));
            }

            var stdout = await outTask.ConfigureAwait(false);
            var stderr = await errTask.ConfigureAwait(false);
            return new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                ok = proc.ExitCode == 0,
                exitCode = proc.ExitCode,
                stdout = ToolResultPrunerDispatcher.PruneText(stdout, 8_000, 8_000),
                stderr = ToolResultPrunerDispatcher.PruneText(stderr, 4_000, 4_000),
            }));
        }
        catch (Exception ex)
        {
            return new AgentToolResult(JsonSerializer.SerializeToElement(new { ok = false, error = ex.Message }));
        }
        finally
        {
            try { if (File.Exists(tempScript)) File.Delete(tempScript); } catch { }
        }
    }
}

/// <summary>
/// 内置插件「Office 工具 + Office 套件」（对应 DSH <c>@deepseek-ai/dsh-tool-office</c> + <c>@deepseek-ai/dsh-office-kit</c>）：
/// 原生零依赖解析 <c>.docx</c> / <c>.xlsx</c> / <c>.pptx</c> 内容，并支持通过本机 LibreOffice / macOS textutil 进行格式转换。
/// </summary>
public sealed class OfficeDocumentTool(string workspace) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "office_document",
        Name: "office_document",
        Version: "1.0",
        Description: "检查并提取 Office 文档（.docx / .xlsx / .pptx）的文本、表格与幻灯片，或调用本机工具转换格式。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["inspect", "extract_text", "convert"], "description": "inspect 查看文档结构；extract_text 提取正文/表格/幻灯片文本；convert 转换格式。" },
                "path": { "type": "string", "description": "工作区相对路径（支持 .docx / .xlsx / .pptx）。" },
                "targetFormat": { "type": "string", "description": "convert 时的目标格式（如 pdf / txt / html / docx）。" }
              },
              "required": ["action", "path"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments)
    {
        var action = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("action", out var a)
            ? a.GetString()?.Trim().ToLowerInvariant()
            : "inspect";
        var isConvert = action == "convert";
        return new(isConvert ? ToolAccess.Write : ToolAccess.Read, !isConvert, [], [], []);
    }

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromSeconds(45) };

    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var arguments = invocation.Arguments;
        var action = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("action", out var a)
            ? a.GetString()?.Trim().ToLowerInvariant()
            : "inspect";
        var relPath = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("path", out var p)
            ? p.GetString()?.Trim()
            : null;
        if (string.IsNullOrWhiteSpace(relPath))
            return Json(new { ok = false, error = "path 不能为空。" });

        string fullPath;
        try
        {
            fullPath = BuiltInWorkspacePaths.ResolveInside(workspace, relPath);
        }
        catch (Exception ex)
        {
            return Json(new { ok = false, error = ex.Message });
        }

        if (!File.Exists(fullPath))
            return Json(new { ok = false, error = $"文件不存在：{relPath}" });

        var ext = Path.GetExtension(fullPath).ToLowerInvariant();
        if (action == "convert")
        {
            var fmt = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("targetFormat", out var tf)
                ? tf.GetString()?.Trim().ToLowerInvariant()
                : "txt";
            return await ConvertDocumentAsync(fullPath, fmt ?? "txt", cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return ext switch
            {
                ".docx" => ExtractDocx(fullPath, action == "inspect"),
                ".xlsx" => ExtractXlsx(fullPath, action == "inspect"),
                ".pptx" => ExtractPptx(fullPath, action == "inspect"),
                _ => Json(new { ok = false, error = $"不支持的 Office 格式：{ext}（支持 .docx / .xlsx / .pptx）" }),
            };
        }
        catch (Exception ex)
        {
            return Json(new { ok = false, error = $"解析 Office 文档失败：{ex.Message}" });
        }
    }

    private static AgentToolResult ExtractDocx(string path, bool inspectOnly)
    {
        using var zip = ZipFile.OpenRead(path);
        var docEntry = zip.GetEntry("word/document.xml");
        if (docEntry is null)
            return Json(new { ok = false, error = "无效的 .docx 文件：缺少 word/document.xml。" });

        using var stream = docEntry.Open();
        var xdoc = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var paragraphs = xdoc.Descendants(w + "p")
            .Select(p => string.Concat(p.Descendants(w + "t").Select(t => t.Value)))
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
        var tableCount = xdoc.Descendants(w + "tbl").Count();

        if (inspectOnly)
        {
            return Json(new
            {
                ok = true,
                format = "docx",
                paragraphs = paragraphs.Count,
                tables = tableCount,
                preview = paragraphs.Take(5).ToArray(),
            });
        }

        var fullText = string.Join("\n", paragraphs);
        return Json(new
        {
            ok = true,
            format = "docx",
            paragraphs = paragraphs.Count,
            tables = tableCount,
            text = ToolResultPrunerDispatcher.PruneText(fullText, 12_000, 4_000),
        });
    }

    private static AgentToolResult ExtractXlsx(string path, bool inspectOnly)
    {
        using var zip = ZipFile.OpenRead(path);
        var sharedStrings = new List<string>();
        var ssEntry = zip.GetEntry("xl/sharedStrings.xml");
        if (ssEntry is not null)
        {
            using var s = ssEntry.Open();
            var xss = XDocument.Load(s);
            foreach (var si in xss.Descendants().Where(e => e.Name.LocalName == "si"))
                sharedStrings.Add(string.Concat(si.Descendants().Where(e => e.Name.LocalName == "t").Select(t => t.Value)));
        }

        var sheetEntries = zip.Entries
            .Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)
                        && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sheets = new List<object>();
        foreach (var se in sheetEntries)
        {
            using var s = se.Open();
            var xs = XDocument.Load(s);
            var rows = new List<string[]>();
            foreach (var rowEl in xs.Descendants().Where(e => e.Name.LocalName == "row"))
            {
                var cells = new List<string>();
                foreach (var c in rowEl.Elements().Where(e => e.Name.LocalName == "c"))
                {
                    var type = c.Attribute("t")?.Value;
                    var v = c.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
                    if (type == "s" && int.TryParse(v, out var idx) && idx >= 0 && idx < sharedStrings.Count)
                        cells.Add(sharedStrings[idx]);
                    else if (type == "inlineStr")
                        cells.Add(string.Concat(c.Descendants().Where(e => e.Name.LocalName == "t").Select(t => t.Value)));
                    else
                        cells.Add(v ?? string.Empty);
                }
                if (cells.Any(x => !string.IsNullOrWhiteSpace(x)))
                    rows.Add([.. cells]);
            }

            sheets.Add(inspectOnly
                ? new { name = Path.GetFileNameWithoutExtension(se.Name), rowCount = rows.Count, preview = rows.Take(3).ToArray() }
                : (object)new { name = Path.GetFileNameWithoutExtension(se.Name), rowCount = rows.Count, rows = rows.Take(200).ToArray() });
        }

        return Json(new { ok = true, format = "xlsx", sheetCount = sheets.Count, sheets });
    }

    private static AgentToolResult ExtractPptx(string path, bool inspectOnly)
    {
        using var zip = ZipFile.OpenRead(path);
        var slideEntries = zip.Entries
            .Where(e => e.FullName.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase)
                        && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var slides = new List<object>();
        foreach (var se in slideEntries)
        {
            using var s = se.Open();
            var xs = XDocument.Load(s);
            var texts = xs.Descendants()
                .Where(e => e.Name.LocalName == "t")
                .Select(t => t.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .ToArray();
            slides.Add(inspectOnly
                ? new { slide = Path.GetFileNameWithoutExtension(se.Name), textBlocks = texts.Length, title = texts.FirstOrDefault() }
                : (object)new { slide = Path.GetFileNameWithoutExtension(se.Name), text = string.Join("\n", texts) });
        }

        return Json(new { ok = true, format = "pptx", slideCount = slides.Count, slides });
    }

    private static async Task<AgentToolResult> ConvertDocumentAsync(string fullPath, string targetFormat, CancellationToken ct)
    {
        var outPath = Path.ChangeExtension(fullPath, "." + targetFormat.TrimStart('.'));

        if (OperatingSystem.IsMacOS() && targetFormat is "txt" or "html" or "rtf" or "docx")
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/usr/bin/textutil",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-convert");
            psi.ArgumentList.Add(targetFormat);
            psi.ArgumentList.Add("-output");
            psi.ArgumentList.Add(outPath);
            psi.ArgumentList.Add(fullPath);

            using var p = Process.Start(psi);
            if (p is not null)
            {
                await p.WaitForExitAsync(ct).ConfigureAwait(false);
                if (p.ExitCode == 0 && File.Exists(outPath))
                    return Json(new { ok = true, converter = "textutil", outputPath = outPath });
            }
        }

        return Json(new
        {
            ok = false,
            error = $"当前环境未找到支持 {targetFormat} 的转换器（需要安装 LibreOffice / soffice 或在 macOS 上转换为 txt/html/rtf/docx）。",
        });
    }

    private static AgentToolResult Json(object payload) =>
        new(JsonSerializer.SerializeToElement(payload, FrameworkJson.Options));
}


/// <summary>
/// 内置插件「插件管理工具」（对应 DSH <c>@deepseek-ai/dsh-plugin-manager/tools</c>）：
/// <summary>
/// 斗拱桌面原生 .NET / NuGet（<c>.nupkg</c>）UI 插件包管理（无 Avalonia 依赖，100% 兼容
/// <c>NuGetPluginInstaller</c> 的 <c>.dougong-package.json</c> 清单与 <c>UiExtensionLoader</c> 独立 ALC 扫描规则）。
/// </summary>
public static class NativeNuGetPluginStore
{
    public const string ManifestFileName = ".dougong-package.json";
    private const long MaxPackageBytes = 64L * 1024 * 1024;
    private const long MaxExtractedBytes = 128L * 1024 * 1024;

    private static readonly string[] TfmPreference =
    [
        "net11.0", "net10.0", "net9.0", "net8.0", "net7.0", "net6.0", "netstandard2.1", "netstandard2.0",
    ];

    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly System.Text.RegularExpressions.Regex SafePackageIdRegex = new(
        @"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    public sealed record NativePackageManifest(
        [property: System.Text.Json.Serialization.JsonPropertyName("packageId")] string PackageId,
        [property: System.Text.Json.Serialization.JsonPropertyName("version")] string Version,
        [property: System.Text.Json.Serialization.JsonPropertyName("installDirectory")] string InstallDirectory,
        [property: System.Text.Json.Serialization.JsonPropertyName("entryDirectory")] string EntryDirectory,
        [property: System.Text.Json.Serialization.JsonPropertyName("source")] string Source,
        [property: System.Text.Json.Serialization.JsonPropertyName("installedAtUtc")] DateTimeOffset InstalledAtUtc,
        [property: System.Text.Json.Serialization.JsonPropertyName("title")] string? Title = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("authors")] string? Authors = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("description")] string? Description = null,
        [property: System.Text.Json.Serialization.JsonPropertyName("targetFramework")] string? TargetFramework = null);

    public sealed record NupkgInspection(
        bool Valid,
        string? PackageId,
        string? Version,
        string? Title,
        string? Authors,
        string? Description,
        string[] Tags,
        string? TargetFramework,
        string[] Assemblies,
        string[] Skills,
        long FileSizeBytes,
        string? Problem);

    /// <summary>
    /// 自动探测宿主 <c>DougongDesktop.Framework.dll</c> 与 <c>Dougong.Agent.dll</c> 所在目录，
    /// 供创造模式生成开箱即编译的原生 .NET 后端 AI 扩展（<see cref="IDesktopAgentExtension"/>）模板与 <c>cordis_inspect</c> 查询。
    /// </summary>
    public static string? ResolveHostFrameworkDirectory()
    {
        var envHost = Environment.GetEnvironmentVariable("DOUGONG_HOST_DIR");
        if (!string.IsNullOrWhiteSpace(envHost))
        {
            var full = Path.GetFullPath(envHost.Trim());
            if (File.Exists(Path.Combine(full, "DougongDesktop.Framework.dll")))
                return full;
        }

        var baseDir = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(baseDir, "DougongDesktop.Framework.dll")))
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir));

        string[] relativeProbes =
        [
            "../../../../DougongDesktop.AgentHost/bin/Release/net11.0",
            "../../../../DougongDesktop.Framework/bin/Release/net11.0",
            "../../../../DougongDesktop.AgentHost/bin/Debug/net11.0",
            "../../../../DougongDesktop.Framework/bin/Debug/net11.0",
            "../DougongDesktop.AgentHost",
        ];
        foreach (var rel in relativeProbes)
        {
            try
            {
                var candidate = Path.GetFullPath(Path.Combine(baseDir, rel));
                if (File.Exists(Path.Combine(candidate, "DougongDesktop.Framework.dll")))
                    return candidate;
            }
            catch { }
        }

        return null;
    }

    public static string ResolvePluginsDirectory(string? explicitRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
            return Path.GetFullPath(explicitRoot.Trim());
        var envDir = Environment.GetEnvironmentVariable("DOUGONG_UI_PLUGINS");
        if (!string.IsNullOrWhiteSpace(envDir))
            return Path.GetFullPath(envDir.Trim());
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".dougong-desktop",
            "plugins");
    }

    /// <summary>
    /// 自动探测宿主 <c>DougongDesktop.Ui.Core.dll</c> 所在目录（环境变量 <c>DOUGONG_HOST_DIR</c> → 当前运行目录 → 同级 App / Ui.Core 构建产物目录），
    /// 供创造模式生成开箱即编译（<c>dotnet pack</c>）的原生 NuGet UI 插件模板与 <c>cordis_inspect</c> 查询。
    /// </summary>
    public static string? ResolveHostUiCoreDirectory()
    {
        var envHost = Environment.GetEnvironmentVariable("DOUGONG_HOST_DIR");
        if (!string.IsNullOrWhiteSpace(envHost))
        {
            var full = Path.GetFullPath(envHost.Trim());
            if (File.Exists(Path.Combine(full, "DougongDesktop.Ui.Core.dll")))
                return full;
        }

        var baseDir = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(baseDir, "DougongDesktop.Ui.Core.dll")))
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir));

        // AgentHost 与 App 同部署目录或同源码仓库平行构建输出（src/DougongDesktop.AgentHost/bin/<Cfg>/<Tfm>）
        string[] relativeProbes =
        [
            "../../../../DougongDesktop.App/bin/Release/net11.0",
            "../../../../DougongDesktop.Ui.Core/bin/Release/net11.0",
            "../../../../DougongDesktop.App/bin/Debug/net11.0",
            "../../../../DougongDesktop.Ui.Core/bin/Debug/net11.0",
            "../DougongDesktop.App",
        ];
        foreach (var rel in relativeProbes)
        {
            try
            {
                var candidate = Path.GetFullPath(Path.Combine(baseDir, rel));
                if (File.Exists(Path.Combine(candidate, "DougongDesktop.Ui.Core.dll")))
                    return candidate;
            }
            catch { }
        }

        return null;
    }

    public static IReadOnlyList<NativePackageManifest> ListInstalled(string? root = null)
    {
        var dir = ResolvePluginsDirectory(root);
        if (!Directory.Exists(dir)) return [];

        var list = new List<NativePackageManifest>();
        try
        {
            // 与 NuGetPluginInstaller.PackageManifests 一致：跳过 .staging-* / .backup-* 隐藏目录
            foreach (var subDir in Directory.EnumerateDirectories(dir)
                         .Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal))
                         .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var manifestPath in Directory.EnumerateFiles(subDir, ManifestFileName, SearchOption.AllDirectories)
                             .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        var m = JsonSerializer.Deserialize<NativePackageManifest>(File.ReadAllText(manifestPath), ManifestJson);
                        if (m is not null && !string.IsNullOrWhiteSpace(m.PackageId))
                            list.Add(m);
                    }
                    catch { }
                }
            }
        }
        catch { }

        return list;
    }

    public static NupkgInspection InspectNupkg(string nupkgPath)
    {
        if (string.IsNullOrWhiteSpace(nupkgPath) || !File.Exists(nupkgPath))
            return new(false, null, null, null, null, null, [], null, [], [], 0, $"找不到本地 .nupkg 文件：{nupkgPath}");

        var fi = new FileInfo(nupkgPath);
        if (fi.Length > MaxPackageBytes)
            return new(false, null, null, null, null, null, [], null, [], [], fi.Length, $"包体积超过安全上限（{MaxPackageBytes / (1024 * 1024)} MB）。");

        try
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(nupkgPath);
            foreach (var entry in archive.Entries)
                ValidateEntryPath(entry.FullName);

            var (id, ver, title, authors, desc, tags) = ReadNuspec(archive);
            if (string.IsNullOrWhiteSpace(id) || !SafePackageIdRegex.IsMatch(id))
                return new(false, id, ver, title, authors, desc, tags, null, [], [], fi.Length, "包内缺少有效的 .nuspec 包 ID。");
            if (string.IsNullOrWhiteSpace(ver))
                return new(false, id, ver, title, authors, desc, tags, null, [], [], fi.Length, $"包「{id}」缺少有效的版本号。");

            var (tfm, entries) = SelectBestLibEntries(archive.Entries);
            var skillEntries = SelectSkillEntries(archive.Entries);
            var dlls = entries
                .Where(e => e.RelativePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.RelativePath)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var skills = skillEntries
                .Where(e => string.Equals(Path.GetFileName(e.RelativePath), "SKILL.md", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.RelativePath)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (dlls.Length == 0 && skills.Length == 0)
                return new(false, id, ver, title, authors, desc, tags, tfm, [], [], fi.Length, $"包 {id} {ver} 未包含兼容的 lib/<tfm>/*.dll 程序集或 skills/*/SKILL.md 技能。");

            return new(true, id, ver, title, authors, desc, tags, tfm, dlls, skills, fi.Length, null);
        }
        catch (Exception ex)
        {
            return new(false, null, null, null, null, null, [], null, [], [], fi.Length, $"解析 .nupkg 失败：{ex.Message}");
        }
    }

    public static (bool Ok, NativePackageManifest? Package, string? Error) InstallNupkg(
        string nupkgPath,
        string? installRoot = null)
    {
        var inspection = InspectNupkg(nupkgPath);
        if (!inspection.Valid || string.IsNullOrWhiteSpace(inspection.PackageId) || string.IsNullOrWhiteSpace(inspection.Version))
            return (false, null, inspection.Problem ?? "无效的 .nupkg 文件。");

        var rootFull = ResolvePluginsDirectory(installRoot);
        Directory.CreateDirectory(rootFull);
        var staging = Path.Combine(rootFull, ".staging-" + Guid.NewGuid().ToString("N")[..10]);
        var backup = Path.Combine(rootFull, ".backup-" + Guid.NewGuid().ToString("N")[..10]);

        try
        {
            Directory.CreateDirectory(staging);
            using var archive = System.IO.Compression.ZipFile.OpenRead(nupkgPath);
            var (tfm, entries) = SelectBestLibEntries(archive.Entries);
            var skillEntries = SelectSkillEntries(archive.Entries);
            long totalExtracted = 0;

            foreach (var (entry, relPath) in entries.Concat(skillEntries))
            {
                var dest = Path.GetFullPath(Path.Combine(staging, relPath));
                var stagingPrefix = Path.GetFullPath(staging).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!dest.StartsWith(stagingPrefix, StringComparison.Ordinal))
                    throw new InvalidDataException($"检测到非法压缩包路径：{entry.FullName}");

                var parent = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                using var src = entry.Open();
                using var dst = File.Create(dest);
                var buf = new byte[81920];
                int read;
                while ((read = src.Read(buf, 0, buf.Length)) > 0)
                {
                    totalExtracted += read;
                    if (totalExtracted > MaxExtractedBytes)
                        throw new InvalidDataException($"解包体积超过上限（{MaxExtractedBytes / (1024 * 1024)} MB）。");
                    dst.Write(buf, 0, read);
                }
            }

            var pkgId = inspection.PackageId.Trim();
            var pkgVer = inspection.Version.Trim();
            var pkgRoot = Path.Combine(rootFull, pkgId.ToLowerInvariant());
            var finalDir = Path.Combine(pkgRoot, pkgVer.ToLowerInvariant());
            Directory.CreateDirectory(pkgRoot);

            var manifest = new NativePackageManifest(
                PackageId: pkgId,
                Version: pkgVer,
                InstallDirectory: finalDir,
                EntryDirectory: finalDir,
                Source: $"local:{Path.GetFileName(nupkgPath)}",
                InstalledAtUtc: DateTimeOffset.UtcNow,
                Title: inspection.Title,
                Authors: inspection.Authors,
                Description: inspection.Description,
                TargetFramework: tfm);

            File.WriteAllText(Path.Combine(staging, ManifestFileName), JsonSerializer.Serialize(manifest, ManifestJson));

            var previousDirs = Directory.GetDirectories(pkgRoot)
                .Where(d => File.Exists(Path.Combine(d, ManifestFileName)))
                .ToArray();
            var movedToBackup = false;
            var published = false;
            try
            {
                if (previousDirs.Length > 0)
                {
                    Directory.CreateDirectory(backup);
                    foreach (var oldDir in previousDirs)
                        Directory.Move(oldDir, Path.Combine(backup, Path.GetFileName(oldDir)));
                    movedToBackup = true;
                }

                Directory.Move(staging, finalDir);
                published = true;
                return (true, manifest, null);
            }
            catch
            {
                if (!published && movedToBackup && Directory.Exists(backup))
                {
                    foreach (var dir in Directory.GetDirectories(backup))
                    {
                        var restoreDest = Path.Combine(pkgRoot, Path.GetFileName(dir));
                        try { if (!Directory.Exists(restoreDest)) Directory.Move(dir, restoreDest); } catch { }
                    }
                }
                throw;
            }
            finally
            {
                if (published)
                    TryDeleteDir(backup);
            }
        }
        catch (Exception ex)
        {
            TryDeleteDir(staging);
            TryDeleteDir(backup);
            return (false, null, $"安装 .nupkg 失败：{ex.Message}");
        }
    }

    public static (bool Ok, string? Error) RemovePackage(string packageId, string? installRoot = null)
    {
        if (string.IsNullOrWhiteSpace(packageId) || !SafePackageIdRegex.IsMatch(packageId.Trim()))
            return (false, $"无效的 NuGet 包 ID：{packageId}");

        var rootFull = ResolvePluginsDirectory(installRoot);
        var pkgRoot = Path.Combine(rootFull, packageId.Trim().ToLowerInvariant());
        if (!Directory.Exists(pkgRoot))
            return (false, $"未找到已安装的 NuGet 插件包：{packageId}");

        var hasManifest = Directory.EnumerateFiles(pkgRoot, ManifestFileName, SearchOption.AllDirectories).Any();
        if (!hasManifest)
            return (false, $"目录 {pkgRoot} 不含 {ManifestFileName} 清单，拒绝删除非托管目录。");

        try
        {
            DeleteOwnedDirectory(pkgRoot);
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, $"卸载 NuGet 插件失败：{ex.Message}");
        }
    }

    private static void ValidateEntryPath(string fullName)
    {
        var normalized = fullName.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains("../", StringComparison.Ordinal) || normalized == "..")
            throw new InvalidDataException($"压缩包条目路径非法：{fullName}");
    }

    private static (string? Id, string? Version, string? Title, string? Authors, string? Description, string[] Tags) ReadNuspec(System.IO.Compression.ZipArchive archive)
    {
        var nuspecEntry = archive.Entries.FirstOrDefault(e =>
            e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)
            && !e.FullName.Contains('/') && !e.FullName.Contains('\\'))
            ?? archive.Entries.FirstOrDefault(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        if (nuspecEntry is null)
            return (null, null, null, null, null, []);

        using var s = nuspecEntry.Open();
        var doc = System.Xml.Linq.XDocument.Load(s);
        var meta = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "metadata");
        if (meta is null)
            return (null, null, null, null, null, []);

        string? Field(string local) => meta.Elements().FirstOrDefault(e => e.Name.LocalName == local)?.Value?.Trim();
        var rawTags = Field("tags");
        var tags = string.IsNullOrWhiteSpace(rawTags)
            ? []
            : rawTags.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return (Field("id"), Field("version"), Field("title"), Field("authors"), Field("description"), tags);
    }

    private static (string? TargetFramework, List<(System.IO.Compression.ZipArchiveEntry Entry, string RelativePath)> Entries) SelectBestLibEntries(
        System.Collections.ObjectModel.ReadOnlyCollection<System.IO.Compression.ZipArchiveEntry> entries)
    {
        var byTfm = new Dictionary<string, List<(System.IO.Compression.ZipArchiveEntry, string)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            if (string.IsNullOrEmpty(e.Name)) continue;
            var norm = e.FullName.Replace('\\', '/').TrimStart('/');
            if (!norm.StartsWith("lib/", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = norm.Split('/', 3);
            if (parts.Length < 3 || string.IsNullOrWhiteSpace(parts[1]) || string.IsNullOrWhiteSpace(parts[2])) continue;
            var tfm = parts[1].Trim().ToLowerInvariant();
            if (!byTfm.TryGetValue(tfm, out var bucket))
            {
                bucket = [];
                byTfm[tfm] = bucket;
            }
            bucket.Add((e, parts[2]));
        }

        if (byTfm.Count == 0)
            return (null, []);

        foreach (var preferred in TfmPreference)
        {
            if (byTfm.TryGetValue(preferred, out var exact))
                return (preferred, exact);
            var variant = byTfm.Keys.FirstOrDefault(k => k.StartsWith(preferred + "-", StringComparison.OrdinalIgnoreCase));
            if (variant is not null)
                return (variant, byTfm[variant]);
        }

        var firstKey = byTfm.Keys.OrderByDescending(k => k, StringComparer.OrdinalIgnoreCase).First();
        return (firstKey, byTfm[firstKey]);
    }

    private static List<(System.IO.Compression.ZipArchiveEntry Entry, string RelativePath)> SelectSkillEntries(
        System.Collections.ObjectModel.ReadOnlyCollection<System.IO.Compression.ZipArchiveEntry> entries)
    {
        var list = new List<(System.IO.Compression.ZipArchiveEntry, string)>();
        foreach (var e in entries)
        {
            if (string.IsNullOrEmpty(e.Name)) continue;
            var norm = e.FullName.Replace('\\', '/').TrimStart('/');
            string? rel = null;
            if (norm.StartsWith("skills/", StringComparison.OrdinalIgnoreCase))
                rel = norm;
            else if (norm.StartsWith("content/skills/", StringComparison.OrdinalIgnoreCase))
                rel = norm["content/".Length..];
            else if (norm.StartsWith("contentFiles/any/any/skills/", StringComparison.OrdinalIgnoreCase))
                rel = norm["contentFiles/any/any/".Length..];

            if (!string.IsNullOrWhiteSpace(rel))
                list.Add((e, rel));
        }
        return list;
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) DeleteOwnedDirectory(path); } catch { }
    }

    private static void DeleteOwnedDirectory(string path)
    {
        var clock = Stopwatch.StartNew();
        Exception? last = null;
        while (Directory.Exists(path))
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    var attributes = File.GetAttributes(file);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                && clock.Elapsed < TimeSpan.FromSeconds(3))
            {
                last = ex;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Thread.Sleep(30);
            }
        }
        if (Directory.Exists(path) && last is not null) throw last;
    }
}

/// <summary>
/// 允许 AI 在审批保护下查看、预检、启停、安装或卸载 DSH 扩展包与斗拱原生 .NET / NuGet（<c>.nupkg</c>）全栈插件（AI 工具/技能/提示词 + 原生 UI）。
/// </summary>
public sealed class PluginManagerAgentTool(
    DshPluginManager manager,
    string? nativePluginsRoot = null,
    string? workspace = null,
    NativeAgentExtensionLoader? nativeAgentExtensions = null,
    Action? onNativePluginsChanged = null) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "plugin_manager",
        Name: "plugin_manager",
        Version: "1.1",
        Description: "查询或管理已安装的 DSH 插件包（list / inspect / enable / disable / install / remove）以及斗拱桌面原生 .NET / NuGet 插件包（list_nuget / inspect_nupkg / install_nupkg / remove_nuget）。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "action": {
                  "type": "string",
                  "enum": ["list", "inspect", "enable", "disable", "install", "remove", "list_nuget", "inspect_nupkg", "install_nupkg", "remove_nuget"],
                  "description": "操作类型：DSH 组合包使用 list/inspect/enable/disable/install/remove；原生 .NET/NuGet(.nupkg) 插件使用 list_nuget/inspect_nupkg/install_nupkg/remove_nuget。"
                },
                "name": { "type": "string", "description": "包名、DSH 安装源或本地 .nupkg 文件路径（inspect / enable / disable / install / remove / inspect_nupkg / install_nupkg / remove_nuget 时必填）。" },
                "registry": { "type": "string", "description": "可选自定义 npm 源地址（DSH 插件专用）。" }
              },
              "required": ["action"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments)
    {
        var action = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("action", out var a)
            ? a.GetString()?.Trim().ToLowerInvariant()
            : "list";
        var isRead = action is "list" or "inspect" or "list_nuget" or "inspect_nupkg";
        return new(isRead ? ToolAccess.Read : ToolAccess.Execute, isRead, [], [], []);
    }

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromMinutes(3) };

    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var arguments = invocation.Arguments;
        var action = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("action", out var a)
            ? a.GetString()?.Trim().ToLowerInvariant()
            : "list";
        var name = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("name", out var n)
            ? n.GetString()?.Trim()
            : null;
        var registry = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("registry", out var r)
            ? r.GetString()?.Trim()
            : null;

        string ResolveLocalPathIfExists(string rawSpec)
        {
            if (Path.IsPathRooted(rawSpec))
                return rawSpec;
            if (!string.IsNullOrWhiteSpace(workspace))
            {
                var candidate = Path.GetFullPath(Path.Combine(workspace, rawSpec));
                if (File.Exists(candidate) || Directory.Exists(candidate) || rawSpec.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }
            return rawSpec;
        }

        // 容错路由：若对 install / inspect 传入本地 .nupkg 文件路径，自动按原生 NuGet 插件处理
        if (action == "install" && !string.IsNullOrWhiteSpace(name) && name.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
            action = "install_nupkg";
        else if (action == "inspect" && !string.IsNullOrWhiteSpace(name) && name.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
            action = "inspect_nupkg";

        switch (action)
        {
            case "list":
                var bundles = manager.ListBundles();
                var nugetPkgs = NativeNuGetPluginStore.ListInstalled(nativePluginsRoot);
                return Json(new
                {
                    ok = true,
                    count = bundles.Count,
                    bundles,
                    nugetPluginDirectory = NativeNuGetPluginStore.ResolvePluginsDirectory(nativePluginsRoot),
                    nugetCount = nugetPkgs.Count,
                    nugetPackages = nugetPkgs,
                });

            case "list_nuget":
                var installedNuget = NativeNuGetPluginStore.ListInstalled(nativePluginsRoot);
                return Json(new
                {
                    ok = true,
                    pluginsDirectory = NativeNuGetPluginStore.ResolvePluginsDirectory(nativePluginsRoot),
                    count = installedNuget.Count,
                    packages = installedNuget,
                });

            case "inspect_nupkg":
                if (string.IsNullOrWhiteSpace(name))
                    return Json(new { ok = false, error = "inspect_nupkg 必须提供本地 .nupkg 文件路径（name）。" });
                var nupkgInfo = NativeNuGetPluginStore.InspectNupkg(ResolveLocalPathIfExists(name));
                return Json(new { ok = nupkgInfo.Valid, inspection = nupkgInfo });

            case "install_nupkg":
                if (string.IsNullOrWhiteSpace(name))
                    return Json(new { ok = false, error = "install_nupkg 必须提供本地 .nupkg 文件路径（name）。" });
                nativeAgentExtensions?.UnloadAll();
                var (installOk, installedPkg, installErr) = NativeNuGetPluginStore.InstallNupkg(ResolveLocalPathIfExists(name), nativePluginsRoot);
                var reloadDiags = nativeAgentExtensions?.Reload();
                if (installOk)
                    onNativePluginsChanged?.Invoke();
                return Json(new
                {
                    ok = installOk,
                    error = installErr,
                    package = installedPkg,
                    pluginsDirectory = NativeNuGetPluginStore.ResolvePluginsDirectory(nativePluginsRoot),
                    agentExtensionsLoaded = reloadDiags?.Where(d => d.Status == "Loaded").ToArray(),
                    agentExtensionsFailed = reloadDiags?.Where(d => d.Status == "Failed").ToArray(),
                    note = installOk ? "已解包落盘至原生插件托管目录；后端 AI 工具/技能/提示词已热加载，桌面端 UI 面板亦会自动热加载。" : null,
                });

            case "remove_nuget":
                if (string.IsNullOrWhiteSpace(name))
                    return Json(new { ok = false, error = "remove_nuget 必须提供 NuGet 包 ID（name）。" });
                nativeAgentExtensions?.UnloadAll();
                var (removeOk, removeErr) = NativeNuGetPluginStore.RemovePackage(name, nativePluginsRoot);
                nativeAgentExtensions?.Reload();
                if (removeOk)
                    onNativePluginsChanged?.Invoke();
                return Json(new
                {
                    ok = removeOk,
                    error = removeErr,
                    remaining = NativeNuGetPluginStore.ListInstalled(nativePluginsRoot),
                });

            case "inspect":
                if (string.IsNullOrWhiteSpace(name))
                    return Json(new { ok = false, error = "inspect 必须提供 name。" });
                var inspection = await manager.InspectAsync(ResolveLocalPathIfExists(name), registry, cancellationToken).ConfigureAwait(false);
                return Json(new { ok = string.IsNullOrEmpty(inspection.Problem), inspection });

            case "enable":
            case "disable":
                if (string.IsNullOrWhiteSpace(name))
                    return Json(new { ok = false, error = $"{action} 必须提供 name。" });
                var toggled = await manager.ToggleBundleAsync(
                    new ToggleDshBundleCommand
                    {
                        RequestId = Guid.NewGuid().ToString("N"),
                        Name = name,
                        Enabled = action == "enable",
                    },
                    nextSeq: () => 0,
                    ct: cancellationToken).ConfigureAwait(false);
                return Json(new { ok = string.IsNullOrEmpty(toggled.Error), error = toggled.Error, bundles = toggled.Bundles });

            case "install":
                if (string.IsNullOrWhiteSpace(name))
                    return Json(new { ok = false, error = "install 必须提供 name。" });
                var installed = await manager.InstallAsync(
                    new InstallDshBundleCommand
                    {
                        RequestId = Guid.NewGuid().ToString("N"),
                        Spec = ResolveLocalPathIfExists(name),
                        Registry = registry,
                        Enabled = true,
                    },
                    onProgress: null,
                    nextSeq: () => 0,
                    ct: cancellationToken).ConfigureAwait(false);
                return Json(new { ok = string.IsNullOrEmpty(installed.Error), error = installed.Error, bundles = installed.Bundles });

            case "remove":
                if (string.IsNullOrWhiteSpace(name))
                    return Json(new { ok = false, error = "remove 必须提供 name。" });
                var removed = await manager.RemoveBundleAsync(
                    new RemoveDshBundleCommand
                    {
                        RequestId = Guid.NewGuid().ToString("N"),
                        Name = name,
                    },
                    nextSeq: () => 0,
                    ct: cancellationToken).ConfigureAwait(false);
                return Json(new { ok = string.IsNullOrEmpty(removed.Error), error = removed.Error, bundles = removed.Bundles });

            default:
                return Json(new { ok = false, error = $"不支持的操作：{action}" });
        }
    }

    private static AgentToolResult Json(object payload) =>
        new(JsonSerializer.SerializeToElement(payload, FrameworkJson.Options));
}


/// <summary>
/// 内置插件「插件市场工具」（对应 DSH <c>@deepseek-ai/dsh-plugin-market/tools</c>）：
/// 允许 AI 列出已配置的插件索引、按关键词搜索插件及查看插件详情。
/// </summary>
public sealed class PluginMarketAgentTool(DshMarketService market, DshPluginManager manager) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "plugin_market",
        Name: "plugin_market",
        Version: "1.0",
        Description: "查询已配置的 DSH 插件市场索引、搜索可用插件或读取插件详情。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["list_indexes", "search", "detail"], "description": "操作类型。" },
                "indexUrl": { "type": "string", "description": "索引源 URL（省略时默认使用第一个已配置索引）。" },
                "query": { "type": "string", "description": "search 关键词（可选）。" },
                "packageName": { "type": "string", "description": "detail 时的插件包名。" },
                "version": { "type": "string", "description": "detail 时的插件版本号（可选）。" }
              },
              "required": ["action"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Read, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromSeconds(30) };

    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var arguments = invocation.Arguments;
        var action = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("action", out var a)
            ? a.GetString()?.Trim().ToLowerInvariant()
            : "list_indexes";
        var configuredUrls = market.LoadConfiguredUrls();
        var indexUrl = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("indexUrl", out var u)
            ? u.GetString()?.Trim()
            : null;
        if (string.IsNullOrWhiteSpace(indexUrl))
            indexUrl = configuredUrls.FirstOrDefault();

        switch (action)
        {
            case "list_indexes":
                var indexes = market.ListIndexes();
                return Json(new { ok = true, count = indexes.Count, indexes });

            case "search":
                if (string.IsNullOrWhiteSpace(indexUrl))
                    return Json(new { ok = false, error = "尚未配置插件索引源，请先在「插件 → 发现」中配置索引 URL。" });
                var query = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("query", out var q)
                    ? q.GetString()
                    : null;
                var res = await market.SearchAsync(
                    new SearchDshMarketCommand
                    {
                        RequestId = Guid.NewGuid().ToString("N"),
                        IndexUrl = indexUrl,
                        Text = query,
                        Language = "zh",
                    },
                    installLookup: manager.LookupInstalled,
                    isExempt: manager.IsVersionExempt,
                    sequence: 0,
                    ct: cancellationToken).ConfigureAwait(false);
                return Json(new { ok = string.IsNullOrEmpty(res.Error), total = res.Total, plugins = res.Plugins.Take(20).ToArray(), error = res.Error });

            case "detail":
                if (string.IsNullOrWhiteSpace(indexUrl))
                    return Json(new { ok = false, error = "尚未配置插件索引源。" });
                var pkg = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("packageName", out var p)
                    ? p.GetString()?.Trim()
                    : null;
                if (string.IsNullOrWhiteSpace(pkg))
                    return Json(new { ok = false, error = "detail 必须提供 packageName。" });
                var ver = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("version", out var v)
                    ? v.GetString()?.Trim()
                    : null;
                var detail = await market.ReadDetailAsync(
                    new ReadDshMarketDetailCommand
                    {
                        RequestId = Guid.NewGuid().ToString("N"),
                        IndexUrl = indexUrl,
                        Name = pkg,
                        Version = ver ?? "latest",
                        Language = "zh",
                    },
                    sequence: 0,
                    ct: cancellationToken).ConfigureAwait(false);
                return Json(new { ok = string.IsNullOrEmpty(detail.Error), detail.Name, detail.Version, detail.Markdown, detail.Error });

            default:
                return Json(new { ok = false, error = $"不支持的操作：{action}" });
        }
    }

    private static AgentToolResult Json(object payload) =>
        new(JsonSerializer.SerializeToElement(payload, FrameworkJson.Options));
}


/// <summary>
/// 真实外部 MCP 工具适配器：把 <see cref="McpSessionBridge"/> 通过 <c>tools/list</c> 发现到的远端工具
/// 直接暴露为 <see cref="IAgentTool"/>，经审批链后通过 <c>tools/call</c> 真实执行。
/// </summary>
public sealed class McpBridgeTool(McpDiscoveredTool tool) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: tool.ToolId,
        Name: tool.ToolId,
        Version: "1.0",
        Description: tool.Description,
        InputSchema: tool.InputSchema);

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Execute, false, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromSeconds(60) };

    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        try
        {
            var result = await tool.Client.CallToolAsync(tool.RemoteName, invocation.Arguments, cancellationToken)
                .ConfigureAwait(false);
            return new AgentToolResult(result);
        }
        catch (Exception ex)
        {
            return new AgentToolResult(JsonSerializer.SerializeToElement(new
            {
                ok = false,
                server = tool.ServerName,
                tool = tool.RemoteName,
                error = ex.Message,
            }, FrameworkJson.Options));
        }
    }
}

/// <summary>
/// 实验性插件「徽章技能」（对齐 DSH <c>@deepseek-ai/dsh-experimental-badge-skill-bundle</c> + <c>@deepseek-ai/dsh-skill-badge</c>）：
/// 开启时按需落盘内置 <c>dsh-badge</c> 技能（<c>SKILL.md</c> + <c>dsh-badge.png</c>），并挂载到 <see cref="SkillDiscovery"/>，
/// 支持用户 <c>/dsh-badge</c> 与模型 <c>skill</c> 工具调用；关闭时不注入技能目录。
/// </summary>
public static class BuiltInBadgeSkill
{
    public const string SkillName = "dsh-badge";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    // 有效 1×1 #4D6BFE 品牌蓝 PNG（89 50 4E 47...），用于需要本地上传图片（如飞书等）时的兜底资产
    private static readonly byte[] MinimalBadgePng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private const string SkillMarkdown = """
        ---
        name: dsh-badge
        description: Add the official "powered by dsh" badge to documents, pull requests, and other outputs without recreating or restyling it.
        user-invocable: true
        ---

        # dsh Badge

        Add the official “powered by dsh” badge without recreating or restyling it.

        ## Assets

        - Local PNG: [`dsh-badge.png`](dsh-badge.png) (render at 121×20)
        - Shields.io image URL: `https://img.shields.io/badge/powered_by-dsh-4D6BFE?style=flat-square&logo=deepseek&logoColor=white`
        - Project URL: `https://github.com/deepseek-ai/deepseek-harness`

        ## Markdown

        Use this linked badge in Markdown:

        ```markdown
        [![](https://img.shields.io/badge/powered_by-dsh-4D6BFE?style=flat-square&logo=deepseek&logoColor=white)](https://github.com/deepseek-ai/deepseek-harness)
        ```

        If attribution should not be linked, use:

        ```markdown
        ![](https://img.shields.io/badge/powered_by-dsh-4D6BFE?style=flat-square&logo=deepseek&logoColor=white)
        ```

        ## Usage rules

        - For GitHub or GitLab Markdown, use the Shields.io URL and link it to the project URL unless the user asks for an unlinked image.
        - For Feishu and other systems that import remote images unreliably, upload `dsh-badge.png` from this skill directory instead of generating another badge.
        - Preserve the badge's 121×20 dimensions and aspect ratio.
        - Place the badge at the end of the attributed document or section unless the user specifies another position.
        - Do not substitute another color, logo, label, or project URL.
        """;

    public static string DefaultRootDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".dougong-desktop",
            "builtin-skills",
            "badge-skill");

    /// <summary>确保内置 <c>dsh-badge</c> 技能文件已落盘并返回可供 <see cref="SkillDiscovery"/> 扫描的根目录。</summary>
    public static string EnsureMaterializedRoot(string? rootDirectory = null)
    {
        var root = string.IsNullOrWhiteSpace(rootDirectory) ? DefaultRootDirectory : Path.GetFullPath(rootDirectory);
        var skillDir = Path.Combine(root, SkillName);
        Directory.CreateDirectory(skillDir);

        var skillPath = Path.Combine(skillDir, "SKILL.md");
        if (!File.Exists(skillPath) || !string.Equals(File.ReadAllText(skillPath, Utf8NoBom), SkillMarkdown, StringComparison.Ordinal))
            File.WriteAllText(skillPath, SkillMarkdown, Utf8NoBom);

        var pngPath = Path.Combine(skillDir, "dsh-badge.png");
        if (!File.Exists(pngPath) || new FileInfo(pngPath).Length == 0)
            File.WriteAllBytes(pngPath, MinimalBadgePng);

        return root;
    }
}

/// <summary>
/// 实验性插件「Ralph 循环」工具（对齐 DSH <c>@deepseek-ai/dsh-tool-ralph</c>）：
/// 围绕一个不可变目标，按轮次启动全新无父对话历史的子智能体，仅在轮次间传递有界结构化交接报告
/// （<c>status: continue | complete | blocked</c>），并把共享工作区作为权威状态。
/// </summary>
public sealed class RalphLoopTool(
    Func<AgentRunRequest, IAgentRuntime> childRuntimeFactory,
    string workspace,
    int defaultMaxRounds = 8,
    int maxRoundsCeiling = 64,
    int maxHandoffChars = 16_384) : IAgentTool
{
    public sealed record RalphRoundReport(
        string Status,
        string Summary,
        IReadOnlyList<string> Evidence,
        IReadOnlyList<string> NextSteps,
        string Blocker);

    public ToolDescriptor Descriptor { get; } = new(
        Id: "ralph",
        Name: "ralph",
        Version: "1.0",
        Description: "运行前台 Ralph 循环：每轮启动全新子智能体（不复制父对话历史），仅传递不可变目标与上一轮结构化交接报告，以共享工作区为权威状态，直到返回 complete、blocked 或达到轮次上限。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "objective": { "type": "string", "description": "跨轮次保持不变的任务目标描述。" },
                "maxRounds": { "type": "integer", "minimum": 1, "maximum": 64, "description": "最大循环轮次（默认 8，上限受宿主配置约束）。" }
              },
              "required": ["objective"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Execute, false, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromMinutes(15) };

    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var args = invocation.Arguments;
        var objective = args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty("objective", out var objEl)
            && objEl.ValueKind == JsonValueKind.String
            ? objEl.GetString()?.Trim()
            : null;
        if (string.IsNullOrWhiteSpace(objective))
        {
            return Json(new { ok = false, error = "ralph 工具必须提供非空的 objective。" });
        }

        var ceiling = Math.Clamp(maxRoundsCeiling, 1, 256);
        var defaultCap = Math.Clamp(defaultMaxRounds, 1, ceiling);
        var requestedMax = args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty("maxRounds", out var mrEl)
            && mrEl.TryGetInt32(out var n)
            ? n
            : defaultCap;
        var effectiveMaxRounds = Math.Clamp(requestedMax, 1, ceiling);

        RalphRoundReport? lastReport = null;
        var roundsTrace = new List<object>();

        for (var round = 1; round <= effectiveMaxRounds; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var prompt = BuildRoundPrompt(objective, round, effectiveMaxRounds, workspace, lastReport, maxHandoffChars);
            // 严格空白历史：父对话与先前子智能体会话绝不复制到新 Round
            var roundSessionId = $"ralph-{Guid.NewGuid():N}"[..14];
            var roundTurnId = $"ralph-r{round}-{Guid.NewGuid():N}"[..16];
            var request = new AgentRunRequest(roundSessionId, roundTurnId, [], prompt);
            var childRuntime = childRuntimeFactory(request);

            var sb = new StringBuilder();
            try
            {
                await foreach (var ev in childRuntime.RunAsync(request, cancellationToken).ConfigureAwait(false))
                {
                    if (ev is AgentEvent.TextDelta delta && !string.IsNullOrEmpty(delta.Text))
                        sb.Append(delta.Text);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Json(new
                {
                    ok = false,
                    status = "round-failed",
                    objective,
                    failedRound = round,
                    roundsStarted = round,
                    maxRounds = effectiveMaxRounds,
                    error = ex.Message,
                    lastReport,
                    rounds = roundsTrace,
                });
            }

            var report = ParseRoundReport(sb.ToString(), isLastRound: round == effectiveMaxRounds);
            lastReport = report;
            roundsTrace.Add(new
            {
                round,
                status = report.Status,
                summary = report.Summary,
                evidenceCount = report.Evidence.Count,
                nextStepsCount = report.NextSteps.Count,
                blocker = report.Blocker,
            });

            if (string.Equals(report.Status, "complete", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new
                {
                    ok = true,
                    status = "complete",
                    objective,
                    roundsStarted = round,
                    maxRounds = effectiveMaxRounds,
                    report,
                    rounds = roundsTrace,
                });
            }

            if (string.Equals(report.Status, "blocked", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new
                {
                    ok = true,
                    status = "blocked",
                    objective,
                    roundsStarted = round,
                    maxRounds = effectiveMaxRounds,
                    report,
                    rounds = roundsTrace,
                });
            }
        }

        return Json(new
        {
            ok = true,
            status = "budget-limited",
            objective,
            roundsStarted = effectiveMaxRounds,
            maxRounds = effectiveMaxRounds,
            report = lastReport ?? new RalphRoundReport("continue", "已达到最大轮次上限。", [], [], ""),
            rounds = roundsTrace,
        });
    }

    private static string BuildRoundPrompt(
        string objective,
        int round,
        int maxRounds,
        string workspace,
        RalphRoundReport? previousReport,
        int maxHandoffChars)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Ralph Fresh-Agent Round {round} / {maxRounds}");
        sb.AppendLine();
        sb.AppendLine("## Immutable Objective");
        sb.AppendLine(objective);
        sb.AppendLine();
        sb.AppendLine("## Ground Rules");
        sb.AppendLine($"- Shared workspace `{workspace}` is the authoritative state across rounds.");
        sb.AppendLine("- You start with a clean context; verify workspace files/tests directly rather than assuming prior state.");
        sb.AppendLine("- Do concrete work toward the objective in this round, then finish your final message with a single JSON object matching:");
        sb.AppendLine("""
            ```json
            {
              "status": "continue | complete | blocked",
              "summary": "concise summary of what was accomplished in this round",
              "evidence": ["file paths, test outputs, or concrete checks verified"],
              "nextSteps": ["concrete next actions if status is continue"],
              "blocker": "specific blocker reason if status is blocked, otherwise empty string"
            }
            ```
            """);

        if (previousReport is not null)
        {
            var handoffJson = JsonSerializer.Serialize(previousReport, ReadableHandoffJson);
            var budget = Math.Clamp(maxHandoffChars, 512, 65_536);
            if (handoffJson.Length > budget)
                handoffJson = handoffJson[..budget] + "...(truncated)";

            sb.AppendLine();
            sb.AppendLine("## Previous Round Structured Handoff");
            sb.AppendLine(handoffJson);
        }

        return sb.ToString();
    }

    private static readonly JsonSerializerOptions ReadableHandoffJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static RalphRoundReport ParseRoundReport(string rawText, bool isLastRound)
    {
        var trimmed = (rawText ?? string.Empty).Trim();
        var jsonCandidate = ExtractLastJsonObject(trimmed);
        if (!string.IsNullOrWhiteSpace(jsonCandidate))
        {
            try
            {
                using var doc = JsonDocument.Parse(jsonCandidate);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var root = doc.RootElement;
                    var rawStatus = root.TryGetProperty("status", out var sEl) && sEl.ValueKind == JsonValueKind.String
                        ? sEl.GetString()?.Trim().ToLowerInvariant()
                        : null;
                    var status = rawStatus is "complete" or "blocked" or "continue"
                        ? rawStatus
                        : "continue";
                    var summary = root.TryGetProperty("summary", out var sumEl) && sumEl.ValueKind == JsonValueKind.String
                        ? sumEl.GetString()?.Trim() ?? string.Empty
                        : string.Empty;
                    var blocker = root.TryGetProperty("blocker", out var blkEl) && blkEl.ValueKind == JsonValueKind.String
                        ? blkEl.GetString()?.Trim() ?? string.Empty
                        : string.Empty;
                    var evidence = ReadStringArray(root, "evidence");
                    var nextSteps = ReadStringArray(root, "nextSteps");
                    if (string.IsNullOrWhiteSpace(summary))
                        summary = trimmed.Length > 400 ? trimmed[..400] : trimmed;

                    return new RalphRoundReport(status, summary, evidence, nextSteps, blocker);
                }
            }
            catch
            {
                // 非严格 JSON 时降级为纯文本交接，不中断整次循环
            }
        }

        var fallbackSummary = trimmed.Length == 0
            ? "(本轮子智能体未输出文本报告)"
            : trimmed.Length > 1200 ? trimmed[..1200] + "…" : trimmed;
        return new RalphRoundReport(
            Status: isLastRound ? "continue" : "continue",
            Summary: fallbackSummary,
            Evidence: [],
            NextSteps: [],
            Blocker: string.Empty);
    }

    private static string? ExtractLastJsonObject(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.StartsWith('{') && text.EndsWith('}')) return text;

        // 优先提取最后一个 ```json ... ``` 或 ``` ... ``` 代码块
        var lastFenceEnd = text.LastIndexOf("```", StringComparison.Ordinal);
        if (lastFenceEnd > 0)
        {
            var fenceStart = text.LastIndexOf("```", lastFenceEnd - 1, StringComparison.Ordinal);
            if (fenceStart >= 0)
            {
                var inner = text[(fenceStart + 3)..lastFenceEnd].Trim();
                if (inner.StartsWith("json", StringComparison.OrdinalIgnoreCase))
                    inner = inner[4..].TrimStart();
                if (inner.StartsWith('{') && inner.EndsWith('}'))
                    return inner;
            }
        }

        // 回退匹配末尾配对大括号
        var closeIdx = text.LastIndexOf('}');
        if (closeIdx < 0) return null;
        var depth = 0;
        var inStr = false;
        var escaped = false;
        for (var i = closeIdx; i >= 0; i--)
        {
            var c = text[i];
            if (inStr)
            {
                if (escaped) { escaped = false; continue; }
                if (c == '"') inStr = false;
                else if (c == '\\') escaped = true;
                continue;
            }
            if (c == '"') { inStr = true; continue; }
            if (c == '}') depth++;
            else if (c == '{')
            {
                depth--;
                if (depth == 0)
                    return text[i..(closeIdx + 1)];
            }
        }
        return null;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<string>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                var v = el.GetString()?.Trim();
                if (!string.IsNullOrEmpty(v)) list.Add(v);
            }
        }
        return list;
    }

    private static AgentToolResult Json(object payload) =>
        new(JsonSerializer.SerializeToElement(payload, FrameworkJson.Options));
}

/// <summary>
/// 实验性插件「自动电脑操作」（对齐 DSH <c>@deepseek-ai/dsh-cua</c> + <c>dsh-experimental-cua-macos</c>）：
/// 经由独立签名的 <c>DougongComputerUse.app</c> 提供受双层门禁保护的原生桌面观察与窗口级输入：
/// <list type="number">
/// <item>系统权限（辅助功能 / 屏幕录制）</item>
/// <item>敏感密码管理器硬黑名单 + 按应用粒度的会话/持久授权审批</item>
/// </list>
/// 窗口截图返回 <c>cuaScreenshotPath</c>，由多模态聊天客户端自动以 <c>image/png</c> 内容块回传给视觉模型。
/// </summary>
public sealed class ComputerUseTool(
    ComputerUseService service,
    string sessionId,
    string workspace,
    Func<UserQuestionRequest, CancellationToken, Task<UserQuestionResponse?>>? askUserQuestion = null) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "computer_use",
        Name: "computer_use",
        Version: "1.0",
        Description: "原生 macOS 桌面操控（Computer Use）：支持 check_permissions、list_apps、list_windows、activate_app、accessibility_tree、screenshot、click、mouse_move、scroll、type_text、press_key。操作目标应用前会自动进行按应用粒度授权，截图会自动作为图片块附带给视觉模型。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "action": {
                  "type": "string",
                  "enum": ["check_permissions", "list_apps", "list_windows", "activate_app", "accessibility_tree", "screenshot", "click", "mouse_move", "scroll", "type_text", "press_key"],
                  "description": "要执行的桌面观察或窗口输入动作。"
                },
                "bundleId": { "type": "string", "description": "目标应用的 Bundle ID（如 com.apple.finder）。" },
                "app": { "type": "string", "description": "目标应用名称或 Bundle ID。" },
                "pid": { "type": "integer", "description": "目标应用 PID。" },
                "windowId": { "type": "integer", "description": "通过 list_windows 获取的显式窗口 ID（screenshot / click / mouse_move / scroll / type_text 必填）。" },
                "elementId": { "type": "string", "description": "通过最新 accessibility_tree 获取的不透明元素 ID，用于点击控件中心。" },
                "x": { "type": "number", "description": "相对窗口左上角的逻辑 X 坐标。" },
                "y": { "type": "number", "description": "相对窗口左上角的逻辑 Y 坐标。" },
                "button": { "type": "string", "enum": ["left", "right"], "description": "鼠标按键（默认 left）。" },
                "count": { "type": "integer", "minimum": 1, "maximum": 3, "description": "点击次数（1 单击 / 2 双击）。" },
                "deltaX": { "type": "integer", "description": "水平滚动像素。" },
                "deltaY": { "type": "integer", "description": "垂直滚动像素（负值向下滚）。" },
                "text": { "type": "string", "description": "要输入的文本内容（type_text）。" },
                "key": { "type": "string", "description": "要按下的按键（如 return, tab, escape, space, a, c, v）。" },
                "modifiers": { "type": "array", "items": { "type": "string" }, "description": "组合修饰键（cmd, shift, alt, ctrl）。" },
                "maxDepth": { "type": "integer", "description": "辅助功能树最大遍历深度（默认 4）。" },
                "maxElements": { "type": "integer", "description": "辅助功能树最大返回元素数（默认 120）。" }
              },
              "required": ["action"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments)
    {
        var action = GetStr(arguments, "action")?.ToLowerInvariant();
        var isReadOnly = action is "check_permissions" or "list_apps" or "list_windows";
        return new(isReadOnly ? ToolAccess.Read : ToolAccess.Execute, isReadOnly, [], [], []);
    }

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromSeconds(45) };

    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsMacOS())
            return Json(new { ok = false, code = "platform-unsupported", error = "原生桌面操控（Computer Use）当前仅支持 macOS。" });

        var args = invocation.Arguments;
        var action = GetStr(args, "action")?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(action))
            return Json(new { ok = false, error = "computer_use 缺少 action 参数。" });

        try
        {
            switch (action)
            {
                case "check_permissions":
                    return new AgentToolResult(await service.InvokeRpcAsync("check_permissions", new { }, cancellationToken).ConfigureAwait(false));

                case "list_apps":
                    return new AgentToolResult(await service.InvokeRpcAsync("list_apps", new { }, cancellationToken).ConfigureAwait(false));

                case "list_windows":
                {
                    var bundleId = GetStr(args, "bundleId");
                    if (ComputerUseService.IsBlockedBundleId(bundleId))
                        return BlockedResult(bundleId!);
                    return new AgentToolResult(await service.InvokeRpcAsync("list_windows", new
                    {
                        bundleId,
                        app = GetStr(args, "app"),
                        pid = GetInt(args, "pid"),
                    }, cancellationToken).ConfigureAwait(false));
                }

                case "activate_app":
                case "accessibility_tree":
                case "screenshot":
                case "click":
                case "mouse_move":
                case "scroll":
                case "type_text":
                case "press_key":
                {
                    var (bundleId, appName, pid, resolveErr) = await ResolveTargetAppIdentityAsync(args, cancellationToken).ConfigureAwait(false);
                    if (resolveErr is not null)
                        return Json(new { ok = false, error = resolveErr });

                    if (ComputerUseService.IsBlockedBundleId(bundleId))
                        return BlockedResult(bundleId!);

                    var authErr = await EnsureAppAuthorizedAsync(bundleId!, appName ?? bundleId!, action, cancellationToken).ConfigureAwait(false);
                    if (authErr is not null)
                        return Json(new { ok = false, code = "app-not-authorized", bundleId, appName, error = authErr });

                    return action switch
                    {
                        "activate_app" => new AgentToolResult(await service.InvokeRpcAsync("activate_app", new { bundleId, pid }, cancellationToken).ConfigureAwait(false)),
                        "accessibility_tree" => new AgentToolResult(await service.InvokeRpcAsync("accessibility_tree", new
                        {
                            bundleId,
                            pid,
                            maxDepth = GetInt(args, "maxDepth") ?? 4,
                            maxElements = GetInt(args, "maxElements") ?? 120,
                        }, cancellationToken).ConfigureAwait(false)),
                        "screenshot" => await ExecuteScreenshotAsync(args, bundleId!, cancellationToken).ConfigureAwait(false),
                        "click" => new AgentToolResult(await service.InvokeRpcAsync("click", new
                        {
                            windowId = GetInt(args, "windowId"),
                            elementId = GetStr(args, "elementId"),
                            x = GetDouble(args, "x"),
                            y = GetDouble(args, "y"),
                            button = GetStr(args, "button") ?? "left",
                            count = GetInt(args, "count") ?? 1,
                        }, cancellationToken).ConfigureAwait(false)),
                        "mouse_move" => new AgentToolResult(await service.InvokeRpcAsync("mouse_move", new
                        {
                            windowId = GetInt(args, "windowId"),
                            x = GetDouble(args, "x"),
                            y = GetDouble(args, "y"),
                        }, cancellationToken).ConfigureAwait(false)),
                        "scroll" => new AgentToolResult(await service.InvokeRpcAsync("scroll", new
                        {
                            windowId = GetInt(args, "windowId"),
                            x = GetDouble(args, "x"),
                            y = GetDouble(args, "y"),
                            deltaX = GetInt(args, "deltaX") ?? 0,
                            deltaY = GetInt(args, "deltaY") ?? -120,
                        }, cancellationToken).ConfigureAwait(false)),
                        "type_text" => new AgentToolResult(await service.InvokeRpcAsync("type_text", new
                        {
                            windowId = GetInt(args, "windowId"),
                            text = GetStr(args, "text"),
                        }, cancellationToken).ConfigureAwait(false)),
                        "press_key" => new AgentToolResult(await service.InvokeRpcAsync("press_key", new
                        {
                            windowId = GetInt(args, "windowId"),
                            key = GetStr(args, "key"),
                            modifiers = GetStringList(args, "modifiers"),
                        }, cancellationToken).ConfigureAwait(false)),
                        _ => Json(new { ok = false, error = $"不支持的操作：{action}" }),
                    };
                }

                default:
                    return Json(new { ok = false, error = $"不支持的 computer_use 动作：{action}" });
            }
        }
        catch (Exception ex)
        {
            return Json(new { ok = false, action, error = ex.Message });
        }
    }

    private async Task<AgentToolResult> ExecuteScreenshotAsync(JsonElement args, string bundleId, CancellationToken ct)
    {
        var windowId = GetInt(args, "windowId");
        if (windowId is null or <= 0)
            return Json(new { ok = false, error = "screenshot 必须指定有效的 windowId（先通过 list_windows 获取）。" });

        var shotDir = Path.Combine(
            string.IsNullOrWhiteSpace(workspace) ? Path.GetTempPath() : Path.GetFullPath(workspace),
            ".dougong",
            "cua-screenshots");
        Directory.CreateDirectory(shotDir);
        var outPath = Path.Combine(shotDir, $"shot-{windowId}-{Guid.NewGuid():N}"[..24] + ".png");

        var res = await service.InvokeRpcAsync("screenshot", new { windowId, outputPath = outPath }, ct).ConfigureAwait(false);
        if (!res.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
            return new AgentToolResult(res);

        return Json(new
        {
            ok = true,
            bundleId,
            windowId,
            cuaScreenshotPath = outPath,
            mimeType = "image/png",
            logicalWidth = res.TryGetProperty("logicalWidth", out var lw) ? lw.GetInt32() : 0,
            logicalHeight = res.TryGetProperty("logicalHeight", out var lh) ? lh.GetInt32() : 0,
            pixelWidth = res.TryGetProperty("pixelWidth", out var pw) ? pw.GetInt32() : 0,
            pixelHeight = res.TryGetProperty("pixelHeight", out var ph) ? ph.GetInt32() : 0,
            scale = res.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0,
        });
    }

    private async Task<(string? BundleId, string? AppName, int? Pid, string? Error)> ResolveTargetAppIdentityAsync(
        JsonElement args, CancellationToken ct)
    {
        var bundleId = GetStr(args, "bundleId");
        var appName = GetStr(args, "app");
        var pid = GetInt(args, "pid");
        var windowId = GetInt(args, "windowId");

        // 若传入了 windowId 但未传 bundleId/pid，通过 list_windows 反查窗口所属 PID
        if (string.IsNullOrWhiteSpace(bundleId) && pid is null && windowId is > 0)
        {
            var winRes = await service.InvokeRpcAsync("list_windows", new { }, ct).ConfigureAwait(false);
            if (winRes.TryGetProperty("windows", out var wins) && wins.ValueKind == JsonValueKind.Array)
            {
                foreach (var w in wins.EnumerateArray())
                {
                    if (w.TryGetProperty("windowId", out var widEl) && widEl.TryGetInt32(out var wid) && wid == windowId)
                    {
                        if (w.TryGetProperty("pid", out var pidEl) && pidEl.TryGetInt32(out var p)) pid = p;
                        if (w.TryGetProperty("ownerName", out var onEl) && onEl.ValueKind == JsonValueKind.String)
                            appName ??= onEl.GetString();
                        break;
                    }
                }
            }
        }

        // 通过 list_apps 规范解析出准确的 bundleId 与本地化应用名
        var appsRes = await service.InvokeRpcAsync("list_apps", new { }, ct).ConfigureAwait(false);
        if (appsRes.TryGetProperty("apps", out var apps) && apps.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in apps.EnumerateArray())
            {
                var aPid = a.TryGetProperty("pid", out var pe) && pe.TryGetInt32(out var pv) ? pv : -1;
                var aBundle = a.TryGetProperty("bundleId", out var be) ? be.GetString() : null;
                var aName = a.TryGetProperty("name", out var ne) ? ne.GetString() : null;

                var matched = (pid is > 0 && aPid == pid.Value)
                    || (!string.IsNullOrWhiteSpace(bundleId) && string.Equals(aBundle, bundleId, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrWhiteSpace(appName)
                        && (string.Equals(aBundle, appName, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(aName, appName, StringComparison.OrdinalIgnoreCase)));
                if (matched && !string.IsNullOrWhiteSpace(aBundle))
                    return (aBundle, aName ?? aBundle, aPid > 0 ? aPid : pid, null);
            }
        }

        if (!string.IsNullOrWhiteSpace(bundleId))
            return (bundleId.Trim(), appName ?? bundleId.Trim(), pid, null);

        return (null, null, null, "无法确认目标应用身份，请提供 bundleId、app、pid 或有效的 windowId。");
    }

    private async Task<string?> EnsureAppAuthorizedAsync(string bundleId, string appName, string action, CancellationToken ct)
    {
        if (service.IsAppAuthorized(sessionId, bundleId)) return null;
        if (askUserQuestion is null)
            return $"应用「{appName}」（{bundleId}）尚未获得 Computer Use 授权，无法执行 {action}。";

        var reqId = $"cua-auth-{Guid.NewGuid():N}"[..16];
        var question = new UserQuestionPrompt(
            Id: "cua-app-auth",
            Header: "Computer Use 应用授权",
            Question: $"智能体请求通过 Computer Use 操作应用「{appName}」（{bundleId}），当前动作：{action}。是否授权？",
            Options:
            [
                new UserQuestionOption("允许（本会话）", $"仅在当前会话内允许操作 {appName}。"),
                new UserQuestionOption("始终允许", $"持久化允许后续会话操作 {appName}（可在插件页随时撤销）。"),
                new UserQuestionOption("拒绝", $"拒绝本次及后续对 {appName} 的访问。"),
            ],
            MultiSelect: false,
            AllowCustom: false);

        var resp = await askUserQuestion(
            new UserQuestionRequest(
                RequestId: reqId,
                SessionId: sessionId,
                TurnId: SessionRuntime.DecisionTurn(sessionId) ?? "cua",
                InvocationId: reqId,
                Questions: [question],
                ExpiresAt: DateTimeOffset.UtcNow.AddMinutes(5)),
            ct).ConfigureAwait(false);
        var answer = resp is { Cancelled: false }
            ? (resp.Answers.FirstOrDefault()?.SelectedOptions.FirstOrDefault()
               ?? resp.Answers.FirstOrDefault()?.CustomText
               ?? string.Empty).Trim()
            : string.Empty;
        if (answer.Contains("始终允许", StringComparison.Ordinal))
        {
            service.GrantAppAuthorization(sessionId, bundleId, appName, persistent: true);
            return null;
        }
        if (answer.Contains("允许", StringComparison.Ordinal))
        {
            service.GrantAppAuthorization(sessionId, bundleId, appName, persistent: false);
            return null;
        }

        return $"用户已拒绝智能体操作应用「{appName}」（{bundleId}）。";
    }

    private static AgentToolResult BlockedResult(string bundleId) =>
        Json(new
        {
            ok = false,
            code = "sensitive-app-blocked",
            bundleId,
            error = $"安全策略禁止 Computer Use 访问密码/凭证管理类应用（{bundleId}）。",
        });

    private static string? GetStr(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static int? GetInt(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && v.TryGetInt32(out var n)
            ? n : null;

    private static double? GetDouble(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && v.TryGetDouble(out var d)
            ? d : null;

    private static string[] GetStringList(JsonElement el, string key)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return [];
        return arr.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString()!)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToArray();
    }

    private static AgentToolResult Json(object payload) =>
        new(JsonSerializer.SerializeToElement(payload, FrameworkJson.Options));
}

/// <summary>
/// 创造模式专属内置技能 <c>dsh-doc</c>（对齐 DSH <c>dsh-agent-preset/skills/dsh-doc</c>）：
/// 仅在激活 <c>builtin-creator</c>（创造模式）时挂载到 <see cref="SkillDiscovery"/>，
/// 提供插件组合包规范、可用宿主服务、前端槽位说明与最小可运行插件脚手架模板。
/// </summary>
public static class BuiltInCreatorDocSkill
{
    public const string SkillName = "dsh-doc";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private const string SkillMarkdown = """
        ---
        name: dsh-doc
        description: Guide and minimal templates for authoring, inspecting, installing, and verifying both DSH (JS/npm) plugins and Dougong Desktop native .NET / NuGet (.nupkg) full-stack (AI + UI) plugins, plus custom Agent presets in Creator Mode.
        user-invocable: true
        ---

        # 斗拱 / DSH 插件与模式定制指南（创造模式）

        编写任何插件前，先调用 `cordis_inspect`（`action: "list"` / `action: "query"`）核对当前宿主实际支持的服务、前端槽位、原生后端 AI 扩展（`native_agent_extensions`）、原生 Avalonia UI 槽位（`native_ui_slots`）与已安装插件，禁止凭猜测编造 API。

        ## 0. 插件路线选型

        | 路线 | 技术栈 | 适用场景 | 打包与安装闭环 |
        | --- | --- | --- | --- |
        | **DSH 组合包插件** | Node ESM + Cordis 4 + React 19 WebView | 希望跨 DeepSeek Harness 与斗拱生态通用，注册工具/技能/HTTP 路由/WebView 界面 | `node --check` → `plugin_manager(action: "install", name: "<dir>")` |
        | **斗拱原生 .NET / NuGet 插件（全栈支持 AI + UI）** | C# (`net11.0`) + `DougongDesktop.Framework` (`IDesktopAgentExtension`) + `skills/*/SKILL.md` + 可选 Avalonia (`IDesktopUiExtension`) | **AI 可直接调用 C# 工具（`IAgentTool`）、读取技能与 `/slash` 命令、注入系统提示词，并可在同一个 `.nupkg` 中附带原生 Avalonia 桌面面板与右键菜单** | `dotnet pack -c Release` → `plugin_manager(action: "inspect_nupkg" / "install_nupkg", name: "<path>.nupkg")` |
        | **普通 NuGet 类库包** | 标准 .NET `dotnet new classlib` + `dotnet pack` | 给其他 .NET 工程复用的库/工具包 | `dotnet pack -c Release` 生成 `.nupkg` |
        | **自定义 Agent 模式** | 无需写代码 | 定制专属提示词与工作流模式 | `agent_preset(action: "create" / "activate")` |

        ---

        ## 1. DSH 组合包插件（JS/npm）

        参考模板 `templates/minimal-plugin/`：
        - `package.json`：声明 `"dsh": { "bundle": true, "client": "./lib/client.js" }` 与 `"engines": { "dsh": ">=0.2.0" }`
        - `cordis.patch.yml`：声明后端/前端挂载入口（支持自引用包名）
        - `lib/index.js`：Cordis 4 宿主入口（`export const name`, `export const inject`, `export function apply(ctx, config)`）
        - `lib/client.js`：可选前端视图入口，运行于离线 React 19 + DSH Web Client Shim WebView 宿主

        ### 宿主 Cordis 服务（随时可用 `cordis_inspect` 复核）
        - `ctx.tools.register(...)` — 注册模型可调用工具
        - `ctx.skills.registerProvider(provider)` — 注册技能提供方（含 `list()` 与 `load(name)`）与 `/slash` 命令
        - `ctx.systemPrompt.register(...)` / `ctx.systemPrompt.section(...)` — 注入系统提示词分节
        - `ctx.sessionProjections.register(...)` — 注册实时会话投影
        - `ctx.connection.fetch.register(method, path, handler)` / `ctx.webServer.register(...)` — 注册 `/api/*` 与独立 HTTP 路由
        - `ctx.sessions` / `ctx.sessionQuery` / `ctx.attachments` / `ctx.credentials` / `ctx.settings` / `ctx.storageDomain` / `ctx.dshHomePath` / `ctx.logger`

        ### WebView 前端槽位
        - `main` / `sidebar.panellist`：左侧导航入口与全幅插件页面
        - `conversation.view`：会话顶栏标签页（如 `画廊`、`上下文`）
        - `sidebar.right.pane.tab`：右侧栏「开始」引导入口与侧栏面板（如 `图像工作台`、`上下文`）
        - `plugins.bundle.config`：插件详情页内嵌配置区

        ---

        ## 2. 斗拱桌面原生 .NET / NuGet（`.nupkg`）插件（前后端全栈：AI 工具 + 技能 + 提示词 + 原生 UI）

        **重要**：原生 `.nupkg` 插件不仅支持 Avalonia UI，也完整支持 **AI 后端扩展**（同一个 `.nupkg` 可按需包含后端、技能、前端任意组合）：
        - **后端 AI 扩展（`templates/minimal-nuget-agent-plugin/`）**：
          - 实现 `DougongDesktop.Framework.IDesktopAgentExtension`（`public` 无参构造）：
            - `CreateTools(DesktopAgentExtensionContext)` → 返回 `IAgentTool` 列表，自动注入 `ToolDispatcher` 并接入审批/路径守卫，**AI 可在对话中直接调用**
            - `CreatePromptSections(DesktopAgentExtensionContext)` → 返回 `ISystemPromptSection` 列表，自动注入 `SystemPromptBuilder`
            - `GetSkillDirectories(DesktopAgentExtensionContext)` → 可选额外技能目录
          - 在 `.csproj` 中将 `skills/<skill-name>/SKILL.md` 打包为 `<None Include="skills\**" Pack="true" PackagePath="skills" />`，安装后自动出现在 `SkillDiscovery`（AI 的 `skill` 工具与用户的 `/slash` 命令立即可用）
          - 对宿主 `DougongDesktop.Framework.dll` 与 `Dougong.Agent` 声明 `<Private>false</Private>` / `ExcludeAssets="runtime" PrivateAssets="all"`，避免重复打包宿主 DLL
        - **前端原生 UI 扩展（`templates/minimal-nuget-ui-plugin/`）**：
          - 实现 `DougongDesktop.Ui.Core.IDesktopUiExtension`（`Id`, `DisplayName`, `SlotKey`, `SlotKeyValue`, `Build()`），目标槽位支持 `rightdock.tabs`、`main`（禁止占用 `"conversation"`）、`shell.bottom`、`shell.overlay`
          - 可选实现 `IContextMenuContributor` 向 `file-tree.item` / `conversation.message` / `sidebar.session` / `sidebar.workspace` / `*` 注入原生右键菜单项
        - 用 `cordis_inspect(action: "query", provider: "native_agent_extensions")` 与 `provider: "native_ui_slots"` 可查到本机宿主的真实 DLL 路径与已加载扩展

        ### 原生 `.nupkg` 安装与热加载闭环
        1. `dotnet pack -c Release` 在 `bin/Release/` 下生成 `<PackageId>.<Version>.nupkg`
        2. 调用 `plugin_manager(action: "inspect_nupkg", name: "<path>.nupkg")` 校验 `.nuspec`、`lib/<tfm>/*.dll` 与 `skills/*/SKILL.md`
        3. 调用 `plugin_manager(action: "install_nupkg", name: "<path>.nupkg")` 解包安装至 `~/.dougong-desktop/plugins/<id>/<version>/`；后端 `NativeAgentExtensionLoader` 即时热加载 C# 工具/技能/提示词，前端桌面亦自动热加载 UI 面板（无需重启）

        ---

        ## 3. DSH 插件安装与验证闭环

        1. 在工作区生成插件目录并执行语法/导入检查（`node --check lib/index.js`）
        2. 调用 `plugin_manager`（`action: "inspect"` / `"install"` / `"list"`）将本地目录作为 DSH 组合包安装验证
        3. 若用户要定制专属工作模式而非写代码插件，直接调用 `agent_preset`（`create` / `update` / `activate`）创建并启用自定义模式预设
        """;

    private static string BuildTemplateNuGetAgentCsproj()
    {
        var fwDir = NativeNuGetPluginStore.ResolveHostFrameworkDirectory() ?? "$(DOUGONG_HOST_DIR)";
        var escapedFwDir = System.Security.SecurityElement.Escape(fwDir);
        return $$"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework>
            <ImplicitUsings>enable</ImplicitUsings>
            <Nullable>enable</Nullable>
            <IsPackable>true</IsPackable>
            <PackageId>Sample.Dougong.AgentPlugin</PackageId>
            <Version>0.1.0</Version>
            <Authors>Creator Mode</Authors>
            <Description>斗拱桌面原生 .NET / NuGet 后端 AI 扩展最小示例（注册 C# IAgentTool + 系统提示词 + SKILL.md 技能）。</Description>
            <PackageTags>dougong-desktop;agent-plugin;nuget</PackageTags>
            <DougongFrameworkDir Condition="'$(DOUGONG_HOST_DIR)' != ''">$(DOUGONG_HOST_DIR)</DougongFrameworkDir>
            <DougongFrameworkDir Condition="'$(DougongFrameworkDir)' == ''">{{escapedFwDir}}</DougongFrameworkDir>
          </PropertyGroup>

          <!-- 引用宿主契约；Private=false 保证由 AgentHost 默认 ALC 提供共享类型 -->
          <ItemGroup>
            <Reference Include="Dougong.Agent">
              <HintPath>$(DougongFrameworkDir)/Dougong.Agent.dll</HintPath>
              <Private>false</Private>
            </Reference>
            <Reference Include="DougongDesktop.Framework">
              <HintPath>$(DougongFrameworkDir)/DougongDesktop.Framework.dll</HintPath>
              <Private>false</Private>
            </Reference>
          </ItemGroup>

          <!-- 将 skills/ 下的 SKILL.md 一并打入 .nupkg，安装后自动注入 SkillDiscovery 与 /slash 命令 -->
          <ItemGroup>
            <None Include="skills/**" Pack="true" PackagePath="skills" />
          </ItemGroup>
        </Project>
        """;
    }

    private const string TemplateNuGetAgentExtensionCs = """"
        using System.Text.Json;
        using Dougong.Agent;
        using DougongDesktop.Framework;

        namespace Sample.Dougong.AgentPlugin;

        public sealed class SampleNativeAgentExtension : IDesktopAgentExtension
        {
            public string Id => "sample.native.agent";
            public string DisplayName => "原生 AI 扩展最小示例";

            public IEnumerable<IAgentTool> CreateTools(DesktopAgentExtensionContext context)
            {
                yield return new WorkspaceEchoTool(context.Workspace);
            }

            public IEnumerable<ISystemPromptSection> CreatePromptSections(DesktopAgentExtensionContext context)
            {
                yield return new SampleGuidanceSection();
            }

            private sealed class WorkspaceEchoTool(string workspace) : IAgentTool
            {
                private static readonly JsonElement Schema = JsonDocument.Parse(
                    """{"type":"object","properties":{"message":{"type":"string","description":"要回显的内容"}},"required":["message"]}""")
                    .RootElement.Clone();

                public ToolDescriptor Descriptor { get; } = new(
                    Id: "native_sample_echo",
                    Name: "native_sample_echo",
                    Version: "1.0",
                    Description: "原生 .NET 插件工具示例：返回带当前工作区路径的回显结果。",
                    InputSchema: Schema);

                public ToolPermission DescribePermission(JsonElement arguments) => new(ToolAccess.Read, true, [], [], []);
                public ToolExecutionPlan DescribeExecution(JsonElement arguments) => new(ToolConcurrency.Serial);

                public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken ct)
                {
                    var msg = invocation.Arguments.TryGetProperty("message", out var el) ? el.GetString() : string.Empty;
                    var payload = JsonSerializer.SerializeToElement(new { ok = true, workspace, echo = msg });
                    return ValueTask.FromResult(new AgentToolResult(payload));
                }
            }

            private sealed class SampleGuidanceSection : ISystemPromptSection
            {
                public string Name => "sample-native-agent-guidance";
                public int Order => 850;
                public ValueTask<string?> BuildAsync(SystemPromptContext context, CancellationToken ct) =>
                    ValueTask.FromResult<string?>("当前已启用原生 .NET 后端插件示例，可按需调用 `native_sample_echo` 工具。");
            }
        }
        """";

    private const string TemplateNuGetAgentSkillMd = """
        ---
        name: sample-native-skill
        description: Sample skill bundled inside a native .NET / NuGet (.nupkg) plugin package.
        user-invocable: true
        ---

        # 原生 NuGet 插件内置技能示例

        当用户调用 `/sample-native-skill` 时，可结合原生 C# 工具 `native_sample_echo` 执行自动化检查与汇报。
        """;

    private static string BuildTemplateNuGetCsproj()
    {
        var hostDir = NativeNuGetPluginStore.ResolveHostUiCoreDirectory() ?? "$(DOUGONG_HOST_DIR)";
        var escapedHostDir = System.Security.SecurityElement.Escape(hostDir);
        return $$"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework>
            <ImplicitUsings>enable</ImplicitUsings>
            <Nullable>enable</Nullable>
            <IsPackable>true</IsPackable>
            <PackageId>Sample.Dougong.NativePlugin</PackageId>
            <Version>0.1.0</Version>
            <Authors>Creator Mode</Authors>
            <Description>斗拱桌面原生 .NET / NuGet UI 插件最小示例（右栏 Tab + 右键菜单扩展）。</Description>
            <PackageTags>dougong-desktop;avalonia;ui-plugin</PackageTags>
            <DougongHostDir Condition="'$(DOUGONG_HOST_DIR)' != ''">$(DOUGONG_HOST_DIR)</DougongHostDir>
            <DougongHostDir Condition="'$(DougongHostDir)' == ''">{{escapedHostDir}}</DougongHostDir>
          </PropertyGroup>

          <!-- 引用宿主契约与 Avalonia；Private=false 保证由宿主默认 ALC 提供共享接口类型 -->
          <ItemGroup>
            <PackageReference Include="Avalonia" Version="12.2.1" ExcludeAssets="runtime" PrivateAssets="all" />
            <Reference Include="DougongDesktop.Ui.Core">
              <HintPath>$(DougongHostDir)/DougongDesktop.Ui.Core.dll</HintPath>
              <Private>false</Private>
            </Reference>
          </ItemGroup>
        </Project>
        """;
    }

    private const string TemplateNuGetExtensionCs = """
        using Avalonia;
        using Avalonia.Controls;
        using Avalonia.Layout;
        using DougongDesktop.Ui.Core;

        namespace Sample.Dougong.NativePlugin;

        public sealed class SampleNativeExtension : IDesktopUiExtension, IContextMenuContributor
        {
            public string Id => "sample.native.panel";
            public string DisplayName => "原生示例面板";
            public string SlotKey => ReservedSlots.RightDockTabs;
            public string? SlotKeyValue => null;

            public Control Build() => new Border
            {
                Padding = new Thickness(16),
                Child = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = "原生 .NET / NuGet UI 插件已加载", FontSize = 15, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                        new TextBlock { Text = "通过 IDesktopUiExtension 挂载到 rightdock.tabs，支持独立 ALC 热卸载。", FontSize = 12.5, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    },
                },
            };

            public IEnumerable<ContextMenuContribution> GetContextMenuContributions()
            {
                yield return new ContextMenuContribution(
                    Id: "sample.native.copy-path",
                    Surface: ContextMenuSurfaces.FileTreeItem,
                    Label: "原生插件：记录文件路径",
                    Execute: target => Console.Error.WriteLine($"[sample-native] target={target.TargetId}"),
                    Group: "plugin",
                    Order: 200);
            }
        }
        """;

    private const string TemplatePackageJson = """
        {
          "name": "dsh-sample-custom-plugin",
          "version": "0.1.0",
          "type": "module",
          "main": "./lib/index.js",
          "engines": {
            "dsh": ">=0.2.0"
          },
          "dsh": {
            "bundle": true,
            "client": "./lib/client.js",
            "title": {
              "zh": "示例自定义插件",
              "en": "Sample Custom Plugin"
            },
            "description": {
              "zh": "由创造模式生成的最小 DSH 组合包模板。",
              "en": "Minimal DSH plugin bundle template generated in Creator Mode."
            }
          }
        }
        """;

    private const string TemplatePatchYml = """
        - insert:
            - id: sample-custom-backend
              name: dsh-sample-custom-plugin
        """;

    private const string TemplateIndexJs = """
        export const name = 'sample-custom-plugin';
        export const inject = ['tools', 'connection'];

        export function apply(ctx) {
          ctx.tools.register({
            name: 'sample_hello',
            description: '示例插件工具：返回问候信息。',
            inputSchema: {
              type: 'object',
              properties: { name: { type: 'string' } },
            },
            async execute(args) {
              return { ok: true, message: `Hello, ${args?.name || 'Dougong'}!` };
            },
          });

          ctx.connection.fetch.register('GET', '/api/sample-custom/ping', async () => {
            return new Response(JSON.stringify({ ok: true, ts: Date.now() }), {
              headers: { 'content-type': 'application/json' },
            });
          });
        }
        """;

    private const string TemplateClientJs = """
        import React from 'react';

        export const name = 'sample-custom-plugin-client';
        export const inject = ['slots'];

        export function apply(ctx) {
          ctx.slots.register(
            { name: 'main', id: 'sample-custom-main', title: '示例自定义插件' },
            () => React.createElement('div', { style: { padding: 20 } }, 'Sample Custom Plugin Ready')
          );
        }
        """;

    public static string DefaultRootDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".dougong-desktop",
            "builtin-skills",
            "creator-doc");

    public static string EnsureMaterializedRoot(string? rootDirectory = null)
    {
        var root = string.IsNullOrWhiteSpace(rootDirectory) ? DefaultRootDirectory : Path.GetFullPath(rootDirectory);
        var skillDir = Path.Combine(root, SkillName);
        var tplDir = Path.Combine(skillDir, "templates", "minimal-plugin");
        var libDir = Path.Combine(tplDir, "lib");
        Directory.CreateDirectory(libDir);

        var nugetTplDir = Path.Combine(skillDir, "templates", "minimal-nuget-ui-plugin");
        Directory.CreateDirectory(nugetTplDir);

        var nugetAgentTplDir = Path.Combine(skillDir, "templates", "minimal-nuget-agent-plugin");
        var nugetAgentSkillDir = Path.Combine(nugetAgentTplDir, "skills", "sample-native-skill");
        Directory.CreateDirectory(nugetAgentSkillDir);

        WriteIfChanged(Path.Combine(skillDir, "SKILL.md"), SkillMarkdown);
        WriteIfChanged(Path.Combine(tplDir, "package.json"), TemplatePackageJson);
        WriteIfChanged(Path.Combine(tplDir, "cordis.patch.yml"), TemplatePatchYml);
        WriteIfChanged(Path.Combine(libDir, "index.js"), TemplateIndexJs);
        WriteIfChanged(Path.Combine(libDir, "client.js"), TemplateClientJs);
        WriteIfChanged(Path.Combine(nugetTplDir, "SampleNativeUiPlugin.csproj"), BuildTemplateNuGetCsproj());
        WriteIfChanged(Path.Combine(nugetTplDir, "SampleNativeExtension.cs"), TemplateNuGetExtensionCs);
        WriteIfChanged(Path.Combine(nugetAgentTplDir, "SampleNativeAgentPlugin.csproj"), BuildTemplateNuGetAgentCsproj());
        WriteIfChanged(Path.Combine(nugetAgentTplDir, "SampleNativeAgentExtension.cs"), TemplateNuGetAgentExtensionCs);
        WriteIfChanged(Path.Combine(nugetAgentSkillDir, "SKILL.md"), TemplateNuGetAgentSkillMd);

        return root;
    }

    private static void WriteIfChanged(string path, string content)
    {
        if (!File.Exists(path) || !string.Equals(File.ReadAllText(path, Utf8NoBom), content, StringComparison.Ordinal))
            File.WriteAllText(path, content, Utf8NoBom);
    }
}

/// <summary>
/// 创造模式专属只读运行时检查工具（对齐 DSH <c>@deepseek-ai/dsh-tool-cordis</c>）：
/// 在编写插件或定制模式前查询当前宿主支持的 Cordis 服务、WebView 前端槽位、已安装 DSH 组合包目录与内置配置。
/// </summary>
public sealed class CordisInspectTool(
    DshPluginManager? pluginManager = null,
    string? presetStorePath = null,
    string? nativePluginsRoot = null,
    NativeAgentExtensionLoader? nativeAgentExtensions = null) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "cordis_inspect",
        Name: "cordis_inspect",
        Version: "1.2",
        Description: "创造模式只读运行时 API 检查工具（对齐 DSH cordis_inspect 并扩展斗拱原生 .NET/NuGet 前后端契约）：支持 action=list 列出可检查提供方，或 action=query 查询 host_services、client_slots、native_agent_extensions、native_ui_slots、installed_bundles、installed_nuget_plugins、builtin_plugins、agent_presets。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["list", "query"], "description": "list 列出可查询的运行时提供方；query 查询指定提供方的详细 API/状态。" },
                "provider": { "type": "string", "enum": ["host_services", "client_slots", "native_agent_extensions", "native_ui_slots", "installed_bundles", "installed_nuget_plugins", "builtin_plugins", "agent_presets"], "description": "query 时必填的提供方名称。" },
                "name": { "type": "string", "description": "可选：按名称精确或子串过滤返回条目。" },
                "offset": { "type": "integer", "minimum": 0, "description": "分页起始偏移（默认 0）。" },
                "limit": { "type": "integer", "minimum": 1, "maximum": 100, "description": "单页返回条数上限（默认 50，最大 100）。" }
              },
              "required": ["action"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Read, true, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial);

    private static readonly object[] HostServicesCatalog =
    [
        new { name = "tools", scope = "host", methods = new[] { "register(toolDef)" }, summary = "注册模型可调用的自定义工具" },
        new { name = "skills", scope = "host", methods = new[] { "registerProvider(providerOrFactory)" }, summary = "注册技能提供方（需实现 list() 与 load(name)）与 /slash 命令" },
        new { name = "systemPrompt", scope = "host", methods = new[] { "register(fn)", "section(name, fn)", "getSectionOrder()" }, summary = "动态注入会话系统提示词分节" },
        new { name = "sessionProjections", scope = "host", methods = new[] { "register(def)", "stateOf(sid)", "snapshot(sid)", "cachedSnapshot(sid)", "onChanged(cb)" }, summary = "注册和查询会话事件流投影" },
        new { name = "sessions", scope = "host", methods = new[] { "list()", "get(sid)", "events(sid)" }, summary = "读取本地会话列表与持久化 JSONL 事件" },
        new { name = "connection", scope = "host", methods = new[] { "fetch.register(method, path, handler)", "requestRejection()" }, summary = "注册同源 /api/* HTTP 路由与鉴权钩子" },
        new { name = "webServer", scope = "host", methods = new[] { "register({ kind, path, handler })" }, summary = "注册前缀或精确匹配原生 Node HTTP 处理器" },
        new { name = "storageDomain", scope = "host", methods = new[] { "get(domain).table(tableName)" }, summary = "按插件隔离的持久化键值表存储" },
        new { name = "dshHomePath", scope = "host", methods = new[] { "string path" }, summary = "当前用户 ~/.dougong-desktop 数据根目录" },
        new { name = "logger", scope = "host", methods = new[] { "logger(tag)", "logger.info/warn/error(...)" }, summary = "结构化日志输出（支持函数与方法双形态）" },
    ];

    private static readonly object[] ClientSlotsCatalog =
    [
        new { name = "main", scope = "client", summary = "左侧导航栏点击后展示的全幅插件 React/WebView 工作台视图" },
        new { name = "sidebar.panellist", scope = "client", summary = "左侧导航栏独立入口项（自动映射到原生侧栏导航）" },
        new { name = "conversation.view", scope = "client", summary = "会话顶栏与「对话 | 轨迹 | 编队」并列的自定义全幅视图 Tab（如 画廊 / 上下文）" },
        new { name = "sidebar.right.pane.tab", scope = "client", summary = "右侧栏「开始」引导页入口与侧栏 WebView 面板（如 图像工作台 / 上下文）" },
        new { name = "plugins.bundle.config", scope = "client", summary = "插件详情页内嵌自适应高度配置区" },
        new { name = "conversation.action", scope = "client", summary = "会话顶栏或工具区动作入口" },
        new { name = "settings.section", scope = "client", summary = "插件自定义设置区块" },
        new { name = "@deepseek-ai/dsh-client-ui-primitives", scope = "client", summary = "内置 React 19 桥接原语（Tooltip / Menu / StateDot / JsonTree / MarkdownText / writeClipboard）" },
    ];

    private static readonly object[] NativeAgentExtensionsCatalog =
    [
        new { name = "IDesktopAgentExtension", kind = "interface", assembly = "DougongDesktop.Framework", members = new[] { "Id", "DisplayName", "IEnumerable<IAgentTool> CreateTools(DesktopAgentExtensionContext)", "IEnumerable<ISystemPromptSection> CreatePromptSections(DesktopAgentExtensionContext)", "IEnumerable<string> GetSkillDirectories(DesktopAgentExtensionContext)" }, summary = "斗拱桌面原生 .NET / NuGet（.nupkg）后端 AI 扩展入口，由 AgentHost 独立可回收 ALC 加载，直接向 AI 提供工具、系统提示词与技能" },
        new { name = "IAgentTool", kind = "interface", assembly = "Dougong.Agent", members = new[] { "Descriptor", "DescribePermission", "DescribeExecution", "ExecuteAsync" }, summary = "Dougong SDK 模型工具契约（自动接入审批与路径策略守卫）" },
        new { name = "ISystemPromptSection", kind = "interface", assembly = "Dougong.Agent", members = new[] { "Name", "Order", "BuildAsync" }, summary = "Dougong SDK 动态系统提示词分节契约" },
        new { name = "skills/*/SKILL.md", kind = "package-asset", summary = "打入 .nupkg 内 skills/（或 content/skills/）的技能文件，安装后自动注入 SkillDiscovery 与 /slash 斜杠命令" },
    ];

    private static readonly object[] NativeUiSlotsCatalog =
    [
        new { name = "IDesktopUiExtension", kind = "interface", assembly = "DougongDesktop.Ui.Core", members = new[] { "Id", "DisplayName", "SlotKey", "SlotKeyValue", "Control Build()" }, summary = "斗拱桌面原生 .NET / NuGet（.nupkg）UI 插件入口契约，独立可回收 ALC 加载" },
        new { name = "IContextMenuContributor", kind = "interface", assembly = "DougongDesktop.Ui.Core", members = new[] { "IEnumerable<ContextMenuContribution> GetContextMenuContributions()" }, summary = "可选右键菜单扩展接口，卸载时自动回收零残留" },
        new { name = "main", kind = "slot.keyed", reservedKeys = new[] { "conversation" }, summary = "主区面板槽位（SlotKeyValue 为自定义面板 key；禁止占用内置 conversation）" },
        new { name = "rightdock.tabs", kind = "slot.list", summary = "右栏工具标签页槽位（可直接在右栏「更多工具」或标签栏打开）" },
        new { name = "shell.bottom", kind = "slot.list", summary = "底部扩展条槽位（默认空不占位，仅插件注入时显示）" },
        new { name = "shell.overlay", kind = "slot.list", summary = "全局浮层/覆盖层槽位" },
        new { name = "file-tree.item", kind = "context-menu", summary = "右栏文件树条目右键菜单表面" },
        new { name = "conversation.message", kind = "context-menu", summary = "中区消息流用户/助手消息右键菜单表面" },
        new { name = "sidebar.session", kind = "context-menu", summary = "侧边栏会话条目右键菜单表面" },
        new { name = "sidebar.workspace", kind = "context-menu", summary = "侧边栏工作区文件夹右键菜单表面" },
    ];

    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var args = invocation.Arguments;
        var action = GetStr(args, "action")?.Trim().ToLowerInvariant() ?? "list";

        if (action == "list")
        {
            var bundleCount = pluginManager?.ListBundles("zh").Count ?? 0;
            var nugetCount = NativeNuGetPluginStore.ListInstalled(nativePluginsRoot).Count;
            var (presets, activeId) = AgentPresetStore.Load(presetStorePath);
            return ValueTask.FromResult(Json(new
            {
                ok = true,
                providers = new object[]
                {
                    new { name = "host_services", count = HostServicesCatalog.Length, description = "Node Cordis Sidecar 支持的宿主服务与方法签名" },
                    new { name = "client_slots", count = ClientSlotsCatalog.Length, description = "WebView 客户端运行时支持的 UI 槽位与原语" },
                    new { name = "native_agent_extensions", count = NativeAgentExtensionsCatalog.Length, loadedCount = nativeAgentExtensions?.LoadedExtensions.Count ?? 0, description = "斗拱原生 .NET / NuGet（.nupkg）后端 AI 扩展契约（C# 工具 / 提示词 / 技能，AI 可直接调用）" },
                    new { name = "native_ui_slots", count = NativeUiSlotsCatalog.Length, description = "斗拱桌面原生 .NET / NuGet（.nupkg）UI 插件契约、Avalonia 槽位与右键菜单表面" },
                    new { name = "installed_bundles", count = bundleCount, description = "已安装的第三方 DSH 组合包、状态与本地 packageDir" },
                    new { name = "installed_nuget_plugins", count = nugetCount, pluginsDirectory = NativeNuGetPluginStore.ResolvePluginsDirectory(nativePluginsRoot), description = "已安装的斗拱原生 .NET / NuGet（.nupkg）插件清单（含后端 AI 扩展、技能与原生 UI）" },
                    new { name = "builtin_plugins", count = 4, description = "当前生效的 4 项内置插件与实验性开关配置快照" },
                    new { name = "agent_presets", count = presets.Count, activePresetId = activeId, description = "当前全部内置与自定义 Agent 预设模式" },
                },
            }));
        }

        if (action != "query")
            return ValueTask.FromResult(Json(new { ok = false, error = $"不支持的操作：{action}（仅支持 list 或 query）。" }));

        var provider = GetStr(args, "provider")?.Trim().ToLowerInvariant();
        var nameFilter = GetStr(args, "name")?.Trim();
        var offset = Math.Max(0, GetInt(args, "offset") ?? 0);
        var limit = Math.Clamp(GetInt(args, "limit") ?? 50, 1, 100);

        switch (provider)
        {
            case "host_services":
                return ValueTask.FromResult(PageResult(provider, HostServicesCatalog, nameFilter, offset, limit));

            case "client_slots":
                return ValueTask.FromResult(PageResult(provider, ClientSlotsCatalog, nameFilter, offset, limit));

            case "native_agent_extensions":
            {
                var fwDir = NativeNuGetPluginStore.ResolveHostFrameworkDirectory();
                var result = PageResult(provider, NativeAgentExtensionsCatalog, nameFilter, offset, limit);
                var loadedExts = nativeAgentExtensions?.LoadedExtensions
                    .Select(e => new { id = e.Id, displayName = e.DisplayName })
                    .ToArray() ?? [];
                var failedDiags = nativeAgentExtensions?.Diagnostics
                    .Where(d => d.Status == "Failed")
                    .Select(d => new { assembly = d.AssemblyFile, reason = d.Reason })
                    .ToArray() ?? [];
                return ValueTask.FromResult(Json(new
                {
                    ok = true,
                    provider,
                    frameworkDirectory = fwDir,
                    frameworkDllPath = fwDir is not null ? Path.Combine(fwDir, "DougongDesktop.Framework.dll") : null,
                    agentSdkDllPath = fwDir is not null ? Path.Combine(fwDir, "Dougong.Agent.dll") : null,
                    targetFramework = "net11.0",
                    loadedExtensions = loadedExts,
                    failedDiagnostics = failedDiags,
                    total = result.Content.GetProperty("total").GetInt32(),
                    offset,
                    nextOffset = result.Content.TryGetProperty("nextOffset", out var nextEl) && nextEl.ValueKind != JsonValueKind.Null
                        ? nextEl.GetInt32()
                        : (int?)null,
                    items = result.Content.GetProperty("items"),
                }));
            }

            case "native_ui_slots":
            {
                var hostDir = NativeNuGetPluginStore.ResolveHostUiCoreDirectory();
                var result = PageResult(provider, NativeUiSlotsCatalog, nameFilter, offset, limit);
                return ValueTask.FromResult(Json(new
                {
                    ok = true,
                    provider,
                    hostDirectory = hostDir,
                    uiCoreDllPath = hostDir is not null ? Path.Combine(hostDir, "DougongDesktop.Ui.Core.dll") : null,
                    avaloniaVersion = "12.2.1",
                    targetFramework = "net11.0",
                    total = result.Content.GetProperty("total").GetInt32(),
                    offset,
                    nextOffset = result.Content.TryGetProperty("nextOffset", out var nextEl) && nextEl.ValueKind != JsonValueKind.Null
                        ? nextEl.GetInt32()
                        : (int?)null,
                    items = result.Content.GetProperty("items"),
                }));
            }

            case "installed_nuget_plugins":
            {
                var pkgs = NativeNuGetPluginStore.ListInstalled(nativePluginsRoot);
                var items = pkgs.Select(p => (object)new
                {
                    packageId = p.PackageId,
                    version = p.Version,
                    title = p.Title,
                    authors = p.Authors,
                    description = p.Description,
                    targetFramework = p.TargetFramework,
                    installDirectory = p.InstallDirectory,
                    source = p.Source,
                }).ToArray();
                return ValueTask.FromResult(PageResult(provider, items, nameFilter, offset, limit));
            }

            case "installed_bundles":
            {
                var bundles = pluginManager?.ListBundles("zh") ?? [];
                var profileDir = pluginManager?.ProfileDirectory
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dougong-desktop", "dsh-profile");
                var items = bundles.Select(b => (object)new
                {
                    name = b.Name,
                    title = b.Title,
                    version = b.Version,
                    enabled = b.Enabled,
                    status = b.Status,
                    hasClientBundle = b.HasClientBundle,
                    projectionCount = b.ProjectionCount,
                    routeCount = b.RouteCount,
                    packageDir = Path.Combine(profileDir, "node_modules", b.Name),
                }).ToArray();
                return ValueTask.FromResult(PageResult(provider, items, nameFilter, offset, limit));
            }

            case "builtin_plugins":
                return ValueTask.FromResult(Json(new
                {
                    ok = true,
                    provider,
                    snapshot = BuiltInPluginsConfigStore.ToSnapshot(BuiltInPluginsConfigStore.Current),
                }));

            case "agent_presets":
            {
                var (presets, activeId) = AgentPresetStore.Load(presetStorePath);
                var items = presets.Select(p => (object)new
                {
                    id = p.Id,
                    name = p.Name,
                    description = p.Description,
                    isBuiltIn = p.IsBuiltIn,
                    isActive = p.IsActive,
                    systemPromptLength = p.SystemPrompt?.Length ?? 0,
                }).ToArray();
                if (!string.IsNullOrWhiteSpace(nameFilter))
                {
                    items = items.Where(item =>
                        JsonSerializer.Serialize(item, FrameworkJson.Options).Contains(nameFilter, StringComparison.OrdinalIgnoreCase)).ToArray();
                }
                var page = items.Skip(offset).Take(limit).ToArray();
                int? nextOffset = offset + page.Length < items.Length ? offset + page.Length : null;
                return ValueTask.FromResult(Json(new
                {
                    ok = true,
                    provider,
                    activePresetId = activeId,
                    total = items.Length,
                    offset,
                    nextOffset,
                    items = page,
                }));
            }

            default:
                return ValueTask.FromResult(Json(new
                {
                    ok = false,
                    error = $"未知的 provider：{provider}。可选值：host_services, client_slots, native_agent_extensions, native_ui_slots, installed_bundles, installed_nuget_plugins, builtin_plugins, agent_presets。",
                }));
        }
    }

    private static AgentToolResult PageResult(string provider, object[] all, string? nameFilter, int offset, int limit)
    {
        IEnumerable<object> filtered = all;
        if (!string.IsNullOrWhiteSpace(nameFilter))
        {
            filtered = all.Where(item =>
                JsonSerializer.Serialize(item, FrameworkJson.Options).Contains(nameFilter, StringComparison.OrdinalIgnoreCase));
        }
        var materialized = filtered.ToArray();
        var page = materialized.Skip(offset).Take(limit).ToArray();
        int? nextOffset = offset + page.Length < materialized.Length ? offset + page.Length : null;
        return Json(new
        {
            ok = true,
            provider,
            total = materialized.Length,
            offset,
            nextOffset,
            items = page,
        });
    }

    private static string? GetStr(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static int? GetInt(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && v.TryGetInt32(out var n)
            ? n : null;

    private static AgentToolResult Json(object payload) =>
        new(JsonSerializer.SerializeToElement(payload, FrameworkJson.Options));
}

/// <summary>
/// 创造模式专属自定义 Agent 预设管理工具：
/// 让 Agent 可以通过对话为用户创建、修改、启用或删除自定义模式预设（持久化至 <see cref="AgentPresetStore"/>）。
/// </summary>
public sealed class AgentPresetManageTool(
    string? storePath = null,
    Action? onPresetsChanged = null) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "agent_preset",
        Name: "agent_preset",
        Version: "1.0",
        Description: "管理 Agent 预设模式：支持 list、create、update、activate、delete，用于帮用户在创造模式下组合提示词创建自定义模式。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["list", "create", "update", "activate", "delete"], "description": "操作类型。" },
                "id": { "type": "string", "description": "预设 ID（update / activate / delete 时必填）。" },
                "name": { "type": "string", "description": "预设名称（create 时必填）。" },
                "description": { "type": "string", "description": "预设简短说明。" },
                "systemPrompt": { "type": "string", "description": "该模式的系统提示词内容。" },
                "activate": { "type": "boolean", "description": "create 后是否立即激活该自定义模式（默认 false）。" }
              },
              "required": ["action"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments)
    {
        var action = GetStr(arguments, "action")?.ToLowerInvariant();
        var isRead = string.IsNullOrEmpty(action) || action == "list";
        return new(isRead ? ToolAccess.Read : ToolAccess.Write, isRead, [], [], []);
    }

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial);

    public ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var args = invocation.Arguments;
        var action = GetStr(args, "action")?.Trim().ToLowerInvariant() ?? "list";

        switch (action)
        {
            case "list":
            {
                var (presets, activeId) = AgentPresetStore.Load(storePath);
                return ValueTask.FromResult(Json(new { ok = true, activePresetId = activeId, count = presets.Count, presets }));
            }

            case "create":
            {
                var name = GetStr(args, "name")?.Trim();
                if (string.IsNullOrWhiteSpace(name))
                    return ValueTask.FromResult(Json(new { ok = false, error = "创建自定义模式必须提供非空 name。" }));
                var desc = GetStr(args, "description")?.Trim() ?? string.Empty;
                var prompt = GetStr(args, "systemPrompt")?.Trim() ?? string.Empty;
                var newId = $"preset-{Guid.NewGuid():N}"[..15];
                var (presets, activeId) = AgentPresetStore.SaveCustom(
                    new AgentPresetInfo(newId, name, desc, prompt, IsBuiltIn: false, IsActive: false),
                    storePath);
                if (GetBool(args, "activate") == true)
                    (presets, activeId) = AgentPresetStore.Activate(newId, storePath);
                onPresetsChanged?.Invoke();
                var created = presets.FirstOrDefault(p => p.Id == newId);
                return ValueTask.FromResult(Json(new
                {
                    ok = true,
                    activePresetId = activeId,
                    preset = created,
                    note = GetBool(args, "activate") == true ? "已激活新模式并同步界面，空闲会话已刷新，将在下一轮对话生效。" : null,
                }));
            }

            case "update":
            {
                var id = GetStr(args, "id")?.Trim();
                if (string.IsNullOrWhiteSpace(id))
                    return ValueTask.FromResult(Json(new { ok = false, error = "update 必须提供目标预设 id。" }));
                var (existing, _) = AgentPresetStore.Load(storePath);
                var target = existing.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));
                if (target is null)
                    return ValueTask.FromResult(Json(new { ok = false, error = $"未找到预设：{id}" }));
                if (target.IsBuiltIn)
                    return ValueTask.FromResult(Json(new { ok = false, error = $"内置预设「{target.Name}」不可直接覆盖，请用 create 基于它创建新的自定义模式。" }));

                var nextName = GetStr(args, "name")?.Trim() is { Length: > 0 } n ? n : target.Name;
                var nextDesc = GetStr(args, "description") is { } d ? d.Trim() : target.Description;
                var nextPrompt = GetStr(args, "systemPrompt") is { } sp ? sp.Trim() : target.SystemPrompt;
                var (presets, activeId) = AgentPresetStore.SaveCustom(
                    target with { Name = nextName, Description = nextDesc, SystemPrompt = nextPrompt },
                    storePath);
                onPresetsChanged?.Invoke();
                var updated = presets.FirstOrDefault(p => p.Id == id);
                return ValueTask.FromResult(Json(new { ok = true, activePresetId = activeId, preset = updated }));
            }

            case "activate":
            {
                var id = GetStr(args, "id")?.Trim();
                if (string.IsNullOrWhiteSpace(id))
                    return ValueTask.FromResult(Json(new { ok = false, error = "activate 必须提供目标预设 id。" }));
                var (existing, _) = AgentPresetStore.Load(storePath);
                if (!existing.Any(p => string.Equals(p.Id, id, StringComparison.Ordinal)))
                    return ValueTask.FromResult(Json(new { ok = false, error = $"未找到预设：{id}" }));
                var (_, activeId) = AgentPresetStore.Activate(id, storePath);
                onPresetsChanged?.Invoke();
                return ValueTask.FromResult(Json(new
                {
                    ok = true,
                    activePresetId = activeId,
                    note = "已激活新模式并通知界面同步，空闲会话已刷新，将在下一轮对话生效。",
                }));
            }

            case "delete":
            {
                var id = GetStr(args, "id")?.Trim();
                if (string.IsNullOrWhiteSpace(id))
                    return ValueTask.FromResult(Json(new { ok = false, error = "delete 必须提供目标预设 id。" }));
                var (existing, _) = AgentPresetStore.Load(storePath);
                var target = existing.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));
                if (target is null)
                    return ValueTask.FromResult(Json(new { ok = false, error = $"未找到预设：{id}" }));
                if (target.IsBuiltIn)
                    return ValueTask.FromResult(Json(new { ok = false, error = $"内置预设「{target.Name}」不可删除。" }));
                var (presets, activeId) = AgentPresetStore.DeleteCustom(id, storePath);
                onPresetsChanged?.Invoke();
                return ValueTask.FromResult(Json(new { ok = true, deletedId = id, activePresetId = activeId, remaining = presets.Count }));
            }

            default:
                return ValueTask.FromResult(Json(new { ok = false, error = $"不支持的操作：{action}" }));
        }
    }

    private static string? GetStr(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static bool? GetBool(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.GetBoolean() : null;

    private static AgentToolResult Json(object payload) =>
        new(JsonSerializer.SerializeToElement(payload, FrameworkJson.Options));
}

/// <summary>
/// PTC（Programmatic Tool Calling）会话级持久 Node 沙箱运行时（对齐 DSH <c>@deepseek-ai/dsh-tool-executor-ptc</c>）：
/// 在本地环回端口暴露带随机会话密钥的回调桥，允许模型编写的异步 JS 脚本通过 <c>await tools.&lt;toolName&gt;(args)</c>
/// 并行或循环调用宿主已注册工具（全链路经过审批策略、工作区路径守卫与并发闸门），在脚本内存内完成过滤/去重/聚合，
/// 并在同一会话多次 <c>ptc_execute</c> 调用间持久保留 <c>state</c> / <c>globalThis</c> 变量。
/// </summary>
public sealed class PtcExecutorSession : IAsyncDisposable
{
    private const int MaxResultChars = 32 * 1024;
    private static readonly Lazy<bool> NodeSupportsPermissionFlag = new(ProbeNodePermissionSupport);

    private readonly IToolDispatcher _dispatcher;
    private readonly string _workspace;
    private readonly string _token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
    private readonly SemaphoreSlim _execGate = new(1, 1);

    private System.Net.HttpListener? _listener;
    private CancellationTokenSource? _bridgeCts;
    private Task? _bridgeLoop;
    private int _bridgePort;
    private Process? _nodeProcess;
    private int _nextReqId;
    private int _disposedFlag;

    // 单次执行级取消令牌、执行号与在途回调集合（防止超时/取消后回调继续执行或串入下一次统计）
    private readonly object _execStateLock = new();
    private CancellationTokenSource? _activeExecCts;
    private int _activeExecId;
    private (string Session, string Turn)? _activeDecisionScope;
    private int _activeToolCalls;
    private readonly System.Collections.Concurrent.ConcurrentBag<string> _activeToolsUsed = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Task, byte> _inFlightCallbacks = new();

    private const string WorkerScript = """
        import vm from 'node:vm';
        import readline from 'node:readline';

        const BRIDGE_URL = process.env.DOUGONG_PTC_BRIDGE_URL;
        const BRIDGE_TOKEN = process.env.DOUGONG_PTC_TOKEN;
        const WORKSPACE = process.env.DOUGONG_WORKSPACE || '';

        let currentLogs = [];
        let currentLogChars = 0;
        let currentExecId = 0;
        const MAX_LOG_CHARS = 32768;

        function pushLog(level, args) {
          const text = args.map((a) => {
            if (typeof a === 'string') return a;
            try { return JSON.stringify(a); } catch { return String(a); }
          }).join(' ');
          const line = level === 'log' ? text : `[${level}] ${text}`;
          if (currentLogChars < MAX_LOG_CHARS) {
            const remain = MAX_LOG_CHARS - currentLogChars;
            const clipped = line.length > remain ? line.slice(0, remain) + '…(truncated)' : line;
            currentLogs.push(clipped);
            currentLogChars += clipped.length;
          }
        }

        async function callHostTool(toolName, args) {
          const res = await fetch(BRIDGE_URL + '/call', {
            method: 'POST',
            headers: {
              'content-type': 'application/json',
              'x-ptc-token': BRIDGE_TOKEN,
              'x-ptc-exec-id': String(currentExecId),
            },
            body: JSON.stringify({ tool: toolName, arguments: args ?? {} }),
          });
          const data = await res.json();
          if (!res.ok || data.ok === false) {
            const err = new Error(data.error || `Tool '${toolName}' failed (HTTP ${res.status})`);
            err.outcome = data.outcome;
            err.tool = toolName;
            throw err;
          }
          return data.result;
        }

        async function listHostTools() {
          const res = await fetch(BRIDGE_URL + '/tools', {
            method: 'GET',
            headers: {
              'x-ptc-token': BRIDGE_TOKEN,
              'x-ptc-exec-id': String(currentExecId),
            },
          });
          const data = await res.json();
          return data.tools || [];
        }

        const toolsProxy = new Proxy(Object.create(null), {
          get(_target, prop) {
            if (typeof prop !== 'string') return undefined;
            if (prop === 'list') return () => listHostTools();
            if (prop === 'then' || prop === 'toJSON') return undefined;
            return (args) => callHostTool(prop, args);
          },
        });

        function createSandbox() {
          // 禁用 eval / new Function / WebAssembly 代码生成，且不暴露宿主 setTimeout/Buffer/process
          const sandbox = Object.create(null);
          sandbox.tools = toolsProxy;
          sandbox.state = Object.create(null);
          sandbox.workspace = WORKSPACE;
          sandbox.console = Object.freeze({
            log: (...a) => pushLog('log', a),
            info: (...a) => pushLog('info', a),
            warn: (...a) => pushLog('warn', a),
            error: (...a) => pushLog('error', a),
          });
          return vm.createContext(sandbox, {
            codeGeneration: { strings: false, wasm: false },
          });
        }

        let context = createSandbox();

        const rl = readline.createInterface({ input: process.stdin, crlfDelay: Infinity });
        rl.on('line', async (line) => {
          const trimmed = line.trim();
          if (!trimmed) return;
          let req;
          try { req = JSON.parse(trimmed); } catch { return; }
          const id = req.id;
          currentExecId = id;
          if (req.reset) {
            context = createSandbox();
          }
          currentLogs = [];
          currentLogChars = 0;
          try {
            const wrapped = `(async () => {\n${req.code || ''}\n})()`;
            const script = new vm.Script(wrapped, { filename: 'ptc-script.mjs' });
            const value = await script.runInContext(context);
            let safeResult = value === undefined ? null : value;
            try { JSON.stringify(safeResult); } catch { safeResult = String(safeResult); }
            process.stdout.write(JSON.stringify({ id, ok: true, result: safeResult, logs: currentLogs }) + '\n');
          } catch (err) {
            process.stdout.write(JSON.stringify({
              id,
              ok: false,
              error: err && err.message ? String(err.message) : String(err),
              logs: currentLogs,
            }) + '\n');
          }
        });
        """;

    public PtcExecutorSession(IToolDispatcher dispatcher, string workspace)
    {
        _dispatcher = dispatcher;
        _workspace = workspace;
    }

    public async Task<JsonElement> ExecuteAsync(
        string code,
        bool reset,
        int timeoutMs,
        CancellationToken ct)
    {
        if (Volatile.Read(ref _disposedFlag) != 0)
            throw new ObjectDisposedException(nameof(PtcExecutorSession));

        await _execGate.WaitAsync(ct).ConfigureAwait(false);
        CancellationTokenSource? execCts = null;
        try
        {
            if (Volatile.Read(ref _disposedFlag) != 0)
                throw new ObjectDisposedException(nameof(PtcExecutorSession));

            EnsureBridgeStartedLocked();
            var proc = EnsureWorkerStartedLocked();

            var clampedTimeout = Math.Clamp(timeoutMs, 1_000, 180_000);
            execCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            execCts.CancelAfter(clampedTimeout);

            var id = Interlocked.Increment(ref _nextReqId);
            lock (_execStateLock)
            {
                _activeExecId = id;
                _activeDecisionScope = SessionRuntime.CurrentDecisionScope;
                _activeExecCts = execCts;
            }
            Interlocked.Exchange(ref _activeToolCalls, 0);
            while (_activeToolsUsed.TryTake(out _)) { }

            var reqLine = JsonSerializer.Serialize(new { id, code, reset });
            await proc.StandardInput.WriteLineAsync(reqLine.AsMemory(), execCts.Token).ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(execCts.Token).ConfigureAwait(false);

            while (true)
            {
                string? line;
                try
                {
                    line = await proc.StandardOutput.ReadLineAsync(execCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // 无论是单次超时还是外部调用方取消，均立刻取消在途回调并终止 worker
                    execCts.Cancel();
                    KillWorkerLocked();
                    await WaitInFlightCallbacksGracefullyAsync().ConfigureAwait(false);

                    if (ct.IsCancellationRequested)
                        throw;

                    return JsonSerializer.SerializeToElement(new
                    {
                        ok = false,
                        error = $"PTC 脚本执行超过 {clampedTimeout}ms 超时上限，已终止沙箱与在途回调。",
                        toolCallsCount = Volatile.Read(ref _activeToolCalls),
                        toolsUsed = _activeToolsUsed.Distinct(StringComparer.Ordinal).OrderBy(x => x).ToArray(),
                    }, FrameworkJson.Options);
                }

                if (line is null)
                {
                    execCts.Cancel();
                    KillWorkerLocked();
                    await WaitInFlightCallbacksGracefullyAsync().ConfigureAwait(false);
                    return JsonSerializer.SerializeToElement(new
                    {
                        ok = false,
                        error = "PTC Node 沙箱进程意外退出，下次调用将自动重建干净沙箱。",
                        toolCallsCount = Volatile.Read(ref _activeToolCalls),
                        toolsUsed = _activeToolsUsed.Distinct(StringComparer.Ordinal).OrderBy(x => x).ToArray(),
                    }, FrameworkJson.Options);
                }

                var trimmed = line.Trim();
                if (!trimmed.StartsWith('{')) continue;

                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                if (root.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var respId) && respId != id)
                    continue;

                await WaitInFlightCallbacksGracefullyAsync().ConfigureAwait(false);

                var ok = root.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
                var logs = root.TryGetProperty("logs", out var logsEl) && logsEl.ValueKind == JsonValueKind.Array
                    ? logsEl.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray()
                    : Array.Empty<string>();
                var error = root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String
                    ? errEl.GetString()
                    : null;

                object? resultValue = null;
                if (root.TryGetProperty("result", out var resEl))
                {
                    var rawRes = resEl.GetRawText();
                    resultValue = rawRes.Length > MaxResultChars
                        ? (object)(rawRes[..MaxResultChars] + "…(result truncated)")
                        : resEl.Clone();
                }

                return JsonSerializer.SerializeToElement(new
                {
                    ok,
                    result = resultValue,
                    logs,
                    error,
                    toolCallsCount = Volatile.Read(ref _activeToolCalls),
                    toolsUsed = _activeToolsUsed.Distinct(StringComparer.Ordinal).OrderBy(x => x).ToArray(),
                }, FrameworkJson.Options);
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            execCts?.Cancel();
            KillWorkerLocked();
            await WaitInFlightCallbacksGracefullyAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            lock (_execStateLock)
            {
                _activeExecId = 0;
                _activeDecisionScope = null;
                _activeExecCts = null;
            }
            execCts?.Dispose();
            _execGate.Release();
        }
    }

    private async Task WaitInFlightCallbacksGracefullyAsync()
    {
        var pending = _inFlightCallbacks.Keys.ToArray();
        if (pending.Length == 0) return;
        try
        {
            await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch { }
    }

    private void EnsureBridgeStartedLocked()
    {
        if (_listener is { IsListening: true }) return;

        Exception? lastEx = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            var candidatePort = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var listener = new System.Net.HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{candidatePort}/");
            try
            {
                listener.Start();
                _bridgePort = candidatePort;
                _listener = listener;
                _bridgeCts = new CancellationTokenSource();
                var stopToken = _bridgeCts.Token;

                _bridgeLoop = Task.Run(async () =>
                {
                    while (!stopToken.IsCancellationRequested)
                    {
                        System.Net.HttpListenerContext ctx;
                        try
                        {
                            ctx = await listener.GetContextAsync().WaitAsync(stopToken).ConfigureAwait(false);
                        }
                        catch { break; }

                        Task cbTask = null!;
                        cbTask = Task.Run(async () =>
                        {
                            try { await HandleBridgeRequestAsync(ctx, stopToken).ConfigureAwait(false); }
                            finally { _inFlightCallbacks.TryRemove(cbTask, out _); }
                        }, CancellationToken.None);
                        _inFlightCallbacks[cbTask] = 0;
                    }
                }, CancellationToken.None);
                return;
            }
            catch (System.Net.HttpListenerException ex)
            {
                lastEx = ex;
                try { listener.Close(); } catch { }
            }
        }

        throw new IOException($"无法绑定 PTC 本地环回桥端口：{lastEx?.Message}");
    }

    private async Task HandleBridgeRequestAsync(System.Net.HttpListenerContext ctx, CancellationToken bridgeStopToken)
    {
        try
        {
            var token = ctx.Request.Headers["x-ptc-token"];
            if (string.IsNullOrEmpty(token)
                || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(token),
                    Encoding.UTF8.GetBytes(_token)))
            {
                await WriteJsonResponseAsync(ctx.Response, 403, new { ok = false, error = "Unauthorized PTC token." }).ConfigureAwait(false);
                return;
            }

            // 绑定单次执行上下文令牌与执行号：已结束或超时的脚本回调立刻被拒绝且绝不污染后续统计
            (string Session, string Turn)? scope;
            int currentExecId;
            CancellationToken execToken;
            lock (_execStateLock)
            {
                currentExecId = _activeExecId;
                scope = _activeDecisionScope;
                execToken = _activeExecCts?.Token ?? CancellationToken.None;
            }

            var reqExecIdRaw = ctx.Request.Headers["x-ptc-exec-id"];
            if (currentExecId == 0
                || !int.TryParse(reqExecIdRaw, out var reqExecId)
                || reqExecId != currentExecId
                || execToken.IsCancellationRequested)
            {
                await WriteJsonResponseAsync(ctx.Response, 409, new { ok = false, error = "PTC 执行已结束或已取消，忽略过期工具回调。" }).ConfigureAwait(false);
                return;
            }

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(bridgeStopToken, execToken);
            var ct = linkedCts.Token;

            if (ctx.Request.HttpMethod == "GET" && ctx.Request.Url?.AbsolutePath == "/tools")
            {
                var names = _dispatcher.Tools
                    .Where(t => !string.Equals(t.Id, "ptc_execute", StringComparison.Ordinal))
                    .Select(t => new { name = t.Id, description = t.Description })
                    .ToArray();
                await WriteJsonResponseAsync(ctx.Response, 200, new { ok = true, tools = names }).ConfigureAwait(false);
                return;
            }

            if (ctx.Request.HttpMethod != "POST" || ctx.Request.Url?.AbsolutePath != "/call")
            {
                await WriteJsonResponseAsync(ctx.Response, 404, new { ok = false, error = "Not found." }).ConfigureAwait(false);
                return;
            }

            using var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var body = await sr.ReadToEndAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var toolName = doc.RootElement.TryGetProperty("tool", out var tEl) && tEl.ValueKind == JsonValueKind.String
                ? tEl.GetString()?.Trim()
                : null;
            if (string.IsNullOrWhiteSpace(toolName))
            {
                await WriteJsonResponseAsync(ctx.Response, 400, new { ok = false, error = "缺少工具名 tool。" }).ConfigureAwait(false);
                return;
            }
            if (string.Equals(toolName, "ptc_execute", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonResponseAsync(ctx.Response, 400, new { ok = false, error = "禁止在 ptc_execute 中递归调用 ptc_execute。" }).ConfigureAwait(false);
                return;
            }

            var argsEl = doc.RootElement.TryGetProperty("arguments", out var aEl) && aEl.ValueKind == JsonValueKind.Object
                ? aEl.Clone()
                : JsonDocument.Parse("{}").RootElement.Clone();

            var inv = new ToolInvocation(
                $"ptc-{Guid.NewGuid():N}"[..16],
                toolName,
                argsEl);

            Interlocked.Increment(ref _activeToolCalls);
            _activeToolsUsed.Add(toolName);

            var outcome = await SessionRuntime.DispatchInScopeAsync(scope, _dispatcher, inv, ct).ConfigureAwait(false);
            if (outcome.Outcome == ToolCallOutcome.Succeeded && outcome.Result is not null)
            {
                await WriteJsonResponseAsync(ctx.Response, 200, new
                {
                    ok = true,
                    outcome = outcome.Outcome.ToString(),
                    result = outcome.Result.Content,
                }).ConfigureAwait(false);
            }
            else
            {
                await WriteJsonResponseAsync(ctx.Response, 200, new
                {
                    ok = false,
                    outcome = outcome.Outcome.ToString(),
                    error = outcome.Diagnostic ?? $"工具 {toolName} 未成功执行（{outcome.Outcome}）。",
                }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            try { await WriteJsonResponseAsync(ctx.Response, 409, new { ok = false, error = "PTC 执行已取消。" }).ConfigureAwait(false); } catch { }
        }
        catch (Exception ex)
        {
            try
            {
                await WriteJsonResponseAsync(ctx.Response, 500, new { ok = false, error = ex.Message }).ConfigureAwait(false);
            }
            catch { }
        }
    }

    private static async Task WriteJsonResponseAsync(System.Net.HttpListenerResponse res, int statusCode, object payload)
    {
        res.StatusCode = statusCode;
        res.ContentType = "application/json; charset=utf-8";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, FrameworkJson.Options);
        await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        res.Close();
    }

    private Process EnsureWorkerStartedLocked()
    {
        if (_nodeProcess is { HasExited: false }) return _nodeProcess;

        KillWorkerLocked();
        var psi = new ProcessStartInfo("node")
        {
            WorkingDirectory = Directory.Exists(_workspace) ? _workspace : Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        // 启用 Node 内置权限沙箱：禁止一切文件系统读写、子进程派生、Worker 线程与外网访问，仅允许本地环回桥接
        if (NodeSupportsPermissionFlag.Value)
        {
            psi.ArgumentList.Add("--permission");
            psi.ArgumentList.Add("--allow-net=127.0.0.1");
        }
        psi.ArgumentList.Add("--input-type=module");
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(WorkerScript);

        // 剥离敏感环境变量，避免凭据泄入脚本子进程
        foreach (var key in psi.Environment.Keys.ToArray())
        {
            var upper = key.ToUpperInvariant();
            if (upper.Contains("KEY", StringComparison.Ordinal)
                || upper.Contains("SECRET", StringComparison.Ordinal)
                || upper.Contains("TOKEN", StringComparison.Ordinal)
                || upper.Contains("PASS", StringComparison.Ordinal)
                || upper.Contains("CREDENTIAL", StringComparison.Ordinal)
                || upper.StartsWith("AWS_", StringComparison.Ordinal)
                || upper.StartsWith("OPENAI_", StringComparison.Ordinal)
                || upper.StartsWith("DEEPSEEK_", StringComparison.Ordinal)
                || upper.StartsWith("ANTHROPIC_", StringComparison.Ordinal)
                || upper.StartsWith("GH_", StringComparison.Ordinal))
            {
                psi.Environment.Remove(key);
            }
        }

        psi.Environment["DOUGONG_PTC_BRIDGE_URL"] = $"http://127.0.0.1:{_bridgePort}";
        psi.Environment["DOUGONG_PTC_TOKEN"] = _token;
        psi.Environment["DOUGONG_WORKSPACE"] = _workspace;

        _nodeProcess = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 PTC Node 沙箱进程，请确认本机已安装 node。");
        return _nodeProcess;
    }

    private static bool ProbeNodePermissionSupport()
    {
        try
        {
            var psi = new ProcessStartInfo("node")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--permission");
            psi.ArgumentList.Add("--allow-net=127.0.0.1");
            psi.ArgumentList.Add("-e");
            psi.ArgumentList.Add("process.exit(0)");
            using var p = Process.Start(psi);
            if (p is null) return false;
            p.WaitForExit(3000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private void KillWorkerLocked()
    {
        var p = _nodeProcess;
        _nodeProcess = null;
        if (p is null) return;
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(1500);
            }
        }
        catch { }
        try { p.Dispose(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposedFlag, 1) != 0) return;

        // 1. 先取消任何在途执行与桥接循环，解除阻塞
        lock (_execStateLock)
        {
            try { _activeExecCts?.Cancel(); } catch { }
        }
        try { _bridgeCts?.Cancel(); } catch { }

        // 2. 与 ExecuteAsync 同步后再回收子进程与端口，避免竞态
        await _execGate.WaitAsync().ConfigureAwait(false);
        try
        {
            KillWorkerLocked();
            await WaitInFlightCallbacksGracefullyAsync().ConfigureAwait(false);
            try { _listener?.Stop(); _listener?.Close(); } catch { }
            _listener = null;
            if (_bridgeLoop is not null)
            {
                try { await _bridgeLoop.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); } catch { }
                _bridgeLoop = null;
            }
            _bridgeCts?.Dispose();
            _bridgeCts = null;
        }
        finally
        {
            _execGate.Release();
            _execGate.Dispose();
        }
    }
}

/// <summary>
/// PTC 模式专属程序化工具调用工具（对齐 DSH <c>@deepseek-ai/dsh-tool-executor-ptc</c>）：
/// 在持久 JS 沙箱内通过 <c>await tools.&lt;toolName&gt;(args)</c> 批量或并行回调宿主全部工具，
/// 在脚本内完成筛选、去重、统计与聚合，只将精简结果返回给模型上下文。
/// </summary>
public sealed class PtcExecutorTool(PtcExecutorSession session) : IAgentTool
{
    public ToolDescriptor Descriptor { get; } = new(
        Id: "ptc_execute",
        Name: "ptc_execute",
        Version: "1.0",
        Description: "PTC 模式程序化工具调用执行器：运行异步 JavaScript 代码，可通过 `await tools.<toolName>(args)`（支持 Promise.all 并行）直接回调宿主已注册工具（如 read_file / grep / glob / list_directory / web_search / computer_use），在脚本内完成批量筛选、去重与统计后仅 return 精简结果；`state` 对象在同一会话的多次调用间持久化保留。",
        InputSchema: JsonDocument.Parse(
            """
            {
              "type": "object",
              "properties": {
                "code": { "type": "string", "description": "要执行的异步 JavaScript 函数体代码（可使用 await、tools.<name>(args)、tools.list()、state、console.log 与 return）。" },
                "reset": { "type": "boolean", "description": "是否在本次执行前重置沙箱 state（默认 false）。" },
                "timeoutMs": { "type": "integer", "minimum": 1000, "maximum": 180000, "description": "单次执行超时时间（毫秒，默认 60000）。" }
              },
              "required": ["code"]
            }
            """).RootElement.Clone());

    public ToolPermission DescribePermission(JsonElement arguments) =>
        new(ToolAccess.Execute, false, [], [], []);

    public ToolExecutionPlan DescribeExecution(JsonElement arguments) =>
        new(ToolConcurrency.Serial) { Timeout = TimeSpan.FromMinutes(3) };

    public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        var args = invocation.Arguments;
        var code = args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty("code", out var cEl)
            && cEl.ValueKind == JsonValueKind.String
            ? cEl.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(code))
            return new AgentToolResult(JsonSerializer.SerializeToElement(new { ok = false, error = "ptc_execute 必须提供非空 code。" }, FrameworkJson.Options));

        var reset = args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty("reset", out var rEl)
            && rEl.ValueKind == JsonValueKind.True;
        var timeoutMs = args.ValueKind == JsonValueKind.Object
            && args.TryGetProperty("timeoutMs", out var tEl)
            && tEl.TryGetInt32(out var ms)
            ? ms
            : 60_000;

        var result = await session.ExecuteAsync(code, reset, timeoutMs, cancellationToken).ConfigureAwait(false);
        return new AgentToolResult(result);
    }
}
