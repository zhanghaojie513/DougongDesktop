using System.Text.Json;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Hosting;
using DougongDesktop.Ipc;
using Microsoft.Extensions.AI;
using SessionSummary = DougongDesktop.Ipc.SessionSummary;

namespace DougongDesktop.Framework;

/// <summary>
/// 引擎配置。来自环境变量或界面设置，不写死在代码里。
/// </summary>
public sealed record EngineOptions
{
    public required string BaseUrl { get; init; }
    public required string Model { get; init; }
    public string? ApiKey { get; init; }
    public ChatProtocol Protocol { get; init; } = ChatProtocol.OpenAiChatCompletions;

    /// <summary>
    /// Anthropic 兼容层的端点路径覆盖。仅对 <see cref="ChatProtocol.AnthropicMessages"/> 有效。
    /// </summary>
    /// <remarks>
    /// 留 null 时用 SDK 默认的 <c>/v1/messages</c>，多数端点如此。
    /// <para>
    /// 什么时候要设：base 地址与服务端实际路径拼不上时。例如
    /// base = <c>https://api.minimaxi.com/anthropic</c>，服务端要 <c>/anthropic/v1/messages</c>
    /// —— 拼出来正好对，所以**不用改**。只有服务端要求别的前缀时才设。
    /// </para>
    /// </remarks>
    public string? MessagesPath { get; init; }
    public string SessionDirectory { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".dougong-desktop", "sessions");
    public string Workspace { get; init; } = Environment.CurrentDirectory;

    /// <summary>
    /// 模型的最大上下文窗口（token）。
    /// </summary>
    /// <remarks>
    /// <b>为什么没有固定默认值</b>：当前主流窗口跨度从 32k 到 1M，30 倍差距。
    /// 给固定默认值必然错一半，而且两个方向的代价不对称——
    /// 填小了会过早压缩（静默浪费可用上下文），填大了压缩永不触发（真溢出报错）。
    /// <para>
    /// 取值走 <see cref="ReadContextWindow"/> 的三层：显式配置 → SDK 能力表
    /// → SDK 的估算回退（262144）。<b>不再有手写的按名推断表</b>——
    /// 它曾把 deepseek 一律判成 128k，而真实值是 1M，差 8 倍。
    /// </para>
    /// </remarks>
    public int ContextWindowTokens { get; init; }

    /// <summary>子智能体最大委派深度（1..5，默认 3）。</summary>
    public int SubagentMaxDepth { get; init; } = 3;

    /// <summary>子智能体最大并行数（1..8，默认 4）。</summary>
    public int SubagentMaxConcurrency { get; init; } = 4;

    /// <summary>API Key 来源标识（"local" / "env" / "none"）。</summary>
    public string ApiKeySource { get; init; } = "none";

    /// <summary>当前生效的提供商标识（如 deepseek / openai / anthropic / custom）。</summary>
    public string? ProviderId { get; init; }

    /// <summary>
    /// 请求预留：本次请求期望的最大输出长度。
    /// </summary>
    /// <remarks>
    /// <b>这是压缩预算的输入，不是模型容量。</b>两者必须分清：
    /// <list type="bullet">
    /// <item>本值（固定 <see cref="RequestOutputReserveTokens"/> 或环境变量覆盖）：
    /// "我这次最多让模型输出多少"，用来从窗口里扣出可用输入空间</item>
    /// <item>能力表的 <c>ModelCapabilities.MaxOutputTokens</c>：
    /// "这个模型最多能输出多少"，实测占窗口 32%–38%</item>
    /// </list>
    /// <para>
    /// <b>用后者当预留的后果</b>：预算被吃掉三分之一，压缩过早触发——
    /// 200k 窗口按 64k 预留只剩 135k 可用输入，白扔三分之二的历史。
    /// 而 SDK 0.1.10 起把这个参数正式改名成 <c>RequestOutputReserve</c>，
    /// 就是在强调这个区分。
    /// </para>
    /// </remarks>
    public int MaxOutputTokens { get; init; } = RequestOutputReserveTokens;

    /// <summary>
    /// 请求预留的默认值。
    /// </summary>
    /// <remarks>
    /// <b>4096 的理由</b>：绝大多数对话回复远短于此；真正需要长输出的场景
    /// （生成大文件）可以显式调高。取一个偏小的值让更多窗口留给输入——
    /// 输入不够会丢历史，输出不够只是这次回复短一些。
    /// <para>
    /// 这与 SDK 回退值的设计意图一致（<c>FallbackMaxOutputTokens = 32768</c>
    /// 是容量估计，不是预留）。要调时用 <c>DOUGONG_MAX_OUTPUT</c>。
    /// </para>
    /// </remarks>
    public const int RequestOutputReserveTokens = 4096;

    /// <summary>
    /// 上下文窗口的取值顺序：显式配置 → SDK 能力表 → SDK 的估算回退。
    /// </summary>
    /// <remarks>
    /// <b>这里原来有一张手写的按名推断表（claude→200k、deepseek→128k…），已删除。</b>
    /// 它错得很具体：对 <c>deepseek</c> 一律给 128k，而 SDK 能力表里
    /// <c>deepseek-flash</c> 是 <b>1M</b>——差 8 倍。压缩会在 128k 就触发，
    /// 白白摘掉四分之三的历史，而用户完全看不出是这里的问题。
    /// <para>
    /// <b>为什么删而不是修数字</b>：改对一家还会有下一家错。这张表的本质问题是
    /// "拿猜测冒充事实"，而 SDK 0.1.8 起有 models.dev 生成的 662 个模型的真实能力表，
    /// 0.1.9 又补了第三层回退（<see cref="ProviderCatalog.FallbackContextWindow"/>，262144）。
    /// 三层都覆盖不到时才真的未知——那时用 SDK 的中位数估算，也比手写档位强：
    /// <list type="bullet">
    /// <item>显式配置：用户说了算</item>
    /// <item>能力表查询到：事实，且 SDK 的生成脚本会跟着上游更新</item>
    /// <item>回退估算：明确标注"这是估计值"，界面上与事实区分开</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>取中位数而不是最大值</b>（SDK 的理由）：填大的代价更糟——压缩永不触发，
    /// 直到撞上 provider 真上限才失败；填小只是多压几次，有代价但可恢复。
    /// </para>
    /// </remarks>
    public static int ReadContextWindow(string model)
    {
        var raw = Environment.GetEnvironmentVariable("DOUGONG_CONTEXT_WINDOW");
        if (int.TryParse(raw, out var explicitValue) && explicitValue > 0)
            return explicitValue;

        var caps = LookupCapabilities(model);
        if (caps is { ContextWindow: > 0 }) return caps.ContextWindow;

        // 第三层：能力表没收录。用 SDK 的估算值，但要让调用方知道这是估计——
        // 返回 0 会让压缩永不启用，长会话撞上真上限时报的是 provider 原始错误，
        // 完全看不出是"配置缺失"。
        return ProviderCatalog.FallbackContextWindow;
    }

    /// <summary>
    /// 请求预留的取值：显式配置 → 默认 <see cref="RequestOutputReserveTokens"/>。
    /// </summary>
    /// <remarks>
    /// <b>不再查能力表</b>：能力表的 <c>MaxOutputTokens</c> 是模型的输出容量上限
    /// （实测占窗口 32%–38%），不是"这次请求期望多少"。用容量当预留会让
    /// 压缩过早触发——200k 窗口按 64k 预留只剩 135k 可用输入，
    /// 白扔三分之二的历史。
    /// <para>
    /// <b>也不需要夹取了</b>：容量退出预算后，就不存在"输出上限吃掉上下文"
    /// 这个问题。原来那条 <c>ClampMaxOutput</c> 是被上游数据逼出来的兜底，
    /// 现在没有存在的理由——留着它只是多一处需要维护的规则。
    /// </para>
    /// </remarks>
    public static int ReadRequestReserve(int contextWindow = 0)
    {
        var raw = Environment.GetEnvironmentVariable("DOUGONG_MAX_OUTPUT");
        var reserve = int.TryParse(raw, out var value) && value > 0
            ? value
            : RequestOutputReserveTokens;

        // 窗口未知（0）时不夹：那是"还没配"，不是"窗口很小"。
        if (contextWindow <= 0) return reserve;

        // **必须夹取**：能力表里有窗口极小的模型——
        // openrouter/openai/gpt-3.5-turbo-0613 的上下文只有 4095，
        // 比固定预留 4096 还小。选它会让 Validate() 抛
        // "上下文窗口配置不可行"，应用起不来。
        //
        // 这是"不取能力表当预留"带来的副作用：躲开了 out == ctx 的
        // 病态大值，却撞上了病态小窗口。两头都要处理。
        //
        // 夹到窗口的 1/4：留四分之三给输入与预留。更小只是输出短些，
        // 不会出错；取到窗口本身就会挤掉输入。
        var ceiling = Math.Max(1, contextWindow / 4);
        return reserve > ceiling ? ceiling : reserve;
    }

