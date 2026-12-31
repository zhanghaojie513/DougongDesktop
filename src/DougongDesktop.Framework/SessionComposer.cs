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

    /// <summary>子智能体最大委派深度（>= 0，默认对齐 dsh 为 1；0 表示禁用子智能体）。</summary>
    public int SubagentMaxDepth { get; init; } = BuiltInPluginsConfigStore.DefaultSubagentMaxDepth;

    /// <summary>子智能体最大并行数（>= 1，默认对齐 dsh 为 8）。</summary>
    public int SubagentMaxConcurrency { get; init; } = BuiltInPluginsConfigStore.DefaultSubagentMaxActive;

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

        var pluginCfg = BuiltInPluginsConfigStore.Load();
        var depth = pluginCfg.SubagentMaxDepth ?? saved.SubagentMaxDepth ?? BuiltInPluginsConfigStore.DefaultSubagentMaxDepth;
        depth = Math.Max(0, depth);
        var conc = pluginCfg.SubagentMaxActive ?? saved.SubagentMaxConcurrency ?? BuiltInPluginsConfigStore.DefaultSubagentMaxActive;
        conc = Math.Max(1, conc);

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
    public DesktopHarnessMonitor? HarnessMonitor { get; init; }
    private DshSidecarBridge? _dshSidecar;
    private DshPluginManager? _dshPluginManager;
    private DshMarketService? _dshMarketService;

    /// <summary>挂载 L2 DSH Cordis Sidecar 桥接实例，使已启用的 DSH 插件工具/Skill/Prompt 自动进入每个会话。</summary>
    public void AttachDshSidecar(DshSidecarBridge bridge) => _dshSidecar = bridge;

    /// <summary>挂载 DSH 插件管理与市场索引服务，使内置的 <c>plugin_manager</c> / <c>plugin_market</c> 工具真实可用。</summary>
    public void AttachDshPluginServices(DshPluginManager pluginManager, DshMarketService marketService)
    {
        _dshPluginManager = pluginManager;
        _dshMarketService = marketService;
    }

    private ComputerUseService? _computerUse;
    private Action? _onAgentPresetsChanged;
    private Action? _onNativePluginsChanged;
    private readonly NativeAgentExtensionLoader _nativeAgentExtensions = new();

    /// <summary>当前进程托管的原生 .NET / NuGet 后端 AI 扩展加载器。</summary>
    public NativeAgentExtensionLoader NativeAgentExtensions => _nativeAgentExtensions;

    /// <summary>挂载进程唯一的 macOS Computer Use 服务，使插件页撤销授权在活跃会话即时生效。</summary>
    public void AttachComputerUseService(ComputerUseService service) => _computerUse = service;

    /// <summary>挂载预设变更回调，供创造模式 <c>agent_preset</c> 工具修改或激活预设后即时推送 UI 并刷新空闲会话。</summary>
    public void AttachAgentPresetChangedCallback(Action callback) => _onAgentPresetsChanged = callback;

    /// <summary>挂载原生 NuGet 插件变更回调，供 <c>plugin_manager</c> 安装/卸载 <c>.nupkg</c> 后刷新空闲会话并推送最新 Skill 列表。</summary>
    public void AttachNativePluginsChangedCallback(Action callback) => _onNativePluginsChanged = callback;
    private MemoryStore? _memoryStore;
    private IMemoryInjector? _memoryInjector;
    private readonly ProjectDecisionService _projectDecisions;
    private readonly TaskHandoffService _handoffs;
    public void AttachHandoffSourceLookup(Func<string, SessionRuntime?> lookup) => _handoffs.FindLiveSource = lookup;
    public Task<TaskHandoffsEvent> ExecuteHandoffAsync(TaskHandoffCommand command, CancellationToken ct) =>
        _handoffs.ExecuteAsync(command, ct);
    public Task<HandoffResumePlan> BuildHandoffResumeAsync(TaskHandoffCommand command, CancellationToken ct) =>
        _handoffs.BuildResumePlanAsync(command, ct);

    public Task<ProjectMemoriesEvent> ExecuteProjectMemoryAsync(ProjectMemoryCommand command, CancellationToken ct) =>
        _projectDecisions.ExecuteAsync(command, ct);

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

    public SessionComposer(EngineOptions options) : this(options, null, null) { }

    /// <summary>Allows independent hosts and checks to own journals without touching the default user state.</summary>
    public SessionComposer(EngineOptions options, string? projectDecisionPath, string? handoffPath)
    {
        _options = options;
        _client = CreateClient(options);
        _projectDecisions = new ProjectDecisionService(projectDecisionPath);
        _handoffs = new TaskHandoffService(_projectDecisions, options.SessionDirectory, handoffPath);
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

        // 必须走"显式传密钥"的重载，并包装多模态截图附件注入器与推理等级透传器（均对每轮请求实时热生效）。
        return new ReasoningEffortChatClient(
            new MultimodalScreenshotChatClient(ChatClientFactory.Create(config, options.ApiKey)));
    }

    /// <summary>
    /// 按路由（<c>providerId/modelId</c> 或纯 <c>modelId</c>）从已保存提供商档案构造专用 <see cref="IChatClient"/>，
    /// 供内置插件「子智能体」默认模型或模型选择能力真实路由调用。找不到可用档案时返回 null（调用方回退父 Agent 模型）。
    /// </summary>
    public static IChatClient? CreateClientForRoute(string? route)
    {
        if (string.IsNullOrWhiteSpace(route)) return null;
        var trimmed = route.Trim();
        var slash = trimmed.IndexOf('/');
        var providerId = slash > 0 ? trimmed[..slash].Trim() : null;
        var modelId = slash > 0 ? trimmed[(slash + 1)..].Trim() : trimmed;
        if (string.IsNullOrWhiteSpace(modelId)) return null;

        var saved = ProviderConfigStore.Load();
        if (saved?.Profiles is { Count: > 0 } profiles)
        {
            ProviderConfigStore.PersistedProviderProfile? match = null;
            if (!string.IsNullOrWhiteSpace(providerId))
            {
                profiles.TryGetValue(providerId, out match);
            }
            else
            {
                match = profiles.Values.FirstOrDefault(p =>
                    !string.IsNullOrWhiteSpace(p.BaseUrl) && !string.IsNullOrWhiteSpace(p.ApiKey));
            }

            if (match is not null
                && !string.IsNullOrWhiteSpace(match.BaseUrl)
                && !string.IsNullOrWhiteSpace(match.ApiKey))
            {
                var proto = EngineOptions.ParseProtocol(match.Protocol);
                var cfg = new ChatProviderConfig
                {
                    Name = $"dougong-subagent-{providerId ?? "default"}",
                    BaseUrl = match.BaseUrl.Trim(),
                    Model = modelId,
                    Protocol = proto,
                    MessagesPath = match.MessagesPath,
                };
                return new ReasoningEffortChatClient(
                    new MultimodalScreenshotChatClient(ChatClientFactory.Create(cfg, match.ApiKey.Trim())));
            }
        }

        return null;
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
        Func<UserQuestionRequest, CancellationToken, Task<UserQuestionResponse?>>? askUserQuestion = null,
        string? handoffInput = null)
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

        var capture = HarnessMonitor?.Capture(currentOptions);
        if (capture != null) client = capture.WrapClient(client);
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
        // 会话级 Agent 模式锁定（对齐 DSH presetForSession）：
        // 已有会话恢复时沿用当初创建时写入 .meta.json 的 AgentPresetId；
        // 仅新建会话（尚无已记录预设）才取当前全局选中的默认预设。
        var lockedPresetId = !string.IsNullOrWhiteSpace(existingMeta?.AgentPresetId)
            ? existingMeta!.AgentPresetId
            : null;
        var activePreset = lockedPresetId is not null
            ? AgentPresetStore.FindById(lockedPresetId) ?? AgentPresetStore.GetActive()
            : AgentPresetStore.GetActive();
        var activePresetId = lockedPresetId ?? activePreset?.Id ?? "builtin-general";
        var activePresetName = activePreset is not null
            ? AgentPresetStore.FormatDisplayName(activePreset)
            : (!string.IsNullOrWhiteSpace(existingMeta?.AgentPresetName) ? existingMeta!.AgentPresetName : "标准模式");
        var harnessPluginScope = HarnessMonitor is not null
            ? await HarnessMonitor.AttachActivePluginsAsync(sessionId, cancellationToken).ConfigureAwait(false)
            : null;
        PersistentShell? persistentShell = null;
        McpSessionBridge? mcpBridge = null;
        PtcExecutorSession? ptcSession = null;
        KernelAgentHost kernelHost;
        TaskContextSession taskContext;
        try
        {
            var skillDiscovery = CreateSkillDiscovery(
                workspace, activePresetId, _nativeAgentExtensions, sessionId, harnessPluginScope?.SkillRootDirectories);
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
            var planMode = new PlanModeState();
            var promptBuilder = new SystemPromptBuilder();
            promptBuilder.Add(new WorkspaceSection());
            promptBuilder.Add(new WorkspaceInstructionsSection());
            promptBuilder.Add(new FileToolPolicySection());
            promptBuilder.Add(new TimeContextPromptSection());
            promptBuilder.Add(new PlanModePromptSection(planMode));
            if (activePreset is { SystemPrompt: { Length: > 0 } })
                promptBuilder.Add(new AgentPresetPromptSection(activePreset.Name, activePreset.SystemPrompt));
            var activePlugins = BuiltInPluginsConfigStore.Current;
            if (activePlugins.SubagentAllowModelSelection && activePlugins.SubagentAllowedModels is { Count: > 0 })
                promptBuilder.Add(new SubagentModelPolicyPromptSection(activePlugins.SubagentDefaultModel, activePlugins.SubagentAllowedModels));
            var isMinimalPreset = string.Equals(activePresetId, "builtin-minimal", StringComparison.OrdinalIgnoreCase);
            promptBuilder.Add(new AgentTeamPromptSection(
                subagentAvailableProvider: () =>
                    !isMinimalPreset
                    && (BuiltInPluginsConfigStore.Current.SubagentMaxDepth ?? BuiltInPluginsConfigStore.DefaultSubagentMaxDepth) > 0));
            promptBuilder.Add(new ExperimentalPluginsPromptSection());
            if (_dshSidecar is not null)
                promptBuilder.Add(new DshSidecarPromptSection(_dshSidecar, sessionId, workspace));
            foreach (var nativeSection in _nativeAgentExtensions.CreatePromptSectionsForSession(sessionId, workspace))
                promptBuilder.Add(nativeSection);
            if (harnessPluginScope is not null)
            {
                foreach (var harnessSection in harnessPluginScope.CreatePromptSections())
                    promptBuilder.Add(harnessSection);
            }

            // 实验性插件「自动授权审查」：在审批链外层挂载安全审查包装器（关闭时直通原审批器，开启时高风险仍回退人工审批）
            IToolApprover effectiveApprover = new AutoReviewToolApprover(
                approver,
                () => BuiltInPluginsConfigStore.IsExperimentalEnabled("auto-review"));

            if (BuiltInPluginsConfigStore.IsExperimentalEnabled("persistent-terminal"))
            {
                var timeoutMs = activePlugins.ShellTimeoutMs ?? BuiltInPluginsConfigStore.DefaultShellTimeoutMs;
                var maxOut = activePlugins.ShellMaxOutputBytes ?? BuiltInPluginsConfigStore.DefaultShellMaxOutputBytes;
                persistentShell = new PersistentShell(workspace, TimeSpan.FromMilliseconds(timeoutMs), maxOut);
            }

            var savedContextPolicy = existingMeta is not null && string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(existingMeta.Workspace)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace)),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                ? existingMeta.ContextPolicy : null;
            taskContext = new TaskContextSession(workspace, _projectDecisions, _handoffs, savedContextPolicy);

            // 连接已启用的外部 MCP 服务（stdio / Streamable HTTP & SSE），故障隔离不阻塞会话创建
            var mcpServers = McpServerConfigStore.Load();
            if (mcpServers.Any(s => s.Enabled))
            {
                mcpBridge = await McpSessionBridge.ConnectAsync(mcpServers, workspace, ct: cancellationToken)
                    .ConfigureAwait(false);
            }

            kernelHost = await KernelAgentHost.CreateAsync(
                store,
                createDispatcher: async (resolvedApprover, resolvedStore, ct) =>
                {
                    // dispatcher 是唯一执行入口，外层套 Agent 循环并发闸门 + 工具结果精简器（对齐 dsh tool-result-pruner）。
                    var innerDispatcher = new ToolDispatcher(
                        approver: resolvedApprover,
                        sessionId: sessionId,
                        workspace: workspace,
                        pathGuard: new WorkspacePathGuard(workspace));
                    var cappedDispatcher = new ConcurrencyCappedDispatcher(
                        innerDispatcher,
                        () => string.Equals(activePresetId, "builtin-ptc", StringComparison.OrdinalIgnoreCase)
                            ? Math.Max(BuiltInPluginsConfigStore.GetEffectiveMaxParallel(), 4)
                            : BuiltInPluginsConfigStore.GetEffectiveMaxParallel());
                    IToolDispatcher dispatcher = new ToolResultPrunerDispatcher(cappedDispatcher);

                    if (string.Equals(activePresetId, "builtin-ptc", StringComparison.OrdinalIgnoreCase))
                        ptcSession = new PtcExecutorSession(cappedDispatcher, workspace);

                    RegisterBuiltInTools(
                        dispatcher, workspace, resolvedStore, subagents, sessionId,
                        // 子运行时工厂：**与主对话独立、可按「子智能体默认模型」独立路由，但共享 store**。
                        request =>
                        {
                            var latestPlugins = BuiltInPluginsConfigStore.Current;
                            var subClient = CreateClientForRoute(latestPlugins.SubagentDefaultModel) ?? client!;
                            var subLoop = new LoopAgentRuntime(
                                subClient,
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
                        skillDiscovery,
                        sessionDirectory: currentOptions.SessionDirectory,
                        modelName: currentOptions.Model,
                        contextWindowTokens: contextWindowTokens,
                        persistentShell: persistentShell,
                        dshSidecar: _dshSidecar,
                        planMode: planMode,
                        dshPluginManager: _dshPluginManager,
                        dshMarketService: _dshMarketService,
                        mcpBridge: mcpBridge,
                        computerUse: _computerUse,
                        activePresetId: activePresetId,
                        onAgentPresetsChanged: _onAgentPresetsChanged,
                        ptcSession: ptcSession,
                        nativeAgentExtensions: _nativeAgentExtensions,
                        onNativePluginsChanged: _onNativePluginsChanged);
                    if (!isMinimalPreset)
                    {
                        try
                        {
                            await _projectDecisions.RegisterToolsAsync(dispatcher, workspace, ct);
                        }
                        catch (Exception) when (!ct.IsCancellationRequested)
                        {
                            await emitEngineEvent(new EngineStatusEvent
                            {
                                Sequence = nextSequence(), State = EngineState.Ready,
                                Detail = "项目决策记忆暂不可用，请在设置中检查存储状态。当前会话继续运行。",
                            });
                        }
                    }
                    harnessPluginScope?.AttachToDispatcher(innerDispatcher, dispatcher);
                    return dispatcher;
                },
                createRuntime: (dispatcherAccessor, resolvedStore) =>
                {
                    // 给子 agent 工厂用（见上面 dispatcherAccessorRef 的注释）
                    dispatcherAccessorRef = dispatcherAccessor;
                    var resolvedUserContext = harnessPluginScope is not null
                        ? harnessPluginScope.ComposeUserContext(taskContext.BuildForRunAsync)
                        : taskContext.BuildForRunAsync;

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
                            UserContext = resolvedUserContext,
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
                            UserContext = resolvedUserContext,
                        };
                },
                approver: effectiveApprover,
                diagnostics: Console.Error,
                cancellationToken: cancellationToken).ConfigureAwait(false);

        }
        catch
        {
            if (harnessPluginScope is not null) await harnessPluginScope.DisposeAsync().ConfigureAwait(false);
            persistentShell?.Dispose();
            if (ptcSession is not null) await ptcSession.DisposeAsync().ConfigureAwait(false);
            if (mcpBridge is not null) await mcpBridge.DisposeAsync().ConfigureAwait(false);
            await store.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        var runtime = kernelHost.ResolveRuntime();
        if (harnessPluginScope is not null)
            runtime = harnessPluginScope.WrapCompletionChecks(runtime);
        if (capture != null)
        {
            runtime = HarnessMonitor!.WithQuality(runtime,client,store,currentOptions,capture);
            runtime = capture.WrapRuntime(runtime);
        }
        else runtime = ChatEvolution.Wrap(runtime,client,store,null,null);
        var sessionDir = currentOptions.SessionDirectory;

        void PersistMetadata(SessionRuntime sr)
        {
            var summary = sr.Summary();
            SessionIndexStore.SaveMetadata(sessionDir, new SessionIndexStore.SessionMetadata(
                Id: summary.Id,
                Title: summary.Title,
                Workspace: summary.Workspace,
                UpdatedAt: summary.UpdatedAt,
                ItemCount: summary.ItemCount,
                HandoffInput: handoffInput ?? existingMeta?.HandoffInput)
            {
                ContextPolicy = taskContext.Policy,
                LatestUsage = sr.LatestUsageSnapshot() ?? existingMeta?.LatestUsage,
                TurnUsages = sr.TurnUsagesSnapshot() is { Count: > 0 } tu ? tu : existingMeta?.TurnUsages,
                AgentPresetId = sr.AgentPresetId ?? existingMeta?.AgentPresetId ?? activePresetId,
                AgentPresetName = sr.AgentPresetName ?? existingMeta?.AgentPresetName ?? activePresetName,
            });
        }

        var compositeOwner = new CompositeAsyncDisposable(kernelHost as IAsyncDisposable, persistentShell, mcpBridge, ptcSession, harnessPluginScope);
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
            owner: compositeOwner,
            initialTurns: recoveredTurns,
            initialUpdatedAt: fallbackTime,
            onMetadataChanged: PersistMetadata,
            summarizer: (transcript, ct) => SummarizeAsync(client, transcript, ct),
            contextWindowTokens: contextWindowTokens,
            requestOutputReserve: requestOutputReserve,
            initialUsage: existingMeta?.LatestUsage,
            initialTurnUsages: existingMeta?.TurnUsages,
            agentPresetId: activePresetId,
            agentPresetName: activePresetName,
            compactionPath: ManualCompaction.PathFor(sessionDir, sessionId)) { TaskContext = taskContext };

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
        SkillDiscovery? skillDiscovery = null,
        string? sessionDirectory = null,
        string? modelName = null,
        int contextWindowTokens = 0,
        PersistentShell? persistentShell = null,
        DshSidecarBridge? dshSidecar = null,
        PlanModeState? planMode = null,
        DshPluginManager? dshPluginManager = null,
        DshMarketService? dshMarketService = null,
        McpSessionBridge? mcpBridge = null,
        ComputerUseService? computerUse = null,
        string? activePresetId = null,
        Action? onAgentPresetsChanged = null,
        PtcExecutorSession? ptcSession = null,
        NativeAgentExtensionLoader? nativeAgentExtensions = null,
        Action? onNativePluginsChanged = null)
    {
        var pluginConfig = BuiltInPluginsConfigStore.Current;
        var shellTimeoutMs = pluginConfig.ShellTimeoutMs ?? BuiltInPluginsConfigStore.DefaultShellTimeoutMs;
        var shellMaxOutputBytes = pluginConfig.ShellMaxOutputBytes ?? BuiltInPluginsConfigStore.DefaultShellMaxOutputBytes;
        var searchProvider = (pluginConfig.WebSearchProvider ?? "auto").Trim().ToLowerInvariant();
        var fetchProvider = (pluginConfig.WebFetchProvider ?? "http").Trim().ToLowerInvariant();
        var isMinimalPreset = string.Equals(activePresetId, "builtin-minimal", StringComparison.OrdinalIgnoreCase);
        var isCreatorPreset = string.Equals(activePresetId, "builtin-creator", StringComparison.OrdinalIgnoreCase);
        var isPtcPreset = string.Equals(activePresetId, "builtin-ptc", StringComparison.OrdinalIgnoreCase);

        var fs = new LocalFileSystem(workspace);
        dispatcher.Register(new Dougong.Agent.ReadFileTool(fs));
        dispatcher.Register(new ListDirectoryTool(workspace));
        dispatcher.Register(new WorkingDirectoryTool(workspace));
        dispatcher.Register(new ShellTool(workspace, TimeSpan.FromMilliseconds(shellTimeoutMs), shellMaxOutputBytes));
        dispatcher.Register(new SkillTool(skillDiscovery ?? CreateSkillDiscovery(workspace, activePresetId, nativeAgentExtensions, sessionId)));
        if (askUserQuestion is not null)
            dispatcher.Register(new AskUserQuestionTool(askUserQuestion, sessionId));

        // 极简模式（builtin-minimal）：对齐 DSH，仅保留终端、基础文件/目录读取、Skill 与显式 Ralph，不挂载编辑/检索/工作流/网页/子智能体/CUA 工具。
        if (isMinimalPreset)
        {
            if (BuiltInPluginsConfigStore.IsExperimentalEnabled("ralph-loop"))
                dispatcher.Register(new RalphLoopTool(subagentRuntimeFactory, workspace));
            return;
        }

        dispatcher.Register(new WriteFileTool(fs));
        dispatcher.Register(new EditFileTool(fs));
        dispatcher.Register(new GlobTool(fs));
        dispatcher.Register(new GrepTool(fs));
        dispatcher.Register(new ScheduleTaskTool(workspace));
        dispatcher.Register(new PresentFileTool(workspace));
        dispatcher.Register(new WorkflowRunTool(workspace));
        // PTC 模式专属程序化工具调用执行器（对齐 DSH @deepseek-ai/dsh-tool-executor-ptc）
        if (isPtcPreset && ptcSession is not null)
            dispatcher.Register(new PtcExecutorTool(ptcSession));
        // 对齐 DSH presets/cordis.patch.yml vs standard.patch.yml：创造模式不挂 office_document，改为挂载 cordis_inspect + agent_preset
        if (!isCreatorPreset)
            dispatcher.Register(new OfficeDocumentTool(workspace));
        if (isCreatorPreset)
        {
            dispatcher.Register(new CordisInspectTool(dshPluginManager, nativeAgentExtensions: nativeAgentExtensions));
            dispatcher.Register(new AgentPresetManageTool(onPresetsChanged: onAgentPresetsChanged));
        }
        if (planMode is not null)
        {
            dispatcher.Register(new EnterPlanModeTool(planMode));
            dispatcher.Register(new ExitPlanModeTool(planMode));
        }
        if (dshPluginManager is not null)
        {
            dispatcher.Register(new PluginManagerAgentTool(
                dshPluginManager,
                workspace: workspace,
                nativeAgentExtensions: nativeAgentExtensions,
                onNativePluginsChanged: onNativePluginsChanged));
            if (dshMarketService is not null)
                dispatcher.Register(new PluginMarketAgentTool(dshMarketService, dshPluginManager));
        }

        if (searchProvider != "disabled")
            dispatcher.Register(new WebSearchTool(SharedWebFetchClient, BuiltInPluginsConfigStore.GetWebRuntimeSettings));

        if (fetchProvider == "http")
            dispatcher.Register(new WebFetchTool(SharedWebFetchClient));
        else if (fetchProvider != "disabled")
            dispatcher.Register(new ConfiguredWebFetchTool(SharedWebFetchClient, BuiltInPluginsConfigStore.GetWebRuntimeSettings));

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

        // 子 agent 控制与派发套件：最大递归深度为 0 时按 dsh 语义禁用子智能体派发
        var effectiveMaxDepth = pluginConfig.SubagentMaxDepth ?? BuiltInPluginsConfigStore.DefaultSubagentMaxDepth;
        if (effectiveMaxDepth > 0)
        {
            dispatcher.Register(new SubagentTool(registry, subagentRuntimeFactory, sessionId, ""));
            dispatcher.Register(new SubagentListTool(registry));
            dispatcher.Register(new SubagentResultTool(registry));
            dispatcher.Register(new SubagentControlTool(registry));
        }

        // ── 实验性插件真实工具按开关动态注册 ───────────────────────
        if (persistentShell is not null)
            dispatcher.Register(new PersistentShellTool(persistentShell));

        if (BuiltInPluginsConfigStore.IsExperimentalEnabled("session-search") && !string.IsNullOrWhiteSpace(sessionDirectory))
            dispatcher.Register(new SessionSearchTool(sessionDirectory));

        if (BuiltInPluginsConfigStore.IsExperimentalEnabled("forge-worktree"))
            dispatcher.Register(new GitForgeWorktreeTool(workspace));

        if (BuiltInPluginsConfigStore.IsExperimentalEnabled("timeline"))
            dispatcher.Register(new TimelineTaskTreeTool());

        if (BuiltInPluginsConfigStore.IsExperimentalEnabled("ralph-loop"))
            dispatcher.Register(new RalphLoopTool(subagentRuntimeFactory, workspace));

        if (OperatingSystem.IsMacOS()
            && computerUse is not null
            && BuiltInPluginsConfigStore.IsExperimentalEnabled("cua-bundle"))
        {
            dispatcher.Register(new ComputerUseTool(computerUse, sessionId, workspace, askUserQuestion));
        }

        if (BuiltInPluginsConfigStore.IsExperimentalEnabled("inspector-profile") && !string.IsNullOrWhiteSpace(sessionDirectory))
        {
            dispatcher.Register(new SessionDiagnosticsTool(
                workspace,
                sessionDirectory,
                sessionId,
                modelName ?? "(未配置)",
                contextWindowTokens,
                () => dispatcher.Tools.Select(t => t.Id).ToArray()));
        }

        if (BuiltInPluginsConfigStore.IsExperimentalEnabled("subagent-codex"))
        {
            dispatcher.Register(new ExternalCliSubagentTool(
                "codex_subagent",
                "codex",
                "使用本机 Codex CLI 委派单个开发或审查任务。",
                workspace,
                () => BuiltInPluginsConfigStore.Current.ShellTimeoutMs ?? BuiltInPluginsConfigStore.DefaultShellTimeoutMs,
                () => BuiltInPluginsConfigStore.Current.ShellMaxOutputBytes ?? BuiltInPluginsConfigStore.DefaultShellMaxOutputBytes));
        }

        if (BuiltInPluginsConfigStore.IsExperimentalEnabled("subagent-claude-code"))
        {
            dispatcher.Register(new ExternalCliSubagentTool(
                "claude_code_subagent",
                "claude",
                "使用本机 Claude Code CLI 委派单个开发或审查任务。",
                workspace,
                () => BuiltInPluginsConfigStore.Current.ShellTimeoutMs ?? BuiltInPluginsConfigStore.DefaultShellTimeoutMs,
                () => BuiltInPluginsConfigStore.Current.ShellMaxOutputBytes ?? BuiltInPluginsConfigStore.DefaultShellMaxOutputBytes));
        }

        // L2：动态挂载 Node Cordis Sidecar 中由第三方 DSH 组合包注册的工具（不允许覆盖已有内置工具 ID）
        var existingIds = new HashSet<string>(dispatcher.Tools.Select(t => t.Id), StringComparer.Ordinal);
        if (dshSidecar is not null)
        {
            foreach (var dshTool in dshSidecar.GetRegisteredTools())
            {
                if (existingIds.Add(dshTool.Name))
                    dispatcher.Register(new DshSidecarTool(dshTool, dshSidecar, sessionId, workspace));
            }
        }

        // 外部 MCP 工具桥接：注册已连接 MCP 服务通过 tools/list 发现的全部工具
        if (mcpBridge is not null)
        {
            foreach (var mcpTool in mcpBridge.Tools)
            {
                if (existingIds.Add(mcpTool.ToolId))
                    dispatcher.Register(new McpBridgeTool(mcpTool));
            }
        }

        // 原生 .NET / NuGet 后端扩展工具（~/.dougong-desktop/plugins 中实现 IDesktopAgentExtension 的程序集；不允许覆盖内置工具）
        if (nativeAgentExtensions is not null)
        {
            foreach (var nativeTool in nativeAgentExtensions.CreateToolsForSession(sessionId, workspace))
            {
                if (existingIds.Add(nativeTool.Descriptor.Id))
                    dispatcher.Register(nativeTool);
            }
        }
    }

    /// <summary>按指定 Agent 预设构造工具分发器并返回已注册工具 ID 列表（供回归测试校验不同预设的工具裁剪）。</summary>
    public static IReadOnlyList<string> InspectRegisteredToolIdsForPreset(string presetId, string workspace)
    {
        var dispatcher = new ToolDispatcher(approver: null, workspace: workspace, pathGuard: new WorkspacePathGuard(workspace));
        var registry = SubagentProjection.CreateRegistry(maxDepth: 2, maxConcurrent: 4);
        PtcExecutorSession? probePtc = string.Equals(presetId, "builtin-ptc", StringComparison.OrdinalIgnoreCase)
            ? new PtcExecutorSession(dispatcher, workspace)
            : null;
        try
        {
            RegisterBuiltInTools(
                dispatcher,
                workspace,
                store: null,
                registry: registry,
                sessionId: "preset-probe",
                subagentRuntimeFactory: _ => throw new NotSupportedException(),
                activePresetId: presetId,
                ptcSession: probePtc);
            return [.. dispatcher.Tools.Select(t => t.Id)];
        }
        finally
        {
            if (probePtc is not null)
                probePtc.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>按优先级构建当前工作区、用户目录与原生 NuGet 扩展的 SDK <see cref="SkillDiscovery"/>。</summary>
    public static SkillDiscovery CreateSkillDiscovery(
        string workspace,
        string? activePresetId = null,
        NativeAgentExtensionLoader? nativeAgentExtensions = null,
        string sessionId = "",
        IReadOnlyList<(string Source, string Directory)>? extraSkillRoots = null)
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

        if (BuiltInPluginsConfigStore.IsExperimentalEnabled("badge-skill"))
        {
            try
            {
                roots.Add(new SkillRoot(5, "builtin:badge-skill", BuiltInBadgeSkill.EnsureMaterializedRoot()));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[framework] 准备内置 dsh-badge 技能目录失败：{ex.Message}");
            }
        }

        var resolvedPresetId = activePresetId ?? AgentPresetStore.GetActive()?.Id;
        if (string.Equals(resolvedPresetId, "builtin-creator", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                roots.Add(new SkillRoot(6, "builtin:creator-doc", BuiltInCreatorDocSkill.EnsureMaterializedRoot()));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[framework] 准备创造模式内置 dsh-doc 技能目录失败：{ex.Message}");
            }
        }

        var nextRank = 7;
        if (nativeAgentExtensions is not null)
        {
            foreach (var (source, path) in nativeAgentExtensions.CollectSkillRoots(workspace, sessionId))
                roots.Add(new SkillRoot(nextRank++, source, path));
        }
        else
        {
            foreach (var pkg in NativeNuGetPluginStore.ListInstalled())
            {
                var skillsDir = Path.Combine(pkg.EntryDirectory, "skills");
                if (Directory.Exists(skillsDir))
                    roots.Add(new SkillRoot(nextRank++, $"nuget:{pkg.PackageId}", skillsDir));
            }
        }

        if (extraSkillRoots is { Count: > 0 })
        {
            foreach (var (source, path) in extraSkillRoots)
            {
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                    roots.Add(new SkillRoot(nextRank++, source, path));
            }
        }

        return new SkillDiscovery(roots);
    }

    /// <summary>使用当前已配置模型作为思考过程翻译的可选兜底通道（仅在用户或自动策略需要时调用）。</summary>
    public async Task<string?> TranslateWithActiveModelAsync(
        string text, string targetLanguage, CancellationToken cancellationToken = default)
    {
        var currentOptions = _options;
        var chatClient = CreateClient(currentOptions) ?? CreateClientForRoute(currentOptions.Model);
        if (chatClient is null) return null;

        try
        {
            var messages = new List<ChatMessage>
            {
                new(ChatRole.System,
                    $"You are a precise translator. Translate the user's reasoning text faithfully into {targetLanguage}. "
                    + "Preserve technical terms, code identifiers, and line structure. Output ONLY the translated text."),
                new(ChatRole.User, text),
            };
            var sb = new System.Text.StringBuilder();
            await foreach (var update in chatClient.GetStreamingResponseAsync(messages, cancellationToken: cancellationToken)
                .ConfigureAwait(false))
            {
                if (update.Text is { Length: > 0 } chunk) sb.Append(chunk);
            }
            return sb.ToString().Trim();
        }
        finally
        {
            if (chatClient is IDisposable d) d.Dispose();
        }
    }

    /// <summary>扫描当前工作区、用户目录、原生 NuGet 扩展及 L2 DSH Sidecar 插件提供的 Skill 清单并投影为 IPC <see cref="SkillInfo"/>。</summary>
    public static IReadOnlyList<SkillInfo> DiscoverSkills(
        string workspace,
        DshSidecarBridge? dshSidecar = null,
        NativeAgentExtensionLoader? nativeAgentExtensions = null)
    {
        var catalog = CreateSkillDiscovery(workspace, nativeAgentExtensions: nativeAgentExtensions).Discover();
        var list = catalog.Skills.Select(s => new SkillInfo(
            Name: s.Name,
            Description: s.Description,
            WhenToUse: string.IsNullOrWhiteSpace(s.WhenToUse) ? null : s.WhenToUse,
            Source: s.Source,
            UserInvocable: s.UserInvocable,
            ModelInvocable: s.ModelInvocable,
            Path: s.Path)).ToList();

        if (dshSidecar is not null)
        {
            var seen = new HashSet<string>(list.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var dshSkill in dshSidecar.GetRegisteredSkills())
            {
                if (!seen.Add(dshSkill.Name)) continue;
                list.Add(new SkillInfo(
                    Name: dshSkill.Name,
                    Description: dshSkill.Description,
                    WhenToUse: null,
                    Source: $"dsh:{dshSkill.BundleName}",
                    UserInvocable: dshSkill.UserInvocable,
                    ModelInvocable: dshSkill.ModelInvocable,
                    Path: $"dsh-sidecar://{dshSkill.Provider}/{dshSkill.Name}"));
            }
        }

        return list;
    }

    public void Dispose()
    {
        _nativeAgentExtensions.Dispose();
        _handoffs.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _projectDecisions.DisposeAsync().AsTask().GetAwaiter().GetResult();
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
            // Do not deserialize a removed integration into a generic, enabled MCP entry.
            using var document = JsonDocument.Parse(File.ReadAllText(target));
            return document.RootElement.EnumerateArray()
                .Where(entry => !entry.EnumerateObject().Any(property =>
                    string.Equals(property.Name, "integration", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.String
                    && string.Equals(property.Value.GetString(), "powercontext", StringComparison.OrdinalIgnoreCase)))
                .Select(entry => entry.Deserialize<McpServerConfig>(Json)!)
                .Where(entry => entry is not null).ToArray();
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
            SystemPrompt: "你运行在 PTC（Programmatic Tool Calling）程序化工具调用模式。面对需要批量读取文件、多路检索、筛选、去重或聚合统计的任务时，优先使用 `ptc_execute` 编写异步 JavaScript，通过 `await tools.<toolName>(args)`（支持 `Promise.all` 并行）在脚本内直接回调宿主工具并聚合后再 `return` 精简结论；跨调用中间结果可保存在 `state` 对象中。",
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
            Description: "用对话定制工作台：让 Agent 编写 DSH 插件或斗拱原生 .NET / NuGet（.nupkg）全栈插件（C# AI 工具 + Skill + 提示词 + AwAUI UI）；也能组合工具和提示词，创建自己的模式。",
            SystemPrompt: "你运行在创造模式，专门帮助用户定制斗拱桌面端（DeepSeek Harness）本身：既支持编写/安装/验证 DSH 组合包插件（JS/npm + Cordis + WebView，跨 DSH 生态通用），也支持编写/打包/安装斗拱桌面原生 .NET / NuGet（.nupkg）全栈插件——同一个 `.nupkg` 既可在后端 `AgentHost` 通过 `IDesktopAgentExtension` 向 AI 注册 C# `IAgentTool` 工具、`ISystemPromptSection` 系统提示词以及随包解包的 `skills/*/SKILL.md` 技能与 `/斜杠` 命令，也可通过 `IAwAUiExtension` / `IContextMenuContributor` 注册 AwAUI 面板与右键菜单。JIT 开发宿主支持动态加载；NativeAOT 安装版的界面使用 DSH WebView，或在构建时链接 AwAUI 扩展；同时也支持创建普通 NuGet 类库包或用 `agent_preset` 组合工具与提示词创建自定义模式。编写任何插件前，优先调用 `skill` 加载 `dsh-doc` 并使用 `cordis_inspect` 只读查询当前宿主服务、WebView 槽位、原生后端 AI 扩展（`native_agent_extensions`）、原生 AwAUI UI 槽位（`native_ui_slots`）和已安装插件目录；打包 `.nupkg` 后可通过 `plugin_manager`（`inspect_nupkg` / `install_nupkg` / `list_nuget` / `remove_nuget`）直接检验并热安装到 `~/.dougong-desktop/plugins`。",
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

    public static AgentPresetInfo? FindById(string? id, string? path = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var (presets, _) = Load(path);
        return presets.FirstOrDefault(p => string.Equals(p.Id, id.Trim(), StringComparison.Ordinal));
    }

    public static string FormatDisplayName(AgentPresetInfo? preset) =>
        preset is null || (preset.Id == "builtin-general" && (string.IsNullOrWhiteSpace(preset.Name) || preset.Name == "通用助手"))
            ? "标准模式"
            : preset.Name;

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
        int ItemCount,
        string? HandoffInput = null)
    {
        public TaskContextPolicyInfo? ContextPolicy { get; init; }
        public UsageReportedEvent? LatestUsage { get; init; }
        public IReadOnlyList<TurnUsageInfo>? TurnUsages { get; init; }
        public string? AgentPresetId { get; init; }
        public string? AgentPresetName { get; init; }
    }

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
            ItemCount: existing?.ItemCount ?? 0, HandoffInput: existing?.HandoffInput)
        {
            ContextPolicy = existing?.ContextPolicy,
            LatestUsage = existing?.LatestUsage,
            TurnUsages = existing?.TurnUsages,
            AgentPresetId = existing?.AgentPresetId,
            AgentPresetName = existing?.AgentPresetName,
        });
    }

    public static bool Delete(string sessionDirectory, string sessionId)
    {
        var removed = false;
        var jsonl = JsonlPath(sessionDirectory, sessionId);
        var meta = MetaPath(sessionDirectory, sessionId);
        var cwd = JsonlWorkingDirectoryStore.PathFor(jsonl);

        foreach (var path in new[] { jsonl, meta, cwd, ManualCompaction.PathFor(sessionDirectory, sessionId) })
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
        CancellationToken cancellationToken = default,
        MessageBoundary? boundary = null, SessionRuntime? liveSource = null)
    {
        var sourceJsonl = JsonlPath(sessionDirectory, sourceSessionId);
        if (!File.Exists(sourceJsonl))
            throw new FileNotFoundException($"找不到源会话记录：{sourceSessionId}", sourceJsonl);

        var targetJsonl = JsonlPath(sessionDirectory, newSessionId);
        if (liveSource == null)
            await SessionBranch.CreateAsync(sourceJsonl, targetJsonl, newSessionId, boundary?.Sequence, cancellationToken)
                .ConfigureAwait(false);
        else
        {
            if (liveSource.SessionId != sourceSessionId) throw new InvalidOperationException("分叉源会话不匹配。");
            var temp = Path.Combine(sessionDirectory, $".branch-{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var copy = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 65536, FileOptions.Asynchronous))
                    await liveSource.CopyCommittedAsync(copy, cancellationToken).ConfigureAwait(false);
                await SessionBranch.CreateAsync(temp, targetJsonl, newSessionId, boundary?.Sequence, cancellationToken)
                    .ConfigureAwait(false);
            }
            finally { File.Delete(temp); }
        }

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
            ItemCount: boundary?.ItemCount ?? sourceMeta?.ItemCount ?? 0)
        {
            LatestUsage = boundary == null && sourceMeta?.LatestUsage is { } lu ? lu with { SessionId = newSessionId } : null,
            TurnUsages = boundary == null ? sourceMeta?.TurnUsages : null,
            AgentPresetId = sourceMeta?.AgentPresetId,
            AgentPresetName = sourceMeta?.AgentPresetName,
        };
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
                    HasPendingApproval: false,
                    AgentPresetId: meta?.AgentPresetId,
                    AgentPresetName: meta?.AgentPresetName);
            }
        }

        return [.. merged.Values.OrderByDescending(s => s.UpdatedAt)];
    }

    /// <summary>
    /// 在磁盘历史会话 JSONL 中做全文检索并提取匹配片段（对齐 DSH <c>session.search</c>）。
    /// 按最近修改时间倒序扫描，跳过超大二进制/损坏行，避免阻塞活动会话写锁。
    /// </summary>
    public static async Task<(IReadOnlyList<DougongDesktop.Ipc.SessionSearchHit> Hits, bool HasMore)> SearchContentAsync(
        string sessionDirectory,
        string query,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        var q = query?.Trim() ?? string.Empty;
        if (q.Length == 0 || !Directory.Exists(sessionDirectory))
            return ([], false);

        var maxHits = Math.Clamp(limit, 1, 100);
        var hits = new List<DougongDesktop.Ipc.SessionSearchHit>(Math.Min(maxHits, 24));
        var hasMore = false;

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(sessionDirectory, "*.jsonl")
                .OrderByDescending(File.GetLastWriteTimeUtc);
        }
        catch
        {
            return ([], false);
        }

        foreach (var jsonl in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sessionId = Path.GetFileNameWithoutExtension(jsonl);
            if (string.IsNullOrWhiteSpace(sessionId)) continue;

            var snippet = await FindSnippetInJsonlAsync(jsonl, q, cancellationToken).ConfigureAwait(false);
            if (snippet is null) continue;

            if (hits.Count >= maxHits)
            {
                hasMore = true;
                break;
            }
            hits.Add(new DougongDesktop.Ipc.SessionSearchHit(sessionId, snippet));
        }

        return (hits, hasMore);
    }

    private static async Task<string?> FindSnippetInJsonlAsync(
        string jsonlPath,
        string query,
        CancellationToken ct)
    {
        try
        {
            await using var fs = new FileStream(jsonlPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, System.Text.Encoding.UTF8);
            string? line;
            var hasNonAscii = query.Any(ch => ch > 0x7F);
            while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
            {
                if (line.Length == 0) continue;
                // System.Text.Json 默认把非 ASCII（含中文）转义为 \uXXXX，因此仅在纯 ASCII 查询或不含 \u 转义时做快速跳过
                if (line.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                    && (!hasNonAscii || !line.Contains("\\u", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var candidate = ExtractReadableTextFromJsonlLine(line, query);
                if (candidate is null) continue;
                var idx = candidate.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) continue;

                var start = Math.Max(0, idx - 36);
                var len = Math.Min(candidate.Length - start, query.Length + 96);
                var raw = candidate.Substring(start, len).Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (start > 0) raw = "…" + raw;
                if (start + len < candidate.Length) raw += "…";
                return raw;
            }
        }
        catch
        {
            // 忽略单文件读取失败，保证搜索整体健壮
        }

        return null;
    }

    private static string? ExtractReadableTextFromJsonlLine(string line, string query)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var matched = FindMatchingString(doc.RootElement, query);
            if (!string.IsNullOrWhiteSpace(matched))
                return matched;
        }
        catch
        {
            // 非合法 JSON 行按纯文本回退
        }

        return line;
    }

    private static string? FindMatchingString(JsonElement element, string query)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var s = element.GetString();
                if (!string.IsNullOrWhiteSpace(s) && s.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    return s;
                return null;

            case JsonValueKind.Object:
                // 优先读取常见正文属性（text / content / result / summary / prompt / title）
                foreach (var propName in new[] { "text", "content", "result", "summary", "prompt", "title", "message" })
                {
                    if (element.TryGetProperty(propName, out var preferred))
                    {
                        var found = FindMatchingString(preferred, query);
                        if (found is not null) return found;
                    }
                }
                foreach (var prop in element.EnumerateObject())
                {
                    if (prop.Name is "id" or "sessionId" or "callId" or "invocationId" or "timestamp" or "sequence")
                        continue;
                    var found = FindMatchingString(prop.Value, query);
                    if (found is not null) return found;
                }
                return null;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    var found = FindMatchingString(item, query);
                    if (found is not null) return found;
                }
                return null;

            default:
                return null;
        }
    }

    /// <summary>
    /// 将指定会话的 JSONL 日志、关联子智能体会话日志及元数据打包为 ZIP 字节（对齐 DSH <c>dsh-session-log-export/src/archive.ts</c>）。
    /// </summary>
    public static async Task<(byte[] ZipBytes, int EntryCount, string MainJsonl)> ExportSessionZipAsync(
        string sessionDirectory,
        string sessionId,
        CancellationToken ct = default)
    {
        var mainPath = JsonlPath(sessionDirectory, sessionId);
        if (!File.Exists(mainPath))
            throw new FileNotFoundException("当前会话尚未写入磁盘日志文件。", mainPath);

        string mainJsonl;
        await using (var fs = new FileStream(mainPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(fs, System.Text.Encoding.UTF8))
            mainJsonl = await reader.ReadToEndAsync(ct).ConfigureAwait(false);

        using var ms = new MemoryStream();
        var entryCount = 0;
        using (var archive = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            var mainEntry = archive.CreateEntry("session.jsonl", System.IO.Compression.CompressionLevel.Optimal);
            await using (var es = mainEntry.Open())
            await using (var sw = new StreamWriter(es, new System.Text.UTF8Encoding(false)))
                await sw.WriteAsync(mainJsonl).ConfigureAwait(false);
            entryCount++;

            var metaPath = MetaPath(sessionDirectory, sessionId);
            if (File.Exists(metaPath))
            {
                var metaText = await File.ReadAllTextAsync(metaPath, System.Text.Encoding.UTF8, ct).ConfigureAwait(false);
                var metaEntry = archive.CreateEntry("session.meta.json", System.IO.Compression.CompressionLevel.Optimal);
                await using var es = metaEntry.Open();
                await using var sw = new StreamWriter(es, new System.Text.UTF8Encoding(false));
                await sw.WriteAsync(metaText).ConfigureAwait(false);
                entryCount++;
            }

            // 若磁盘存在同会话子智能体日志目录（subagents/<sessionId>/*.jsonl），一并打入 subagents/<id>/session.jsonl
            var subDir = Path.Combine(sessionDirectory, "subagents", sessionId);
            if (Directory.Exists(subDir))
            {
                foreach (var subJsonl in Directory.EnumerateFiles(subDir, "*.jsonl"))
                {
                    ct.ThrowIfCancellationRequested();
                    var subId = Path.GetFileNameWithoutExtension(subJsonl);
                    if (string.IsNullOrWhiteSpace(subId)) continue;
                    await using var sfs = new FileStream(subJsonl, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    var subEntry = archive.CreateEntry($"subagents/{subId}/session.jsonl", System.IO.Compression.CompressionLevel.Optimal);
                    await using var ses = subEntry.Open();
                    await sfs.CopyToAsync(ses, ct).ConfigureAwait(false);
                    entryCount++;
                }
            }
        }

        return (ms.ToArray(), entryCount, mainJsonl);
    }

    /// <summary>从活动会话内存回合快照构造 JSONL 与 ZIP 压缩包（当磁盘 JSONL 被单写者句柄独占锁定时回退使用）。</summary>
    public static async Task<(byte[] ZipBytes, int EntryCount, string MainJsonl)> ExportLiveTurnsZipAsync(
        string sessionDirectory,
        string sessionId,
        IReadOnlyList<TurnSnapshot> turns,
        CancellationToken ct = default)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("#dougong-session-format:1");
        long seq = 0;
        foreach (var turn in turns)
        {
            foreach (var item in turn.Items)
            {
                ct.ThrowIfCancellationRequested();
                var line = item switch
                {
                    UserMessageItem u => JsonSerializer.Serialize(new { Sequence = ++seq, Kind = "UserInput", Payload = u.Text }),
                    AssistantMessageItem a => JsonSerializer.Serialize(new { Sequence = ++seq, Kind = "ModelResponse", Payload = new { text = a.Text } }),
                    DougongDesktop.Ipc.ToolCallItem t => JsonSerializer.Serialize(new { Sequence = ++seq, Kind = "ToolCall", Payload = new { tool = t.ToolName, arguments = t.ArgumentsJson, status = t.Status.ToString(), result = t.ResultText } }),
                    _ => null,
                };
                if (line is not null)
                    sb.AppendLine(line);
            }
        }
        var mainJsonl = sb.ToString();

        using var ms = new MemoryStream();
        var entryCount = 0;
        using (var archive = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            var mainEntry = archive.CreateEntry("session.jsonl", System.IO.Compression.CompressionLevel.Optimal);
            await using (var es = mainEntry.Open())
            await using (var sw = new StreamWriter(es, new System.Text.UTF8Encoding(false)))
                await sw.WriteAsync(mainJsonl).ConfigureAwait(false);
            entryCount++;

            var metaPath = MetaPath(sessionDirectory, sessionId);
            if (File.Exists(metaPath))
            {
                var metaText = await File.ReadAllTextAsync(metaPath, System.Text.Encoding.UTF8, ct).ConfigureAwait(false);
                var metaEntry = archive.CreateEntry("session.meta.json", System.IO.Compression.CompressionLevel.Optimal);
                await using var es = metaEntry.Open();
                await using var sw = new StreamWriter(es, new System.Text.UTF8Encoding(false));
                await sw.WriteAsync(metaText).ConfigureAwait(false);
                entryCount++;
            }
        }

        return (ms.ToArray(), entryCount, mainJsonl);
    }

    /// <summary>在给定文本中查找匹配关键字并截取约 120 字符的上下文摘要。</summary>
    public static string? ExtractContextSnippet(string? text, string query)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(query)) return null;
        var idx = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var start = Math.Max(0, idx - 36);
        var len = Math.Min(text.Length - start, query.Length + 96);
        var raw = text.Substring(start, len).Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (start > 0) raw = "…" + raw;
        if (start + len < text.Length) raw += "…";
        return raw;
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

