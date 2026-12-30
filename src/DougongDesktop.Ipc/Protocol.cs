using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace DougongDesktop.Ipc;

/// <summary>
/// 桌面端特有的消息。
/// </summary>
/// <remarks>
/// <b>通用契约现在由本仓库自持</b>，见 <see cref="DesktopContract"/>。
/// 这里只剩真正桌面端独有的：
/// <list type="bullet">
/// <item><b>目录浏览</b>（<c>fs/list</c>、<c>fs/listed</c>）——右栏文件树的 UI 形态</item>
/// <item><b>工作区改动</b>（<c>fs/changed</c>）——"改动 tab"，且"怎么算变更"
/// 是一种实现选择（桌面端用文件版本指纹比对，给不出行级 diff）</item>
/// </list>
/// <para>
/// <b>判别器全部挂在 <see cref="DesktopContract"/> 的根类型特性上</b>。
/// 曾经的做法是调用 SDK 的 <c>RegisterDerivedType</c>，因为基类在 SDK 程序集里、
/// 挂不了特性。根搬进本仓库后那个绕法不再需要——特性就在声明处，
/// 不可能出现"注册了但没生效"，因为不注册就编译不过。
/// </para>
/// <para>
/// <b><see cref="RegisterMessages"/> 保留为空操作</b>：<c>AppShell</c> 的静态构造
/// 与检查工程都在调它。删掉会牵连五处调用点，而那些调用点本身没有错——
/// 它们表达的是"在连接之前把协议准备好"这个意图，将来若引入
/// 需要运行时组装的机制（比如按引擎能力裁剪判别器），这个入口正好是落点。
/// 现在它是空操作，但保留调用点的成本为零。
/// </para>
/// </remarks>
public static class DesktopProtocol
{
    /// <summary>
    /// 协议准备。现在是空操作——判别器已由特性声明。
    /// </summary>
    /// <remarks>
    /// 见类注释：保留是因为调用点表达"连接前先备好协议"这一意图。
    /// </remarks>
    public static void RegisterMessages()
    {
        // 不再需要注册：判别器在 DesktopContract 的类型声明上。
        // 这里刻意保留一个方法体而不是删掉整个入口。
    }

    /// <summary>
    /// 序列化配置：本仓库自持，与 SDK 的逐项对齐。
    /// </summary>
    /// <remarks>
    /// 见 <see cref="DesktopContract.Json"/> 的说明——包括为什么必须自己建一份
    /// 而不能借用 SDK 的。
    /// </remarks>
    public static JsonSerializerOptions Json => DesktopContract.Json;

    /// <summary>
    /// 诊断用：确认线上帧的字段命名。
    /// </summary>
    /// <remarks>
    /// <b>为什么要有这个</b>：2026-11-10 我向 SDK 侧报了一个"字段命名不一致"的问题
    /// （说 <c>Key</c>/<c>Enabled</c> 是 PascalCase 而 <c>sessionId</c> 是 camelCase）。
    /// 复核发现是**我的探针写错了**——那次探针用了默认 <c>JsonSerializerOptions</c>。
    /// 用对配置后全是 camelCase：
    /// <code>
    /// 正确：{"method":"permission/switch","sessionId":"s","key":"ask","requestId":"2"}
    /// 错误：{"method":"permission/switch","SessionId":"s","Key":"ask","RequestId":"2"}
    /// </code>
    /// <b>教训</b>：凡是"验证线上格式"的探针，必须用生产同一份 <c>JsonSerializerOptions</c>。
    /// 用默认配置验证等于验证了一个不存在的实现。
    /// </remarks>
    public static string DescribeWireFormat()
    {
        var sample = JsonSerializer.Serialize<ClientCommand>(
            new SwitchPermissionPresetCommand
            {
                RequestId = "probe",
                SessionId = "probe",
                Key = "probe",
            },
            DesktopJsonContext.Default.ClientCommand);

        return sample;
    }
}

// ─────────────────────────────────────────────────────────────
// 目录浏览（右栏文件树）
// ─────────────────────────────────────────────────────────────

/// <summary>
/// 列出工作区目录（右栏文件树用）。
/// </summary>
/// <remarks>
/// <b>为什么单独一条命令，不复用工具的 <c>list_directory</c></b>：那条是给
/// **模型**用的、会进模型上下文、受工具结果长度限制。右栏是给人看的浏览，
/// 两者对深度的需求不同，混用会让"模型看到的"和"用户看到的"互相牵制。
/// <para>
/// <b>只读</b>：右栏浏览不提供写操作，写文件仍然只能经过模型 + 审批。
/// 但那不等于"可以读工作区之外的任意位置"——宿主必须做边界判断。
/// </para>
/// </remarks>
// 判别器在 DesktopPolymorphism 登记（特性必须挂基类）。
// [JsonDerivedType(typeof(ListDirectoryCommand), "fs/list")]
public sealed record ListDirectoryCommand : ClientCommand
{
    /// <summary>相对工作区根的路径。空或 null 表示根目录。</summary>
    public string? Path { get; init; }

    /// <summary>可选工作区根路径（P8d D1 多工作区切换）；null 时沿用引擎默认工作区。</summary>
    public string? Workspace { get; init; }
}

/// <summary>目录内容（响应 <see cref="ListDirectoryCommand"/>）。</summary>
// 判别器在 DesktopPolymorphism 登记（特性必须挂基类）。
// [JsonDerivedType(typeof(DirectoryListedEvent), "fs/listed")]
public sealed record DirectoryListedEvent : ServerEvent
{
    /// <summary>请求的相对路径。根目录是空字符串。</summary>
    public required string Path { get; init; }

    /// <summary>条目。目录在前、按名称排序。</summary>
    public required IReadOnlyList<DirectoryEntry> Entries { get; init; }

    /// <summary>被截断时的说明；null 表示列全了。</summary>
    public string? Truncated { get; init; }

    /// <summary>列目录失败的原因；null 表示成功。</summary>
    public string? Error { get; init; }
}

/// <summary>文件树里的一个条目。</summary>
/// <param name="Name">文件名（不含路径）。</param>
/// <param name="IsDirectory">是否目录。</param>
/// <param name="Size">字节数；目录为 0。</param>
public sealed record DirectoryEntry(string Name, bool IsDirectory, long Size);

// ─────────────────────────────────────────────────────────────
// 文档预览（右栏文件点击读取，P8e E7）
// ─────────────────────────────────────────────────────────────

/// <summary>只读读取工作区内单个文件用于文档预览（受工作区逃逸边界保护）。</summary>
public sealed record ReadFileCommand : ClientCommand
{
    /// <summary>相对工作区根的文件路径。</summary>
    public required string Path { get; init; }

    /// <summary>可选工作区根路径；null 时沿用引擎默认工作区。</summary>
    public string? Workspace { get; init; }
}

/// <summary>单个文件的只读预览载荷（响应 <see cref="ReadFileCommand"/>）。</summary>
public sealed record FileReadEvent : ServerEvent
{
    /// <summary>请求的相对路径。</summary>
    public required string Path { get; init; }

    /// <summary>文件总字节数。</summary>
    public long SizeBytes { get; init; }

    /// <summary>UTF-8 文本内容（Markdown / 代码 / 纯文本）；二进制或出错时为 null。</summary>
    public string? TextContent { get; init; }

    /// <summary>图片预览的 Base64 字节载荷；非图片或超限时为 null。</summary>
    public string? Base64Content { get; init; }

    /// <summary>推断的 MIME 类型（例如 <c>text/markdown</c>、<c>image/png</c>）。</summary>
    public string? MimeType { get; init; }

    /// <summary>是否为非图片二进制文件（PDF / Office / 编译产物等）。</summary>
    public bool IsBinary { get; init; }

    /// <summary>内容被截断时的说明；null 表示完整读取。</summary>
    public string? Truncated { get; init; }

    /// <summary>读取失败或被拒绝的原因；null 表示成功。</summary>
    public string? Error { get; init; }
}

/// <summary>写回工作区内单个文本文件（供右栏 CodeEditor 轻编辑保存，受工作区逃逸边界保护）。</summary>
public sealed record WriteFileCommand : ClientCommand
{
    /// <summary>相对工作区根的文件路径。</summary>
    public required string Path { get; init; }

    /// <summary>要写回的完整 UTF-8 文本内容。</summary>
    public required string Content { get; init; }

    /// <summary>可选工作区根路径；null 时沿用引擎默认工作区。</summary>
    public string? Workspace { get; init; }
}

/// <summary>单个文件写回结果（响应 <see cref="WriteFileCommand"/>）。</summary>
public sealed record FileSavedEvent : ServerEvent
{
    /// <summary>请求的相对路径。</summary>
    public required string Path { get; init; }

    /// <summary>保存后的文件总字节数。</summary>
    public long SizeBytes { get; init; }

    /// <summary>保存失败或被拒绝的原因；null 表示成功。</summary>
    public string? Error { get; init; }
}

// ─────────────────────────────────────────────────────────────
// 文件改动（回合结束时）
// ─────────────────────────────────────────────────────────────

