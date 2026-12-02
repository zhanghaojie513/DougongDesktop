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
        var sample = JsonSerializer.Serialize(
            new SwitchPermissionPresetCommand
            {
                RequestId = "probe",
                SessionId = "probe",
                Key = "probe",
            },
            typeof(ClientCommand),
            Json);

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
[JsonConverter(typeof(JsonStringEnumConverter<WorkspaceFileChangeKind>))]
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
    string? Truncated = null);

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
[JsonConverter(typeof(JsonStringEnumConverter<GoalPhaseKind>))]
public enum GoalPhaseKind
{
    Active,
    Paused,
    Blocked,
    Complete,
}

/// <summary>客户端对目标条带发起的控制动作。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GoalCommandAction>))]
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
[JsonConverter(typeof(JsonStringEnumConverter<BackgroundJobState>))]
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

/// <summary>从已有会话复制出独立分支会话（判别器 <c>session/branch</c>）。</summary>
public sealed record BranchSessionCommand : ClientCommand
{
    public required string SessionId { get; init; }
    public string? Title { get; init; }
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

    // 上下文构成估算
    public int? SystemPromptTokens { get; init; }
    public int? ToolDefinitionTokens { get; init; }
    public int? MessageTokens { get; init; }
    public int? EstimatedContextTokens { get; init; }
    public int? VerifiedInputTokens { get; init; }
    public int? ContextWindowTokens { get; init; }
    public double? WindowRatio { get; init; }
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
    string? LastStatus = null);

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