    /// <summary>
    /// 按模型名查 SDK 的能力表（models.dev 生成，662 个模型）。
    /// </summary>
    /// <remarks>
    /// <b>遍历 22 家预设找第一个命中的</b>：模型 id 在全表里基本唯一，
    /// 实测单次查询 ≤ 4ms（命中越大越快，未收录要扫完全表）。
    /// <para>
    /// <b>查不到返回 null 而不是抛错</b>：自定义模型、私有部署、刚发布的型号
    /// 都可能不在表里，那是正常情况，由调用方走第三层回退。
    /// </para>
    /// </remarks>
    public static ModelCapabilities? LookupCapabilities(string model)
    {
        if (string.IsNullOrWhiteSpace(model)) return null;

        try
        {
            foreach (var (providerName, _) in ProviderCatalog.AllPresets)
            {
                var caps = ProviderCatalog.FindModelCapabilities(providerName, model);
                if (caps is not null) return caps;
            }
        }
        catch
        {
            // 能力表是锦上添花：查不到不能挡住启动
        }

        return null;
    }

    /// <summary>
    /// 从环境变量读取。
    /// <para>
    /// <b>当前阶段（P0–P2）密钥只从环境变量来。</b>P9 会接入系统凭据管理器，
    /// 那时这一层变成"环境变量优先，否则问凭据通道"。
    /// </para>
    /// <para>
    /// 红线不变：<b>不进配置文件、不进日志、不进会话记录</b>。
    /// SDK 的契约原话是"环境变量<em>或</em>宿主凭据通道"（architecture.md §5.1），
    /// 所以凭据管理器是合规的——别把 CLI 的限制当成通用限制。
    /// </para>
    /// </summary>
    public static EngineOptions? FromEnvironment()
    {
        var baseUrl = Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_BASE");
        var model = Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_MODEL");
        var key = Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_KEY");

        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model))
            return null;

        var protocol = ParseProtocol(Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_PROTOCOL"));

        var window = ReadContextWindow(model);

        return new EngineOptions
        {
            BaseUrl = baseUrl,
            Model = model,
            ApiKey = key,
            ApiKeySource = string.IsNullOrWhiteSpace(key) ? "none" : "env",
            Protocol = protocol,
            MessagesPath = Environment.GetEnvironmentVariable("DOUGONG_ANTHROPIC_PATH"),
            ContextWindowTokens = window,
            // 夹到不挤占上下文——上游数据里有 out == ctx 的条目，
            // 不夹会让 Validate 抛错、应用起不来
            MaxOutputTokens = ReadRequestReserve(window),
            Workspace = Environment.GetEnvironmentVariable("DOUGONG_WORKSPACE") ?? Environment.CurrentDirectory,
            SessionDirectory = Environment.GetEnvironmentVariable("DOUGONG_SESSION_DIR")
                ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".dougong-desktop", "sessions"),
        };
    }

    /// <summary>
    /// 启动加载顺序：本地持久化配置（<c>~/.dougong-desktop/provider-config.json</c>）优先，
    /// 未配置的字段再回落到环境变量 <c>DOUGONG_PROVIDER_*</c>。
    /// </summary>
    public static EngineOptions? LoadStartup(string workspace, string? configPath = null)
    {
        var saved = ProviderConfigStore.Load(configPath);
        var env = FromEnvironment();

        if (saved is null)
            return env is null ? null : env with { Workspace = workspace };

        var baseUrl = !string.IsNullOrWhiteSpace(saved.BaseUrl)
            ? saved.BaseUrl.Trim()
            : env?.BaseUrl ?? string.Empty;
        var model = !string.IsNullOrWhiteSpace(saved.Model)
            ? saved.Model.Trim()
            : env?.Model ?? string.Empty;
        var protocol = !string.IsNullOrWhiteSpace(saved.Protocol)
            ? ParseProtocol(saved.Protocol)
            : env?.Protocol ?? ChatProtocol.OpenAiChatCompletions;

        string? apiKey;
        string keySource;
        if (!string.IsNullOrWhiteSpace(saved.ApiKey))
        {
            apiKey = saved.ApiKey;
            keySource = "local";
        }
        else if (!string.IsNullOrWhiteSpace(env?.ApiKey))
        {
            apiKey = env.ApiKey;
            keySource = "env";
        }
        else
        {
            apiKey = null;
            keySource = "none";
        }

        var depth = Math.Clamp(saved.SubagentMaxDepth ?? 3, 1, 5);
        var conc = Math.Clamp(saved.SubagentMaxConcurrency ?? 4, 1, 8);

        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model))
        {
            return new EngineOptions
            {
                BaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? "https://invalid.invalid" : baseUrl,
                Model = string.IsNullOrWhiteSpace(model) ? "(未配置)" : model,
                ApiKey = apiKey,
                ApiKeySource = keySource,
                Protocol = protocol,
                MessagesPath = saved.MessagesPath ?? env?.MessagesPath,
                ContextWindowTokens = 0,
                Workspace = workspace,
                SubagentMaxDepth = depth,
                SubagentMaxConcurrency = conc,
            };
        }

        var window = saved.ContextWindowTokens is > 0
            ? saved.ContextWindowTokens.Value
            : ReadContextWindow(model);
        var maxOut = saved.MaxOutputTokens is > 0
            ? Math.Min(saved.MaxOutputTokens.Value, Math.Max(1, window / 4))
            : ReadRequestReserve(window);

        return new EngineOptions
        {
            BaseUrl = baseUrl,
            Model = model,
            ApiKey = apiKey,
            ApiKeySource = keySource,
            ProviderId = ResolveProviderId(baseUrl, saved.ActiveProviderId),
            Protocol = protocol,
            MessagesPath = saved.MessagesPath ?? env?.MessagesPath,
            ContextWindowTokens = window,
            MaxOutputTokens = maxOut,
            Workspace = workspace,
            SessionDirectory = env?.SessionDirectory ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".dougong-desktop", "sessions"),
            SubagentMaxDepth = depth,
            SubagentMaxConcurrency = conc,
        };
    }

    /// <summary>根据 BaseUrl 与显式 ProviderId 解析规范化的提供商标识。</summary>
    public static string ResolveProviderId(string? baseUrl, string? explicitProviderId = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitProviderId))
            return explicitProviderId.Trim().ToLowerInvariant();

        if (!string.IsNullOrWhiteSpace(baseUrl)
            && !string.Equals(baseUrl, "https://invalid.invalid", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(baseUrl, UriKind.Absolute, out var target))
        {
            foreach (var (providerId, preset) in ProviderCatalog.AllPresets)
            {
                if (!Uri.TryCreate(preset.BaseUrl, UriKind.Absolute, out var known)) continue;
                if (!string.Equals(known.Host, target.Host, StringComparison.OrdinalIgnoreCase)) continue;
                var knownPath = known.AbsolutePath.TrimEnd('/');
                var targetPath = target.AbsolutePath.TrimEnd('/');
                if (knownPath.Length == 0 || targetPath.StartsWith(knownPath, StringComparison.OrdinalIgnoreCase))
                    return providerId;
            }
        }

        return "custom";
    }

    /// <summary>在内置目录里查找指定模型所属的提供商 ID；找不到返回 null。</summary>
    public static string? FindProviderForModel(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return null;
        foreach (var (providerId, preset) in ProviderCatalog.AllPresets)
        {
            if (preset.Models.Any(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase)))
                return providerId;
        }
        return null;
    }

    public static ChatProtocol ParseProtocol(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "anthropic" => ChatProtocol.AnthropicMessages,
        "responses" => ChatProtocol.OpenAiResponses,
        _ => ChatProtocol.OpenAiChatCompletions,
    };

    public static string FormatProtocol(ChatProtocol protocol) => protocol switch
    {
        ChatProtocol.AnthropicMessages => "anthropic",
        ChatProtocol.OpenAiResponses => "responses",
        _ => "openai",
    };

    /// <summary>只报密钥形态（长度与前缀异常），绝不包含明文。</summary>
    public static string? DescribeApiKeyShape(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;

        var notes = new List<string> { $"{key.Length} 字符" };
        if (key.StartsWith("sk-", StringComparison.Ordinal))
            notes.Add("sk- 前缀");
        else
            notes.Add("非 sk- 前缀");

        if (char.IsWhiteSpace(key[0]) || char.IsWhiteSpace(key[^1]))
            notes.Add("首尾含空白字符");
        if (key.Contains('"') || key.Contains('\''))
            notes.Add("含引号");

        return string.Join(" · ", notes);
    }

    public ProviderConfigSnapshot ToSnapshot(
        bool isConfigured,
        IReadOnlyList<SavedProviderProfile>? profiles = null,
        IReadOnlyList<BuiltInProviderInfo>? builtInProviders = null)
    {
        var sourceLabel = ApiKeySource switch
        {
            "local" => "本地配置（~/.dougong-desktop/provider-config.json）",
            "env" => "环境变量（DOUGONG_PROVIDER_KEY）",
            _ => "未配置",
        };
        var displayBase = string.Equals(BaseUrl, "https://invalid.invalid", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : BaseUrl;
        var displayModel = string.Equals(Model, "(未配置)", StringComparison.Ordinal)
            ? string.Empty
            : Model;

        return new ProviderConfigSnapshot(
            BaseUrl: displayBase,
            Model: displayModel,
            Protocol: FormatProtocol(Protocol),
            IsConfigured: isConfigured,
            HasApiKey: !string.IsNullOrWhiteSpace(ApiKey),
            ApiKeySource: sourceLabel,
            ApiKeyLength: ApiKey?.Length ?? 0,
            ApiKeyShapeSummary: DescribeApiKeyShape(ApiKey),
            MessagesPath: MessagesPath,
            ContextWindowTokens: ContextWindowTokens,
            MaxOutputTokens: MaxOutputTokens,
            SubagentMaxDepth: SubagentMaxDepth,
            SubagentMaxConcurrency: SubagentMaxConcurrency,
            ActiveProviderId: ResolveProviderId(displayBase, ProviderId),
            Profiles: profiles,
            BuiltInProviders: builtInProviders);
    }

    /// <summary>构建 SDK 内置全部第三方模型提供商元数据（来源 Dougong.Ai ProviderCatalog.AllPresets，不含密钥明文）。</summary>
    public static IReadOnlyList<BuiltInProviderInfo> BuildBuiltInProviders() =>
    [
        .. ProviderCatalog.AllPresets
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv =>
            {
                var preset = kv.Value;
                var envVars = preset.ApiKeyNames is { Count: > 0 } names
                    ? names
                    : (!string.IsNullOrWhiteSpace(preset.ApiKeyName) ? [preset.ApiKeyName] : Array.Empty<string>());
                var envVar = preset.ApiKeyName ?? envVars.FirstOrDefault();
                var envDetected = envVars.Any(v => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(v)))
                                  || (string.Equals(
                                          ResolveProviderId(Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_BASE")),
                                          kv.Key,
                                          StringComparison.OrdinalIgnoreCase)
                                      && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_KEY")));
                return new BuiltInProviderInfo(
                    ProviderId: kv.Key,
                    BaseUrl: preset.BaseUrl,
                    Protocol: FormatProtocol(preset.Protocol),
                    ApiKeyEnvVar: envVar,
                    EnvKeyDetected: envDetected,
                    DefaultModel: preset.Models.FirstOrDefault()?.Id,
                    DefaultModels:
                    [
                        .. preset.Models.Select(m => new ProviderModelEntry(
                            Id: m.Id,
                            DisplayName: string.IsNullOrWhiteSpace(m.DisplayName) ? m.Id : m.DisplayName,
                            ContextWindow: m.ContextWindow > 0 ? m.ContextWindow : 128_000,
                            MaxOutputTokens: m.MaxOutputTokens > 0 ? m.MaxOutputTokens : 8_192,
                            SupportsTextInput: true,
                            SupportsImageInput: m.SupportsImageInput,
                            SupportsReasoning: m.SupportsReasoning,
                            ReasoningEfforts: m.ReasoningEfforts)),
                    ],
                    DisplayName: preset.DisplayName,
                    ApiKeyEnvVars: envVars.Count > 0 ? envVars : null);
            }),
    ];

    /// <summary>
    /// 校验容量配置自洽。
    /// </summary>
    /// <remarks>
    /// <b>判定完全走 SDK 的 <see cref="ContextBudgetValidation.Check"/></b>，
    /// 这里不再自己算减法。此前本类手写了一份
    /// <c>ctx - out - 512 &lt;= 0</c> 的判断，其中 <c>512</c> 是从
    /// <c>ContextLimits.OverheadTokens</c> 抄来的副本——那种副本的问题不是
    /// 抄错了值，而是 <b>SDK 改预留值时我们这份不会跟着变</b>，于是
    /// "能过我们这关"与"能过 SDK 那关"变成两个不同的判据。判据有两个真源，
    /// 迟早会分叉，而分叉的表现是"装配通过了，第一次对话才崩"。
    /// <para>
    /// <b>为什么必须在装配时拦</b>：SDK 的 <c>TokenBudget.EffectiveInput</c>
    /// 在预算为负时直接抛 <see cref="ArgumentOutOfRangeException"/>，而压缩发生在
    /// 每轮调模型之前——用户填了「上下文 8000 + 输出 8192」，第一次对话就崩，
    /// 报的错完全看不出是配置问题。
    /// </para>
    /// <para>
    /// <b>窗口未配置是合法状态</b>：<c>IsUsable=true, IsEnabled=false</c>
    /// 表示"配置没问题，只是压缩不启用"。把它当错误拦下来会让"不配窗口
    /// 直接聊天"这种用法不可用。
    /// </para>
    /// </remarks>
    public void Validate()
    {
        // 校验的是**实例上实际的预留值**，不是默认常量——
        // 用常量会让 MaxOutputTokens 被覆盖时校验形同虚设
        var verdict = ContextBudgetValidation.Check(
            ContextWindowTokens,
            MaxOutputTokens,
            TokenBudget.DefaultOverheadTokens);

        if (verdict.IsUsable) return;

        // 文案直接用 SDK 的：它知道自己的预留值，也知道该建议调到多少。
        // 复述一遍只会多一处需要跟着改的地方。
        throw new InvalidOperationException(
            verdict.Hint is { Length: > 0 }
                ? verdict.Detail + Environment.NewLine + verdict.Hint
                : verdict.Detail);
    }

    /// <summary>
    /// 当前的容量校验结论（不抛异常版本，供界面展示）。
    /// </summary>
    /// <remarks>
    /// P6 之后的设置页要显示"当前策略"，它需要的是结论而不是异常。
    /// 与 <see cref="Validate"/> 共用同一次 <c>Check</c> 调用，不另算一套。
    /// </remarks>
    public ContextBudgetVerdict Inspect() => ContextBudgetValidation.Check(
        ContextWindowTokens,
        MaxOutputTokens,
        TokenBudget.DefaultOverheadTokens);
}