/// <summary>
/// 回合结束时的文件改动。
/// </summary>
/// <remarks>
/// <b>这是"变更描述"而不是行级差异</b>：SDK 的 <c>FileVersion</c> 只保存
/// 长度、修改时间与内容哈希，<b>不保存文件原内容</b>，所以做不到
/// "第几行改成什么"。界面必须说清这一点，否则用户会以为 diff 视图坏了。
/// <para>
/// <b>比的是内容哈希而不是时间戳</b>：改了又改回去不会被误报，
/// 而 <c>LastWriteUtc</c> 会因精度与时钟漂移漏判。
/// </para>
/// <para>
/// <b>不在 SDK 的 <c>FileVersionSet.Diff</c> 上做</b>：实测它只报告第一个变化
/// （改 5 个文件只输出 1 行，同时改一个删一个会吞掉删除）。所以宿主自己
/// 比对 <c>FileVersion</c> 的字段，见 <c>WorkspaceDiff</c>。
/// </para>
/// <para>
/// <b>为什么不进 SDK 的 HostProtocol</b>：它是桌面端右栏"改动"tab 的形状，
/// 别的宿主未必有这个概念。这与目录浏览同类——UI 形态，不是通用会话协议。
/// </para>
/// </remarks>
// 判别器在 DesktopPolymorphism 登记（特性必须挂基类）。
// [JsonDerivedType(typeof(WorkspaceChangedEvent), "fs/changed")]
/// <summary>单个工作区文件的改动类型（P8d D3 交付物卡片）。</summary>
[JsonConverter(typeof(CamelCaseStrictEnumConverter<WorkspaceFileChangeKind>))]
public enum WorkspaceFileChangeKind
{
    Added,
    Modified,
    Deleted,
}

/// <summary>回合结束时单个文件的结构化改动与可选统一差异（P8d D3）。</summary>
public sealed record WorkspaceFileDiff(
    string Path,
    WorkspaceFileChangeKind Kind,
    long? BeforeLength,
    long? AfterLength,
    int LinesAdded = 0,
    int LinesRemoved = 0,
    string? UnifiedDiff = null,
    bool IsBinary = false,
    string? Truncated = null,
    string? BeforeText = null,
    string? AfterText = null);

public sealed record WorkspaceChangedEvent : ServerEvent
{
    public string? SessionId { get; init; }
    /// <summary>变更描述。空串表示本回合没有改动。</summary>
    public required string Diff { get; init; }

    /// <summary>是否有改动。由 <see cref="Diff"/> 是否为空推得，单独给出便于界面判断。</summary>
    public required bool HasChanges { get; init; }

    /// <summary>结构化文件改动与行级统一差异（P8d D3 交付物卡片；无文本差异时可为 null）。</summary>
    public IReadOnlyList<WorkspaceFileDiff>? Files { get; init; }
}

// ─────────────────────────────────────────────────────────────
// 消息反馈
// ─────────────────────────────────────────────────────────────

/// <summary>一次评分的取值。</summary>
/// <remarks>
/// <b>三态而不是布尔</b>：撤回评分（<see cref="None"/>）是真会发生的动作——
/// 用户点赞后改主意。两态表达不了"从有评价回到没评价"。
/// </remarks>
[JsonConverter(typeof(CamelCaseStrictEnumConverter<FeedbackRating>))]
public enum FeedbackRating
{
    /// <summary>没有评价（或撤回）。</summary>
    None,

    /// <summary>正面。</summary>
    Up,

    /// <summary>负面。</summary>
    Down,
}

/// <summary>提交一条消息反馈。</summary>
/// <remarks>
/// <b>为什么不发给引擎而是只落本地</b>：反馈是产品改进数据，不是 agent 运行的一部分。
/// 引擎（AgentHost）不关心用户是否满意。所以这条目前只写本地诊断日志，
/// 将来接产品分析时替换接收端即可。
/// <para>
/// <b>但协议放在 Ipc 而不是直接调文件</b>：将来要发给远端时，
/// 改的是宿主的处理，而不是 UI。
/// </para>
/// </remarks>
/// <param name="ItemId">被评价的条目 Id（assistant 消息或工具卡片）。</param>
/// <param name="Rating">评分。</param>
/// <param name="Reason">负面评价时的理由；正面可以为 null。</param>
/// <param name="SessionId">所属会话；null 表示当前会话。</param>
// 判别器在 DesktopPolymorphism 登记（特性必须挂基类）。
// [JsonDerivedType(typeof(SubmitFeedbackCommand), "feedback/submit")]
public sealed record SubmitFeedbackCommand : ClientCommand
{
    public required string ItemId { get; init; }
    public required FeedbackRating Rating { get; init; }
    public string? Reason { get; init; }
    public string? SessionId { get; init; }
}

// ─────────────────────────────────────────────────────────────
// 模型目录
// ─────────────────────────────────────────────────────────────

// **这三个类型现在在 Contract.cs 里，由本仓库自持**：
// ModelInfo、ListModelsCommand（判别器 model/list）、ModelsListedEvent（model/listed）。
//
// 历史：它们一度由 SDK 的 Dougong.HostProtocol 提供；更早之前这里各自定义过一份，
// 判别器写成 models/list——与契约不一致。实测同一类型挂两个判别器时，
// 序列化只用第一个，第二个反序列化直接抛 JsonException。也就是说两份定义并存时，
// 写出去和读回来用的不是同一个值。
//
// 现在统一在 Contract.cs 声明，判别器为 model/list 与 model/listed。
// 本文件不出现它们，就是为了不再有"第二份定义"的可能。

// ─────────────────────────────────────────────────────────────
// 向用户提问（ask_user_question 交互卡片，P8d D2）
// ─────────────────────────────────────────────────────────────

/// <summary>向用户提问时的单个预设选项。</summary>
public sealed record UserQuestionOption(
    string Label,
    string? Description = null);

/// <summary>向用户提出的单道结构化问题。</summary>
public sealed record UserQuestionPrompt(
    string Id,
    string Header,
    string Question,
    IReadOnlyList<UserQuestionOption> Options,
    bool MultiSelect = false,
    bool AllowCustom = true);

/// <summary>引擎通过 <c>ask_user_question</c> 工具发起的用户提问请求。</summary>
public sealed record UserQuestionRequest(
    string RequestId,
    string SessionId,
    string TurnId,
    string InvocationId,
    IReadOnlyList<UserQuestionPrompt> Questions,
    DateTimeOffset ExpiresAt);

/// <summary>用户对单道问题的作答。</summary>
public sealed record UserQuestionAnswer(
    string QuestionId,
    IReadOnlyList<string> SelectedOptions,
    string? CustomText = null);

/// <summary>客户端回传给引擎的提问答复。</summary>
public sealed record UserQuestionResponse(
    string RequestId,
    IReadOnlyList<UserQuestionAnswer> Answers,
    bool Cancelled = false,
    string? CancelReason = null);

/// <summary>引擎推送的用户提问事件（判别器 <c>question/requested</c>）。</summary>
public sealed record UserQuestionRequestedEvent : ServerEvent
{
    public required UserQuestionRequest Request { get; init; }
}

/// <summary>客户端回传用户提问答复（判别器 <c>question/respond</c>）。</summary>
public sealed record RespondUserQuestionCommand : ClientCommand
{
    public required UserQuestionResponse Response { get; init; }
}

// ─────────────────────────────────────────────────────────────
// 会话目标条带（goal，P8d D6）
// ─────────────────────────────────────────────────────────────

/// <summary>会话目标阶段（与 SDK <c>GoalPhase</c> 一一对应）。</summary>
[JsonConverter(typeof(CamelCaseStrictEnumConverter<GoalPhaseKind>))]
public enum GoalPhaseKind
{
    Active,
    Paused,
    Blocked,
    Complete,
}

/// <summary>客户端对目标条带发起的控制动作。</summary>
[JsonConverter(typeof(CamelCaseStrictEnumConverter<GoalCommandAction>))]
public enum GoalCommandAction
{
    Create,
    Edit,
    Pause,
    Resume,
    Complete,
    Clear,
}

/// <summary>会话目标的线上快照（null 表示当前会话无激活目标）。</summary>
public sealed record SessionGoalSnapshot(
    string Id,
    int Revision,
    string Objective,
    GoalPhaseKind Phase,
    int RoundsStarted,
    int MaxGoalRounds,
    string? BlockedCode = null,
    string? BlockedMessage = null);

/// <summary>会话目标变化推送（判别器 <c>goal/updated</c>）。</summary>
public sealed record GoalUpdatedEvent : ServerEvent
{
    public required string SessionId { get; init; }
    public SessionGoalSnapshot? Goal { get; init; }
    public string? Error { get; init; }
}

/// <summary>用户从目标条带控制当前会话目标（判别器 <c>goal/update</c>）。</summary>
public sealed record UpdateGoalCommand : ClientCommand
{
    public required string SessionId { get; init; }
    public required GoalCommandAction Action { get; init; }
    public string? Objective { get; init; }
    public int? MaxGoalRounds { get; init; }
}

// ─────────────────────────────────────────────────────────────
// 后台任务列表与流式输出（P8d D5）
// ─────────────────────────────────────────────────────────────

/// <summary>后台任务运行状态（与 SDK <c>JobState</c> 一一对应）。</summary>
[JsonConverter(typeof(CamelCaseStrictEnumConverter<BackgroundJobState>))]
public enum BackgroundJobState
{
    Running,
    Finished,
    Rejected,
}