/// <summary>
/// 注入内置插件「子智能体」的模型选择授权说明（仅在用户开启允许 Agent 为子智能体选模型时挂载）。
/// </summary>
internal sealed class SubagentModelPolicyPromptSection(string? defaultModel, IReadOnlyList<string> allowedModels)
    : ISystemPromptSection
{
    public string Name => "subagent-model-policy";
    public int Order => 160;

    public ValueTask<string?> BuildAsync(SystemPromptContext context, CancellationToken cancellationToken = default)
    {
        if (allowedModels.Count == 0) return ValueTask.FromResult<string?>(null);
        var defaultDesc = string.IsNullOrWhiteSpace(defaultModel) ? "与父 Agent 相同" : defaultModel;
        return ValueTask.FromResult<string?>(
            $"## 子智能体模型策略\n默认子智能体模型：{defaultDesc}。\n已授权给子智能体使用的模型路由：{string.Join(", ", allowedModels)}。");
    }
}

/// <summary>
/// 四项内置插件配置持久化（<c>~/.dougong-desktop/builtin-plugins.json</c>，Unix 下严格 0600 权限）。
/// 对应 dsh 官方四大内置插件：子智能体、网页搜索与获取、Agent 循环、终端。
/// </summary>
public static class BuiltInPluginsConfigStore
{
    public const int DefaultSubagentMaxDepth = 1;
    public const int DefaultSubagentMaxActive = 8;
    public const int DefaultSearchCount = 10;
    public const int DefaultMaxParallelToolCalls = 10;
    public const int DefaultShellTimeoutMs = 120_000;
    public const int DefaultShellMaxOutputBytes = 64_000;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly object CacheGate = new();
    private static PersistedBuiltInPluginsConfig? _cached;

