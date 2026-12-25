using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcButton = TKCode.Arc.Button;
using ArcInput = TKCode.Arc.Input;
using ArcPasswordField = TKCode.Arc.PasswordField;
using ArcSearchField = TKCode.Arc.SearchField;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 设置面板：对齐 dsh 桌面端四大分区（通用 / 模型 / 权限 / 插件）。
/// </summary>
/// <remarks>
/// <b>外壳用 Arc 的 <see cref="SettingsPage"/></b>（左导航 + 右内容，宽屏双栏、窄屏自动折单列），
/// 外层由 <see cref="SettingsModalOverlay"/> 以居中模态弹窗（~840×760）承载，不踢掉背后的对话与右栏。
/// <para>
/// <b>真保存、真热生效</b>：
/// <list type="bullet">
/// <item><b>通用</b>：主题外观、对话工作详情档位、字体与连接状态</item>
/// <item><b>模型</b>：快捷服务商预设、Base URL / 协议 / 模型名 / API Key 持久化到本机 <c>0600</c> 配置并热重建引擎客户端，支持 660+ 模型实时搜索与一键切换</item>
/// <item><b>权限</b>：直连引擎 <c>permission/switch</c> 即时切换审批档位</item>
/// <item><b>插件</b>：子智能体委派深度/并行上限配置 + 已加载插件清单</item>
/// </list>
/// </para>
/// <para>
/// <b>安全红线不变</b>：已保存的 API Key 永不回显明文到界面，只展示来源、长度与形态诊断。
/// </para>
/// </remarks>
public sealed class SettingsView : UserControl
{
    private readonly SettingsPage _page;

    // ── 通用：外观 + 通知 + 工作详情 + 长期记忆 + 连接状态 ─────
    private readonly SegmentedControl _themePicker = new();
    private bool _updatingTheme;
    private readonly SegmentedControl _reducedMotionPicker = new();
    private bool _updatingReducedMotion;
    private readonly SegmentedControl _notificationsPicker = new();
    private bool _updatingNotifications;
    private readonly SegmentedControl _detailPicker = new();
    private readonly SegmentedControl _timingPicker = new();
    private readonly SegmentedControl _repliesPicker = new();
    private readonly TextBlock _policySummary = Body("—");
    private bool _updatingWorkDetail;
    private readonly TextBlock _engineSummary = Body("—");
    private readonly TextBlock _checkCount = Body("—");
    public ProjectDecisionsPanel ProjectDecisions { get; } = new();
    public TaskHandoffsPanel TaskHandoffs { get; } = new();
    public AutoHarnessPanel AutoHarness { get; } = new();

    private readonly StackPanel _memoryList = new() { Spacing = 4 };
    private readonly StackPanel _mcpList = new() { Spacing = 4 };

    // ── 模型：已添加提供商卡片 + 点击「添加模型提供商」才展开的新增/编辑卡 + 可折叠参考目录 ──
    private readonly StackPanel _configuredProviderCards = new() { Spacing = 10 };
    private readonly Border _editorCard = new() { IsVisible = false };
    private readonly TextBlock _sectionFeedback = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private ArcButton _addProviderBtn = null!;
    private bool _editorOpen;
    private readonly Border _editModeBanner = new() { IsVisible = false };
    private readonly TextBlock _editModeBannerText = new() { FontSize = 12, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
    private readonly SegmentedControl _providerModeTabs = new();
    private readonly TKCode.Arc.Select _builtInProviderSelect = new();
    private readonly TextBlock _envWarningHint = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _thirdPartyFields = new() { Spacing = 10 };
    private readonly StackPanel _customApiFields = new() { Spacing = 10, IsVisible = false };
    private readonly StackPanel _advancedFields = new() { Spacing = 8, IsVisible = false };
    private readonly LucideIcon _advChevron = new() { Kind = LucideIconKind.ChevronRight, Size = 14, VerticalAlignment = VerticalAlignment.Center };
    private readonly ArcInput _customNameInput;
    private readonly SegmentedControl _customProtocolPicker = new();
    private readonly ArcInput _customBaseUrlInput;
    private readonly ArcPasswordField _customApiKeyInput;
    private readonly TKCode.Arc.Select _retryPolicySelect = new();
    private readonly TKCode.Arc.Select _customRetryPolicySelect = new();
    private readonly SegmentedControl _protocolPicker = new();
    private readonly ArcInput _baseUrlInput;
    private readonly ArcPasswordField _apiKeyInput;
    private readonly TextBlock _keySourceText = Body("—");
    private readonly TextBlock _keyShapeText = Body("—");
    private readonly TextBlock _saveFeedback = Body(string.Empty);
    private readonly ArcButton _saveProviderBtn;
    private readonly ArcButton _clearKeyBtn;
    private bool _updatingProviderForm;
    private bool _isCustomMode;
    private string? _editingProfileId;
    private string? _selectedProviderId;
    private IReadOnlyList<SavedProviderProfile> _savedProfiles = [];
    private IReadOnlyList<BuiltInProviderInfo> _builtInProviders = DefaultBuiltInProviders;
    private readonly StackPanel _agentPresetList = new() { Spacing = 8 };

    // 可编辑模型目录状态（第三方页签 + 自定义 API 页签各自独立维护，避免切页丢失）
    private sealed class EditableModelRow
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public int ContextWindow { get; set; } = 128_000;
        public int MaxOutputTokens { get; set; } = 8_192;
        public bool SupportsTextInput { get; set; } = true;
        public bool SupportsImageInput { get; set; }
        public bool SupportsReasoning { get; set; }
        public bool IsExpanded { get; set; }

        public ProviderModelEntry ToEntry() => new(
            Id: Id.Trim(),
            DisplayName: string.IsNullOrWhiteSpace(DisplayName) ? Id.Trim() : DisplayName.Trim(),
            ContextWindow: ContextWindow > 0 ? ContextWindow : 128_000,
            MaxOutputTokens: MaxOutputTokens > 0 ? MaxOutputTokens : 8_192,
            SupportsTextInput: SupportsTextInput,
            SupportsImageInput: SupportsImageInput,
            SupportsReasoning: SupportsReasoning);

        public static EditableModelRow FromEntry(ProviderModelEntry e, bool expanded) => new()
        {
            Id = e.Id,
            DisplayName = string.IsNullOrWhiteSpace(e.DisplayName) ? e.Id : e.DisplayName,
            ContextWindow = e.ContextWindow > 0 ? e.ContextWindow : 128_000,
            MaxOutputTokens = e.MaxOutputTokens > 0 ? e.MaxOutputTokens : 8_192,
            SupportsTextInput = e.SupportsTextInput,
            SupportsImageInput = e.SupportsImageInput,
            SupportsReasoning = e.SupportsReasoning,
            IsExpanded = expanded,
        };
    }

    private readonly List<EditableModelRow> _thirdPartyModels = [];
    private bool _thirdPartyModelsCustomized;
    private readonly StackPanel _thirdPartyModelRowsHost = new() { Spacing = 8 };
    private readonly Border _thirdPartyCandidateHost = new() { IsVisible = false };
    private readonly TextBlock _thirdPartyCatalogStatus = new() { FontSize = 11.5 };
    private readonly TextBlock _thirdPartyFetchFeedback = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
    private ArcButton? _thirdPartyFetchBtn;

    private readonly List<EditableModelRow> _customModels = [];
    private readonly StackPanel _customModelRowsHost = new() { Spacing = 8 };
    private readonly Border _customCandidateHost = new() { IsVisible = false };
    private readonly TextBlock _customCatalogStatus = new() { FontSize = 11.5 };
    private readonly TextBlock _customFetchFeedback = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
    private ArcButton? _customFetchBtn;

    private readonly TextBlock _retryAlwaysHint = new()
    {
        Text = "失败的请求会持续重试，直到成功或本轮被停止。",
        FontSize = 11.5,
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false,
    };
    private readonly TextBlock _customRetryAlwaysHint = new()
    {
        Text = "失败的请求会持续重试，直到成功或本轮被停止。",
        FontSize = 11.5,
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false,
    };

    // 对齐 DSH ui-settings-models/src/client/RetryPolicyEditor.tsx & locales.ts:242-246
    private static readonly (string Key, string Label)[] RetryPolicyOptions =
    [
        ("default", "默认（仅临时错误）"),
        ("normal", "仅临时错误"),
        ("always", "所有错误"),
    ];

    private static readonly BuiltInProviderInfo[] DefaultBuiltInProviders =
    [
        new("deepseek", "https://api.deepseek.com", "openai", "DEEPSEEK_API_KEY", false, "deepseek-chat",
            [
                new("deepseek-chat", "DeepSeek Chat", 128_000, 8_192, true, false, false),
                new("deepseek-reasoner", "DeepSeek Reasoner", 128_000, 65_536, true, false, true),
            ]),
        new("openai", "https://api.openai.com/v1", "openai", "OPENAI_API_KEY", false, "gpt-4o",
            [
                new("gpt-4o", "GPT-4o", 128_000, 16_384, true, true, false),
                new("o3", "o3", 200_000, 100_000, true, true, true),
            ]),
        new("anthropic", "https://api.anthropic.com", "anthropic", "ANTHROPIC_API_KEY", false, "claude-sonnet-4-20250514",
            [
                new("claude-sonnet-4-20250514", "Claude Sonnet 4", 200_000, 64_000, true, true, true),
            ]),
        new("openrouter", "https://openrouter.ai/api/v1", "openai", "OPENROUTER_API_KEY", false, "deepseek/deepseek-chat-v3-0324"),
        new("google", "https://generativelanguage.googleapis.com/v1beta/openai", "openai", "GEMINI_API_KEY", false, "gemini-2.5-pro"),
        new("amazon-bedrock", "https://bedrock-runtime.us-east-1.amazonaws.com", "anthropic", "AWS_BEARER_TOKEN_BEDROCK", false, null),
    ];

    private readonly TextBlock _providerSummary = Body("—");
    private readonly TextBlock _modelSummary = Body("—");
    private readonly TextBlock _currentModelDetail = Body("—");
    private readonly ArcSearchField _modelSearch;
    private readonly StackPanel _modelList = new() { Spacing = 0 };
    private IReadOnlyList<ModelInfo> _allModels = [];
    private string? _currentModelId;

    // ── 权限：审批预设 ───────────────────────────────────────
    private readonly SegmentedControl _presetPicker = new();
    private readonly TextBlock _presetState = Body("—");
    private readonly List<string> _presetKeys = [];
    private bool _updatingPresets;

    // ── 内置插件（对齐 dsh 四大官方内置插件：子智能体 / 网页搜索与获取 / Agent 循环 / 终端）──
    public static class BuiltInPluginIds
    {
        public const string Subagent = "subagent";
        public const string WebSearch = "web-search";
        public const string AgentLoop = "agent-loop";
        public const string Shell = "shell";
    }

    private BuiltInPluginsConfigSnapshot _builtInPluginsConfig = DefaultBuiltInPluginsSnapshot();
    private string? _activeBuiltInPluginId;
    private readonly StackPanel _builtInPluginsOverview = new() { Spacing = 16 };
    private readonly StackPanel _builtInPluginCardsHost = new() { Spacing = 8 };
    private readonly StackPanel _builtInPluginDetailHost = new() { Spacing = 14, IsVisible = false };
    private readonly TextBlock _builtInPluginFeedback = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBlock _pluginSummary = Body("—");
    private readonly StackPanel _pluginList = new() { Spacing = 12 };