/// <summary>单条后台任务的元数据快照。</summary>
public sealed record BackgroundJobInfo(
    string Id,
    string Owner,
    string Command,
    BackgroundJobState State,
    DateTimeOffset StartedAt,
    int? ExitCode = null,
    long NextCursor = 0,
    int TotalBytes = 0,
    int OmittedBytes = 0,
    string? Diagnostic = null);

/// <summary>查询某会话的后台任务清单（判别器 <c>job/list</c>）。</summary>
public sealed record ListJobsCommand : ClientCommand
{
    public required string SessionId { get; init; }
}

/// <summary>按游标增量拉取某个后台任务的流式输出（判别器 <c>job/read</c>）。</summary>
public sealed record ReadJobOutputCommand : ClientCommand
{
    public required string SessionId { get; init; }
    public required string JobId { get; init; }
    public long Cursor { get; init; }
}

/// <summary>请求停止一个运行中的后台任务（判别器 <c>job/stop</c>）。</summary>
public sealed record StopJobCommand : ClientCommand
{
    public required string SessionId { get; init; }
    public required string JobId { get; init; }
}

/// <summary>后台任务列表响应/推送（判别器 <c>job/listed</c>）。</summary>
public sealed record JobsListedEvent : ServerEvent
{
    public required string SessionId { get; init; }
    public required IReadOnlyList<BackgroundJobInfo> Jobs { get; init; }
    public string? Error { get; init; }
}

/// <summary>后台任务增量输出与最新状态（判别器 <c>job/output</c>）。</summary>
public sealed record JobOutputEvent : ServerEvent
{
    public required string SessionId { get; init; }
    public required BackgroundJobInfo Job { get; init; }
    public string OutputDelta { get; init; } = string.Empty;
    public string? Error { get; init; }
}

// ─────────────────────────────────────────────────────────────
// Skill 发现与引用（P8d D7）
// ─────────────────────────────────────────────────────────────

/// <summary>一条可被 `/` 引用或模型调用的 Skill 元数据。</summary>
public sealed record SkillInfo(
    string Name,
    string Description,
    string? WhenToUse,
    string Source,
    bool UserInvocable,
    bool ModelInvocable,
    string? Path = null);

/// <summary>扫描当前工作区与用户目录下的 Skill 目录（判别器 <c>skill/list</c>）。</summary>
public sealed record ListSkillsCommand : ClientCommand
{
    /// <summary>可选工作区根路径；null 时沿用引擎默认工作区。</summary>
    public string? Workspace { get; init; }
}

/// <summary>返回当前可用的 Skill 清单（判别器 <c>skill/listed</c>）。</summary>
public sealed record SkillsListedEvent : ServerEvent
{
    public required IReadOnlyList<SkillInfo> Skills { get; init; }
    public string? Error { get; init; }
}

// ─────────────────────────────────────────────────────────────
// 模型提供商与子智能体热配置（对齐 dsh 设置 → 模型 / 插件）
// ─────────────────────────────────────────────────────────────

/// <summary>
/// 单个可编辑的模型目录条目（对齐 dsh 设置 → 模型 → 自定义设置 → 模型目录）。
/// </summary>
public sealed record ProviderModelEntry(
    string Id,
    string? DisplayName = null,
    int ContextWindow = 128_000,
    int MaxOutputTokens = 8_192,
    bool SupportsTextInput = true,
    bool SupportsImageInput = false,
    bool SupportsReasoning = false,
    IReadOnlyDictionary<string, string>? ReasoningEfforts = null);

/// <summary>
/// 内置模型提供商的元数据（供设置页「第三方模型提供商」下拉选择与环境认证提示使用，不含任何密钥明文）。
/// </summary>
public sealed record BuiltInProviderInfo(
    string ProviderId,
    string BaseUrl,
    string Protocol,
    string? ApiKeyEnvVar,
    bool EnvKeyDetected,
    string? DefaultModel,
    IReadOnlyList<ProviderModelEntry>? DefaultModels = null,
    string? DisplayName = null,
    IReadOnlyList<string>? ApiKeyEnvVars = null);

/// <summary>
/// 单个已配置提供商的脱敏档案摘要（绝不包含原始 API Key 明文）。
/// </summary>
public sealed record SavedProviderProfile(
    string ProviderId,
    string BaseUrl,
    string Protocol,
    string? DefaultModel,
    bool HasApiKey,
    string ApiKeySource,
    string? ApiKeyShapeSummary,
    string? DisplayName = null,
    bool IsCustom = false,
    string? RetryPolicy = null,
    IReadOnlyList<ProviderModelEntry>? CustomModels = null);

/// <summary>
/// 当前引擎的模型提供商与子智能体配置快照。
/// 安全红线：绝不包含原始 API Key 明文，只返回来源、长度与形态摘要。
/// </summary>
public sealed record ProviderConfigSnapshot(
    string BaseUrl,
    string Model,
    string Protocol,
    bool IsConfigured,
    bool HasApiKey,
    string ApiKeySource,
    int ApiKeyLength,
    string? ApiKeyShapeSummary,
    string? MessagesPath,
    int ContextWindowTokens,
    int MaxOutputTokens,
    int SubagentMaxDepth,
    int SubagentMaxConcurrency,
    string? ActiveProviderId = null,
    IReadOnlyList<SavedProviderProfile>? Profiles = null,
    IReadOnlyList<BuiltInProviderInfo>? BuiltInProviders = null);

/// <summary>读取当前模型提供商配置快照（判别器 <c>provider/get</c>）。</summary>
public sealed record GetProviderConfigCommand : ClientCommand;

/// <summary>
/// 保存并热切换模型提供商与子智能体配置（判别器 <c>provider/update</c>）。
/// 字段为 null 表示保持原值；<see cref="ApiKey"/> 为 null 保留已有密钥，<see cref="ClearApiKey"/> 为 true 清除本地保存的密钥。
/// </summary>
public sealed record UpdateProviderConfigCommand : ClientCommand
{
    public string? ProviderId { get; init; }
    public string? DisplayName { get; init; }
    public bool IsCustom { get; init; }
    public string? BaseUrl { get; init; }
    public string? Model { get; init; }
    public string? Protocol { get; init; }
    public string? ApiKey { get; init; }
    public bool ClearApiKey { get; init; }
    public string? MessagesPath { get; init; }
    public int? ContextWindowTokens { get; init; }
    public int? MaxOutputTokens { get; init; }
    public int? SubagentMaxDepth { get; init; }
    public int? SubagentMaxConcurrency { get; init; }
    public string? RetryPolicy { get; init; }
    public IReadOnlyList<ProviderModelEntry>? CustomModels { get; init; }
    public bool ResetCustomModels { get; init; }
}

/// <summary>删除一个已保存的模型提供商档案（判别器 <c>provider/delete</c>）。</summary>
public sealed record DeleteProviderProfileCommand : ClientCommand
{
    public required string ProviderId { get; init; }
}

/// <summary>从指定提供商接口动态拉取可用模型列表（判别器 <c>provider/fetch-models</c>）。</summary>
public sealed record FetchProviderModelsCommand : ClientCommand
{
    public string? ProviderId { get; init; }
    public string? BaseUrl { get; init; }
    public string? Protocol { get; init; }
    public string? ApiKey { get; init; }
}

/// <summary>返回当前生效的提供商配置快照（判别器 <c>provider/config</c>）。</summary>
public sealed record ProviderConfigEvent : ServerEvent
{
    public required ProviderConfigSnapshot Config { get; init; }
    public bool Saved { get; init; }
    public string? Error { get; init; }
}

/// <summary>返回从提供商接口拉取到的可用模型列表（判别器 <c>provider/models-fetched</c>）。</summary>
public sealed record ProviderModelsFetchedEvent : ServerEvent
{
    public string? ProviderId { get; init; }
    public required IReadOnlyList<ProviderModelEntry> Models { get; init; }
    public string? Error { get; init; }
}

// ─────────────────────────────────────────────────────────────
// 会话管理（重命名 / 删除 / 分支）与 Token/上下文用量遥测
// ─────────────────────────────────────────────────────────────

/// <summary>重命名指定会话（判别器 <c>session/rename</c>）。</summary>
public sealed record RenameSessionCommand : ClientCommand
{
    public required string SessionId { get; init; }
    public required string Title { get; init; }
}

/// <summary>删除指定会话及其磁盘记录（判别器 <c>session/delete</c>）。</summary>
public sealed record DeleteSessionCommand : ClientCommand
{
    public required string SessionId { get; init; }
}

/// <summary>分叉至指定的已提交消息（包含该消息），不能降级为复制整段会话。</summary>
public sealed record BranchMessageCommand : ClientCommand
{
    public required string SessionId { get; init; }
    public required string TurnId { get; init; }
    public required string ItemId { get; init; }
}

/// <summary>从已有会话复制出独立分支会话（判别器 <c>session/branch</c>）。</summary>
public sealed record BranchSessionCommand : ClientCommand
{
    public required string SessionId { get; init; }
    public string? Title { get; init; }
}

/// <summary>单轮实测 Token 用量明细（对齐 DSH <c>TurnTokenUsage</c>，供助手消息尾行「用量 X tok」与明细弹层展示）。</summary>
public sealed record TurnUsageInfo(
    string TurnId,
    string? ModelName,
    int InputTokens,
    int OutputTokens,
    int? CacheReadTokens = null,
    int? CacheWriteTokens = null,
    int? TotalTokens = null,
    int? TurnIndex = null)
{
    public int EffectiveTotalTokens =>
        TotalTokens is > 0 ? TotalTokens.Value : Math.Max(0, InputTokens) + Math.Max(0, OutputTokens);
}