/// <summary>
/// 本地模型提供商配置持久化（<c>~/.dougong-desktop/provider-config.json</c>）。
/// Unix 平台自动设为 <c>0600</c>（仅当前用户读写），避免其他本机账户读取 API Key。
/// </summary>
public static class ProviderConfigStore
{
    public sealed record PersistedProviderProfile
    {
        public string? DisplayName { get; init; }
        public bool IsCustom { get; init; }
        public string? BaseUrl { get; init; }
        public string? Protocol { get; init; }
        public string? DefaultModel { get; init; }
        public string? ApiKey { get; init; }
        public string? MessagesPath { get; init; }
        public string? RetryPolicy { get; init; }
        public List<ProviderModelEntry>? CustomModels { get; init; }
    }

    public sealed record PersistedProviderConfig
    {
        public string? ActiveProviderId { get; init; }
        public string? BaseUrl { get; init; }
        public string? Model { get; init; }
        public string? Protocol { get; init; }
        public string? ApiKey { get; init; }
        public string? MessagesPath { get; init; }
        public int? ContextWindowTokens { get; init; }
        public int? MaxOutputTokens { get; init; }
        public int? SubagentMaxDepth { get; init; }
        public int? SubagentMaxConcurrency { get; init; }
        public string? PermissionPresetKey { get; init; }
        public Dictionary<string, PersistedProviderProfile>? Profiles { get; init; }
    }

    /// <summary>生成所有已保存提供商的脱敏档案摘要（绝不包含原始 API Key）。</summary>
    public static IReadOnlyList<SavedProviderProfile> BuildMaskedProfiles(
        PersistedProviderConfig? persisted,
        EngineOptions current)
    {
        var map = new Dictionary<string, SavedProviderProfile>(StringComparer.OrdinalIgnoreCase);

        if (persisted?.Profiles is { Count: > 0 } savedProfiles)
        {
            foreach (var (rawId, prof) in savedProfiles)
            {
                if (string.IsNullOrWhiteSpace(rawId) || prof is null) continue;
                var pid = rawId.Trim().ToLowerInvariant();
                var hasLocalKey = !string.IsNullOrWhiteSpace(prof.ApiKey);
                var envVarName = ProviderCatalog.AllPresets.TryGetValue(pid, out var preset)
                    ? preset.ApiKeyName
                    : null;
                var hasEnvKey = !string.IsNullOrWhiteSpace(envVarName)
                                && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(envVarName));
                var hasKey = hasLocalKey || hasEnvKey;
                var srcLabel = hasLocalKey
                    ? "本地配置（~/.dougong-desktop/provider-config.json）"
                    : hasEnvKey
                        ? $"环境变量（{envVarName}）"
                        : "未配置";
                var keyForShape = hasLocalKey
                    ? prof.ApiKey
                    : (hasEnvKey ? Environment.GetEnvironmentVariable(envVarName!) : null);
                var isCustom = prof.IsCustom || !ProviderCatalog.AllPresets.ContainsKey(pid);
                map[pid] = new SavedProviderProfile(
                    ProviderId: pid,
                    BaseUrl: prof.BaseUrl ?? string.Empty,
                    Protocol: string.IsNullOrWhiteSpace(prof.Protocol) ? "openai" : prof.Protocol,
                    DefaultModel: prof.DefaultModel,
                    HasApiKey: hasKey,
                    ApiKeySource: srcLabel,
                    ApiKeyShapeSummary: EngineOptions.DescribeApiKeyShape(keyForShape),
                    DisplayName: !string.IsNullOrWhiteSpace(prof.DisplayName) ? prof.DisplayName : pid,
                    IsCustom: isCustom,
                    RetryPolicy: prof.RetryPolicy,
                    CustomModels: prof.CustomModels);
            }
        }