    public sealed class PersistedBuiltInPluginsConfig
    {
        // 1. 子智能体（null 表示未覆盖，沿用部署默认值）
        public int? SubagentMaxDepth { get; init; }
        public int? SubagentMaxActive { get; init; }
        public string? SubagentDefaultModel { get; init; }
        public bool SubagentAllowModelSelection { get; init; }
        public List<string>? SubagentAllowedModels { get; init; }

        // 2. 网页搜索与获取
        public string? WebSearchProvider { get; init; }
        public int? WebSearchCount { get; init; }
        public string? WebSearchBaseUrl { get; init; }
        public string? WebSearchApiKey { get; init; }
        public string? WebFetchProvider { get; init; }
        public string? WebFetchBaseUrl { get; init; }
        public string? WebFetchApiKey { get; init; }

        // 3. Agent 循环
        public int? MaxParallelToolCalls { get; init; }

        // 4. 终端执行器
        public int? ShellTimeoutMs { get; init; }
        public int? ShellMaxOutputBytes { get; init; }

        // 5. 实验性插件开关表
        public Dictionary<string, bool>? ExperimentalFlags { get; init; }

        // 6. 推理等级（low / medium / high / xhigh / max）与智能体团队协作模式
        public string? ReasoningEffort { get; init; }
        public bool? AgentTeamEnabled { get; init; }
    }