/// <summary>
/// 回合 Token 实测用量与上下文窗口构成估算（判别器 <c>usage/reported</c>）。
/// 直接投影 SDK 的 <c>AgentEvent.UsageReported</c> 与 <c>AgentEvent.ContextUsageReported</c>。
/// </summary>
public sealed record UsageReportedEvent : ServerEvent
{
    public required string SessionId { get; init; }
    public string? TurnId { get; init; }

    // 本轮实测用量（provider 回报）
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }
    public int? CacheReadTokens { get; init; }
    public int? CacheWriteTokens { get; init; }
    public int? TotalTokens { get; init; }

    // 会话累计实测用量
    public int CumulativeInputTokens { get; init; }
    public int CumulativeOutputTokens { get; init; }
    public int CumulativeCacheReadTokens { get; init; }
    public int CumulativeCacheWriteTokens { get; init; }

    // 上下文构成估算
    public int? SystemPromptTokens { get; init; }
    public int? ToolDefinitionTokens { get; init; }
    public int? MessageTokens { get; init; }
    public int? EstimatedContextTokens { get; init; }
    public int? VerifiedInputTokens { get; init; }
    public int? ContextWindowTokens { get; init; }
    public double? WindowRatio { get; init; }

    // 真实会话遥测（供输入框底部 DSH 统计胶囊展示，可选向后兼容）
    public int? TurnCount { get; init; }
    public int? StepCount { get; init; }
    public double? OutputTokensPerSecond { get; init; }
    public long? TotalLlmMs { get; init; }
    public long? TotalToolMs { get; init; }
    public long? LastTtftMs { get; init; }
    public long? AverageTtftMs { get; init; }

    // 本轮汇总用量（供助手消息尾行 TurnUsagePanel 展示，可选向后兼容）
    public TurnUsageInfo? TurnUsage { get; init; }
}

// ─────────────────────────────────────────────────────────────
// L1 长期记忆（MemoryStore）、MCP 服务配置与定时自动化任务
// ─────────────────────────────────────────────────────────────

/// <summary>一条持久化偏好记忆的展示投影。</summary>
public sealed record MemoryEntryInfo(
    string ArtifactId,
    string Key,
    string Value,
    string Scope,
    string? Workspace,
    string State,
    bool IsActive,
    string? InactiveReason,
    DateTimeOffset CreatedAt);

/// <summary>查询已保存的 L1 记忆列表（判别器 <c>memory/list</c>）。</summary>
public sealed record ListMemoriesCommand : ClientCommand
{
    public string? Workspace { get; init; }
}

/// <summary>新增或更新一条已启用的 L1 偏好记忆（判别器 <c>memory/save</c>）。</summary>
public sealed record SaveMemoryCommand : ClientCommand
{
    public required string Key { get; init; }
    public required string Value { get; init; }
    public string Scope { get; init; } = "user";
    public string? Workspace { get; init; }
}

/// <summary>撤销/停用指定记忆条目（判别器 <c>memory/delete</c>）。</summary>
public sealed record DeleteMemoryCommand : ClientCommand
{
    public required string ArtifactId { get; init; }
    public string? Workspace { get; init; }
}

/// <summary>返回当前记忆列表（判别器 <c>memory/listed</c>）。</summary>
public sealed record MemoriesListedEvent : ServerEvent
{
    public required IReadOnlyList<MemoryEntryInfo> Items { get; init; }
    public string? Error { get; init; }
}

/// <summary>单个 MCP 服务配置条目。</summary>
public sealed record McpServerConfig(
    string Id,
    string Name,
    string Transport,
    string CommandOrUrl,
    IReadOnlyList<string>? Args = null,
    bool Enabled = true);

/// <summary>读取 MCP 服务列表（判别器 <c>mcp/list</c>）。</summary>
public sealed record ListMcpServersCommand : ClientCommand;

/// <summary>新增或更新一个 MCP 服务配置（判别器 <c>mcp/save</c>）。</summary>
public sealed record SaveMcpServerCommand : ClientCommand
{
    public required McpServerConfig Server { get; init; }
}

/// <summary>删除指定 MCP 服务配置（判别器 <c>mcp/delete</c>）。</summary>
public sealed record DeleteMcpServerCommand : ClientCommand
{
    public required string Id { get; init; }
}

/// <summary>返回 MCP 服务配置列表（判别器 <c>mcp/listed</c>）。</summary>
public sealed record McpServersListedEvent : ServerEvent
{
    public required IReadOnlyList<McpServerConfig> Servers { get; init; }
    public string? Error { get; init; }
}

/// <summary>一条定时自动化任务定义及最近执行记录。</summary>
public sealed record ScheduledTaskInfo(
    string Id,
    string Name,
    string Prompt,
    string Workspace,
    int IntervalMinutes,
    bool Enabled,
    DateTimeOffset? LastRunAt = null,
    string? LastRunSessionId = null,
    string? LastStatus = null,
    DateTimeOffset? FirstRunAt = null);

/// <summary>列出全部定时自动化任务（判别器 <c>task/list</c>）。</summary>
public sealed record ListScheduledTasksCommand : ClientCommand;

/// <summary>创建或更新一条定时任务（判别器 <c>task/save</c>）。</summary>
public sealed record SaveScheduledTaskCommand : ClientCommand
{
    public required ScheduledTaskInfo Task { get; init; }
}

/// <summary>删除指定定时任务（判别器 <c>task/delete</c>）。</summary>
public sealed record DeleteScheduledTaskCommand : ClientCommand
{
    public required string Id { get; init; }
}

/// <summary>手动立即执行指定定时任务（判别器 <c>task/run</c>）。</summary>
public sealed record RunScheduledTaskCommand : ClientCommand
{
    public required string Id { get; init; }
}

/// <summary>返回定时自动化任务清单（判别器 <c>task/listed</c>）。</summary>
public sealed record ScheduledTasksListedEvent : ServerEvent
{
    public required IReadOnlyList<ScheduledTaskInfo> Tasks { get; init; }
    public string? Error { get; init; }
}

// ─────────────────────────────────────────────────────────────
// Agent 预设（对齐 dsh 设置 → Agent 预设）
// ─────────────────────────────────────────────────────────────

/// <summary>可复用的 Agent 预设（系统提示词、默认模型、权限与子智能体策略）。</summary>
public sealed record AgentPresetInfo(
    string Id,
    string Name,
    string Description,
    string SystemPrompt,
    string? ModelId = null,
    string? PermissionKey = null,
    int? SubagentMaxDepth = null,
    int? SubagentMaxConcurrency = null,
    bool IsBuiltIn = false,
    bool IsActive = false);

/// <summary>获取全部 Agent 预设清单（判别器 <c>agent-preset/list</c>）。</summary>
public sealed record ListAgentPresetsCommand : ClientCommand;

/// <summary>创建或更新一个自定义 Agent 预设（判别器 <c>agent-preset/save</c>）。</summary>
public sealed record SaveAgentPresetCommand : ClientCommand
{
    public required AgentPresetInfo Preset { get; init; }
}

/// <summary>删除自定义 Agent 预设（判别器 <c>agent-preset/delete</c>）。</summary>
public sealed record DeleteAgentPresetCommand : ClientCommand
{
    public required string Id { get; init; }
}

/// <summary>激活指定 Agent 预设（判别器 <c>agent-preset/activate</c>；Id 为空则恢复默认无附加预设）。</summary>
public sealed record ActivateAgentPresetCommand : ClientCommand
{
    public string? Id { get; init; }
}

/// <summary>返回当前 Agent 预设清单与激活项（判别器 <c>agent-preset/listed</c>）。</summary>
public sealed record AgentPresetsListedEvent : ServerEvent
{
    public required IReadOnlyList<AgentPresetInfo> Presets { get; init; }
    public string? ActivePresetId { get; init; }
    public string? Error { get; init; }
}

// ─────────────────────────────────────────────────────────────
// 内置插件配置（对齐 dsh 四大官方内置插件：子智能体 / 网页搜索与获取 / Agent 循环 / 终端）
// ─────────────────────────────────────────────────────────────

/// <summary>内置插件 1：子智能体配置快照（对应 dsh <c>ui-settings-subagent</c>）。</summary>
public sealed record SubagentPluginConfig(
    int MaxDepth = 1,
    int DefaultMaxDepth = 1,
    bool MaxDepthOverridden = false,
    int MaxActive = 8,
    int DefaultMaxActive = 8,
    bool MaxActiveOverridden = false,
    string? DefaultModel = null,
    bool AllowModelSelection = false,
    IReadOnlyList<string>? AllowedModels = null);

/// <summary>内置插件 2：网页搜索与获取配置快照（对应 dsh <c>ui-settings-web-search</c>，绝不回显明文密钥）。</summary>
public sealed record WebSearchPluginConfig(
    string SearchProvider = "auto",
    int SearchCount = 10,
    int DefaultSearchCount = 10,
    bool SearchCountOverridden = false,
    string? SearchBaseUrl = null,
    bool HasSearchApiKey = false,
    string FetchProvider = "http",
    string? FetchBaseUrl = null,
    bool HasFetchApiKey = false);