    // ── DSH 对齐：设置 → 内置插件实时清单（会话插件 + 全局插件）──
    private IReadOnlyList<LoadedExtension> _loadedUiExtensions = [];
    private IReadOnlyList<DshBundleInfo> _dshBundles = [];
    private Dictionary<string, bool> _experimentalStates = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<AgentPresetInfo> _agentPresets = [];
    private IReadOnlyList<McpServerConfig> _mcpServers = [];
    private string _inventoryQuery = string.Empty;
    private string? _selectedInventoryPresetId;
    private string? _expandedInventoryKey;
    private bool _presetInventoryOpen = true;
    private bool _globalInventoryOpen;
    private bool _updatingInventoryPresetSelect;
    private readonly ArcSearchField _inventorySearchField = new()
    {
        PlaceholderText = "搜索插件",
        Size = ControlSize.Small,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    private readonly TKCode.Arc.Select _inventoryPresetSelect = new()
    {
        Size = ControlSize.Small,
        MinWidth = 170,
        MaxWidth = 240,
    };

    private static BuiltInPluginsConfigSnapshot DefaultBuiltInPluginsSnapshot() => new(
        Subagent: new SubagentPluginConfig(),
        WebSearch: new WebSearchPluginConfig(),
        AgentLoop: new AgentLoopPluginConfig(),
        Shell: new ShellPluginConfig());

    private static readonly (string Key, string Label)[] ThemeOptions =
    [
        ("system", "跟随系统"),
        ("light", "浅色"),
        ("dark", "深色"),
    ];

    private static readonly (string Key, string Label, string Note)[] ModeOptions =
    [
        ("compact", "紧凑", "不显示过程细节与推理预览"),
        ("standard", "标准（默认）", "显示过程细节与推理预览"),
        ("detailed", "详细", "分组标题只在历史轮次可折叠"),
        ("verbose", "完整", "不折叠轮次，过程始终可见"),
    ];

    private static readonly (string Key, string Label)[] TimingOptions =
    [
        ("completion", "完成时折叠（默认）"),
        ("next-input", "等到下一次输入"),
    ];

    private static readonly (string Key, string Label)[] ReplyOptions =
    [
        ("all", "保留全部回复（默认）"),
        ("final", "只保留最终答复"),
    ];

    private static readonly (string Key, string Label)[] ProtocolOptions =
    [
        ("openai", "OpenAI 兼容"),
        ("anthropic", "Anthropic"),
        ("responses", "OpenAI Responses"),
    ];

    private static readonly (string Key, string Label)[] WebSearchProviderOptions =
    [
        ("auto", "自动选择"),
        ("duckduckgo", "内置搜索（DuckDuckGo，免密钥）"),
        ("tavily", "Tavily Search API"),
        ("brave", "Brave Search API"),
        ("custom", "自定义 Search API"),
        ("disabled", "禁用网页搜索"),
    ];

    private static readonly (string Key, string Label)[] WebFetchProviderOptions =
    [
        ("http", "本机直接获取"),
        ("jina", "Jina Reader API"),
        ("custom", "自定义 Fetch API"),
        ("disabled", "禁用网页获取"),
    ];

    // ── 事件 ─────────────────────────────────────────────────
    public event Action<string>? ThemeAppearanceRequested;
    public event Action<bool>? ReducedMotionRequested;
    public event Action<bool>? NotificationsRequested;
    public event Action<string, string, string>? WorkDetailRequested;
    public event Action<string>? PermissionPresetRequested;
    public event Action<UpdateProviderConfigCommand>? ProviderConfigSaveRequested;
    public event Action<string>? ProviderProfileDeleteRequested;
    public event Action<FetchProviderModelsCommand>? FetchProviderModelsRequested;
    public event Action<string>? ModelSelectRequested;
    public event Action<string, string?>? ModelSelectWithProviderRequested;
    public event Action<int, int>? SubagentConfigRequested;
    public event Action<UpdateBuiltInPluginsConfigCommand>? BuiltInPluginsUpdateRequested;
    public event Action<string, string, string>? MemorySaveRequested;
    public event Action<string>? MemoryDeleteRequested;
    public event Action<McpServerConfig>? McpServerSaveRequested;
    public event Action<string>? McpServerDeleteRequested;
    public event Action<AgentPresetInfo>? AgentPresetSaveRequested;
    public event Action<string>? AgentPresetDeleteRequested;
    public event Action<string>? AgentPresetActivateRequested;
    public event Action? ReconnectRequested;
    public event Action? OpenPluginsRequested;
    public event Action<string>? OpenBuiltInPluginInManagerRequested;

    public SettingsView()
    {
        _customNameInput = new ArcInput
        {
            Label = "提供商名称",
            IsLabelVisible = false,
            PlaceholderText = "例如 Astra / 本地 Ollama",
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(_customNameInput, "自定义提供商名称");

        _customBaseUrlInput = new ArcInput
        {
            Label = "API 地址",
            IsLabelVisible = false,
            PlaceholderText = "例如 https://api.example.com/v1",
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(_customBaseUrlInput, "自定义模型服务地址");

        _customApiKeyInput = new ArcPasswordField
        {
            Label = "自定义 API 密钥",
            IsLabelVisible = false,
            PlaceholderText = "输入 API 密钥（本地服务如 Ollama 可留空）",
            ShowPasswordText = "显示密钥",
            HidePasswordText = "隐藏密钥",
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(_customApiKeyInput, "自定义 API 密钥");

        _baseUrlInput = new ArcInput
        {
            Label = "API 地址",
            IsLabelVisible = false,
            PlaceholderText = "https://api.deepseek.com",
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(_baseUrlInput, "模型服务地址");

        _apiKeyInput = new ArcPasswordField
        {
            Label = "API 密钥",
            IsLabelVisible = false,
            PlaceholderText = "留空使用环境认证（DEEPSEEK_API_KEY）",
            ShowPasswordText = "显示密钥",
            HidePasswordText = "隐藏密钥",
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(_apiKeyInput, "API 密钥");

        _saveProviderBtn = new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Content = "保存",
            Padding = new Thickness(18, 6),
            CornerRadius = new CornerRadius(8),
        };
        _saveProviderBtn.Click += (_, _) => EmitProviderSave(clearKey: false);

        _clearKeyBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = "清除本地密钥",
        };
        _clearKeyBtn.Click += (_, _) => EmitProviderSave(clearKey: true);

        _modelSearch = new ArcSearchField
        {
            PlaceholderText = "搜索模型或提供商（如 deepseek / claude / gpt）…",
            Size = ControlSize.Small,
        };
        AutomationProperties.SetName(_modelSearch, "搜索模型目录");
        _modelSearch.PropertyChanged += (_, e) =>
        {
            if (e.Property == ArcSearchField.TextProperty)
                RebuildModelList();
        };

        // 构造期先用环境变量初始化密钥诊断（无引擎连接或无头检查时仍能如实报告形态）
        RefreshKeyDiagnosticsFromEnv();

        _page = new SettingsPage
        {
            Title = "设置",
            CompactWidth = 600,
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(0),
            Items =
            {
                BuildGeneralSection(),
                BuildModelsSection(),
                BuildPermissionsSection(),
                BuildPluginsSection(),
                BuildAgentPresetsSection(),
            },
        };

        Content = _page;

        if (int.TryParse(
                Environment.GetEnvironmentVariable("DOUGONG_SETTINGS_SECTION"), out var section)
            && section >= 0 && section < _page.ItemCount)
        {
            _page.SelectedIndex = section;
        }
    }

    /// <summary>切换到指定索引的设置分区（0=通用 1=模型 2=权限 3=插件）。</summary>
    public void SelectSection(int index)
    {
        if (index >= 0 && index < _page.ItemCount)
            _page.SelectedIndex = index;
    }

    // ── 数据回填 API ──────────────────────────────────────────

    public void SetThemeAppearance(string? mode)
    {
        var normalized = mode?.Trim().ToLowerInvariant() switch
        {
            "light" => "light",
            "dark" => "dark",
            _ => "system",
        };
        var idx = Array.FindIndex(ThemeOptions, o => o.Key == normalized);
        _updatingTheme = true;
        try
        {
            _themePicker.SelectedIndex = idx >= 0 ? idx : 0;
        }
        finally
        {
            _updatingTheme = false;
        }
    }

    public void SetReducedMotion(bool enabled)
    {
        _updatingReducedMotion = true;
        try
        {
            _reducedMotionPicker.SelectedIndex = enabled ? 1 : 0;
        }
        finally
        {
            _updatingReducedMotion = false;
        }
    }

    public void SetNotificationsEnabled(bool enabled)
    {
        _updatingNotifications = true;
        try
        {
            _notificationsPicker.SelectedIndex = enabled ? 0 : 1;
        }
        finally
        {
            _updatingNotifications = false;
        }
    }

    public void SetMemories(IReadOnlyList<MemoryEntryInfo> items)
    {
        _memoryList.Children.Clear();
        if (items.Count == 0)
        {
            _memoryList.Children.Add(Body("尚无持久化偏好记忆。添加后将在每轮对话自动注入模型上下文。"));
            return;
        }

        foreach (var item in items)
        {
            var delBtn = new ArcButton
            {
                Content = "删除",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
            };
            var id = item.ArtifactId;
            delBtn.Click += (_, _) => MemoryDeleteRequested?.Invoke(id);

            var scopeLabel = item.Scope == "workspace" ? "工作区" : "全局";
            var statusLabel = item.IsActive ? "已生效" : $"未生效（{item.InactiveReason}）";
            _memoryList.Children.Add(RowWithControl(
                $"{item.Key} = {item.Value}",
                $"{scopeLabel} · {statusLabel}",
                delBtn));
        }
    }

    public void SetMcpServers(IReadOnlyList<McpServerConfig> servers)
    {
        _mcpServers = servers;
        _mcpList.Children.Clear();
        if (servers.Count == 0)
        {
            _mcpList.Children.Add(Body("尚未配置 MCP 服务。配置保存于 ~/.dougong-desktop/mcp-servers.json。"));
            RebuildPluginInventory();
            return;
        }

        foreach (var srv in servers)
        {
            var toggleBtn = new ArcButton
            {
                Content = srv.Enabled ? "停用" : "启用",
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
            };
            var captured = srv;
            toggleBtn.Click += (_, _) => McpServerSaveRequested?.Invoke(captured with { Enabled = !captured.Enabled });

            var delBtn = new ArcButton
            {
                Content = "删除",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
            };
            delBtn.Click += (_, _) => McpServerDeleteRequested?.Invoke(captured.Id);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children = { toggleBtn, delBtn },
            };

            _mcpList.Children.Add(RowWithControl(
                $"{(srv.Enabled ? "● " : "○ ")}{srv.Name}",
                $"{srv.Transport.ToUpperInvariant()} · {srv.CommandOrUrl}",
                actions));
        }

        RebuildPluginInventory();
    }

    public void SetWorkDetail(string? mode, string? timing, string? replies)
    {
        var m = ChatPresentation.ToKey(ChatPresentation.ParseMode(mode));
        var t = ChatPresentation.ParseTiming(timing) == CollapseTiming.NextInput ? "next-input" : "completion";
        var r = ChatPresentation.ParseReplies(replies) == FoldedReplies.Final ? "final" : "all";

        _updatingWorkDetail = true;
        try
        {
            _detailPicker.SelectedIndex = Array.FindIndex(ModeOptions, o => o.Key == m);
            _timingPicker.SelectedIndex = Array.FindIndex(TimingOptions, o => o.Key == t);
            _repliesPicker.SelectedIndex = Array.FindIndex(ReplyOptions, o => o.Key == r);
        }
        finally
        {
            _updatingWorkDetail = false;
        }

        UpdatePolicySummary(m);
    }

    public (string Mode, string Timing, string Replies) CurrentWorkDetail =>
        (CurrentModeKey() ?? "detailed", CurrentTimingKey(), CurrentRepliesKey());

    public string PolicySummaryText => _policySummary.Text ?? string.Empty;

    public void SetDiagnostics(string engineState, string providerProtocol, int checkCount)
    {
        _engineSummary.Text = engineState;
        _checkCount.Text = $"{checkCount} 条";
        _ = providerProtocol;
    }

    public void SetProviderConfig(ProviderConfigSnapshot config, bool saved = false, string? error = null)
    {
        _savedProfiles = config.Profiles ?? [];
        if (config.BuiltInProviders is { Count: > 0 } builtIn)
            _builtInProviders = builtIn;
        _selectedProviderId = config.ActiveProviderId;

        _updatingProviderForm = true;
        try
        {
            PopulateBuiltInProviderSelect();

            _keySourceText.Text = config.ApiKeySource;
            _keyShapeText.Text = string.IsNullOrWhiteSpace(config.ApiKeyShapeSummary)
                ? "—"
                : config.ApiKeyShapeSummary;
            _clearKeyBtn.IsEnabled = config.HasApiKey;

            // 保存成功后清空密钥输入框（绝不回显保存后的明文）并自动收起新增/编辑卡片（对齐 DSH ModelsSection.tsx）
            if (saved && string.IsNullOrWhiteSpace(error))
            {
                _apiKeyInput.Text = string.Empty;
                _customApiKeyInput.Text = string.Empty;
                CloseProviderEditor(clearFeedback: false);
            }
        }
        finally
        {
            _updatingProviderForm = false;
        }

        if (!_editorOpen)
        {
            var selectedBuiltInId = (_builtInProviderSelect.SelectedItem as SelectOption)?.Value as string
                ?? _selectedProviderId
                ?? _builtInProviders.FirstOrDefault()?.ProviderId
                ?? "openai";
            LoadThirdPartyModelRowsForProvider(selectedBuiltInId);
        }
        RebuildConfiguredProviderCards();
        UpdateSelectedProviderHints();

        // 若正停留在「子智能体」详情页，同步刷新可选模型路由清单
        if (_activeBuiltInPluginId == BuiltInPluginIds.Subagent)
            RenderBuiltInPluginDetail(BuiltInPluginIds.Subagent);

        if (!string.IsNullOrWhiteSpace(error))
        {
            _saveFeedback.Text = $"保存失败：{error}";
            DshTheme.Bind(_saveFeedback, TextBlock.ForegroundProperty, () => DshTheme.Danger);
            _sectionFeedback.Text = $"保存失败：{error}";
            DshTheme.Bind(_sectionFeedback, TextBlock.ForegroundProperty, () => DshTheme.Danger);
            _sectionFeedback.IsVisible = true;
        }
        else if (saved)
        {
            var msg = config.IsConfigured
                ? $"已保存并生效（当前模型：{config.Model}）"
                : "配置已保存（补齐服务地址、模型与 API 密钥后即可对话）";
            _saveFeedback.Text = msg;
            DshTheme.Bind(_saveFeedback, TextBlock.ForegroundProperty, () => DshTheme.Success);
            _sectionFeedback.Text = msg;
            DshTheme.Bind(_sectionFeedback, TextBlock.ForegroundProperty, () => DshTheme.Success);
            _sectionFeedback.IsVisible = true;
        }
    }

    public void SetModelCatalog(
        IReadOnlyList<ModelInfo> models,
        IReadOnlyList<string> providers,
        string? currentModelId)
    {
        _allModels = models;
        _currentModelId = currentModelId;

        _providerSummary.Text = $"{providers.Count} 家";
        _modelSummary.Text = $"{models.Count} 个模型";

        var current = models.FirstOrDefault(m => m.Id == currentModelId);
        if (current is not null)
        {
            _modelSummary.Text += $" · 当前 {current.Id}";
            if (current.ContextWindow > 0)
                _modelSummary.Text += $"（窗口 {current.ContextWindow:N0}）";
        }
        _currentModelDetail.Text = current is null ? "—" : DescribeModel(current);

        RebuildModelList();
    }

    public void SetPermissionPresets(PermissionPresetState state)
    {
        _updatingPresets = true;
        try
        {
            _presetKeys.Clear();
            _presetPicker.Items.Clear();

            foreach (var option in state.Options)
            {
                _presetKeys.Add(option.Key);
                _presetPicker.Items.Add(new SegmentedOption
                {
                    Value = option.Key,
                    Label = option.Name,
                    IsEnabled = option.Selectable,
                });
            }

            var index = _presetKeys.FindIndex(k => k == state.CurrentKey);
            _presetPicker.SelectedIndex = index;
            _presetState.Text = state.CurrentName ?? state.CurrentKey ?? "—";
        }
        finally
        {
            _updatingPresets = false;
        }
    }

    public string? SelectedPresetKey =>
        _presetPicker.SelectedIndex >= 0 && _presetPicker.SelectedIndex < _presetKeys.Count
            ? _presetKeys[_presetPicker.SelectedIndex]
            : null;

    /// <summary>当前在「设置 → 内置插件」会话插件清单中选中的 Agent 预设 ID。</summary>
    public string? SelectedInventoryPresetId => _selectedInventoryPresetId;

    /// <summary>当前在「设置 → 内置插件」清单中展开详情的卡片 RowKey。</summary>
    public string? ExpandedInventoryItemKey => _expandedInventoryKey;

    /// <summary>切换「设置 → 内置插件 → 全局插件」的展开/折叠状态（对齐 DSH 默认折叠、点击展开）。</summary>
    public void SetGlobalInventoryExpanded(bool expanded)
    {
        _globalInventoryOpen = expanded;
        RebuildPluginInventory();
    }

    /// <summary>全局插件分组当前是否处于展开状态。</summary>
    public bool IsGlobalInventoryExpanded => _globalInventoryOpen;

    /// <summary>切换「设置 → 内置插件 → 会话插件」查看的 Agent 预设。</summary>
    public void SelectInventoryPreset(string presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId)) return;
        _selectedInventoryPresetId = presetId;
        SyncInventoryPresetSelect();
        RebuildPluginInventory();
    }

    /// <summary>同步来自「插件」页与引擎的第三方 DSH 扩展包运行状态（对齐 DSH pluginInventory）。</summary>
    public void SetDshBundles(IReadOnlyList<DshBundleInfo>? bundles)
    {
        _dshBundles = bundles ?? [];
        RebuildPluginInventory();
    }

    /// <summary>同步来自「插件 → 实验性插件」的启停状态（对齐 DSH pluginInventory）。</summary>
    public void SetExperimentalStates(IReadOnlyDictionary<string, bool>? states)
    {
        _experimentalStates = states is null
            ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, bool>(states, StringComparer.OrdinalIgnoreCase);
        RebuildPluginInventory();
    }

    /// <summary>同步已加载的原生 UI 扩展（仅纳入第三方安装扩展，自动过滤桌面端内部壳模块）。</summary>
    public void SetPlugins(IReadOnlyList<LoadedExtension> plugins)
    {
        _loadedUiExtensions = plugins ?? [];
        RebuildPluginInventory();
    }

    // ── 分区构建 ─────────────────────────────────────────────

    /// <summary>1. 通用：外观主题 + 对话工作详情 + 字体 + 连接与状态。</summary>
    private SettingsSection BuildGeneralSection()
    {
        AutomationProperties.SetName(_themePicker, "主题外观");
        foreach (var (key, label) in ThemeOptions)
            _themePicker.Items.Add(new SegmentedOption { Value = key, Label = label });
        _themePicker.SelectedIndex = 0;
        _themePicker.SelectionChanged += (_, _) =>
        {
            if (_updatingTheme) return;
            var i = _themePicker.SelectedIndex;
            if (i < 0 || i >= ThemeOptions.Length) return;
            ThemeAppearanceRequested?.Invoke(ThemeOptions[i].Key);
        };

        AutomationProperties.SetName(_detailPicker, "工作详情模式");
        AutomationProperties.SetName(_timingPicker, "轮次折叠时机");
        AutomationProperties.SetName(_repliesPicker, "折叠时保留的回复");

        foreach (var (key, label, _) in ModeOptions)
            _detailPicker.Items.Add(new SegmentedOption { Value = key, Label = label });
        foreach (var (key, label) in TimingOptions)
            _timingPicker.Items.Add(new SegmentedOption { Value = key, Label = label });
        foreach (var (key, label) in ReplyOptions)
            _repliesPicker.Items.Add(new SegmentedOption { Value = key, Label = label });

        _detailPicker.SelectedIndex = 2;
        _timingPicker.SelectedIndex = 0;
        _repliesPicker.SelectedIndex = 0;

        void OnWorkDetailChanged()
        {
            if (_updatingWorkDetail) return;
            if (CurrentModeKey() is not { } m) return;
            UpdatePolicySummary(m);
            WorkDetailRequested?.Invoke(m, CurrentTimingKey(), CurrentRepliesKey());
        }

        _detailPicker.SelectionChanged += (_, _) => OnWorkDetailChanged();
        _timingPicker.SelectionChanged += (_, _) => OnWorkDetailChanged();
        _repliesPicker.SelectionChanged += (_, _) => OnWorkDetailChanged();
        UpdatePolicySummary("detailed");

        var reconnectBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Content = "重新连接",
        };
        reconnectBtn.Click += (_, _) => ReconnectRequested?.Invoke();

        var connectionRowContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _engineSummary, reconnectBtn },
        };

        AutomationProperties.SetName(_reducedMotionPicker, "减弱动效");
        _reducedMotionPicker.Items.Add(new SegmentedOption { Value = "off", Label = "关闭" });
        _reducedMotionPicker.Items.Add(new SegmentedOption { Value = "on", Label = "开启" });
        _reducedMotionPicker.SelectedIndex = 0;
        _reducedMotionPicker.SelectionChanged += (_, _) =>
        {
            if (_updatingReducedMotion) return;
            ReducedMotionRequested?.Invoke(_reducedMotionPicker.SelectedIndex == 1);
        };

        AutomationProperties.SetName(_notificationsPicker, "后台桌面通知");
        _notificationsPicker.Items.Add(new SegmentedOption { Value = "on", Label = "开启" });
        _notificationsPicker.Items.Add(new SegmentedOption { Value = "off", Label = "关闭" });
        _notificationsPicker.SelectedIndex = 0;
        _notificationsPicker.SelectionChanged += (_, _) =>
        {
            if (_updatingNotifications) return;
            NotificationsRequested?.Invoke(_notificationsPicker.SelectedIndex == 0);
        };

        var memKeyInput = new ArcInput
        {
            Label = "键",
            IsLabelVisible = false,
            PlaceholderText = "例如 language / coding_style",
            Size = ControlSize.Small,
            Width = 140,
        };
        var memValInput = new ArcInput
        {
            Label = "值",
            IsLabelVisible = false,
            PlaceholderText = "例如 始终用简洁中文回复",
            Size = ControlSize.Small,
            MinWidth = 180,
        };
        var memAddBtn = new ArcButton
        {
            Content = "添加记忆",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
        };
        memAddBtn.Click += (_, _) =>
        {
            var k = memKeyInput.Text?.Trim();
            var v = memValInput.Text?.Trim();
            if (string.IsNullOrWhiteSpace(k) || string.IsNullOrWhiteSpace(v)) return;
            memKeyInput.Text = string.Empty;
            memValInput.Text = string.Empty;
            MemorySaveRequested?.Invoke(k, v, "user");
        };
        var memForm = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 6,
            LineSpacing = 6,
            Children = { memKeyInput, memValInput, memAddBtn },
        };
        SetMemories([]);

        return new SettingsSection
        {
            Header = "通用设置",
            Description = "外观主题、系统通知、长期偏好记忆与本地引擎连接。",
            Content = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    new SettingsGroup
                    {
                        Header = "外观与通知",
                        Items =
                        {
                            RowWithControl("外观模式", "即时切换浅色、深色或跟随系统", _themePicker),
                            RowWithControl("减弱动效", "关闭缩放与位移动效，切换视图与弹窗直接显示", _reducedMotionPicker),
                            RowWithControl("后台系统通知", "窗口不在前台时提醒回合完成、审批与提问", _notificationsPicker),
                            Row("等宽字体", "代码与终端内嵌字体，跨平台一致", Body("Geist Mono")),
                        },
                    },
                    new SettingsGroup
                    {
                        Header = "对话显示（工作详情）",
                        Description = "控制一轮对话里思考与工具过程的折叠和展开方式。",
                        Items =
                        {
                            RowWithControl("详情模式", "四个档位对应不同折叠与过程能力", _detailPicker),
                            RowWithControl("折叠时机", "完成的轮次何时自动收起", _timingPicker),
                            RowWithControl("保留回复", "折叠过程时保留哪些助手消息", _repliesPicker),
                            Row("当前能力", "与 dsh 策略表一致", _policySummary),
                        },
                    },
                    new SettingsGroup
                    {
                        Header = "长期偏好记忆（MemoryStore）",
                        Description = "保存于 ~/.dougong-desktop/memory.jsonl，经 SDK StoreMemoryInjector 自动注入每轮对话。",
                        Items =
                        {
                            RowWithControl("新增偏好", "输入键与内容并点击添加", memForm),
                            _memoryList,
                        },
                    },
                    new SettingsGroup
                    {
                        Header = "任务交接",
                        Items = { TaskHandoffs },
                    },
                    new SettingsGroup
                    {
                        Header = "项目决策记忆",
                        Items = { ProjectDecisions },
                    },
                    new SettingsGroup
                    {
                        Header = "Auto Harness 审阅与激活门禁",
                        Description = "查看脱敏跨会话工单、已挂载 agent-plugin.v1 可回收插件并通过显式审批理由触发宿主激活门禁。",
                        Items = { AutoHarness },
                    },
                    new SettingsGroup
                    {
                        Header = "引擎连接与版本",
                        Items =
                        {
                            RowWithControl("本地引擎", "负责模型调用与工作区工具执行", connectionRowContent),
                            Row("内置架构守卫", "启动与自检保护项数量", _checkCount),
                        },
                    },
                },
            },
        };
    }

    /// <summary>2. 模型：1:1 对齐 dsh 桌面端「已配置提供商卡片 + 第三方/自定义模型 API 双页签 + 可折叠模型目录」。</summary>
    private SettingsSection BuildModelsSection()
    {
        AutomationProperties.SetName(_protocolPicker, "模型接口协议");
        AutomationProperties.SetName(_customProtocolPicker, "自定义模型接口协议");
        foreach (var (key, label) in ProtocolOptions)
        {
            _protocolPicker.Items.Add(new SegmentedOption { Value = key, Label = label });
            _customProtocolPicker.Items.Add(new SegmentedOption { Value = key, Label = label });
        }
        _protocolPicker.SelectedIndex = 0;
        _customProtocolPicker.SelectedIndex = 0;
        _customProtocolPicker.HorizontalAlignment = HorizontalAlignment.Left;

        // 编辑模式提示条（默认隐藏，点击提供商卡片的「编辑」时显示）
        DshTheme.Bind(_editModeBannerText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        var exitEditBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = "关闭",
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(8, 3),
        };
        exitEditBtn.Click += (_, _) => CloseProviderEditor(clearFeedback: true);

        var editBannerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        editBannerGrid.Children.Add(_editModeBannerText);
        Grid.SetColumn(exitEditBtn, 1);
        editBannerGrid.Children.Add(exitEditBtn);

        _editModeBanner.Padding = new Thickness(10, 6);
        _editModeBanner.CornerRadius = new CornerRadius(8);
        _editModeBanner.BorderThickness = new Thickness(1);
        _editModeBanner.Child = editBannerGrid;
        DshTheme.Bind(_editModeBanner, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(_editModeBanner, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        // 第三方模型提供商 | 自定义模型 API 双页签（左对齐紧凑胶囊，对齐 dsh）
        _providerModeTabs.HorizontalAlignment = HorizontalAlignment.Left;
        _providerModeTabs.Items.Add(new SegmentedOption { Value = "third-party", Label = "第三方模型提供商" });
        _providerModeTabs.Items.Add(new SegmentedOption { Value = "custom", Label = "自定义模型 API" });
        _providerModeTabs.SelectedIndex = 0;
        _providerModeTabs.SelectionChanged += (_, _) =>
        {
            _isCustomMode = _providerModeTabs.SelectedIndex == 1;
            _thirdPartyFields.IsVisible = !_isCustomMode;
            _customApiFields.IsVisible = _isCustomMode;
            if (!_isCustomMode) UpdateSelectedProviderHints();
        };

        // 内置 22+ 第三方提供商下拉选择（严禁原生 ComboBox，使用 Arc.Select）
        _builtInProviderSelect.Placeholder = "选择提供商（如 deepseek / openai / anthropic）";
        _builtInProviderSelect.Size = ControlSize.Small;
        _builtInProviderSelect.Width = 260;
        _builtInProviderSelect.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(_builtInProviderSelect, "第三方模型提供商");
        PopulateBuiltInProviderSelect();
        _builtInProviderSelect.SelectionChanged += (_, _) =>
        {
            if (_updatingProviderForm) return;
            if (_builtInProviderSelect.SelectedItem is SelectOption opt && opt.Value is string pid)
                LoadBuiltInProviderIntoForm(pid);
        };

        // API 密钥 + ? 问号提示（对齐 dsh 截图）
        var apiKeyHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                FieldLabel("API 密钥"),
                BuildHelpTip("留空保留现有密钥或自动读取环境变量 DOUGONG_PROVIDER_KEY；密钥仅存于本机 0600 配置文件，界面永不回显明文。"),
            },
        };

        // 重试策略下拉（对齐 DSH RetryPolicyEditor.tsx：默认（仅临时错误） / 仅临时错误 / 所有错误）
        DshTheme.Bind(_retryAlwaysHint, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        DshTheme.Bind(_customRetryAlwaysHint, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        ConfigureRetryPolicySelect(_retryPolicySelect, "第三方提供商重试策略", _retryAlwaysHint);
        ConfigureRetryPolicySelect(_customRetryPolicySelect, "自定义模型 API 重试策略", _customRetryAlwaysHint);

        // 折叠式「> 自定义设置」展开器（位于第三方模型提供商页签内，1:1 对齐 dsh 截图）
        var advLabel = new TextBlock
        {
            Text = "自定义设置",
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(advLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        DshTheme.Bind(_advChevron, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

        var advToggle = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(2, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children = { _advChevron, advLabel },
            },
        };
        AutomationProperties.SetAutomationId(advToggle, "ProviderAdvancedSettingsToggle");
        advToggle.Click += (_, _) =>
        {
            _advancedFields.IsVisible = !_advancedFields.IsVisible;
            _advChevron.Kind = _advancedFields.IsVisible ? LucideIconKind.ChevronDown : LucideIconKind.ChevronRight;
        };

        var thirdPartyModelCatalogBlock = BuildModelCatalogEditorBlock(
            isCustomTab: false,
            statusLabel: _thirdPartyCatalogStatus,
            rowsHost: _thirdPartyModelRowsHost,
            candidateHost: _thirdPartyCandidateHost,
            fetchFeedback: _thirdPartyFetchFeedback,
            onFetchButtonCreated: btn => _thirdPartyFetchBtn = btn);

        _advancedFields.Spacing = 12;
        _advancedFields.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children = { FieldLabel("API 地址"), _baseUrlInput },
        });
        _advancedFields.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children = { FieldLabel("重试策略"), _retryPolicySelect, _retryAlwaysHint },
        });
        _advancedFields.Children.Add(MakeHairlineDivider());
        _advancedFields.Children.Add(thirdPartyModelCatalogBlock);
        _advancedFields.Children.Add(MakeHairlineDivider());
        _advancedFields.Children.Add(RowWithControl("接口协议", "按服务商 API 格式选择", _protocolPicker));
        _advancedFields.Children.Add(Row("密钥来源", "支持环境变量 DOUGONG_PROVIDER_KEY 或本地 0600 档案", _keySourceText));
        _advancedFields.Children.Add(Row("形态检查", "只校验长度与前缀，绝不显示明文", _keyShapeText));
        _advancedFields.Children.Add(RowWithControl("密钥维护", "清除当前提供商本地保存的密钥", _clearKeyBtn));

        // Tab 1: 第三方模型提供商（与 dsh 截图逐行一致）
        var thirdPartyHelper = Body("从内置目录中选择 OpenAI、Anthropic、Kimi 等提供商，填入其 API 密钥即可使用。");
        _thirdPartyFields.Children.Add(thirdPartyHelper);
        _thirdPartyFields.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children = { FieldLabel("提供商"), _builtInProviderSelect },
        });
        _thirdPartyFields.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children = { apiKeyHeader, _apiKeyInput, _envWarningHint },
        });
        _thirdPartyFields.Children.Add(advToggle);
        _thirdPartyFields.Children.Add(_advancedFields);

        // Tab 2: 自定义模型 API（直露必填项 + 与第三方一致的可编辑模型目录）
        var customHelper = Body("添加任意 OpenAI 兼容或 Anthropic 兼容的自建网关、中转站或本地服务（如 Ollama / vLLM）。");
        var customKeyHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                FieldLabel("API 密钥"),
                BuildHelpTip("本地服务（如 Ollama / LM Studio）无需认证时可留空；云端网关请填写有效密钥。"),
            },
        };
        var customModelCatalogBlock = BuildModelCatalogEditorBlock(
            isCustomTab: true,
            statusLabel: _customCatalogStatus,
            rowsHost: _customModelRowsHost,
            candidateHost: _customCandidateHost,
            fetchFeedback: _customFetchFeedback,
            onFetchButtonCreated: btn => _customFetchBtn = btn);

        _customApiFields.Children.Add(customHelper);
        _customApiFields.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children = { FieldLabel("名称"), _customNameInput },
        });
        _customApiFields.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children = { FieldLabel("接口协议"), _customProtocolPicker },
        });
        _customApiFields.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children = { FieldLabel("API 地址"), _customBaseUrlInput },
        });
        _customApiFields.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children = { customKeyHeader, _customApiKeyInput },
        });
        _customApiFields.Children.Add(new StackPanel
        {
            Spacing = 6,
            Children = { FieldLabel("重试策略"), _customRetryPolicySelect, _customRetryAlwaysHint },
        });
        _customApiFields.Children.Add(MakeHairlineDivider());
        _customApiFields.Children.Add(customModelCatalogBlock);

        var cancelEditBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Content = "取消",
            Padding = new Thickness(16, 6),
            CornerRadius = new CornerRadius(8),
        };
        cancelEditBtn.Click += (_, _) =>
        {
            _apiKeyInput.Text = string.Empty;
            _customApiKeyInput.Text = string.Empty;
            _customNameInput.Text = string.Empty;
            _customBaseUrlInput.Text = string.Empty;
            _customModels.Clear();
            RebuildCustomModelRows();
            CloseProviderEditor(clearFeedback: true);
        };

        var cardFooter = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0),
            Children = { cancelEditBtn, _saveProviderBtn },
        };

        _editorCard.Padding = new Thickness(18, 16);
        _editorCard.CornerRadius = new CornerRadius(14);
        _editorCard.BorderThickness = new Thickness(1);
        _editorCard.IsVisible = false;
        _editorCard.Child = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                _editModeBanner,
                _providerModeTabs,
                _thirdPartyFields,
                _customApiFields,
                cardFooter,
                _saveFeedback,
            },
        };
        DshTheme.Bind(_editorCard, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(_editorCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        AutomationProperties.SetAutomationId(_editorCard, "ModelProviderEditorCard");

        // 全宽「+ 添加模型提供商」按钮（对齐 DSH ModelsSection.tsx:723-742：默认仅显示此按钮，点击才展开新增卡片）
        var addPlusIcon = new LucideIcon
        {
            Kind = LucideIconKind.Plus,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(addPlusIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelPrimary);
        var addBtnLabel = new TextBlock
        {
            Text = "添加模型提供商",
            FontSize = 13.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(addBtnLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        _addProviderBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(8),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { addPlusIcon, addBtnLabel },
            },
        };
        AutomationProperties.SetAutomationId(_addProviderBtn, "AddModelProviderButton");
        AutomationProperties.SetName(_addProviderBtn, "添加模型提供商");
        _addProviderBtn.Click += (_, _) => OpenAddProviderCard();

        // 可折叠模型目录卡片（默认折叠以保持与 dsh 截图一致的清爽页面，点击展开可搜索全部 660+ 模型并一键切换）
        var catalogChevron = new LucideIcon
        {
            Kind = LucideIconKind.ChevronRight,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(catalogChevron, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

        var catalogTitle = new TextBlock
        {
            Text = "模型目录",
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(catalogTitle, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var catalogBody = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            IsVisible = false,
            Children =
            {
                Row("当前模型能力", "窗口 / 输出 / 推理支持", _currentModelDetail),
                _modelSearch,
                _modelList,
            },
        };

        var summaryMeta = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _providerSummary, _modelSummary },
        };

        var catalogHeaderGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(catalogChevron, 0);
        Grid.SetColumn(catalogTitle, 1);
        Grid.SetColumn(summaryMeta, 2);
        catalogHeaderGrid.Children.Add(catalogChevron);
        catalogHeaderGrid.Children.Add(catalogTitle);
        catalogHeaderGrid.Children.Add(summaryMeta);

        var catalogToggleBtn = DshPopupSurface.CreateMenuItem(
            content: catalogHeaderGrid,
            minHeight: 28,
            padding: new Thickness(4, 2));
        catalogToggleBtn.CornerRadius = new CornerRadius(6);
        catalogToggleBtn.Click += (_, _) =>
        {
            catalogBody.IsVisible = !catalogBody.IsVisible;
            catalogChevron.Kind = catalogBody.IsVisible ? LucideIconKind.ChevronDown : LucideIconKind.ChevronRight;
        };

        var catalogCard = new Border
        {
            Padding = new Thickness(16, 12),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Children = { catalogToggleBtn, catalogBody },
            },
        };
        DshTheme.Bind(catalogCard, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(catalogCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        LoadThirdPartyModelRowsForProvider(_builtInProviders.FirstOrDefault()?.ProviderId ?? "openai");
        RebuildCustomModelRows();
        RebuildConfiguredProviderCards();
        UpdateSelectedProviderHints();

        return new SettingsSection
        {
            Header = "模型",
            Description = "管理你的模型提供商与模型目录；此处添加的提供商即作为对话输入框的模型选择来源。",
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    _configuredProviderCards,
                    _sectionFeedback,
                    _addProviderBtn,
                    _editorCard,
                    catalogCard,
                },
            },
        };
    }

    /// <summary>3. 权限：直连引擎的审批预设档位。</summary>
    private SettingsSection BuildPermissionsSection()
    {
        AutomationProperties.SetName(_presetPicker, "权限预设");
        _presetPicker.SelectionChanged += (_, _) =>
        {
            if (_updatingPresets) return;
            var i = _presetPicker.SelectedIndex;
            if (i < 0 || i >= _presetKeys.Count) return;
            PermissionPresetRequested?.Invoke(_presetKeys[i]);
        };

        return new SettingsSection
        {
            Header = "权限",
            Description = "控制工具执行前的审批策略；切换后引擎立即按新档位裁决。",
            Content = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    new SettingsGroup
                    {
                        Header = "审批档位",
                        Items =
                        {
                            RowWithControl("预设策略", "由引擎实时裁决", _presetPicker),
                            Row("当前生效", "以引擎回报为准", _presetState),
                        },
                    },
                    new SettingsGroup
                    {
                        Header = "安全基线",
                        Description = "以下规则不受预设档位放宽。",
                        Items =
                        {
                            Row("拒绝并停止", "可在审批卡片选择「拒绝并停止」立即中断回合", Body("每次可选")),
                            Row("未知权限工具", "外部 MCP 或未声明权限的工具始终逐次询问", Body("始终询问")),
                        },
                    },
                },
            },
        };
    }

    /// <summary>当前正在编辑的内置插件 ID（null 表示处于四项内置插件总览列表）。</summary>
    public string? ActiveBuiltInPluginId => _activeBuiltInPluginId;

    /// <summary>同步引擎返回的四项内置插件配置快照与保存反馈。</summary>
    public void SetBuiltInPluginsConfig(
        BuiltInPluginsConfigSnapshot config,
        bool saved = false,
        string? error = null)
    {
        _builtInPluginsConfig = config;
        if (config.ExperimentalFlags is { Count: > 0 })
        {
            foreach (var kv in config.ExperimentalFlags)
                _experimentalStates[kv.Key] = kv.Value;
        }
        RebuildBuiltInPluginOverviewCards();
        RebuildPluginInventory();

        if (!string.IsNullOrWhiteSpace(error))
        {
            _builtInPluginFeedback.Text = $"保存失败：{error}";
            DshTheme.Bind(_builtInPluginFeedback, TextBlock.ForegroundProperty, () => DshTheme.Danger);
            _builtInPluginFeedback.IsVisible = true;
        }
        else if (saved)
        {
            _builtInPluginFeedback.Text = "已保存并生效";
            DshTheme.Bind(_builtInPluginFeedback, TextBlock.ForegroundProperty, () => DshTheme.Success);
            _builtInPluginFeedback.IsVisible = true;
            if (_activeBuiltInPluginId is not null)
                RenderBuiltInPluginDetail(_activeBuiltInPluginId, preserveFeedback: true);
        }
        else if (_activeBuiltInPluginId is not null)
        {
            RenderBuiltInPluginDetail(_activeBuiltInPluginId);
        }
    }

    /// <summary>打开指定内置插件的详情配置页；传 null 返回四项内置插件总览并丢弃未保存草稿（对齐 dsh）。</summary>
    public void OpenBuiltInPluginDetail(string? pluginId)
    {
        _activeBuiltInPluginId = pluginId;
        _builtInPluginFeedback.IsVisible = false;
        _builtInPluginFeedback.Text = string.Empty;

        if (string.IsNullOrWhiteSpace(pluginId))
        {
            _builtInPluginDetailHost.IsVisible = false;
            _builtInPluginDetailHost.Children.Clear();
            _builtInPluginsOverview.IsVisible = true;
            RebuildBuiltInPluginOverviewCards();
            return;
        }

        _builtInPluginsOverview.IsVisible = false;
        _builtInPluginDetailHost.IsVisible = true;
        RenderBuiltInPluginDetail(pluginId);
    }

    /// <summary>4. 内置插件：1:1 对齐 DSH settings-plugins + settings-plugin-inventory（纯插件列表：搜索 + 会话插件 + 全局插件）。</summary>
    private SettingsSection BuildPluginsSection()
    {
        AutomationProperties.SetAutomationId(_inventorySearchField, "BuiltInInventorySearchInput");
        AutomationProperties.SetName(_inventorySearchField, "搜索插件");
        _inventorySearchField.TextChanged += (_, _) =>
        {
            _inventoryQuery = _inventorySearchField.Text ?? string.Empty;
            RebuildPluginInventory();
        };

        AutomationProperties.SetAutomationId(_inventoryPresetSelect, "BuiltInInventoryPresetSelect");
        AutomationProperties.SetName(_inventoryPresetSelect, "选择要查看的 Agent 预设");
        _inventoryPresetSelect.SelectionChanged += (_, _) =>
        {
            if (_updatingInventoryPresetSelect) return;
            if (_inventoryPresetSelect.SelectedItem is SelectOption opt && opt.Value is string pid)
            {
                _selectedInventoryPresetId = pid;
                RebuildPluginInventory();
            }
        };

        SetMcpServers([]);
        SyncInventoryPresetSelect();
        RebuildPluginInventory();

        _builtInPluginsOverview.Children.Clear();
        _builtInPluginsOverview.Children.Add(_inventorySearchField);
        _builtInPluginsOverview.Children.Add(_pluginList);

        return new SettingsSection
        {
            Header = "内置插件",
            Description = "查看内置部署的插件列表",
            Content = _builtInPluginsOverview,
        };
    }

    private void RebuildBuiltInPluginOverviewCards()
    {
        _builtInPluginCardsHost.Children.Clear();
        var cfg = _builtInPluginsConfig;

        var subSummary = cfg.Subagent.MaxDepth == 0
            ? "已禁用"
            : $"深度 {cfg.Subagent.MaxDepth} · 并行 {cfg.Subagent.MaxActive}";
        var webSearchLabel = WebSearchProviderOptions.FirstOrDefault(o => o.Key == cfg.WebSearch.SearchProvider).Label ?? cfg.WebSearch.SearchProvider;
        var webFetchLabel = WebFetchProviderOptions.FirstOrDefault(o => o.Key == cfg.WebSearch.FetchProvider).Label ?? cfg.WebSearch.FetchProvider;
        var webSummary = $"{ShortProviderLabel(webSearchLabel)} · {ShortProviderLabel(webFetchLabel)}";
        var loopSummary = $"并行上限 {cfg.AgentLoop.MaxParallelToolCalls}";
        var shellSummary = $"{cfg.Shell.TimeoutMs} ms · {cfg.Shell.MaxOutputBytes} B";

        var items = new (string Id, LucideIconKind Icon, string Title, string Description, string Summary)[]
        {
            (BuiltInPluginIds.Subagent, LucideIconKind.Network, "子智能体", "设置子智能体的递归层级、数量和模型。", subSummary),
            (BuiltInPluginIds.WebSearch, LucideIconKind.Globe, "网页搜索与获取", "选择网页搜索与网页获取使用的提供方。", webSummary),
            (BuiltInPluginIds.AgentLoop, LucideIconKind.RefreshCw, "Agent 循环", "控制 Agent 派发工具调用的方式。", loopSummary),
            (BuiltInPluginIds.Shell, LucideIconKind.Terminal, "终端", "限制每条命令最多能跑多久、最多输出多少内容。", shellSummary),
        };

        foreach (var (id, iconKind, title, desc, summary) in items)
        {
            var icon = new LucideIcon
            {
                Kind = iconKind,
                Size = 16,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

            var iconBox = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = icon,
            };
            DshTheme.Bind(iconBox, Border.BackgroundProperty, () => DshTheme.PageBackground);
            DshTheme.Bind(iconBox, Border.BorderBrushProperty, () => DshTheme.BorderL4);

            var titleText = new TextBlock
            {
                Text = title,
                FontSize = 13.5,
                FontWeight = FontWeight.Medium,
            };
            DshTheme.Bind(titleText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

            var descText = new TextBlock
            {
                Text = desc,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(descText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var textStack = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { titleText, descText },
            };

            var summaryText = new TextBlock
            {
                Text = summary,
                FontSize = 11.5,
                FontFamily = DshTheme.MonoFont,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(summaryText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

            var chevron = new LucideIcon
            {
                Kind = LucideIconKind.ChevronRight,
                Size = 14,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(chevron, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

            var trailing = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { summaryText, chevron },
            };

            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                ColumnSpacing = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(iconBox, 0);
            Grid.SetColumn(textStack, 1);
            Grid.SetColumn(trailing, 2);
            rowGrid.Children.Add(iconBox);
            rowGrid.Children.Add(textStack);
            rowGrid.Children.Add(trailing);

            var cardBtn = DshPopupSurface.CreateMenuItem(rowGrid, minHeight: 58, padding: new Thickness(12, 10));
            cardBtn.CornerRadius = new CornerRadius(10);
            cardBtn.BorderThickness = new Thickness(1);
            DshTheme.Bind(cardBtn, Border.BorderBrushProperty, () => DshTheme.BorderL3);
            AutomationProperties.SetAutomationId(cardBtn, $"BuiltInPluginCard_{id}");
            AutomationProperties.SetName(cardBtn, $"查看 {title}");

            var capturedId = id;
            cardBtn.Click += (_, _) => OpenBuiltInPluginDetail(capturedId);
            _builtInPluginCardsHost.Children.Add(cardBtn);
        }
    }

    private static string ShortProviderLabel(string label)
    {
        var idx = label.IndexOf('（');
        return idx > 0 ? label[..idx] : label;
    }

    private void RenderBuiltInPluginDetail(string pluginId, bool preserveFeedback = false)
    {
        _builtInPluginDetailHost.Children.Clear();
        if (!preserveFeedback)
        {
            _builtInPluginFeedback.IsVisible = false;
            _builtInPluginFeedback.Text = string.Empty;
        }

        // 顶部面包屑返回条（离开即丢弃未保存草稿，严格对齐 dsh）
        var backIcon = new LucideIcon { Kind = LucideIconKind.ArrowLeft, Size = 14, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(backIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
        var backLabel = new TextBlock { Text = "返回内置插件配置", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(backLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        var backBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(6, 4),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { backIcon, backLabel },
            },
        };
        AutomationProperties.SetAutomationId(backBtn, "BuiltInPluginBackButton");
        backBtn.Click += (_, _) => OpenBuiltInPluginDetail(null);
        _builtInPluginDetailHost.Children.Add(backBtn);

        switch (pluginId)
        {
            case BuiltInPluginIds.Subagent:
                BuildSubagentPluginDetailPage();
                break;
            case BuiltInPluginIds.WebSearch:
                BuildWebSearchPluginDetailPage();
                break;
            case BuiltInPluginIds.AgentLoop:
                BuildAgentLoopPluginDetailPage();
                break;
            case BuiltInPluginIds.Shell:
                BuildShellPluginDetailPage();
                break;
        }
    }

    private void AddDetailHeader(string title, string description)
    {
        var h = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold };
        DshTheme.Bind(h, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        var d = new TextBlock { Text = description, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        DshTheme.Bind(d, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        _builtInPluginDetailHost.Children.Add(new StackPanel { Spacing = 4, Children = { h, d } });
    }

    private static (Border Card, LazyValueField Input, TextBlock ErrorText, Border OverriddenBadge, ArcButton ResetBtn)
        BuildDshNumericFieldCard(
            string label,
            string hint,
            int effectiveValue,
            int defaultValue,
            bool isOverridden,
            string automationId,
            Control? expandableHelpContent = null,
            string? unit = null)
    {
        var labelText = new TextBlock
        {
            Text = label,
            FontSize = 13,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(labelText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var overriddenText = new TextBlock { Text = "已覆盖", FontSize = 11, FontWeight = FontWeight.Medium };
        DshTheme.Bind(overriddenText, TextBlock.ForegroundProperty, () => DshTheme.Accent);
        var overriddenBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = isOverridden,
            Child = overriddenText,
        };
        DshTheme.Bind(overriddenBadge, Border.BackgroundProperty, () => DshTheme.WithAlpha(DshTheme.Accent, 24));

        var resetBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = "恢复默认",
            Padding = new Thickness(6, 2),
            MinHeight = 0,
            IsVisible = isOverridden,
        };

        var headerLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { labelText },
        };

        Border? helpBox = null;
        if (expandableHelpContent is not null)
        {
            helpBox = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8),
                BorderThickness = new Thickness(1),
                IsVisible = false,
                Child = expandableHelpContent,
            };
            DshTheme.Bind(helpBox, Border.BackgroundProperty, () => DshTheme.PageBackground);
            DshTheme.Bind(helpBox, Border.BorderBrushProperty, () => DshTheme.BorderL4);

            var infoIcon = new LucideIcon { Kind = LucideIconKind.Info, Size = 13 };
            DshTheme.Bind(infoIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);
            var infoBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Width = 22,
                Height = 22,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                Content = infoIcon,
            };
            AutomationProperties.SetName(infoBtn, $"{label}说明");
            infoBtn.Click += (_, _) => helpBox.IsVisible = !helpBox.IsVisible;
            headerLeft.Children.Add(infoBtn);
        }

        headerLeft.Children.Add(overriddenBadge);

        var headerRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(headerLeft, 0);
        Grid.SetColumn(resetBtn, 1);
        headerRow.Children.Add(headerLeft);
        headerRow.Children.Add(resetBtn);

        var hintText = new TextBlock
        {
            Text = $"{hint}（默认 {defaultValue}）",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(hintText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var input = new LazyValueField
        {
            Label = label,
            Value = effectiveValue.ToString(),
            OriginalValue = effectiveValue.ToString(),
            Unit = unit,
            PlaceholderText = defaultValue.ToString(),
            Size = ControlSize.Small,
            CommitMode = LazyValueCommitMode.Immediate,
            CommitOnLostFocus = true,
            SelectAllOnEdit = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(input, automationId);
        AutomationProperties.SetName(input, label);

        var errorText = new TextBlock
        {
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };
        DshTheme.Bind(errorText, TextBlock.ForegroundProperty, () => DshTheme.Danger);

        var stack = new StackPanel
        {
            Spacing = 6,
            Children = { headerRow, hintText },
        };
        if (helpBox is not null) stack.Children.Add(helpBox);
        stack.Children.Add(input);
        stack.Children.Add(errorText);

        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = stack,
        };
        DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        return (card, input, errorText, overriddenBadge, resetBtn);
    }

    private IReadOnlyList<(string Route, string Label)> CollectConfiguredSubagentModelRoutes()
    {
        var routes = new List<(string Route, string Label)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var profile in _savedProfiles)
        {
            if (string.IsNullOrWhiteSpace(profile.ProviderId)) continue;
            var modelIds = new List<(string Id, string Display)>();
            if (profile.CustomModels is { Count: > 0 })
            {
                foreach (var m in profile.CustomModels)
                {
                    if (!string.IsNullOrWhiteSpace(m.Id))
                        modelIds.Add((m.Id.Trim(), string.IsNullOrWhiteSpace(m.DisplayName) ? m.Id.Trim() : m.DisplayName.Trim()));
                }
            }
            if (!string.IsNullOrWhiteSpace(profile.DefaultModel))
            {
                var def = profile.DefaultModel.Trim();
                if (!modelIds.Any(x => string.Equals(x.Id, def, StringComparison.OrdinalIgnoreCase)))
                    modelIds.Insert(0, (def, def));
            }
            var builtIn = _builtInProviders.FirstOrDefault(p =>
                string.Equals(p.ProviderId, profile.ProviderId, StringComparison.OrdinalIgnoreCase));
            if (modelIds.Count == 0 && builtIn?.DefaultModels is { Count: > 0 })
            {
                foreach (var m in builtIn.DefaultModels.Take(12))
                    modelIds.Add((m.Id, string.IsNullOrWhiteSpace(m.DisplayName) ? m.Id : m.DisplayName));
            }

            foreach (var (id, display) in modelIds)
            {
                var route = $"{profile.ProviderId}/{id}";
                if (seen.Add(route))
                    routes.Add((route, $"{profile.DisplayName} / {display}"));
            }
        }

        return routes;
    }

    private void BuildSubagentPluginDetailPage()
    {
        var sub = _builtInPluginsConfig.Subagent;
        AddDetailHeader("子智能体", "设置子智能体的递归层级、数量和模型。");

        // 1. 运行限制（深度 + 并行上限 + 说明展开）
        var depthHelp = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                MutedHelpLine("限制 Agent 创建子智能体的递归层级："),
                MutedHelpLine("• 0 — 禁用子智能体"),
                MutedHelpLine("• 1 — 仅允许主 Agent 创建子智能体（默认）"),
                MutedHelpLine("• ≥ 2 — 允许子智能体继续派发下级子智能体"),
            },
        };
        var capHelp = MutedHelpLine("同一主 Agent 下，所有递归层级同时存活的子智能体总数，主 Agent 不计入。达到上限时，新的启动请求会被拒绝。");

        var (depthCard, depthInput, depthErr, depthBadge, depthReset) = BuildDshNumericFieldCard(
            label: "最大递归深度",
            hint: "限制 Agent 创建子智能体的递归层级（0 表示禁用）",
            effectiveValue: sub.MaxDepth,
            defaultValue: sub.DefaultMaxDepth,
            isOverridden: sub.MaxDepthOverridden,
            automationId: "BuiltInSubagentMaxDepthInput",
            expandableHelpContent: depthHelp);

        var (activeCard, activeInput, activeErr, activeBadge, activeReset) = BuildDshNumericFieldCard(
            label: "子智能体并行数量上限",
            hint: "同一主 Agent 下同时存活的子智能体总数上限",
            effectiveValue: sub.MaxActive,
            defaultValue: sub.DefaultMaxActive,
            isOverridden: sub.MaxActiveOverridden,
            automationId: "BuiltInSubagentMaxActiveInput",
            expandableHelpContent: capHelp);

        var resetDepthDraft = false;
        var resetActiveDraft = false;
        depthReset.Click += (_, _) =>
        {
            resetDepthDraft = true;
            depthInput.Value = sub.DefaultMaxDepth.ToString();
            depthBadge.IsVisible = false;
            depthReset.IsVisible = false;
            depthErr.IsVisible = false;
        };
        activeReset.Click += (_, _) =>
        {
            resetActiveDraft = true;
            activeInput.Value = sub.DefaultMaxActive.ToString();
            activeBadge.IsVisible = false;
            activeReset.IsVisible = false;
            activeErr.IsVisible = false;
        };
        depthInput.ValueCommitted += (_, _) => { resetDepthDraft = false; depthErr.IsVisible = false; };
        activeInput.ValueCommitted += (_, _) => { resetActiveDraft = false; activeErr.IsVisible = false; };

        var limitsGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ColumnSpacing = 10,
        };
        Grid.SetColumn(depthCard, 0);
        Grid.SetColumn(activeCard, 1);
        limitsGrid.Children.Add(depthCard);
        limitsGrid.Children.Add(activeCard);

        // 2. 模型选择（子智能体默认模型 + 允许 Agent 为子智能体选择模型 + 授权模型多选）
        var configuredRoutes = CollectConfiguredSubagentModelRoutes();
        var defaultModelSelect = new TKCode.Arc.Select
        {
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(defaultModelSelect, "BuiltInSubagentDefaultModelSelect");

        var inheritOption = new SelectOption { Value = string.Empty, Label = "与父 Agent 相同" };
        defaultModelSelect.Items.Add(inheritOption);
        SelectOption? selectedDefaultOption = inheritOption;
        foreach (var (route, label) in configuredRoutes)
        {
            var opt = new SelectOption { Value = route, Label = label };
            defaultModelSelect.Items.Add(opt);
            if (!string.IsNullOrWhiteSpace(sub.DefaultModel)
                && string.Equals(sub.DefaultModel, route, StringComparison.OrdinalIgnoreCase))
            {
                selectedDefaultOption = opt;
            }
        }
        if (!string.IsNullOrWhiteSpace(sub.DefaultModel) && selectedDefaultOption == inheritOption)
        {
            var unavailableOpt = new SelectOption
            {
                Value = sub.DefaultModel,
                Label = $"{sub.DefaultModel}（已保存但当前不可用）",
            };
            defaultModelSelect.Items.Add(unavailableOpt);
            selectedDefaultOption = unavailableOpt;
        }
        defaultModelSelect.SelectedItem = selectedDefaultOption;

        var allowSwitch = new TKCode.Arc.Switch { IsChecked = sub.AllowModelSelection };
        AutomationProperties.SetAutomationId(allowSwitch, "BuiltInSubagentAllowModelSelectionSwitch");

        var allowHint = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Text = sub.AllowModelSelection
                ? "开启后，Agent 可以从下方授权模型中，为每个子智能体选择提供方和模型。修改会立即对所有会话生效。"
                : "关闭后，子智能体使用配置的默认模型或继承父 Agent 的模型。",
        };
        DshTheme.Bind(allowHint, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var selectedAllowed = new HashSet<string>(sub.AllowedModels ?? [], StringComparer.OrdinalIgnoreCase);
        var allowedModelsErr = new TextBlock { FontSize = 11.5, IsVisible = false };
        DshTheme.Bind(allowedModelsErr, TextBlock.ForegroundProperty, () => DshTheme.Danger);

        var allowedChecklist = new StackPanel { Spacing = 6, IsVisible = sub.AllowModelSelection };
        var checklistHeader = new TextBlock
        {
            Text = "Agent 可选择的模型",
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
        };
        DshTheme.Bind(checklistHeader, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        allowedChecklist.Children.Add(checklistHeader);

        var allModelChoices = new List<(string Route, string Label, bool Unavailable)>(
            configuredRoutes.Select(r => (r.Route, r.Label, false)));
        foreach (var savedRoute in selectedAllowed)
        {
            if (!allModelChoices.Any(c => string.Equals(c.Route, savedRoute, StringComparison.OrdinalIgnoreCase)))
                allModelChoices.Add((savedRoute, $"{savedRoute}（已保存但当前不可用）", true));
        }

        if (allModelChoices.Count == 0)
        {
            allowedChecklist.Children.Add(MutedHelpLine("当前尚未配置模型提供商。请先在「设置 → 模型」添加至少一个提供商。"));
        }
        else
        {
            foreach (var (route, label, _) in allModelChoices)
            {
                var capturedRoute = route;
                var cb = new CheckBox
                {
                    Content = label,
                    IsChecked = selectedAllowed.Contains(route),
                    FontSize = 12.5,
                };
                cb.IsCheckedChanged += (_, _) =>
                {
                    if (cb.IsChecked == true) selectedAllowed.Add(capturedRoute);
                    else selectedAllowed.Remove(capturedRoute);
                    allowedModelsErr.IsVisible = false;
                };
                allowedChecklist.Children.Add(cb);
            }
        }
        allowedChecklist.Children.Add(allowedModelsErr);

        allowSwitch.IsCheckedChanged += (_, _) =>
        {
            var on = allowSwitch.IsChecked == true;
            allowedChecklist.IsVisible = on;
            allowedModelsErr.IsVisible = false;
            allowHint.Text = on
                ? "开启后，Agent 可以从下方授权模型中，为每个子智能体选择提供方和模型。修改会立即对所有会话生效。"
                : "关闭后，子智能体使用配置的默认模型或继承父 Agent 的模型。";
        };

        var allowHeaderRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var allowTitle = new TextBlock
        {
            Text = "允许 Agent 为子智能体选择模型",
            FontSize = 13,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(allowTitle, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        Grid.SetColumn(allowTitle, 0);
        Grid.SetColumn(allowSwitch, 1);
        allowHeaderRow.Children.Add(allowTitle);
        allowHeaderRow.Children.Add(allowSwitch);

        var defaultModelTitle = new TextBlock { Text = "子智能体默认模型", FontSize = 13, FontWeight = FontWeight.Medium };
        DshTheme.Bind(defaultModelTitle, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        var modelCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    defaultModelTitle,
                    MutedHelpLine("父智能体未指定模型时使用此项。"),
                    defaultModelSelect,
                    new Border { Height = 1, Margin = new Thickness(0, 2) },
                    allowHeaderRow,
                    allowHint,
                    allowedChecklist,
                },
            },
        };
        DshTheme.Bind(modelCard, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(modelCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        var saveBtn = new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Content = "保存",
        };
        AutomationProperties.SetAutomationId(saveBtn, "BuiltInPluginSaveButton");
        saveBtn.Click += (_, _) =>
        {
            var valid = true;
            int? parsedDepth = null;
            var depthRaw = depthInput.Value?.Trim();
            if (resetDepthDraft || string.IsNullOrEmpty(depthRaw))
            {
                resetDepthDraft = true;
            }
            else if (!int.TryParse(depthRaw, out var d) || d < 0)
            {
                depthErr.Text = "请输入不小于 0 的整数。";
                depthErr.IsVisible = true;
                valid = false;
            }
            else
            {
                parsedDepth = d;
            }

            int? parsedActive = null;
            var activeRaw = activeInput.Value?.Trim();
            if (resetActiveDraft || string.IsNullOrEmpty(activeRaw))
            {
                resetActiveDraft = true;
            }
            else if (!int.TryParse(activeRaw, out var a) || a < 1)
            {
                activeErr.Text = "请输入不小于 1 的整数。";
                activeErr.IsVisible = true;
                valid = false;
            }
            else
            {
                parsedActive = a;
            }

            var allowOn = allowSwitch.IsChecked == true;
            if (allowOn && selectedAllowed.Count == 0)
            {
                allowedModelsErr.Text = "保存前请至少选择一个模型。";
                allowedModelsErr.IsVisible = true;
                valid = false;
            }

            if (!valid) return;

            var chosenDefault = (defaultModelSelect.SelectedItem as SelectOption)?.Value as string;
            var effectiveDepth = resetDepthDraft ? sub.DefaultMaxDepth : (parsedDepth ?? sub.MaxDepth);
            var effectiveActive = resetActiveDraft ? sub.DefaultMaxActive : (parsedActive ?? sub.MaxActive);

            BuiltInPluginsUpdateRequested?.Invoke(new UpdateBuiltInPluginsConfigCommand
            {
                RequestId = string.Empty,
                Subagent = new SubagentPluginUpdate(
                    MaxDepth: resetDepthDraft ? null : parsedDepth,
                    ResetMaxDepth: resetDepthDraft,
                    MaxActive: resetActiveDraft ? null : parsedActive,
                    ResetMaxActive: resetActiveDraft,
                    DefaultModel: string.IsNullOrWhiteSpace(chosenDefault) ? null : chosenDefault,
                    ClearDefaultModel: string.IsNullOrWhiteSpace(chosenDefault),
                    AllowModelSelection: allowOn,
                    AllowedModels: selectedAllowed.ToArray()),
            });
            SubagentConfigRequested?.Invoke(effectiveDepth, effectiveActive);
        };

        _builtInPluginDetailHost.Children.Add(SectionSubheader("运行限制"));
        _builtInPluginDetailHost.Children.Add(limitsGrid);
        _builtInPluginDetailHost.Children.Add(SectionSubheader("模型选择"));
        _builtInPluginDetailHost.Children.Add(modelCard);
        _builtInPluginDetailHost.Children.Add(BuildDetailSaveFooter(saveBtn));
    }

    private void BuildWebSearchPluginDetailPage()
    {
        var web = _builtInPluginsConfig.WebSearch;
        AddDetailHeader("网页搜索与获取", "选择网页搜索与网页获取使用的提供方。");

        // ── 网页搜索提供方 ──
        var searchSelect = new TKCode.Arc.Select
        {
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(searchSelect, "BuiltInWebSearchProviderSelect");
        SelectOption? selectedSearchOpt = null;
        foreach (var (key, label) in WebSearchProviderOptions)
        {
            var opt = new SelectOption { Value = key, Label = label };
            searchSelect.Items.Add(opt);
            if (string.Equals(key, web.SearchProvider, StringComparison.OrdinalIgnoreCase))
                selectedSearchOpt = opt;
        }
        searchSelect.SelectedItem = selectedSearchOpt ?? searchSelect.Items[0];

        var searchDesc = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        DshTheme.Bind(searchDesc, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var (countCard, countInput, countErr, countBadge, countReset) = BuildDshNumericFieldCard(
            label: "每次搜索结果数",
            hint: "每次搜索返回的结果条数（1–50）",
            effectiveValue: web.SearchCount,
            defaultValue: web.DefaultSearchCount,
            isOverridden: web.SearchCountOverridden,
            automationId: "BuiltInWebSearchCountInput");
        var resetCountDraft = false;
        countReset.Click += (_, _) =>
        {
            resetCountDraft = true;
            countInput.Value = web.DefaultSearchCount.ToString();
            countBadge.IsVisible = false;
            countReset.IsVisible = false;
            countErr.IsVisible = false;
        };
        countInput.ValueCommitted += (_, _) => { resetCountDraft = false; countErr.IsVisible = false; };

        var searchBaseUrlInput = new ArcInput
        {
            Label = "Base URL（可选）",
            IsLabelVisible = false,
            Text = web.SearchBaseUrl ?? string.Empty,
            PlaceholderText = "留空使用官方默认地址",
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var searchKeyInput = new ArcPasswordField
        {
            Label = "API Key",
            IsLabelVisible = false,
            PlaceholderText = web.HasSearchApiKey ? "已配置密钥（留空保持不变）" : "输入搜索 API Key",
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var clearSearchKey = false;
        var clearSearchKeyBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = "清除密钥",
            IsVisible = web.HasSearchApiKey,
        };
        clearSearchKeyBtn.Click += (_, _) =>
        {
            clearSearchKey = true;
            searchKeyInput.Text = string.Empty;
            searchKeyInput.PlaceholderText = "保存后将清除已存密钥";
            clearSearchKeyBtn.IsVisible = false;
        };

        var searchCredPanel = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                MutedHelpLine("Base URL（可选）"),
                searchBaseUrlInput,
                MutedHelpLine(web.HasSearchApiKey ? "API Key（已配置密钥）" : "API Key（未配置密钥）"),
                new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = 6,
                    Children = { searchKeyInput, PlaceCol(clearSearchKeyBtn, 1) },
                },
            },
        };

        void SyncSearchVisibility()
        {
            var key = (searchSelect.SelectedItem as SelectOption)?.Value as string ?? "auto";
            searchDesc.Text = key switch
            {
                "auto" => "自动选择：默认使用内置免密钥 DuckDuckGo 网页搜索，开箱即用。",
                "duckduckgo" => "本机直连 DuckDuckGo HTML 检索，无需 API Key。",
                "tavily" => "使用 Tavily Search API，需要配置 Tavily API Key。",
                "brave" => "使用 Brave Search API，需要配置 Brave Subscription Token。",
                "custom" => "向自定义 Search API 端点发送 POST { query, count } 请求。",
                "disabled" => "会话中不再向模型暴露 web_search 工具。",
                _ => string.Empty,
            };
            countCard.IsVisible = key != "disabled";
            searchCredPanel.IsVisible = key is "tavily" or "brave" or "custom";
        }
        searchSelect.SelectionChanged += (_, _) => SyncSearchVisibility();
        SyncSearchVisibility();

        var searchSectionCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = new StackPanel
            {
                Spacing = 10,
                Children = { searchSelect, searchDesc, countCard, searchCredPanel },
            },
        };
        DshTheme.Bind(searchSectionCard, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(searchSectionCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        // ── 网页获取提供方 ──
        var fetchSelect = new TKCode.Arc.Select
        {
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(fetchSelect, "BuiltInWebFetchProviderSelect");
        SelectOption? selectedFetchOpt = null;
        foreach (var (key, label) in WebFetchProviderOptions)
        {
            var opt = new SelectOption { Value = key, Label = label };
            fetchSelect.Items.Add(opt);
            if (string.Equals(key, web.FetchProvider, StringComparison.OrdinalIgnoreCase))
                selectedFetchOpt = opt;
        }
        fetchSelect.SelectedItem = selectedFetchOpt ?? fetchSelect.Items[0];

        var fetchDesc = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        DshTheme.Bind(fetchDesc, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var fetchBaseUrlInput = new ArcInput
        {
            Label = "Fetch Base URL",
            IsLabelVisible = false,
            Text = web.FetchBaseUrl ?? string.Empty,
            PlaceholderText = "留空使用默认端点（如 https://r.jina.ai/）",
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var fetchKeyInput = new ArcPasswordField
        {
            Label = "Fetch API Key",
            IsLabelVisible = false,
            PlaceholderText = web.HasFetchApiKey ? "已配置密钥（留空保持不变）" : "可选：输入 API Key",
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var clearFetchKey = false;
        var clearFetchKeyBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = "清除密钥",
            IsVisible = web.HasFetchApiKey,
        };
        clearFetchKeyBtn.Click += (_, _) =>
        {
            clearFetchKey = true;
            fetchKeyInput.Text = string.Empty;
            fetchKeyInput.PlaceholderText = "保存后将清除已存密钥";
            clearFetchKeyBtn.IsVisible = false;
        };

        var fetchCredPanel = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                MutedHelpLine("Base URL（可选）"),
                fetchBaseUrlInput,
                MutedHelpLine(web.HasFetchApiKey ? "API Key（已配置密钥）" : "API Key（可选）"),
                new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = 6,
                    Children = { fetchKeyInput, PlaceCol(clearFetchKeyBtn, 1) },
                },
            },
        };

        void SyncFetchVisibility()
        {
            var key = (fetchSelect.SelectedItem as SelectOption)?.Value as string ?? "http";
            fetchDesc.Text = key switch
            {
                "http" => "由本机直接发起 HTTP 请求抓取目标网页正文（默认，免密钥）。",
                "jina" => "通过 Jina Reader（r.jina.ai）将目标网页转换为干净的 Markdown，可选配 API Key 提升配额。",
                "custom" => "向自定义 Fetch API 端点发送 POST { url } 请求。",
                "disabled" => "会话中不再向模型暴露 web_fetch 工具。",
                _ => string.Empty,
            };
            fetchCredPanel.IsVisible = key is "jina" or "custom";
        }
        fetchSelect.SelectionChanged += (_, _) => SyncFetchVisibility();
        SyncFetchVisibility();

        var fetchSectionCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = new StackPanel
            {
                Spacing = 10,
                Children = { fetchSelect, fetchDesc, fetchCredPanel },
            },
        };
        DshTheme.Bind(fetchSectionCard, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(fetchSectionCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        var saveBtn = new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Content = "保存",
        };
        AutomationProperties.SetAutomationId(saveBtn, "BuiltInPluginSaveButton");
        saveBtn.Click += (_, _) =>
        {
            var sProv = (searchSelect.SelectedItem as SelectOption)?.Value as string ?? "auto";
            var fProv = (fetchSelect.SelectedItem as SelectOption)?.Value as string ?? "http";

            int? parsedCount = null;
            var rawCount = countInput.Value?.Trim();
            if (resetCountDraft || string.IsNullOrEmpty(rawCount))
            {
                resetCountDraft = true;
            }
            else if (!int.TryParse(rawCount, out var c) || c < 1 || c > 50)
            {
                countErr.Text = "请填 1–50 的整数；留空表示使用默认值。";
                countErr.IsVisible = true;
                return;
            }
            else
            {
                parsedCount = c;
            }

            var sBase = searchBaseUrlInput.Text?.Trim();
            var fBase = fetchBaseUrlInput.Text?.Trim();
            BuiltInPluginsUpdateRequested?.Invoke(new UpdateBuiltInPluginsConfigCommand
            {
                RequestId = string.Empty,
                WebSearch = new WebSearchPluginUpdate(
                    SearchProvider: sProv,
                    SearchCount: resetCountDraft ? null : parsedCount,
                    ResetSearchCount: resetCountDraft,
                    SearchBaseUrl: string.IsNullOrWhiteSpace(sBase) ? null : sBase,
                    ClearSearchBaseUrl: string.IsNullOrWhiteSpace(sBase),
                    SearchApiKey: string.IsNullOrWhiteSpace(searchKeyInput.Text) ? null : searchKeyInput.Text.Trim(),
                    ClearSearchApiKey: clearSearchKey,
                    FetchProvider: fProv,
                    FetchBaseUrl: string.IsNullOrWhiteSpace(fBase) ? null : fBase,
                    ClearFetchBaseUrl: string.IsNullOrWhiteSpace(fBase),
                    FetchApiKey: string.IsNullOrWhiteSpace(fetchKeyInput.Text) ? null : fetchKeyInput.Text.Trim(),
                    ClearFetchApiKey: clearFetchKey),
            });
        };

        _builtInPluginDetailHost.Children.Add(SectionSubheader("网页搜索提供方"));
        _builtInPluginDetailHost.Children.Add(searchSectionCard);
        _builtInPluginDetailHost.Children.Add(SectionSubheader("网页获取提供方"));
        _builtInPluginDetailHost.Children.Add(fetchSectionCard);
        _builtInPluginDetailHost.Children.Add(BuildDetailSaveFooter(saveBtn));
    }

    private void BuildAgentLoopPluginDetailPage()
    {
        var loop = _builtInPluginsConfig.AgentLoop;
        AddDetailHeader("Agent 循环", "控制 Agent 派发工具调用的方式。");

        var (card, input, err, badge, resetBtn) = BuildDshNumericFieldCard(
            label: "并行工具调用数",
            hint: "同一步内最多同时运行多少个可并行的调用",
            effectiveValue: loop.MaxParallelToolCalls,
            defaultValue: loop.DefaultMaxParallelToolCalls,
            isOverridden: loop.MaxParallelOverridden,
            automationId: "BuiltInAgentLoopMaxParallelInput");

        var resetDraft = false;
        resetBtn.Click += (_, _) =>
        {
            resetDraft = true;
            input.Value = loop.DefaultMaxParallelToolCalls.ToString();
            badge.IsVisible = false;
            resetBtn.IsVisible = false;
            err.IsVisible = false;
        };
        input.ValueCommitted += (_, _) => { resetDraft = false; err.IsVisible = false; };

        var saveBtn = new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Content = "保存",
        };
        AutomationProperties.SetAutomationId(saveBtn, "BuiltInPluginSaveButton");
        saveBtn.Click += (_, _) =>
        {
            int? parsed = null;
            var raw = input.Value?.Trim();
            if (resetDraft || string.IsNullOrEmpty(raw))
            {
                resetDraft = true;
            }
            else if (!int.TryParse(raw, out var val) || val < 1)
            {
                err.Text = "请填不小于 1 的整数；留空表示使用默认值。";
                err.IsVisible = true;
                return;
            }
            else
            {
                parsed = val;
            }

            BuiltInPluginsUpdateRequested?.Invoke(new UpdateBuiltInPluginsConfigCommand
            {
                RequestId = string.Empty,
                AgentLoop = new AgentLoopPluginUpdate(
                    MaxParallelToolCalls: resetDraft ? null : parsed,
                    ResetMaxParallelToolCalls: resetDraft),
            });
        };

        _builtInPluginDetailHost.Children.Add(card);
        _builtInPluginDetailHost.Children.Add(BuildDetailSaveFooter(saveBtn));
    }

    private void BuildShellPluginDetailPage()
    {
        var shell = _builtInPluginsConfig.Shell;
        AddDetailHeader("终端", "限制每条命令最多能跑多久、最多输出多少内容。");

        var (timeoutCard, timeoutInput, timeoutErr, timeoutBadge, timeoutReset) = BuildDshNumericFieldCard(
            label: "命令超时（毫秒）",
            hint: "单条命令允许运行多久，超时即终止",
            effectiveValue: shell.TimeoutMs,
            defaultValue: shell.DefaultTimeoutMs,
            isOverridden: shell.TimeoutMsOverridden,
            automationId: "BuiltInShellTimeoutInput",
            unit: "ms");

        var (outputCard, outputInput, outputErr, outputBadge, outputReset) = BuildDshNumericFieldCard(
            label: "单流输出上限（字节）",
            hint: "超出部分会转存到临时文件，而不是被丢弃",
            effectiveValue: shell.MaxOutputBytes,
            defaultValue: shell.DefaultMaxOutputBytes,
            isOverridden: shell.MaxOutputBytesOverridden,
            automationId: "BuiltInShellMaxOutputInput",
            unit: "B");

        var resetTimeout = false;
        var resetOutput = false;
        timeoutReset.Click += (_, _) =>
        {
            resetTimeout = true;
            timeoutInput.Value = shell.DefaultTimeoutMs.ToString();
            timeoutBadge.IsVisible = false;
            timeoutReset.IsVisible = false;
            timeoutErr.IsVisible = false;
        };
        outputReset.Click += (_, _) =>
        {
            resetOutput = true;
            outputInput.Value = shell.DefaultMaxOutputBytes.ToString();
            outputBadge.IsVisible = false;
            outputReset.IsVisible = false;
            outputErr.IsVisible = false;
        };
        timeoutInput.ValueCommitted += (_, _) => { resetTimeout = false; timeoutErr.IsVisible = false; };
        outputInput.ValueCommitted += (_, _) => { resetOutput = false; outputErr.IsVisible = false; };

        var saveBtn = new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Content = "保存",
        };
        AutomationProperties.SetAutomationId(saveBtn, "BuiltInPluginSaveButton");
        saveBtn.Click += (_, _) =>
        {
            var valid = true;
            int? parsedTimeout = null;
            var rawT = timeoutInput.Value?.Trim();
            if (resetTimeout || string.IsNullOrEmpty(rawT))
            {
                resetTimeout = true;
            }
            else if (!int.TryParse(rawT, out var t) || t < 1_000)
            {
                timeoutErr.Text = "请填不小于 1000 的整数；留空表示使用默认值。";
                timeoutErr.IsVisible = true;
                valid = false;
            }
            else
            {
                parsedTimeout = t;
            }

            int? parsedOut = null;
            var rawO = outputInput.Value?.Trim();
            if (resetOutput || string.IsNullOrEmpty(rawO))
            {
                resetOutput = true;
            }
            else if (!int.TryParse(rawO, out var o) || o < 1_024)
            {
                outputErr.Text = "请填不小于 1024 的整数；留空表示使用默认值。";
                outputErr.IsVisible = true;
                valid = false;
            }
            else
            {
                parsedOut = o;
            }

            if (!valid) return;

            BuiltInPluginsUpdateRequested?.Invoke(new UpdateBuiltInPluginsConfigCommand
            {
                RequestId = string.Empty,
                Shell = new ShellPluginUpdate(
                    TimeoutMs: resetTimeout ? null : parsedTimeout,
                    ResetTimeoutMs: resetTimeout,
                    MaxOutputBytes: resetOutput ? null : parsedOut,
                    ResetMaxOutputBytes: resetOutput),
            });
        };

        _builtInPluginDetailHost.Children.Add(timeoutCard);
        _builtInPluginDetailHost.Children.Add(outputCard);
        _builtInPluginDetailHost.Children.Add(BuildDetailSaveFooter(saveBtn));
    }

    private Control BuildDetailSaveFooter(ArcButton saveBtn)
    {
        if (_builtInPluginFeedback.Parent is Panel oldParent)
            oldParent.Children.Remove(_builtInPluginFeedback);

        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { saveBtn, _builtInPluginFeedback },
        };
    }

    private static TextBlock SectionSubheader(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 4, 0, 0),
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        return tb;
    }

    private static TextBlock MutedHelpLine(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        return tb;
    }

    private static T PlaceCol<T>(T control, int col) where T : Control
    {
        Grid.SetColumn(control, col);
        return control;
    }

    /// <summary>5. Agent 预设：对齐 dsh 设置 → Agent 预设（内置与自定义系统提示词预设管理）。</summary>
    private SettingsSection BuildAgentPresetsSection()
    {
        var nameInput = new ArcInput
        {
            Label = "预设名称",
            IsLabelVisible = false,
            PlaceholderText = "例如：架构师 / 文案润色",
            Size = ControlSize.Small,
        };
        var descInput = new ArcInput
        {
            Label = "简介",
            IsLabelVisible = false,
            PlaceholderText = "一句话说明这个预设的适用场景",
            Size = ControlSize.Small,
        };
        var promptInput = new ArcInput
        {
            Label = "系统提示词",
            IsLabelVisible = false,
            PlaceholderText = "输入附加系统提示词，激活后将自动注入每轮对话的 SystemPromptBuilder",
            Size = ControlSize.Small,
        };
        var addBtn = new ArcButton
        {
            Content = "新建预设",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        addBtn.Click += (_, _) =>
        {
            var n = nameInput.Text?.Trim();
            if (string.IsNullOrWhiteSpace(n)) return;
            var d = descInput.Text?.Trim() ?? string.Empty;
            var p = promptInput.Text?.Trim() ?? string.Empty;
            nameInput.Text = string.Empty;
            descInput.Text = string.Empty;
            promptInput.Text = string.Empty;
            AgentPresetSaveRequested?.Invoke(new AgentPresetInfo(
                Id: string.Empty,
                Name: n,
                Description: d,
                SystemPrompt: p));
        };

        var createForm = new StackPanel
        {
            Spacing = 8,
            Children = { nameInput, descInput, promptInput, addBtn },
        };

        SetAgentPresets([]);

        return new SettingsSection
        {
            Header = "Agent 预设",
            Description = "管理内置与自定义 Agent 角色预设，激活后自动注入系统提示词（保存于 ~/.dougong-desktop/agent-presets.json）。",
            Content = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    _agentPresetList,
                    new SettingsGroup
                    {
                        Header = "创建自定义预设",
                        Items =
                        {
                            createForm,
                        },
                    },
                },
            },
        };
    }

    public void SetAgentPresets(IReadOnlyList<AgentPresetInfo> presets)
    {
        _agentPresets = presets ?? [];
        _agentPresetList.Children.Clear();
        if (_agentPresets.Count == 0)
        {
            _agentPresetList.Children.Add(Body("等待引擎加载 Agent 预设清单…"));
            SyncInventoryPresetSelect();
            RebuildPluginInventory();
            return;
        }

        foreach (var preset in _agentPresets)
        {
            var nameBlock = new TextBlock
            {
                Text = preset.Name,
                FontSize = 13.5,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(nameBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { nameBlock },
            };
            if (!preset.IsBuiltIn)
                titleRow.Children.Add(MakePillTag("自定义"));
            if (preset.IsActive)
                titleRow.Children.Add(MakeStatusDot(isReady: true));

            var descBlock = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(preset.Description) ? "无描述" : preset.Description,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(descBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };

            if (preset.IsActive)
            {
                var activeLabel = Body("当前生效");
                DshTheme.Bind(activeLabel, TextBlock.ForegroundProperty, () => DshTheme.Success);
                actions.Children.Add(activeLabel);
            }
            else
            {
                var useBtn = new ArcButton
                {
                    Content = "启用",
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                };
                var id = preset.Id;
                useBtn.Click += (_, _) => AgentPresetActivateRequested?.Invoke(id);
                actions.Children.Add(useBtn);
            }

            if (!preset.IsBuiltIn)
            {
                var delBtn = new ArcButton
                {
                    Content = "删除",
                    Variant = ButtonVariant.Ghost,
                    Size = ControlSize.Small,
                };
                var id = preset.Id;
                delBtn.Click += (_, _) => AgentPresetDeleteRequested?.Invoke(id);
                actions.Children.Add(delBtn);
            }

            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 10,
            };
            row.Children.Add(new StackPanel { Spacing = 3, Children = { titleRow, descBlock } });
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);

            var card = new Border
            {
                Padding = new Thickness(14, 10),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Child = row,
            };
            DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.PageBackground);
            DshTheme.Bind(card, Border.BorderBrushProperty, () =>
                preset.IsActive ? DshTheme.Accent : DshTheme.BorderL3);
            _agentPresetList.Children.Add(card);
        }

        SyncInventoryPresetSelect();
        RebuildPluginInventory();
    }

    // ── DSH 对齐：内置插件列表（Plugin Inventory：会话插件 + 全局插件）──

    private sealed record PluginInventoryEntry(
        string RowKey,
        string EntryId,
        string ModuleName,
        string Title,
        string Description,
        string SourceLabel,
        bool Enabled,
        bool Failed,
        string ConfigStateText,
        string RuntimeStateText,
        string? DetailNote = null,
        string? BuiltInConfigId = null,
        bool OpenPluginsManager = false);

    private IReadOnlyList<AgentPresetInfo> ResolveInventoryPresets()
    {
        if (_agentPresets.Count > 0)
            return _agentPresets;

        return
        [
            new AgentPresetInfo(
                Id: "default",
                Name: "默认助手",
                Description: "通用开发与对话 Agent 预设。",
                SystemPrompt: string.Empty,
                IsBuiltIn: true,
                IsActive: true),
        ];
    }

    private AgentPresetInfo ResolveSelectedInventoryPreset(IReadOnlyList<AgentPresetInfo> presets)
    {
        if (!string.IsNullOrWhiteSpace(_selectedInventoryPresetId))
        {
            var matched = presets.FirstOrDefault(p =>
                string.Equals(p.Id, _selectedInventoryPresetId, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
                return matched;
        }

        return presets.FirstOrDefault(p => p.IsActive) ?? presets[0];
    }

    private void SyncInventoryPresetSelect()
    {
        var presets = ResolveInventoryPresets();
        var selected = ResolveSelectedInventoryPreset(presets);
        _selectedInventoryPresetId = selected.Id;

        _updatingInventoryPresetSelect = true;
        try
        {
            _inventoryPresetSelect.Items.Clear();
            SelectOption? toSelect = null;
            foreach (var preset in presets)
            {
                var label = preset.IsActive ? $"{preset.Name}（默认）" : preset.Name;
                var opt = new SelectOption { Value = preset.Id, Label = label };
                _inventoryPresetSelect.Items.Add(opt);
                if (string.Equals(preset.Id, selected.Id, StringComparison.OrdinalIgnoreCase))
                    toSelect = opt;
            }

            if (toSelect is not null)
                _inventoryPresetSelect.SelectedItem = toSelect;
            else if (_inventoryPresetSelect.Items.Count > 0)
                _inventoryPresetSelect.SelectedIndex = 0;
        }
        finally
        {
            _updatingInventoryPresetSelect = false;
        }
    }

    private bool IsExperimentalEnabledForInventory(string id, bool defaultEnabled = false) =>
        _experimentalStates.TryGetValue(id, out var on) ? on : defaultEnabled;

    private List<PluginInventoryEntry> BuildSessionPluginEntries(AgentPresetInfo preset)
    {
        var cfg = _builtInPluginsConfig;
        var effectiveSubDepth = preset.SubagentMaxDepth ?? cfg.Subagent.MaxDepth;
        var effectiveSubActive = preset.SubagentMaxConcurrency ?? cfg.Subagent.MaxActive;
        var subEnabled = effectiveSubDepth > 0;
        var subNote = subEnabled
            ? $"递归深度 {effectiveSubDepth} · 最大并发 {effectiveSubActive}" +
              (string.IsNullOrWhiteSpace(cfg.Subagent.DefaultModel) ? "" : $" · 默认模型 {cfg.Subagent.DefaultModel}")
            : "最大递归深度为 0（已在内置插件配置或预设中禁用）";

        var webSearchOn = !string.Equals(cfg.WebSearch.SearchProvider, "disabled", StringComparison.OrdinalIgnoreCase);
        var webFetchOn = !string.Equals(cfg.WebSearch.FetchProvider, "disabled", StringComparison.OrdinalIgnoreCase);
        var webEnabled = webSearchOn || webFetchOn;
        var webSearchLabel = WebSearchProviderOptions.FirstOrDefault(o => o.Key == cfg.WebSearch.SearchProvider).Label ?? cfg.WebSearch.SearchProvider;
        var webFetchLabel = WebFetchProviderOptions.FirstOrDefault(o => o.Key == cfg.WebSearch.FetchProvider).Label ?? cfg.WebSearch.FetchProvider;
        var webNote = $"搜索：{ShortProviderLabel(webSearchLabel)} · 获取：{ShortProviderLabel(webFetchLabel)}";

        var loopNote = $"单轮最大并行工具调用 {cfg.AgentLoop.MaxParallelToolCalls}";
        var shellNote = $"单条超时 {cfg.Shell.TimeoutMs} ms · 输出上限 {cfg.Shell.MaxOutputBytes} B";
        var source = preset.IsActive ? $"{preset.Name}（默认）" : preset.Name;
        var isWindows = OperatingSystem.IsWindows();

        // 完整对齐 DSH standard.patch.yml 29 项核心会话插件 + agent-loop + tool-working-directory
        // 每一项均在 DougongDesktop.Framework / AgentHost / App 中具备真实可运行的实现。
        var rows = new List<PluginInventoryEntry>
        {
            new(
                RowKey: $"preset:{preset.Id}:persona",
                EntryId: "persona",
                ModuleName: "@dougong/dsh-persona",
                Title: "智能体角色设定",
                Description: "为当前智能体提供组合中定义的角色与行为说明。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中",
                DetailNote: string.IsNullOrWhiteSpace(preset.Description) ? null : preset.Description),
            new(
                RowKey: $"preset:{preset.Id}:agent-instructions",
                EntryId: "agent-instructions",
                ModuleName: "@dougong/dsh-agent-instructions",
                Title: "工作区指令加载",
                Description: "读取 AGENTS.md、CLAUDE.md 等文件，为 AI 提供工作区规则。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:time-context",
                EntryId: "time-context",
                ModuleName: "@dougong/dsh-time-context",
                Title: "时间感知",
                Description: "每一步把当前本地时间、系统时区和距上一条消息的时长告诉模型。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:dsh-agent-loop",
                EntryId: "agent-loop",
                ModuleName: "@dougong/dsh-agent-loop",
                Title: "Agent 循环",
                Description: "编排模型推理、工具调用并发闸门与多步执行闭环。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中",
                DetailNote: loopNote,
                BuiltInConfigId: BuiltInPluginIds.AgentLoop),
            new(
                RowKey: $"preset:{preset.Id}:dsh-tool-bash",
                EntryId: "tool-bash",
                ModuleName: "@dougong/dsh-tool-bash",
                Title: "Bash 命令工具",
                Description: "让 AI 在工作区执行 Bash 命令，并按配置限制超时、输出截断与权限审批。",
                SourceLabel: source,
                Enabled: !isWindows,
                Failed: false,
                ConfigStateText: !isWindows ? "已启用" : "已停用",
                RuntimeStateText: !isWindows ? "运行中" : "未运行",
                DetailNote: !isWindows ? shellNote : "Windows 平台下自动禁用，由 PowerShell 命令工具接管",
                BuiltInConfigId: BuiltInPluginIds.Shell),
            new(
                RowKey: $"preset:{preset.Id}:dsh-tool-pwsh",
                EntryId: "tool-pwsh",
                ModuleName: "@dougong/dsh-tool-pwsh",
                Title: "PowerShell 命令工具",
                Description: "让 AI 在 Windows 环境下执行 PowerShell 命令。",
                SourceLabel: source,
                Enabled: isWindows,
                Failed: false,
                ConfigStateText: isWindows ? "已启用" : "已停用",
                RuntimeStateText: isWindows ? "运行中" : "未运行",
                DetailNote: isWindows ? shellNote : "非 Windows 平台下自动停用，由 Bash 命令工具接管",
                BuiltInConfigId: BuiltInPluginIds.Shell),
            new(
                RowKey: $"preset:{preset.Id}:dsh-tool-fs",
                EntryId: "tool-fs",
                ModuleName: "@dougong/dsh-tool-fs",
                Title: "文件读写工具",
                Description: "让 AI 读取、创建、精确编辑和列举工作区文件。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:dsh-tool-fs-search",
                EntryId: "tool-fs-search",
                ModuleName: "@dougong/dsh-tool-fs-search",
                Title: "文件搜索工具",
                Description: "让 AI 按文件名通配符（Glob）或正则文本内容（Grep）搜索本地文件。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:dsh-tool-working-directory",
                EntryId: "tool-working-directory",
                ModuleName: "@dougong/dsh-tool-working-directory",
                Title: "工作目录工具",
                Description: "查询当前会话工作目录路径、目录概览与 Git 分支信息。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:dsh-tool-jobs",
                EntryId: "tool-jobs",
                ModuleName: "@dougong/dsh-tool-jobs",
                Title: "后台任务工具",
                Description: "让 AI 启动后台命令、查看任务列表、流式读取输出或停止任务。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:dsh-tool-schedule",
                EntryId: "tool-schedule",
                ModuleName: "@dougong/dsh-tool-schedule",
                Title: "任务调度工具",
                Description: "提供自动化定时任务的创建、查看、修改、启停和删除工具。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:skill-filesystem",
                EntryId: "skill-filesystem",
                ModuleName: "@dougong/dsh-skill-filesystem",
                Title: "本地技能加载",
                Description: "从工作区 .dougong/skills、.agents/skills 及用户目录发现与读取技能。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:dsh-tool-skill",
                EntryId: "tool-skill",
                ModuleName: "@dougong/dsh-tool-skill",
                Title: "技能加载工具",
                Description: "让 AI 按需加载本地与第三方插件注入的技能说明。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:command-goal",
                EntryId: "command-goal",
                ModuleName: "@dougong/dsh-command-goal",
                Title: "目标管理命令",
                Description: "通过 /goal 斜杠命令设置和管理当前会话目标。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:tool-goal",
                EntryId: "tool-goal",
                ModuleName: "@dougong/dsh-tool-goal",
                Title: "目标管理工具",
                Description: "让 AI 创建、查看和更新当前会话目标。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:plan-mode",
                EntryId: "plan-mode",
                ModuleName: "@dougong/dsh-plan-mode",
                Title: "计划模式",
                Description: "通过 /plan 与 enter_plan_mode / exit_plan_mode 先制定方案，审阅后再执行。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:compaction-basic",
                EntryId: "compaction-basic",
                ModuleName: "@dougong/dsh-compaction-basic",
                Title: "上下文压缩",
                Description: "在上下文接近模型窗口阈值时，自动使用模型总结历史内容。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:command-compact",
                EntryId: "command-compact",
                ModuleName: "@dougong/dsh-command-compact",
                Title: "上下文压缩命令",
                Description: "通过 /compact 命令查看上下文占用与压缩状态。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:tool-result-pruner",
                EntryId: "tool-result-pruner",
                ModuleName: "@dougong/dsh-compaction-tool-result-pruner",
                Title: "工具结果精简",
                Description: "在单次工具输出过长时精简中间段落并保留首尾内容，保护上下文窗口。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:dsh-tool-subagent-control",
                EntryId: "tool-subagent-control",
                ModuleName: "@dougong/dsh-tool-subagent-control",
                Title: "子智能体控制工具",
                Description: "让 AI 查询活跃子智能体状态或中断正在运行的子智能体。",
                SourceLabel: source,
                Enabled: subEnabled,
                Failed: false,
                ConfigStateText: subEnabled ? "已启用" : "已停用",
                RuntimeStateText: subEnabled ? "运行中" : "未运行",
                DetailNote: subNote,
                BuiltInConfigId: BuiltInPluginIds.Subagent),
            new(
                RowKey: $"preset:{preset.Id}:dsh-tool-subagent",
                EntryId: "tool-subagent",
                ModuleName: "@dougong/dsh-tool-subagent",
                Title: "子智能体委派工具",
                Description: "让 AI 将任务委派给子智能体并行执行并获取运行结果。",
                SourceLabel: source,
                Enabled: subEnabled,
                Failed: false,
                ConfigStateText: subEnabled ? "已启用" : "已停用",
                RuntimeStateText: subEnabled ? "运行中" : "未运行",
                DetailNote: subNote,
                BuiltInConfigId: BuiltInPluginIds.Subagent),
            new(
                RowKey: $"preset:{preset.Id}:workflow-ptc",
                EntryId: "workflow-ptc",
                ModuleName: "@dougong/dsh-workflow-ptc",
                Title: "工作流执行引擎",
                Description: "使用受控 Node.js 运行时隔离执行工作流编排脚本并限制超时。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:tool-workflow",
                EntryId: "tool-workflow",
                ModuleName: "@dougong/dsh-tool-workflow",
                Title: "工作流工具",
                Description: "让 AI 编写并运行 JavaScript 编排脚本，批量处理工作区任务。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:tool-ask-user",
                EntryId: "tool-ask-user",
                ModuleName: "@dougong/dsh-tool-ask-user",
                Title: "向用户提问工具",
                Description: "让 AI 在需要补充信息或确认选项时以结构化卡片向用户提问。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:dsh-tool-todo",
                EntryId: "tool-todo",
                ModuleName: "@dougong/dsh-tool-todo",
                Title: "待办清单工具",
                Description: "让 AI 创建和实时更新任务待办清单与进度状态。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:dsh-tool-web",
                EntryId: "tool-web",
                ModuleName: "@dougong/dsh-tool-web",
                Title: "网页搜索与读取工具",
                Description: "让 AI 搜索网页并抓取页面正文内容。",
                SourceLabel: source,
                Enabled: webEnabled,
                Failed: false,
                ConfigStateText: webEnabled ? "已启用" : "已停用",
                RuntimeStateText: webEnabled ? "运行中" : "未运行",
                DetailNote: webNote,
                BuiltInConfigId: BuiltInPluginIds.WebSearch),
            new(
                RowKey: $"preset:{preset.Id}:present",
                EntryId: "present",
                ModuleName: "@dougong/dsh-tool-present",
                Title: "文件交付工具",
                Description: "让 AI 将工作区文件明确标记为本轮交付内容并校验元数据。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:tool-office",
                EntryId: "tool-office",
                ModuleName: "@dougong/dsh-tool-office",
                Title: "Office 工具",
                Description: "原生解析 .docx / .xlsx / .pptx 文本、表格与幻灯片并支持格式转换。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:tool-plugin-manager",
                EntryId: "tool-plugin-manager",
                ModuleName: "@dougong/dsh-plugin-manager/tools",
                Title: "插件管理工具",
                Description: "在审批保护下让 AI 查询、预检、启停、安装和卸载 DSH 插件包。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:tool-plugin-market",
                EntryId: "tool-plugin-market",
                ModuleName: "@dougong/dsh-plugin-market/tools",
                Title: "插件索引工具",
                Description: "让 AI 查询已配置的插件市场索引、搜索可用插件及读取详情。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中"),
            new(
                RowKey: $"preset:{preset.Id}:dsh-user-approval",
                EntryId: "user-approval",
                ModuleName: "@dougong/dsh-user-approval",
                Title: "用户审批服务",
                Description: "依据会话权限档位拦截高风险工具操作并请求用户确认。",
                SourceLabel: source,
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中",
                DetailNote: string.IsNullOrWhiteSpace(preset.PermissionKey) ? null : $"预设权限档位：{preset.PermissionKey}"),
        };

        // 条件启用的会话工具插件（实时联动「插件 → 实验性插件」开关）
        var conditionalSessionPlugins = new (string ExpId, string EntryId, string ModuleName, string Title, string Desc)[]
        {
            (PluginsView.ExperimentalIds.PersistentTerminal, "tool-bash-persistent", "@dougong/dsh-tool-bash-persistent", "持久终端工具", "为智能体提供可跨步骤保持运行的交互式终端会话。"),
            (PluginsView.ExperimentalIds.Timeline, "tool-timeline", "@dougong/dsh-tool-timeline", "时间线任务树", "以可追踪的任务树与实时进度条替代传统待办工具。"),
            (PluginsView.ExperimentalIds.SessionSearch, "tool-session-query", "@dougong/dsh-tool-session-query", "历史会话搜索", "允许智能体检索同一工作区的历史对话记录。"),
            (PluginsView.ExperimentalIds.ForgeWorktree, "tool-forge-worktree", "@dougong/dsh-tool-forge-worktree", "变更请求与工作树工具", "跟踪 GitHub PR / GitLab MR 与独立 Git 工作树。"),
            (PluginsView.ExperimentalIds.InspectorProfile, "tool-session-diagnostics", "@dougong/dsh-tool-session-diagnostics", "会话数据诊断工具", "检查当前会话模型、上下文窗口、工具清单与持久化记录。"),
            (PluginsView.ExperimentalIds.SubagentCodex, "tool-subagent-codex", "@dougong/dsh-subagent-codex", "Codex 子智能体工具", "通过本机 Codex CLI 委派独立编码或审查任务。"),
            (PluginsView.ExperimentalIds.SubagentClaudeCode, "tool-subagent-claude-code", "@dougong/dsh-subagent-claude-code", "Claude Code 子智能体工具", "通过本机 Claude Code CLI 委派独立编码或审查任务。"),
            (PluginsView.ExperimentalIds.RalphLoop, "tool-ralph", "@dougong/dsh-tool-ralph", "Ralph 循环", "多轮自动派生新智能体持续推进长程目标。"),
            (PluginsView.ExperimentalIds.ComputerUse, "tool-cua", "@dougong/dsh-cua-bundle", "自动电脑操作", "允许智能体直接观察并操作本机桌面应用程序。"),
        };

        foreach (var (expId, entryId, moduleName, title, desc) in conditionalSessionPlugins)
        {
            var on = IsExperimentalEnabledForInventory(expId);
            rows.Add(new PluginInventoryEntry(
                RowKey: $"preset:{preset.Id}:{entryId}",
                EntryId: entryId,
                ModuleName: moduleName,
                Title: title,
                Description: desc,
                SourceLabel: $"{source} · 实验性插件",
                Enabled: on,
                Failed: false,
                ConfigStateText: on ? "已启用" : "已停用",
                RuntimeStateText: on ? "运行中" : "未运行",
                DetailNote: on ? "已在「插件 → 实验性插件」开启" : "可在「插件 → 实验性插件」中开启",
                OpenPluginsManager: true));
        }

        // 已启用的 MCP 服务会作为会话工具注入
        var activeMcp = _mcpServers.Where(s => s.Enabled).ToArray();
        if (_mcpServers.Count > 0)
        {
            var mcpOn = activeMcp.Length > 0;
            rows.Add(new PluginInventoryEntry(
                RowKey: $"preset:{preset.Id}:mcp-tools",
                EntryId: "tool-mcp",
                ModuleName: "@dougong/dsh-mcp-client",
                Title: "MCP 工具桥接",
                Description: "将已启用的外部 MCP 服务工具注入当前会话。",
                SourceLabel: source,
                Enabled: mcpOn,
                Failed: false,
                ConfigStateText: mcpOn ? "已启用" : "已停用",
                RuntimeStateText: mcpOn ? "运行中" : "未运行",
                DetailNote: $"已配置 {_mcpServers.Count} 个服务，当前启用 {activeMcp.Length} 个"));
        }

        // 第三方 DSH 组合包注入的会话工具/技能/投影
        foreach (var bundle in _dshBundles.Where(b => b.ToolCount > 0 || b.SkillCount > 0 || b.ProjectionCount > 0))
        {
            var failed = bundle.Enabled && (string.Equals(bundle.Status, "error", StringComparison.OrdinalIgnoreCase)
                || string.Equals(bundle.Status, "missing-service", StringComparison.OrdinalIgnoreCase));
            var active = bundle.Enabled && string.Equals(bundle.Status, "active", StringComparison.OrdinalIgnoreCase);
            var parts = new List<string>();
            if (bundle.ToolCount > 0) parts.Add($"工具 {bundle.ToolCount}");
            if (bundle.SkillCount > 0) parts.Add($"技能 {bundle.SkillCount}");
            if (bundle.ProjectionCount > 0) parts.Add($"投影 {bundle.ProjectionCount}");
            rows.Add(new PluginInventoryEntry(
                RowKey: $"preset:{preset.Id}:bundle:{bundle.Name}",
                EntryId: bundle.Name,
                ModuleName: string.IsNullOrWhiteSpace(bundle.Version) ? bundle.Name : $"{bundle.Name}@{bundle.Version}",
                Title: string.IsNullOrWhiteSpace(bundle.Title) ? bundle.Name : bundle.Title,
                Description: string.IsNullOrWhiteSpace(bundle.Description)
                    ? "由第三方 DSH 扩展包向会话注入的能力。"
                    : bundle.Description,
                SourceLabel: "已安装插件（DSH 扩展包）",
                Enabled: bundle.Enabled,
                Failed: failed,
                ConfigStateText: failed ? "启动失败" : (bundle.Enabled ? "已启用" : "已停用"),
                RuntimeStateText: failed ? "启动失败" : (active ? "运行中" : "未运行"),
                DetailNote: failed
                    ? (bundle.Error ?? "Sidecar 加载失败")
                    : string.Join(" · ", parts),
                OpenPluginsManager: true));
        }

        return rows;
    }

    private List<PluginInventoryEntry> BuildGlobalPluginEntries()
    {
        var entries = new List<PluginInventoryEntry>();

        // 1. 已安装的第三方 DSH 扩展包（实时关联「插件 → 已安装插件」）
        foreach (var bundle in _dshBundles)
        {
            var failed = bundle.Enabled && (string.Equals(bundle.Status, "error", StringComparison.OrdinalIgnoreCase)
                || string.Equals(bundle.Status, "missing-service", StringComparison.OrdinalIgnoreCase));
            var active = bundle.Enabled && string.Equals(bundle.Status, "active", StringComparison.OrdinalIgnoreCase);
            var stats = new List<string>();
            if (!string.IsNullOrWhiteSpace(bundle.Version)) stats.Add($"v{bundle.Version}");
            if (bundle.ToolCount > 0) stats.Add($"工具 {bundle.ToolCount}");
            if (bundle.SkillCount > 0) stats.Add($"技能 {bundle.SkillCount}");
            if (bundle.ProjectionCount > 0) stats.Add($"投影 {bundle.ProjectionCount}");
            if (bundle.RouteCount > 0) stats.Add($"接口 {bundle.RouteCount}");
            if (bundle.HasClientBundle) stats.Add("含 Web 扩展视图");

            entries.Add(new PluginInventoryEntry(
                RowKey: $"global:dsh:{bundle.Name}",
                EntryId: bundle.Name,
                ModuleName: string.IsNullOrWhiteSpace(bundle.Version) ? bundle.Name : $"{bundle.Name}@{bundle.Version}",
                Title: string.IsNullOrWhiteSpace(bundle.Title) ? bundle.Name : bundle.Title,
                Description: string.IsNullOrWhiteSpace(bundle.Description)
                    ? "用户安装的第三方 DSH 扩展包。"
                    : bundle.Description,
                SourceLabel: "已安装插件 · 第三方",
                Enabled: bundle.Enabled,
                Failed: failed,
                ConfigStateText: failed ? "启动失败" : (bundle.Enabled ? "已启用" : "已停用"),
                RuntimeStateText: failed ? "启动失败" : (active ? "运行中" : "未运行"),
                DetailNote: failed
                    ? (bundle.Error ?? "Sidecar 加载失败")
                    : (stats.Count > 0 ? string.Join(" · ", stats) : null),
                OpenPluginsManager: true));
        }

        // 2. 已安装的第三方原生 UI 插件（严格过滤掉桌面端内部壳模块 builtin.*）
        foreach (var ext in _loadedUiExtensions.Where(p => p.Origin == SlotOccupantOrigin.Installed))
        {
            var slotText = $"槽位 {ext.Extension.SlotKey}" +
                           (string.IsNullOrWhiteSpace(ext.Extension.SlotKeyValue) ? "" : $" / {ext.Extension.SlotKeyValue}");
            entries.Add(new PluginInventoryEntry(
                RowKey: $"global:native:{ext.Extension.Id}",
                EntryId: ext.Extension.Id,
                ModuleName: $"{ext.Extension.Id} ({Path.GetFileName(ext.AssemblyFile)})",
                Title: string.IsNullOrWhiteSpace(ext.Extension.DisplayName) ? ext.Extension.Id : ext.Extension.DisplayName,
                Description: $"第三方原生 UI 插件 · {slotText}",
                SourceLabel: "已安装插件 · 第三方",
                Enabled: true,
                Failed: false,
                ConfigStateText: "已启用",
                RuntimeStateText: "运行中",
                DetailNote: $"{slotText} · 程序集 {Path.GetFileName(ext.AssemblyFile)}",
                OpenPluginsManager: true));
        }

        // 3. 实验性插件（全量 19 项，实时关联「插件 → 实验性插件」开关）
        foreach (var exp in PluginsView.ExperimentalCatalog)
        {
            var on = IsExperimentalEnabledForInventory(exp.Id, exp.DefaultEnabled);
            entries.Add(new PluginInventoryEntry(
                RowKey: $"global:exp:{exp.Id}",
                EntryId: $"exp-{exp.Id}",
                ModuleName: $"@dougong/dsh-experimental-{exp.Id}",
                Title: exp.Title,
                Description: exp.Description,
                SourceLabel: "实验性插件",
                Enabled: on,
                Failed: false,
                ConfigStateText: on ? "已启用" : "已停用",
                RuntimeStateText: on ? "运行中" : "未运行",
                DetailNote: on ? "已在「插件 → 实验性插件」中开启" : "默认关闭，可在「插件 → 实验性插件」开启",
                OpenPluginsManager: true));
        }

        // 4. 系统内置全局能力插件（全面对齐 DSH dsh-base + dsh-web-app 真实运行的核心与 UI 能力服务）
        var activeMcpCount = _mcpServers.Count(s => s.Enabled);
        var isWindows = OperatingSystem.IsWindows();
        var coreGlobals = new (string Id, string Module, string Title, string Desc, bool Enabled, string? Note)[]
        {
            // 内核与模型运行时
            ("llm", "@dougong/dsh-llm", "模型调用服务", "支持 OpenAI / Anthropic 协议的流式推理与工具调用通道。", true, null),
            ("llm-retry", "@dougong/dsh-llm-retry", "模型请求重试", "按提供商配置的重试策略处理限流与瞬时网络波动。", true, null),
            ("agent-default-model", "@dougong/dsh-agent-default-model", "默认模型与能力表", "管理默认模型路由及 660+ 模型上下文窗口与输出能力表。", true, null),
            ("credentials", "@dougong/dsh-credentials-local", "本地凭据存储", "以 0600 权限本地持久化 API Key 且永不在界面回显明文。", true, null),
            ("session", "@dougong/dsh-session", "会话记录服务", "管理多会话生命周期、状态恢复与回合事件流。", true, null),
            ("session-persistence-jsonl", "@dougong/dsh-session-persistence-jsonl", "会话日志持久保存", "以 JSONL 格式持久化会话事件并支持重启无损恢复。", true, null),
            ("session-projection", "@dougong/dsh-session-projection", "会话状态汇总", "向轨迹、编队与第三方 DSH 插件提供实时会话投影。", true, null),
            ("session-title", "@dougong/dsh-session-title", "会话标题服务", "根据首条或历史消息自动生成并维护会话标题。", true, null),
            ("attachment-local", "@dougong/dsh-attachment-local", "本地附件存储", "管理对话中拖放与上传的图片、代码和文档附件。", true, null),
            ("storage-json", "@dougong/dsh-storage-json", "JSON 文件存储", "以原子写入持久化应用配置、预设、记忆与任务状态。", true, null),
            ("token-meter", "@dougong/dsh-token-meter", "Token 计量", "实时估算上下文占用、缓存命中与单轮输入/输出用量。", true, null),
            ("spill-local", "@dougong/dsh-spill-local", "本地长结果存储", "将超长工具输出自动落盘溢出文件，避免丢失完整内容。", true, null),
            // 执行环境、审批与多智能体
            ("working-directory", "@dougong/dsh-working-directory", "会话工作目录", "维护当前会话工作区边界与路径逃逸防护（WorkspacePathGuard）。", true, null),
            ("workspace-changes", "@dougong/dsh-workspace-changes", "工作区变更记录", "追踪工作区文件增删改与行级 Diff 预览。", true, null),
            ("bash-sandbox", "@dougong/dsh-bash-sandbox", "Bash 沙箱执行", "在工作区受控环境下执行 Shell 命令并强制超时与截断。", !isWindows, null),
            ("pwsh-sandbox", "@dougong/dsh-pwsh-sandbox", "PowerShell 沙箱执行", "在 Windows 环境下受控执行 PowerShell 命令。", isWindows, null),
            ("approval", "@dougong/dsh-user-approval", "用户审批服务", "高风险工具操作前置审批与拒批阻断保护。", true, null),
            ("permission", "@dougong/dsh-permission-presets", "权限模式服务", "管理交互审批、自动放行、只读等会话权限档位。", true, null),
            ("jobs", "@dougong/dsh-jobs-local", "本地后台任务", "托管长耗时后台命令进程、流式日志与手动终止。", true, null),
            ("schedule", "@dougong/dsh-schedule", "自动化任务调度", "按定时周期自动执行任务并保留最近运行记录。", true, null),
            ("goal", "@dougong/dsh-goal", "会话目标服务", "在会话输入框上方维护当前阶段目标与完成态。", true, null),
            ("skill", "@dougong/dsh-skill", "技能注册服务", "统一聚合本地与第三方插件技能并投影为 /skill 斜杠命令。", true, null),
            ("commands", "@dougong/dsh-commands", "用户命令服务", "提供 /new、/model、/permission、/goal、/plan、/compact 等斜杠命令。", true, null),
            ("user-questions", "@dougong/dsh-user-questions", "用户提问服务", "托管智能体向用户发起的多选/表单提问与草稿恢复。", true, null),
            ("subagent", "@dougong/dsh-subagent", "子智能体服务", "管理子智能体派发、递归深度限制与最大并行槽位。", true, null),
            ("agent-team", "@dougong/dsh-agent-team", "多 Agent 编队", "展示主控与子智能体协作拓扑、任务板与回报事件流。", true, null),
            ("web", "@dougong/dsh-web", "网页访问服务", "托管 DuckDuckGo / Tavily / Brave 搜索与 HTTP / Jina 网页抓取。", true, null),
            ("office-kit", "@dougong/dsh-office-kit", "Office 套件", "提供 .docx / .xlsx / .pptx 原生解析与本机文档格式转换能力。", true, null),
            ("memory", "@dougong/dsh-memory", "长期记忆与项目决策", "跨会话持久化用户偏好、项目架构决策与任务交接上下文。", true, null),
            ("mcp-manager", "@dougong/dsh-mcp-manager", "MCP 服务桥接", "连接本地 stdio 与远程 SSE Model Context Protocol 服务。", true,
                _mcpServers.Count == 0 ? "尚未配置外部服务" : $"共 {_mcpServers.Count} 个服务，启用 {activeMcpCount} 个"),
            // 插件生态与 Sidecar 运行时
            ("plugin-manager", "@dougong/dsh-plugin-manager", "插件管理服务", "管理官方内置插件配置、实验性开关与 DSH 组合包安装/启停。", true,
                $"已装第三方 DSH 扩展 {_dshBundles.Count} 个"),
            ("plugin-market", "@dougong/dsh-plugin-market", "插件市场索引服务", "拉取并检索官方与自定义 DSH 插件索引目录。", true, null),
            ("dsh-sidecar", "@dougong/dsh-cordis-sidecar", "Cordis Sidecar 运行时", "在独立 Node 进程中托管第三方 DSH 插件后端服务、投影与路由。", true, null),
            ("cordis-client-runner", "@dougong/dsh-cordis-client-runner", "插件 Web 视图运行器", "通过本地环回网关与原生 WebView 渲染第三方插件 React 界面。", true, null),
            ("agent-preset-registry", "@dougong/dsh-agent-preset-registry", "Agent 预设管理", "管理内置与自定义 Agent 预设及其按会话装配策略。", true,
                $"当前预设 {_agentPresets.Count} 个"),
            // 桌面界面能力模块（对应 DSH ui-*）
            ("ui-conversation", "@dougong/dsh-client-ui-conversation", "会话界面框架", "承载对话消息流、顶部视图标签栏与扩展视图挂载。", true, null),
            ("ui-trajectory", "@dougong/dsh-client-ui-trajectory", "运行轨迹", "以三泳道时间线与事件账本可视化每轮思考、工具与耗时。", true, null),
            ("ui-deliverables", "@dougong/dsh-client-ui-deliverables", "文件变更与交付展示", "以变更卡片与差异视图展示本轮修改和交付文件。", true, null),
            ("ui-sidebar-files", "@dougong/dsh-client-ui-sidebar-files", "文件浏览面板", "在右侧工作面板提供工作区目录树与代码/Markdown 预览。", true, null),
            ("ui-sidebar-terminal", "@dougong/dsh-client-ui-sidebar-terminal", "终端面板", "在右侧工作面板提供真实 PTY 交互式终端。", true, null),
            ("ui-sidebar-browser", "@dougong/dsh-client-ui-sidebar-browser", "浏览器面板", "在右侧工作面板内嵌受控网页预览与导航栏。", true, null),
            ("ui-schedule", "@dougong/dsh-client-ui-schedule", "自动化任务界面", "左侧导航直达定时任务列表、新建编辑与运行历史。", true, null),
            ("ui-plugin-manager", "@dougong/dsh-client-ui-plugin-manager", "插件管理界面", "统一承载内置插件配置、实验性开关、市场发现与添加插件弹窗。", true, null),
            ("ui-settings", "@dougong/dsh-client-ui-settings", "设置界面框架", "居中模态设置中心，承载通用、模型、权限、内置插件与 Agent 预设。", true, null),
            ("ui-theme", "@dougong/dsh-client-ui-theme", "界面主题与快捷键", "跟随系统/浅色/深色主题切换、工作详情档位与命令面板快捷键。", true, null),
            ("entry-customization", "@dougong/dsh-client-ui-entry-customization", "界面自定义", "通过标签栏更多菜单自由固定或收起会话视图入口。", true, null),
        };

        foreach (var (id, module, title, desc, enabled, note) in coreGlobals)
        {
            entries.Add(new PluginInventoryEntry(
                RowKey: $"global:core:{id}",
                EntryId: id,
                ModuleName: module,
                Title: title,
                Description: desc,
                SourceLabel: "系统内置",
                Enabled: enabled,
                Failed: false,
                ConfigStateText: enabled ? "已启用" : "已停用",
                RuntimeStateText: enabled ? "运行中" : "未运行",
                DetailNote: note));
        }

        // 对齐 DSH：异常/失败项排在最前，其次为已启用的第三方扩展
        return entries
            .OrderByDescending(e => e.Failed)
            .ThenByDescending(e => e.SourceLabel.Contains("第三方", StringComparison.Ordinal) && e.Enabled)
            .ToList();
    }

    private static bool MatchesInventoryQuery(PluginInventoryEntry entry, string normalizedQuery)
    {
        if (string.IsNullOrEmpty(normalizedQuery)) return true;
        return entry.Title.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase)
            || entry.EntryId.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase)
            || entry.ModuleName.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase)
            || entry.Description.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase)
            || entry.SourceLabel.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(entry.DetailNote)
                && entry.DetailNote.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase));
    }

    private void RebuildPluginInventory()
    {
        _pluginList.Children.Clear();

        var presets = ResolveInventoryPresets();
        var selectedPreset = ResolveSelectedInventoryPreset(presets);
        var normalizedQuery = _inventoryQuery.Trim();
        var searching = normalizedQuery.Length > 0;

        var sessionAll = BuildSessionPluginEntries(selectedPreset);
        var globalAll = BuildGlobalPluginEntries();

        var sessionFiltered = sessionAll.Where(e => MatchesInventoryQuery(e, normalizedQuery)).ToList();
        var globalFiltered = globalAll.Where(e => MatchesInventoryQuery(e, normalizedQuery)).ToList();

        var otherPresetMatches = new List<(AgentPresetInfo Preset, int Count)>();
        if (searching)
        {
            foreach (var p in presets)
            {
                if (string.Equals(p.Id, selectedPreset.Id, StringComparison.OrdinalIgnoreCase)) continue;
                var cnt = BuildSessionPluginEntries(p).Count(e => MatchesInventoryQuery(e, normalizedQuery));
                if (cnt > 0) otherPresetMatches.Add((p, cnt));
            }
        }

        var runningGlobal = globalAll.Count(e => e.Enabled && !e.Failed);
        var failedGlobal = globalAll.Count(e => e.Failed);
        var thirdPartyCount = _dshBundles.Count + _loadedUiExtensions.Count(p => p.Origin == SlotOccupantOrigin.Installed);
        _pluginSummary.Text = failedGlobal > 0
            ? $"会话插件 {sessionAll.Count} · 全局插件 {globalAll.Count}（运行中 {runningGlobal} · 异常 {failedGlobal}）· 第三方 {thirdPartyCount}"
            : $"会话插件 {sessionAll.Count} · 全局插件 {globalAll.Count}（运行中 {runningGlobal}）· 第三方 {thirdPartyCount}";

        var nothingMatches = searching && sessionFiltered.Count == 0 && globalFiltered.Count == 0 && otherPresetMatches.Count == 0;
        if (nothingMatches)
        {
            _pluginList.Children.Add(Body("没有匹配的插件。"));
            return;
        }

        // 1. 会话插件（由 Agent 预设按会话组成，带预设切换器）
        var presetExpanded = searching || _presetInventoryOpen;
        var presetBody = new StackPanel { Spacing = 8 };
        if (sessionFiltered.Count > 0)
            presetBody.Children.Add(BuildInventoryCardGrid(sessionFiltered));
        else if (searching)
            presetBody.Children.Add(Body("当前预设下没有匹配的会话插件。"));

        if (otherPresetMatches.Count > 0)
        {
            var totalOther = otherPresetMatches.Sum(x => x.Count);
            var hintPanel = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                ItemSpacing = 6,
                LineSpacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
            };
            hintPanel.Children.Add(Body($"其他预设中还有 {totalOther} 个匹配："));
            foreach (var (otherPreset, _) in otherPresetMatches)
            {
                var jumpBtn = new ArcButton
                {
                    Variant = ButtonVariant.Ghost,
                    Size = ControlSize.Small,
                    Height = 24,
                    MinHeight = 0,
                    Padding = new Thickness(6, 0),
                    Content = otherPreset.Name,
                };
                var targetId = otherPreset.Id;
                jumpBtn.Click += (_, _) => SelectInventoryPreset(targetId);
                hintPanel.Children.Add(jumpBtn);
            }
            presetBody.Children.Add(hintPanel);
        }

        var presetSection = BuildInventoryGroupSection(
            automationId: "BuiltInInventoryPresetSection",
            title: "会话插件",
            subtitle: "由 Agent 预设按会话组成",
            isExpanded: presetExpanded,
            onToggle: () =>
            {
                _presetInventoryOpen = !presetExpanded;
                RebuildPluginInventory();
            },
            trailing: _inventoryPresetSelect,
            body: presetBody);
        _pluginList.Children.Add(presetSection);

        var groupSep = new Border { Height = 1, Margin = new Thickness(0, 2, 0, 2) };
        DshTheme.Bind(groupSep, Border.BackgroundProperty, () => DshTheme.BorderL3);
        _pluginList.Children.Add(groupSep);

        // 2. 全局插件（系统与所有会话共用，对齐 DSH 默认折叠、点击展开，搜索时自动展开）
        var globalExpanded = searching || _globalInventoryOpen;
        var globalBody = new StackPanel { Spacing = 8 };
        if (globalFiltered.Count > 0)
            globalBody.Children.Add(BuildInventoryCardGrid(globalFiltered));
        else if (searching)
            globalBody.Children.Add(Body("全局插件中没有匹配项。"));

        if (!_loadedUiExtensions.Any(p => p.Origin == SlotOccupantOrigin.Installed) && !searching)
        {
            var nativeHint = new TextBlock
            {
                Text = "提示：可在「插件」页安装第三方扩展包，或通过环境变量 DOUGONG_UI_PLUGINS 指定原生 UI 插件目录。",
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 2, 0, 0),
            };
            DshTheme.Bind(nativeHint, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            globalBody.Children.Add(nativeHint);
        }

        var globalSection = BuildInventoryGroupSection(
            automationId: "BuiltInInventoryGlobalSection",
            title: "全局插件",
            subtitle: "系统与所有会话共用",
            isExpanded: globalExpanded,
            onToggle: () =>
            {
                _globalInventoryOpen = !globalExpanded;
                RebuildPluginInventory();
            },
            trailing: null,
            body: globalBody);
        _pluginList.Children.Add(globalSection);
    }

    private static Control BuildInventoryGroupSection(
        string automationId,
        string title,
        string subtitle,
        bool isExpanded,
        Action onToggle,
        Control? trailing,
        Control body)
    {
        var chevron = new LucideIcon
        {
            Kind = isExpanded ? LucideIconKind.ChevronDown : LucideIconKind.ChevronRight,
            Size = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(chevron, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(titleText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var toggleContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { chevron, titleText },
        };

        var toggleBtn = new Avalonia.Controls.Button
        {
            Content = toggleContent,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        toggleBtn.Click += (_, _) => onToggle();

        var headGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(toggleBtn, 0);
        headGrid.Children.Add(toggleBtn);
        if (trailing is not null)
        {
            if (trailing.Parent is Panel prevParent)
                prevParent.Children.Remove(trailing);
            Grid.SetColumn(trailing, 1);
            headGrid.Children.Add(trailing);
        }

        var subText = new TextBlock
        {
            Text = subtitle,
            FontSize = 12,
            Margin = new Thickness(19, -2, 0, 0),
        };
        DshTheme.Bind(subText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

        body.IsVisible = isExpanded;

        var section = new StackPanel
        {
            Spacing = 8,
            Children = { headGrid, subText, body },
        };
        AutomationProperties.SetAutomationId(section, automationId);
        return section;
    }

    private Control BuildInventoryCardGrid(IReadOnlyList<PluginInventoryEntry> entries)
    {
        var list = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        for (var i = 0; i < entries.Count; i += 2)
        {
            var leftEntry = entries[i];
            var hasRight = i + 1 < entries.Count;
            var rightEntry = hasRight ? entries[i + 1] : null;

            var leftOpen = string.Equals(_expandedInventoryKey, leftEntry.RowKey, StringComparison.Ordinal);
            var rightOpen = rightEntry is not null
                && string.Equals(_expandedInventoryKey, rightEntry.RowKey, StringComparison.Ordinal);

            // 1:1 对齐 DSH PluginInventorySettingsTab.module.css：
            // 同一行两张卡片都收起时等高拉伸（上下边缘严格平行齐平）；
            // 仅当其中一张展开详情时改为顶部对齐，避免未展开的另一张被拉长留白。
            var rowAlignment = (leftOpen || rightOpen)
                ? VerticalAlignment.Top
                : VerticalAlignment.Stretch;

            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,*"),
                ColumnSpacing = 10,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var leftCard = BuildInventoryCard(leftEntry);
            leftCard.HorizontalAlignment = HorizontalAlignment.Stretch;
            leftCard.VerticalAlignment = rowAlignment;
            Grid.SetColumn(leftCard, 0);
            rowGrid.Children.Add(leftCard);

            if (rightEntry is not null)
            {
                var rightCard = BuildInventoryCard(rightEntry);
                rightCard.HorizontalAlignment = HorizontalAlignment.Stretch;
                rightCard.VerticalAlignment = rowAlignment;
                Grid.SetColumn(rightCard, 1);
                rowGrid.Children.Add(rightCard);
            }

            list.Children.Add(rowGrid);
        }
        return list;
    }

    private Control BuildInventoryCard(PluginInventoryEntry entry)
    {
        var open = string.Equals(_expandedInventoryKey, entry.RowKey, StringComparison.Ordinal);

        var dot = new Avalonia.Controls.Shapes.Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(dot, Avalonia.Controls.Shapes.Shape.FillProperty, () =>
            entry.Failed ? DshTheme.Danger : (entry.Enabled ? DshTheme.Success : DshTheme.LabelTertiary));

        var stateText = new TextBlock
        {
            Text = entry.ConfigStateText,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(stateText, TextBlock.ForegroundProperty, () =>
            entry.Failed ? DshTheme.Danger : (entry.Enabled ? DshTheme.Success : DshTheme.LabelTertiary));

        var chevron = new LucideIcon
        {
            Kind = open ? LucideIconKind.ChevronUp : LucideIconKind.ChevronDown,
            Size = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(chevron, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

        var trailing = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { dot },
        };
        if (entry.Failed || !entry.Enabled)
            trailing.Children.Add(stateText);
        trailing.Children.Add(chevron);

        var titleText = new TextBlock
        {
            Text = entry.Title,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(titleText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var mainRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(titleText, 0);
        Grid.SetColumn(trailing, 1);
        mainRow.Children.Add(titleText);
        mainRow.Children.Add(trailing);

        var descText = new TextBlock
        {
            Text = entry.Description,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = open ? 0 : 2,
            TextTrimming = open ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 0, 0),
        };
        DshTheme.Bind(descText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var idText = new TextBlock
        {
            Text = entry.EntryId,
            FontSize = 11,
            FontFamily = DshTheme.MonoFont,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        DshTheme.Bind(idText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        var idBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = idText,
        };
        DshTheme.Bind(idBadge, Border.BackgroundProperty, () => DshTheme.Layer2);

        var metaRow = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 8, 0, 0),
            Child = idBadge,
        };

        var hasInlineError = entry.Failed && !string.IsNullOrWhiteSpace(entry.DetailNote);
        var headerContent = new Grid
        {
            RowDefinitions = hasInlineError
                ? new RowDefinitions("Auto,*,Auto,Auto")
                : new RowDefinitions("Auto,*,Auto"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Grid.SetRow(mainRow, 0);
        Grid.SetRow(descText, 1);
        Grid.SetRow(metaRow, 2);
        headerContent.Children.Add(mainRow);
        headerContent.Children.Add(descText);
        headerContent.Children.Add(metaRow);

        if (hasInlineError)
        {
            var errText = new TextBlock
            {
                Text = entry.DetailNote,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            };
            DshTheme.Bind(errText, TextBlock.ForegroundProperty, () => DshTheme.Danger);
            Grid.SetRow(errText, 3);
            headerContent.Children.Add(errText);
        }

        var headerBtn = DshPopupSurface.CreateMenuItem(headerContent, minHeight: 88, padding: new Thickness(12, 10));
        headerBtn.VerticalAlignment = VerticalAlignment.Stretch;
        headerBtn.VerticalContentAlignment = VerticalAlignment.Stretch;
        headerBtn.CornerRadius = open ? new CornerRadius(10, 10, 0, 0) : new CornerRadius(10);
        AutomationProperties.SetAutomationId(headerBtn, $"BuiltInInventoryCard_{entry.RowKey}");
        AutomationProperties.SetName(headerBtn, $"{entry.Title} {entry.ConfigStateText}");
        headerBtn.Click += (_, _) =>
        {
            _expandedInventoryKey = open ? null : entry.RowKey;
            RebuildPluginInventory();
        };

        var cardGrid = new Grid
        {
            RowDefinitions = open ? new RowDefinitions("Auto,Auto,Auto") : new RowDefinitions("*"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Grid.SetRow(headerBtn, 0);
        cardGrid.Children.Add(headerBtn);

        if (open)
        {
            var sep = new Border { Height = 1 };
            DshTheme.Bind(sep, Border.BackgroundProperty, () => DshTheme.BorderL3);
            Grid.SetRow(sep, 1);
            cardGrid.Children.Add(sep);

            var detailStack = new StackPanel
            {
                Spacing = 5,
                Margin = new Thickness(12, 9, 12, 10),
            };
            detailStack.Children.Add(MakeInventoryDetailLine("完整名称", entry.ModuleName, mono: true));
            detailStack.Children.Add(MakeInventoryDetailLine("来自", entry.SourceLabel, mono: false));
            detailStack.Children.Add(MakeInventoryDetailLine("配置状态", entry.ConfigStateText, mono: false));
            detailStack.Children.Add(MakeInventoryDetailLine("运行状态", entry.RuntimeStateText, mono: false));
            if (!string.IsNullOrWhiteSpace(entry.DetailNote))
                detailStack.Children.Add(MakeInventoryDetailLine(entry.Failed ? "异常原因" : "详情", entry.DetailNote, mono: false, danger: entry.Failed));

            if (!string.IsNullOrWhiteSpace(entry.BuiltInConfigId))
            {
                var configBtn = new ArcButton
                {
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 4, 0, 0),
                    Content = "前往插件页配置",
                };
                AutomationProperties.SetAutomationId(configBtn, $"BuiltInInventoryConfigure_{entry.BuiltInConfigId}");
                var targetId = entry.BuiltInConfigId;
                configBtn.Click += (_, _) =>
                {
                    if (OpenBuiltInPluginInManagerRequested is not null)
                        OpenBuiltInPluginInManagerRequested.Invoke(targetId);
                    else
                        OpenPluginsRequested?.Invoke();
                };
                detailStack.Children.Add(configBtn);
            }
            else if (entry.OpenPluginsManager)
            {
                var manageBtn = new ArcButton
                {
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 4, 0, 0),
                    Content = "前往插件页管理",
                };
                manageBtn.Click += (_, _) => OpenPluginsRequested?.Invoke();
                detailStack.Children.Add(manageBtn);
            }

            Grid.SetRow(detailStack, 2);
            cardGrid.Children.Add(detailStack);
        }

        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = cardGrid,
        };
        DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(card, Border.BorderBrushProperty, () =>
            entry.Failed ? DshTheme.Danger : (open ? DshTheme.Accent : DshTheme.BorderL3));
        return card;
    }

    private static Control MakeInventoryDetailLine(string label, string value, bool mono, bool danger = false)
    {
        var keyText = new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Top,
        };
        DshTheme.Bind(keyText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

        var valText = new TextBlock
        {
            Text = value,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
        };
        if (mono) valText.FontFamily = DshTheme.MonoFont;
        DshTheme.Bind(valText, TextBlock.ForegroundProperty, () =>
            danger ? DshTheme.Danger : DshTheme.LabelPrimary);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("66,*"),
            ColumnSpacing = 8,
        };
        Grid.SetColumn(keyText, 0);
        Grid.SetColumn(valText, 1);
        grid.Children.Add(keyText);
        grid.Children.Add(valText);
        return grid;
    }

    // ── 内部逻辑 ─────────────────────────────────────────────

    private void PopulateBuiltInProviderSelect()
    {
        var currentSelected = (_builtInProviderSelect.SelectedItem as SelectOption)?.Value as string
            ?? _selectedProviderId
            ?? _builtInProviders.FirstOrDefault()?.ProviderId;
        _builtInProviderSelect.Items.Clear();
        SelectOption? toSelect = null;
        foreach (var info in _builtInProviders)
        {
            var label = !string.IsNullOrWhiteSpace(info.DisplayName)
                        && !string.Equals(info.DisplayName, info.ProviderId, StringComparison.OrdinalIgnoreCase)
                ? $"{info.DisplayName} ({info.ProviderId})"
                : (info.DisplayName ?? info.ProviderId);
            var opt = new SelectOption
            {
                Value = info.ProviderId,
                Label = label,
            };
            _builtInProviderSelect.Items.Add(opt);
            if (string.Equals(info.ProviderId, currentSelected, StringComparison.OrdinalIgnoreCase))
                toSelect = opt;
        }

        if (toSelect is not null)
            _builtInProviderSelect.SelectedItem = toSelect;
        else if (_builtInProviderSelect.Items.Count > 0)
            _builtInProviderSelect.SelectedIndex = 0;
    }

    private void LoadBuiltInProviderIntoForm(string providerId)
    {
        _selectedProviderId = providerId;
        var builtIn = _builtInProviders.FirstOrDefault(
            p => string.Equals(p.ProviderId, providerId, StringComparison.OrdinalIgnoreCase));
        var saved = _savedProfiles.FirstOrDefault(
            p => string.Equals(p.ProviderId, providerId, StringComparison.OrdinalIgnoreCase));

        _baseUrlInput.PlaceholderText = !string.IsNullOrWhiteSpace(builtIn?.BaseUrl)
            ? builtIn.BaseUrl
            : "https://api.example.com/v1";
        _baseUrlInput.Text = !string.IsNullOrWhiteSpace(saved?.BaseUrl)
            && !string.Equals(saved.BaseUrl, builtIn?.BaseUrl, StringComparison.OrdinalIgnoreCase)
            ? saved.BaseUrl
            : string.Empty;

        SelectRetryPolicy(_retryPolicySelect, saved?.RetryPolicy);

        var targetProto = !string.IsNullOrWhiteSpace(saved?.Protocol)
            ? saved.Protocol
            : (builtIn?.Protocol ?? "openai");
        var idx = Array.FindIndex(ProtocolOptions, p => string.Equals(p.Key, targetProto, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) _protocolPicker.SelectedIndex = idx;

        if (saved is { HasApiKey: true })
        {
            _keySourceText.Text = saved.ApiKeySource;
            _keyShapeText.Text = string.IsNullOrWhiteSpace(saved.ApiKeyShapeSummary) ? "—" : saved.ApiKeyShapeSummary;
            _clearKeyBtn.IsEnabled = true;
        }
        else
        {
            _keySourceText.Text = builtIn is { EnvKeyDetected: true }
                ? $"环境变量（{builtIn.ApiKeyEnvVar}）"
                : "未配置";
            _keyShapeText.Text = "—";
            _clearKeyBtn.IsEnabled = false;
        }

        LoadThirdPartyModelRowsForProvider(providerId);
        UpdateSelectedProviderHints();
    }

    private void UpdateSelectedProviderHints()
    {
        var pid = (_builtInProviderSelect.SelectedItem as SelectOption)?.Value as string
            ?? _selectedProviderId
            ?? "deepseek";
        var builtIn = _builtInProviders.FirstOrDefault(
            p => string.Equals(p.ProviderId, pid, StringComparison.OrdinalIgnoreCase));
        var saved = _savedProfiles.FirstOrDefault(
            p => string.Equals(p.ProviderId, pid, StringComparison.OrdinalIgnoreCase));

        var envList = builtIn?.ApiKeyEnvVars is { Count: > 0 } multi
            ? string.Join(" / ", multi)
            : builtIn?.ApiKeyEnvVar;
        var isLocalNoKey = builtIn is not null && string.IsNullOrWhiteSpace(envList);
        var envVar = string.IsNullOrWhiteSpace(envList)
            ? "DOUGONG_PROVIDER_KEY"
            : envList;

        _apiKeyInput.PlaceholderText = isLocalNoKey
            ? "本地服务无需 API 密钥（可留空）"
            : $"留空使用环境认证（{envVar}）";

        if (isLocalNoKey)
        {
            _envWarningHint.Text = "本地模型服务无需 API 密钥，可直接点击保存并拉取或添加模型。";
            DshTheme.Bind(_envWarningHint, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        }
        else if (saved is { HasApiKey: true })
        {
            _envWarningHint.Text = $"已保存本机密钥（{saved.ApiKeyShapeSummary ?? "已配置"}），留空将保持原密钥不变。";
            DshTheme.Bind(_envWarningHint, TextBlock.ForegroundProperty, () => DshTheme.Success);
        }
        else if (builtIn is { EnvKeyDetected: true })
        {
            _envWarningHint.Text = $"已检测到环境变量 {envVar}，可直接留空保存生效。";
            DshTheme.Bind(_envWarningHint, TextBlock.ForegroundProperty, () => DshTheme.Success);
        }
        else
        {
            _envWarningHint.Text = $"未检测到环境变量。请填写 API 密钥，或设置环境变量 {envVar} / DOUGONG_PROVIDER_KEY。";
            DshTheme.Bind(_envWarningHint, TextBlock.ForegroundProperty, () => DshTheme.WarningText);
        }
    }

    private void RebuildConfiguredProviderCards()
    {
        _configuredProviderCards.Children.Clear();

        // 新增啥就有啥：不固定硬编码 DeepSeek，仅列出用户已添加的提供商，与对话输入框的模型选择同源
        if (_savedProfiles.Count == 0)
        {
            var emptyHint = new TextBlock
            {
                Text = "尚未添加模型提供商。点击下方「添加模型提供商」配置后，对应模型会同步出现在对话输入框的模型选择中。",
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 2, 2, 4),
            };
            DshTheme.Bind(emptyHint, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            _configuredProviderCards.Children.Add(emptyHint);
            return;
        }

        foreach (var profile in _savedProfiles)
            _configuredProviderCards.Children.Add(BuildProviderCard(profile));
    }

    private Control BuildProviderCard(SavedProviderProfile profile)
    {
        var builtIn = _builtInProviders.FirstOrDefault(
            p => string.Equals(p.ProviderId, profile.ProviderId, StringComparison.OrdinalIgnoreCase));
        var isReady = profile.HasApiKey || (builtIn?.EnvKeyDetected ?? false) || profile.IsCustom;
        var isActive = string.Equals(profile.ProviderId, _selectedProviderId, StringComparison.OrdinalIgnoreCase)
                       && isReady;
        var isEditingThis = _editorOpen
                            && string.Equals(_editingProfileId, profile.ProviderId, StringComparison.OrdinalIgnoreCase);

        var titleBlock = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.ProviderId : profile.DisplayName,
            FontSize = 14,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(titleBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var leftRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { titleBlock },
        };

        if (profile.IsCustom)
            leftRow.Children.Add(MakePillTag("自定义"));

        if (isReady)
        {
            leftRow.Children.Add(MakeStatusDot(isReady: true));
        }
        else
        {
            leftRow.Children.Add(MakeStatusDot(isReady: false));
            var missingText = new TextBlock
            {
                Text = "未配置密钥",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(missingText, TextBlock.ForegroundProperty, () => DshTheme.Danger);
            leftRow.Children.Add(missingText);
        }

        var modelCount = profile.CustomModels is { Count: > 0 } cm
            ? cm.Count
            : (builtIn?.DefaultModels is { Count: > 0 } dm ? dm.Count : (!string.IsNullOrWhiteSpace(profile.DefaultModel) ? 1 : 0));
        if (modelCount > 0)
        {
            var countText = new TextBlock
            {
                Text = $"{modelCount} 个模型",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(countText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            leftRow.Children.Add(countText);
        }

        if (isActive)
        {
            var activeText = new TextBlock
            {
                Text = "当前使用",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(activeText, TextBlock.ForegroundProperty, () => DshTheme.Success);
            leftRow.Children.Add(activeText);
        }

        var rightRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var captured = profile;
        // 对齐 DSH ModelsSection.tsx:525：正在编辑当前卡片时隐藏重复的「编辑」按钮
        if (!isEditingThis)
        {
            var editBtn = new ArcButton
            {
                Content = "编辑",
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                MinWidth = 0,
                MinHeight = 0,
                Height = 28,
                Padding = new Thickness(10, 0),
                CornerRadius = new CornerRadius(6),
            };
            editBtn.Click += (_, _) => LoadProfileForEdit(captured);
            rightRow.Children.Add(editBtn);
        }

        var delBtn = new ArcButton
        {
            Content = "删除",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            MinWidth = 0,
            MinHeight = 0,
            Height = 28,
            Padding = new Thickness(10, 0),
            CornerRadius = new CornerRadius(6),
        };
        DshTheme.Bind(delBtn, Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty, () => DshTheme.Danger);
        var displayLabel = string.IsNullOrWhiteSpace(captured.DisplayName) ? captured.ProviderId : captured.DisplayName;
        delBtn.Click += (_, _) => ShowDeleteProviderConfirmation(delBtn, captured.ProviderId, displayLabel, captured.HasApiKey);
        rightRow.Children.Add(delBtn);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        grid.Children.Add(leftRow);
        Grid.SetColumn(rightRow, 1);
        grid.Children.Add(rightRow);

        var card = new Border
        {
            Padding = new Thickness(14, 12),
            MinHeight = 52,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Child = grid,
        };
        DshTheme.Bind(card, Border.BackgroundProperty, () =>
            isEditingThis ? DshTheme.Layer2 : DshTheme.PageBackground);
        DshTheme.Bind(card, Border.BorderBrushProperty, () =>
            isEditingThis ? DshTheme.Accent : DshTheme.BorderL3);
        return card;
    }

    /// <summary>点击「+ 添加模型提供商」按钮后打开新增卡片（对齐 DSH ModelsSection.tsx:728-737）。</summary>
    private void OpenAddProviderCard()
    {
        _editingProfileId = null;
        _editorOpen = true;
        _sectionFeedback.IsVisible = false;
        _saveFeedback.Text = string.Empty;
        _editModeBanner.IsVisible = false;
        _providerModeTabs.IsVisible = true;
        _addProviderBtn.IsVisible = false;
        _editorCard.IsVisible = true;

        // 默认定位到第一个尚未配置的内置提供商
        var savedIds = new HashSet<string>(_savedProfiles.Select(p => p.ProviderId), StringComparer.OrdinalIgnoreCase);
        var firstUnconfigured = _builtInProviders.FirstOrDefault(b => !savedIds.Contains(b.ProviderId))
            ?? _builtInProviders.FirstOrDefault();

        _updatingProviderForm = true;
        try
        {
            _isCustomMode = false;
            _providerModeTabs.SelectedIndex = 0;
            _thirdPartyFields.IsVisible = true;
            _customApiFields.IsVisible = false;
            _advancedFields.IsVisible = false;
            _advChevron.Kind = LucideIconKind.ChevronRight;

            _apiKeyInput.Text = string.Empty;
            _customNameInput.Text = string.Empty;
            _customBaseUrlInput.Text = string.Empty;
            _customApiKeyInput.Text = string.Empty;
            _customModels.Clear();
            RebuildCustomModelRows();

            if (firstUnconfigured is not null)
            {
                foreach (var item in _builtInProviderSelect.Items)
                {
                    if (item is SelectOption opt && string.Equals(opt.Value as string, firstUnconfigured.ProviderId, StringComparison.OrdinalIgnoreCase))
                    {
                        _builtInProviderSelect.SelectedItem = opt;
                        break;
                    }
                }
            }
        }
        finally
        {
            _updatingProviderForm = false;
        }

        if (firstUnconfigured is not null)
            LoadBuiltInProviderIntoForm(firstUnconfigured.ProviderId);
        RebuildConfiguredProviderCards();
    }

    private void CloseProviderEditor(bool clearFeedback)
    {
        _editorOpen = false;
        _editingProfileId = null;
        _editorCard.IsVisible = false;
        _addProviderBtn.IsVisible = true;
        _providerModeTabs.IsVisible = true;
        _editModeBanner.IsVisible = false;
        if (clearFeedback)
        {
            _saveFeedback.Text = string.Empty;
            _sectionFeedback.IsVisible = false;
        }
        RebuildConfiguredProviderCards();
    }

    private void LoadProfileForEdit(SavedProviderProfile profile)
    {
        _editorOpen = true;
        _editingProfileId = profile.ProviderId;
        _selectedProviderId = profile.ProviderId;
        _isCustomMode = profile.IsCustom;
        _sectionFeedback.IsVisible = false;
        _addProviderBtn.IsVisible = false;
        _editorCard.IsVisible = true;
        // 编辑已有提供商时不显示「第三方 / 自定义」类型切换胶囊（对齐 DSH ModelsSection.tsx）
        _providerModeTabs.IsVisible = false;
        _providerModeTabs.SelectedIndex = profile.IsCustom ? 1 : 0;
        _thirdPartyFields.IsVisible = !profile.IsCustom;
        _customApiFields.IsVisible = profile.IsCustom;

        var label = string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.ProviderId : profile.DisplayName;
        _editModeBannerText.Text = $"正在编辑：{label}";
        _editModeBanner.IsVisible = true;

        var protoIdx = Array.FindIndex(ProtocolOptions, p => string.Equals(p.Key, profile.Protocol, StringComparison.OrdinalIgnoreCase));

        if (profile.IsCustom)
        {
            _customNameInput.Text = label;
            _customBaseUrlInput.Text = profile.BaseUrl;
            _customApiKeyInput.Text = string.Empty;
            if (protoIdx >= 0) _customProtocolPicker.SelectedIndex = protoIdx;
            SelectRetryPolicy(_customRetryPolicySelect, profile.RetryPolicy);

            _customModels.Clear();
            if (profile.CustomModels is { Count: > 0 } savedCustomModels)
            {
                for (var i = 0; i < savedCustomModels.Count; i++)
                    _customModels.Add(EditableModelRow.FromEntry(savedCustomModels[i], expanded: i == 0));
            }
            else if (!string.IsNullOrWhiteSpace(profile.DefaultModel))
            {
                var ids = profile.DefaultModel.Split([',', '，', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                for (var i = 0; i < ids.Length; i++)
                    _customModels.Add(EditableModelRow.FromEntry(new ProviderModelEntry(ids[i], ids[i]), expanded: i == 0));
            }
            RebuildCustomModelRows();
        }
        else
        {
            _updatingProviderForm = true;
            try
            {
                foreach (var item in _builtInProviderSelect.Items)
                {
                    if (item is SelectOption opt && string.Equals(opt.Value as string, profile.ProviderId, StringComparison.OrdinalIgnoreCase))
                    {
                        _builtInProviderSelect.SelectedItem = opt;
                        break;
                    }
                }
            }
            finally
            {
                _updatingProviderForm = false;
            }
            var builtIn = _builtInProviders.FirstOrDefault(
                p => string.Equals(p.ProviderId, profile.ProviderId, StringComparison.OrdinalIgnoreCase));
            _baseUrlInput.PlaceholderText = !string.IsNullOrWhiteSpace(builtIn?.BaseUrl)
                ? builtIn.BaseUrl
                : "https://api.example.com/v1";
            _baseUrlInput.Text = !string.IsNullOrWhiteSpace(profile.BaseUrl)
                && !string.Equals(profile.BaseUrl, builtIn?.BaseUrl, StringComparison.OrdinalIgnoreCase)
                ? profile.BaseUrl
                : string.Empty;
            _apiKeyInput.Text = string.Empty;
            if (protoIdx >= 0) _protocolPicker.SelectedIndex = protoIdx;
            SelectRetryPolicy(_retryPolicySelect, profile.RetryPolicy);
            LoadThirdPartyModelRowsForProvider(profile.ProviderId);
        }

        _keySourceText.Text = profile.ApiKeySource;
        _keyShapeText.Text = string.IsNullOrWhiteSpace(profile.ApiKeyShapeSummary) ? "—" : profile.ApiKeyShapeSummary;
        _clearKeyBtn.IsEnabled = profile.HasApiKey;
        _saveFeedback.Text = string.Empty;
        UpdateSelectedProviderHints();
        RebuildConfiguredProviderCards();
    }

    private static TextBlock FieldLabel(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        return tb;
    }

    private static Control BuildHelpTip(string tip)
    {
        var icon = new LucideIcon
        {
            Kind = LucideIconKind.CircleHelp,
            Size = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
        ToolTip.SetTip(icon, tip);
        return icon;
    }

    private static Control MakeStatusDot(bool isReady)
    {
        var dot = new Avalonia.Controls.Shapes.Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(dot, Avalonia.Controls.Shapes.Shape.FillProperty, () =>
            isReady ? DshTheme.Success : DshTheme.Danger);
        return dot;
    }

    private static Control MakePillTag(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        var badge = new Border
        {
            Padding = new Thickness(6, 1),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = tb,
        };
        DshTheme.Bind(badge, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(badge, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return badge;
    }

    private void ShowDeleteProviderConfirmation(Control anchor, string providerId, string displayLabel, bool hasCredential)
    {
        Flyout? flyout = null;

        var title = new TextBlock
        {
            Text = $"删除 {displayLabel}？",
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
        };
        DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var desc = new TextBlock
        {
            Text = hasCredential
                ? $"删除 {displayLabel} 会移除其配置和存储的 API 密钥。"
                : $"删除 {displayLabel} 会移除其配置；其使用的环境变量凭据（如有）将会保留。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 300,
        };
        DshTheme.Bind(desc, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var cancelBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Content = "取消",
        };
        cancelBtn.Click += (_, _) => flyout?.Hide();

        var confirmBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Content = $"删除 {displayLabel}",
        };
        DshTheme.Bind(confirmBtn, Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty, () => DshTheme.Danger);
        confirmBtn.Click += (_, _) =>
        {
            flyout?.Hide();
            ProviderProfileDeleteRequested?.Invoke(providerId);
        };

        var body = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 320,
            Children =
            {
                title,
                desc,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { cancelBtn, confirmBtn },
                },
            },
        };
        flyout = DshPopupSurface.CreateFlyout(body, PlacementMode.BottomEdgeAlignedRight, padding: new Thickness(14));
        flyout.ShowAt(anchor);
    }

    /// <summary>接收引擎动态拉取到的可用模型列表，打开 DSH 风格的候选模型勾选面板（保留用户已微调的条目，不粗暴覆写）。</summary>
    public void ApplyFetchedProviderModels(ProviderModelsFetchedEvent ev)
    {
        if (_thirdPartyFetchBtn is not null)
        {
            _thirdPartyFetchBtn.IsEnabled = true;
            _thirdPartyFetchBtn.Content = "获取可用模型";
        }
        if (_customFetchBtn is not null)
        {
            _customFetchBtn.IsEnabled = true;
            _customFetchBtn.Content = "获取可用模型";
        }

        var isCustom = _isCustomMode;
        var feedback = isCustom ? _customFetchFeedback : _thirdPartyFetchFeedback;
        var candidateHost = isCustom ? _customCandidateHost : _thirdPartyCandidateHost;
        candidateHost.IsVisible = false;
        candidateHost.Child = null;

        if (!string.IsNullOrWhiteSpace(ev.Error))
        {
            feedback.Text = ev.Error;
            DshTheme.Bind(feedback, TextBlock.ForegroundProperty, () => DshTheme.Danger);
            return;
        }

        if (ev.Models.Count == 0)
        {
            feedback.Text = "该提供商没有列出任何模型，请手动添加。";
            DshTheme.Bind(feedback, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            return;
        }

        // 去重候选模型（对齐 DSH ModelListEditor.tsx:235）
        var uniqueCandidates = new List<ProviderModelEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in ev.Models)
        {
            var id = m.Id?.Trim();
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id)) continue;
            uniqueCandidates.Add(m with { Id = id });
        }

        ShowCandidateModelPicker(candidateHost, feedback, uniqueCandidates, isCustom);
    }

    /// <summary>对齐 DSH ModelListEditor.tsx:247-307, 396-455：带搜索、全选/取消全选与保留已有自定义参数的候选模型选择器。</summary>
    private void ShowCandidateModelPicker(
        Border host,
        TextBlock feedback,
        IReadOnlyList<ProviderModelEntry> candidates,
        bool isCustomTab)
    {
        var targetList = isCustomTab ? _customModels : _thirdPartyModels;
        var configuredIds = new HashSet<string>(
            targetList.Select(r => r.Id.Trim()).Where(id => id.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        // 对齐 DSH ModelListEditor.tsx:251：列表为空时默认全选，非空时仅勾选已配置的模型
        var selectedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in candidates)
        {
            if (configuredIds.Count == 0 || configuredIds.Contains(c.Id))
                selectedIds.Add(c.Id);
        }

        var query = string.Empty;
        var listPanel = new StackPanel { Spacing = 4 };
        var selectAllBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(8, 3),
        };
        var adoptBtn = new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Content = "更新列表",
        };
        var countHint = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(countHint, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        List<ProviderModelEntry> GetVisible() =>
            string.IsNullOrWhiteSpace(query)
                ? [.. candidates]
                : [.. candidates.Where(c =>
                    c.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(c.DisplayName) && c.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)))];

        void UpdatePickerButtons(IReadOnlyList<ProviderModelEntry> visible)
        {
            var allVisibleChecked = visible.Count > 0 && visible.All(c => selectedIds.Contains(c.Id));
            selectAllBtn.Content = allVisibleChecked ? "取消全选" : "全选";
            selectAllBtn.IsEnabled = visible.Count > 0;

            var candidateIdSet = new HashSet<string>(candidates.Select(c => c.Id), StringComparer.OrdinalIgnoreCase);
            var keptCount = targetList.Count(r => !candidateIdSet.Contains(r.Id.Trim()) || selectedIds.Contains(r.Id.Trim()));
            var addedCount = candidates.Count(c => selectedIds.Contains(c.Id) && !configuredIds.Contains(c.Id));
            var wouldEmpty = targetList.Count > 0 && keptCount == 0 && addedCount == 0;
            adoptBtn.IsEnabled = !wouldEmpty && (keptCount + addedCount) > 0;
            countHint.Text = wouldEmpty
                ? "请至少保留一个勾选的模型。"
                : $"已勾选 {selectedIds.Count} / {candidates.Count} 个模型";
        }

        void RenderVisible()
        {
            listPanel.Children.Clear();
            var visible = GetVisible();
            if (visible.Count == 0)
            {
                listPanel.Children.Add(Body("没有匹配的模型。"));
                UpdatePickerButtons(visible);
                return;
            }

            foreach (var c in visible)
            {
                var captured = c;
                var cb = new TKCode.Arc.Checkbox
                {
                    Content = string.IsNullOrWhiteSpace(c.DisplayName) || string.Equals(c.DisplayName, c.Id, StringComparison.Ordinal)
                        ? c.Id
                        : $"{c.Id}（{c.DisplayName}）",
                    IsChecked = selectedIds.Contains(c.Id),
                    FontSize = 12,
                };
                cb.IsCheckedChanged += (_, _) =>
                {
                    if (cb.IsChecked == true) selectedIds.Add(captured.Id);
                    else selectedIds.Remove(captured.Id);
                    UpdatePickerButtons(GetVisible());
                };
                listPanel.Children.Add(cb);
            }

            UpdatePickerButtons(visible);
        }

        var searchBox = new ArcSearchField
        {
            PlaceholderText = "搜索模型",
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(searchBox, "搜索候选模型");
        searchBox.PropertyChanged += (_, e) =>
        {
            if (e.Property != ArcSearchField.TextProperty) return;
            query = searchBox.Text?.Trim() ?? string.Empty;
            RenderVisible();
        };

        selectAllBtn.Click += (_, _) =>
        {
            var visible = GetVisible();
            var allChecked = visible.Count > 0 && visible.All(c => selectedIds.Contains(c.Id));
            foreach (var c in visible)
            {
                if (allChecked) selectedIds.Remove(c.Id);
                else selectedIds.Add(c.Id);
            }
            RenderVisible();
        };

        var cancelBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Content = "取消",
        };
        cancelBtn.Click += (_, _) =>
        {
            host.IsVisible = false;
            host.Child = null;
            feedback.Text = string.Empty;
        };

        adoptBtn.Click += (_, _) =>
        {
            var candidateIdSet = new HashSet<string>(candidates.Select(c => c.Id), StringComparer.OrdinalIgnoreCase);
            // 对齐 DSH ModelListEditor.tsx:267-278：保留用户已调校过的条目，仅移除本次取消勾选且在候选中的项，再追加新勾选的项
            var kept = targetList
                .Where(r => !candidateIdSet.Contains(r.Id.Trim()) || selectedIds.Contains(r.Id.Trim()))
                .ToList();
            var keptIds = new HashSet<string>(kept.Select(r => r.Id.Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (var c in candidates)
            {
                if (selectedIds.Contains(c.Id) && !keptIds.Contains(c.Id))
                {
                    var inferred = c with { SupportsReasoning = c.SupportsReasoning || ModelProjection.InferSupportsReasoning(c.Id) };
                    kept.Add(EditableModelRow.FromEntry(inferred, expanded: false));
                }
            }

            targetList.Clear();
            targetList.AddRange(kept);
            if (targetList.Count > 0 && !targetList.Any(r => r.IsExpanded))
                targetList[0].IsExpanded = true;

            host.IsVisible = false;
            host.Child = null;

            if (isCustomTab)
            {
                RebuildCustomModelRows();
            }
            else
            {
                _thirdPartyModelsCustomized = true;
                RebuildThirdPartyModelRows();
            }

            feedback.Text = $"已更新为 {targetList.Count} 个模型，点击右下角「保存」生效。";
            DshTheme.Bind(feedback, TextBlock.ForegroundProperty, () => DshTheme.Success);
        };

        var titleText = new TextBlock
        {
            Text = "选择模型",
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
        };
        DshTheme.Bind(titleText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var descText = Body("以下是模型提供商的可用模型，勾选的模型即为模型列表。");

        var toolbar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        toolbar.Children.Add(searchBox);
        Grid.SetColumn(selectAllBtn, 1);
        toolbar.Children.Add(selectAllBtn);

        var scroller = new ScrollArea
        {
            MaxHeight = 200,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Auto,
            FadeLength = 0,
            Content = listPanel,
        };

        var footerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        footerGrid.Children.Add(countHint);
        var footerBtns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { cancelBtn, adoptBtn },
        };
        Grid.SetColumn(footerBtns, 1);
        footerGrid.Children.Add(footerBtns);

        host.Padding = new Thickness(12, 10);
        host.CornerRadius = new CornerRadius(10);
        host.BorderThickness = new Thickness(1);
        DshTheme.Bind(host, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(host, Border.BorderBrushProperty, () => DshTheme.Accent);
        host.Child = new StackPanel
        {
            Spacing = 8,
            Children = { titleText, descText, toolbar, scroller, footerGrid },
        };
        host.IsVisible = true;
        AutomationProperties.SetAutomationId(host, isCustomTab ? "CustomCandidateModelPicker" : "ThirdPartyCandidateModelPicker");

        RenderVisible();
        feedback.Text = $"已获取 {candidates.Count} 个可用模型，请在上方勾选并点击「更新列表」。";
        DshTheme.Bind(feedback, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
    }

    private static void ConfigureRetryPolicySelect(TKCode.Arc.Select select, string accessibleName, TextBlock alwaysHint)
    {
        select.Size = ControlSize.Small;
        select.Width = 260;
        select.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(select, accessibleName);
        select.Items.Clear();
        foreach (var (key, label) in RetryPolicyOptions)
            select.Items.Add(new SelectOption { Value = key, Label = label });
        select.SelectedIndex = 0;
        select.SelectionChanged += (_, _) =>
        {
            var selectedKey = (select.SelectedItem as SelectOption)?.Value as string;
            alwaysHint.IsVisible = string.Equals(selectedKey, "always", StringComparison.OrdinalIgnoreCase);
        };
    }

    private static void SelectRetryPolicy(TKCode.Arc.Select select, string? key)
    {
        var normalized = string.IsNullOrWhiteSpace(key) ? "default" : key.Trim().ToLowerInvariant();
        if (normalized == "aggressive") normalized = "always";
        if (normalized == "none") normalized = "normal";
        foreach (var item in select.Items)
        {
            if (item is SelectOption opt && string.Equals(opt.Value as string, normalized, StringComparison.OrdinalIgnoreCase))
            {
                select.SelectedItem = opt;
                return;
            }
        }
        if (select.Items.Count > 0)
            select.SelectedIndex = 0;
    }

    private static string GetSelectedRetryPolicy(TKCode.Arc.Select select) =>
        (select.SelectedItem as SelectOption)?.Value as string ?? "default";

    private static Border MakeHairlineDivider()
    {
        var line = new Border
        {
            Height = 1,
            Margin = new Thickness(0, 2),
        };
        DshTheme.Bind(line, Border.BackgroundProperty, () => DshTheme.BorderL3);
        return line;
    }

    private Control BuildModelCatalogEditorBlock(
        bool isCustomTab,
        TextBlock statusLabel,
        StackPanel rowsHost,
        Border candidateHost,
        TextBlock fetchFeedback,
        Action<ArcButton> onFetchButtonCreated)
    {
        var title = new TextBlock
        {
            Text = "模型目录",
            FontSize = 13,
            FontWeight = FontWeight.Medium,
        };
        DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(statusLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var leftHeader = new StackPanel
        {
            Spacing = 2,
            Children = { title, statusLabel },
        };

        var rightActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (!isCustomTab)
        {
            var restoreBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Content = "恢复默认模型",
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(8, 4),
            };
            restoreBtn.Click += (_, _) => RestoreDefaultModelsForCurrentProvider();
            rightActions.Children.Add(restoreBtn);
        }

        var fetchBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = "获取可用模型",
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(8, 4),
        };
        fetchBtn.Click += (_, _) => RequestFetchModels(isCustomTab);
        onFetchButtonCreated(fetchBtn);
        rightActions.Children.Add(fetchBtn);

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        headerGrid.Children.Add(leftHeader);
        Grid.SetColumn(rightActions, 1);
        headerGrid.Children.Add(rightActions);

        var addBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = "+ 添加模型",
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(6, 4),
        };
        addBtn.Click += (_, _) =>
        {
            var newRow = new EditableModelRow
            {
                Id = string.Empty,
                DisplayName = string.Empty,
                ContextWindow = 128_000,
                MaxOutputTokens = 8_192,
                SupportsTextInput = true,
                SupportsImageInput = false,
                SupportsReasoning = false,
                IsExpanded = true,
            };
            if (isCustomTab)
            {
                _customModels.Add(newRow);
                RebuildCustomModelRows();
            }
            else
            {
                _thirdPartyModels.Add(newRow);
                _thirdPartyModelsCustomized = true;
                RebuildThirdPartyModelRows();
            }
        };

        return new StackPanel
        {
            Spacing = 10,
            Children = { headerGrid, candidateHost, rowsHost, addBtn, fetchFeedback },
        };
    }

    private void RequestFetchModels(bool isCustomTab)
    {
        var btn = isCustomTab ? _customFetchBtn : _thirdPartyFetchBtn;
        var feedback = isCustomTab ? _customFetchFeedback : _thirdPartyFetchFeedback;

        string? providerId;
        string? baseUrl;
        string proto;
        string? apiKey;

        if (isCustomTab)
        {
            providerId = _editingProfileId;
            baseUrl = _customBaseUrlInput.Text?.Trim();
            proto = _customProtocolPicker.SelectedIndex >= 0 && _customProtocolPicker.SelectedIndex < ProtocolOptions.Length
                ? ProtocolOptions[_customProtocolPicker.SelectedIndex].Key
                : "openai";
            apiKey = _customApiKeyInput.Text?.Trim();
        }
        else
        {
            providerId = (_builtInProviderSelect.SelectedItem as SelectOption)?.Value as string ?? _selectedProviderId;
            var builtIn = _builtInProviders.FirstOrDefault(
                p => string.Equals(p.ProviderId, providerId, StringComparison.OrdinalIgnoreCase));
            var overrideUrl = _baseUrlInput.Text?.Trim();
            baseUrl = !string.IsNullOrWhiteSpace(overrideUrl) ? overrideUrl : builtIn?.BaseUrl;
            proto = _protocolPicker.SelectedIndex >= 0 && _protocolPicker.SelectedIndex < ProtocolOptions.Length
                ? ProtocolOptions[_protocolPicker.SelectedIndex].Key
                : (builtIn?.Protocol ?? "openai");
            apiKey = _apiKeyInput.Text?.Trim();
        }

        if (btn is not null)
        {
            btn.IsEnabled = false;
            btn.Content = "获取中…";
        }
        feedback.Text = "正在从提供商接口拉取可用模型…";
        DshTheme.Bind(feedback, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        FetchProviderModelsRequested?.Invoke(new FetchProviderModelsCommand
        {
            RequestId = Guid.NewGuid().ToString("N"),
            ProviderId = providerId,
            BaseUrl = baseUrl,
            Protocol = proto,
            ApiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey,
        });
    }

    private void LoadThirdPartyModelRowsForProvider(string providerId)
    {
        _thirdPartyModels.Clear();
        _thirdPartyFetchFeedback.Text = string.Empty;

        var saved = _savedProfiles.FirstOrDefault(
            p => string.Equals(p.ProviderId, providerId, StringComparison.OrdinalIgnoreCase));
        var builtIn = _builtInProviders.FirstOrDefault(
            p => string.Equals(p.ProviderId, providerId, StringComparison.OrdinalIgnoreCase));

        if (saved?.CustomModels is { Count: > 0 } customModels)
        {
            _thirdPartyModelsCustomized = true;
            for (var i = 0; i < customModels.Count; i++)
                _thirdPartyModels.Add(EditableModelRow.FromEntry(customModels[i], expanded: i == 0));
        }
        else
        {
            _thirdPartyModelsCustomized = false;
            if (builtIn?.DefaultModels is { Count: > 0 } defaults)
            {
                for (var i = 0; i < defaults.Count; i++)
                    _thirdPartyModels.Add(EditableModelRow.FromEntry(defaults[i], expanded: i == 0));
            }
            else if (!string.IsNullOrWhiteSpace(builtIn?.DefaultModel))
            {
                _thirdPartyModels.Add(EditableModelRow.FromEntry(
                    new ProviderModelEntry(builtIn.DefaultModel, builtIn.DefaultModel), expanded: true));
            }
        }

        RebuildThirdPartyModelRows();
    }

    private void RestoreDefaultModelsForCurrentProvider()
    {
        var pid = (_builtInProviderSelect.SelectedItem as SelectOption)?.Value as string
            ?? _selectedProviderId
            ?? "deepseek";
        var builtIn = _builtInProviders.FirstOrDefault(
            p => string.Equals(p.ProviderId, pid, StringComparison.OrdinalIgnoreCase));

        _thirdPartyModels.Clear();
        _thirdPartyModelsCustomized = false;
        if (builtIn?.DefaultModels is { Count: > 0 } defaults)
        {
            for (var i = 0; i < defaults.Count; i++)
                _thirdPartyModels.Add(EditableModelRow.FromEntry(defaults[i], expanded: i == 0));
        }
        else if (!string.IsNullOrWhiteSpace(builtIn?.DefaultModel))
        {
            _thirdPartyModels.Add(EditableModelRow.FromEntry(
                new ProviderModelEntry(builtIn.DefaultModel, builtIn.DefaultModel), expanded: true));
        }

        _thirdPartyFetchFeedback.Text = "已恢复默认模型目录，点击右下角「保存」生效。";
        DshTheme.Bind(_thirdPartyFetchFeedback, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        RebuildThirdPartyModelRows();
    }

    private void RebuildThirdPartyModelRows()
    {
        _thirdPartyCatalogStatus.Text = _thirdPartyModelsCustomized ? "已自定义模型目录" : "默认模型目录";
        RebuildModelRowsCore(_thirdPartyModelRowsHost, _thirdPartyModels, isCustomTab: false);
    }

    private void RebuildCustomModelRows()
    {
        _customCatalogStatus.Text = _customModels.Count > 0
            ? $"已配置 {_customModels.Count} 个自定义模型"
            : "尚未添加模型，可点击「+ 添加模型」或「获取可用模型」";
        RebuildModelRowsCore(_customModelRowsHost, _customModels, isCustomTab: true);
    }

    private void RebuildModelRowsCore(StackPanel host, List<EditableModelRow> rows, bool isCustomTab)
    {
        host.Children.Clear();
        if (rows.Count == 0)
        {
            host.Children.Add(Body("暂无模型条目，点击下方「+ 添加模型」或右上角「获取可用模型」。"));
            return;
        }

        for (var i = 0; i < rows.Count; i++)
            host.Children.Add(BuildEditableModelCard(rows, rows[i], isCustomTab));
    }

    /// <summary>
    /// 解析模型容量文本（对齐 DSH DeepSeekModelsEditor.tsx:24-48：支持纯数字及十进制 K/M 后缀，如 131072、256K、1M）。
    /// </summary>
    public static int? ParseCapacity(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim();
        var scale = 1.0;
        var last = char.ToLowerInvariant(trimmed[^1]);
        if (last == 'k')
        {
            scale = 1_000.0;
            trimmed = trimmed[..^1].Trim();
        }
        else if (last == 'm')
        {
            scale = 1_000_000.0;
            trimmed = trimmed[..^1].Trim();
        }

        if (!double.TryParse(trimmed, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var num))
            return null;

        var scaled = num * scale;
        if (scaled <= 0 || scaled > int.MaxValue || double.IsNaN(scaled) || double.IsInfinity(scaled))
            return null;

        var rounded = Math.Round(scaled);
        return Math.Abs(scaled - rounded) < 1e-6 ? (int)rounded : (int)scaled;
    }

    /// <summary>
    /// 将存储的 token 容量格式化为最短 K/M 记法（对齐 DSH DeepSeekModelsEditor.tsx:57-62：1000000→1M，256000→256K，131072→131072）。
    /// </summary>
    public static string FormatCapacity(int value)
    {
        if (value <= 0) return string.Empty;
        if (value % 1_000_000 == 0) return $"{value / 1_000_000}M";
        if (value % 1_000 == 0) return $"{value / 1_000}K";
        return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private Control BuildEditableModelCard(List<EditableModelRow> list, EditableModelRow row, bool isCustomTab)
    {
        void MarkCustomized()
        {
            if (!isCustomTab)
            {
                _thirdPartyModelsCustomized = true;
                _thirdPartyCatalogStatus.Text = "已自定义模型目录";
            }
        }

        void RebuildParent()
        {
            if (isCustomTab) RebuildCustomModelRows();
            else
            {
                _thirdPartyModelsCustomized = true;
                RebuildThirdPartyModelRows();
            }
        }

        var idx = list.IndexOf(row);

        // 对齐 DSH ModelRow.tsx:105-128：支持条目顺序调整（↑ / ↓ 排序钮）
        var upIcon = new LucideIcon { Kind = LucideIconKind.ChevronUp, Size = 12 };
        var downIcon = new LucideIcon { Kind = LucideIconKind.ChevronDown, Size = 12 };
        DshTheme.Bind(upIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);
        DshTheme.Bind(downIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

        var moveUpBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = upIcon,
            Width = 18,
            Height = 14,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            IsEnabled = idx > 0,
        };
        ToolTip.SetTip(moveUpBtn, "上移该模型");
        moveUpBtn.Click += (_, _) =>
        {
            var cur = list.IndexOf(row);
            if (cur <= 0) return;
            list.RemoveAt(cur);
            list.Insert(cur - 1, row);
            RebuildParent();
        };

        var moveDownBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = downIcon,
            Width = 18,
            Height = 14,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            IsEnabled = idx >= 0 && idx < list.Count - 1,
        };
        ToolTip.SetTip(moveDownBtn, "下移该模型");
        moveDownBtn.Click += (_, _) =>
        {
            var cur = list.IndexOf(row);
            if (cur < 0 || cur >= list.Count - 1) return;
            list.RemoveAt(cur);
            list.Insert(cur + 1, row);
            RebuildParent();
        };

        var reorderControls = new StackPanel
        {
            Spacing = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { moveUpBtn, moveDownBtn },
        };

        var idInput = new ArcInput
        {
            Label = "模型 ID",
            IsLabelVisible = false,
            PlaceholderText = "例如 mimo-v2.5 / deepseek-chat",
            Text = row.Id,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        idInput.PropertyChanged += (_, e) =>
        {
            if (e.Property != ArcInput.TextProperty) return;
            var next = idInput.Text ?? string.Empty;
            if (next == row.Id) return;
            row.Id = next;
            MarkCustomized();
        };

        var nameInput = new ArcInput
        {
            Label = "显示名称",
            IsLabelVisible = false,
            PlaceholderText = "留空时使用模型 ID",
            Text = row.DisplayName,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        nameInput.PropertyChanged += (_, e) =>
        {
            if (e.Property != ArcInput.TextProperty) return;
            var next = nameInput.Text ?? string.Empty;
            if (next == row.DisplayName) return;
            row.DisplayName = next;
            MarkCustomized();
        };

        var detailsPanel = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(0, 10, 0, 0),
            IsVisible = row.IsExpanded,
        };

        var chevronIcon = new LucideIcon
        {
            Kind = row.IsExpanded ? LucideIconKind.ChevronDown : LucideIconKind.ChevronRight,
            Size = 14,
        };
        DshTheme.Bind(chevronIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
        var expandBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = chevronIcon,
            Width = 26,
            Height = 26,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
        };
        ToolTip.SetTip(expandBtn, "展开或折叠模型选项");
        expandBtn.Click += (_, _) =>
        {
            row.IsExpanded = !row.IsExpanded;
            detailsPanel.IsVisible = row.IsExpanded;
            chevronIcon.Kind = row.IsExpanded ? LucideIconKind.ChevronDown : LucideIconKind.ChevronRight;
        };

        var trashIcon = new LucideIcon { Kind = LucideIconKind.Trash2, Size = 14 };
        DshTheme.Bind(trashIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
        var deleteBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = trashIcon,
            Width = 26,
            Height = 26,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
        };
        ToolTip.SetTip(deleteBtn, "删除模型");
        deleteBtn.Click += (_, _) =>
        {
            list.Remove(row);
            RebuildParent();
        };

        var topRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,*,Auto,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(reorderControls, 0);
        Grid.SetColumn(idInput, 1);
        Grid.SetColumn(nameInput, 2);
        Grid.SetColumn(expandBtn, 3);
        Grid.SetColumn(deleteBtn, 4);
        topRow.Children.Add(reorderControls);
        topRow.Children.Add(idInput);
        topRow.Children.Add(nameInput);
        topRow.Children.Add(expandBtn);
        topRow.Children.Add(deleteBtn);

        // 展开能力参数：上下文窗口 + 最大输出 token 数（对齐 DSH 支持 1M / 256K / 131072；
        // 使用 Arc 1.3.4 LazyValueField 静息零编辑器开销，点击才懒挂载输入框）
        var ctxFormatted = FormatCapacity(row.ContextWindow);
        var ctxInput = new LazyValueField
        {
            Label = "上下文窗口",
            PlaceholderText = "1M",
            Value = ctxFormatted,
            OriginalValue = ctxFormatted,
            Unit = "tokens",
            Size = ControlSize.Small,
            CommitMode = LazyValueCommitMode.Immediate,
            CommitOnLostFocus = true,
            SelectAllOnEdit = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(ctxInput, "ModelContextWindowField");
        AutomationProperties.SetName(ctxInput, $"{row.Id} 上下文窗口");
        ctxInput.ValueCommitted += (_, _) =>
        {
            if (ParseCapacity(ctxInput.Value) is { } v && v != row.ContextWindow)
            {
                row.ContextWindow = v;
                MarkCustomized();
            }
        };

        var outFormatted = FormatCapacity(row.MaxOutputTokens);
        var outInput = new LazyValueField
        {
            Label = "最大输出 token 数",
            PlaceholderText = "128K",
            Value = outFormatted,
            OriginalValue = outFormatted,
            Unit = "tokens",
            Size = ControlSize.Small,
            CommitMode = LazyValueCommitMode.Immediate,
            CommitOnLostFocus = true,
            SelectAllOnEdit = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(outInput, "ModelMaxOutputTokensField");
        AutomationProperties.SetName(outInput, $"{row.Id} 最大输出 token 数");
        outInput.ValueCommitted += (_, _) =>
        {
            if (ParseCapacity(outInput.Value) is { } v && v != row.MaxOutputTokens)
            {
                row.MaxOutputTokens = v;
                MarkCustomized();
            }
        };

        var capsGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ColumnSpacing = 12,
        };
        var ctxStack = new StackPanel
        {
            Spacing = 4,
            Children = { SubFieldLabel("上下文窗口"), ctxInput },
        };
        var outStack = new StackPanel
        {
            Spacing = 4,
            Children = { SubFieldLabel("最大输出 token 数"), outInput },
        };
        Grid.SetColumn(ctxStack, 0);
        Grid.SetColumn(outStack, 1);
        capsGrid.Children.Add(ctxStack);
        capsGrid.Children.Add(outStack);

        // 对齐 DSH ModelInputTypes.tsx:39-44：输入类型仅含「文本」「图片」，且禁止取消最后一个已勾选项
        if (!row.SupportsTextInput && !row.SupportsImageInput)
            row.SupportsTextInput = true;

        var textCheck = new TKCode.Arc.Checkbox
        {
            Content = "文本",
            IsChecked = row.SupportsTextInput,
            FontSize = 12,
        };
        var imageCheck = new TKCode.Arc.Checkbox
        {
            Content = "图片",
            IsChecked = row.SupportsImageInput,
            FontSize = 12,
        };

        void SyncInputTypeGuard()
        {
            var onlyText = row.SupportsTextInput && !row.SupportsImageInput;
            var onlyImage = !row.SupportsTextInput && row.SupportsImageInput;
            textCheck.IsEnabled = !onlyText;
            imageCheck.IsEnabled = !onlyImage;
        }
        SyncInputTypeGuard();

        textCheck.IsCheckedChanged += (_, _) =>
        {
            row.SupportsTextInput = textCheck.IsChecked == true;
            SyncInputTypeGuard();
            MarkCustomized();
        };

        imageCheck.IsCheckedChanged += (_, _) =>
        {
            row.SupportsImageInput = imageCheck.IsChecked == true;
            SyncInputTypeGuard();
            MarkCustomized();
        };

        var inputTypesRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Children = { textCheck, imageCheck },
        };

        // 对齐 DSH ModelReasoningEfforts.tsx:186-199：推理等级作为独立开关行，与输入类型分离
        var reasoningSwitch = new TKCode.Arc.Switch
        {
            IsChecked = row.SupportsReasoning,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(reasoningSwitch, "推理等级开关");
        reasoningSwitch.IsCheckedChanged += (_, _) =>
        {
            row.SupportsReasoning = reasoningSwitch.IsChecked == true;
            MarkCustomized();
        };

        var reasoningRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        SubFieldLabel("推理等级"),
                        BuildHelpTip("开启后，对话输入框的模型选择器将为该模型提供 Low / Medium / High 推理强度切换。"),
                    },
                },
            },
        };
        Grid.SetColumn(reasoningSwitch, 1);
        reasoningRow.Children.Add(reasoningSwitch);

        detailsPanel.Children.Add(capsGrid);
        detailsPanel.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children = { SubFieldLabel("输入类型"), inputTypesRow },
        });
        detailsPanel.Children.Add(reasoningRow);

        var card = new Border
        {
            Padding = new Thickness(12, 10),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Children = { topRow, detailsPanel },
            },
        };
        DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return card;
    }

    private static TextBlock SubFieldLabel(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        return tb;
    }

    private static string? ValidateEditableModels(IReadOnlyList<EditableModelRow> rows, bool requireAtLeastOne)
    {
        if (requireAtLeastOne && rows.Count == 0)
            return "自定义模型 API 至少需要一个模型。";

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rows.Count; i++)
        {
            var id = rows[i].Id?.Trim() ?? string.Empty;
            if (id.Length == 0)
                return $"模型 {i + 1}：模型 ID 不能为空。";
            if (!seen.Add(id))
                return $"模型 {i + 1}：模型 ID「{id}」不能重复。";
        }
        return null;
    }

    private void EmitProviderSave(bool clearKey)
    {
        if (_updatingProviderForm) return;

        // 对齐 DSH DeepSeekModelsEditor.tsx:94-133 & CustomProviderCard.tsx:143-155：保存前校验模型 ID 非空且唯一
        if (!clearKey)
        {
            var rowsToCheck = _isCustomMode ? _customModels : (_thirdPartyModelsCustomized ? _thirdPartyModels : null);
            if (rowsToCheck is not null)
            {
                var modelErr = ValidateEditableModels(rowsToCheck, requireAtLeastOne: _isCustomMode);
                if (modelErr is not null)
                {
                    _saveFeedback.Text = modelErr;
                    DshTheme.Bind(_saveFeedback, TextBlock.ForegroundProperty, () => DshTheme.Danger);
                    return;
                }
            }
        }

        string proto;
        string? keyText;
        string? providerId;
        string? displayName = null;
        string baseUrl;
        string model;
        string retryPolicy;
        List<ProviderModelEntry>? customModelsPayload = null;
        var resetCustomModels = false;

        if (_isCustomMode)
        {
            proto = _customProtocolPicker.SelectedIndex >= 0 && _customProtocolPicker.SelectedIndex < ProtocolOptions.Length
                ? ProtocolOptions[_customProtocolPicker.SelectedIndex].Key
                : "openai";
            displayName = _customNameInput.Text?.Trim();
            baseUrl = _customBaseUrlInput.Text?.Trim() ?? string.Empty;
            keyText = _customApiKeyInput.Text?.Trim();
            retryPolicy = GetSelectedRetryPolicy(_customRetryPolicySelect);

            var validCustomModels = _customModels
                .Where(m => !string.IsNullOrWhiteSpace(m.Id))
                .Select(m => m.ToEntry())
                .ToList();
            customModelsPayload = validCustomModels.Count > 0 ? validCustomModels : null;
            model = validCustomModels.FirstOrDefault()?.Id ?? string.Empty;

            if (!clearKey && string.IsNullOrWhiteSpace(displayName))
            {
                _saveFeedback.Text = "请填写自定义提供商名称（例如 Astra 或 Ollama）。";
                DshTheme.Bind(_saveFeedback, TextBlock.ForegroundProperty, () => DshTheme.Danger);
                return;
            }
            if (!clearKey && string.IsNullOrWhiteSpace(baseUrl))
            {
                _saveFeedback.Text = "请填写自定义模型的 API 地址（Base URL）。";
                DshTheme.Bind(_saveFeedback, TextBlock.ForegroundProperty, () => DshTheme.Danger);
                return;
            }

            if (!string.IsNullOrWhiteSpace(_editingProfileId))
            {
                providerId = _editingProfileId;
            }
            else
            {
                var slug = new string((displayName ?? string.Empty)
                    .ToLowerInvariant()
                    .Where(c => char.IsLetterOrDigit(c) || c == '-')
                    .ToArray());
                providerId = slug.Length > 0 ? $"custom-{slug}" : $"custom-{Guid.NewGuid():N}"[..12];
            }
        }
        else
        {
            proto = _protocolPicker.SelectedIndex >= 0 && _protocolPicker.SelectedIndex < ProtocolOptions.Length
                ? ProtocolOptions[_protocolPicker.SelectedIndex].Key
                : "openai";
            keyText = _apiKeyInput.Text?.Trim();
            providerId = (_builtInProviderSelect.SelectedItem as SelectOption)?.Value as string
                ?? _selectedProviderId;
            baseUrl = _baseUrlInput.Text?.Trim() ?? string.Empty;
            retryPolicy = GetSelectedRetryPolicy(_retryPolicySelect);

            var validModels = _thirdPartyModels
                .Where(m => !string.IsNullOrWhiteSpace(m.Id))
                .Select(m => m.ToEntry())
                .ToList();
            if (_thirdPartyModelsCustomized)
                customModelsPayload = validModels.Count > 0 ? validModels : null;
            else
                resetCustomModels = true;

            model = validModels.FirstOrDefault()?.Id ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(providerId))
            {
                var builtIn = _builtInProviders.FirstOrDefault(
                    p => string.Equals(p.ProviderId, providerId, StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrWhiteSpace(baseUrl) && builtIn is not null)
                    baseUrl = builtIn.BaseUrl;
                if (string.IsNullOrWhiteSpace(model) && builtIn?.DefaultModel is { Length: > 0 } dm)
                    model = dm;
                if (!string.IsNullOrWhiteSpace(builtIn?.DisplayName))
                    displayName = builtIn.DisplayName;
                else if (string.Equals(providerId, "deepseek", StringComparison.OrdinalIgnoreCase))
                    displayName = "DeepSeek";
            }
        }

        _saveFeedback.Text = "正在保存并应用…";
        DshTheme.Bind(_saveFeedback, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        ProviderConfigSaveRequested?.Invoke(new UpdateProviderConfigCommand
        {
            RequestId = Guid.NewGuid().ToString("N"),
            ProviderId = providerId,
            DisplayName = displayName,
            IsCustom = _isCustomMode,
            BaseUrl = baseUrl,
            Model = model,
            Protocol = proto,
            ApiKey = clearKey || string.IsNullOrEmpty(keyText) ? null : keyText,
            ClearApiKey = clearKey,
            RetryPolicy = retryPolicy,
            CustomModels = customModelsPayload,
            ResetCustomModels = resetCustomModels,
        });
    }

    private void RebuildModelList()
    {
        _modelList.Children.Clear();
        var query = _modelSearch.Text?.Trim() ?? string.Empty;

        var filtered = string.IsNullOrEmpty(query)
            ? _allModels
            : _allModels.Where(m =>
                m.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                || m.ProviderId.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToArray();

        if (filtered.Count == 0 && _allModels.Count > 0)
        {
            _modelList.Children.Add(Body($"没有匹配「{query}」的模型。"));
            return;
        }

        var maxPerGroup = string.IsNullOrEmpty(query) ? 8 : 20;

        foreach (var group in filtered
                     .GroupBy(m => m.ProviderId)
                     .OrderBy(g => g.Any(m => m.Id == _currentModelId) ? 0 : 1)
                     .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var groupHeader = new TextBlock
            {
                Text = $"{group.Key}（{group.Count()}）",
                Margin = new Thickness(0, 10, 0, 4),
            };
            DshTheme.Bind(groupHeader, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            _modelList.Children.Add(groupHeader);

            var ordered = group
                .OrderBy(m => m.Id == _currentModelId ? 0 : 1)
                .ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase);

            foreach (var m in ordered.Take(maxPerGroup))
            {
                var isCurrent = m.Id == _currentModelId;
                Control action;
                if (isCurrent)
                {
                    action = Body("当前使用");
                }
                else
                {
                    var useBtn = new ArcButton
                    {
                        Variant = ButtonVariant.Ghost,
                        Size = ControlSize.Small,
                        Content = "使用",
                    };
                    var targetModel = m.Id;
                    var targetProvider = m.ProviderId;
                    useBtn.Click += (_, _) =>
                    {
                        _selectedProviderId = targetProvider;
                        ModelSelectRequested?.Invoke(targetModel);
                        ModelSelectWithProviderRequested?.Invoke(targetModel, targetProvider);
                    };
                    action = useBtn;
                }

                _modelList.Children.Add(RowWithControl(
                    (isCurrent ? "● " : "") + m.Id,
                    DescribeModel(m),
                    action));
            }

            if (group.Count() > maxPerGroup)
            {
                var more = Body($"… 另有 {group.Count() - maxPerGroup} 个，可在上方搜索框筛选");
                more.Margin = new Thickness(0, 2, 0, 0);
                _modelList.Children.Add(more);
            }
        }
    }

    private void RefreshKeyDiagnosticsFromEnv()
    {
        var key = Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_KEY");
        _keySourceText.Text = string.IsNullOrWhiteSpace(key)
            ? "未配置（可在此输入保存，或通过环境变量 DOUGONG_PROVIDER_KEY 提供）"
            : "环境变量（DOUGONG_PROVIDER_KEY）";
        _keyShapeText.Text = DescribeKeyShape(key);
        _clearKeyBtn.IsEnabled = false;
    }

    private static string DescribeKeyShape(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "—";

        var notes = new List<string> { $"{key.Length} 字符" };
        if (key.StartsWith("sk-", StringComparison.Ordinal))
            notes.Add("sk- 前缀");
        else
            notes.Add("非 sk- 前缀");

        if (char.IsWhiteSpace(key[0]) || char.IsWhiteSpace(key[^1]))
            notes.Add("提示：首尾含空白字符");
        if (key.Contains('"') || key.Contains('\''))
            notes.Add("提示：含引号");

        return string.Join(" · ", notes);
    }

    private string? CurrentModeKey() =>
        _detailPicker.SelectedIndex >= 0 && _detailPicker.SelectedIndex < ModeOptions.Length
            ? ModeOptions[_detailPicker.SelectedIndex].Key : null;

    private string CurrentTimingKey() =>
        _timingPicker.SelectedIndex >= 0 && _timingPicker.SelectedIndex < TimingOptions.Length
            ? TimingOptions[_timingPicker.SelectedIndex].Key : "completion";

    private string CurrentRepliesKey() =>
        _repliesPicker.SelectedIndex >= 0 && _repliesPicker.SelectedIndex < ReplyOptions.Length
            ? ReplyOptions[_repliesPicker.SelectedIndex].Key : "all";

    private void UpdatePolicySummary(string modeKey)
    {
        var p = ChatPresentation.Resolve(
            ChatPresentation.ParseMode(modeKey),
            ChatPresentation.ParseTiming(CurrentTimingKey()),
            ChatPresentation.ParseReplies(CurrentRepliesKey()));

        _policySummary.Text =
            $"{(p.FoldCompletedTurns ? "折叠完成的轮次" : "不折叠")} · " +
            $"分组标题{(p.StepGrouping switch
            {
                StepGroupingKind.Collapsed => "全部可折叠",
                StepGroupingKind.History => "仅历史轮次可折叠",
                _ => "不折叠",
            })} · " +
            $"过程细节{(p.LiveProcessDetail ? "显示" : "隐藏")} · " +
            $"推理预览{(p.SettledReasoningPreview ? "显示" : "隐藏")}";
    }

    private static string DescribeModel(ModelInfo m)
    {
        var parts = new List<string>
        {
            m.ContextWindow > 0 ? $"窗口 {FormatTokens(m.ContextWindow)}" : "窗口未知",
            m.MaxOutputTokens > 0 ? $"输出 {FormatTokens(m.MaxOutputTokens)}" : "输出未知",
        };
        if (m.SupportsReasoning) parts.Add("支持推理");
        return string.Join(" · ", parts);
    }

    private static string FormatTokens(int n) => n >= 1000 ? $"{n / 1000}K" : n.ToString();

    private static SettingsRow Row(string header, string description, Control value) => new()
    {
        Header = header,
        Description = description,
        Content = value,
    };

    private static SettingsRow RowWithControl(string header, string description, Control value)
    {
        value.VerticalAlignment = VerticalAlignment.Center;
        return new SettingsRow
        {
            Header = header,
            Description = description,
            Content = value,
        };
    }

    private static TextBlock Body(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        return tb;
    }
}