    public static string? NormalizeReasoningEffort(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return raw.Trim().ToLowerInvariant() switch
        {
            "low" => "low",
            "medium" or "med" => "medium",
            "high" => "high",
            "xhigh" or "extra_high" or "extra-high" or "extra high" => "xhigh",
            "max" => "max",
            _ => null,
        };
    }

    public static bool IsExperimentalEnabled(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        return Current.ExperimentalFlags is { } flags
            && flags.TryGetValue(id.Trim(), out var on)
            && on;
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".dougong-desktop", "builtin-plugins.json");

    /// <summary>当前进程内缓存的最新配置（保存时原子刷新，供工具与并发闸门实时读取）。</summary>
    public static PersistedBuiltInPluginsConfig Current
    {
        get
        {
            lock (CacheGate)
                return _cached ??= Load();
        }
    }

    public static int GetEffectiveMaxParallel() =>
        Math.Max(1, Current.MaxParallelToolCalls ?? DefaultMaxParallelToolCalls);

    public static WebPluginRuntimeSettings GetWebRuntimeSettings()
    {
        var c = Current;
        return new WebPluginRuntimeSettings(
            SearchProvider: string.IsNullOrWhiteSpace(c.WebSearchProvider) ? "auto" : c.WebSearchProvider!,
            SearchCount: Math.Clamp(c.WebSearchCount ?? DefaultSearchCount, 1, 50),
            SearchBaseUrl: c.WebSearchBaseUrl,
            SearchApiKey: c.WebSearchApiKey,
            FetchProvider: string.IsNullOrWhiteSpace(c.WebFetchProvider) ? "http" : c.WebFetchProvider!,
            FetchBaseUrl: c.WebFetchBaseUrl,
            FetchApiKey: c.WebFetchApiKey);
    }