/// <summary>内置插件 3：Agent 循环配置快照（对应 dsh <c>ui-settings-agent-loop</c>）。</summary>
public sealed record AgentLoopPluginConfig(
    int MaxParallelToolCalls = 10,
    int DefaultMaxParallelToolCalls = 10,
    bool MaxParallelOverridden = false);

/// <summary>内置插件 4：终端执行器配置快照（对应 dsh <c>ui-settings-shell</c>）。</summary>
public sealed record ShellPluginConfig(
    int TimeoutMs = 120_000,
    int DefaultTimeoutMs = 120_000,
    bool TimeoutMsOverridden = false,
    int MaxOutputBytes = 64_000,
    int DefaultMaxOutputBytes = 64_000,
    bool MaxOutputBytesOverridden = false);

/// <summary>四项内置插件与实验性插件配置总快照。</summary>
public sealed record BuiltInPluginsConfigSnapshot(
    SubagentPluginConfig Subagent,
    WebSearchPluginConfig WebSearch,
    AgentLoopPluginConfig AgentLoop,
    ShellPluginConfig Shell,
    IReadOnlyDictionary<string, bool>? ExperimentalFlags = null,
    string? ReasoningEffort = null,
    bool? AgentTeamEnabled = null);

/// <summary>子智能体局部更新载荷（字段为 null 表示不改；Clear* 为 true 表示恢复默认）。</summary>
public sealed record SubagentPluginUpdate(
    int? MaxDepth = null,
    bool ResetMaxDepth = false,
    int? MaxActive = null,
    bool ResetMaxActive = false,
    string? DefaultModel = null,
    bool ClearDefaultModel = false,
    bool? AllowModelSelection = null,
    IReadOnlyList<string>? AllowedModels = null);

/// <summary>网页搜索与获取局部更新载荷。</summary>
public sealed record WebSearchPluginUpdate(
    string? SearchProvider = null,
    int? SearchCount = null,
    bool ResetSearchCount = false,
    string? SearchBaseUrl = null,
    bool ClearSearchBaseUrl = false,
    string? SearchApiKey = null,
    bool ClearSearchApiKey = false,
    string? FetchProvider = null,
    string? FetchBaseUrl = null,
    bool ClearFetchBaseUrl = false,
    string? FetchApiKey = null,
    bool ClearFetchApiKey = false);

/// <summary>Agent 循环局部更新载荷。</summary>
public sealed record AgentLoopPluginUpdate(
    int? MaxParallelToolCalls = null,
    bool ResetMaxParallelToolCalls = false);

/// <summary>终端执行器局部更新载荷。</summary>
public sealed record ShellPluginUpdate(
    int? TimeoutMs = null,
    bool ResetTimeoutMs = false,
    int? MaxOutputBytes = null,
    bool ResetMaxOutputBytes = false);

/// <summary>读取四项内置插件配置（判别器 <c>builtin-plugins/get</c>）。</summary>
public sealed record GetBuiltInPluginsConfigCommand : ClientCommand;

/// <summary>保存某一项或多项内置/实验性插件配置并热生效（判别器 <c>builtin-plugins/update</c>）。</summary>
public sealed record UpdateBuiltInPluginsConfigCommand : ClientCommand
{
    public SubagentPluginUpdate? Subagent { get; init; }
    public WebSearchPluginUpdate? WebSearch { get; init; }
    public AgentLoopPluginUpdate? AgentLoop { get; init; }
    public ShellPluginUpdate? Shell { get; init; }
    public IReadOnlyDictionary<string, bool>? ExperimentalFlags { get; init; }
    /// <summary>推理等级（low / medium / high / xhigh / max；空串表示恢复默认）。</summary>
    public string? ReasoningEffort { get; init; }
    /// <summary>智能体团队协作模式开关。</summary>
    public bool? AgentTeamEnabled { get; init; }
}

/// <summary>返回当前生效的四项内置插件与实验性插件配置快照（判别器 <c>builtin-plugins/config</c>）。</summary>
public sealed record BuiltInPluginsConfigEvent : ServerEvent
{
    public required BuiltInPluginsConfigSnapshot Config { get; init; }
    public bool Saved { get; init; }
    public string? Error { get; init; }
}

/// <summary>导入会话导出 ZIP 包到指定工作区（判别器 <c>session/import</c>，实验性插件「会话导入」）。</summary>
public sealed record ImportSessionsCommand : ClientCommand
{
    public required string ZipPath { get; init; }
    public required string Workspace { get; init; }
}

/// <summary>会话导入结果事件（判别器 <c>session/imported</c>）。</summary>
public sealed record SessionsImportedEvent : ServerEvent
{
    public int ImportedCount { get; init; }
    public IReadOnlyList<string> SessionIds { get; init; } = [];
    public string? Error { get; init; }
}

/// <summary>导出指定会话的日志压缩包（ZIP）或原始 JSONL（判别器 <c>session/export-log</c>，对齐 DSH「下载 Session 日志」）。</summary>
public sealed record ExportSessionLogCommand : ClientCommand
{
    public required string SessionId { get; init; }
    /// <summary>导出格式：<c>"zip"</c>（默认，对齐 DSH）或 <c>"jsonl"</c>。</summary>
    public string Format { get; init; } = "zip";
}

/// <summary>导出的会话日志事件（判别器 <c>session/log-exported</c>）。</summary>
public sealed record SessionLogExportedEvent : ServerEvent
{
    public required string SessionId { get; init; }
    public required string FileName { get; init; }
    public string? Content { get; init; }
    /// <summary>当导出为 ZIP 压缩包时携带 Base64 编码的完整 ZIP 字节。</summary>
    public string? ZipBase64 { get; init; }
    /// <summary>ZIP 压缩包内包含的文件条目数。</summary>
    public int ArchiveEntryCount { get; init; }
    public string? Error { get; init; }
}

/// <summary>Host 端会话全文搜索命中项（对齐 DSH <c>SessionSearchResultItem</c>）。</summary>
public sealed record SessionSearchHit(string SessionId, string Snippet);

/// <summary>请求 Host 检索历史会话正文内容（判别器 <c>session/search</c>，对齐 DSH <c>session.search</c>）。</summary>
public sealed record SearchSessionsCommand : ClientCommand
{
    public required string Query { get; init; }
    public int Limit { get; init; } = 20;
}

/// <summary>Host 端历史会话全文搜索结果（判别器 <c>session/searched</c>）。</summary>
public sealed record SessionsSearchedEvent : ServerEvent
{
    public required string Query { get; init; }
    public IReadOnlyList<SessionSearchHit> Hits { get; init; } = [];
    public bool HasMore { get; init; }
}

/// <summary>Project decision content and evidence, independently versioned from preference memory.</summary>
public sealed record ProjectDecisionDraft(string Title, string Decision, string Rationale,
    string SourceReference, string SourceExcerpt);

public sealed record ProjectDecisionInfo(string DecisionId, int Revision, string Workspace,
    ProjectDecisionDraft Content, string State, DateTimeOffset CreatedAt, string? ApprovedBy,
    DateTimeOffset? SourceVerifiedAt);

/// <summary>Operations are list, history, save, approve, and revoke. Mutations require the latest expected revision.</summary>
public sealed record ProjectMemoryCommand : ClientCommand
{
    public required string Workspace { get; init; }
    public string Operation { get; init; } = "list";
    public string? DecisionId { get; init; }
    public int ExpectedRevision { get; init; }
    public ProjectDecisionDraft? Draft { get; init; }
}

public sealed record ProjectMemoriesEvent : ServerEvent
{
    public required string Workspace { get; init; }
    public required IReadOnlyList<ProjectDecisionInfo> Items { get; init; }
    public IReadOnlyList<ProjectDecisionInfo>? History { get; init; }
    public string? SelectedDecisionId { get; init; }
    public string? Error { get; init; }
}

public sealed record HandoffSourceInfo(string Reference, string Excerpt, DateTimeOffset? VerifiedAt = null);
public sealed record HandoffCheckInfo(string Command, string Status, HandoffSourceInfo? Evidence = null);
public sealed record HandoffDecisionInfo(string DecisionId, int Revision);
public sealed record HandoffContentInfo(string SourceSessionId, string Goal, IReadOnlyList<string> CompletionCriteria,
    string Progress, IReadOnlyList<HandoffCheckInfo> Checks, IReadOnlyList<string> RemainingWork,
    IReadOnlyList<string> Blockers, string NextStep, IReadOnlyList<HandoffDecisionInfo> Decisions,
    IReadOnlyList<HandoffSourceInfo> Sources, IReadOnlyList<string> ReferencedFiles);
public sealed record HandoffEntryInfo(string HandoffId, int Revision, string Workspace, string State,
    HandoffContentInfo Content, string? HeadCommit, string? Branch, DateTimeOffset CapturedAt,
    IReadOnlyList<string> Files, DateTimeOffset CreatedAt);
public sealed record HandoffInspectionInfo(IReadOnlyList<string> Differences, IReadOnlyList<string> Warnings,
    string ReviewToken);