        // 确保当前生效的提供商（即便来自环境变量）也在档案列表里可见
        var activeId = EngineOptions.ResolveProviderId(current.BaseUrl, current.ProviderId);
        var activeBase = string.Equals(current.BaseUrl, "https://invalid.invalid", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : current.BaseUrl;
        if (!string.IsNullOrWhiteSpace(activeBase) && !map.ContainsKey(activeId))
        {
            var hasKey = !string.IsNullOrWhiteSpace(current.ApiKey);
            var srcLabel = current.ApiKeySource switch
            {
                "local" => "本地配置（~/.dougong-desktop/provider-config.json）",
                "env" => "环境变量（DOUGONG_PROVIDER_KEY）",
                _ => "未配置",
            };
            map[activeId] = new SavedProviderProfile(
                ProviderId: activeId,
                BaseUrl: activeBase,
                Protocol: EngineOptions.FormatProtocol(current.Protocol),
                DefaultModel: string.Equals(current.Model, "(未配置)", StringComparison.Ordinal) ? null : current.Model,
                HasApiKey: hasKey,
                ApiKeySource: srcLabel,
                ApiKeyShapeSummary: EngineOptions.DescribeApiKeyShape(current.ApiKey));
        }

        return [.. map.Values.OrderBy(p => p.ProviderId, StringComparer.OrdinalIgnoreCase)];
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".dougong-desktop", "provider-config.json");

    public static PersistedProviderConfig? Load(string? path = null)
    {
        var target = path ?? DefaultPath;
        if (!File.Exists(target)) return null;
        try
        {
            var raw = File.ReadAllText(target);
            return JsonSerializer.Deserialize<PersistedProviderConfig>(raw, Json);
        }
        catch
        {
            return null;
        }
    }

    public static void Save(PersistedProviderConfig config, string? path = null)
    {
        var target = path ?? DefaultPath;
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var temp = target + ".tmp";
        var text = JsonSerializer.Serialize(config, Json);
        File.WriteAllText(temp, text);
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
                // 文件系统不支持 POSIX 权限时继续落盘
            }
        }
        File.Move(temp, target, overwrite: true);
    }
}

/// <summary>
/// 把一个 SDK 内核装配成可用的会话运行时。
/// </summary>
/// <remarks>
/// 这是**唯一**知道 Dougong SDK 存在的地方。要换掉 SDK，只改这个文件；
/// UI 与 IPC 契约都不受影响。
/// <para>
/// 装配走 <c>KernelAgentHost.CreateAsync</c> 而不是手写 <c>new</c> 序列：
/// 那段代码的失败模式是静默的（注册顺序、accessor vs 裸实例、异常清理），
/// SDK 已把它抽成包正是为了不让每个宿主重写一遍。
/// </para>
/// </remarks>
public sealed class SessionComposer : IDisposable
{
    private static readonly HttpClient SharedWebFetchClient = new()
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly object _gate = new();
    private readonly SemaphoreSlim _memoryGate = new(1, 1);
    private EngineOptions _options;
    private IChatClient? _client;
    private MemoryStore? _memoryStore;
    private IMemoryInjector? _memoryInjector;