    public static PersistedBuiltInPluginsConfig Load(string? path = null)
    {
        var target = path ?? DefaultPath;
        if (!File.Exists(target)) return new PersistedBuiltInPluginsConfig();
        try
        {
            return JsonSerializer.Deserialize<PersistedBuiltInPluginsConfig>(File.ReadAllText(target), Json)
                ?? new PersistedBuiltInPluginsConfig();
        }
        catch
        {
            return new PersistedBuiltInPluginsConfig();
        }
    }

    public static void Save(PersistedBuiltInPluginsConfig config, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        var target = path ?? DefaultPath;
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = target + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(config, Json));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, target, overwrite: true);

        if (path is null)
        {
            lock (CacheGate)
                _cached = config;
        }
    }

    /// <summary>
    /// 校验并应用一次内置插件配置更新；返回更新后的持久化对象或面向用户的中文校验错误。
    /// </summary>
    public static (PersistedBuiltInPluginsConfig? Updated, string? Error) ApplyUpdate(
        PersistedBuiltInPluginsConfig current,
        UpdateBuiltInPluginsConfigCommand cmd)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(cmd);

        var nextMaxDepth = current.SubagentMaxDepth;
        var nextMaxActive = current.SubagentMaxActive;
        var nextDefaultModel = current.SubagentDefaultModel;
        var nextAllowModelSelection = current.SubagentAllowModelSelection;
        var nextAllowedModels = current.SubagentAllowedModels is { } am ? new List<string>(am) : new List<string>();

        if (cmd.Subagent is { } sub)
        {
            if (sub.ResetMaxDepth)
            {
                nextMaxDepth = null;
            }
            else if (sub.MaxDepth.HasValue)
            {
                if (sub.MaxDepth.Value < 0)
                    return (null, "最大递归深度必须是不小于 0 的整数。");
                nextMaxDepth = sub.MaxDepth.Value == DefaultSubagentMaxDepth ? null : sub.MaxDepth.Value;
            }

            if (sub.ResetMaxActive)
            {
                nextMaxActive = null;
            }
            else if (sub.MaxActive.HasValue)
            {
                if (sub.MaxActive.Value < 1)
                    return (null, "子智能体并行数量上限必须是不小于 1 的整数。");
                nextMaxActive = sub.MaxActive.Value == DefaultSubagentMaxActive ? null : sub.MaxActive.Value;
            }

            if (sub.ClearDefaultModel)
                nextDefaultModel = null;
            else if (sub.DefaultModel is not null)
                nextDefaultModel = string.IsNullOrWhiteSpace(sub.DefaultModel) ? null : sub.DefaultModel.Trim();

            if (sub.AllowedModels is not null)
            {
                nextAllowedModels = sub.AllowedModels
                    .Where(m => !string.IsNullOrWhiteSpace(m))
                    .Select(m => m.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            if (sub.AllowModelSelection.HasValue)
                nextAllowModelSelection = sub.AllowModelSelection.Value;

            if (nextAllowModelSelection && nextAllowedModels.Count == 0)
                return (null, "开启「允许 Agent 为子智能体选择模型」时，保存前请至少选择一个模型。");
        }

        var nextSearchProvider = current.WebSearchProvider;
        var nextSearchCount = current.WebSearchCount;
        var nextSearchBaseUrl = current.WebSearchBaseUrl;
        var nextSearchApiKey = current.WebSearchApiKey;
        var nextFetchProvider = current.WebFetchProvider;
        var nextFetchBaseUrl = current.WebFetchBaseUrl;
        var nextFetchApiKey = current.WebFetchApiKey;

        if (cmd.WebSearch is { } web)
        {
            if (web.SearchProvider is not null)
            {
                var p = web.SearchProvider.Trim().ToLowerInvariant();
                if (p is not ("auto" or "duckduckgo" or "tavily" or "brave" or "custom" or "disabled"))
                    return (null, $"不支持的网页搜索提供方：{web.SearchProvider}");
                nextSearchProvider = p == "auto" ? null : p;
            }

            if (web.ResetSearchCount)
            {
                nextSearchCount = null;
            }
            else if (web.SearchCount.HasValue)
            {
                if (web.SearchCount.Value is < 1 or > 50)
                    return (null, "每次搜索结果数须为 1–50 的整数。");
                nextSearchCount = web.SearchCount.Value == DefaultSearchCount ? null : web.SearchCount.Value;
            }

            if (web.ClearSearchBaseUrl)
                nextSearchBaseUrl = null;
            else if (web.SearchBaseUrl is not null)
                nextSearchBaseUrl = string.IsNullOrWhiteSpace(web.SearchBaseUrl) ? null : web.SearchBaseUrl.Trim();

            if (web.ClearSearchApiKey)
                nextSearchApiKey = null;
            else if (!string.IsNullOrWhiteSpace(web.SearchApiKey))
                nextSearchApiKey = web.SearchApiKey.Trim();

            if (web.FetchProvider is not null)
            {
                var p = web.FetchProvider.Trim().ToLowerInvariant();
                if (p is not ("http" or "jina" or "custom" or "disabled"))
                    return (null, $"不支持的网页获取提供方：{web.FetchProvider}");
                nextFetchProvider = p == "http" ? null : p;
            }

            if (web.ClearFetchBaseUrl)
                nextFetchBaseUrl = null;
            else if (web.FetchBaseUrl is not null)
                nextFetchBaseUrl = string.IsNullOrWhiteSpace(web.FetchBaseUrl) ? null : web.FetchBaseUrl.Trim();

            if (web.ClearFetchApiKey)
                nextFetchApiKey = null;
            else if (!string.IsNullOrWhiteSpace(web.FetchApiKey))
                nextFetchApiKey = web.FetchApiKey.Trim();
        }

        var nextMaxParallel = current.MaxParallelToolCalls;
        if (cmd.AgentLoop is { } loop)
        {
            if (loop.ResetMaxParallelToolCalls)
            {
                nextMaxParallel = null;
            }
            else if (loop.MaxParallelToolCalls.HasValue)
            {
                if (loop.MaxParallelToolCalls.Value < 1)
                    return (null, "并行工具调用数必须是不小于 1 的整数。");
                nextMaxParallel = loop.MaxParallelToolCalls.Value == DefaultMaxParallelToolCalls
                    ? null
                    : loop.MaxParallelToolCalls.Value;
            }
        }

        var nextShellTimeout = current.ShellTimeoutMs;
        var nextShellMaxOutput = current.ShellMaxOutputBytes;
        if (cmd.Shell is { } shell)
        {
            if (shell.ResetTimeoutMs)
            {
                nextShellTimeout = null;
            }
            else if (shell.TimeoutMs.HasValue)
            {
                if (shell.TimeoutMs.Value < 1_000)
                    return (null, "命令超时（毫秒）须为不小于 1000 的整数。");
                nextShellTimeout = shell.TimeoutMs.Value == DefaultShellTimeoutMs
                    ? null
                    : shell.TimeoutMs.Value;
            }

            if (shell.ResetMaxOutputBytes)
            {
                nextShellMaxOutput = null;
            }
            else if (shell.MaxOutputBytes.HasValue)
            {
                if (shell.MaxOutputBytes.Value < 1_024)
                    return (null, "单流输出上限（字节）须为不小于 1024 的整数。");
                nextShellMaxOutput = shell.MaxOutputBytes.Value == DefaultShellMaxOutputBytes
                    ? null
                    : shell.MaxOutputBytes.Value;
            }
        }

        var nextExperimental = current.ExperimentalFlags is { Count: > 0 } ef
            ? new Dictionary<string, bool>(ef, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (cmd.ExperimentalFlags is { Count: > 0 } patchFlags)
        {
            foreach (var (k, v) in patchFlags)
            {
                if (!string.IsNullOrWhiteSpace(k))
                    nextExperimental[k.Trim()] = v;
            }
        }

        var nextReasoningEffort = current.ReasoningEffort;
        if (cmd.ReasoningEffort is not null)
        {
            nextReasoningEffort = string.IsNullOrWhiteSpace(cmd.ReasoningEffort)
                ? null
                : NormalizeReasoningEffort(cmd.ReasoningEffort);
            if (!string.IsNullOrWhiteSpace(cmd.ReasoningEffort) && nextReasoningEffort is null)
                return (null, $"不支持的推理等级：{cmd.ReasoningEffort}");
        }

        var nextAgentTeam = cmd.AgentTeamEnabled ?? current.AgentTeamEnabled;

        return (new PersistedBuiltInPluginsConfig
        {
            SubagentMaxDepth = nextMaxDepth,
            SubagentMaxActive = nextMaxActive,
            SubagentDefaultModel = nextDefaultModel,
            SubagentAllowModelSelection = nextAllowModelSelection,
            SubagentAllowedModels = nextAllowedModels.Count > 0 ? nextAllowedModels : null,
            WebSearchProvider = nextSearchProvider,
            WebSearchCount = nextSearchCount,
            WebSearchBaseUrl = nextSearchBaseUrl,
            WebSearchApiKey = nextSearchApiKey,
            WebFetchProvider = nextFetchProvider,
            WebFetchBaseUrl = nextFetchBaseUrl,
            WebFetchApiKey = nextFetchApiKey,
            MaxParallelToolCalls = nextMaxParallel,
            ShellTimeoutMs = nextShellTimeout,
            ShellMaxOutputBytes = nextShellMaxOutput,
            ExperimentalFlags = nextExperimental.Count > 0 ? nextExperimental : null,
            ReasoningEffort = nextReasoningEffort,
            AgentTeamEnabled = nextAgentTeam,
        }, null);
    }

    /// <summary>投影为不含任何密钥明文的 IPC 快照。</summary>
    public static BuiltInPluginsConfigSnapshot ToSnapshot(PersistedBuiltInPluginsConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        return new BuiltInPluginsConfigSnapshot(
            Subagent: new SubagentPluginConfig(
                MaxDepth: cfg.SubagentMaxDepth ?? DefaultSubagentMaxDepth,
                DefaultMaxDepth: DefaultSubagentMaxDepth,
                MaxDepthOverridden: cfg.SubagentMaxDepth.HasValue,
                MaxActive: cfg.SubagentMaxActive ?? DefaultSubagentMaxActive,
                DefaultMaxActive: DefaultSubagentMaxActive,
                MaxActiveOverridden: cfg.SubagentMaxActive.HasValue,
                DefaultModel: cfg.SubagentDefaultModel,
                AllowModelSelection: cfg.SubagentAllowModelSelection,
                AllowedModels: cfg.SubagentAllowedModels is { Count: > 0 } m ? [.. m] : []),
            WebSearch: new WebSearchPluginConfig(
                SearchProvider: string.IsNullOrWhiteSpace(cfg.WebSearchProvider) ? "auto" : cfg.WebSearchProvider!,
                SearchCount: cfg.WebSearchCount ?? DefaultSearchCount,
                DefaultSearchCount: DefaultSearchCount,
                SearchCountOverridden: cfg.WebSearchCount.HasValue,
                SearchBaseUrl: cfg.WebSearchBaseUrl,
                HasSearchApiKey: !string.IsNullOrWhiteSpace(cfg.WebSearchApiKey),
                FetchProvider: string.IsNullOrWhiteSpace(cfg.WebFetchProvider) ? "http" : cfg.WebFetchProvider!,
                FetchBaseUrl: cfg.WebFetchBaseUrl,
                HasFetchApiKey: !string.IsNullOrWhiteSpace(cfg.WebFetchApiKey)),
            AgentLoop: new AgentLoopPluginConfig(
                MaxParallelToolCalls: cfg.MaxParallelToolCalls ?? DefaultMaxParallelToolCalls,
                DefaultMaxParallelToolCalls: DefaultMaxParallelToolCalls,
                MaxParallelOverridden: cfg.MaxParallelToolCalls.HasValue),
            Shell: new ShellPluginConfig(
                TimeoutMs: cfg.ShellTimeoutMs ?? DefaultShellTimeoutMs,
                DefaultTimeoutMs: DefaultShellTimeoutMs,
                TimeoutMsOverridden: cfg.ShellTimeoutMs.HasValue,
                MaxOutputBytes: cfg.ShellMaxOutputBytes ?? DefaultShellMaxOutputBytes,
                DefaultMaxOutputBytes: DefaultShellMaxOutputBytes,
                MaxOutputBytesOverridden: cfg.ShellMaxOutputBytes.HasValue),
            ExperimentalFlags: cfg.ExperimentalFlags is { Count: > 0 } flags
                ? new Dictionary<string, bool>(flags, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
            ReasoningEffort: cfg.ReasoningEffort,
            AgentTeamEnabled: cfg.AgentTeamEnabled);
    }
}

/// <summary>组合异步释放器，确保会话销毁时同时回收 <c>KernelAgentHost</c>、<c>PersistentShell</c>、<c>McpSessionBridge</c> 与 <c>PtcExecutorSession</c>。</summary>
internal sealed class CompositeAsyncDisposable(
    IAsyncDisposable? first,
    IDisposable? second,
    IAsyncDisposable? third = null,
    IAsyncDisposable? fourth = null,
    IAsyncDisposable? fifth = null) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        try { second?.Dispose(); }
        finally
        {
            if (fifth is not null)
            {
                try { await fifth.DisposeAsync().ConfigureAwait(false); } catch { }
            }
            if (fourth is not null)
            {
                try { await fourth.DisposeAsync().ConfigureAwait(false); } catch { }
            }
            if (third is not null)
            {
                try { await third.DisposeAsync().ConfigureAwait(false); } catch { }
            }
            if (first is not null) await first.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>按实时实验性插件开关动态注入系统提示词片段（Ralph 循环 / 徽章技能 / 思考翻译 / 时间线 / 已启用的 MCP 连接器）。</summary>
internal sealed class ExperimentalPluginsPromptSection : ISystemPromptSection
{
    public string Name => "experimental-plugins";
    public int Order => 165;

    public ValueTask<string?> BuildAsync(SystemPromptContext context, CancellationToken cancellationToken = default)
    {
        var lines = new List<string>();
        if (BuiltInPluginsConfigStore.IsExperimentalEnabled("ralph-loop"))
        {
            lines.Add("- **Ralph 循环已开启**：已注册 `ralph({ objective, maxRounds? })` 全局工具。仅当用户明确要求使用 Ralph 循环或全新子智能体轮次迭代时调用 `ralph`；普通长期任务优先使用 `create_goal`/`update_goal`，普通并行委派优先使用 `subagent`。");
        }
        if (BuiltInPluginsConfigStore.IsExperimentalEnabled("badge-skill"))
        {
            lines.Add("- **徽章技能已开启**：内置 `dsh-badge` 技能已可用；当用户要求给文档、README 或 PR 添加项目徽章时，调用 `skill` 加载 `dsh-badge` 并按其中规范输出。");
        }
        if (OperatingSystem.IsMacOS() && BuiltInPluginsConfigStore.IsExperimentalEnabled("cua-bundle"))
        {
            lines.Add("- **自动电脑操作（Computer Use）已开启**：已注册 `computer_use` 工具。操作外部应用前请先 `list_apps` → `list_windows` 锁定显式窗口，再使用 `accessibility_tree` 或 `screenshot` 观察界面状态，最后基于最新窗口/元素坐标执行点击或键入；每次操作后重新观察验证结果。");
        }
        if (BuiltInPluginsConfigStore.IsExperimentalEnabled("timeline"))
        {
            lines.Add("- **时间线已开启**：长程多步骤任务请使用 `timeline_update` 维护结构化任务树与进度百分比。");
        }
        if (BuiltInPluginsConfigStore.IsExperimentalEnabled("connectors"))
        {
            var enabledMcp = McpServerConfigStore.Load().Where(m => m.Enabled).Select(m => $"{m.Name}({m.Transport})").ToArray();
            if (enabledMcp.Length > 0)
                lines.Add("- 外部连接器的可用操作以当前工具清单为准。历史记忆须核对来源与工作区现状；只在用户要求保存或交接时持久化。");
        }

        if (lines.Count == 0) return ValueTask.FromResult<string?>(null);
        return ValueTask.FromResult<string?>("## 已启用的实验性插件能力\n" + string.Join("\n", lines));
    }
}

/// <summary>把 L2 DSH Sidecar 插件通过 <c>ctx.systemPrompt.register(...)</c> 贡献的系统提示词片段注入会话。</summary>
internal sealed class DshSidecarPromptSection(
    DshSidecarBridge sidecar,
    string sessionId,
    string workspace) : ISystemPromptSection
{
    public string Name => "dsh-sidecar-plugins";
    public int Order => 168;

    public async ValueTask<string?> BuildAsync(SystemPromptContext context, CancellationToken cancellationToken = default)
    {
        var sections = await sidecar.AssembleSystemPromptsAsync(sessionId, workspace, cancellationToken)
            .ConfigureAwait(false);
        if (sections.Count == 0) return null;
        return "## 已启用的 DSH 插件扩展指令\n" + string.Join("\n\n", sections);
    }
}

/// <summary>
/// 多模态截图注入客户端：当 <c>computer_use</c> 工具结果 JSON 中携带 <c>cuaScreenshotPath</c> 时，
/// 自动读取该 PNG 并紧随工具结果追加一条含 <see cref="DataContent"/>（<c>image/png</c>）的用户消息块，
/// 让支持视觉的模型直接看到窗口截图并精确定位坐标（不影响非截图对话或纯文本工具）。
/// </summary>
public sealed class MultimodalScreenshotChatClient(IChatClient innerClient) : DelegatingChatClient(innerClient)
{
    private const long MaxImageBytes = 8 * 1024 * 1024;

    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(ExpandScreenshotMessages(messages), options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(ExpandScreenshotMessages(messages), options, cancellationToken);

    public static IReadOnlyList<ChatMessage> ExpandScreenshotMessages(IEnumerable<ChatMessage> messages)
    {
        var input = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        List<ChatMessage>? expanded = null;

        for (var i = 0; i < input.Count; i++)
        {
            var msg = input[i];
            expanded?.Add(msg);

            if (msg.Role != ChatRole.Tool || msg.Contents is not { Count: > 0 })
                continue;

            List<string>? paths = null;
            foreach (var content in msg.Contents)
            {
                if (content is not FunctionResultContent frc || frc.Result is null) continue;
                var raw = frc.Result is string s ? s : frc.Result.ToString();
                if (string.IsNullOrWhiteSpace(raw) || !raw.Contains("cuaScreenshotPath", StringComparison.Ordinal))
                    continue;

                var shotPath = TryExtractScreenshotPath(raw);
                if (!string.IsNullOrWhiteSpace(shotPath) && File.Exists(shotPath))
                {
                    paths ??= [];
                    paths.Add(shotPath);
                }
            }

            if (paths is null) continue;

            if (expanded is null)
            {
                expanded = new List<ChatMessage>(input.Count + paths.Count);
                for (var j = 0; j <= i; j++) expanded.Add(input[j]);
            }

            foreach (var p in paths)
            {
                try
                {
                    var fi = new FileInfo(p);
                    if (!fi.Exists || fi.Length == 0 || fi.Length > MaxImageBytes) continue;
                    var bytes = File.ReadAllBytes(p);
                    expanded.Add(new ChatMessage(ChatRole.User,
                    [
                        new TextContent($"[Computer Use 窗口截图附件：{Path.GetFileName(p)}]"),
                        new DataContent(bytes, "image/png"),
                    ]));
                }
                catch { }
            }
        }

        return expanded ?? input;
    }

    private static string? TryExtractScreenshotPath(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("cuaScreenshotPath", out var p)
                && p.ValueKind == JsonValueKind.String)
            {
                return p.GetString();
            }
        }
        catch { }
        return null;
    }
}

/// <summary>
/// 智能体团队协作模式系统提示词分节：
/// 当用户在模型菜单开启「启用智能体团队协作」时，指导主控智能体将复杂多模块任务并行拆分给子智能体协作执行并汇总；
/// 关闭时保持单主控直接执行偏好（仅在用户明确要求委派时使用子智能体）。
/// </summary>
public sealed class AgentTeamPromptSection(
    Func<bool?>? enabledProvider = null,
    Func<bool>? subagentAvailableProvider = null) : ISystemPromptSection
{
    public string Name => "agent-team-mode";
    public int Order => 158;

    public ValueTask<string?> BuildAsync(SystemPromptContext context, CancellationToken cancellationToken = default)
    {
        if (subagentAvailableProvider is not null && !subagentAvailableProvider())
            return ValueTask.FromResult<string?>(null);

        var enabled = (enabledProvider ?? (() => BuiltInPluginsConfigStore.Current.AgentTeamEnabled))();
        if (enabled == true)
        {
            return ValueTask.FromResult<string?>(
                "## 智能体团队协作模式（已启用）\n"
                + "- 面对跨模块调研、多文件并行修改或独立验证任务时，主动使用 `subagent` 拆分清晰职责的子智能体并行推进。\n"
                + "- 使用 `subagent_list` / `subagent_result` / `subagent_control` 跟踪成员状态，收集全部结果后由你统一交叉校验并汇总结论。");
        }
        if (enabled == false)
        {
            return ValueTask.FromResult<string?>(
                "## 单智能体执行偏好\n"
                + "- 智能体团队协作开关当前关闭：默认由你直接独立完成任务，除非用户明确要求并行拆队或委派子智能体。");
        }
        return ValueTask.FromResult<string?>(null);
    }
}

/// <summary>
/// 推理等级透传客户端：在每次 LLM 请求发送前，将当前生效的推理等级（<c>low / medium / high / xhigh / max</c>）
/// 注入 <see cref="ChatOptions.AdditionalProperties"/>（<c>reasoning_effort</c>），确保 UI 切换推理等级后立即热生效。
/// </summary>
public sealed class ReasoningEffortChatClient(
    IChatClient innerClient,
    Func<string?>? effortProvider = null) : DelegatingChatClient(innerClient)
{
    private readonly Func<string?> _effortProvider = effortProvider ?? (() => BuiltInPluginsConfigStore.Current.ReasoningEffort);

    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(messages, ApplyReasoningEffort(options, _effortProvider()), cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(messages, ApplyReasoningEffort(options, _effortProvider()), cancellationToken);

    public static ChatOptions? ApplyReasoningEffort(ChatOptions? existing, string? rawEffort)
    {
        var normalized = BuiltInPluginsConfigStore.NormalizeReasoningEffort(rawEffort);
        if (normalized is null) return existing;

        var wireEffort = normalized switch
        {
            "low" => "low",
            "medium" => "medium",
            "high" => "high",
            "xhigh" or "max" => "high",
            _ => "high",
        };

        var cloned = existing?.Clone() ?? new ChatOptions();
        cloned.AdditionalProperties ??= [];
        cloned.AdditionalProperties["reasoning_effort"] = wireEffort;
        cloned.AdditionalProperties["dougong_reasoning_effort"] = normalized;
        return cloned;
    }
}