/// <summary>Operations: list, prepare, load, save-draft, commit, inspect, resume.</summary>
public sealed record TaskHandoffCommand : ClientCommand
{
    public required string Workspace { get; init; }
    public string Operation { get; init; } = "list";
    public string? SourceSessionId { get; init; }
    public string? HandoffId { get; init; }
    public int Revision { get; init; }
    public HandoffContentInfo? Content { get; init; }
    public string? ReviewToken { get; init; }
    public bool AcceptDifferences { get; init; }
}
public sealed record TaskHandoffsEvent : ServerEvent
{
    public required string Workspace { get; init; }
    public required IReadOnlyList<HandoffEntryInfo> Items { get; init; }
    public HandoffEntryInfo? Selected { get; init; }
    public HandoffInspectionInfo? Inspection { get; init; }
    public string? Error { get; init; }
}


public sealed record ContextHandoffReference(string HandoffId, int Revision);
public sealed record TaskContextPolicyInfo(IReadOnlyList<ContextHandoffReference> Handoffs, IReadOnlyList<string> ExcludedKeys, int MaxChars = 8000)
{
    /// <summary>Resume sessions must retain every associated handoff in the actual prompt until explicitly reconfigured.</summary>
    public bool RequireHandoffs { get; init; }
}
public sealed record ContextSourceInfo(string Reference, string Excerpt);
public sealed record ContextMaterialInfo(string Key, string Kind, string Id, int Revision, string Title,
    string Text, IReadOnlyList<ContextSourceInfo> Sources, string? Review, bool Truncated);
public sealed record ContextOmissionInfo(string Key, string Reason);
/// <summary>Session-scoped explicit associations and exclusions. Preview never becomes a cached model input.</summary>
public sealed record TaskContextCommand : ClientCommand
{
    public required string SessionId { get; init; }
    public required string Workspace { get; init; }
    public string Query { get; init; } = "";
    public IReadOnlyList<ContextHandoffReference> Handoffs { get; init; } = [];
    public IReadOnlyList<string> ExcludedKeys { get; init; } = [];
    public int MaxChars { get; init; } = 8000;
}
public sealed record TaskContextEvent : ServerEvent
{
    /// <summary>True only after a successful preview atomically commits its policy; false means unchanged.</summary>
    public bool? ConfigurationApplied { get; init; }
    public required string SessionId { get; init; }
    public required string Workspace { get; init; }
    public string? TurnId { get; init; }
    public string State { get; init; } = "preview";
    public IReadOnlyList<ContextMaterialInfo> Items { get; init; } = [];
    public IReadOnlyList<ContextOmissionInfo> Omissions { get; init; } = [];
    public IReadOnlyList<ContextHandoffReference> Handoffs { get; init; } = [];
    public IReadOnlyList<string> ExcludedKeys { get; init; } = [];
    public int UsedChars { get; init; }
    public int MaxChars { get; init; } = 8000;
    public string? Error { get; init; }
}

// ─────────────────────────────────────────────────────────────
// DSH 插件生态兼容（L1 format:1 插件市场索引 + L1/L2 包管理与 Sidecar 状态）
// ─────────────────────────────────────────────────────────────

/// <summary>DSH 索引声明的分类或标签项（已按请求语言本地化）。</summary>
public sealed record DshMarketDeclaration(string Id, string Title);

/// <summary>DSH 索引声明的排序键（已按请求语言本地化）。</summary>
public sealed record DshMarketSortKey(string Id, string Title, string Order);

/// <summary>DSH 插件版本的安装来源（npm 或固定 commit 的 git）。</summary>
public sealed record DshMarketSourceInfo(
    string Type,
    string? Registry = null,
    string? Url = null,
    string? Commit = null,
    string? Path = null);

/// <summary>可直接交给包管理器安装的精确参数。</summary>
public sealed record DshMarketInstallTarget(string Spec, string? Registry = null);

/// <summary>DSH 插件仓库展示链接（仅展示，不作为安装源）。</summary>
public sealed record DshMarketRepositoryInfo(string Url, string? Directory = null);

/// <summary>DSH 市场插件的一个可安装版本。</summary>
public sealed record DshMarketVersionInfo(
    string Version,
    long PublishTimestamp,
    DshMarketSourceInfo Source,
    string? EnginesDsh,
    bool Compatible,
    string? CompatibilityReason,
    DshMarketInstallTarget Install);

/// <summary>DSH 市场索引中的一条插件记录（已本地化并标注本机安装状态）。</summary>
public sealed record DshMarketPluginInfo(
    string Name,
    string Title,
    string? Description,
    string? Icon,
    string? Author,
    string? Homepage,
    DshMarketRepositoryInfo? Repository,
    string? Category,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<string> Labels,
    IReadOnlyDictionary<string, double>? SortKeys,
    string? DefaultVersion,
    string InstallationStatus,
    string? InstalledVersion,
    IReadOnlyList<DshMarketVersionInfo> Versions);

/// <summary>已配置的一个 DSH 索引源摘要。</summary>
public sealed record DshMarketIndexSummary(
    string Url,
    string? Title,
    string? Description,
    DateTimeOffset? FetchedAt,
    string? Error,
    int PluginCount);

/// <summary>DSH 插件运行时环境与 Sidecar 诊断摘要。</summary>
public sealed record DshEnvironmentStatus(
    bool NodeAvailable,
    string? NodeVersion,
    bool PnpmAvailable,
    string? PnpmVersion,
    bool GitAvailable,
    string ProfileDirectory,
    string SidecarState,
    string? SidecarError = null,
    string? ClientHostUrl = null);

/// <summary>DSH 组合包（bundle）内声明的一条 Cordis 插件行运行状态。</summary>
public sealed record DshBundleRowInfo(
    string RowId,
    string ModuleName,
    string Status,
    string? Title = null,
    string? Diagnostic = null,
    IReadOnlyList<string>? MissingServices = null,
    string? Description = null,
    string? Icon = null);

/// <summary>DSH 客户端插件在 <c>lib/client.js</c> 中声明的前端槽位元数据。</summary>
public sealed record DshClientSlotInfo(
    string SlotName,
    string Id,
    string? Label = null,
    int Order = 100);

/// <summary>已安装或声明在 Profile 中的 DSH 组合包（bundle）。</summary>
public sealed record DshBundleInfo(
    string Name,
    string? Version,
    string? Title,
    string? Description,
    string? Icon,
    string? Source,
    bool Enabled,
    bool Installed,
    string Status,
    string? Error,
    int ToolCount,
    int SkillCount,
    int CommandCount,
    IReadOnlyList<DshBundleRowInfo> Rows,
    int ProjectionCount = 0,
    int RouteCount = 0,
    bool HasClientBundle = false,
    string? ReadmeMarkdown = null,
    string? PackageDir = null,
    bool HasBundleConfig = false,
    IReadOnlyList<DshClientSlotInfo>? ClientSlots = null);

/// <summary>安装前预览（inspect）返回的目标信息。</summary>
public sealed record DshBundleInspection(
    string Spec,
    string SpecKind,
    string? Name,
    string? Version,
    string? Description,
    bool IsBundle,
    string? Registry,
    bool Compatible,
    string? EnginesDsh,
    string? Problem,
    string? Diagnostic,
    IReadOnlyList<string>? CheckedRegistries = null);

// ── DSH 市场命令与事件 ────────────────────────────────────────

public sealed record ListDshMarketIndexesCommand : ClientCommand
{
    public string Language { get; init; } = "zh";
}

public sealed record SetDshMarketIndexesCommand : ClientCommand
{
    public required IReadOnlyList<string> Urls { get; init; }
    public string Language { get; init; } = "zh";
}

public sealed record DshMarketIndexesListedEvent : ServerEvent
{
    public required IReadOnlyList<DshMarketIndexSummary> Indexes { get; init; }
    public string? Error { get; init; }
}

public sealed record SearchDshMarketCommand : ClientCommand
{
    public required string IndexUrl { get; init; }
    public string? Text { get; init; }
    public string? Category { get; init; }
    public IReadOnlyList<string>? Labels { get; init; }
    public string Sort { get; init; } = "index";
    public string? SortOrder { get; init; }
    public int Offset { get; init; }
    public int Limit { get; init; } = 30;
    public bool Refresh { get; init; }
    public string Language { get; init; } = "zh";
}

public sealed record DshMarketSearchResultEvent : ServerEvent
{
    public required string IndexUrl { get; init; }
    public string? IndexTitle { get; init; }
    public string? IndexDescription { get; init; }
    public DateTimeOffset? FetchedAt { get; init; }
    public IReadOnlyList<DshMarketDeclaration> Categories { get; init; } = [];
    public IReadOnlyList<DshMarketDeclaration> Labels { get; init; } = [];
    public IReadOnlyList<DshMarketSortKey> SortKeys { get; init; } = [];
    public IReadOnlyList<DshMarketPluginInfo> Plugins { get; init; } = [];
    public int Total { get; init; }
    public int? NextOffset { get; init; }
    public string? Error { get; init; }
}

public sealed record ReadDshMarketDetailCommand : ClientCommand
{
    public required string IndexUrl { get; init; }
    public required string Name { get; init; }
    public required string Version { get; init; }
    public string Language { get; init; } = "zh";
    public bool Refresh { get; init; }
}

public sealed record DshMarketDetailEvent : ServerEvent
{
    public required string Name { get; init; }
    public required string Version { get; init; }
    public string Status { get; init; } = "none";
    public string? Origin { get; init; }
    public string? Markdown { get; init; }
    public string? Error { get; init; }
}