    public static string DefaultMemoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".dougong-desktop", "memory.jsonl");

    private async Task<MemoryStore> EnsureMemoryStoreAsync(CancellationToken cancellationToken)
    {
        if (_memoryStore is not null) return _memoryStore;
        await _memoryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_memoryStore is not null) return _memoryStore;
            var path = DefaultMemoryPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            _memoryStore = await MemoryStore.OpenAsync(path, cancellationToken).ConfigureAwait(false);
            _memoryInjector = new StoreMemoryInjector(_memoryStore, () => DateTimeOffset.UtcNow);
            return _memoryStore;
        }
        finally
        {
            _memoryGate.Release();
        }
    }

    /// <summary>列出全部 L1 偏好记忆并附带当前工作区生效诊断。</summary>
    public async Task<IReadOnlyList<MemoryEntryInfo>> ListMemoriesAsync(
        string workspace, CancellationToken cancellationToken = default)
    {
        var store = await EnsureMemoryStoreAsync(cancellationToken).ConfigureAwait(false);
        var artifacts = await store.ReadArtifactsAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;

        return
        [
            .. artifacts.Values
                .Where(a => a.State != MemoryArtifactState.Revoked)
                .OrderByDescending(a => a.CreatedAt)
                .Select(a =>
                {
                    var why = MemoryDiagnostics.WhyInactive(a, workspace, now);
                    return new MemoryEntryInfo(
                        ArtifactId: a.ArtifactId,
                        Key: a.Key,
                        Value: a.Value,
                        Scope: a.Scope == MemoryScope.Workspace ? "workspace" : "user",
                        Workspace: a.Workspace,
                        State: a.State.ToString().ToLowerInvariant(),
                        IsActive: why is null,
                        InactiveReason: why,
                        CreatedAt: a.CreatedAt);
                }),
        ];
    }

    /// <summary>新增或更新一条用户明确批准并启用的 L1 偏好记忆。</summary>
    public async Task<IReadOnlyList<MemoryEntryInfo>> SaveMemoryAsync(
        string key,
        string value,
        string scope,
        string workspace,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("记忆键与内容均不能为空。");

        var store = await EnsureMemoryStoreAsync(cancellationToken).ConfigureAwait(false);
        var cleanKey = key.Trim();
        var cleanValue = value.Trim();
        var memScope = string.Equals(scope, "workspace", StringComparison.OrdinalIgnoreCase)
            ? MemoryScope.Workspace
            : MemoryScope.User;
        var ws = memScope == MemoryScope.Workspace ? workspace : string.Empty;

        var existing = await store.ReadArtifactsAsync(cancellationToken).ConfigureAwait(false);
        var match = existing.Values.FirstOrDefault(a =>
            string.Equals(a.Key, cleanKey, StringComparison.OrdinalIgnoreCase)
            && a.Scope == memScope
            && string.Equals(a.Workspace ?? string.Empty, ws ?? string.Empty, StringComparison.OrdinalIgnoreCase));

        var artifactId = match?.ArtifactId ?? $"mem-{Guid.NewGuid():N}"[..16];
        var nextVersion = (match?.Version ?? 0) + 1;
        var hash = MemoryArtifact.ComputeHash(cleanKey, cleanValue);

        var artifact = new MemoryArtifact(
            ArtifactId: artifactId,
            Version: nextVersion,
            ContentHash: hash,
            Key: cleanKey,
            Value: cleanValue,
            Scope: memScope,
            Workspace: ws,
            SourceTaskId: "desktop-user",
            CreatedAt: DateTimeOffset.UtcNow,
            State: MemoryArtifactState.Enabled,
            ExpiresAt: null,
            ApprovedBy: "user");

        await store.PutAsync(artifact, cancellationToken).ConfigureAwait(false);
        return await ListMemoriesAsync(workspace, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>撤销指定记忆条目（写一条 Revoked 版本，保留审计轨迹）。</summary>
    public async Task<IReadOnlyList<MemoryEntryInfo>> DeleteMemoryAsync(
        string artifactId,
        string workspace,
        CancellationToken cancellationToken = default)
    {
        var store = await EnsureMemoryStoreAsync(cancellationToken).ConfigureAwait(false);
        var existing = await store.ReadArtifactsAsync(cancellationToken).ConfigureAwait(false);
        if (existing.TryGetValue(artifactId, out var match))
        {
            var revoked = new MemoryArtifact(
                ArtifactId: match.ArtifactId,
                Version: match.Version + 1,
                ContentHash: match.ContentHash,
                Key: match.Key,
                Value: match.Value,
                Scope: match.Scope,
                Workspace: match.Workspace,
                SourceTaskId: match.SourceTaskId,
                CreatedAt: DateTimeOffset.UtcNow,
                State: MemoryArtifactState.Revoked,
                ExpiresAt: match.ExpiresAt,
                ApprovedBy: match.ApprovedBy);
            await store.PutAsync(revoked, cancellationToken).ConfigureAwait(false);
        }

        return await ListMemoriesAsync(workspace, cancellationToken).ConfigureAwait(false);
    }

    public SessionComposer(EngineOptions options)
    {
        _options = options;
        _client = CreateClient(options);
    }

    private static IChatClient? CreateClient(EngineOptions options)
    {
        // 没有密钥或地址未配置时不建连接器，但也不抛错。
        if (string.IsNullOrWhiteSpace(options.ApiKey)
            || string.IsNullOrWhiteSpace(options.BaseUrl)
            || string.Equals(options.BaseUrl, "https://invalid.invalid", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(options.Model)
            || string.Equals(options.Model, "(未配置)", StringComparison.Ordinal))
        {
            return null;
        }

        var config = new ChatProviderConfig
        {
            Name = "dougong-desktop",
            BaseUrl = options.BaseUrl,
            Model = options.Model,
            Protocol = options.Protocol,
            MessagesPath = options.MessagesPath,
        };

        // 必须走"显式传密钥"的重载。
        return ChatClientFactory.Create(config, options.ApiKey);
    }

    /// <summary>当前生效的引擎配置。</summary>
    public EngineOptions Options
    {
        get { lock (_gate) return _options; }
    }

    /// <summary>是否配置了可用的模型连接。</summary>
    public bool IsConfigured
    {
        get { lock (_gate) return _client is not null; }
    }

    /// <summary>
    /// 热更新模型提供商配置并重建底层连接器，无需重启引擎进程。
    /// 校验失败时保持原配置不变。
    /// </summary>
    public void Reconfigure(EngineOptions next)
    {
        next.Validate();
        var nextClient = CreateClient(next);
        IChatClient? previous;
        lock (_gate)
        {
            previous = _client;
            _options = next;
            _client = nextClient;
        }
        previous?.Dispose();
    }

    /// <summary>
    /// 建一个会话运行时。
    /// </summary>
    /// <param name="sessionId">会话 ID。</param>
    /// <param name="title">显示标题。</param>
    /// <param name="workspace">工作区目录。</param>
    /// <param name="approver">
    /// 审批器。由调用方注入，因此框架层不知道审批是怎么呈现的——
    /// 这是 UI 与框架解耦的关键点。
    /// </param>
    /// <param name="emitEngineEvent">引擎级事件出口（不含会话事件）。</param>
    /// <param name="subagents">
    /// 子 agent 注册表。**必须与协议层共用同一个实例**——
    /// 建两份会让 <c>subagent/list</c> 永远返回空而额度照样在烧，
    /// 那是 SDK 侧明确的"唯一失败模式"。
    /// </param>
    public async Task<SessionRuntime> CreateAsync(
        string sessionId,
        string title,
        string workspace,
        IToolApprover approver,
        Func<ServerEvent, Task> emitEngineEvent,
        Func<long> nextSequence,
        int contextWindowTokens,
        int requestOutputReserve,
        SubagentRegistry subagents,
        CancellationToken cancellationToken = default,
        Func<UserQuestionRequest, CancellationToken, Task<UserQuestionResponse?>>? askUserQuestion = null)
    {
        IChatClient? client;
        EngineOptions currentOptions;
        lock (_gate)
        {
            client = _client;
            currentOptions = _options;
        }

        // 未配置时在建会话这一步失败，而不是在构造时抛——
        // 这样 Host 能起来、UI 能看到"未配置"，用户知道要做什么。
        if (client is null)
        {
            var detail =
                "未配置模型连接：请打开「设置 → 模型」填写服务地址、模型名与 API Key（保存即生效），" +
                "或通过环境变量 DOUGONG_PROVIDER_BASE / DOUGONG_PROVIDER_MODEL / DOUGONG_PROVIDER_KEY 配置。";
            await emitEngineEvent(new EngineStatusEvent
            {
                Sequence = 0,
                State = EngineState.Failed,
                Detail = detail,
            }).ConfigureAwait(false);
            throw new InvalidOperationException(detail);
        }

        Directory.CreateDirectory(currentOptions.SessionDirectory);
        var storePath = Path.Combine(currentOptions.SessionDirectory, $"{sessionId}.jsonl");

        // 会话存储：单写者租约，被占用时抛 IOException 而不是静默覆盖。
        JsonlAgentStore? store = null;
        try
        {
            store = await JsonlAgentStore.OpenAsync(storePath, sessionId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            // 另一个实例正在写这个会话。如实告诉用户，不降级成"不持久化"。
            await emitEngineEvent(new EngineStatusEvent
            {
                Sequence = 0,
                State = EngineState.Failed,
                Detail = $"会话 {sessionId} 已被另一个进程占用：{ex.Message}",
            }).ConfigureAwait(false);
            throw;
        }

        // 从持久化 JSONL 重放已有历史（新建会话时为空列表，重启或模型热切换后重开会话时无损还原）。
        IReadOnlyList<TurnSnapshot> recoveredTurns = [];
        var existingMeta = SessionIndexStore.ReadMetadata(currentOptions.SessionDirectory, sessionId);
        var fallbackTime = existingMeta?.UpdatedAt
            ?? (File.Exists(storePath)
                ? new DateTimeOffset(File.GetLastWriteTimeUtc(storePath), TimeSpan.Zero).ToLocalTime()
                : DateTimeOffset.Now);
        try
        {
            var recovered = await SessionRecovery.ReplayAsync(store, cancellationToken).ConfigureAwait(false);
            if (recovered.HistoryForResume.Count > 0)
            {
                recoveredTurns = SessionIndexStore.ReconstructTurns(recovered.HistoryForResume, fallbackTime);
                if (string.IsNullOrWhiteSpace(title) || string.Equals(title, "新会话", StringComparison.Ordinal))
                {
                    var derivedTitle = SessionTitle.FromHistory(recovered.HistoryForResume);
                    if (!string.IsNullOrWhiteSpace(derivedTitle)
                        && !string.Equals(derivedTitle, SessionTitle.Empty, StringComparison.Ordinal))
                    {
                        title = derivedTitle;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[framework] 重放会话 {sessionId} 失败，以空视图打开：{ex.Message}");
        }

        // **延迟解析 dispatcherAccessor**：createDispatcher 先于 createRuntime 执行，
        // 而派发子 agent 需要一个"按请求造独立运行时"的工厂，那要用到
        // 只有 createRuntime 才有 accessor。用一个稍后赋值的闭包变量绕开——
        // 子 agent 只会在回合真正运行时被派发，那时 accessor 早就赋好了。
        IDispatcherAccessor? dispatcherAccessorRef = null;
        var sessionGoal = new SessionGoal();
        var sessionJobs = new JobRegistry(workspace);
        var skillDiscovery = CreateSkillDiscovery(workspace);
        var workingDirectory = new WorkingDirectory(workspace, workspace);
        IMemoryInjector? memoryInjector = null;
        try
        {
            await EnsureMemoryStoreAsync(cancellationToken).ConfigureAwait(false);
            memoryInjector = _memoryInjector;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[framework] 初始化 MemoryStore 失败（不阻塞会话创建）：{ex.Message}");
        }
        var promptBuilder = new SystemPromptBuilder();
        promptBuilder.Add(new WorkspaceSection());
        promptBuilder.Add(new WorkspaceInstructionsSection());
        promptBuilder.Add(new FileToolPolicySection());
        if (AgentPresetStore.GetActive() is { SystemPrompt: { Length: > 0 } } activePreset)
            promptBuilder.Add(new AgentPresetPromptSection(activePreset.Name, activePreset.SystemPrompt));

        var kernelHost = await KernelAgentHost.CreateAsync(
            store,
            createDispatcher: (resolvedApprover, resolvedStore, ct) =>
            {
                // dispatcher 是唯一执行入口，工具只在这里注册。
                var dispatcher = new ToolDispatcher(
                    approver: resolvedApprover,
                    workspace: workspace);

                RegisterBuiltInTools(
                    dispatcher, workspace, resolvedStore, subagents, sessionId,
                    // 子运行时工厂：**与主对话独立、但共享底层 client 与 store**。
                    // 独立是必须的——共用运行时会让子 agent 的中间消息进入
                    // 主上下文，正好抵消了这个能力（SDK 明确要求）。
                    request =>
                    {
                        var subLoop = new LoopAgentRuntime(
                            client!,
                            dispatcherAccessorRef!,
                            resolvedStore)
                        {
                            PromptBuilder = promptBuilder,
                            Directory = workingDirectory,
                            Skills = skillDiscovery,
                            Spill = new SpillStore(workspace),
                        };
                        return subLoop;
                    },
                    askUserQuestion,
                    sessionGoal,
                    sessionJobs,
                    skillDiscovery);
                return Task.FromResult<IToolDispatcher>(dispatcher);
            },
            createRuntime: (dispatcherAccessor, resolvedStore) =>
            {
                // 给子 agent 工厂用（见上面 dispatcherAccessorRef 的注释）
                dispatcherAccessorRef = dispatcherAccessor;

                // 三个压缩参数必须一起传。SDK 的 host-layering-decision.md §4.4
                // 把这件事列为"装配容易漏"的实例：缺一个就**静默不压缩**。
                return contextWindowTokens is not > 0
                    ? new LoopAgentRuntime(client, dispatcherAccessor, resolvedStore)
                    {
                        PromptBuilder = promptBuilder,
                        Directory = workingDirectory,
                        Skills = skillDiscovery,
                        Goal = sessionGoal,
                        Spill = new SpillStore(workspace),
                        Memory = memoryInjector,
                        MemoryWorkspace = workspace,
                    }
                    : new LoopAgentRuntime(
                        client,
                        dispatcherAccessor,
                        resolvedStore,
                        new ContextLimits
                        {
                            ContextWindowTokens = contextWindowTokens,
                            RequestOutputReserve = requestOutputReserve,
                        },
                        new SlidingWindowCompactor(preservedHead: 2, preservedTail: 6),
                        (transcript, ct) => SummarizeAsync(client, transcript, ct))
                    {
                        PromptBuilder = promptBuilder,
                        Directory = workingDirectory,
                        Skills = skillDiscovery,
                        Goal = sessionGoal,
                        Spill = new SpillStore(workspace),
                        Memory = memoryInjector,
                        MemoryWorkspace = workspace,
                    };
            },
            approver: approver,
            diagnostics: Console.Error,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var runtime = kernelHost.ResolveRuntime();
        var sessionDir = currentOptions.SessionDirectory;

        void PersistMetadata(SessionRuntime sr)
        {
            var summary = sr.Summary();
            SessionIndexStore.SaveMetadata(sessionDir, new SessionIndexStore.SessionMetadata(
                Id: summary.Id,
                Title: summary.Title,
                Workspace: summary.Workspace,
                UpdatedAt: summary.UpdatedAt,
                ItemCount: summary.ItemCount));
        }

        var sessionRuntime = new SessionRuntime(
            sessionId,
            title,
            workspace,
            runtime,
            currentOptions.Model,
            nextSequence,
            sessionGoal,
            sessionJobs,
            store: store,
            owner: kernelHost as IAsyncDisposable,
            initialTurns: recoveredTurns,
            initialUpdatedAt: fallbackTime,
            onMetadataChanged: PersistMetadata);

        PersistMetadata(sessionRuntime);
        return sessionRuntime;
    }

    /// <summary>
    /// 用同一个连接器生成摘要。
    /// </summary>
    /// <remarks>
    /// 失败由循环降级为"保留原历史"——SDK 的 <c>TryCompactAsync</c> 会捕获并
    /// 发 <c>ContextCompacted(Applied: false)</c>，不中断回合。
    /// <para>
    /// 走流式：与非流式相比少一次等待，且与主对话路径用的是同一套传输。
    /// </para>
    /// </remarks>
    private static async ValueTask<string> SummarizeAsync(
        IChatClient client, string transcript, CancellationToken cancellationToken)
    {
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System,
                "把下面的对话历史压缩成要点，保留任务目标、已做的决定、失败过的尝试与未完成事项。"
                + "不要编造未出现的内容。只输出摘要正文。"),
            new(ChatRole.User, transcript),
        };

        var builder = new System.Text.StringBuilder();
        await foreach (var update in client.GetStreamingResponseAsync(
            messages, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            if (update.Text is { Length: > 0 } chunk) builder.Append(chunk);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 注册内置工具：完整接入 SDK 文件读写/搜索/命令/网页抓取工具集，
    /// 全部经由 <see cref="ToolDispatcher"/> 与审批策略守卫。
    /// </summary>
    private static void RegisterBuiltInTools(
        IToolDispatcher dispatcher,
        string workspace,
        IStoreAccessor? store,
        SubagentRegistry registry,
        string sessionId,
        Func<AgentRunRequest, IAgentRuntime> subagentRuntimeFactory,
        Func<UserQuestionRequest, CancellationToken, Task<UserQuestionResponse?>>? askUserQuestion = null,
        SessionGoal? sessionGoal = null,
        JobRegistry? sessionJobs = null,
        SkillDiscovery? skillDiscovery = null)
    {
        var fs = new LocalFileSystem(workspace);
        dispatcher.Register(new Dougong.Agent.ReadFileTool(fs));
        dispatcher.Register(new WriteFileTool(fs));
        dispatcher.Register(new EditFileTool(fs));
        dispatcher.Register(new GlobTool(fs));
        dispatcher.Register(new GrepTool(fs));
        dispatcher.Register(new ListDirectoryTool(workspace));
        dispatcher.Register(new ShellTool(workspace));
        dispatcher.Register(new WebFetchTool(SharedWebFetchClient));
        dispatcher.Register(PlanTools.Create());

        if (sessionGoal is not null)
        {
            dispatcher.Register(new CreateGoalTool(sessionGoal));
            dispatcher.Register(new GetGoalTool(sessionGoal));
            dispatcher.Register(new UpdateGoalTool(sessionGoal));
        }

        if (sessionJobs is not null)
        {
            dispatcher.Register(new JobStartTool(sessionJobs, sessionId));
            dispatcher.Register(new JobOutputTool(sessionJobs));
            dispatcher.Register(new JobStopTool(sessionJobs));
            dispatcher.Register(new JobListTool(sessionJobs, sessionId));
        }

        dispatcher.Register(new SkillTool(skillDiscovery ?? CreateSkillDiscovery(workspace)));

        if (askUserQuestion is not null)
            dispatcher.Register(new AskUserQuestionTool(askUserQuestion, sessionId));

        // 子 agent 三件套，全部共用**同一个** registry 实例。
        // parentTurnId 传空串：由运行时按当前回合填，不是固定值。
        dispatcher.Register(new SubagentTool(registry, subagentRuntimeFactory, sessionId, ""));
        dispatcher.Register(new SubagentListTool(registry));
        dispatcher.Register(new SubagentResultTool(registry));
    }

    /// <summary>按优先级构建当前工作区与用户目录的 SDK <see cref="SkillDiscovery"/>。</summary>
    public static SkillDiscovery CreateSkillDiscovery(string workspace)
    {
        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<SkillRoot>();

        if (!string.IsNullOrWhiteSpace(workspace))
        {
            var fullWs = Path.GetFullPath(workspace);
            roots.Add(new SkillRoot(1, "workspace", Path.Combine(fullWs, ".dougong", "skills")));
            roots.Add(new SkillRoot(2, "workspace-agents", Path.Combine(fullWs, ".agents", "skills")));
        }

        if (!string.IsNullOrWhiteSpace(userHome))
        {
            roots.Add(new SkillRoot(3, "user", Path.Combine(userHome, ".dougong-desktop", "skills")));
            roots.Add(new SkillRoot(4, "user-agents", Path.Combine(userHome, ".agents", "skills")));
        }

        return new SkillDiscovery(roots);
    }

    /// <summary>扫描当前工作区与用户目录的 Skill 清单并投影为 IPC <see cref="SkillInfo"/>。</summary>
    public static IReadOnlyList<SkillInfo> DiscoverSkills(string workspace)
    {
        var catalog = CreateSkillDiscovery(workspace).Discover();
        return
        [
            .. catalog.Skills.Select(s => new SkillInfo(
                Name: s.Name,
                Description: s.Description,
                WhenToUse: string.IsNullOrWhiteSpace(s.WhenToUse) ? null : s.WhenToUse,
                Source: s.Source,
                UserInvocable: s.UserInvocable,
                ModelInvocable: s.ModelInvocable,
                Path: s.Path)),
        ];
    }

    public void Dispose()
    {
        _client?.Dispose();
        if (_memoryStore is not null)
        {
            try { _memoryStore.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            catch { /* 忽略释放异常 */ }
            _memoryStore = null;
        }
        _memoryGate.Dispose();
    }
}

/// <summary>MCP 服务配置本地持久化（<c>~/.dougong-desktop/mcp-servers.json</c>）。</summary>
public static class McpServerConfigStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".dougong-desktop", "mcp-servers.json");

    public static IReadOnlyList<McpServerConfig> Load(string? path = null)
    {
        var target = path ?? DefaultPath;
        if (!File.Exists(target)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<McpServerConfig>>(File.ReadAllText(target), Json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static void Save(IReadOnlyList<McpServerConfig> servers, string? path = null)
    {
        var target = path ?? DefaultPath;
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = target + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(servers, Json));
        File.Move(temp, target, overwrite: true);
    }
}

/// <summary>定时自动化任务持久化（<c>~/.dougong-desktop/scheduled-tasks.json</c>）。</summary>
public static class ScheduledTaskStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".dougong-desktop", "scheduled-tasks.json");

    public static IReadOnlyList<ScheduledTaskInfo> Load(string? path = null)
    {
        var target = path ?? DefaultPath;
        if (!File.Exists(target)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<ScheduledTaskInfo>>(File.ReadAllText(target), Json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static void Save(IReadOnlyList<ScheduledTaskInfo> tasks, string? path = null)
    {
        var target = path ?? DefaultPath;
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = target + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(tasks, Json));
        File.Move(temp, target, overwrite: true);
    }
}

/// <summary>将激活的 Agent 预设系统提示词作为独立分节注入 <see cref="SystemPromptBuilder"/>。</summary>
internal sealed class AgentPresetPromptSection(string name, string content) : ISystemPromptSection
{
    public string Name => $"agent-preset:{name}";
    public int Order => 150;

    public ValueTask<string?> BuildAsync(SystemPromptContext context, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<string?>($"# Agent 预设：{name}\n\n{content}");
}

/// <summary>Agent 预设持久化存储（<c>~/.dougong-desktop/agent-presets.json</c>）。</summary>
public static class AgentPresetStore
{
    private sealed record PersistedPresetDocument(
        string? ActivePresetId,
        List<AgentPresetInfo>? CustomPresets);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    // 对齐 DSH ui-agent-preset/src/client/locales.ts:95-103（保留 builtin-general ID 兼容旧配置）
    private static readonly AgentPresetInfo[] BuiltInPresets =
    [
        new(
            Id: "builtin-general",
            Name: "标准模式",
            Description: "处理代码、文件和资料，适合大多数任务。Agent 会按需使用检索、编辑和终端等工具。",
            SystemPrompt: string.Empty,
            IsBuiltIn: true),
        new(
            Id: "builtin-ptc",
            Name: "PTC 模式",
            Description: "包含标准模式的所有能力，更适合批量调用工具，并对结果进行筛选、整理、去重、统计或汇总的任务。",
            SystemPrompt: "你运行在 PTC 批量工具协作模式。优先并行或批量调用检索、读取与脚本工具，对多源结果先完成筛选、去重、统计与结构化汇总，再输出结论。",
            IsBuiltIn: true),
        new(
            Id: "builtin-minimal",
            Name: "极简模式",
            Description: "Agent 使用终端和图片读取工具，并支持上下文压缩，适合测试和对比其基础表现。",
            SystemPrompt: "你运行在极简模式。尽量只使用最直接的终端命令与基础读取能力完成任务，保持上下文精炼与回复克制。",
            IsBuiltIn: true),
        new(
            Id: "builtin-creator",
            Name: "创造模式",
            Description: "用对话定制工作台：让 Agent 编写插件，添加新功能或界面；也能组合工具和提示词，创建自己的模式。",
            SystemPrompt: "你运行在创造模式。帮助用户设计、编写与验证插件、工作流、自定义工具组合和 Agent 预设模式。",
            IsBuiltIn: true),
    ];

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".dougong-desktop", "agent-presets.json");

    public static (IReadOnlyList<AgentPresetInfo> Presets, string? ActiveId) Load(string? path = null)
    {
        PersistedPresetDocument? doc = null;
        var target = path ?? DefaultPath;
        if (File.Exists(target))
        {
            try { doc = JsonSerializer.Deserialize<PersistedPresetDocument>(File.ReadAllText(target), Json); }
            catch { doc = null; }
        }

        var rawActiveId = string.IsNullOrWhiteSpace(doc?.ActivePresetId) ? "builtin-general" : doc!.ActivePresetId;
        var customList = doc?.CustomPresets?.Where(c => !string.IsNullOrWhiteSpace(c.Id) && BuiltInPresets.All(b => b.Id != c.Id)).ToList() ?? [];
        var activeId = BuiltInPresets.Any(b => b.Id == rawActiveId) || customList.Any(c => c.Id == rawActiveId)
            ? rawActiveId
            : "builtin-general";
        var all = new List<AgentPresetInfo>();
        foreach (var b in BuiltInPresets)
            all.Add(b with { IsBuiltIn = true, IsActive = string.Equals(b.Id, activeId, StringComparison.Ordinal) });

        foreach (var c in customList)
            all.Add(c with { IsBuiltIn = false, IsActive = string.Equals(c.Id, activeId, StringComparison.Ordinal) });

        return (all, activeId);
    }

    public static AgentPresetInfo? GetActive(string? path = null)
    {
        var (presets, activeId) = Load(path);
        return presets.FirstOrDefault(p => string.Equals(p.Id, activeId, StringComparison.Ordinal));
    }

    public static (IReadOnlyList<AgentPresetInfo> Presets, string? ActiveId) SaveCustom(
        AgentPresetInfo preset, string? path = null)
    {
        var (all, activeId) = Load(path);
        var customs = all.Where(p => !p.IsBuiltIn).ToList();
        var id = string.IsNullOrWhiteSpace(preset.Id) ? $"preset-{Guid.NewGuid():N}"[..15] : preset.Id.Trim();
        var clean = preset with
        {
            Id = id,
            Name = preset.Name.Trim(),
            Description = preset.Description?.Trim() ?? string.Empty,
            SystemPrompt = preset.SystemPrompt?.Trim() ?? string.Empty,
            IsBuiltIn = false,
            IsActive = false,
        };
        var idx = customs.FindIndex(c => string.Equals(c.Id, id, StringComparison.Ordinal));
        if (idx >= 0) customs[idx] = clean;
        else customs.Add(clean);

        WriteDoc(new PersistedPresetDocument(activeId, customs), path);
        return Load(path);
    }

    public static (IReadOnlyList<AgentPresetInfo> Presets, string? ActiveId) DeleteCustom(
        string id, string? path = null)
    {
        var (all, activeId) = Load(path);
        var customs = all.Where(p => !p.IsBuiltIn && !string.Equals(p.Id, id, StringComparison.Ordinal)).ToList();
        var nextActive = string.Equals(activeId, id, StringComparison.Ordinal) ? "builtin-general" : activeId;
        WriteDoc(new PersistedPresetDocument(nextActive, customs), path);
        return Load(path);
    }

    public static (IReadOnlyList<AgentPresetInfo> Presets, string? ActiveId) Activate(
        string? id, string? path = null)
    {
        var (all, _) = Load(path);
        var customs = all.Where(p => !p.IsBuiltIn).ToList();
        var targetId = string.IsNullOrWhiteSpace(id) ? "builtin-general" : id.Trim();
        if (!all.Any(p => string.Equals(p.Id, targetId, StringComparison.Ordinal)))
            targetId = "builtin-general";
        WriteDoc(new PersistedPresetDocument(targetId, customs), path);
        return Load(path);
    }

    private static void WriteDoc(PersistedPresetDocument doc, string? path)
    {
        var target = path ?? DefaultPath;
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = target + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(doc, Json));
        File.Move(temp, target, overwrite: true);
    }
}

/// <summary>
/// 磁盘会话索引与恢复投影：
/// 在 <c>{SessionDirectory}/{sessionId}.jsonl</c> 旁维护轻量的 <c>.meta.json</c> 元数据
/// （标题、工作区、更新时间、条目数），让重启或模型热切换后侧栏可列出并无损恢复历史会话。
/// </summary>
public static class SessionIndexStore
{
    public sealed record SessionMetadata(
        string Id,
        string Title,
        string Workspace,
        DateTimeOffset UpdatedAt,
        int ItemCount);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static string JsonlPath(string sessionDirectory, string sessionId) =>
        Path.Combine(sessionDirectory, $"{sessionId}.jsonl");

    public static string MetaPath(string sessionDirectory, string sessionId) =>
        Path.Combine(sessionDirectory, $"{sessionId}.meta.json");

    public static bool Exists(string sessionDirectory, string sessionId) =>
        !string.IsNullOrWhiteSpace(sessionId)
        && File.Exists(JsonlPath(sessionDirectory, sessionId));

    public static void SaveMetadata(string sessionDirectory, SessionMetadata metadata)
    {
        try
        {
            Directory.CreateDirectory(sessionDirectory);
            var path = MetaPath(sessionDirectory, metadata.Id);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(metadata, Json));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[framework] 写入会话元数据失败（{metadata.Id}）：{ex.Message}");
        }
    }

    public static SessionMetadata? ReadMetadata(string sessionDirectory, string sessionId)
    {
        var path = MetaPath(sessionDirectory, sessionId);
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<SessionMetadata>(File.ReadAllText(path), Json);
        }
        catch
        {
            return null;
        }
    }

    public static void Rename(string sessionDirectory, string sessionId, string newTitle, string defaultWorkspace)
    {
        var existing = ReadMetadata(sessionDirectory, sessionId);
        SaveMetadata(sessionDirectory, new SessionMetadata(
            Id: sessionId,
            Title: newTitle.Trim(),
            Workspace: existing?.Workspace ?? defaultWorkspace,
            UpdatedAt: DateTimeOffset.Now,
            ItemCount: existing?.ItemCount ?? 0));
    }

    public static bool Delete(string sessionDirectory, string sessionId)
    {
        var removed = false;
        var jsonl = JsonlPath(sessionDirectory, sessionId);
        var meta = MetaPath(sessionDirectory, sessionId);
        var cwd = JsonlWorkingDirectoryStore.PathFor(jsonl);

        foreach (var path in new[] { jsonl, meta, cwd })
        {
            if (!File.Exists(path)) continue;
            File.Delete(path);
            removed = true;
        }

        return removed;
    }

    /// <summary>
    /// 通过 SDK <see cref="SessionBranch.CreateAsync"/> 从指定会话复制出一条独立分支会话，
    /// 并为其写入初始元数据。
    /// </summary>
    public static async Task<SessionMetadata> BranchAsync(
        string sessionDirectory,
        string sourceSessionId,
        string newSessionId,
        string? customTitle,
        string defaultWorkspace,
        CancellationToken cancellationToken = default)
    {
        var sourceJsonl = JsonlPath(sessionDirectory, sourceSessionId);
        if (!File.Exists(sourceJsonl))
            throw new FileNotFoundException($"找不到源会话记录：{sourceSessionId}", sourceJsonl);

        var targetJsonl = JsonlPath(sessionDirectory, newSessionId);
        await SessionBranch.CreateAsync(sourceJsonl, targetJsonl, newSessionId, null, cancellationToken)
            .ConfigureAwait(false);

        var sourceMeta = ReadMetadata(sessionDirectory, sourceSessionId);
        var baseTitle = !string.IsNullOrWhiteSpace(sourceMeta?.Title) ? sourceMeta.Title : "历史会话";
        var branchTitle = !string.IsNullOrWhiteSpace(customTitle)
            ? customTitle.Trim()
            : $"{baseTitle}（分支）";
        var meta = new SessionMetadata(
            Id: newSessionId,
            Title: branchTitle,
            Workspace: sourceMeta?.Workspace ?? defaultWorkspace,
            UpdatedAt: DateTimeOffset.Now,
            ItemCount: sourceMeta?.ItemCount ?? 0);
        SaveMetadata(sessionDirectory, meta);
        return meta;
    }

    /// <summary>
    /// 扫描会话目录中的所有 <c>*.jsonl</c>，返回按更新时间倒序排列的会话摘要。
    /// 优先采用内存活跃会话的实时状态；磁盘历史会话按 <c>.meta.json</c> 或 JSONL 首条用户输入推导标题。
    /// </summary>
    public static async Task<IReadOnlyList<SessionSummary>> ListAllAsync(
        string sessionDirectory,
        string defaultWorkspace,
        IReadOnlyDictionary<string, SessionSummary>? activeSessions = null,
        CancellationToken cancellationToken = default)
    {
        var merged = new Dictionary<string, SessionSummary>(StringComparer.Ordinal);

        if (activeSessions is not null)
        {
            foreach (var (id, summary) in activeSessions)
                merged[id] = summary;
        }

        if (Directory.Exists(sessionDirectory))
        {
            foreach (var jsonl in Directory.EnumerateFiles(sessionDirectory, "*.jsonl"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sessionId = Path.GetFileNameWithoutExtension(jsonl);
                if (string.IsNullOrWhiteSpace(sessionId) || merged.ContainsKey(sessionId))
                    continue;

                var meta = ReadMetadata(sessionDirectory, sessionId);
                string title;
                string workspace;
                DateTimeOffset updatedAt;
                int itemCount;

                if (meta is not null)
                {
                    title = string.IsNullOrWhiteSpace(meta.Title) ? "历史会话" : meta.Title;
                    workspace = string.IsNullOrWhiteSpace(meta.Workspace) ? defaultWorkspace : meta.Workspace;
                    updatedAt = meta.UpdatedAt;
                    itemCount = meta.ItemCount;
                }
                else
                {
                    try
                    {
                        var derived = await SessionTitle.ReadAsync(jsonl, cancellationToken).ConfigureAwait(false);
                        title = string.IsNullOrWhiteSpace(derived)
                                || string.Equals(derived, SessionTitle.Empty, StringComparison.Ordinal)
                                || string.Equals(derived, SessionTitle.Unreadable, StringComparison.Ordinal)
                            ? "历史会话"
                            : derived;
                    }
                    catch
                    {
                        title = "历史会话";
                    }

                    workspace = defaultWorkspace;
                    updatedAt = new DateTimeOffset(File.GetLastWriteTimeUtc(jsonl), TimeSpan.Zero).ToLocalTime();
                    itemCount = 0;
                }

                merged[sessionId] = new SessionSummary(
                    Id: sessionId,
                    Title: title,
                    Workspace: workspace,
                    UpdatedAt: updatedAt,
                    ItemCount: itemCount,
                    HasPendingApproval: false);
            }
        }

        return [.. merged.Values.OrderByDescending(s => s.UpdatedAt)];
    }

    /// <summary>
    /// 把 <see cref="SessionRecovery.ReplayAsync"/> 恢复出来的已提交消息序列投影回 UI 渲染用的 <see cref="TurnSnapshot"/> 列表。
    /// 每个 <see cref="AgentRole.User"/> 开启一个新回合，后续的助手正文与工具调用/结果挂在同一个回合内。
    /// </summary>
    public static IReadOnlyList<TurnSnapshot> ReconstructTurns(
        IReadOnlyList<AgentMessage> history,
        DateTimeOffset fallbackTime)
    {
        if (history.Count == 0) return [];

        var turns = new List<TurnSnapshot>();
        List<ConversationItem>? currentItems = null;
        Dictionary<string, int>? toolIndexByInvocation = null;
        var turnNumber = 0;
        var itemNumber = 0;

        void StartTurn()
        {
            turnNumber++;
            currentItems = [];
            toolIndexByInvocation = new Dictionary<string, int>(StringComparer.Ordinal);
            turns.Add(new TurnSnapshot(
                Id: $"turn-r{turnNumber:D4}",
                StartedAt: fallbackTime,
                Status: TurnStatus.Completed,
                Items: currentItems));
        }

        foreach (var msg in history)
        {
            switch (msg.Role)
            {
                case AgentRole.User:
                    StartTurn();
                    currentItems!.Add(new UserMessageItem
                    {
                        Id = $"item-r{++itemNumber:D5}",
                        At = fallbackTime,
                        Text = msg.Content ?? string.Empty,
                    });
                    break;

                case AgentRole.Assistant:
                    if (currentItems is null) StartTurn();

                    if (!string.IsNullOrEmpty(msg.Content))
                    {
                        currentItems!.Add(new AssistantMessageItem
                        {
                            Id = $"item-r{++itemNumber:D5}",
                            At = fallbackTime,
                            Text = msg.Content,
                            IsStreaming = false,
                        });
                    }

                    if (msg.ToolCalls is { Count: > 0 } calls)
                    {
                        foreach (var call in calls)
                        {
                            var (rawCallId, toolId, arguments) = call;
                            var invocationId = string.IsNullOrWhiteSpace(rawCallId)
                                ? $"rec-{++itemNumber:D5}"
                                : rawCallId;
                            var argsJson = arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                                ? "{}"
                                : arguments.GetRawText();

                            var idx = currentItems!.Count;
                            currentItems.Add(new ToolCallItem
                            {
                                Id = EventProjection.ToolItemId(invocationId),
                                At = fallbackTime,
                                InvocationId = invocationId,
                                ToolName = string.IsNullOrWhiteSpace(toolId) ? "tool" : toolId,
                                ArgumentsJson = argsJson,
                                Status = ToolCallStatus.Succeeded,
                            });
                            toolIndexByInvocation![invocationId] = idx;
                        }
                    }
                    break;

                case AgentRole.Tool:
                    if (currentItems is null) StartTurn();

                    var callId = msg.ToolCallId;
                    if (!string.IsNullOrWhiteSpace(callId)
                        && toolIndexByInvocation!.TryGetValue(callId, out var existingIdx)
                        && currentItems![existingIdx] is ToolCallItem existingTool)
                    {
                        currentItems[existingIdx] = existingTool with
                        {
                            Status = ToolCallStatus.Succeeded,
                            ResultText = msg.Content,
                        };
                    }
                    else
                    {
                        var syntheticId = string.IsNullOrWhiteSpace(callId)
                            ? $"rec-{++itemNumber:D5}"
                            : callId;
                        currentItems!.Add(new ToolCallItem
                        {
                            Id = EventProjection.ToolItemId(syntheticId),
                            At = fallbackTime,
                            InvocationId = syntheticId,
                            ToolName = msg.ToolId ?? "tool",
                            ArgumentsJson = "{}",
                            ResultText = msg.Content,
                            Status = ToolCallStatus.Succeeded,
                        });
                    }
                    break;
            }
        }

        return turns;
    }
}
