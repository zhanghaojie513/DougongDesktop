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
    private readonly SegmentedControl _notificationsPicker = new();
    private bool _updatingNotifications;
    private readonly SegmentedControl _detailPicker = new();
    private readonly SegmentedControl _timingPicker = new();
    private readonly SegmentedControl _repliesPicker = new();
    private readonly TextBlock _policySummary = Body("—");
    private bool _updatingWorkDetail;
    private readonly TextBlock _engineSummary = Body("—");
    private readonly TextBlock _checkCount = Body("—");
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

    // ── 插件：子智能体 + 已加载清单 ───────────────────────────
    private readonly SegmentedControl _subagentDepthPicker = new();
    private readonly SegmentedControl _subagentConcPicker = new();
    private bool _updatingSubagent;
    private readonly TextBlock _pluginSummary = Body("—");
    private readonly StackPanel _pluginList = new() { Spacing = 0 };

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

    private static readonly int[] DepthOptions = [1, 2, 3, 4, 5];
    private static readonly int[] ConcurrencyOptions = [1, 2, 4, 6, 8];

    // ── 事件 ─────────────────────────────────────────────────
    public event Action<string>? ThemeAppearanceRequested;
    public event Action<bool>? NotificationsRequested;
    public event Action<string, string, string>? WorkDetailRequested;
    public event Action<string>? PermissionPresetRequested;
    public event Action<UpdateProviderConfigCommand>? ProviderConfigSaveRequested;
    public event Action<string>? ProviderProfileDeleteRequested;
    public event Action<FetchProviderModelsCommand>? FetchProviderModelsRequested;
    public event Action<string>? ModelSelectRequested;
    public event Action<string, string?>? ModelSelectWithProviderRequested;
    public event Action<int, int>? SubagentConfigRequested;
    public event Action<string, string, string>? MemorySaveRequested;
    public event Action<string>? MemoryDeleteRequested;
    public event Action<McpServerConfig>? McpServerSaveRequested;
    public event Action<string>? McpServerDeleteRequested;
    public event Action<AgentPresetInfo>? AgentPresetSaveRequested;
    public event Action<string>? AgentPresetDeleteRequested;
    public event Action<string>? AgentPresetActivateRequested;
    public event Action? ReconnectRequested;
    public event Action? OpenPluginsRequested;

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
        _mcpList.Children.Clear();
        if (servers.Count == 0)
        {
            _mcpList.Children.Add(Body("尚未配置 MCP 服务。配置保存于 ~/.dougong-desktop/mcp-servers.json。"));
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

        _updatingSubagent = true;
        try
        {
            var depthIdx = Array.IndexOf(DepthOptions, config.SubagentMaxDepth);
            _subagentDepthPicker.SelectedIndex = depthIdx >= 0 ? depthIdx : 2;
            var concIdx = Array.IndexOf(ConcurrencyOptions, config.SubagentMaxConcurrency);
            _subagentConcPicker.SelectedIndex = concIdx >= 0 ? concIdx : 2;
        }
        finally
        {
            _updatingSubagent = false;
        }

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

    public void SetPlugins(IReadOnlyList<LoadedExtension> plugins)
    {
        _pluginList.Children.Clear();
        _pluginSummary.Text = plugins.Count == 0 ? "无" : $"{plugins.Count} 个";

        if (plugins.Count == 0)
        {
            _pluginList.Children.Add(Body(
                "还没有加载任何第三方 UI 插件。可点击下方前往插件管理页安装，或通过环境变量 DOUGONG_UI_PLUGINS 指定插件目录。"));
            return;
        }

        foreach (var group in plugins
                     .GroupBy(p => p.Origin)
                     .OrderBy(g => g.Key))
        {
            var title = group.Key == SlotOccupantOrigin.BuiltIn ? "内置" : "第三方";
            var groupHeader = new TextBlock
            {
                Text = $"{title}（{group.Count()}）",
                Margin = new Thickness(0, 8, 0, 4),
            };
            DshTheme.Bind(groupHeader, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            _pluginList.Children.Add(groupHeader);

            foreach (var p in group)
            {
                var name = string.IsNullOrWhiteSpace(p.Extension.DisplayName)
                    ? p.Extension.Id
                    : $"{p.Extension.DisplayName}（{p.Extension.Id}）";

                _pluginList.Children.Add(Row(
                    name,
                    $"槽位 {p.Extension.SlotKey}" +
                    (string.IsNullOrWhiteSpace(p.Extension.SlotKeyValue)
                        ? ""
                        : $" / {p.Extension.SlotKeyValue}"),
                    Body(Path.GetFileName(p.AssemblyFile))));
            }
        }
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

    /// <summary>4. 插件：子智能体设置 + 已加载 UI 插件清单。</summary>
    private SettingsSection BuildPluginsSection()
    {
        AutomationProperties.SetName(_subagentDepthPicker, "子智能体最大委派深度");
        AutomationProperties.SetName(_subagentConcPicker, "子智能体最大并行数");

        foreach (var d in DepthOptions)
            _subagentDepthPicker.Items.Add(new SegmentedOption { Value = d.ToString(), Label = $"{d} 层" });
        foreach (var c in ConcurrencyOptions)
            _subagentConcPicker.Items.Add(new SegmentedOption { Value = c.ToString(), Label = $"{c} 个" });

        _subagentDepthPicker.SelectedIndex = 2; // 3 层
        _subagentConcPicker.SelectedIndex = 2;  // 4 个

        void OnSubagentChanged()
        {
            if (_updatingSubagent) return;
            var dIdx = _subagentDepthPicker.SelectedIndex;
            var cIdx = _subagentConcPicker.SelectedIndex;
            if (dIdx < 0 || dIdx >= DepthOptions.Length || cIdx < 0 || cIdx >= ConcurrencyOptions.Length)
                return;
            SubagentConfigRequested?.Invoke(DepthOptions[dIdx], ConcurrencyOptions[cIdx]);
        }

        _subagentDepthPicker.SelectionChanged += (_, _) => OnSubagentChanged();
        _subagentConcPicker.SelectionChanged += (_, _) => OnSubagentChanged();

        var openPluginsBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Content = "打开插件管理页",
        };
        openPluginsBtn.Click += (_, _) => OpenPluginsRequested?.Invoke();

        var mcpNameInput = new ArcInput
        {
            Label = "服务名称",
            IsLabelVisible = false,
            PlaceholderText = "例如 github / filesystem",
            Size = ControlSize.Small,
            Width = 130,
        };
        var mcpTransport = new SegmentedControl();
        mcpTransport.Items.Add(new SegmentedOption { Value = "stdio", Label = "stdio" });
        mcpTransport.Items.Add(new SegmentedOption { Value = "sse", Label = "SSE" });
        mcpTransport.SelectedIndex = 0;
        var mcpCmdInput = new ArcInput
        {
            Label = "命令或 URL",
            IsLabelVisible = false,
            PlaceholderText = "npx -y @modelcontextprotocol/server-... 或 https://...",
            Size = ControlSize.Small,
            MinWidth = 200,
        };
        var mcpAddBtn = new ArcButton
        {
            Content = "添加服务",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
        };
        mcpAddBtn.Click += (_, _) =>
        {
            var name = mcpNameInput.Text?.Trim();
            var cmd = mcpCmdInput.Text?.Trim();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(cmd)) return;
            var transport = mcpTransport.SelectedIndex == 1 ? "sse" : "stdio";
            mcpNameInput.Text = string.Empty;
            mcpCmdInput.Text = string.Empty;
            McpServerSaveRequested?.Invoke(new McpServerConfig(
                Id: string.Empty,
                Name: name,
                Transport: transport,
                CommandOrUrl: cmd,
                Enabled: true));
        };
        var mcpForm = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 6,
            LineSpacing = 6,
            Children = { mcpNameInput, mcpTransport, mcpCmdInput, mcpAddBtn },
        };
        SetMcpServers([]);

        return new SettingsSection
        {
            Header = "内置插件",
            Description = "子智能体委派配额、MCP 服务配置与已加载 UI 扩展清单。",
            Content = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    new SettingsGroup
                    {
                        Header = "子智能体（Subagent）",
                        Description = "控制主代理派发子代理的嵌套深度与并行上限，保存后写入本地配置。",
                        Items =
                        {
                            RowWithControl("最大委派深度", "防止子代理无限递归派发", _subagentDepthPicker),
                            RowWithControl("最大并行数", "同时运行的子代理数量上限", _subagentConcPicker),
                        },
                    },
                    new SettingsGroup
                    {
                        Header = "MCP 服务配置",
                        Description = "管理外部 Model Context Protocol 服务（stdio / SSE），持久化于 ~/.dougong-desktop/mcp-servers.json。",
                        Items =
                        {
                            RowWithControl("新增 MCP 服务", "填写名称、传输方式与启动命令或地址", mcpForm),
                            _mcpList,
                        },
                    },
                    new SettingsGroup
                    {
                        Header = "已加载插件",
                        Items =
                        {
                            Row("插件数量", "含内置与第三方", _pluginSummary),
                            RowWithControl("插件市场与目录", "安装、卸载或切换插件目录", openPluginsBtn),
                            _pluginList,
                        },
                    },
                },
            },
        };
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
        _agentPresetList.Children.Clear();
        if (presets.Count == 0)
        {
            _agentPresetList.Children.Add(Body("等待引擎加载 Agent 预设清单…"));
            return;
        }

        foreach (var preset in presets)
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

        // 展开能力参数：上下文窗口 + 最大输出 token 数（对齐 DSH 支持 1M / 256K / 131072）
        var ctxInput = new ArcInput
        {
            Label = "上下文窗口",
            IsLabelVisible = false,
            PlaceholderText = "1M",
            Text = FormatCapacity(row.ContextWindow),
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        ctxInput.PropertyChanged += (_, e) =>
        {
            if (e.Property != ArcInput.TextProperty) return;
            if (ParseCapacity(ctxInput.Text) is { } v && v != row.ContextWindow)
            {
                row.ContextWindow = v;
                MarkCustomized();
            }
        };

        var outInput = new ArcInput
        {
            Label = "最大输出 token 数",
            IsLabelVisible = false,
            PlaceholderText = "128K",
            Text = FormatCapacity(row.MaxOutputTokens),
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        outInput.PropertyChanged += (_, e) =>
        {
            if (e.Property != ArcInput.TextProperty) return;
            if (ParseCapacity(outInput.Text) is { } v && v != row.MaxOutputTokens)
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