// ── DSH 包管理命令与事件 ──────────────────────────────────────

public sealed record ListDshBundlesCommand : ClientCommand
{
    public string Language { get; init; } = "zh";
}

public sealed record DshBundlesListedEvent : ServerEvent
{
    public required IReadOnlyList<DshBundleInfo> Bundles { get; init; }
    public required DshEnvironmentStatus Environment { get; init; }
    public string? Error { get; init; }
}

public sealed record InspectDshBundleCommand : ClientCommand
{
    public required string Spec { get; init; }
    public string? Registry { get; init; }
}

public sealed record DshBundleInspectedEvent : ServerEvent
{
    public required DshBundleInspection Inspection { get; init; }
}

public sealed record InstallDshBundleCommand : ClientCommand
{
    public required string Spec { get; init; }
    public string? Registry { get; init; }
    public bool Enabled { get; init; } = true;
    public string? ExpectedName { get; init; }
    public string? ExpectedVersion { get; init; }
    /// <summary>是否为更新已安装组合包（走 checking → removing → installing → restoring 步骤流并回报 Stage="update"）。</summary>
    public bool IsUpdate { get; init; }
}

public sealed record CancelDshInstallCommand : ClientCommand
{
    public required string TargetRequestId { get; init; }
}

public sealed record DshInstallProgressEvent : ServerEvent
{
    public required string TargetRequestId { get; init; }
    public required string Stage { get; init; }
    public string? LogChunk { get; init; }
    public string? Registry { get; init; }
}

public sealed record ToggleDshBundleCommand : ClientCommand
{
    public required string Name { get; init; }
    public required bool Enabled { get; init; }
}

public sealed record RemoveDshBundleCommand : ClientCommand
{
    public required string Name { get; init; }
}

public sealed record SetDshVersionExemptionCommand : ClientCommand
{
    public required string PackageName { get; init; }
    public required string PackageVersion { get; init; }
    public required bool Enabled { get; init; }
    public bool AcceptRisk { get; init; }
}

public sealed record DshBundleChangedEvent : ServerEvent
{
    public required string Stage { get; init; }
    public required string Target { get; init; }
    public bool Changed { get; init; }
    public required string Application { get; init; }
    public string? BundleName { get; init; }
    public string? Version { get; init; }
    public string? ErrorCode { get; init; }
    public string? Error { get; init; }
    public string? Output { get; init; }
    public IReadOnlyList<DshBundleInfo>? Bundles { get; init; }
    public DshEnvironmentStatus? Environment { get; init; }
}

/// <summary>查询已安装 DSH npm 组合包的可用新版本（对齐 DSH <c>VersionSection</c>，判别器 <c>dsh-plugin/versions-check</c>）。</summary>
public sealed record CheckDshBundleVersionsCommand : ClientCommand
{
    public required string PackageName { get; init; }
}

/// <summary>npm 源上单个可用版本条目。</summary>
public sealed record DshBundleVersionEntry(
    string Version,
    DateTimeOffset? PublishedAt,
    bool Prerelease,
    string? Deprecated,
    bool HasBundle,
    IReadOnlyList<string> Tags);

/// <summary>DSH 组合包版本检查结果（判别器 <c>dsh-plugin/versions</c>）。</summary>
public sealed record DshBundleVersionsEvent : ServerEvent
{
    public required string PackageName { get; init; }
    public string? InstalledVersion { get; init; }
    public string? Registry { get; init; }
    public DateTimeOffset CheckedAt { get; init; }
    public IReadOnlyList<DshBundleVersionEntry> NewerVersions { get; init; } = [];
    public string? Error { get; init; }
}

/// <summary>调用 Sidecar 中由 DSH 插件通过 ctx.connection.fetch.register 注册的 HTTP 路由。</summary>
public sealed record InvokeDshRouteCommand : ClientCommand
{
    public required string RoutePath { get; init; }
    public string HttpMethod { get; init; } = "POST";
    public string? BodyJson { get; init; }
}

/// <summary>DSH 插件路由调用的响应。</summary>
public sealed record DshRouteResponseEvent : ServerEvent
{
    public required string RoutePath { get; init; }
    public int Status { get; init; }
    public bool Ok { get; init; }
    public string? BodyJson { get; init; }
    public string? Error { get; init; }
}

/// <summary>手动触发会话上下文压缩（对应 <c>/compact</c>，判别器 <c>session/compact</c>）。</summary>
public sealed record CompactSessionCommand : ClientCommand
{
    public required string SessionId { get; init; }
    /// <summary>可选压缩焦点说明（如“保留重构方案与接口契约”）。</summary>
    public string? Instruction { get; init; }
}

/// <summary>手动上下文压缩结果事件（判别器 <c>session/compacted</c>）。</summary>
public sealed record SessionCompactedEvent : ServerEvent
{
    public required string SessionId { get; init; }
    public bool Applied { get; init; }
    public int RemovedMessages { get; init; }
    public int EstimatedTokensBefore { get; init; }
    public int EstimatedTokensAfter { get; init; }
    public string? Summary { get; init; }
    public string? Diagnostic { get; init; }
    public string? Error { get; init; }
}

/// <summary>请求翻译展开的思考过程文本（对应 DSH <c>cot-translation</c>，判别器 <c>cot/translate</c>）。</summary>
public sealed record TranslateTextCommand : ClientCommand
{
    public required string SessionId { get; init; }
    public required string ItemId { get; init; }
    public required string Text { get; init; }
    /// <summary>目标语言标签（默认 <c>zh-Hans</c>）。</summary>
    public string TargetLanguage { get; init; } = "zh-Hans";
    /// <summary>翻译通道：<c>auto</c>（默认 Bing → Google → 模型）、<c>bing</c>、<c>google</c> 或 <c>llm</c>。</summary>
    public string Provider { get; init; } = "auto";
}

/// <summary>思考过程翻译结果事件（判别器 <c>cot/translated</c>）。</summary>
public sealed record TextTranslatedEvent : ServerEvent
{
    public required string SessionId { get; init; }
    public required string ItemId { get; init; }
    public string? TranslatedText { get; init; }
    public string? Provider { get; init; }
    public string? TargetLanguage { get; init; }
    public bool FromCache { get; init; }
    public string? Error { get; init; }
}

// ─────────────────────────────────────────────────────────────
// 语音输入（voice-input：macOS 原生语音 / SenseVoice ONNX / 云端 Whisper）
// ─────────────────────────────────────────────────────────────

/// <summary>查询语音输入当前配置、模型缓存与权限就绪状态（判别器 <c>voice/status</c>）。</summary>
public sealed record GetVoiceStatusCommand : ClientCommand;

/// <summary>更新语音输入配置（识别引擎、语言、下载源、云端 Whisper 参数，判别器 <c>voice/config</c>）。</summary>
public sealed record UpdateVoiceConfigCommand : ClientCommand
{
    public string? Provider { get; init; }
    public string? Language { get; init; }
    public string? ModelOrigin { get; init; }
    public string? CloudEndpoint { get; init; }
    public string? CloudModel { get; init; }
    public string? CloudApiKey { get; init; }
}

/// <summary>按需准备/下载本地 SenseVoice ONNX + Silero VAD 模型并校验 SHA-256（判别器 <c>voice/prepare</c>）。</summary>
public sealed record PrepareVoiceModelCommand : ClientCommand
{
    public string? ModelOrigin { get; init; }
}

/// <summary>取消进行中的语音模型下载准备任务（判别器 <c>voice/cancel-prepare</c>）。</summary>
public sealed record CancelVoicePrepareCommand : ClientCommand;

/// <summary>提交一段 16kHz PCM WAV 录音进行转写（判别器 <c>voice/transcribe</c>）。</summary>
public sealed record TranscribeVoiceCommand : ClientCommand
{
    public required string SessionId { get; init; }
    public required string AudioBase64 { get; init; }
    public string? Language { get; init; }
    public string? Provider { get; init; }
}

/// <summary>语音输入状态、准备进度与权限快照事件（判别器 <c>voice/status-changed</c>）。</summary>
public sealed record VoiceStatusEvent : ServerEvent
{
    public required string Provider { get; init; }
    public required string Language { get; init; }
    public required string ModelOrigin { get; init; }
    public string? CloudEndpoint { get; init; }
    public string? CloudModel { get; init; }
    public bool HasCloudApiKey { get; init; }
    public bool Ready { get; init; }
    public bool Preparing { get; init; }
    public double PrepareProgress { get; init; }
    public string? PrepareMessage { get; init; }
    public string? MicPermission { get; init; }
    public string? SpeechPermission { get; init; }
    public bool SenseVoiceModelsCached { get; init; }
    public string? Error { get; init; }
}

/// <summary>语音转写结果事件（判别器 <c>voice/transcribed</c>）。</summary>
public sealed record VoiceTranscribedEvent : ServerEvent
{
    public required string SessionId { get; init; }
    public string? Text { get; init; }
    public string? Provider { get; init; }
    public string? Language { get; init; }
    public long DurationMs { get; init; }
    public string? Error { get; init; }
}

// ─────────────────────────────────────────────────────────────
// 原生桌面操控（computer-use：macOS DougongComputerUse.app + 双层权限）
// ─────────────────────────────────────────────────────────────

/// <summary>已授权由 Computer Use 操控的应用记录。</summary>
public sealed record CuaAppAuthorizationInfo(
    string BundleId,
    string AppName,
    string Scope,
    DateTimeOffset GrantedAt);

/// <summary>只读查询 macOS 辅助功能/屏幕录制权限与已授权应用清单（判别器 <c>cua/status</c>）。</summary>
public sealed record GetCuaStatusCommand : ClientCommand
{
    public bool IncludeRunningApps { get; init; }
}

public sealed record CuaRunningAppInfo(string BundleId, string AppName);

/// <summary>打开 macOS 系统设置对应隐私授权面板（判别器 <c>cua/open-privacy</c>）。</summary>
public sealed record OpenCuaPrivacySettingsCommand : ClientCommand
{
    /// <summary><c>accessibility</c> 或 <c>screen_recording</c>。</summary>
    public required string Pane { get; init; }
}

/// <summary>授予或撤销对特定外部应用的 Computer Use 操控授权（判别器 <c>cua/set-app-auth</c>）。</summary>
public sealed record SetCuaAppAuthorizationCommand : ClientCommand
{
    public required string BundleId { get; init; }
    public string? AppName { get; init; }
    public bool Authorized { get; init; }
}

/// <summary>Computer Use 权限、Helper 状态与已授权应用清单事件（判别器 <c>cua/status-changed</c>）。</summary>
public sealed record CuaStatusEvent : ServerEvent
{
    public bool Supported { get; init; }
    public required string Platform { get; init; }
    public bool HelperReady { get; init; }
    public string? HelperBundlePath { get; init; }
    public bool AccessibilityGranted { get; init; }
    public bool ScreenRecordingGranted { get; init; }
    public IReadOnlyList<CuaRunningAppInfo> RunningApps { get; init; } = [];
    public IReadOnlyList<CuaAppAuthorizationInfo> AuthorizedApps { get; init; } = [];
    public string? Error { get; init; }
}

// ─────────────────────────────────────────────────────────────
// Auto Harness 审阅、显式激活门禁与 agent-plugin.v1 运行时状态（SDK 0.3.0-alpha.4）
// ─────────────────────────────────────────────────────────────

/// <summary>只读查询 Auto Harness 调度统计、待审脱敏工单、能力包与已加载 agent-plugin.v1 状态（判别器 <c>harness/overview</c>）。</summary>
public sealed record GetHarnessOverviewCommand : ClientCommand;

/// <summary>显式人工审阅操作：运行调度、切换语义诊断、初始化基线、评测候选、拒绝工单、批准并经宿主门禁激活、回滚能力包、恢复中断认领、发起演练或提交 Draft PR（判别器 <c>harness/review</c>）。</summary>
public sealed record ReviewHarnessCommand : ClientCommand
{
    /// <summary><c>run-intake</c> | <c>toggle-semantic-diagnosis</c> | <c>init-bundle</c> | <c>evaluate-candidate</c> | <c>approve-activate</c> | <c>reject-work-order</c> | <c>rollback-bundle</c> | <c>recover-cluster</c> | <c>launch-campaign</c> | <c>deliver-pr</c>。</summary>
    public required string Action { get; init; }
    public string? TargetId { get; init; }
    public string? VersionHash { get; init; }
    public string? Reason { get; init; }
    /// <summary><c>agentic-patch</c>、<c>meta-harness</c> 或 <c>executable-plugin</c>（仅 <c>launch-campaign</c> 使用）。</summary>
    public string? CampaignKind { get; init; }
    public string? RepositoryPath { get; init; }
    /// <summary>可选：显式指定隔离仓库允许修改的相对文件路径清单（提供后触发真实隔离战役）。</summary>
    public IReadOnlyList<string>? AllowedFiles { get; init; }
    /// <summary>可选：显式指定基线失败/候选通过的校验命令（如 <c>python3 test_calc.py</c>）。</summary>
    public string? CheckCommand { get; init; }
    /// <summary>可选：先于回归校验执行的构建命令（如 <c>dotnet build -c Release</c>）。</summary>
    public string? BuildCommand { get; init; }
    /// <summary>可选：基线失败摘要说明。</summary>
    public string? FailureSummary { get; init; }
    /// <summary>可选：多候选帕累托锦标赛候选数（默认 1，最大 5）。</summary>
    public int? CandidateCount { get; init; }
    /// <summary>可选：仅 <c>executable-plugin</c> 战役使用，目标能力包名（kebab-case）。</summary>
    public string? BundleName { get; init; }
    /// <summary>可选：仅 <c>executable-plugin</c> 战役使用，相对产物目录（如 <c>bin/Release/net11.0</c>）。</summary>
    public string? ArtifactDirectory { get; init; }
    /// <summary>可选：仅 <c>executable-plugin</c> 战役使用，入口程序集文件名（如 <c>MyPlugin.dll</c>）。</summary>
    public string? EntryPoint { get; init; }
    /// <summary>可选：仅 <c>executable-plugin</c> 战役使用，打包文件列表。</summary>
    public IReadOnlyList<string>? ArtifactFiles { get; init; }
    /// <summary>可选：仅 <c>deliver-pr</c> 使用，GitHub 目标仓库（<c>owner/repo</c>）。</summary>
    public string? GitHubRepository { get; init; }
    /// <summary>可选：仅 <c>deliver-pr</c> 使用，基础分支名（默认 <c>main</c>）。</summary>
    public string? BaseBranch { get; init; }
    /// <summary>可选：仅 <c>toggle-semantic-diagnosis</c> 使用，显式开关值（省略则取反）。</summary>
    public bool? EnableSemanticDiagnosis { get; init; }
}

/// <summary>一条已脱敏的跨会话聚类待审工单。</summary>
public sealed record HarnessWorkOrderInfo(
    string ClusterId,
    string Lane,
    string Route,
    string Signal,
    int Sessions,
    int WorkItemCount,
    string Status,
    string DeliveryLocation,
    IReadOnlyList<string> FailureSummaries,
    IReadOnlyList<string> DraftTaskPrompts,
    string? ReviewNote = null);

/// <summary>一条能力包版本或已激活能力包摘要。</summary>
public sealed record HarnessBundleInfo(
    string Name,
    string ContentHash,
    int ByteLength,
    bool IsActive,
    long ActiveRevision,
    string? ActivationReason,
    DateTimeOffset? ActivatedAt,
    string? ExtensionContract,
    string? ExtensionPackageHash,
    bool HasPreviousVersion,
    bool CanActivate,
    string? CandidateCampaignId,
    bool CanEvaluate = false,
    bool NeedsBaselineInit = false,
    string? EvaluationStatus = null);

/// <summary>一个已在会话运行时挂载的 <c>agent-plugin.v1</c> 插件实例摘要（默认进程外 Worker 隔离）。</summary>
public sealed record HarnessActivePluginInfo(
    string SessionId,
    string BundleName,
    string BundleHash,
    string PluginName,
    string PackageHash,
    IReadOnlyList<string> ToolIds,
    int InterceptorCount,
    bool HasUserContextProvider,
    string IsolationMode = "OutOfProcessWorker",
    int? WorkerProcessId = null);

/// <summary>一条来自 E1 <c>HarnessReflectionLedger</c> 的脱敏反思教训摘要。</summary>
public sealed record HarnessReflectionSummaryInfo(
    string ScopeKey,
    string CampaignId,
    string Stage,
    bool Succeeded,
    string Hypothesis,
    string FailureSummary,
    DateTimeOffset RecordedAt);

/// <summary>一条显式人工登记或真实执行的 AgenticPatchCampaign / MetaHarnessCampaign / ExecutablePlugin 记录。</summary>
public sealed record HarnessCampaignRecordInfo(
    string Id,
    string ClusterId,
    string Kind,
    string Status,
    string Reason,
    string? RepositoryPath,
    DateTimeOffset CreatedAt,
    string? OutputLocation = null,
    string? Detail = null,
    string? PullRequestUrl = null);

/// <summary>Auto Harness 审阅面板总览与操作结果（判别器 <c>harness/overview-result</c>）。</summary>
public sealed record HarnessOverviewEvent : ServerEvent
{
    public bool Enabled { get; init; }
    public required string State { get; init; }
    public int IntakeRuns { get; init; }
    public int IntakeSessions { get; init; }
    public int WorkItems { get; init; }
    public int Clusters { get; init; }
    public int Dispatched { get; init; }
    public int DraftTasks { get; init; }
    public int PluginAutoRollbacks { get; init; }
    public int ReflectionScopes { get; init; }
    public bool SemanticDiagnosisEnabled { get; init; }
    public string IsolationMode { get; init; } = "OutOfProcessWorker";
    public string ActivationGate { get; init; } = "host-approval-required";
    public string ExtensionContract { get; init; } = "agent-plugin.v1";
    public DateTimeOffset? LastRunUtc { get; init; }
    public IReadOnlyList<HarnessWorkOrderInfo> WorkOrders { get; init; } = [];
    public IReadOnlyList<HarnessBundleInfo> Bundles { get; init; } = [];
    public IReadOnlyList<HarnessActivePluginInfo> ActivePlugins { get; init; } = [];
    public IReadOnlyList<HarnessCampaignRecordInfo> Campaigns { get; init; } = [];
    public IReadOnlyList<HarnessReflectionSummaryInfo> Reflections { get; init; } = [];
    public string? Message { get; init; }
    public string? Error { get; init; }
}
