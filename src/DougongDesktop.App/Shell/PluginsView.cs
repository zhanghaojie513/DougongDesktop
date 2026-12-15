using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcAlert = TKCode.Arc.Alert;
using ArcBadge = TKCode.Arc.Badge;
using ArcButton = TKCode.Arc.Button;
using ArcEmptyState = TKCode.Arc.EmptyState;
using ArcInput = TKCode.Arc.Input;
using ArcPasswordField = TKCode.Arc.PasswordField;
using ArcSearchField = TKCode.Arc.SearchField;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 插件管理页：1:1 对齐 DSH 左侧「插件」页（<c>ui-plugin-manager/PluginManagerPage.tsx</c>）的 UI 骨架与真实内容。
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item><b>页面骨架</b>：单列居中 960px 内容流（非双栏 SettingsPage），顶部标题「插件」+ 副标题「安装、启用和配置插件」+ ⓘ 说明 + 「刷新」与「+ 添加插件 ⌄」组合按钮 + 动态视图标签（已安装 / 发现 / 连接器）；</item>
///   <item><b>内置插件配置</b>：精确对齐 DSH 官方 4 项（子智能体 / 网页搜索与获取 / Agent 循环 / 终端），点击进入页内独立详情表单，实时读写引擎持久化配置；</item>
///   <item><b>实验性插件</b>：主列表 + 「更多 >」全量页，每项带真实持久化开关（如「自定义插件索引」动态控制「发现」标签页、「连接器（MCP）」动态控制「连接器」标签页、「分栏停靠工作区」实时切换右栏 Dock 模式）；</item>
///   <item><b>已安装插件</b>：展示已加载的第三方扩展与内置组合包，支持来源筛选、热卸载、目录配置与扫描诊断；</item>
///   <item><b>发现 &amp; 连接器</b>：内置 NuGet v3 / JSON / 本地 .nupkg 插件市场与 MCP 连接器管理。</item>
/// </list>
/// </remarks>
public sealed class PluginsView : UserControl
{
    public static class TabKeys
    {
        public const string Installed = "installed";
        public const string Discover = "discover";
        public const string Connectors = "connectors";
    }

    public static class ExperimentalIds
    {
        // 主列表 6 项（与 DSH EXTENSION_BUNDLES + 主列表顺序 1:1 对齐）
        public const string VoiceInput = "voice-input";
        public const string ReadAloud = "read-aloud";
        public const string CustomPluginMarket = "custom-plugin-market";
        public const string AutoReview = "auto-review";
        public const string ForgeWorktree = "forge-worktree";
        public const string Connectors = "connectors";

        // 「更多」13 项（与 DSH MORE_BUNDLES 顺序 1:1 对齐）
        public const string InspectorProfile = "inspector-profile";
        public const string ComputerUse = "cua-bundle";
        public const string Timeline = "timeline";
        public const string PersistentTerminal = "persistent-terminal";
        public const string CotTranslation = "cot-translation";
        public const string SessionSearch = "session-search";
        public const string SessionTitles = "session-titles";
        public const string BadgeSkill = "badge-skill";
        public const string RalphLoop = "ralph-loop";
        public const string ChatImport = "chat-import";
        public const string OfficePreview = "office-preview";
        public const string SubagentCodex = "subagent-codex";
        public const string SubagentClaudeCode = "subagent-claude-code";
    }

    public sealed record ExperimentalPluginDescriptor(
        string Id,
        string Title,
        string Description,
        LucideIconKind Icon,
        bool DefaultEnabled = false,
        bool InMoreOnly = false,
        bool ShowExperimentalBadge = true);

    /// <summary>
    /// 实验性插件与可选官方包目录：主列表 6 项 +「更多」13 项（共 19 项），
    /// 名称、说明、顺序与「实验性」标签完全对齐 DSH（<c>official-bundles/plugin-manager.ts</c>）。
    /// </summary>
    public static readonly IReadOnlyList<ExperimentalPluginDescriptor> ExperimentalCatalog =
    [
        // ── 主列表 6 项（默认均关闭，开启后持久化并立即生效）──
        new(ExperimentalIds.VoiceInput, "语音输入",
            "配置语音识别服务或下载本地 SenseVoice 模型后，使用录音转写为文字输入。",
            LucideIconKind.Mic),
        new(ExperimentalIds.ReadAloud, "语音朗读",
            "配置语音合成服务后，朗读助手回复内容。",
            LucideIconKind.Volume2),
        new(ExperimentalIds.CustomPluginMarket, "自定义插件索引",
            "在插件页添加“发现”标签页，从你添加的插件索引中浏览和安装插件。",
            LucideIconKind.Compass),
        new(ExperimentalIds.AutoReview, "自动授权审查",
            "提供“自动审查”访问模式：每次工具调用前，由模型对照你的要求检查，获准的调用立即运行，被拒绝的调用等你审批。",
            LucideIconKind.ShieldCheck),
        new(ExperimentalIds.ForgeWorktree, "变更请求与工作树",
            "在会话侧栏集中跟踪关联的代码变更请求，支持 GitHub PR 以及 GitLab MR：查看检查状态、评审意见与代码差异，并把修改建议交给智能体继续处理。也可查看本地改动，用独立工作树隔离任务。GitHub 功能需要本机安装 gh 并登录。GitLab 合并请求需要本机安装 glab 并登录。",
            LucideIconKind.GitBranch),
        new(ExperimentalIds.Connectors, "连接器",
            "在“插件”页新增“连接器”标签，可查看、安装和打开连接器（含 MCP 服务）。",
            LucideIconKind.Plug),

        // ── 「更多」13 项（默认仅在「更多」页列出；开启后自动加入主列表）──
        new(ExperimentalIds.InspectorProfile, "开发者工具",
            "用于排查问题：在「会话数据诊断」中查看为会话记录的内容，在「统计」页签查看每轮/每步的上下文、耗时、缓存和工具成本。",
            LucideIconKind.Wrench, InMoreOnly: true),
        new(ExperimentalIds.ComputerUse, "自动电脑操作",
            "允许智能体直接操作电脑上的应用程序。",
            LucideIconKind.Monitor, InMoreOnly: true),
        new(ExperimentalIds.Timeline, "时间线",
            "在长程任务中替代待办工具。智能体主动维护任务树，你可以通过实时进度条和定时报告跟踪进展。",
            LucideIconKind.Activity, InMoreOnly: true),
        new(ExperimentalIds.PersistentTerminal, "持久终端",
            "为智能体提供以侧栏标签页打开的终端，你可以旁观，也可以直接在其中键入来接管。进程在多次工具调用之间持续运行，因此它可以启动开发服务器或 REPL，稍后再读取输出；它也能读取你自己打开的终端。",
            LucideIconKind.Terminal, InMoreOnly: true),
        new(ExperimentalIds.CotTranslation, "思考过程机器翻译",
            "智能体输出时，把展开的“思考”行翻译成你选择的语言，点击“查看原文”可切换回原文。",
            LucideIconKind.Languages, InMoreOnly: true),
        new(ExperimentalIds.SessionSearch, "会话搜索",
            "询问以往的工作，例如“上周我们是怎么修好连接池泄漏的？”，智能体会搜索同一工作区的历史会话来回答。",
            LucideIconKind.Search, InMoreOnly: true),
        new(ExperimentalIds.SessionTitles, "随对话更新的标题",
            "根据你的所有消息生成会话标题，并在主要任务变化时更新，而不是只根据第一条消息生成。",
            LucideIconKind.Sparkles, InMoreOnly: true),
        new(ExperimentalIds.BadgeSkill, "徽章技能",
            "让 Agent 为文档、PR 等产出添加项目徽章。",
            LucideIconKind.Award, InMoreOnly: true),
        new(ExperimentalIds.RalphLoop, "Ralph 循环",
            "要求用 Ralph 循环完成一个目标后，智能体会一轮接一轮地启动新的智能体处理它，直到目标达成、报告受阻或达到轮次上限。",
            LucideIconKind.Repeat, InMoreOnly: true),
        new(ExperimentalIds.ChatImport, "会话导入",
            "点击“新建会话”旁的按钮上传导出的会话 ZIP 文件，每段对话都会成为所选工作区中的一个会话。",
            LucideIconKind.Archive, InMoreOnly: true),
        new(ExperimentalIds.OfficePreview, "Office 只读预览",
            "实验性原生 Office 只读预览。默认关闭，仅在桌面端中渲染。",
            LucideIconKind.FileText, InMoreOnly: true),
        new(ExperimentalIds.SubagentCodex, "Codex 子智能体",
            "使用 Codex 原生认证和设置委派单个任务。",
            LucideIconKind.Cpu, InMoreOnly: true, ShowExperimentalBadge: false),
        new(ExperimentalIds.SubagentClaudeCode, "Claude Code 子智能体",
            "使用 Claude Code 原生认证和设置委派单个任务。",
            LucideIconKind.Cpu, InMoreOnly: true, ShowExperimentalBadge: false),
    ];

    private static readonly (PluginFilterKind Kind, string Value, string Label)[] FilterOptions =
    [
        (PluginFilterKind.All, "all", "全部"),
        (PluginFilterKind.Installed, "installed", "第三方"),
        (PluginFilterKind.BuiltIn, "builtin", "内置"),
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

    // ── 页面骨架控件 ────────────────────────────────────────────
    private readonly StackPanel _mainHeaderBar = new() { Spacing = 14 };
    private readonly Border _infoBanner = new() { IsVisible = false };
    private readonly SegmentedControl _viewTabs = new();
    private readonly List<string> _visibleTabKeys = [];
    private bool _updatingTabs;
    private string _activeTabKey = TabKeys.Installed;

    private readonly StackPanel _installedTabBody = new() { Spacing = 28 };
    private readonly StackPanel _discoverTabBody = new() { Spacing = 18, IsVisible = false };
    private readonly StackPanel _connectorsTabBody = new() { Spacing = 18, IsVisible = false };
    private readonly StackPanel _subPageHost = new() { Spacing = 16, IsVisible = false };
    private readonly Grid _addPluginModalOverlay = new() { IsVisible = false };
    private Action? _playAddPluginModalEntrance;
    private readonly Grid _updateModalOverlay = new() { IsVisible = false };
    private readonly Border _updateModalCard = new();
    private Action? _playUpdateModalEntrance;
    private readonly Grid _confirmUninstallOverlay = new() { IsVisible = false };
    private readonly Border _confirmUninstallCard = new();
    private Action? _playConfirmUninstallEntrance;
    private readonly Grid _imageLightboxOverlay = new() { IsVisible = false };
    private readonly Border _imageLightboxCard = new();
    private Action? _playImageLightboxEntrance;
    private readonly TextBlock _updatesNoteText = new()
    {
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
    };
    private readonly Border _addPluginModalCard = new();
    private readonly StackPanel _addModalFormPanel = new() { Spacing = 12 };
    private readonly StackPanel _addModalWizardPanel = new() { Spacing = 12, IsVisible = false };
    private readonly ArcButton _addModalWizardBackBtn = new()
    {
        Variant = ButtonVariant.Ghost,
        Size = ControlSize.Small,
        Height = 28,
        MinHeight = 0,
        Padding = new Thickness(6, 0),
        Content = "← 返回修改",
    };
    private readonly ArcAlert _addPluginModalAlert = new() { IsOpen = false };
    private string? _selectedDshRegistry;
    private bool _customRegistryMode;
    private readonly TextBlock _registrySelectedLabel = new() { Text = "默认安装源", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly ArcInput _customRegistryInput = new()
    {
        Label = "自定义 npm 源地址",
        IsLabelVisible = false,
        PlaceholderText = "https://npm.example.com/",
        Size = ControlSize.Small,
        IsVisible = false,
    };

    // ── Group 1: 内置插件配置（对齐 DSH 4 项）──────────────────
    private BuiltInPluginsConfigSnapshot _builtInPluginsConfig = DefaultBuiltInPluginsSnapshot();
    private IReadOnlyList<SavedProviderProfile> _savedProfiles = [];
    private IReadOnlyList<BuiltInProviderInfo> _builtInProviders = [];
    private string? _activeBuiltInPluginId;
    private string? _activeExperimentalPluginId;
    private bool _experimentalDetailFromMore;
    private string? _activeInstalledDshBundleName;
    private string? _activeInstalledNativePluginId;
    private string _detailRowsFilterQuery = string.Empty;
    private bool _detailVersionsExpanded;
    private bool _detailShowPrerelease;
    private readonly Dictionary<string, DshBundleVersionsEvent> _bundleVersionChecks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _bundleVersionChecking = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _disabledBundleRows = new(StringComparer.Ordinal);
    private DshPluginWebView? _bundleConfigWebView;
    private UpdateDialogState? _activeUpdateState;
    private DshBundleInfo? _pendingUninstallBundle;

    private sealed class UpdateDialogState
    {
        public required string PackageName { get; init; }
        public required string Title { get; init; }
        public required string FromVersion { get; init; }
        public required string ToVersion { get; init; }
        public string? Registry { get; init; }
        public bool Enabled { get; init; } = true;
        public string Phase { get; set; } = "confirm"; // confirm | running | done
        public string? RequestId { get; set; }
        public List<string> Steps { get; } = [];
        public string Output { get; set; } = string.Empty;
        public bool OutputOpen { get; set; }
        public DshBundleChangedEvent? Result { get; set; }
    }
    private bool _showingMoreExperimental;
    private readonly StackPanel _builtInConfigCardsHost = new() { Spacing = 4 };
    private readonly TextBlock _builtInDetailFeedback = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };

    // ── Group 2: 实验性插件 ─────────────────────────────────────
    private readonly Dictionary<string, bool> _experimentalStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly StackPanel _experimentalCardsHost = new() { Spacing = 4 };
    private VoiceStatusEvent? _voiceStatus;
    private bool _voiceConfigExpanded;
    private CuaStatusEvent? _cuaStatus;
    private bool _cuaPermissionsExpanded;
    private readonly TextBlock _chatImportFeedback = new()
    {
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(12, 4, 12, 0),
        IsVisible = false,
    };

    // ── Group 3: 已安装插件 + 目录与扫描诊断 ───────────────────
    private readonly SegmentedControl _filterPicker = new();
    private readonly TextBlock _summaryText = Body("—");
    private readonly StackPanel _filteredList = new() { Spacing = 4 };
    private readonly StackPanel _nativeInstalledHost = new() { Spacing = 6, IsVisible = false };
    private readonly TextBlock _directoryText = Body("未配置");
    private readonly TextBlock _directorySourceText = Body("未配置");
    private readonly TextBlock _managedPackagesText = Body("0 个");
    private readonly StackPanel _diagnosticsList = new() { Spacing = 4 };
    private readonly ArcButton _browseButton;
    private readonly ArcButton _reloadButton;
    private readonly ArcButton _clearDirectoryButton;

    // ── Tab 2: 发现（插件市场 + NuGet 安装器）──────────────────
    private readonly ArcSearchField _marketSearchField;
    private readonly ArcButton _marketSearchButton;
    private readonly ArcInput _feedUrlInput;
    private readonly ArcButton _applyFeedButton;
    private readonly ArcButton _resetFeedButton;
    private readonly ArcAlert _marketAlert;
    private readonly TextBlock _marketMetaText = Body("尚未检索插件市场。点击「搜索」或输入关键词开始浏览。");
    private readonly StackPanel _marketResultsHost = new() { Spacing = 6 };
    private readonly ArcInput _packageIdInput;
    private readonly ArcInput _packageVersionInput;
    private readonly ArcButton _installNuGetButton;
    private readonly ArcButton _installLocalNupkgButton;

    // ── Tab 3: 连接器（MCP 服务）────────────────────────────────
    private readonly StackPanel _mcpConnectorsHost = new() { Spacing = 6 };
    private IReadOnlyList<McpServerConfig> _mcpServers = [];

    // ── DSH 插件生态（L1 format:1 插件市场 + 已安装 DSH 组合包）────
    private readonly List<DshMarketIndexSummary> _dshIndexes = [];
    private string? _activeDshIndexUrl;
    private string? _activeDshCategory;
    private string _activeDshSort = "index";
    private DshMarketSearchResultEvent? _lastDshSearch;
    private DshMarketPluginInfo? _pendingConfirmPlugin;
    private DshMarketVersionInfo? _pendingConfirmVersion;
    private DshBundleInspection? _pendingDirectInspection;
    private string? _activeDshInstallRequestId;
    private IReadOnlyList<DshBundleInfo> _dshBundles = [];
    private DshEnvironmentStatus? _dshEnvironment;

    private readonly ArcInput _dshIndexUrlInput = new()
    {
        Label = "DSH 索引源 URL",
        IsLabelVisible = false,
        PlaceholderText = "输入 DSH format:1 索引 URL（https://.../index.json 或 git+https://...）",
        Size = ControlSize.Small,
        MinWidth = 360,
    };
    private readonly ArcButton _dshAddIndexButton = new()
    {
        Content = "添加索引源",
        Variant = ButtonVariant.Primary,
        Size = ControlSize.Small,
    };
    private readonly WrapPanel _dshIndexChipsHost = new() { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
    private readonly TextBlock _dshMarketStatusText = Body("尚未添加 DSH 插件索引源。添加后可搜索、查看详情并安装 DSH 组合包。");
    private readonly ArcAlert _dshMarketAlert = new() { IsOpen = false, IsDismissible = true };
    private readonly ArcInput _dshMarketSearchInput = new()
    {
        Label = "搜索 DSH 插件",
        IsLabelVisible = false,
        PlaceholderText = "搜索名称、中文/英文描述、作者、关键词（支持拼写容错）…",
        Size = ControlSize.Small,
        MinWidth = 280,
    };
    private readonly ArcButton _dshMarketSearchButton = new()
    {
        Content = "搜索索引",
        Variant = ButtonVariant.Secondary,
        Size = ControlSize.Small,
    };
    private readonly ArcButton _dshMarketRefreshButton = new()
    {
        Content = "刷新索引",
        Variant = ButtonVariant.Ghost,
        Size = ControlSize.Small,
    };
    private readonly WrapPanel _dshCategoryChipsHost = new() { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
    private readonly WrapPanel _dshSortChipsHost = new() { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
    private readonly Border _dshInstallConfirmCard = new() { IsVisible = false };
    private readonly StackPanel _dshInstallConfirmBody = new() { Spacing = 8 };
    private readonly TextBlock _dshInstallLogText = new()
    {
        FontSize = 11.5,
        FontFamily = DshTheme.MonoFont,
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false,
    };
    private readonly Border _dshDetailCard = new() { IsVisible = false };
    private readonly StackPanel _dshDetailBody = new() { Spacing = 10 };
    private readonly ContentControl _dshMarketEmptyHost = new() { IsVisible = false };
    private readonly ItemsControl _dshMarketResultsList;

    private readonly TextBlock _dshEnvText = Body("正在检测 Node / pnpm / Git 与 Sidecar 环境…");
    private readonly ArcInput _dshDirectSpecInput = new()
    {
        Label = "包名或地址",
        IsLabelVisible = false,
        PlaceholderText = "例如 dsh-context（支持 npm 包名、Git 仓库或本地目录）",
        Size = ControlSize.Small,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    private readonly ArcButton _dshDirectInspectButton = new()
    {
        Content = "安装",
        Variant = ButtonVariant.Primary,
        Size = ControlSize.Small,
    };
    private readonly StackPanel _dshBundlesHost = new() { Spacing = 6 };

    private bool _updatingFilter;
    private PluginManagerSnapshot? _snapshot;
    private IReadOnlyList<InstalledPluginPackage> _installedPackages = [];
    private MarketplaceSearchResult? _lastSearchResult;
    private IReadOnlyList<MarketplaceCatalogItem> _marketplaceItems = [];
    private HashSet<string> _installingPackageIds = new(StringComparer.OrdinalIgnoreCase);

    // ── 事件 ────────────────────────────────────────────────────
    public event Action<string>? UnloadRequested;
    public event Action? BrowseDirectoryRequested;
    public event Action? ReloadRequested;
    public event Action? ClearDirectoryRequested;
    public event Action<PluginFilterKind>? FilterChanged;
    public event Action<string>? MarketplaceSearchRequested;
    public event Action<string?>? MarketplaceFeedChanged;
    public event Action<MarketplacePluginEntry>? MarketplaceInstallRequested;
    public event Action<string, string?>? NuGetPackageInstallRequested;
    public event Action? InstallLocalPackageRequested;
    public event Action<string>? UninstallPackageRequested;
    public event Action<UpdateBuiltInPluginsConfigCommand>? BuiltInPluginsUpdateRequested;
    public event Action<string, bool>? ExperimentalPluginToggled;
    public event Action? ImportChatZipRequested;

    /// <summary>用户保存语音输入引擎/语言/云端 Whisper 配置。</summary>
    public event Action<UpdateVoiceConfigCommand>? VoiceConfigSaveRequested;

    /// <summary>用户点击准备/下载本地 SenseVoice ONNX 模型。</summary>
    public event Action<string?>? VoicePrepareRequested;

    /// <summary>用户点击取消正在进行的 SenseVoice 模型下载。</summary>
    public event Action? VoiceCancelPrepareRequested;

    /// <summary>请求刷新语音输入状态。</summary>
    public event Action? VoiceStatusRefreshRequested;

    /// <summary>更新语音输入实时状态与模型下载进度。</summary>
    public void ApplyVoiceStatus(VoiceStatusEvent status)
    {
        _voiceStatus = status;
        if (_activeExperimentalPluginId == ExperimentalIds.VoiceInput)
            RenderExperimentalPluginDetailPage(ExperimentalIds.VoiceInput);
        else if (!_showingMoreExperimental && !IsInAnyDetailPage)
            RebuildExperimentalCards();
    }

    /// <summary>请求刷新 Computer Use 系统权限与已授权应用清单。</summary>
    public event Action? CuaStatusRefreshRequested;

    /// <summary>打开 macOS 系统设置对应隐私面板（accessibility / screen_recording）。</summary>
    public event Action<string>? CuaOpenPrivacySettingsRequested;

    /// <summary>撤销某个外部应用的 Computer Use 授权。</summary>
    public event Action<string>? CuaRevokeAppRequested;

    /// <summary>应用宿主返回的 Computer Use 权限与应用授权快照。</summary>
    public void ApplyCuaStatus(CuaStatusEvent status)
    {
        _cuaStatus = status;
        if (_activeExperimentalPluginId == ExperimentalIds.ComputerUse)
            RenderExperimentalPluginDetailPage(ExperimentalIds.ComputerUse);
        else if (_showingMoreExperimental)
            RenderMoreExperimentalPage();
        else if (!IsInAnyDetailPage)
            RebuildExperimentalCards();
    }
    public event Action<McpServerConfig>? McpServerSaveRequested;
    public event Action<string>? McpServerDeleteRequested;

    // DSH 插件生态事件（L1 市场 + L1/L2 包管理）
    public event Action<IReadOnlyList<string>>? DshMarketIndexesChanged;
    public event Action<SearchDshMarketCommand>? DshMarketSearchRequested;
    public event Action<ReadDshMarketDetailCommand>? DshMarketDetailRequested;
    public event Action<string, string?>? DshBundleInspectRequested;
    public event Action<InstallDshBundleCommand>? DshBundleInstallRequested;
    public event Action<string>? DshBundleInstallCancelRequested;
    public event Action<string, bool>? DshBundleToggleRequested;
    public event Action<string>? DshBundleRemoveRequested;
    public event Action? DshBundlesRefreshRequested;
    public event Action<string>? DshBundleVersionsCheckRequested;
    public event Action? OpenBuiltInPluginInventoryRequested;

    /// <summary>接收宿主异步返回的 npm 版本检查结果并刷新工具栏提示、列表卡片与当前详情页的「版本」卡片。</summary>
    public void ApplyDshBundleVersions(DshBundleVersionsEvent evt)
    {
        _bundleVersionChecking.Remove(evt.PackageName);
        _bundleVersionChecks[evt.PackageName] = evt;
        UpdateToolbarUpdatesNote();
        RenderDshBundles();
        if (string.Equals(_activeInstalledDshBundleName, evt.PackageName, StringComparison.Ordinal))
            RenderInstalledDshBundleDetailPage(evt.PackageName);
    }

    public bool IsUpdateDialogOpen => _updateModalOverlay.IsVisible;
    public bool IsConfirmUninstallDialogOpen => _confirmUninstallOverlay.IsVisible;

    public ArcInput DshIndexUrlInput => _dshIndexUrlInput;
    public ArcInput DshMarketSearchInput => _dshMarketSearchInput;
    /// <summary>「添加插件」弹窗是否处于打开状态（供无头检查使用）。</summary>
    public bool IsAddPluginModalOpen => _addPluginModalOverlay.IsVisible;

    /// <summary>直接安装 DSH Bundle 输入框（位于「添加插件」弹窗内，供无头检查使用）。</summary>
    public ArcInput DshDirectSpecInput => _dshDirectSpecInput;
    public IReadOnlyList<DshMarketIndexSummary> DshIndexes => _dshIndexes;
    public IReadOnlyList<DshBundleInfo> DshBundles => _dshBundles;

    // ── 公开探测属性（供 MainWindow 与无头检查使用）─────────────
    public SegmentedControl FilterPicker => _filterPicker;
    public ArcSearchField MarketplaceSearchField => _marketSearchField;
    public ArcInput FeedUrlInput => _feedUrlInput;
    public ArcInput PackageIdInput => _packageIdInput;
    public ArcInput PackageVersionInput => _packageVersionInput;
    public ArcAlert MarketplaceAlert => _marketAlert;
    public PluginFilterKind CurrentFilter { get; private set; } = PluginFilterKind.All;
    public PluginManagerSnapshot? Snapshot => _snapshot;
    public IReadOnlyList<MarketplaceCatalogItem> MarketplaceItems => _marketplaceItems;
    public string ActiveTabKey => _activeTabKey;
    public string? ActiveBuiltInPluginId => _activeBuiltInPluginId;
    public string? ActiveExperimentalPluginId => _activeExperimentalPluginId;
    public string? ActiveInstalledDshBundleName => _activeInstalledDshBundleName;
    public string? ActiveInstalledNativePluginId => _activeInstalledNativePluginId;
    public bool IsShowingMoreExperimental => _showingMoreExperimental;
    private bool IsInAnyDetailPage =>
        _activeBuiltInPluginId is not null
        || _activeExperimentalPluginId is not null
        || _activeInstalledDshBundleName is not null
        || _activeInstalledNativePluginId is not null;

    private static BuiltInPluginsConfigSnapshot DefaultBuiltInPluginsSnapshot() => new(
        Subagent: new SubagentPluginConfig(),
        WebSearch: new WebSearchPluginConfig(),
        AgentLoop: new AgentLoopPluginConfig(),
        Shell: new ShellPluginConfig());

    public PluginsView()
    {
        foreach (var exp in ExperimentalCatalog)
            _experimentalStates[exp.Id] = exp.DefaultEnabled;

        foreach (var (_, value, label) in FilterOptions)
            _filterPicker.Items.Add(new SegmentedOption { Value = value, Label = label });
        _filterPicker.SelectedIndex = 0;
        AutomationProperties.SetName(_filterPicker, "按来源筛选已安装插件");
        _filterPicker.SelectionChanged += (_, _) =>
        {
            if (_updatingFilter) return;
            var idx = _filterPicker.SelectedIndex;
            if (idx < 0 || idx >= FilterOptions.Length) return;
            ApplyFilterLocally(FilterOptions[idx].Kind);
        };

        _browseButton = new ArcButton
        {
            Content = "选择目录…",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _browseButton.Click += (_, _) => BrowseDirectoryRequested?.Invoke();

        _reloadButton = new ArcButton
        {
            Content = "重新扫描",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _reloadButton.Click += (_, _) => ReloadRequested?.Invoke();

        _clearDirectoryButton = new ArcButton
        {
            Content = "清除目录",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false,
        };
        _clearDirectoryButton.Click += (_, _) => ClearDirectoryRequested?.Invoke();

        // ── 市场检索与安装控件 ──
        _dshMarketResultsList = new ItemsControl
        {
            ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() => new VirtualizingUniformWrapPanel
            {
                MinItemWidth = 340,
                MinColumns = 1,
                MaxColumns = 2,
                ItemHeight = 132,
                ColumnSpacing = 10,
                RowSpacing = 10,
                OverscanRows = 2,
            }),
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<DshMarketPluginInfo>(
                (plugin, _) => plugin is null ? new Border() : BuildDshMarketPluginCard(plugin)),
            IsVisible = false,
        };
        AutomationProperties.SetAutomationId(_dshMarketResultsList, "DshMarketVirtualizingGrid");

        _marketSearchField = new ArcSearchField
        {
            Label = "搜索插件",
            IsLabelVisible = false,
            Placeholder = "输入关键词、标签或 NuGet 包名…",
            ClearText = "清空搜索",
            Size = ControlSize.Small,
            MinWidth = 220,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _marketSearchField.SearchSubmitted += (_, e) =>
            MarketplaceSearchRequested?.Invoke(e.Query?.Trim() ?? string.Empty);

        _marketSearchButton = new ArcButton
        {
            Content = "搜索",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _marketSearchButton.Click += (_, _) =>
            MarketplaceSearchRequested?.Invoke(_marketSearchField.Text?.Trim() ?? string.Empty);

        _feedUrlInput = new ArcInput
        {
            Label = "插件源",
            IsLabelVisible = false,
            Placeholder = NuGetPluginInstaller.DefaultServiceIndexUrl,
            Size = ControlSize.Small,
            MinWidth = 220,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _feedUrlInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var raw = _feedUrlInput.Text?.Trim();
                MarketplaceFeedChanged?.Invoke(string.IsNullOrWhiteSpace(raw) ? null : raw);
            }
        };

        _applyFeedButton = new ArcButton
        {
            Content = "应用源",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _applyFeedButton.Click += (_, _) =>
        {
            var raw = _feedUrlInput.Text?.Trim();
            MarketplaceFeedChanged?.Invoke(string.IsNullOrWhiteSpace(raw) ? null : raw);
        };

        _resetFeedButton = new ArcButton
        {
            Content = "默认源",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _resetFeedButton.Click += (_, _) =>
        {
            _feedUrlInput.Text = NuGetPluginInstaller.DefaultServiceIndexUrl;
            MarketplaceFeedChanged?.Invoke(null);
        };

        _marketAlert = new ArcAlert
        {
            IsOpen = false,
            IsDismissible = true,
            Tone = AlertTone.Info,
        };

        _packageIdInput = new ArcInput
        {
            Label = "NuGet 包 ID",
            IsLabelVisible = false,
            Placeholder = "例如 Sample.Dougong.Plugin",
            Size = ControlSize.Small,
            MinWidth = 200,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _packageIdInput.TextChanged += (_, _) =>
        {
            if (_packageIdInput.IsInvalid)
            {
                _packageIdInput.IsInvalid = false;
                _packageIdInput.ErrorMessage = null;
            }
        };

        _packageVersionInput = new ArcInput
        {
            Label = "版本（可选）",
            IsLabelVisible = false,
            Placeholder = "版本（留空取最新稳定版）",
            Size = ControlSize.Small,
            Width = 170,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _installNuGetButton = new ArcButton
        {
            Content = "安装 NuGet 包",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _installNuGetButton.Click += (_, _) => TriggerDirectNuGetInstall();

        _installLocalNupkgButton = new ArcButton
        {
            Content = "从本地 .nupkg 安装…",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _installLocalNupkgButton.Click += (_, _) => InstallLocalPackageRequested?.Invoke();

        // ── 顶部标题栏 + 动态标签条 ──
        AutomationProperties.SetName(_viewTabs, "插件视图");
        AutomationProperties.SetAutomationId(_viewTabs, "PluginsViewTabs");
        _viewTabs.SelectionChanged += (_, _) =>
        {
            if (_updatingTabs) return;
            var idx = _viewTabs.SelectedIndex;
            if (idx < 0 || idx >= _visibleTabKeys.Count) return;
            SwitchTab(_visibleTabKeys[idx]);
        };

        BuildHeaderBar();
        BuildAddPluginModal();
        BuildUpdateModalShell();
        BuildConfirmUninstallModalShell();
        BuildImageLightboxShell();
        BuildInstalledTabBody();
        BuildDiscoverTabBody();
        BuildConnectorsTabBody();

        RebuildBuiltInConfigCards();
        RebuildExperimentalCards();
        RebuildViewTabs();
        RenderMarketplaceResults();
        RenderMcpConnectors();

        var centerColumn = new StackPanel
        {
            MaxWidth = 960,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Spacing = 24,
            Margin = new Thickness(32, 28, 32, 48),
            Children =
            {
                _mainHeaderBar,
                _installedTabBody,
                _discoverTabBody,
                _connectorsTabBody,
                _subPageHost,
            },
        };

        var outerGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { centerColumn },
        };

        var scroller = new ScrollArea
        {
            Content = outerGrid,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };

        var pageHost = new Grid
        {
            Children = { scroller, _addPluginModalOverlay, _updateModalOverlay, _confirmUninstallOverlay, _imageLightboxOverlay },
        };
        Content = pageHost;
    }

    // ── 公开方法 ────────────────────────────────────────────────

    /// <summary>兼容旧调用：按索引切换插件视图标签（0=已安装，1=发现，2=连接器）。</summary>
    public void SelectSection(int index)
    {
        var key = index switch
        {
            1 => TabKeys.Discover,
            2 => TabKeys.Connectors,
            _ => TabKeys.Installed,
        };
        OpenSubPage(null, false);
        if (key == TabKeys.Discover && !IsExperimentalEnabled(ExperimentalIds.CustomPluginMarket))
        {
            _experimentalStates[ExperimentalIds.CustomPluginMarket] = true;
            RebuildViewTabs();
            RebuildExperimentalCards();
        }
        else if (key == TabKeys.Connectors && !IsExperimentalEnabled(ExperimentalIds.Connectors))
        {
            _experimentalStates[ExperimentalIds.Connectors] = true;
            RebuildViewTabs();
            RebuildExperimentalCards();
        }
        SwitchTab(key);
    }

    /// <summary>切换已安装插件来源筛选器（全部 / 第三方 / 内置）。</summary>
    public void SelectFilter(PluginFilterKind filter)
    {
        var idx = Array.FindIndex(FilterOptions, o => o.Kind == filter);
        _updatingFilter = true;
        try
        {
            if (idx >= 0) _filterPicker.SelectedIndex = idx;
        }
        finally
        {
            _updatingFilter = false;
        }
        ApplyFilterLocally(filter);
    }

    public bool IsExperimentalEnabled(string id) =>
        _experimentalStates.TryGetValue(id, out var on) && on;

    public void SetExperimentalStates(IReadOnlyDictionary<string, bool>? states)
    {
        if (states is not null)
        {
            foreach (var (k, v) in states)
                _experimentalStates[k] = v;
        }
        RebuildViewTabs();
        RebuildExperimentalCards();
        if (_activeExperimentalPluginId is not null)
            RenderExperimentalPluginDetailPage(_activeExperimentalPluginId);
        else if (_showingMoreExperimental)
            RenderMoreExperimentalPage();
    }

    public void SetProviderConfig(ProviderConfigSnapshot config)
    {
        _savedProfiles = config.Profiles ?? [];
        _builtInProviders = config.BuiltInProviders ?? [];
        if (_activeBuiltInPluginId == SettingsView.BuiltInPluginIds.Subagent)
            RenderBuiltInPluginDetailPage(SettingsView.BuiltInPluginIds.Subagent);
    }

    public void SetBuiltInPluginsConfig(
        BuiltInPluginsConfigSnapshot config,
        bool saved = false,
        string? error = null)
    {
        _builtInPluginsConfig = config;
        RebuildBuiltInConfigCards();

        if (config.ExperimentalFlags is { Count: > 0 } flags)
            SetExperimentalStates(flags);

        if (!string.IsNullOrWhiteSpace(error))
        {
            _builtInDetailFeedback.Text = $"保存失败：{error}";
            DshTheme.Bind(_builtInDetailFeedback, TextBlock.ForegroundProperty, () => DshTheme.Danger);
            _builtInDetailFeedback.IsVisible = true;
        }
        else if (saved)
        {
            _builtInDetailFeedback.Text = "已保存并生效";
            DshTheme.Bind(_builtInDetailFeedback, TextBlock.ForegroundProperty, () => DshTheme.Success);
            _builtInDetailFeedback.IsVisible = true;
            if (_activeBuiltInPluginId is not null)
                RenderBuiltInPluginDetailPage(_activeBuiltInPluginId, preserveFeedback: true);
        }
        else if (_activeBuiltInPluginId is not null)
        {
            RenderBuiltInPluginDetailPage(_activeBuiltInPluginId);
        }
    }

    public void SetMcpServers(IReadOnlyList<McpServerConfig> servers)
    {
        _mcpServers = servers;
        RenderMcpConnectors();
    }

    /// <summary>展示会话 ZIP 导入结果或错误提示。</summary>
    public void SetChatImportStatus(string message, bool isError)
    {
        _chatImportFeedback.Text = message;
        DshTheme.Bind(_chatImportFeedback, TextBlock.ForegroundProperty, () =>
            isError ? DshTheme.Danger : DshTheme.Success);
        _chatImportFeedback.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    public void OpenBuiltInPluginDetail(string? pluginId) =>
        OpenSubPage(builtInPluginId: pluginId, showMoreExperimental: false);

    public void OpenExperimentalPluginDetail(string? experimentalId, bool fromMore = false) =>
        OpenSubPage(experimentalPluginId: experimentalId, experimentalFromMore: fromMore);

    public void OpenInstalledDshBundleDetail(string? packageName) =>
        OpenSubPage(installedDshBundleName: packageName);

    public void OpenInstalledNativePluginDetail(string? pluginId) =>
        OpenSubPage(installedNativePluginId: pluginId);

    public void OpenMoreExperimental(bool open) =>
        OpenSubPage(showMoreExperimental: open);

    public void SetFeedUrl(string? feedUrl)
    {
        _feedUrlInput.Text = string.IsNullOrWhiteSpace(feedUrl)
            ? NuGetPluginInstaller.DefaultServiceIndexUrl
            : feedUrl.Trim();
    }

    public void SetMarketplaceLoading(bool loading, string? message = null)
    {
        _marketSearchButton.IsEnabled = !loading;
        _installNuGetButton.IsEnabled = !loading;
        if (!string.IsNullOrWhiteSpace(message))
            _marketMetaText.Text = message;
    }

    public void ApplyMarketplaceResult(
        MarketplaceSearchResult result,
        IReadOnlyList<InstalledPluginPackage>? installedPackages = null,
        IReadOnlySet<string>? installingIds = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        _lastSearchResult = result;
        if (installedPackages is not null)
            _installedPackages = installedPackages;
        if (installingIds is not null)
            _installingPackageIds = new HashSet<string>(installingIds, StringComparer.OrdinalIgnoreCase);

        _marketSearchButton.IsEnabled = true;
        _installNuGetButton.IsEnabled = true;
        _managedPackagesText.Text = $"{_installedPackages.Count} 个";

        if (!string.IsNullOrWhiteSpace(result.Error))
        {
            _marketAlert.Tone = AlertTone.Warning;
            _marketAlert.Title = "检索插件市场失败";
            _marketAlert.Content = result.Error;
            _marketAlert.IsOpen = true;
            _marketMetaText.Text = $"来源：{result.SourceLabel} · 检索失败（未伪造结果）";
            _marketplaceItems = [];
        }
        else
        {
            _marketAlert.IsOpen = false;
            _marketplaceItems = PluginMarketplaceClient.ProjectWithInstalledState(
                result.Entries, _installedPackages, _installingPackageIds);
            var queryDesc = string.IsNullOrWhiteSpace(result.Query) ? "全部推荐" : $"“{result.Query}”";
            _marketMetaText.Text = $"来源：{result.SourceLabel} · {queryDesc}命中 {result.TotalHits} 项（展示 {_marketplaceItems.Count} 项）";
        }

        RenderMarketplaceResults();
    }

    public void SetPackageInstalling(string packageId, bool installing)
    {
        if (string.IsNullOrWhiteSpace(packageId)) return;
        if (installing) _installingPackageIds.Add(packageId);
        else _installingPackageIds.Remove(packageId);

        if (_lastSearchResult is not null && string.IsNullOrWhiteSpace(_lastSearchResult.Error))
        {
            _marketplaceItems = PluginMarketplaceClient.ProjectWithInstalledState(
                _lastSearchResult.Entries, _installedPackages, _installingPackageIds);
            RenderMarketplaceResults();
        }
    }

    public void SetMarketplaceStatus(AlertTone tone, string title, string message)
    {
        _marketAlert.Tone = tone;
        _marketAlert.Title = title;
        _marketAlert.Content = message;
        _marketAlert.IsOpen = true;
    }

    public void SetLocalInstallBusy(bool busy) =>
        _installLocalNupkgButton.IsEnabled = !busy;

    public void ClearMarketplaceStatus() => _marketAlert.IsOpen = false;

    public void Apply(
        PluginManagerSnapshot snapshot,
        IReadOnlyList<InstalledPluginPackage>? installedPackages = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _snapshot = snapshot;
        if (installedPackages is not null)
            _installedPackages = installedPackages;

        _updatingFilter = true;
        try
        {
            CurrentFilter = snapshot.Filter;
            var filterIdx = Array.FindIndex(FilterOptions, o => o.Kind == snapshot.Filter);
            _filterPicker.SelectedIndex = filterIdx >= 0 ? filterIdx : 0;
        }
        finally
        {
            _updatingFilter = false;
        }

        _summaryText.Text = $"内置 {snapshot.BuiltInCount} · 第三方 {snapshot.InstalledCount}（共 {snapshot.BuiltInCount + snapshot.InstalledCount} 项）";
        _directoryText.Text = string.IsNullOrWhiteSpace(snapshot.PluginDirectory) ? "未配置" : snapshot.PluginDirectory;
        _directorySourceText.Text = snapshot.DirectorySource;
        _managedPackagesText.Text = $"{_installedPackages.Count} 个";
        _clearDirectoryButton.IsEnabled = string.Equals(snapshot.DirectorySource, "本地设置", StringComparison.Ordinal);

        RenderFilteredList(snapshot.FilteredItems);
        RenderDiagnostics(snapshot.Diagnostics);

        if (_activeInstalledNativePluginId is not null)
            RenderInstalledNativePluginDetailPage(_activeInstalledNativePluginId);

        if (_lastSearchResult is not null && string.IsNullOrWhiteSpace(_lastSearchResult.Error))
        {
            _marketplaceItems = PluginMarketplaceClient.ProjectWithInstalledState(
                _lastSearchResult.Entries, _installedPackages, _installingPackageIds);
            RenderMarketplaceResults();
        }
    }

    // ── 页面顶部标题、工具栏与快速添加栏 ────────────────────────

    private void BuildHeaderBar()
    {
        var title = new TextBlock
        {
            Text = "插件",
            FontSize = 24,
            FontWeight = FontWeight.SemiBold,
        };
        DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var intro = new TextBlock
        {
            Text = "安装、启用和配置插件",
            FontSize = 13.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(intro, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var infoIcon = new LucideIcon { Kind = LucideIconKind.Info, Size = 12 };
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
            CornerRadius = new CornerRadius(6),
            Content = infoIcon,
        };
        AutomationProperties.SetName(infoBtn, "插件说明");
        infoBtn.Click += (_, _) => _infoBanner.IsVisible = !_infoBanner.IsVisible;

        var introRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { intro, infoBtn },
        };

        var headingStack = new StackPanel
        {
            Spacing = 4,
            Children = { title, introRow },
        };

        // 工具栏：「刷新」+ 「+ 添加插件 | ⌄」组合按钮（1:1 对齐 DSH AddPluginMenu）
        var refreshBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Height = 30,
            Padding = new Thickness(10, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new LucideIcon { Kind = LucideIconKind.RefreshCw, Size = 13, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "刷新", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        AutomationProperties.SetName(refreshBtn, "刷新");
        refreshBtn.Click += (_, _) =>
        {
            DshBundlesRefreshRequested?.Invoke();
            ReloadRequested?.Invoke();
            EnsureAllNpmBundleVersionChecks(force: true);
        };

        var addPrimaryBtn = new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Height = 30,
            Padding = new Thickness(11, 0),
            CornerRadius = new CornerRadius(7, 0, 0, 7),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new LucideIcon { Kind = LucideIconKind.Plus, Size = 13, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "添加插件", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        AutomationProperties.SetAutomationId(addPrimaryBtn, "PluginsAddButton");
        AutomationProperties.SetName(addPrimaryBtn, "添加插件");
        addPrimaryBtn.Click += (_, _) => OpenAddPluginModal();

        var addMenuBtn = new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Width = 26,
            Height = 30,
            MinWidth = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(0, 7, 7, 0),
            Content = new LucideIcon { Kind = LucideIconKind.ChevronDown, Size = 12 },
        };
        AutomationProperties.SetName(addMenuBtn, "选择添加插件方式");
        addMenuBtn.Click += (_, _) => ShowAddPluginMenu(addMenuBtn);

        var addGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { addPrimaryBtn, addMenuBtn },
        };

        AutomationProperties.SetAutomationId(_updatesNoteText, "PluginsUpdatesNote");
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _updatesNoteText, refreshBtn, addGroup },
        };

        var headRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(headingStack, 0);
        Grid.SetColumn(toolbar, 1);
        headRow.Children.Add(headingStack);
        headRow.Children.Add(toolbar);

        var infoText = new TextBlock
        {
            Text = "在这里配置官方插件，安装和管理其他插件。内置插件列表及运行状态可在「设置 → 内置插件」中查看。",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(infoText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var openInventoryBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 26,
            MinHeight = 0,
            Padding = new Thickness(8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = "查看内置插件列表",
        };
        AutomationProperties.SetAutomationId(openInventoryBtn, "PluginsOpenBuiltInSettingsButton");
        openInventoryBtn.Click += (_, _) => OpenBuiltInPluginInventoryRequested?.Invoke();

        var infoRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(infoText, 0);
        Grid.SetColumn(openInventoryBtn, 1);
        infoRow.Children.Add(infoText);
        infoRow.Children.Add(openInventoryBtn);

        _infoBanner.CornerRadius = new CornerRadius(10);
        _infoBanner.BorderThickness = new Thickness(1);
        _infoBanner.Padding = new Thickness(12, 8);
        _infoBanner.Child = infoRow;
        DshTheme.Bind(_infoBanner, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(_infoBanner, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        _mainHeaderBar.Children.Add(headRow);
        _mainHeaderBar.Children.Add(_infoBanner);
        _mainHeaderBar.Children.Add(_viewTabs);
    }

    private void ShowAddPluginMenu(Control anchor)
    {
        var entries = new List<DshPopupSurface.ActionMenuEntry>
        {
            new("安装第三方插件", () => OpenAddPluginModal(),
                SecondaryText: "npm / Git / 本地目录",
                Icon: LucideIconKind.Download),
        };
        if (IsExperimentalEnabled(ExperimentalIds.CustomPluginMarket))
        {
            entries.Add(new("浏览插件市场（发现）", () => SwitchTab(TabKeys.Discover),
                Icon: LucideIconKind.Compass));
        }
        entries.Add(new(string.Empty, IsSeparator: true));
        entries.Add(new("从本地 .nupkg 安装…", () => InstallLocalPackageRequested?.Invoke(),
            Icon: LucideIconKind.Package));
        entries.Add(new("选择原生插件目录…", () => BrowseDirectoryRequested?.Invoke(),
            Icon: LucideIconKind.FolderOpen));
        if (IsExperimentalEnabled(ExperimentalIds.ChatImport))
        {
            entries.Add(new(string.Empty, IsSeparator: true));
            entries.Add(new("导入聊天记录 (.zip)…", () => ImportChatZipRequested?.Invoke(),
                Icon: LucideIconKind.Upload));
        }
        var flyout = DshPopupSurface.CreateActionMenuFlyout(entries, PlacementMode.BottomEdgeAlignedRight, minWidth: 256);
        flyout.ShowAt(anchor);
    }

    /// <summary>打开 DSH 风格「添加插件」居中弹窗（统一入口：输入表单与安装向导互斥切换，绝不同时出现多个安装按钮）。</summary>
    public void OpenAddPluginModal(string? initialSpec = null)
    {
        _addPluginModalAlert.IsOpen = false;
        _dshDirectInspectButton.IsEnabled = true;
        _dshDirectInspectButton.Content = "安装";
        if (initialSpec is not null)
            _dshDirectSpecInput.Text = initialSpec;
        _dshDirectSpecInput.IsInvalid = false;
        _pendingConfirmPlugin = null;
        _pendingConfirmVersion = null;
        _pendingDirectInspection = null;
        _dshInstallConfirmCard.IsVisible = false;
        _dshInstallLogText.IsVisible = false;
        _addModalFormPanel.IsVisible = true;
        _addModalWizardPanel.IsVisible = false;
        _addPluginModalOverlay.IsVisible = true;
        _playAddPluginModalEntrance?.Invoke();
        _dshDirectSpecInput.Focus();
    }

    private void ReturnToAddPluginForm()
    {
        if (!string.IsNullOrWhiteSpace(_activeDshInstallRequestId))
        {
            DshBundleInstallCancelRequested?.Invoke(_activeDshInstallRequestId);
            return;
        }
        _pendingConfirmPlugin = null;
        _pendingConfirmVersion = null;
        _pendingDirectInspection = null;
        _dshDirectInspectButton.IsEnabled = true;
        _dshDirectInspectButton.Content = "安装";
        _dshInstallConfirmCard.IsVisible = false;
        _dshInstallLogText.IsVisible = false;
        _addModalWizardPanel.IsVisible = false;
        _addModalFormPanel.IsVisible = true;
        _dshDirectSpecInput.Focus();
    }

    /// <summary>关闭「添加插件」弹窗。</summary>
    public void CloseAddPluginModal()
    {
        if (!string.IsNullOrWhiteSpace(_activeDshInstallRequestId))
        {
            DshBundleInstallCancelRequested?.Invoke(_activeDshInstallRequestId);
            return;
        }

        _pendingConfirmPlugin = null;
        _pendingConfirmVersion = null;
        _pendingDirectInspection = null;
        _dshDirectInspectButton.IsEnabled = true;
        _dshDirectInspectButton.Content = "安装";
        _dshInstallConfirmCard.IsVisible = false;
        _dshInstallLogText.IsVisible = false;
        _addModalWizardPanel.IsVisible = false;
        _addModalFormPanel.IsVisible = true;
        _addPluginModalOverlay.IsVisible = false;
    }

    private string? ResolveSelectedRegistryForInstall()
    {
        if (!_customRegistryMode) return _selectedDshRegistry;
        var custom = _customRegistryInput.Text?.Trim();
        if (string.IsNullOrWhiteSpace(custom)) return null;
        return custom;
    }

    private void TriggerDirectDshInspect()
    {
        var spec = _dshDirectSpecInput.Text?.Trim();
        if (string.IsNullOrWhiteSpace(spec))
        {
            _dshDirectSpecInput.IsInvalid = true;
            return;
        }
        if (_customRegistryMode)
        {
            var custom = _customRegistryInput.Text?.Trim() ?? string.Empty;
            if (!custom.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                && !custom.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                _customRegistryInput.IsInvalid = true;
                _customRegistryInput.ErrorMessage = "请输入以 http:// 或 https:// 开头的地址";
                return;
            }
            _customRegistryInput.IsInvalid = false;
            _customRegistryInput.ErrorMessage = null;
        }

        _dshDirectSpecInput.IsInvalid = false;
        _addPluginModalAlert.IsOpen = false;
        _dshDirectInspectButton.IsEnabled = false;
        _dshDirectInspectButton.Content = "正在检查…";

        // 互斥切入安装向导页（隐藏输入表单和底部安装按钮，彻底杜绝双安装按钮）
        ShowWizardCheckingState(spec, ResolveSelectedRegistryForInstall());
        DshBundleInspectRequested?.Invoke(spec, ResolveSelectedRegistryForInstall());
    }

    private void ShowWizardCheckingState(string spec, string? registry)
    {
        _addModalFormPanel.IsVisible = false;
        _addModalWizardPanel.IsVisible = true;
        _addModalWizardBackBtn.IsVisible = true;
        _dshInstallConfirmBody.Children.Clear();
        _dshInstallLogText.Text = string.Empty;
        _dshInstallLogText.IsVisible = false;

        var head = new TextBlock { Text = $"正在检查 {spec}…", FontSize = 14, FontWeight = FontWeight.SemiBold };
        DshTheme.Bind(head, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        _dshInstallConfirmBody.Children.Add(head);
        _dshInstallConfirmBody.Children.Add(MutedLine(
            "正在校验包信息、dsh.bundle 声明与版本兼容性，通过后将自动开始安装。"
            + (registry is { Length: > 0 } r ? $"（源：{r}）" : string.Empty)));
        _dshInstallConfirmCard.IsVisible = true;
        _addPluginModalOverlay.IsVisible = true;
        _playAddPluginModalEntrance?.Invoke();
    }

    private void BuildAddPluginModal()
    {
        var title = new TextBlock
        {
            Text = "添加插件",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var closeBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            Content = new LucideIcon { Kind = LucideIconKind.X, Size = 14 },
        };
        AutomationProperties.SetAutomationId(closeBtn, "AddPluginModalCloseButton");
        AutomationProperties.SetName(closeBtn, "关闭");
        closeBtn.Click += (_, _) => CloseAddPluginModal();

        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(title, 0);
        Grid.SetColumn(closeBtn, 1);
        headerGrid.Children.Add(title);
        headerGrid.Children.Add(closeBtn);

        var description = new TextBlock
        {
            Text = "输入插件的包名、GitHub 仓库地址或本地目录路径。",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(description, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        AutomationProperties.SetAutomationId(_dshDirectSpecInput, "DshDirectSpecInput");
        _dshDirectSpecInput.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                TriggerDirectDshInspect();
            }
            else if (e.Key == Avalonia.Input.Key.Escape)
            {
                e.Handled = true;
                CloseAddPluginModal();
            }
        };

        // ── 引导与安装源行（1:1 对齐 DSH optionsRow） ──
        var guidePanel = new Border
        {
            IsVisible = false,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
        };
        DshTheme.Bind(guidePanel, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(guidePanel, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        var guideItems = new (string Title, string Hint, string Example)[]
        {
            ("npm 包名（DSH 插件）", "社区插件 README 中 dsh plugin add 或 pnpm add 之后的包名", "dsh-context"),
            ("Git 仓库地址", "支持 GitHub / GitLab 仓库地址，可带 #commit 或分支", "git+https://github.com/author/dsh-plugin.git"),
            ("本地插件目录", "本机包含 package.json（含 dsh.bundle）的目录路径", "/Users/name/my-plugin"),
        };
        var guideList = new StackPanel { Spacing = 8 };
        foreach (var (gTitle, gHint, gExample) in guideItems)
        {
            var capturedExample = gExample;
            var fillBtn = new ArcButton
            {
                Content = "填入示例",
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                VerticalAlignment = VerticalAlignment.Center,
            };
            fillBtn.Click += (_, _) =>
            {
                _dshDirectSpecInput.Text = capturedExample;
                _dshDirectSpecInput.IsInvalid = false;
                _dshDirectSpecInput.Focus();
            };

            var info = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = gTitle, FontSize = 12, FontWeight = FontWeight.Medium },
                    MutedLine(gHint),
                    new TextBlock { Text = $"示例：{gExample}", FontSize = 11.5, FontFamily = DshTheme.MonoFont },
                },
            };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
            Grid.SetColumn(info, 0);
            Grid.SetColumn(fillBtn, 1);
            row.Children.Add(info);
            row.Children.Add(fillBtn);
            guideList.Children.Add(row);
        }
        guidePanel.Child = guideList;

        var guideToggleText = new TextBlock { Text = "插件安装引导和示例", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(guideToggleText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        var guideToggleBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 26,
            MinHeight = 0,
            Padding = new Thickness(6, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new LucideIcon { Kind = LucideIconKind.ChevronDown, Size = 12, VerticalAlignment = VerticalAlignment.Center },
                    guideToggleText,
                },
            },
        };
        guideToggleBtn.Click += (_, _) =>
        {
            guidePanel.IsVisible = !guidePanel.IsVisible;
            guideToggleText.Text = guidePanel.IsVisible ? "收起引导" : "插件安装引导和示例";
        };

        DshTheme.Bind(_registrySelectedLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        var regPrefix = new TextBlock { Text = "安装源：", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(regPrefix, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        var registryToggleBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 26,
            MinHeight = 0,
            Padding = new Thickness(6, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3,
                Children =
                {
                    regPrefix,
                    _registrySelectedLabel,
                    new LucideIcon { Kind = LucideIconKind.ChevronDown, Size = 12, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        AutomationProperties.SetAutomationId(registryToggleBtn, "AddPluginRegistryButton");
        registryToggleBtn.Click += (_, _) => ShowRegistryPickerMenu(registryToggleBtn);

        var optionsGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(guideToggleBtn, 0);
        Grid.SetColumn(registryToggleBtn, 1);
        guideToggleBtn.HorizontalAlignment = HorizontalAlignment.Left;
        optionsGrid.Children.Add(guideToggleBtn);
        optionsGrid.Children.Add(registryToggleBtn);

        // ── 安装前检查与进度卡（居中挂载于弹窗内） ──
        _dshInstallConfirmCard.CornerRadius = new CornerRadius(10);
        _dshInstallConfirmCard.BorderThickness = new Thickness(1);
        _dshInstallConfirmCard.Padding = new Thickness(12, 10);
        _dshInstallConfirmCard.Child = new StackPanel
        {
            Spacing = 8,
            Children = { _dshInstallConfirmBody, _dshInstallLogText },
        };
        DshTheme.Bind(_dshInstallConfirmCard, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(_dshInstallConfirmCard, Border.BorderBrushProperty, () => DshTheme.Accent);

        // ── 可折叠次级选项：桌面原生 .nupkg / NuGet 插件（不抢占主入口） ──
        var nativePanel = new Border
        {
            IsVisible = false,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    MutedLine("可选：安装桌面端原生 .NET / NuGet UI 扩展包（独立 ALC 热加载）。"),
                    new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        ItemSpacing = 8,
                        LineSpacing = 8,
                        Children = { _packageIdInput, _packageVersionInput, _installNuGetButton, _installLocalNupkgButton },
                    },
                },
            },
        };
        DshTheme.Bind(nativePanel, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(nativePanel, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        var nativeToggleBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 24,
            MinHeight = 0,
            Padding = new Thickness(4, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new LucideIcon { Kind = LucideIconKind.Package, Size = 12, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "桌面原生 .nupkg / NuGet 插件（高级）", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        nativeToggleBtn.Click += (_, _) => nativePanel.IsVisible = !nativePanel.IsVisible;

        // ── 弹窗底部：安全提示 + 安装主按钮（1:1 对齐 DSH installFooter） ──
        var warnIcon = new LucideIcon { Kind = LucideIconKind.TriangleAlert, Size = 14, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        DshTheme.Bind(warnIcon, LucideIcon.ForegroundProperty, () => DshTheme.WarningText);
        var safetyNote = new TextBlock
        {
            Text = "请确认插件来源可信。DSH 扩展插件将在独立 Node Sidecar 进程中以你的权限运行，请仅安装信任来源的插件。",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17,
        };
        DshTheme.Bind(safetyNote, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var safetyRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        Grid.SetColumn(warnIcon, 0);
        Grid.SetColumn(safetyNote, 1);
        safetyRow.Children.Add(warnIcon);
        safetyRow.Children.Add(safetyNote);

        AutomationProperties.SetAutomationId(_dshDirectInspectButton, "DshInspectInstallButton");
        _dshDirectInspectButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        _dshDirectInspectButton.Height = 36;
        _dshDirectInspectButton.Click += (_, _) => TriggerDirectDshInspect();

        var envCaption = _dshEnvText;
        envCaption.FontSize = 11;

        _addModalFormPanel.Children.Clear();
        _addModalFormPanel.Children.Add(headerGrid);
        _addModalFormPanel.Children.Add(description);
        _addModalFormPanel.Children.Add(_dshDirectSpecInput);
        _addModalFormPanel.Children.Add(_customRegistryInput);
        _addModalFormPanel.Children.Add(optionsGrid);
        _addModalFormPanel.Children.Add(guidePanel);
        _addModalFormPanel.Children.Add(_addPluginModalAlert);
        _addModalFormPanel.Children.Add(envCaption);
        _addModalFormPanel.Children.Add(nativeToggleBtn);
        _addModalFormPanel.Children.Add(nativePanel);
        _addModalFormPanel.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 2) });
        _addModalFormPanel.Children.Add(safetyRow);
        _addModalFormPanel.Children.Add(_dshDirectInspectButton);

        // ── 安装向导页（与输入表单互斥，只展示当前阶段唯一主操作） ──
        AutomationProperties.SetAutomationId(_addModalWizardBackBtn, "AddPluginWizardBackButton");
        _addModalWizardBackBtn.Click += (_, _) => ReturnToAddPluginForm();

        var wizardCloseBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            Content = new LucideIcon { Kind = LucideIconKind.X, Size = 14 },
        };
        AutomationProperties.SetAutomationId(wizardCloseBtn, "AddPluginWizardCloseButton");
        wizardCloseBtn.Click += (_, _) => CloseAddPluginModal();

        var wizardHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _addModalWizardBackBtn.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(_addModalWizardBackBtn, 0);
        Grid.SetColumn(wizardCloseBtn, 1);
        wizardHeader.Children.Add(_addModalWizardBackBtn);
        wizardHeader.Children.Add(wizardCloseBtn);

        _addModalWizardPanel.Children.Clear();
        _addModalWizardPanel.Children.Add(wizardHeader);
        _addModalWizardPanel.Children.Add(_dshInstallConfirmCard);

        var modalBody = new StackPanel
        {
            Spacing = 0,
            Children =
            {
                _addModalFormPanel,
                _addModalWizardPanel,
            },
        };

        _addPluginModalCard.MaxWidth = 540;
        _addPluginModalCard.MinWidth = 420;
        _addPluginModalCard.MaxHeight = 680;
        _addPluginModalCard.CornerRadius = new CornerRadius(14);
        _addPluginModalCard.BorderThickness = new Thickness(1);
        _addPluginModalCard.Padding = new Thickness(20, 18);
        _addPluginModalCard.HorizontalAlignment = HorizontalAlignment.Center;
        _addPluginModalCard.VerticalAlignment = VerticalAlignment.Center;
        DshTheme.Bind(_addPluginModalCard, () => _addPluginModalCard.BoxShadow = DshTheme.ModalShadow);
        _addPluginModalCard.Child = new ScrollArea
        {
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Auto,
            FadeLength = 0,
            Content = modalBody,
        };
        AutomationProperties.SetAutomationId(_addPluginModalCard, "AddPluginModalDialog");
        DshTheme.Bind(_addPluginModalCard, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(_addPluginModalCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        var backdrop = new Border();
        DshTheme.Bind(backdrop, Border.BackgroundProperty, () => DshTheme.OverlayScrim);
        backdrop.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(backdrop).Properties.IsLeftButtonPressed)
                CloseAddPluginModal();
        };

        var (addSlide, addScale) = DshMotion.PrepareModalEntrance(backdrop, _addPluginModalCard);
        _playAddPluginModalEntrance = () => DshMotion.PlayModalEntrance(backdrop, _addPluginModalCard, addSlide, addScale);

        _addPluginModalOverlay.Children.Add(backdrop);
        _addPluginModalOverlay.Children.Add(_addPluginModalCard);
    }

    private void ShowRegistryPickerMenu(Control anchor)
    {
        var entries = new DshPopupSurface.ActionMenuEntry[]
        {
            new("默认安装源", () =>
            {
                _selectedDshRegistry = null;
                _customRegistryMode = false;
                _customRegistryInput.IsVisible = false;
                _registrySelectedLabel.Text = "默认安装源";
            }, IsChecked: !_customRegistryMode && _selectedDshRegistry is null),
            new("npm 官方源", () =>
            {
                _selectedDshRegistry = "https://registry.npmjs.org/";
                _customRegistryMode = false;
                _customRegistryInput.IsVisible = false;
                _registrySelectedLabel.Text = "npm 官方源";
            }, IsChecked: !_customRegistryMode && _selectedDshRegistry == "https://registry.npmjs.org/"),
            new("中国大陆镜像源", () =>
            {
                _selectedDshRegistry = "https://registry.npmmirror.com/";
                _customRegistryMode = false;
                _customRegistryInput.IsVisible = false;
                _registrySelectedLabel.Text = "中国大陆镜像源";
            }, IsChecked: !_customRegistryMode && _selectedDshRegistry == "https://registry.npmmirror.com/"),
            new("自定义地址", () =>
            {
                _customRegistryMode = true;
                _customRegistryInput.IsVisible = true;
                _registrySelectedLabel.Text = "自定义地址";
                _customRegistryInput.Focus();
            }, IsChecked: _customRegistryMode),
        };
        var flyout = DshPopupSurface.CreateActionMenuFlyout(entries, PlacementMode.BottomEdgeAlignedRight, minWidth: 200);
        flyout.ShowAt(anchor);
    }

    private void RebuildViewTabs()
    {
        _updatingTabs = true;
        try
        {
            _visibleTabKeys.Clear();
            _viewTabs.Items.Clear();

            _visibleTabKeys.Add(TabKeys.Installed);
            _viewTabs.Items.Add(new SegmentedOption { Value = TabKeys.Installed, Label = "已安装" });

            if (IsExperimentalEnabled(ExperimentalIds.CustomPluginMarket))
            {
                _visibleTabKeys.Add(TabKeys.Discover);
                _viewTabs.Items.Add(new SegmentedOption { Value = TabKeys.Discover, Label = "发现" });
            }

            if (IsExperimentalEnabled(ExperimentalIds.Connectors))
            {
                _visibleTabKeys.Add(TabKeys.Connectors);
                _viewTabs.Items.Add(new SegmentedOption { Value = TabKeys.Connectors, Label = "连接器" });
            }

            if (!_visibleTabKeys.Contains(_activeTabKey))
                _activeTabKey = TabKeys.Installed;

            _viewTabs.IsVisible = _visibleTabKeys.Count > 1;
            _viewTabs.SelectedIndex = Math.Max(0, _visibleTabKeys.IndexOf(_activeTabKey));
        }
        finally
        {
            _updatingTabs = false;
        }

        SyncTabVisibility();
    }

    private void SwitchTab(string key)
    {
        if (!_visibleTabKeys.Contains(key)) key = TabKeys.Installed;
        _activeTabKey = key;

        _updatingTabs = true;
        try
        {
            _viewTabs.SelectedIndex = Math.Max(0, _visibleTabKeys.IndexOf(key));
        }
        finally
        {
            _updatingTabs = false;
        }

        SyncTabVisibility();
    }

    private void SyncTabVisibility()
    {
        var inSubPage = IsInAnyDetailPage || _showingMoreExperimental;
        _mainHeaderBar.IsVisible = !inSubPage;
        if (inSubPage && string.IsNullOrWhiteSpace(_activeDshInstallRequestId))
            _addPluginModalOverlay.IsVisible = false;

        _installedTabBody.IsVisible = !inSubPage && _activeTabKey == TabKeys.Installed;
        _discoverTabBody.IsVisible = !inSubPage && _activeTabKey == TabKeys.Discover;
        _connectorsTabBody.IsVisible = !inSubPage && _activeTabKey == TabKeys.Connectors;
        _subPageHost.IsVisible = inSubPage;
    }

    private void OpenSubPage(
        string? builtInPluginId = null,
        bool showMoreExperimental = false,
        string? experimentalPluginId = null,
        bool experimentalFromMore = false,
        string? installedDshBundleName = null,
        string? installedNativePluginId = null)
    {
        _activeBuiltInPluginId = string.IsNullOrWhiteSpace(builtInPluginId) ? null : builtInPluginId;
        _activeExperimentalPluginId = string.IsNullOrWhiteSpace(experimentalPluginId) ? null : experimentalPluginId;
        _experimentalDetailFromMore = _activeExperimentalPluginId is not null && experimentalFromMore;
        _activeInstalledDshBundleName = string.IsNullOrWhiteSpace(installedDshBundleName) ? null : installedDshBundleName;
        _activeInstalledNativePluginId = string.IsNullOrWhiteSpace(installedNativePluginId) ? null : installedNativePluginId;
        _detailRowsFilterQuery = string.Empty;
        _detailVersionsExpanded = false;
        _detailShowPrerelease = false;
        _showingMoreExperimental = !IsInAnyDetailPage && showMoreExperimental;
        _builtInDetailFeedback.IsVisible = false;
        _builtInDetailFeedback.Text = string.Empty;
        if (_bundleConfigWebView is not null)
        {
            if (_bundleConfigWebView.Parent is Decorator webDec) webDec.Child = null;
            else if (_bundleConfigWebView.Parent is Panel webPnl) webPnl.Children.Remove(_bundleConfigWebView);
        }
        _subPageHost.Children.Clear();

        if (_activeBuiltInPluginId is not null)
        {
            RenderBuiltInPluginDetailPage(_activeBuiltInPluginId);
        }
        else if (_activeExperimentalPluginId is not null)
        {
            if (_activeExperimentalPluginId == ExperimentalIds.VoiceInput)
                VoiceStatusRefreshRequested?.Invoke();
            else if (_activeExperimentalPluginId == ExperimentalIds.ComputerUse)
                CuaStatusRefreshRequested?.Invoke();
            RenderExperimentalPluginDetailPage(_activeExperimentalPluginId);
        }
        else if (_activeInstalledDshBundleName is not null)
        {
            var pkg = _activeInstalledDshBundleName;
            var targetBundle = _dshBundles.FirstOrDefault(b => string.Equals(b.Name, pkg, StringComparison.Ordinal));
            if (targetBundle is not null && IsNpmRegistryBundle(targetBundle)
                && !_bundleVersionChecks.ContainsKey(pkg) && _bundleVersionChecking.Add(pkg))
            {
                DshBundleVersionsCheckRequested?.Invoke(pkg);
            }
            RenderInstalledDshBundleDetailPage(pkg);
        }
        else if (_activeInstalledNativePluginId is not null)
        {
            RenderInstalledNativePluginDetailPage(_activeInstalledNativePluginId);
        }
        else if (_showingMoreExperimental)
        {
            RenderMoreExperimentalPage();
        }
        else
        {
            RebuildBuiltInConfigCards();
            RebuildExperimentalCards();
            RenderDshBundles();
        }

        SyncTabVisibility();
    }

    // ── Tab 1: 已安装（严格对齐 DSH 三大分组）───────────────────

    private void BuildInstalledTabBody()
    {
        // Group 1: 内置插件配置（4 项）
        var basicGroup = BuildGroupSection("内置插件配置", trailing: null, _builtInConfigCardsHost);

        // Group 2: 实验性插件（含「更多 >」按钮）
        var moreBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Padding = new Thickness(8, 2),
            MinHeight = 0,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = "更多", FontSize = 13, VerticalAlignment = VerticalAlignment.Center },
                    new LucideIcon { Kind = LucideIconKind.ChevronRight, Size = 14, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        AutomationProperties.SetAutomationId(moreBtn, "PluginsExperimentalMoreButton");
        AutomationProperties.SetName(moreBtn, "更多");
        moreBtn.Click += (_, _) => OpenMoreExperimental(true);

        var experimentalBody = new StackPanel
        {
            Spacing = 6,
            Children = { _experimentalCardsHost, _chatImportFeedback },
        };
        var experimentalGroup = BuildGroupSection("实验性插件", trailing: moreBtn, experimentalBody);

        // Group 3: 统一「已安装插件」分组（DSH 组合包 + 桌面原生扩展，不再拆出多余安装入口）
        var refreshInstalledBtn = new ArcButton
        {
            Content = "刷新",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
        };
        refreshInstalledBtn.Click += (_, _) =>
        {
            DshBundlesRefreshRequested?.Invoke();
            ReloadRequested?.Invoke();
        };

        var installedContent = new StackPanel { Spacing = 10 };
        installedContent.Children.Add(_dshBundlesHost);
        installedContent.Children.Add(_nativeInstalledHost);

        var dirActions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 6,
            LineSpacing = 6,
            Children = { _browseButton, _reloadButton, _clearDirectoryButton },
        };

        var dirInfo = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                BuildKeyValueLine("生效插件目录", _directoryText),
                BuildKeyValueLine("目录来源", _directorySourceText),
                BuildKeyValueLine("NuGet 托管包", _managedPackagesText),
                dirActions,
                _diagnosticsList,
            },
        };
        var dirCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12),
            IsVisible = false,
            Child = dirInfo,
        };
        DshTheme.Bind(dirCard, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(dirCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        var dirToggleBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new LucideIcon { Kind = LucideIconKind.FolderOpen, Size = 12, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "插件目录与加载诊断", FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        dirToggleBtn.Click += (_, _) => dirCard.IsVisible = !dirCard.IsVisible;

        installedContent.Children.Add(dirToggleBtn);
        installedContent.Children.Add(dirCard);

        var installedGroup = BuildGroupSection("已安装插件", trailing: refreshInstalledBtn, installedContent);
        RenderDshBundles();

        _installedTabBody.Children.Add(basicGroup);
        _installedTabBody.Children.Add(experimentalGroup);
        _installedTabBody.Children.Add(installedGroup);
    }

    private static StackPanel BuildGroupSection(string heading, Control? trailing, Control body)
    {
        var title = new TextBlock
        {
            Text = heading,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var head = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(title, 0);
        head.Children.Add(title);
        if (trailing is not null)
        {
            Grid.SetColumn(trailing, 1);
            head.Children.Add(trailing);
        }

        return new StackPanel
        {
            Spacing = 10,
            Children = { head, body },
        };
    }

    private static Grid BuildKeyValueLine(string label, TextBlock valueBlock)
    {
        var k = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(k, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), ColumnSpacing = 8 };
        Grid.SetColumn(k, 0);
        Grid.SetColumn(valueBlock, 1);
        g.Children.Add(k);
        g.Children.Add(valueBlock);
        return g;
    }

    // ── Group 1: 四大官方内置插件卡片 ───────────────────────────

    private void RebuildBuiltInConfigCards()
    {
        _builtInConfigCardsHost.Children.Clear();
        var cfg = _builtInPluginsConfig;

        var subSummary = cfg.Subagent.MaxDepth == 0
            ? "已禁用"
            : $"深度 {cfg.Subagent.MaxDepth} · 并行 {cfg.Subagent.MaxActive}";
        var sLabel = WebSearchProviderOptions.FirstOrDefault(o => o.Key == cfg.WebSearch.SearchProvider).Label ?? cfg.WebSearch.SearchProvider;
        var fLabel = WebFetchProviderOptions.FirstOrDefault(o => o.Key == cfg.WebSearch.FetchProvider).Label ?? cfg.WebSearch.FetchProvider;
        var webSummary = $"{ShortLabel(sLabel)} · {ShortLabel(fLabel)}";
        var loopSummary = $"并行上限 {cfg.AgentLoop.MaxParallelToolCalls}";
        var shellSummary = $"{cfg.Shell.TimeoutMs} ms · {cfg.Shell.MaxOutputBytes} B";

        var items = new (string Id, LucideIconKind Icon, string Title, string Description, string Summary)[]
        {
            (SettingsView.BuiltInPluginIds.Subagent, LucideIconKind.Network, "子智能体", "设置子智能体的递归层级、数量和模型。", subSummary),
            (SettingsView.BuiltInPluginIds.WebSearch, LucideIconKind.Globe, "网页搜索与获取", "选择网页搜索与网页获取使用的提供方。", webSummary),
            (SettingsView.BuiltInPluginIds.AgentLoop, LucideIconKind.RefreshCw, "Agent 循环", "控制 Agent 派发工具调用的方式。", loopSummary),
            (SettingsView.BuiltInPluginIds.Shell, LucideIconKind.Terminal, "终端", "限制每条命令最多能跑多久、最多输出多少内容。", shellSummary),
        };

        foreach (var (id, iconKind, title, desc, summary) in items)
        {
            var iconBox = BuildPluginArtworkBox(iconKind, isPrimary: true);

            var titleText = new TextBlock
            {
                Text = title,
                FontSize = 14,
                FontWeight = FontWeight.Medium,
            };
            DshTheme.Bind(titleText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

            var descText = new TextBlock
            {
                Text = desc,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(descText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var textStack = new StackPanel
            {
                Spacing = 3,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { titleText, descText },
            };

            var summaryText = new TextBlock
            {
                Text = summary,
                FontSize = 12,
                FontFamily = DshTheme.MonoFont,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(summaryText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

            var chevron = new LucideIcon { Kind = LucideIconKind.ChevronRight, Size = 15, VerticalAlignment = VerticalAlignment.Center };
            DshTheme.Bind(chevron, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

            var trailing = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { summaryText, chevron },
            };

            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                ColumnSpacing = 14,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(iconBox, 0);
            Grid.SetColumn(textStack, 1);
            Grid.SetColumn(trailing, 2);
            rowGrid.Children.Add(iconBox);
            rowGrid.Children.Add(textStack);
            rowGrid.Children.Add(trailing);

            var cardBtn = DshPopupSurface.CreateMenuItem(rowGrid, minHeight: 68, padding: new Thickness(12, 10));
            cardBtn.CornerRadius = new CornerRadius(14);
            AutomationProperties.SetAutomationId(cardBtn, $"PluginsBuiltInCard_{id}");
            AutomationProperties.SetName(cardBtn, $"查看 {title}");

            var capturedId = id;
            cardBtn.Click += (_, _) => OpenBuiltInPluginDetail(capturedId);
            _builtInConfigCardsHost.Children.Add(cardBtn);
        }
    }

    private static Border BuildPluginArtworkBox(LucideIconKind kind, bool isPrimary)
    {
        var icon = new LucideIcon
        {
            Kind = kind,
            Size = 22,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () =>
            isPrimary ? DshTheme.Accent : DshTheme.LabelSecondary);

        // 1:1 对齐 DSH .cardIcon: 48×48, 0.5px solid border-l3, radius-lg(12px), 透明底
        var box = new Border
        {
            Width = 48,
            Height = 48,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(0.5),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Child = icon,
        };
        DshTheme.Bind(box, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return box;
    }

    private static Border BuildRowArtworkBox(LucideIconKind kind)
    {
        var icon = new LucideIcon
        {
            Kind = kind,
            Size = 18,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

        // 1:1 对齐 DSH .rowIcon: 40×40, 0.5px solid border-l3, radius-md(8px), 透明底
        var box = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0.5),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Child = icon,
        };
        DshTheme.Bind(box, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return box;
    }

    // ── Group 2: 实验性插件卡片与「更多」子页 ───────────────────

    private void RebuildExperimentalCards()
    {
        _experimentalCardsHost.Children.Clear();
        foreach (var item in ExperimentalCatalog)
        {
            // 对齐 DSH pinnedToMainList：主列表展示非 InMoreOnly 项，以及用户已开启的 More 项
            if (item.InMoreOnly && !IsExperimentalEnabled(item.Id))
                continue;
            _experimentalCardsHost.Children.Add(BuildExperimentalCard(item));
        }
    }

    private void RenderMoreExperimentalPage()
    {
        _subPageHost.Spacing = 16;
        _subPageHost.Children.Clear();

        var backBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 30,
            Height = 30,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Content = new LucideIcon { Kind = LucideIconKind.ChevronLeft, Size = 18 },
        };
        AutomationProperties.SetAutomationId(backBtn, "PluginsMoreBackButton");
        AutomationProperties.SetName(backBtn, "返回插件列表");
        backBtn.Click += (_, _) => OpenMoreExperimental(false);

        var heading = new TextBlock
        {
            Text = "实验性插件",
            FontSize = 22,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(heading, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        _subPageHost.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { backBtn, heading },
        });

        var list = new StackPanel { Spacing = 4 };
        foreach (var item in ExperimentalCatalog)
            list.Children.Add(BuildExperimentalCard(item));
        _subPageHost.Children.Add(list);
    }

    private Control BuildExperimentalCard(ExperimentalPluginDescriptor item)
    {
        var enabled = IsExperimentalEnabled(item.Id);
        var iconBox = BuildPluginArtworkBox(item.Icon, isPrimary: false);

        var titleText = new TextBlock
        {
            Text = item.Title,
            FontSize = 14,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(titleText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { titleText },
        };
        if (item.ShowExperimentalBadge)
        {
            titleRow.Children.Add(new ArcBadge
            {
                Content = "实验性",
                Tone = BadgeTone.Info,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        var descText = new TextBlock
        {
            Text = item.Description,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(descText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var textStack = new StackPanel
        {
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { titleRow, descText },
        };

        var toggle = new TKCode.Arc.Switch
        {
            IsChecked = enabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(toggle, $"PluginsExperimentalSwitch_{item.Id}");
        AutomationProperties.SetName(toggle, $"启用 {item.Title}");

        var capturedId = item.Id;
        toggle.IsCheckedChanged += (_, _) =>
        {
            var next = toggle.IsChecked == true;
            _experimentalStates[capturedId] = next;
            RebuildViewTabs();
            if (_showingMoreExperimental)
            {
                if (capturedId is ExperimentalIds.ChatImport or ExperimentalIds.ComputerUse)
                    RenderMoreExperimentalPage();
            }
            else
            {
                RebuildExperimentalCards();
            }
            ExperimentalPluginToggled?.Invoke(capturedId, next);
        };

        Control trailingControl = toggle;
        if (item.Id == ExperimentalIds.ChatImport && enabled)
        {
            var importBtn = new ArcButton
            {
                Content = "导入 ZIP…",
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                Height = 28,
                Padding = new Thickness(10, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(importBtn, "PluginsChatImportButton");
            AutomationProperties.SetName(importBtn, "导入会话 ZIP");
            importBtn.Click += (_, _) => ImportChatZipRequested?.Invoke();

            trailingControl = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { importBtn, toggle },
            };
        }
        else if (item.Id == ExperimentalIds.VoiceInput && enabled)
        {
            var configBtn = new ArcButton
            {
                Content = _voiceConfigExpanded ? "收起配置" : "语音配置",
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                Height = 28,
                Padding = new Thickness(10, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(configBtn, "PluginsVoiceConfigToggleButton");
            configBtn.Click += (_, _) =>
            {
                _voiceConfigExpanded = !_voiceConfigExpanded;
                if (_voiceConfigExpanded) VoiceStatusRefreshRequested?.Invoke();
                RebuildExperimentalCards();
            };

            trailingControl = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { configBtn, toggle },
            };
        }
        else if (item.Id == ExperimentalIds.ComputerUse && enabled)
        {
            var permBtn = new ArcButton
            {
                Content = _cuaPermissionsExpanded ? "收起权限" : "权限与授权",
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                Height = 28,
                Padding = new Thickness(10, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(permBtn, "PluginsCuaPermissionsToggleButton");
            permBtn.Click += (_, _) =>
            {
                _cuaPermissionsExpanded = !_cuaPermissionsExpanded;
                if (_cuaPermissionsExpanded) CuaStatusRefreshRequested?.Invoke();
                if (_showingMoreExperimental) RenderMoreExperimentalPage();
                else RebuildExperimentalCards();
            };

            trailingControl = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { permBtn, toggle },
            };
        }

        // 左侧（图标 + 标题 + 徽章 + 描述）作为可点击触发区进入详情页，与右侧开关/操作按钮严格分离，不抢占点击事件（对齐 DSH CardHead）
        var leftContent = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(iconBox, 0);
        Grid.SetColumn(textStack, 1);
        leftContent.Children.Add(iconBox);
        leftContent.Children.Add(textStack);

        var openFromMore = _showingMoreExperimental;
        var openBtn = new Avalonia.Controls.Button
        {
            Theme = DshPopupSurface.MenuItemTheme,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = leftContent,
        };
        AutomationProperties.SetAutomationId(openBtn, $"PluginsExperimentalCard_{item.Id}");
        AutomationProperties.SetName(openBtn, $"查看 {item.Title}");
        openBtn.Click += (_, _) => OpenExperimentalPluginDetail(capturedId, fromMore: openFromMore);

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(openBtn, 0);
        Grid.SetColumn(trailingControl, 1);
        rowGrid.Children.Add(openBtn);
        rowGrid.Children.Add(trailingControl);

        Control cardContent = rowGrid;
        if (item.Id == ExperimentalIds.VoiceInput && enabled && _voiceConfigExpanded)
        {
            cardContent = new StackPanel
            {
                Spacing = 10,
                Children = { rowGrid, BuildVoiceInlineConfigPanel() },
            };
        }
        else if (item.Id == ExperimentalIds.ComputerUse && enabled && _cuaPermissionsExpanded)
        {
            cardContent = new StackPanel
            {
                Spacing = 10,
                Children = { rowGrid, BuildCuaPermissionsInlinePanel() },
            };
        }

        // 对齐 DSH .card: margin 0 -8px, padding 8px, 无底色无边框，仅 hover 浮现 InteractiveHover
        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(-8, 0),
            Padding = new Thickness(8),
            Background = Brushes.Transparent,
            Child = cardContent,
        };
        card.PointerEntered += (_, _) => card.Background = DshTheme.Brush(DshTheme.InteractiveHover);
        card.PointerExited += (_, _) => card.Background = Brushes.Transparent;
        return card;
    }

    private Control BuildVoiceInlineConfigPanel()
    {
        var st = _voiceStatus;
        var provider = st?.Provider ?? "apple-speech";
        var language = st?.Language ?? "auto";
        var origin = st?.ModelOrigin ?? "auto";

        var statusLine = new TextBlock
        {
            Text = st is null
                ? "状态：等待连接宿主获取语音引擎状态…"
                : st.Preparing
                    ? $"准备中（{Math.Round(st.PrepareProgress * 100):0}%）：{st.PrepareMessage}"
                    : !string.IsNullOrWhiteSpace(st.Error)
                        ? $"错误：{st.Error}"
                        : st.Ready
                            ? $"已就绪 · 引擎：{FormatVoiceProviderLabel(provider)} · 麦克风：{FormatPerm(st.MicPermission)} · 系统语音：{FormatPerm(st.SpeechPermission)}"
                            : $"未就绪 · 请配置或下载模型 · 麦克风：{FormatPerm(st.MicPermission)}",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(statusLine, TextBlock.ForegroundProperty, () =>
            !string.IsNullOrWhiteSpace(st?.Error) ? DshTheme.Danger
            : st?.Ready == true ? DshTheme.Success
            : DshTheme.LabelSecondary);

        var providerBox = new ComboBox
        {
            MinWidth = 190,
            ItemsSource = new[] { "apple-speech", "sensevoice-local", "cloud-whisper" },
            SelectedItem = provider,
        };
        AutomationProperties.SetAutomationId(providerBox, "VoiceProviderCombo");

        var langBox = new ComboBox
        {
            MinWidth = 100,
            ItemsSource = new[] { "auto", "zh", "en", "ja", "ko", "yue" },
            SelectedItem = language,
        };
        AutomationProperties.SetAutomationId(langBox, "VoiceLanguageCombo");

        var originBox = new ComboBox
        {
            MinWidth = 175,
            ItemsSource = new[] { "auto", "https://hf-mirror.com", "https://huggingface.co" },
            SelectedItem = origin,
            IsVisible = provider == "sensevoice-local",
        };

        var endpointInput = new ArcInput
        {
            Text = st?.CloudEndpoint ?? "https://api.openai.com/v1/audio/transcriptions",
            Placeholder = "云端 Whisper 接口 URL",
            IsVisible = provider == "cloud-whisper",
        };
        var modelInput = new ArcInput
        {
            Text = st?.CloudModel ?? "whisper-1",
            Placeholder = "模型名（如 whisper-1 / FunAudioLLM/SenseVoiceSmall）",
            IsVisible = provider == "cloud-whisper",
        };
        var apiKeyInput = new ArcInput
        {
            Text = string.Empty,
            Placeholder = st?.HasCloudApiKey == true ? "已保存 API Key（留空保持不变）" : "输入云端 STT API Key",
            IsVisible = provider == "cloud-whisper",
        };

        var saveBtn = new ArcButton
        {
            Content = "保存语音设置",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Height = 28,
            Padding = new Thickness(12, 0),
        };
        AutomationProperties.SetAutomationId(saveBtn, "VoiceSaveConfigButton");
        saveBtn.Click += (_, _) =>
        {
            var chosenProvider = providerBox.SelectedItem?.ToString() ?? provider;
            VoiceConfigSaveRequested?.Invoke(new UpdateVoiceConfigCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Provider = chosenProvider,
                Language = langBox.SelectedItem?.ToString() ?? "auto",
                ModelOrigin = originBox.SelectedItem?.ToString() ?? "auto",
                CloudEndpoint = endpointInput.Text?.Trim(),
                CloudModel = modelInput.Text?.Trim(),
                CloudApiKey = string.IsNullOrWhiteSpace(apiKeyInput.Text) ? null : apiKeyInput.Text.Trim(),
            });
        };

        var prepareBtn = new ArcButton
        {
            Content = st?.Preparing == true
                ? "取消下载"
                : st?.SenseVoiceModelsCached == true ? "重新校验 SenseVoice 模型" : "下载 SenseVoice 模型 (~240MB)",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Height = 28,
            Padding = new Thickness(10, 0),
            IsVisible = provider == "sensevoice-local",
        };
        AutomationProperties.SetAutomationId(prepareBtn, "VoicePrepareModelButton");
        prepareBtn.Click += (_, _) =>
        {
            if (st?.Preparing == true)
                VoiceCancelPrepareRequested?.Invoke();
            else
                VoicePrepareRequested?.Invoke(originBox.SelectedItem?.ToString() ?? "auto");
        };

        providerBox.SelectionChanged += (_, _) =>
        {
            var sel = providerBox.SelectedItem?.ToString() ?? "apple-speech";
            var isCloud = sel == "cloud-whisper";
            var isSv = sel == "sensevoice-local";
            endpointInput.IsVisible = isCloud;
            modelInput.IsVisible = isCloud;
            apiKeyInput.IsVisible = isCloud;
            originBox.IsVisible = isSv;
            prepareBtn.IsVisible = isSv;
        };

        var topControls = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new TextBlock { Text = "引擎", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) },
                providerBox,
                new TextBlock { Text = "语言", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) },
                langBox,
                originBox,
            },
        };

        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { saveBtn, prepareBtn },
        };

        var panel = new Border
        {
            Margin = new Thickness(46, 0, 0, 0),
            Padding = new Thickness(12, 10),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 8,
                Children = { statusLine, topControls, endpointInput, modelInput, apiKeyInput, actionRow },
            },
        };
        DshTheme.Bind(panel, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(panel, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return panel;
    }

    private static string FormatVoiceProviderLabel(string id) => id switch
    {
        "apple-speech" => "macOS 原生语音识别",
        "sensevoice-local" => "本地 SenseVoice ONNX",
        "cloud-whisper" => "云端 Whisper API",
        _ => id,
    };

    private static string FormatPerm(string? perm) => perm switch
    {
        "authorized" => "已授权",
        "denied" => "已拒绝",
        "restricted" => "受限",
        "not-determined" => "待首次授权",
        _ => "未知",
    };

    private Control BuildCuaPermissionsInlinePanel()
    {
        var st = _cuaStatus;
        var summary = new TextBlock
        {
            Text = st is null
                ? "正在查询 macOS 原生 Computer Use 权限与 Helper 状态…"
                : !st.Supported
                    ? (st.Error ?? "当前平台暂不支持原生桌面操控（仅支持 macOS）。")
                    : !string.IsNullOrWhiteSpace(st.Error)
                        ? $"Helper 异常：{st.Error}"
                        : $"DougongComputerUse.app：{(st.HelperReady ? "已就绪" : "未就绪")} · 辅助功能：{(st.AccessibilityGranted ? "已授权" : "未授权")} · 屏幕录制：{(st.ScreenRecordingGranted ? "已授权" : "未授权")}",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetAutomationId(summary, "CuaPermissionsStatusText");
        DshTheme.Bind(summary, TextBlock.ForegroundProperty, () =>
            st?.Supported == false || !string.IsNullOrWhiteSpace(st?.Error) ? DshTheme.Danger
            : st?.AccessibilityGranted == true && st.ScreenRecordingGranted ? DshTheme.Success
            : DshTheme.LabelSecondary);

        var openAxBtn = new ArcButton
        {
            Content = "打开辅助功能设置",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Height = 26,
            Padding = new Thickness(10, 0),
        };
        AutomationProperties.SetAutomationId(openAxBtn, "CuaOpenAccessibilityButton");
        openAxBtn.Click += (_, _) => CuaOpenPrivacySettingsRequested?.Invoke("accessibility");

        var openSrBtn = new ArcButton
        {
            Content = "打开屏幕录制设置",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Height = 26,
            Padding = new Thickness(10, 0),
        };
        AutomationProperties.SetAutomationId(openSrBtn, "CuaOpenScreenRecordingButton");
        openSrBtn.Click += (_, _) => CuaOpenPrivacySettingsRequested?.Invoke("screen_recording");

        var refreshBtn = new ArcButton
        {
            Content = "刷新检测",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 26,
            Padding = new Thickness(8, 0),
        };
        AutomationProperties.SetAutomationId(refreshBtn, "CuaRefreshStatusButton");
        refreshBtn.Click += (_, _) => CuaStatusRefreshRequested?.Invoke();

        var actions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { openAxBtn, openSrBtn, refreshBtn },
        };
        openSrBtn.Margin = new Thickness(6, 0, 6, 0);

        var stack = new StackPanel { Spacing = 8, Children = { summary, actions } };

        if (!string.IsNullOrWhiteSpace(st?.HelperBundlePath))
        {
            var helperHint = new TextBlock
            {
                Text = $"将此应用拖入 macOS 隐私列表并开启开关：{st.HelperBundlePath}",
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(helperHint, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            stack.Children.Add(helperHint);
        }

        if (st?.AuthorizedApps is { Count: > 0 } apps)
        {
            var authHeader = new TextBlock
            {
                Text = $"已授权外部应用（{apps.Count}）",
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
            };
            DshTheme.Bind(authHeader, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
            stack.Children.Add(authHeader);

            foreach (var app in apps)
            {
                var appLabel = new TextBlock
                {
                    Text = $"{app.AppName} ({app.BundleId}) · {(app.Scope == "always" ? "始终允许" : "本会话")}",
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                DshTheme.Bind(appLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

                var revokeBtn = new ArcButton
                {
                    Content = "撤销",
                    Variant = ButtonVariant.Ghost,
                    Size = ControlSize.Small,
                    Height = 22,
                    Padding = new Thickness(8, 0),
                };
                var bid = app.BundleId;
                AutomationProperties.SetAutomationId(revokeBtn, $"CuaRevokeAppButton_{bid}");
                revokeBtn.Click += (_, _) => CuaRevokeAppRequested?.Invoke(bid);

                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = 8,
                };
                Grid.SetColumn(appLabel, 0);
                Grid.SetColumn(revokeBtn, 1);
                row.Children.Add(appLabel);
                row.Children.Add(revokeBtn);
                stack.Children.Add(row);
            }
        }

        var panel = new Border
        {
            Margin = new Thickness(46, 0, 0, 0),
            Padding = new Thickness(12, 10),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
        DshTheme.Bind(panel, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(panel, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return panel;
    }

    // ── Tab 2: 发现（主入口：DSH format:1 插件索引市场；次区：桌面原生 NuGet UI 插件）──

    private void BuildDiscoverTabBody()
    {
        // 1) 主区：DSH format:1 插件索引市场
        AutomationProperties.SetAutomationId(_dshIndexUrlInput, "DshIndexUrlInput");
        AutomationProperties.SetAutomationId(_dshAddIndexButton, "DshAddIndexButton");
        AutomationProperties.SetAutomationId(_dshMarketSearchInput, "DshMarketSearchInput");
        AutomationProperties.SetAutomationId(_dshMarketSearchButton, "DshMarketSearchButton");
        AutomationProperties.SetAutomationId(_dshMarketRefreshButton, "DshMarketRefreshButton");

        _dshAddIndexButton.Click += (_, _) =>
        {
            var raw = _dshIndexUrlInput.Text?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                _dshIndexUrlInput.IsInvalid = true;
                return;
            }
            _dshIndexUrlInput.IsInvalid = false;
            var next = _dshIndexes.Select(i => i.Url).ToList();
            if (!next.Any(u => string.Equals(u, raw, StringComparison.Ordinal)))
                next.Add(raw);
            _activeDshIndexUrl = raw;
            _dshIndexUrlInput.Text = string.Empty;
            DshMarketIndexesChanged?.Invoke(next);
        };

        _dshMarketSearchButton.Click += (_, _) => TriggerDshMarketSearch(refresh: false);
        _dshMarketRefreshButton.Click += (_, _) => TriggerDshMarketSearch(refresh: true);

        var indexAddRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 8,
            Children = { _dshIndexUrlInput, _dshAddIndexButton },
        };
        var dshSearchRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 8,
            Children = { _dshMarketSearchInput, _dshMarketSearchButton, _dshMarketRefreshButton },
        };

        _dshDetailCard.CornerRadius = new CornerRadius(12);
        _dshDetailCard.BorderThickness = new Thickness(1);
        _dshDetailCard.Padding = new Thickness(16, 14);
        _dshDetailCard.Child = _dshDetailBody;
        DshTheme.Bind(_dshDetailCard, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(_dshDetailCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        var dshTopCard = WrapCard(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                indexAddRow,
                _dshIndexChipsHost,
                dshSearchRow,
                _dshCategoryChipsHost,
                _dshSortChipsHost,
                _dshMarketStatusText,
                _dshMarketAlert,
            },
        });

        var dshSection = BuildGroupSection(
            "DSH 插件索引市场（format: 1）",
            trailing: null,
            new StackPanel
            {
                Spacing = 12,
                Children = { dshTopCard, _dshDetailCard, _dshMarketEmptyHost, _dshMarketResultsList },
            });

        // 2) 次区：桌面原生 UI 插件（NuGet / .nupkg，保留完整向后兼容）
        var searchRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 8,
            Children = { _marketSearchField, _marketSearchButton },
        };
        var feedRow = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 8,
            Children = { _feedUrlInput, _applyFeedButton, _resetFeedButton },
        };

        var topCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    searchRow,
                    feedRow,
                    _marketMetaText,
                    _marketAlert,
                },
            },
        };
        DshTheme.Bind(topCard, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(topCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        var nugetSection = BuildGroupSection(
            "桌面原生 UI 插件（NuGet）",
            trailing: null,
            new StackPanel
            {
                Spacing = 10,
                Children = { topCard, _marketResultsHost },
            });

        _discoverTabBody.Children.Add(dshSection);
        _discoverTabBody.Children.Add(nugetSection);
    }

    // ── Tab 3: 连接器（MCP 服务）────────────────────────────────

    private void BuildConnectorsTabBody()
    {
        var mcpNameInput = new ArcInput
        {
            Label = "服务名称",
            IsLabelVisible = false,
            PlaceholderText = "例如 github / filesystem",
            Size = ControlSize.Small,
            Width = 150,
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
            MinWidth = 240,
        };
        var mcpAddBtn = new ArcButton
        {
            Content = "添加连接器",
            Variant = ButtonVariant.Primary,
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

        var addCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "添加 MCP 连接器", FontSize = 14, FontWeight = FontWeight.SemiBold },
                    MutedLine("支持外部 stdio 命令与远程 SSE 端点，保存至 ~/.dougong-desktop/mcp-servers.json。"),
                    new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        ItemSpacing = 8,
                        LineSpacing = 8,
                        Children = { mcpNameInput, mcpTransport, mcpCmdInput, mcpAddBtn },
                    },
                },
            },
        };
        DshTheme.Bind(addCard, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(addCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        _connectorsTabBody.Children.Add(addCard);
        _connectorsTabBody.Children.Add(_mcpConnectorsHost);
    }

    private void RenderMcpConnectors()
    {
        _mcpConnectorsHost.Children.Clear();
        if (_mcpServers.Count == 0)
        {
            _mcpConnectorsHost.Children.Add(new ArcEmptyState
            {
                Title = "尚未连接任何外部 MCP 服务",
                Description = "在上方填写服务名称与启动命令或 SSE 地址即可添加连接器。",
                Margin = new Thickness(0, 8),
            });
            return;
        }

        foreach (var srv in _mcpServers)
        {
            var captured = srv;
            var iconBox = BuildPluginArtworkBox(LucideIconKind.Plug, isPrimary: srv.Enabled);

            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = srv.Name, FontSize = 14, FontWeight = FontWeight.Medium },
                    new ArcBadge
                    {
                        Content = srv.Transport.ToUpperInvariant(),
                        Tone = BadgeTone.Neutral,
                    },
                },
            };
            var cmdLine = new TextBlock
            {
                Text = srv.CommandOrUrl,
                FontSize = 12,
                FontFamily = DshTheme.MonoFont,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            DshTheme.Bind(cmdLine, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var toggle = new TKCode.Arc.Switch { IsChecked = srv.Enabled, VerticalAlignment = VerticalAlignment.Center };
            toggle.IsCheckedChanged += (_, _) =>
                McpServerSaveRequested?.Invoke(captured with { Enabled = toggle.IsChecked == true });

            var delBtn = new ArcButton
            {
                Content = "删除",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                VerticalAlignment = VerticalAlignment.Center,
            };
            delBtn.Click += (_, _) => McpServerDeleteRequested?.Invoke(captured.Id);

            var trailing = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { toggle, delBtn },
            };

            var infoStack = new StackPanel
            {
                Spacing = 3,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { titleRow, cmdLine },
            };
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                ColumnSpacing = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(PlaceCol(iconBox, 0));
            row.Children.Add(PlaceCol(infoStack, 1));
            row.Children.Add(PlaceCol(trailing, 2));

            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10),
                Child = row,
            };
            DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.Layer2);
            DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);
            _mcpConnectorsHost.Children.Add(card);
        }
    }

    // ── 内置插件 4 项详情配置页（与「设置 → 内置插件」共享同一引擎契约）──

    private void RenderBuiltInPluginDetailPage(string pluginId, bool preserveFeedback = false)
    {
        _subPageHost.Spacing = 16;
        _subPageHost.Children.Clear();
        if (!preserveFeedback)
        {
            _builtInDetailFeedback.IsVisible = false;
            _builtInDetailFeedback.Text = string.Empty;
        }

        var backIcon = new LucideIcon { Kind = LucideIconKind.ArrowLeft, Size = 14, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(backIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
        var backLabel = new TextBlock { Text = "返回插件", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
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
        AutomationProperties.SetAutomationId(backBtn, "PluginsBuiltInBackButton");
        backBtn.Click += (_, _) => OpenBuiltInPluginDetail(null);
        _subPageHost.Children.Add(backBtn);

        switch (pluginId)
        {
            case SettingsView.BuiltInPluginIds.Subagent:
                BuildSubagentDetail();
                break;
            case SettingsView.BuiltInPluginIds.WebSearch:
                BuildWebSearchDetail();
                break;
            case SettingsView.BuiltInPluginIds.AgentLoop:
                BuildAgentLoopDetail();
                break;
            case SettingsView.BuiltInPluginIds.Shell:
                BuildShellDetail();
                break;
        }
    }

    private void AddDetailHeading(string title, string description)
    {
        var h = new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeight.SemiBold };
        DshTheme.Bind(h, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        _subPageHost.Children.Add(new StackPanel { Spacing = 4, Children = { h, MutedLine(description) } });
    }

    private void BuildSubagentDetail()
    {
        var sub = _builtInPluginsConfig.Subagent;
        AddDetailHeading("子智能体", "设置子智能体的递归层级、数量和模型。");

        var (depthCard, depthInput, depthErr, depthBadge, depthReset) = BuildNumericFieldCard(
            "最大递归深度", "限制 Agent 创建子智能体的递归层级（0 表示禁用）",
            sub.MaxDepth, sub.DefaultMaxDepth, sub.MaxDepthOverridden, "PluginsSubagentMaxDepthInput");
        var (activeCard, activeInput, activeErr, activeBadge, activeReset) = BuildNumericFieldCard(
            "子智能体并行数量上限", "同一主 Agent 下同时存活的子智能体总数上限",
            sub.MaxActive, sub.DefaultMaxActive, sub.MaxActiveOverridden, "PluginsSubagentMaxActiveInput");

        var resetDepth = false;
        var resetActive = false;
        depthReset.Click += (_, _) => { resetDepth = true; depthInput.Text = sub.DefaultMaxDepth.ToString(); depthBadge.IsVisible = false; depthReset.IsVisible = false; depthErr.IsVisible = false; };
        activeReset.Click += (_, _) => { resetActive = true; activeInput.Text = sub.DefaultMaxActive.ToString(); activeBadge.IsVisible = false; activeReset.IsVisible = false; activeErr.IsVisible = false; };
        depthInput.TextChanged += (_, _) => { resetDepth = false; depthErr.IsVisible = false; };
        activeInput.TextChanged += (_, _) => { resetActive = false; activeErr.IsVisible = false; };

        var limitsGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 12 };
        Grid.SetColumn(depthCard, 0);
        Grid.SetColumn(activeCard, 1);
        limitsGrid.Children.Add(depthCard);
        limitsGrid.Children.Add(activeCard);

        var routes = CollectConfiguredRoutes();
        var defaultSelect = new TKCode.Arc.Select { Size = ControlSize.Small, HorizontalAlignment = HorizontalAlignment.Stretch };
        var inheritOpt = new SelectOption { Value = string.Empty, Label = "与父 Agent 相同" };
        defaultSelect.Items.Add(inheritOpt);
        SelectOption? selectedOpt = inheritOpt;
        foreach (var (route, label) in routes)
        {
            var opt = new SelectOption { Value = route, Label = label };
            defaultSelect.Items.Add(opt);
            if (!string.IsNullOrWhiteSpace(sub.DefaultModel) && string.Equals(sub.DefaultModel, route, StringComparison.OrdinalIgnoreCase))
                selectedOpt = opt;
        }
        if (!string.IsNullOrWhiteSpace(sub.DefaultModel) && selectedOpt == inheritOpt)
        {
            var missing = new SelectOption { Value = sub.DefaultModel, Label = $"{sub.DefaultModel}（已保存但当前不可用）" };
            defaultSelect.Items.Add(missing);
            selectedOpt = missing;
        }
        defaultSelect.SelectedItem = selectedOpt;

        var allowSwitch = new TKCode.Arc.Switch { IsChecked = sub.AllowModelSelection };
        var selectedAllowed = new HashSet<string>(sub.AllowedModels ?? [], StringComparer.OrdinalIgnoreCase);
        var allowedErr = new TextBlock { FontSize = 11.5, IsVisible = false };
        DshTheme.Bind(allowedErr, TextBlock.ForegroundProperty, () => DshTheme.Danger);
        var checklist = new StackPanel { Spacing = 6, IsVisible = sub.AllowModelSelection };
        foreach (var (route, label) in routes)
        {
            var r = route;
            var cb = new CheckBox { Content = label, IsChecked = selectedAllowed.Contains(route), FontSize = 12.5 };
            cb.IsCheckedChanged += (_, _) =>
            {
                if (cb.IsChecked == true) selectedAllowed.Add(r);
                else selectedAllowed.Remove(r);
                allowedErr.IsVisible = false;
            };
            checklist.Children.Add(cb);
        }
        if (routes.Count == 0)
            checklist.Children.Add(MutedLine("尚未配置模型提供商。请先在「设置 → 模型」添加至少一个提供商。"));
        checklist.Children.Add(allowedErr);
        allowSwitch.IsCheckedChanged += (_, _) => { checklist.IsVisible = allowSwitch.IsChecked == true; allowedErr.IsVisible = false; };

        var allowRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), VerticalAlignment = VerticalAlignment.Center };
        var allowTitle = new TextBlock { Text = "允许 Agent 为子智能体选择模型", FontSize = 13, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(allowTitle, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        Grid.SetColumn(allowTitle, 0);
        Grid.SetColumn(allowSwitch, 1);
        allowRow.Children.Add(allowTitle);
        allowRow.Children.Add(allowSwitch);

        var modelCard = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "子智能体默认模型", FontSize = 13, FontWeight = FontWeight.Medium },
                    MutedLine("父智能体未指定模型时使用此项。"),
                    defaultSelect,
                    allowRow,
                    checklist,
                },
            },
        };
        DshTheme.Bind(modelCard, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(modelCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        var saveBtn = new ArcButton { Variant = ButtonVariant.Primary, Size = ControlSize.Small, Content = "保存" };
        AutomationProperties.SetAutomationId(saveBtn, "PluginsBuiltInSaveButton");
        saveBtn.Click += (_, _) =>
        {
            var valid = true;
            int? parsedDepth = null;
            var rawD = depthInput.Text?.Trim();
            if (resetDepth || string.IsNullOrEmpty(rawD)) resetDepth = true;
            else if (!int.TryParse(rawD, out var d) || d < 0) { depthErr.Text = "请输入不小于 0 的整数。"; depthErr.IsVisible = true; valid = false; }
            else parsedDepth = d;

            int? parsedActive = null;
            var rawA = activeInput.Text?.Trim();
            if (resetActive || string.IsNullOrEmpty(rawA)) resetActive = true;
            else if (!int.TryParse(rawA, out var a) || a < 1) { activeErr.Text = "请输入不小于 1 的整数。"; activeErr.IsVisible = true; valid = false; }
            else parsedActive = a;

            var allowOn = allowSwitch.IsChecked == true;
            if (allowOn && selectedAllowed.Count == 0) { allowedErr.Text = "保存前请至少选择一个模型。"; allowedErr.IsVisible = true; valid = false; }
            if (!valid) return;

            var chosen = (defaultSelect.SelectedItem as SelectOption)?.Value as string;
            BuiltInPluginsUpdateRequested?.Invoke(new UpdateBuiltInPluginsConfigCommand
            {
                RequestId = string.Empty,
                Subagent = new SubagentPluginUpdate(
                    MaxDepth: resetDepth ? null : parsedDepth,
                    ResetMaxDepth: resetDepth,
                    MaxActive: resetActive ? null : parsedActive,
                    ResetMaxActive: resetActive,
                    DefaultModel: string.IsNullOrWhiteSpace(chosen) ? null : chosen,
                    ClearDefaultModel: string.IsNullOrWhiteSpace(chosen),
                    AllowModelSelection: allowOn,
                    AllowedModels: selectedAllowed.ToArray()),
            });
        };

        _subPageHost.Children.Add(limitsGrid);
        _subPageHost.Children.Add(modelCard);
        _subPageHost.Children.Add(BuildSaveFooter(saveBtn));
    }

    private void BuildWebSearchDetail()
    {
        var web = _builtInPluginsConfig.WebSearch;
        AddDetailHeading("网页搜索与获取", "选择网页搜索与网页获取使用的提供方。");

        var searchSelect = new TKCode.Arc.Select { Size = ControlSize.Small, HorizontalAlignment = HorizontalAlignment.Stretch };
        SelectOption? selS = null;
        foreach (var (k, l) in WebSearchProviderOptions)
        {
            var opt = new SelectOption { Value = k, Label = l };
            searchSelect.Items.Add(opt);
            if (string.Equals(k, web.SearchProvider, StringComparison.OrdinalIgnoreCase)) selS = opt;
        }
        searchSelect.SelectedItem = selS ?? searchSelect.Items[0];

        var (countCard, countInput, countErr, countBadge, countReset) = BuildNumericFieldCard(
            "每次搜索结果数", "每次搜索返回的结果条数（1–50）",
            web.SearchCount, web.DefaultSearchCount, web.SearchCountOverridden, "PluginsWebSearchCountInput");
        var resetCount = false;
        countReset.Click += (_, _) => { resetCount = true; countInput.Text = web.DefaultSearchCount.ToString(); countBadge.IsVisible = false; countReset.IsVisible = false; countErr.IsVisible = false; };
        countInput.TextChanged += (_, _) => { resetCount = false; countErr.IsVisible = false; };

        var searchBase = new ArcInput { Label = "Base URL", IsLabelVisible = false, Text = web.SearchBaseUrl ?? string.Empty, PlaceholderText = "留空使用默认端点", Size = ControlSize.Small, HorizontalAlignment = HorizontalAlignment.Stretch };
        var searchKey = new ArcPasswordField { Label = "API Key", IsLabelVisible = false, PlaceholderText = web.HasSearchApiKey ? "已配置密钥（留空保持不变）" : "输入 API Key", Size = ControlSize.Small, HorizontalAlignment = HorizontalAlignment.Stretch };
        var clearSKey = false;
        var clearSKeyBtn = new ArcButton { Variant = ButtonVariant.Ghost, Size = ControlSize.Small, Content = "清除密钥", IsVisible = web.HasSearchApiKey };
        clearSKeyBtn.Click += (_, _) => { clearSKey = true; searchKey.Text = string.Empty; clearSKeyBtn.IsVisible = false; };

        var searchCreds = new StackPanel
        {
            Spacing = 6,
            Children = { MutedLine("Base URL（可选）"), searchBase, MutedLine("API Key"), new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, Children = { searchKey, PlaceCol(clearSKeyBtn, 1) } } },
        };

        void SyncSearch()
        {
            var k = (searchSelect.SelectedItem as SelectOption)?.Value as string ?? "auto";
            countCard.IsVisible = k != "disabled";
            searchCreds.IsVisible = k is "tavily" or "brave" or "custom";
        }
        searchSelect.SelectionChanged += (_, _) => SyncSearch();
        SyncSearch();

        var fetchSelect = new TKCode.Arc.Select { Size = ControlSize.Small, HorizontalAlignment = HorizontalAlignment.Stretch };
        SelectOption? selF = null;
        foreach (var (k, l) in WebFetchProviderOptions)
        {
            var opt = new SelectOption { Value = k, Label = l };
            fetchSelect.Items.Add(opt);
            if (string.Equals(k, web.FetchProvider, StringComparison.OrdinalIgnoreCase)) selF = opt;
        }
        fetchSelect.SelectedItem = selF ?? fetchSelect.Items[0];

        var fetchBase = new ArcInput { Label = "Fetch Base URL", IsLabelVisible = false, Text = web.FetchBaseUrl ?? string.Empty, PlaceholderText = "留空使用默认端点", Size = ControlSize.Small, HorizontalAlignment = HorizontalAlignment.Stretch };
        var fetchKey = new ArcPasswordField { Label = "Fetch API Key", IsLabelVisible = false, PlaceholderText = web.HasFetchApiKey ? "已配置密钥（留空保持不变）" : "可选：输入 API Key", Size = ControlSize.Small, HorizontalAlignment = HorizontalAlignment.Stretch };
        var clearFKey = false;
        var clearFKeyBtn = new ArcButton { Variant = ButtonVariant.Ghost, Size = ControlSize.Small, Content = "清除密钥", IsVisible = web.HasFetchApiKey };
        clearFKeyBtn.Click += (_, _) => { clearFKey = true; fetchKey.Text = string.Empty; clearFKeyBtn.IsVisible = false; };
        var fetchCreds = new StackPanel
        {
            Spacing = 6,
            Children = { MutedLine("Base URL（可选）"), fetchBase, MutedLine("API Key（可选）"), new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, Children = { fetchKey, PlaceCol(clearFKeyBtn, 1) } } },
        };
        void SyncFetch() => fetchCreds.IsVisible = ((fetchSelect.SelectedItem as SelectOption)?.Value as string) is "jina" or "custom";
        fetchSelect.SelectionChanged += (_, _) => SyncFetch();
        SyncFetch();

        var searchBox = WrapCard(new StackPanel { Spacing = 10, Children = { new TextBlock { Text = "网页搜索提供方", FontSize = 13.5, FontWeight = FontWeight.SemiBold }, searchSelect, countCard, searchCreds } });
        var fetchBox = WrapCard(new StackPanel { Spacing = 10, Children = { new TextBlock { Text = "网页获取提供方", FontSize = 13.5, FontWeight = FontWeight.SemiBold }, fetchSelect, fetchCreds } });

        var saveBtn = new ArcButton { Variant = ButtonVariant.Primary, Size = ControlSize.Small, Content = "保存" };
        AutomationProperties.SetAutomationId(saveBtn, "PluginsBuiltInSaveButton");
        saveBtn.Click += (_, _) =>
        {
            int? parsedCount = null;
            var rawC = countInput.Text?.Trim();
            if (resetCount || string.IsNullOrEmpty(rawC)) resetCount = true;
            else if (!int.TryParse(rawC, out var c) || c < 1 || c > 50) { countErr.Text = "请填 1–50 的整数；留空表示使用默认值。"; countErr.IsVisible = true; return; }
            else parsedCount = c;

            var sProv = (searchSelect.SelectedItem as SelectOption)?.Value as string ?? "auto";
            var fProv = (fetchSelect.SelectedItem as SelectOption)?.Value as string ?? "http";
            var sb = searchBase.Text?.Trim();
            var fb = fetchBase.Text?.Trim();
            BuiltInPluginsUpdateRequested?.Invoke(new UpdateBuiltInPluginsConfigCommand
            {
                RequestId = string.Empty,
                WebSearch = new WebSearchPluginUpdate(
                    SearchProvider: sProv,
                    SearchCount: resetCount ? null : parsedCount,
                    ResetSearchCount: resetCount,
                    SearchBaseUrl: string.IsNullOrWhiteSpace(sb) ? null : sb,
                    ClearSearchBaseUrl: string.IsNullOrWhiteSpace(sb),
                    SearchApiKey: string.IsNullOrWhiteSpace(searchKey.Text) ? null : searchKey.Text.Trim(),
                    ClearSearchApiKey: clearSKey,
                    FetchProvider: fProv,
                    FetchBaseUrl: string.IsNullOrWhiteSpace(fb) ? null : fb,
                    ClearFetchBaseUrl: string.IsNullOrWhiteSpace(fb),
                    FetchApiKey: string.IsNullOrWhiteSpace(fetchKey.Text) ? null : fetchKey.Text.Trim(),
                    ClearFetchApiKey: clearFKey),
            });
        };

        _subPageHost.Children.Add(searchBox);
        _subPageHost.Children.Add(fetchBox);
        _subPageHost.Children.Add(BuildSaveFooter(saveBtn));
    }

    private void BuildAgentLoopDetail()
    {
        var loop = _builtInPluginsConfig.AgentLoop;
        AddDetailHeading("Agent 循环", "控制 Agent 派发工具调用的方式。");

        var (card, input, err, badge, resetBtn) = BuildNumericFieldCard(
            "并行工具调用数", "同一步内最多同时运行多少个可并行的调用",
            loop.MaxParallelToolCalls, loop.DefaultMaxParallelToolCalls, loop.MaxParallelOverridden, "PluginsAgentLoopMaxParallelInput");
        var reset = false;
        resetBtn.Click += (_, _) => { reset = true; input.Text = loop.DefaultMaxParallelToolCalls.ToString(); badge.IsVisible = false; resetBtn.IsVisible = false; err.IsVisible = false; };
        input.TextChanged += (_, _) => { reset = false; err.IsVisible = false; };

        var saveBtn = new ArcButton { Variant = ButtonVariant.Primary, Size = ControlSize.Small, Content = "保存" };
        AutomationProperties.SetAutomationId(saveBtn, "PluginsBuiltInSaveButton");
        saveBtn.Click += (_, _) =>
        {
            int? parsed = null;
            var raw = input.Text?.Trim();
            if (reset || string.IsNullOrEmpty(raw)) reset = true;
            else if (!int.TryParse(raw, out var v) || v < 1) { err.Text = "请填不小于 1 的整数；留空表示使用默认值。"; err.IsVisible = true; return; }
            else parsed = v;

            BuiltInPluginsUpdateRequested?.Invoke(new UpdateBuiltInPluginsConfigCommand
            {
                RequestId = string.Empty,
                AgentLoop = new AgentLoopPluginUpdate(reset ? null : parsed, reset),
            });
        };

        _subPageHost.Children.Add(card);
        _subPageHost.Children.Add(BuildSaveFooter(saveBtn));
    }

    private void BuildShellDetail()
    {
        var shell = _builtInPluginsConfig.Shell;
        AddDetailHeading("终端", "限制每条命令最多能跑多久、最多输出多少内容。");

        var (tCard, tInput, tErr, tBadge, tReset) = BuildNumericFieldCard(
            "命令超时（毫秒）", "单条命令允许运行多久，超时即终止",
            shell.TimeoutMs, shell.DefaultTimeoutMs, shell.TimeoutMsOverridden, "PluginsShellTimeoutInput");
        var (oCard, oInput, oErr, oBadge, oReset) = BuildNumericFieldCard(
            "单流输出上限（字节）", "超出部分会转存到临时文件，而不是被丢弃",
            shell.MaxOutputBytes, shell.DefaultMaxOutputBytes, shell.MaxOutputBytesOverridden, "PluginsShellMaxOutputInput");

        var resetT = false;
        var resetO = false;
        tReset.Click += (_, _) => { resetT = true; tInput.Text = shell.DefaultTimeoutMs.ToString(); tBadge.IsVisible = false; tReset.IsVisible = false; tErr.IsVisible = false; };
        oReset.Click += (_, _) => { resetO = true; oInput.Text = shell.DefaultMaxOutputBytes.ToString(); oBadge.IsVisible = false; oReset.IsVisible = false; oErr.IsVisible = false; };
        tInput.TextChanged += (_, _) => { resetT = false; tErr.IsVisible = false; };
        oInput.TextChanged += (_, _) => { resetO = false; oErr.IsVisible = false; };

        var saveBtn = new ArcButton { Variant = ButtonVariant.Primary, Size = ControlSize.Small, Content = "保存" };
        AutomationProperties.SetAutomationId(saveBtn, "PluginsBuiltInSaveButton");
        saveBtn.Click += (_, _) =>
        {
            var valid = true;
            int? pt = null;
            var rt = tInput.Text?.Trim();
            if (resetT || string.IsNullOrEmpty(rt)) resetT = true;
            else if (!int.TryParse(rt, out var t) || t < 1_000) { tErr.Text = "请填不小于 1000 的整数；留空表示使用默认值。"; tErr.IsVisible = true; valid = false; }
            else pt = t;

            int? po = null;
            var ro = oInput.Text?.Trim();
            if (resetO || string.IsNullOrEmpty(ro)) resetO = true;
            else if (!int.TryParse(ro, out var o) || o < 1_024) { oErr.Text = "请填不小于 1024 的整数；留空表示使用默认值。"; oErr.IsVisible = true; valid = false; }
            else po = o;

            if (!valid) return;
            BuiltInPluginsUpdateRequested?.Invoke(new UpdateBuiltInPluginsConfigCommand
            {
                RequestId = string.Empty,
                Shell = new ShellPluginUpdate(resetT ? null : pt, resetT, resetO ? null : po, resetO),
            });
        };

        _subPageHost.Children.Add(tCard);
        _subPageHost.Children.Add(oCard);
        _subPageHost.Children.Add(BuildSaveFooter(saveBtn));
    }

    private Control BuildSaveFooter(ArcButton saveBtn)
    {
        if (_builtInDetailFeedback.Parent is Panel old)
            old.Children.Remove(_builtInDetailFeedback);

        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { saveBtn, _builtInDetailFeedback },
        };
    }

    private static (Border Card, ArcInput Input, TextBlock Err, Border Badge, ArcButton Reset) BuildNumericFieldCard(
        string label, string hint, int effective, int defVal, bool overridden, string automationId)
    {
        var title = new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var badgeText = new TextBlock { Text = "已覆盖", FontSize = 11, FontWeight = FontWeight.Medium };
        DshTheme.Bind(badgeText, TextBlock.ForegroundProperty, () => DshTheme.Accent);
        var badge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = overridden,
            Child = badgeText,
        };
        DshTheme.Bind(badge, Border.BackgroundProperty, () => DshTheme.WithAlpha(DshTheme.Accent, 24));

        var resetBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = "恢复默认",
            Padding = new Thickness(6, 2),
            MinHeight = 0,
            IsVisible = overridden,
        };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(PlaceCol(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { title, badge } }, 0));
        header.Children.Add(PlaceCol(resetBtn, 1));

        var input = new ArcInput
        {
            Label = label,
            IsLabelVisible = false,
            Text = effective.ToString(),
            PlaceholderText = defVal.ToString(),
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(input, automationId);
        AutomationProperties.SetName(input, label);

        var err = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        DshTheme.Bind(err, TextBlock.ForegroundProperty, () => DshTheme.Danger);

        var card = WrapCard(new StackPanel
        {
            Spacing = 6,
            Children = { header, MutedLine($"{hint}（默认 {defVal}）"), input, err },
        });
        return (card, input, err, badge, resetBtn);
    }

    private IReadOnlyList<(string Route, string Label)> CollectConfiguredRoutes()
    {
        var routes = new List<(string Route, string Label)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in _savedProfiles)
        {
            if (string.IsNullOrWhiteSpace(profile.ProviderId)) continue;
            var models = new List<(string Id, string Display)>();
            if (profile.CustomModels is { Count: > 0 })
            {
                foreach (var m in profile.CustomModels)
                    if (!string.IsNullOrWhiteSpace(m.Id))
                        models.Add((m.Id.Trim(), string.IsNullOrWhiteSpace(m.DisplayName) ? m.Id.Trim() : m.DisplayName.Trim()));
            }
            if (!string.IsNullOrWhiteSpace(profile.DefaultModel))
            {
                var def = profile.DefaultModel.Trim();
                if (!models.Any(x => string.Equals(x.Id, def, StringComparison.OrdinalIgnoreCase)))
                    models.Insert(0, (def, def));
            }
            var builtIn = _builtInProviders.FirstOrDefault(p =>
                string.Equals(p.ProviderId, profile.ProviderId, StringComparison.OrdinalIgnoreCase));
            if (models.Count == 0 && builtIn?.DefaultModels is { Count: > 0 })
            {
                foreach (var m in builtIn.DefaultModels.Take(12))
                    models.Add((m.Id, string.IsNullOrWhiteSpace(m.DisplayName) ? m.Id : m.DisplayName));
            }
            foreach (var (id, display) in models)
            {
                var route = $"{profile.ProviderId}/{id}";
                if (seen.Add(route))
                    routes.Add((route, $"{profile.DisplayName} / {display}"));
            }
        }
        return routes;
    }

    // ── 市场、已安装清单与诊断渲染 ─────────────────────────────

    private void TriggerDirectNuGetInstall()
    {
        var id = _packageIdInput.Text?.Trim() ?? string.Empty;
        if (!NuGetPluginInstaller.IsValidPackageId(id))
        {
            _packageIdInput.IsInvalid = true;
            _packageIdInput.ErrorMessage = "包 ID 仅允许字母、数字、点、下划线与连字符。";
            return;
        }

        _packageIdInput.IsInvalid = false;
        _packageIdInput.ErrorMessage = null;
        var version = string.IsNullOrWhiteSpace(_packageVersionInput.Text)
            ? null
            : _packageVersionInput.Text.Trim();
        NuGetPackageInstallRequested?.Invoke(id, version);
    }

    private void ApplyFilterLocally(PluginFilterKind filter)
    {
        CurrentFilter = filter;
        if (_snapshot is not null)
        {
            var filtered = _snapshot.AllItems
                .Where(i => filter switch
                {
                    PluginFilterKind.BuiltIn => i.Origin == SlotOccupantOrigin.BuiltIn,
                    PluginFilterKind.Installed => i.Origin == SlotOccupantOrigin.Installed,
                    _ => true,
                })
                .ToArray();
            _snapshot = _snapshot with { Filter = filter, FilteredItems = filtered };
            RenderFilteredList(filtered);
        }
        FilterChanged?.Invoke(filter);
    }

    private void RenderMarketplaceResults()
    {
        _marketResultsHost.Children.Clear();
        if (_marketplaceItems.Count == 0)
        {
            _marketResultsHost.Children.Add(new ArcEmptyState
            {
                Title = _lastSearchResult is null ? "浏览第三方插件市场" : "未找到匹配的插件",
                Description = _lastSearchResult is null
                    ? "点击上方「搜索」检索默认 NuGet 源，或切换自定义 JSON / 本地目录源。"
                    : "可尝试更换关键词，或点击右上角「添加插件」直接按包 ID / 本地 .nupkg 安装。",
                Margin = new Thickness(0, 8),
            });
            return;
        }

        foreach (var item in _marketplaceItems)
        {
            var entry = item.Entry;
            var (badgeText, badgeTone) = item.InstallState switch
            {
                MarketplaceInstallState.Installed => ("已安装", BadgeTone.Success),
                MarketplaceInstallState.UpdateAvailable => ("可更新", BadgeTone.Info),
                MarketplaceInstallState.Installing => ("安装中…", BadgeTone.Warning),
                _ => ("未安装", BadgeTone.Neutral),
            };

            var trailing = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
            };
            trailing.Children.Add(new ArcBadge { Content = badgeText, Tone = badgeTone });

            var capturedEntry = entry;
            if (item.InstallState == MarketplaceInstallState.Installing)
            {
                trailing.Children.Add(new ArcButton
                {
                    Content = "安装中…",
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    IsEnabled = false,
                });
            }
            else if (item.InstallState == MarketplaceInstallState.Installed)
            {
                var uninstallBtn = new ArcButton
                {
                    Content = "卸载包",
                    Variant = ButtonVariant.Danger,
                    Size = ControlSize.Small,
                };
                uninstallBtn.Click += (_, _) => UninstallPackageRequested?.Invoke(capturedEntry.PackageId);
                trailing.Children.Add(uninstallBtn);
            }
            else
            {
                var actionBtn = new ArcButton
                {
                    Content = item.InstallState == MarketplaceInstallState.UpdateAvailable ? "更新" : "安装",
                    Variant = ButtonVariant.Primary,
                    Size = ControlSize.Small,
                };
                actionBtn.Click += (_, _) => MarketplaceInstallRequested?.Invoke(capturedEntry);
                trailing.Children.Add(actionBtn);
            }

            var versionPart = item.InstalledVersion is { Length: > 0 } iv && item.InstallState == MarketplaceInstallState.UpdateAvailable
                ? $"已装 v{iv} → 最新 v{entry.Version}"
                : $"v{entry.Version}";
            var summary = string.IsNullOrWhiteSpace(entry.Description)
                ? $"{entry.PackageId} · {versionPart}"
                : $"{entry.Description}（{entry.PackageId} · {versionPart}）";

            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(PlaceCol(new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = entry.Title, FontSize = 14, FontWeight = FontWeight.Medium },
                    MutedLine(summary),
                },
            }, 0));
            row.Children.Add(PlaceCol(trailing, 1));
            _marketResultsHost.Children.Add(WrapCard(row));
        }
    }

    private void RenderFilteredList(IReadOnlyList<PluginRowItem> items)
    {
        _filteredList.Children.Clear();
        _nativeInstalledHost.Children.Clear();

        // 桌面端自带的侧栏/对话区/插件页/设置页/右栏是应用本身而非插件，绝不展示在插件页；
        // 这里仅展示用户真实安装的第三方原生扩展。
        var installedNative = (_snapshot?.AllItems ?? items)
            .Where(i => i.Origin == SlotOccupantOrigin.Installed)
            .ToArray();
        _nativeInstalledHost.IsVisible = installedNative.Length > 0;
        foreach (var item in installedNative)
            _nativeInstalledHost.Children.Add(BuildNativePluginRowCard(item));
    }

    private Border BuildNativePluginRowCard(PluginRowItem item)
    {
        var iconBox = BuildPluginArtworkBox(
            item.Origin == SlotOccupantOrigin.Installed ? LucideIconKind.Puzzle : LucideIconKind.Layers,
            isPrimary: false);

        var originBadge = new ArcBadge
        {
            Content = item.Origin == SlotOccupantOrigin.Installed ? "原生扩展" : "桌面内置",
            Tone = item.Origin == SlotOccupantOrigin.Installed ? BadgeTone.Info : BadgeTone.Neutral,
        };

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = item.Name, FontSize = 13.5, FontWeight = FontWeight.Medium },
                originBadge,
            },
        };

            var desc = $"{item.Id} → {item.SlotSummary}"
                + (string.IsNullOrWhiteSpace(item.SourceLabel) ? string.Empty : $" · {item.SourceLabel}");

            Control? trailing = null;
            if (item.CanUnload)
            {
                var capturedId = item.Id;
                var unloadBtn = new ArcButton
                {
                    Content = "卸载",
                    Variant = ButtonVariant.Danger,
                    Size = ControlSize.Small,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                unloadBtn.Click += (_, _) => UnloadRequested?.Invoke(capturedId);
                trailing = unloadBtn;
            }

            var chevron = new LucideIcon { Kind = LucideIconKind.ChevronRight, Size = 15, VerticalAlignment = VerticalAlignment.Center };
            DshTheme.Bind(chevron, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);
            var rightBox = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (trailing is not null) rightBox.Children.Add(trailing);
            rightBox.Children.Add(chevron);

            var infoStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { titleRow, MutedLine(desc) } };
            var leftGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(iconBox, 0);
            Grid.SetColumn(infoStack, 1);
            leftGrid.Children.Add(iconBox);
            leftGrid.Children.Add(infoStack);

            var openId = item.Id;
            var openBtn = new Avalonia.Controls.Button
            {
                Theme = DshPopupSurface.MenuItemTheme,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = new Cursor(StandardCursorType.Hand),
                Content = leftGrid,
            };
            AutomationProperties.SetAutomationId(openBtn, $"NativePluginCard_{item.Id}");
            AutomationProperties.SetName(openBtn, $"查看 {item.Name} 详情");
            openBtn.Click += (_, _) => OpenInstalledNativePluginDetail(openId);

            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(openBtn, 0);
            Grid.SetColumn(rightBox, 1);
            row.Children.Add(openBtn);
            row.Children.Add(rightBox);

            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 8),
                Background = Brushes.Transparent,
                Child = row,
            };
            card.PointerEntered += (_, _) => card.Background = DshTheme.Brush(DshTheme.InteractiveHover);
            card.PointerExited += (_, _) => card.Background = Brushes.Transparent;
            return card;
    }

    private void RenderDiagnostics(IReadOnlyList<ExtensionLoadResult> diagnostics)
    {
        _diagnosticsList.Children.Clear();
        if (diagnostics.Count == 0)
        {
            _diagnosticsList.Children.Add(MutedLine("本次扫描无第三方插件记录。"));
            return;
        }

        foreach (var d in diagnostics)
        {
            var isIssue = d.Status is ExtensionLoadStatus.Failed
                or ExtensionLoadStatus.Rejected
                or ExtensionLoadStatus.Ambiguous;
            var outcomeLabel = d.Status switch
            {
                ExtensionLoadStatus.Loaded => "已加载",
                ExtensionLoadStatus.Rejected => "已拒绝",
                ExtensionLoadStatus.Ambiguous => "冲突",
                ExtensionLoadStatus.Failed => "加载失败",
                _ => d.Status.ToString(),
            };
            var fileName = System.IO.Path.GetFileName(d.AssemblyFile);
            var detail = !string.IsNullOrWhiteSpace(d.Reason)
                ? d.Reason
                : (!string.IsNullOrWhiteSpace(d.DisplayName) ? $"{d.DisplayName}（{d.ExtensionId}）" : d.ExtensionId ?? "已加载");

            var badge = new ArcBadge
            {
                Content = outcomeLabel,
                Tone = isIssue ? BadgeTone.Danger : BadgeTone.Success,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var text = new TextBlock
            {
                Text = $"{fileName} — {detail}",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(text, TextBlock.ForegroundProperty, () =>
                isIssue ? DshTheme.Danger : DshTheme.LabelSecondary);

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { badge, text },
            };
            _diagnosticsList.Children.Add(row);
        }
    }

    // ── DSH 插件索引市场与组合包渲染 ────────────────────────────

    public void ApplyDshMarketIndexes(IReadOnlyList<DshMarketIndexSummary> indexes, string? error = null)
    {
        _dshIndexes.Clear();
        _dshIndexes.AddRange(indexes);

        if (!string.IsNullOrWhiteSpace(error))
        {
            _dshMarketAlert.Tone = AlertTone.Warning;
            _dshMarketAlert.Title = "索引源配置错误";
            _dshMarketAlert.Content = error;
            _dshMarketAlert.IsOpen = true;
        }
        else
        {
            _dshMarketAlert.IsOpen = false;
        }

        if (_dshIndexes.Count == 0)
        {
            _activeDshIndexUrl = null;
            _dshMarketStatusText.Text = "尚未添加 DSH 插件索引源。输入 index.json 或 Git 索引 URL 即可浏览。";
            ClearDshMarketResults();
            _dshCategoryChipsHost.Children.Clear();
            _dshSortChipsHost.Children.Clear();
        }
        else if (_activeDshIndexUrl is null || !_dshIndexes.Any(i => string.Equals(i.Url, _activeDshIndexUrl, StringComparison.Ordinal)))
        {
            _activeDshIndexUrl = _dshIndexes[0].Url;
        }

        RenderDshIndexChips();
    }

    public void ApplyDshMarketSearchResult(DshMarketSearchResultEvent result)
    {
        _lastDshSearch = result;
        _activeDshIndexUrl = result.IndexUrl;

        if (!string.IsNullOrWhiteSpace(result.Error))
        {
            _dshMarketAlert.Tone = AlertTone.Warning;
            _dshMarketAlert.Title = "读取 DSH 插件索引失败";
            _dshMarketAlert.Content = result.Error;
            _dshMarketAlert.IsOpen = true;
            _dshMarketStatusText.Text = $"索引：{result.IndexUrl} · 加载失败";
            ClearDshMarketResults();
            return;
        }

        _dshMarketAlert.IsOpen = false;
        var title = string.IsNullOrWhiteSpace(result.IndexTitle) ? result.IndexUrl : result.IndexTitle;
        _dshMarketStatusText.Text = $"{title} · 共匹配 {result.Total} 个 DSH 插件（展示 {result.Plugins.Count} 个）";

        RenderDshCategoryAndSortChips(result);
        RenderDshMarketResults(result);
    }

    public void ApplyDshMarketDetail(DshMarketDetailEvent detail)
    {
        _dshDetailBody.Children.Clear();
        var closeBtn = new ArcButton
        {
            Content = "关闭详情",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
        };
        closeBtn.Click += (_, _) => _dshDetailCard.IsVisible = false;

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var titleText = new TextBlock
        {
            Text = $"{detail.Name} @ {detail.Version}",
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(titleText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        header.Children.Add(PlaceCol(titleText, 0));
        header.Children.Add(PlaceCol(closeBtn, 1));
        _dshDetailBody.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(detail.Error))
        {
            _dshDetailBody.Children.Add(MutedLine($"读取详情失败：{detail.Error}"));
        }
        else if (detail.Status == "ok" && !string.IsNullOrWhiteSpace(detail.Markdown))
        {
            var docView = DshDetailDocumentView.Build(detail.Markdown, packageDir: null, onImageClick: OpenImageLightbox);
            docView.Margin = new Thickness(0, 8, 14, 8);
            var docScroll = new ScrollArea
            {
                Content = docView,
                Orientation = ScrollAreaOrientation.Vertical,
                OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
                FadeLength = 0,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                MaxHeight = 420,
            };
            _dshDetailBody.Children.Add(docScroll);
        }
        else
        {
            _dshDetailBody.Children.Add(MutedLine("该版本未提供 README 或 meta.detail 详细介绍文档。"));
        }

        // 若当前搜索结果里有该插件，列出其全部版本供按版本安装
        var plugin = _lastDshSearch?.Plugins.FirstOrDefault(p => string.Equals(p.Name, detail.Name, StringComparison.Ordinal));
        if (plugin is { Versions.Count: > 0 })
        {
            var verTitle = new TextBlock { Text = "可用版本", FontSize = 13, FontWeight = FontWeight.SemiBold };
            DshTheme.Bind(verTitle, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
            _dshDetailBody.Children.Add(verTitle);

            foreach (var v in plugin.Versions.Take(10))
            {
                var vRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
                var vDesc = $"{v.Version} · {v.Source.Type}" + (v.Compatible ? " · 兼容" : $" · {v.CompatibilityReason ?? "不兼容"}");
                vRow.Children.Add(PlaceCol(Body(vDesc), 0));
                if (v.Compatible)
                {
                    var capturedPlugin = plugin;
                    var capturedVer = v;
                    var pickBtn = new ArcButton
                    {
                        Content = $"安装 {v.Version}",
                        Variant = ButtonVariant.Secondary,
                        Size = ControlSize.Small,
                    };
                    pickBtn.Click += (_, _) => OpenDshInstallConfirmation(capturedPlugin, capturedVer);
                    vRow.Children.Add(PlaceCol(pickBtn, 1));
                }
                _dshDetailBody.Children.Add(vRow);
            }
        }

        _dshDetailCard.IsVisible = true;
    }

    public void ApplyDshBundles(
        IReadOnlyList<DshBundleInfo> bundles,
        DshEnvironmentStatus? env,
        string? error = null)
    {
        _dshBundles = bundles;
        _dshEnvironment = env;
        if (env is not null)
        {
            var nodePart = env.NodeAvailable ? $"Node {env.NodeVersion}" : "Node 未安装";
            var pnpmPart = env.PnpmAvailable ? $"pnpm {env.PnpmVersion}" : "pnpm 未安装";
            var sidecarPart = env.SidecarState switch
            {
                "running" => "Sidecar 运行中",
                "starting" => "Sidecar 启动中",
                "error" => $"Sidecar 异常（{env.SidecarError}）",
                _ => "Sidecar 待机",
            };
            _dshEnvText.Text = $"环境：{nodePart} · {pnpmPart} · {sidecarPart} · Profile：{env.ProfileDirectory}";
        }
        if (!string.IsNullOrWhiteSpace(error))
            _dshEnvText.Text += $" · 错误：{error}";

        RenderDshBundles();
        EnsureAllNpmBundleVersionChecks(force: false);
        UpdateToolbarUpdatesNote();
        if (_activeInstalledDshBundleName is not null)
        {
            var exists = _dshBundles.Any(b => string.Equals(b.Name, _activeInstalledDshBundleName, StringComparison.Ordinal));
            if (exists)
                RenderInstalledDshBundleDetailPage(_activeInstalledDshBundleName);
            else
                OpenInstalledDshBundleDetail(null);
        }
    }

    public void ApplyDshBundleInspection(DshBundleInspection inspection)
    {
        _dshDirectInspectButton.IsEnabled = true;
        _dshDirectInspectButton.Content = "安装";
        _pendingConfirmPlugin = null;
        _pendingConfirmVersion = null;
        _pendingDirectInspection = inspection;
        _addModalFormPanel.IsVisible = false;
        _addModalWizardPanel.IsVisible = true;
        _addPluginModalOverlay.IsVisible = true;
        _playAddPluginModalEntrance?.Invoke();

        // 用户已在弹窗中明确点击「安装」：预检无阻塞问题时直接进入真实安装，无需再点第二次确认按钮
        if (string.IsNullOrWhiteSpace(inspection.Problem))
        {
            StartDirectDshInstall(
                title: $"正在安装 {inspection.Name ?? inspection.Spec}" + (inspection.Version is { Length: > 0 } v ? $" v{v}" : string.Empty),
                sourceDesc: $"形态：{inspection.SpecKind} · Spec：{inspection.Spec}"
                            + (inspection.Registry is { Length: > 0 } r ? $" · 安装源：{r}" : string.Empty),
                spec: inspection.Spec,
                registry: inspection.Registry,
                expectedName: inspection.Name,
                expectedVersion: inspection.Version);
            return;
        }

        // 预检发现问题（如已安装 / 非 dsh.bundle / 版本不兼容）：停留在向导页展示原因与唯一「返回修改」按钮
        _addModalWizardBackBtn.IsVisible = true;
        _dshInstallConfirmBody.Children.Clear();
        _dshInstallLogText.IsVisible = false;

        var head = new TextBlock { Text = $"无法安装 {inspection.Name ?? inspection.Spec}", FontSize = 14, FontWeight = FontWeight.SemiBold };
        DshTheme.Bind(head, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        _dshInstallConfirmBody.Children.Add(head);

        var errText = new TextBlock
        {
            Text = $"检查未通过（{inspection.Problem}）：{inspection.Diagnostic}",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(errText, TextBlock.ForegroundProperty, () => DshTheme.Danger);
        _dshInstallConfirmBody.Children.Add(errText);

        var backBtn = new ArcButton
        {
            Content = "返回修改",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        backBtn.Click += (_, _) => ReturnToAddPluginForm();
        _dshInstallConfirmBody.Children.Add(backBtn);
        _dshInstallConfirmCard.IsVisible = true;
    }

    private void StartDirectDshInstall(
        string title,
        string sourceDesc,
        string spec,
        string? registry,
        string? expectedName,
        string? expectedVersion)
    {
        var reqId = Guid.NewGuid().ToString("N");
        _activeDshInstallRequestId = reqId;
        _addModalFormPanel.IsVisible = false;
        _addModalWizardPanel.IsVisible = true;
        _addModalWizardBackBtn.IsVisible = false;

        _dshInstallConfirmBody.Children.Clear();
        var head = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeight.SemiBold };
        DshTheme.Bind(head, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        _dshInstallConfirmBody.Children.Add(head);
        _dshInstallConfirmBody.Children.Add(MutedLine(sourceDesc));

        var cancelBtn = new ArcButton
        {
            Content = "取消安装",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetAutomationId(cancelBtn, "DshCancelInstallButton");
        cancelBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_activeDshInstallRequestId))
                DshBundleInstallCancelRequested?.Invoke(_activeDshInstallRequestId);
        };
        _dshInstallConfirmBody.Children.Add(cancelBtn);

        _dshInstallLogText.Text = "正在启动安装…";
        _dshInstallLogText.IsVisible = true;
        _dshInstallConfirmCard.IsVisible = true;

        DshBundleInstallRequested?.Invoke(new InstallDshBundleCommand
        {
            RequestId = reqId,
            Spec = spec,
            Registry = registry,
            Enabled = true,
            ExpectedName = expectedName,
            ExpectedVersion = expectedVersion,
        });
    }

    public void ApplyDshInstallProgress(DshInstallProgressEvent progress)
    {
        if (_activeUpdateState is { RequestId: var updateReqId }
            && string.Equals(progress.TargetRequestId, updateReqId, StringComparison.Ordinal))
        {
            var mappedStep = progress.Stage switch
            {
                "checking" => "checking",
                "removing" => "removing",
                "installing" or "applying" => "installing",
                "restoring" => "restoring",
                _ => null,
            };
            if (mappedStep is not null && !_activeUpdateState.Steps.Contains(mappedStep, StringComparer.Ordinal))
                _activeUpdateState.Steps.Add(mappedStep);
            if (!string.IsNullOrWhiteSpace(progress.LogChunk))
            {
                _activeUpdateState.Output = string.IsNullOrEmpty(_activeUpdateState.Output)
                    ? progress.LogChunk!
                    : _activeUpdateState.Output + "\n" + progress.LogChunk;
                if (_activeUpdateState.Output.Length > 6000)
                    _activeUpdateState.Output = _activeUpdateState.Output[^6000..];
            }
            RenderUpdateDialog();
            return;
        }

        if (!string.IsNullOrWhiteSpace(_activeDshInstallRequestId)
            && !string.Equals(progress.TargetRequestId, _activeDshInstallRequestId, StringComparison.Ordinal))
            return;

        _dshInstallLogText.IsVisible = true;
        if (!string.IsNullOrWhiteSpace(progress.LogChunk))
        {
            var prev = _dshInstallLogText.Text ?? string.Empty;
            var next = string.IsNullOrEmpty(prev) ? progress.LogChunk : prev + "\n" + progress.LogChunk;
            if (next.Length > 4000) next = next[^4000..];
            _dshInstallLogText.Text = next;
        }
    }

    public void ApplyDshBundleChanged(DshBundleChangedEvent changed)
    {
        if (string.Equals(changed.RequestId, _activeDshInstallRequestId, StringComparison.Ordinal))
            _activeDshInstallRequestId = null;

        var isActiveUpdate = _activeUpdateState is { RequestId: var updateReqId }
            && !string.IsNullOrWhiteSpace(updateReqId)
            && string.Equals(changed.RequestId, updateReqId, StringComparison.Ordinal);

        if (isActiveUpdate && _activeUpdateState is not null)
        {
            _activeUpdateState.Phase = "done";
            _activeUpdateState.Result = changed;
            if (!string.IsNullOrWhiteSpace(changed.Output) && string.IsNullOrWhiteSpace(_activeUpdateState.Output))
                _activeUpdateState.Output = changed.Output!;
            if (changed.Application == "applied")
            {
                _bundleVersionChecks.Remove(_activeUpdateState.PackageName);
                _bundleVersionChecking.Remove(_activeUpdateState.PackageName);
            }
        }
        else if (changed.Stage == "remove" && !string.IsNullOrWhiteSpace(changed.BundleName))
        {
            _bundleVersionChecks.Remove(changed.BundleName!);
            _bundleVersionChecking.Remove(changed.BundleName!);
        }

        if (changed.Bundles is not null)
            ApplyDshBundles(changed.Bundles, changed.Environment ?? _dshEnvironment);

        if (isActiveUpdate)
        {
            RenderUpdateDialog();
            UpdateToolbarUpdatesNote();
            return;
        }

        if (changed.Application == "applied")
        {
            var msgTitle = changed.Stage switch
            {
                "install" => $"已安装 {changed.BundleName ?? changed.Target}",
                "remove" => $"已卸载 {changed.BundleName ?? changed.Target}",
                _ => $"已更新 {changed.BundleName ?? changed.Target}",
            };
            var msgBody = changed.Version is { Length: > 0 } v
                ? $"版本 {v} 已生效。"
                : "组合包状态已更新。";
            _dshMarketAlert.Tone = AlertTone.Success;
            _dshMarketAlert.Title = msgTitle;
            _dshMarketAlert.Content = msgBody;
            _dshMarketAlert.IsOpen = true;

            if (changed.Stage == "install")
            {
                _dshDirectSpecInput.Text = string.Empty;
                if (_addPluginModalOverlay.IsVisible)
                {
                    _addModalFormPanel.IsVisible = false;
                    _addModalWizardPanel.IsVisible = true;
                    _addModalWizardBackBtn.IsVisible = false;
                    _dshInstallConfirmBody.Children.Clear();
                    var doneHead = new TextBlock { Text = msgTitle, FontSize = 14, FontWeight = FontWeight.SemiBold };
                    DshTheme.Bind(doneHead, TextBlock.ForegroundProperty, () => DshTheme.Success);
                    _dshInstallConfirmBody.Children.Add(doneHead);
                    _dshInstallConfirmBody.Children.Add(MutedLine(msgBody));
                    var doneBtn = new ArcButton
                    {
                        Content = "完成",
                        Variant = ButtonVariant.Primary,
                        Size = ControlSize.Small,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                    };
                    AutomationProperties.SetAutomationId(doneBtn, "AddPluginWizardDoneButton");
                    doneBtn.Click += (_, _) => CloseAddPluginModal();
                    _dshInstallConfirmBody.Children.Add(doneBtn);
                    _dshInstallConfirmCard.IsVisible = true;
                }
            }
            else
            {
                _dshInstallConfirmCard.IsVisible = false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(changed.Error))
        {
            var errTitle = changed.Application == "cancelled" ? "已取消安装" : $"操作失败（{changed.ErrorCode ?? "error"}）";
            _dshMarketAlert.Tone = changed.Application == "cancelled" ? AlertTone.Info : AlertTone.Danger;
            _dshMarketAlert.Title = errTitle;
            _dshMarketAlert.Content = changed.Error;
            _dshMarketAlert.IsOpen = true;

            if (_addPluginModalOverlay.IsVisible && _addModalWizardPanel.IsVisible)
            {
                _addModalWizardBackBtn.IsVisible = true;
                _dshInstallConfirmBody.Children.Clear();
                var errHead = new TextBlock { Text = errTitle, FontSize = 14, FontWeight = FontWeight.SemiBold };
                DshTheme.Bind(errHead, TextBlock.ForegroundProperty, () =>
                    changed.Application == "cancelled" ? DshTheme.LabelPrimary : DshTheme.Danger);
                _dshInstallConfirmBody.Children.Add(errHead);
                _dshInstallConfirmBody.Children.Add(MutedLine(changed.Error));
                var backBtn = new ArcButton
                {
                    Content = "返回修改",
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
                backBtn.Click += (_, _) => ReturnToAddPluginForm();
                _dshInstallConfirmBody.Children.Add(backBtn);
                _dshInstallConfirmCard.IsVisible = true;
            }
            else
            {
                _addPluginModalAlert.Tone = changed.Application == "cancelled" ? AlertTone.Info : AlertTone.Danger;
                _addPluginModalAlert.Title = errTitle;
                _addPluginModalAlert.Content = changed.Error;
                _addPluginModalAlert.IsOpen = true;
            }
        }
    }

    private void TriggerDshMarketSearch(bool refresh)
    {
        if (string.IsNullOrWhiteSpace(_activeDshIndexUrl)) return;
        DshMarketSearchRequested?.Invoke(new SearchDshMarketCommand
        {
            RequestId = Guid.NewGuid().ToString("N"),
            IndexUrl = _activeDshIndexUrl,
            Text = _dshMarketSearchInput.Text?.Trim(),
            Category = _activeDshCategory,
            Sort = _activeDshSort,
            Refresh = refresh,
            Language = "zh",
        });
    }

    private void RenderDshIndexChips()
    {
        _dshIndexChipsHost.Children.Clear();
        foreach (var idx in _dshIndexes)
        {
            var isSelected = string.Equals(idx.Url, _activeDshIndexUrl, StringComparison.Ordinal);
            var label = !string.IsNullOrWhiteSpace(idx.Title) ? idx.Title : idx.Url;
            if (!string.IsNullOrWhiteSpace(idx.Error)) label += " (错误)";

            var selectBtn = new ArcButton
            {
                Content = label,
                Variant = isSelected ? ButtonVariant.Primary : ButtonVariant.Secondary,
                Size = ControlSize.Small,
            };
            var capturedUrl = idx.Url;
            selectBtn.Click += (_, _) =>
            {
                _activeDshIndexUrl = capturedUrl;
                _activeDshCategory = null;
                RenderDshIndexChips();
                TriggerDshMarketSearch(refresh: false);
            };

            var removeBtn = new ArcButton
            {
                Content = "×",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Width = 24,
                MinWidth = 0,
                Padding = new Thickness(0),
            };
            AutomationProperties.SetName(removeBtn, $"移除索引源 {capturedUrl}");
            removeBtn.Click += (_, _) =>
            {
                var remaining = _dshIndexes
                    .Where(i => !string.Equals(i.Url, capturedUrl, StringComparison.Ordinal))
                    .Select(i => i.Url)
                    .ToArray();
                DshMarketIndexesChanged?.Invoke(remaining);
            };

            _dshIndexChipsHost.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                Children = { selectBtn, removeBtn },
            });
        }
    }

    private void RenderDshCategoryAndSortChips(DshMarketSearchResultEvent result)
    {
        _dshCategoryChipsHost.Children.Clear();
        if (result.Categories.Count > 0)
        {
            var allBtn = new ArcButton
            {
                Content = "全部分类",
                Variant = _activeDshCategory is null ? ButtonVariant.Primary : ButtonVariant.Ghost,
                Size = ControlSize.Small,
            };
            allBtn.Click += (_, _) => { _activeDshCategory = null; TriggerDshMarketSearch(refresh: false); };
            _dshCategoryChipsHost.Children.Add(allBtn);

            foreach (var cat in result.Categories)
            {
                var captured = cat.Id;
                var btn = new ArcButton
                {
                    Content = cat.Title,
                    Variant = string.Equals(_activeDshCategory, captured, StringComparison.Ordinal) ? ButtonVariant.Primary : ButtonVariant.Ghost,
                    Size = ControlSize.Small,
                };
                btn.Click += (_, _) => { _activeDshCategory = captured; TriggerDshMarketSearch(refresh: false); };
                _dshCategoryChipsHost.Children.Add(btn);
            }
        }

        _dshSortChipsHost.Children.Clear();
        var sortOptions = new List<(string Id, string Label)> { ("index", "默认排序"), ("published", "最新发布") };
        foreach (var sk in result.SortKeys) sortOptions.Add((sk.Id, sk.Title));
        foreach (var (id, lbl) in sortOptions)
        {
            var captured = id;
            var btn = new ArcButton
            {
                Content = lbl,
                Variant = string.Equals(_activeDshSort, captured, StringComparison.Ordinal) ? ButtonVariant.Secondary : ButtonVariant.Ghost,
                Size = ControlSize.Small,
            };
            btn.Click += (_, _) => { _activeDshSort = captured; TriggerDshMarketSearch(refresh: false); };
            _dshSortChipsHost.Children.Add(btn);
        }
    }

    private void ClearDshMarketResults()
    {
        _dshMarketResultsList.ItemsSource = Array.Empty<DshMarketPluginInfo>();
        _dshMarketResultsList.IsVisible = false;
        _dshMarketEmptyHost.Content = null;
        _dshMarketEmptyHost.IsVisible = false;
    }

    private void RenderDshMarketResults(DshMarketSearchResultEvent result)
    {
        if (result.Plugins.Count == 0)
        {
            _dshMarketResultsList.ItemsSource = Array.Empty<DshMarketPluginInfo>();
            _dshMarketResultsList.IsVisible = false;
            _dshMarketEmptyHost.Content = new EmptyState
            {
                Title = "没有匹配的 DSH 插件",
                Description = "可调整关键词、切换分类或刷新索引。",
                Size = ControlSize.Small,
            };
            _dshMarketEmptyHost.IsVisible = true;
            return;
        }

        _dshMarketEmptyHost.Content = null;
        _dshMarketEmptyHost.IsVisible = false;
        _dshMarketResultsList.ItemsSource = result.Plugins;
        _dshMarketResultsList.IsVisible = true;
    }

    private Control BuildDshMarketPluginCard(DshMarketPluginInfo plugin)
    {
        var defaultVer = plugin.Versions.FirstOrDefault(v => string.Equals(v.Version, plugin.DefaultVersion, StringComparison.Ordinal))
                         ?? plugin.Versions.FirstOrDefault();

        var (badgeText, badgeTone) = plugin.InstallationStatus switch
        {
            "installed" => ("已安装", BadgeTone.Success),
            "update-available" => ("有新版本", BadgeTone.Info),
            "provided" => ("随附提供", BadgeTone.Neutral),
            _ => defaultVer is { Compatible: true } ? ("可安装", BadgeTone.Neutral) : ("不兼容", BadgeTone.Warning),
        };

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = plugin.Title,
                    FontSize = 14,
                    FontWeight = FontWeight.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                new ArcBadge { Content = badgeText, Tone = badgeTone, VerticalAlignment = VerticalAlignment.Center },
            },
        };
        if (defaultVer is not null)
        {
            titleRow.Children.Add(MutedLine($"v{defaultVer.Version}"));
        }

        var metaLine = string.Join(" · ", new[]
        {
            plugin.Name,
            plugin.Author is { Length: > 0 } a ? $"作者：{a}" : null,
            defaultVer is not null ? $"来源：{defaultVer.Source.Type}" : null,
        }.Where(x => x is not null));

        var infoStack = new StackPanel
        {
            Spacing = 4,
            Children = { titleRow, MutedLine(metaLine) },
        };
        if (!string.IsNullOrWhiteSpace(plugin.Description))
        {
            var descText = Body(plugin.Description);
            descText.MaxLines = 2;
            descText.TextTrimming = TextTrimming.CharacterEllipsis;
            infoStack.Children.Add(descText);
        }

        var detailBtn = new ArcButton
        {
            Content = "详情",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
        };
        var capturedPlugin = plugin;
        var capturedVer = defaultVer;
        detailBtn.Click += (_, _) =>
        {
            if (_activeDshIndexUrl is null || capturedVer is null) return;
            DshMarketDetailRequested?.Invoke(new ReadDshMarketDetailCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                IndexUrl = _activeDshIndexUrl,
                Name = capturedPlugin.Name,
                Version = capturedVer.Version,
                Language = "zh",
            });
        };

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Children = { detailBtn },
        };

        if (capturedVer is { Compatible: true } && plugin.InstallationStatus is "not-installed" or "update-available" or "different-version")
        {
            var installBtn = new ArcButton
            {
                Content = plugin.InstallationStatus == "update-available" ? "更新 DSH 插件" : "安装 DSH 插件",
                Variant = ButtonVariant.Primary,
                Size = ControlSize.Small,
            };
            AutomationProperties.SetAutomationId(installBtn, $"DshMarketInstallButton_{plugin.Name}");
            installBtn.Click += (_, _) => OpenDshInstallConfirmation(capturedPlugin, capturedVer);
            actions.Children.Add(installBtn);
        }

        Grid.SetRow(infoStack, 0);
        Grid.SetRow(actions, 1);
        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            RowSpacing = 6,
            Children =
            {
                infoStack,
                actions,
            },
        };

        var card = WrapCard(grid);
        card.VerticalAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAutomationId(card, $"DshMarketCard_{plugin.Name}");
        return card;
    }

    private void OpenDshInstallConfirmation(DshMarketPluginInfo plugin, DshMarketVersionInfo version)
    {
        _pendingConfirmPlugin = plugin;
        _pendingConfirmVersion = version;
        _pendingDirectInspection = null;
        RenderDshInstallConfirmationCard();
    }

    private void RenderDshInstallConfirmationCard()
    {
        _dshInstallConfirmBody.Children.Clear();
        _dshInstallLogText.Text = string.Empty;
        _dshInstallLogText.IsVisible = false;

        string title;
        string sourceDesc;
        string spec;
        string? registry = null;
        string? expectedName = null;
        string? expectedVersion = null;
        string? blockingProblem = null;

        if (_pendingConfirmPlugin is not null && _pendingConfirmVersion is not null)
        {
            title = $"确认安装 DSH 插件：{_pendingConfirmPlugin.Title} ({_pendingConfirmPlugin.Name}@{_pendingConfirmVersion.Version})";
            spec = _pendingConfirmVersion.Install.Spec;
            registry = _pendingConfirmVersion.Install.Registry;
            expectedName = _pendingConfirmPlugin.Name;
            expectedVersion = _pendingConfirmVersion.Version;
            sourceDesc = _pendingConfirmVersion.Source.Type == "git"
                ? $"Git 来源：{_pendingConfirmVersion.Source.Url} · Commit：{_pendingConfirmVersion.Source.Commit}"
                  + (_pendingConfirmVersion.Source.Path is { Length: > 0 } p ? $" · 目录：{p}" : string.Empty)
                : $"npm 来源：{spec}" + (registry is { Length: > 0 } r ? $" · 注册表：{r}" : " · 默认注册表");
        }
        else if (_pendingDirectInspection is { } insp)
        {
            title = $"安装前检查：{insp.Name ?? insp.Spec}";
            spec = insp.Spec;
            registry = insp.Registry;
            expectedName = insp.Name;
            expectedVersion = insp.Version;
            sourceDesc = $"形态：{insp.SpecKind} · Spec：{insp.Spec}"
                         + (insp.Version is { Length: > 0 } v ? $" · 版本：{v}" : string.Empty)
                         + (insp.Registry is { Length: > 0 } r ? $" · 注册表：{r}" : string.Empty);
            if (!string.IsNullOrWhiteSpace(insp.Problem))
                blockingProblem = $"检查未通过（{insp.Problem}）：{insp.Diagnostic}";
        }
        else
        {
            _dshInstallConfirmCard.IsVisible = false;
            return;
        }

        var head = new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeight.SemiBold };
        DshTheme.Bind(head, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        _dshInstallConfirmBody.Children.Add(head);
        _dshInstallConfirmBody.Children.Add(MutedLine(sourceDesc));
        _dshInstallConfirmBody.Children.Add(MutedLine("安全提示：DSH 插件将在独立 Node Sidecar 进程中加载，请仅安装你信任的来源。"));

        if (!string.IsNullOrWhiteSpace(blockingProblem))
        {
            var errText = new TextBlock { Text = blockingProblem, FontSize = 12, TextWrapping = TextWrapping.Wrap };
            DshTheme.Bind(errText, TextBlock.ForegroundProperty, () => DshTheme.Danger);
            _dshInstallConfirmBody.Children.Add(errText);
        }

        var confirmBtn = new ArcButton
        {
            Content = "确认安装",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            IsEnabled = string.IsNullOrWhiteSpace(blockingProblem),
        };
        AutomationProperties.SetAutomationId(confirmBtn, "DshConfirmInstallButton");
        confirmBtn.Click += (_, _) =>
        {
            StartDirectDshInstall(
                title: $"正在安装 {expectedName ?? spec}" + (expectedVersion is { Length: > 0 } v ? $" v{v}" : string.Empty),
                sourceDesc: sourceDesc,
                spec: spec,
                registry: registry,
                expectedName: expectedName,
                expectedVersion: expectedVersion);
        };

        var cancelBtn = new ArcButton
        {
            Content = "取消",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
        };
        AutomationProperties.SetAutomationId(cancelBtn, "DshCancelInstallButton");
        cancelBtn.Click += (_, _) => CloseAddPluginModal();

        _dshInstallConfirmBody.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { confirmBtn, cancelBtn },
        });
        _addModalFormPanel.IsVisible = false;
        _addModalWizardPanel.IsVisible = true;
        _addModalWizardBackBtn.IsVisible = false;
        _dshInstallConfirmCard.IsVisible = true;
        _addPluginModalOverlay.IsVisible = true;
        _playAddPluginModalEntrance?.Invoke();
    }

    private void RenderDshBundles()
    {
        _dshBundlesHost.Spacing = 2;
        _dshBundlesHost.Children.Clear();
        if (_dshBundles.Count == 0)
        {
            _dshBundlesHost.Children.Add(MutedLine("还没有安装任何插件。"));
            return;
        }

        foreach (var bundle in _dshBundles)
        {
            var problemTag = ResolveDshProblemTag(bundle);
            var updateCandidate = GetUpdateCandidate(bundle.Name);
            var titleText = new TextBlock
            {
                Text = bundle.Title ?? bundle.Name,
                FontSize = 14,
                FontWeight = FontWeight.Medium,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(titleText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { titleText },
            };
            if (problemTag is { } pt)
                titleRow.Children.Add(new ArcBadge { Content = pt.Label, Tone = pt.Tone, VerticalAlignment = VerticalAlignment.Center });
            if (updateCandidate is not null)
                titleRow.Children.Add(new ArcBadge { Content = "可更新", Tone = BadgeTone.Info, VerticalAlignment = VerticalAlignment.Center });

            var descLine = !string.IsNullOrWhiteSpace(bundle.Description)
                ? bundle.Description!
                : bundle.Name;
            var descText = new TextBlock
            {
                Text = descLine,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            DshTheme.Bind(descText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var mainStack = new StackPanel
            {
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { titleRow, descText },
            };

            var iconBox = BuildDshBundleArtworkBox(bundle);
            var leftGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 14,
                VerticalAlignment = VerticalAlignment.Center,
            };
            leftGrid.Children.Add(PlaceCol(iconBox, 0));
            leftGrid.Children.Add(PlaceCol(mainStack, 1));

            var capturedName = bundle.Name;
            var openCardBtn = new Avalonia.Controls.Button
            {
                Theme = DshPopupSurface.MenuItemTheme,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = new Cursor(StandardCursorType.Hand),
                Content = leftGrid,
            };
            AutomationProperties.SetAutomationId(openCardBtn, $"DshBundleCard_{bundle.Name}");
            AutomationProperties.SetName(openCardBtn, $"查看 {bundle.Title ?? bundle.Name}");
            openCardBtn.Click += (_, _) => OpenInstalledDshBundleDetail(capturedName);

            var toggle = new TKCode.Arc.Switch
            {
                IsChecked = bundle.Enabled,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(toggle, $"DshBundleSwitch_{bundle.Name}");
            AutomationProperties.SetName(toggle, $"启用 {bundle.Title ?? bundle.Name}");
            toggle.IsCheckedChanged += (_, _) => DshBundleToggleRequested?.Invoke(capturedName, toggle.IsChecked == true);

            // 1:1 对齐 DSH PackageCard：无灰底边框盒子、无列表卸载按钮/多余箭头，仅右侧启停开关；错误原因缩进在标题下方
            var headGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 14,
                VerticalAlignment = VerticalAlignment.Center,
            };
            headGrid.Children.Add(PlaceCol(openCardBtn, 0));
            headGrid.Children.Add(PlaceCol(toggle, 1));

            Control cardChild = headGrid;
            if (!string.IsNullOrWhiteSpace(bundle.Error))
            {
                var err = new TextBlock
                {
                    Text = bundle.Error,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(62, 4, 0, 0),
                };
                DshTheme.Bind(err, TextBlock.ForegroundProperty, () => DshTheme.Danger);
                cardChild = new StackPanel { Spacing = 0, Children = { headGrid, err } };
            }

            var card = new Border
            {
                CornerRadius = new CornerRadius(14),
                Margin = new Thickness(-8, 0),
                Padding = new Thickness(8),
                Background = Brushes.Transparent,
                Child = cardChild,
            };
            card.PointerEntered += (_, _) => card.Background = DshTheme.Brush(DshTheme.InteractiveHover);
            card.PointerExited += (_, _) => card.Background = Brushes.Transparent;
            _dshBundlesHost.Children.Add(card);
        }
    }

    // ── DSH 1:1 详情子页：已安装 DSH 插件 / 实验性插件 / 原生扩展 ──

    private static LucideIconKind ResolveDshBundleIconKind(DshBundleInfo bundle)
    {
        var n = bundle.Name.ToLowerInvariant();
        if (n.Contains("context")) return LucideIconKind.Layers;
        if (n.Contains("media")) return LucideIconKind.LayoutGrid;
        if (n.Contains("design") || n.Contains("guizang")) return LucideIconKind.BookOpen;
        if (n.Contains("image")) return LucideIconKind.Image;
        if (n.Contains("port") || n.Contains("playbook")) return LucideIconKind.Compass;
        return bundle.HasClientBundle ? LucideIconKind.AppWindow : LucideIconKind.Package;
    }

    private static (string Label, BadgeTone Tone)? ResolveDshProblemTag(DshBundleInfo bundle)
    {
        if (bundle.Status == "error" || !string.IsNullOrWhiteSpace(bundle.Error))
            return ("异常", BadgeTone.Danger);
        if (bundle.Status == "missing")
            return ("包不可用", BadgeTone.Neutral);
        if (bundle.Status == "not-bundle")
            return ("未运行", BadgeTone.Danger);
        return null;
    }

    private static bool IsNpmRegistryBundle(DshBundleInfo bundle)
    {
        if (!bundle.Installed) return false;
        var src = bundle.Source?.Trim() ?? string.Empty;
        if (src.StartsWith("link:", StringComparison.OrdinalIgnoreCase)
            || src.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            || src.StartsWith("git+", StringComparison.OrdinalIgnoreCase)
            || src.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return false;
        return !string.IsNullOrWhiteSpace(bundle.Name);
    }

    private static Border BuildDshBundleArtworkBox(DshBundleInfo bundle)
    {
        var artwork = DshArtworkRenderer.TryCreateIconControl(bundle.Icon, size: 36);
        if (artwork is not null)
        {
            var box = new Border
            {
                Width = 48,
                Height = 48,
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(0.5),
                Background = Brushes.Transparent,
                ClipToBounds = true,
                VerticalAlignment = VerticalAlignment.Center,
                Child = artwork,
            };
            DshTheme.Bind(box, Border.BorderBrushProperty, () => DshTheme.BorderL3);
            AutomationProperties.SetAutomationId(box, $"DshBundleArtwork_{bundle.Name}");
            return box;
        }
        var fallback = BuildPluginArtworkBox(ResolveDshBundleIconKind(bundle), isPrimary: bundle.Enabled);
        AutomationProperties.SetAutomationId(fallback, $"DshBundleArtwork_{bundle.Name}");
        return fallback;
    }

    private Control BuildDshDetailTop(
        string crumbText,
        Action onBack,
        LucideIconKind iconKind,
        Control? trailingActions,
        bool isPrimaryIcon = false,
        Control? customArtwork = null)
    {
        // 1:1 对齐 DSH .crumb: 无背景框纯文字面包屑，12.5px LabelTertiary → hover LabelPrimary，gap 6px
        var crumbIcon = new LucideIcon
        {
            Kind = LucideIconKind.ChevronLeft,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var crumbLabel = new TextBlock
        {
            Text = crumbText,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var crumbHovered = false;
        void RefreshCrumb()
        {
            var fg = DshTheme.Brush(crumbHovered ? DshTheme.LabelPrimary : DshTheme.LabelTertiary);
            crumbIcon.Foreground = fg;
            crumbLabel.Foreground = fg;
        }

        var backBtn = new Avalonia.Controls.Button
        {
            Theme = DshPopupSurface.MenuItemTheme,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(0, 2),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { crumbIcon, crumbLabel },
            },
        };
        DshTheme.Bind(backBtn, RefreshCrumb);
        backBtn.PointerEntered += (_, _) => { crumbHovered = true; RefreshCrumb(); };
        backBtn.PointerExited += (_, _) => { crumbHovered = false; RefreshCrumb(); };
        AutomationProperties.SetAutomationId(backBtn, "PluginsDetailBackButton");
        AutomationProperties.SetName(backBtn, $"返回{crumbText}");
        backBtn.Click += (_, _) => onBack();

        // 1:1 对齐 DSH .detailHead: margin-top 32px，左侧 48×48 .cardIcon，右侧 .detailActions
        var artwork = customArtwork ?? BuildPluginArtworkBox(iconKind, isPrimary: isPrimaryIcon);
        var headGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 12,
            Margin = new Thickness(0, 32, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        headGrid.Children.Add(PlaceCol(artwork, 0));
        if (trailingActions is not null)
            headGrid.Children.Add(PlaceCol(trailingActions, 2));

        return new StackPanel
        {
            Spacing = 0,
            Children = { backBtn, headGrid },
        };
    }

    private void RenderInstalledDshBundleDetailPage(string packageName)
    {
        _subPageHost.Spacing = 0;
        _subPageHost.Children.Clear();
        var bundle = _dshBundles.FirstOrDefault(b => string.Equals(b.Name, packageName, StringComparison.Ordinal));
        if (bundle is null)
        {
            OpenInstalledDshBundleDetail(null);
            return;
        }

        var capturedName = bundle.Name;
        var problemTag = ResolveDshProblemTag(bundle);
        var updateCandidate = GetUpdateCandidate(bundle.Name);
        _bundleVersionChecks.TryGetValue(bundle.Name, out var versionCheck);

        // 1. DetailTop：1:1 对齐 DSH .detailActions（gap 16px：可选蓝色「更新到 x.y.z」+ 红色描边「卸载」+ 启停开关）
        var actionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 16,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (updateCandidate is not null)
        {
            var targetVer = updateCandidate.Version;
            var regUrl = versionCheck?.Registry;
            var updHeaderBtn = new ArcButton
            {
                Variant = ButtonVariant.Primary,
                Size = ControlSize.Small,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new LucideIcon { Kind = LucideIconKind.RefreshCw, Size = 13, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = $"更新到 {targetVer}", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            AutomationProperties.SetAutomationId(updHeaderBtn, $"DshBundleDetailUpdateButton_{bundle.Name}");
            AutomationProperties.SetName(updHeaderBtn, $"更新到 {targetVer}");
            updHeaderBtn.Click += (_, _) => OpenUpdateDialog(bundle, targetVer, regUrl);
            actionsRow.Children.Add(updHeaderBtn);
        }

        // DSH .danger: 红色文字 + 30% 透明度红色细框 + 8% 红色悬停底色
        var trashIcon = new LucideIcon { Kind = LucideIconKind.Trash2, Size = 13, VerticalAlignment = VerticalAlignment.Center };
        var trashLabel = new TextBlock { Text = "卸载", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(trashIcon, LucideIcon.ForegroundProperty, () => DshTheme.Danger);
        DshTheme.Bind(trashLabel, TextBlock.ForegroundProperty, () => DshTheme.Danger);

        var removeBtn = new Avalonia.Controls.Button
        {
            Theme = DshPopupSurface.MenuItemTheme,
            Height = 28,
            Padding = new Thickness(10, 0),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(0.8),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { trashIcon, trashLabel },
            },
        };
        var removeHovered = false;
        void RefreshRemoveBtnStyle()
        {
            removeBtn.BorderBrush = DshTheme.Brush(DshTheme.WithAlpha(DshTheme.Danger, 102));
            removeBtn.Background = removeHovered
                ? DshTheme.Brush(DshTheme.WithAlpha(DshTheme.Danger, 22))
                : Brushes.Transparent;
        }
        DshTheme.Bind(removeBtn, RefreshRemoveBtnStyle);
        removeBtn.PointerEntered += (_, _) => { removeHovered = true; RefreshRemoveBtnStyle(); };
        removeBtn.PointerExited += (_, _) => { removeHovered = false; RefreshRemoveBtnStyle(); };
        AutomationProperties.SetAutomationId(removeBtn, $"DshBundleDetailRemoveButton_{bundle.Name}");
        AutomationProperties.SetName(removeBtn, $"卸载 {bundle.Title ?? bundle.Name}");
        removeBtn.Click += (_, _) => OpenConfirmUninstallDialog(bundle);
        actionsRow.Children.Add(removeBtn);

        var toggle = new TKCode.Arc.Switch
        {
            IsChecked = bundle.Enabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(toggle, $"DshBundleDetailSwitch_{bundle.Name}");
        AutomationProperties.SetName(toggle, $"启用 {bundle.Title ?? bundle.Name}");
        toggle.IsCheckedChanged += (_, _) => DshBundleToggleRequested?.Invoke(capturedName, toggle.IsChecked == true);
        actionsRow.Children.Add(toggle);

        _subPageHost.Children.Add(BuildDshDetailTop(
            crumbText: "插件",
            onBack: () => OpenInstalledDshBundleDetail(null),
            iconKind: ResolveDshBundleIconKind(bundle),
            trailingActions: actionsRow,
            customArtwork: BuildDshBundleArtworkBox(bundle)));

        // 2. detailMain: margin-top 20px, gap 8px, title 20px Medium, version tag, optional problem/update tag, 12px mono name, 14px desc
        var titleBlock = new TextBlock
        {
            Text = bundle.Title ?? bundle.Name,
            FontSize = 20,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(titleBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { titleBlock },
        };
        if (!string.IsNullOrWhiteSpace(bundle.Version))
            titleRow.Children.Add(new ArcBadge { Content = $"v{bundle.Version}", Tone = BadgeTone.Neutral, VerticalAlignment = VerticalAlignment.Center });
        if (problemTag is { } pt)
            titleRow.Children.Add(new ArcBadge { Content = pt.Label, Tone = pt.Tone, VerticalAlignment = VerticalAlignment.Center });
        if (updateCandidate is not null)
            titleRow.Children.Add(new ArcBadge { Content = "可更新", Tone = BadgeTone.Info, VerticalAlignment = VerticalAlignment.Center });

        var pkgNameCode = new SelectableTextBlock
        {
            Text = bundle.Name,
            FontSize = 12,
            FontFamily = DshTheme.MonoFont,
        };
        DshTheme.Bind(pkgNameCode, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

        var mainStack = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 20, 0, 0),
            Children = { titleRow, pkgNameCode },
        };
        if (!string.IsNullOrWhiteSpace(bundle.Description))
        {
            var desc = new SelectableTextBlock
            {
                Text = bundle.Description,
                FontSize = 14,
                LineHeight = 22,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(desc, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            mainStack.Children.Add(desc);
        }
        _subPageHost.Children.Add(mainStack);

        if (!string.IsNullOrWhiteSpace(bundle.Error))
        {
            var reasonTb = new SelectableTextBlock
            {
                Text = $"原因：{bundle.Error}",
                FontSize = 13,
                LineHeight = 20,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0),
            };
            DshTheme.Bind(reasonTb, TextBlock.ForegroundProperty, () => DshTheme.Danger);
            _subPageHost.Children.Add(reasonTb);
        }

        // 3. detailSections: margin-top 32px, gap 32px
        // 严格按 DSH PackageDetail 顺序：详细介绍 → 插件配置(plugins.bundle.config) → 包含的组件 → 版本 → 来源信息
        var sections = new StackPanel
        {
            Spacing = 32,
            Margin = new Thickness(0, 32, 0, 0),
        };

        if (!string.IsNullOrWhiteSpace(bundle.ReadmeMarkdown))
            sections.Children.Add(BuildDshBundleReadmeSection(bundle));

        if (bundle.HasBundleConfig && bundle.Enabled && !string.IsNullOrWhiteSpace(_dshEnvironment?.ClientHostUrl))
            sections.Children.Add(BuildDshBundleConfigSlotSection(bundle, _dshEnvironment!.ClientHostUrl!));

        sections.Children.Add(BuildDshBundleRowsSection(bundle));

        if (IsNpmRegistryBundle(bundle))
            sections.Children.Add(BuildDshBundleVersionSection(bundle));

        var facts = new List<(string Label, string Value, bool Monospace)>
        {
            ("代码来源", string.IsNullOrWhiteSpace(bundle.Source) ? "内置" : bundle.Source!, !string.IsNullOrWhiteSpace(bundle.Source)),
        };
        if (!string.IsNullOrWhiteSpace(bundle.Version))
            facts.Add(("当前版本", bundle.Version!, false));
        sections.Children.Add(BuildDetailSourceSection(facts));

        _subPageHost.Children.Add(sections);
    }

    private Control BuildDshBundleReadmeSection(DshBundleInfo bundle)
    {
        // 1:1 对齐 DSH DetailDocument（_section_1gsn2_1 + _document_1gsn2_8）：
        // 无可见标题（仅无障碍名「详细介绍」）、固定最大高度滚动区（max-height: min(560px, 60vh)）、
        // 上下 0.5px solid --dsw-alias-border-l1 分隔线（border-block）、原生渲染本地/远程图片（可点击放大）与多语言语法高亮代码块
        var docContent = DshDetailDocumentView.Build(
            bundle.ReadmeMarkdown ?? string.Empty,
            bundle.PackageDir,
            onImageClick: OpenImageLightbox);
        docContent.Margin = new Thickness(0, 12, 14, 12);

        var docScroll = new ScrollArea
        {
            Content = docContent,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            MaxHeight = Bounds.Height > 0 ? Math.Clamp(Bounds.Height * 0.6, 260, 560) : 560,
        };
        var docHost = new Border
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0, 0.5, 0, 0.5),
            ClipToBounds = true,
            Child = docScroll,
        };
        DshTheme.Bind(docHost, Border.BorderBrushProperty, () => DshTheme.BorderL1);
        var fullMarkdown = bundle.ReadmeMarkdown ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(fullMarkdown))
        {
            var docMenu = new Avalonia.Controls.ContextMenu();
            var copyAllIcon = new LucideIcon { Kind = LucideIconKind.Files, Size = 14, VerticalAlignment = VerticalAlignment.Center };
            DshTheme.Bind(copyAllIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
            var copyAllItem = new MenuItem { Header = "复制文档全文", Icon = copyAllIcon };
            copyAllItem.Click += async (_, _) =>
            {
                var cb = TopLevel.GetTopLevel(docHost)?.Clipboard;
                if (cb is not null) { try { await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(cb, fullMarkdown); } catch { } }
            };
            docMenu.Items.Add(copyAllItem);
            docHost.ContextMenu = docMenu;
        }
        AutomationProperties.SetAutomationId(docHost, "DshBundleDetailReadmeSection");
        AutomationProperties.SetName(docHost, "详细介绍");
        return docHost;
    }

    private void BuildImageLightboxShell()
    {
        var backdrop = new Border();
        DshTheme.Bind(backdrop, Border.BackgroundProperty, () => DshTheme.LightboxScrim);
        backdrop.PointerPressed += (_, _) => _imageLightboxOverlay.IsVisible = false;

        _imageLightboxCard.CornerRadius = new CornerRadius(14);
        _imageLightboxCard.BorderThickness = new Thickness(1);
        _imageLightboxCard.Padding = new Thickness(14);
        _imageLightboxCard.HorizontalAlignment = HorizontalAlignment.Center;
        _imageLightboxCard.VerticalAlignment = VerticalAlignment.Center;
        _imageLightboxCard.MaxWidth = 920;
        _imageLightboxCard.MaxHeight = 680;
        DshTheme.Bind(_imageLightboxCard, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(_imageLightboxCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(_imageLightboxCard, () => _imageLightboxCard.BoxShadow = DshTheme.ModalShadow);
        AutomationProperties.SetAutomationId(_imageLightboxCard, "DshDetailImageLightbox");

        var (lbSlide, lbScale) = DshMotion.PrepareModalEntrance(backdrop, _imageLightboxCard);
        _playImageLightboxEntrance = () => DshMotion.PlayModalEntrance(backdrop, _imageLightboxCard, lbSlide, lbScale);

        _imageLightboxOverlay.Children.Add(backdrop);
        _imageLightboxOverlay.Children.Add(_imageLightboxCard);
    }

    private void OpenImageLightbox(Avalonia.Media.Imaging.Bitmap bitmap, string title)
    {
        var caption = new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(caption, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var closeBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Content = new LucideIcon { Kind = LucideIconKind.X, Size = 14 },
        };
        closeBtn.Click += (_, _) => _imageLightboxOverlay.IsVisible = false;

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        head.Children.Add(PlaceCol(caption, 0));
        head.Children.Add(PlaceCol(closeBtn, 1));

        var previewImg = new Avalonia.Controls.Image
        {
            Source = bitmap,
            Stretch = Stretch.Uniform,
            MaxWidth = 860,
            MaxHeight = 580,
        };
        RenderOptions.SetBitmapInterpolationMode(previewImg, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);

        _imageLightboxCard.Child = new StackPanel
        {
            Spacing = 10,
            Children = { head, previewImg },
        };
        _imageLightboxOverlay.IsVisible = true;
        _playImageLightboxEntrance?.Invoke();
    }

    private Control BuildDshBundleConfigSlotSection(DshBundleInfo bundle, string clientHostUrl)
    {
        _bundleConfigWebView ??= new DshPluginWebView();
        if (_bundleConfigWebView.Parent is Decorator dec) dec.Child = null;
        else if (_bundleConfigWebView.Parent is Panel pnl) pnl.Children.Remove(_bundleConfigWebView);

        _bundleConfigWebView.AutoSizeHeight = true;
        _bundleConfigWebView.MinHeight = 320;
        if (double.IsNaN(_bundleConfigWebView.Height) || _bundleConfigWebView.Height < 520)
            _bundleConfigWebView.Height = 640;
        _bundleConfigWebView.LoadSlot(clientHostUrl, bundle.Name, "plugins.bundle.config", bundle.Name, sessionId: null);

        // 1:1 对齐 DSH PluginManagerPage.tsx L819-825：插件自带的 plugins.bundle.config 区块直接挂载并随内容高度自适应
        var hostBox = new Border
        {
            Background = Brushes.Transparent,
            ClipToBounds = true,
            Child = _bundleConfigWebView,
        };
        AutomationProperties.SetAutomationId(hostBox, "DshBundleDetailConfigSlotSection");
        return hostBox;
    }

    private Control BuildDshBundleVersionSection(DshBundleInfo bundle)
    {
        var pkgName = bundle.Name;
        var isChecking = _bundleVersionChecking.Contains(pkgName);
        _bundleVersionChecks.TryGetValue(pkgName, out var check);
        var hasError = check is not null && !string.IsNullOrWhiteSpace(check.Error);

        var headGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
        var headTitle = new TextBlock
        {
            Text = "版本",
            FontSize = 14,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(headTitle, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        headGrid.Children.Add(PlaceCol(headTitle, 0));

        // 1:1 对齐 DSH versions.tsx L266-270：仅在未失败时显示「重新检查」，检查中禁用
        if (!hasError)
        {
            var recheckBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                IsEnabled = !isChecking && check is not null,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new LucideIcon { Kind = LucideIconKind.RefreshCw, Size = 13, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = "重新检查", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            AutomationProperties.SetAutomationId(recheckBtn, "DshBundleVersionsRecheckButton");
            recheckBtn.Click += (_, _) =>
            {
                if (_bundleVersionChecking.Add(pkgName))
                {
                    DshBundleVersionsCheckRequested?.Invoke(pkgName);
                    RenderInstalledDshBundleDetailPage(pkgName);
                }
            };
            headGrid.Children.Add(PlaceCol(recheckBtn, 2));
        }

        // 1:1 对齐 DSH versions.tsx summaryOf()
        LucideIconKind glyphKind;
        Func<Color> glyphFg;
        Func<Color> glyphBg;
        string summaryTitle;
        string? summarySub = null;
        var newer = check?.NewerVersions ?? [];
        var candidate = newer.FirstOrDefault(v => !v.Prerelease && v.HasBundle && string.IsNullOrWhiteSpace(v.Deprecated));

        if (isChecking || check is null)
        {
            glyphKind = LucideIconKind.Loader;
            glyphFg = () => DshTheme.LabelSecondary;
            glyphBg = () => DshTheme.Layer3;
            summaryTitle = "正在检查更新";
        }
        else if (hasError)
        {
            glyphKind = LucideIconKind.X;
            glyphFg = () => DshTheme.Danger;
            glyphBg = () => DshTheme.WithAlpha(DshTheme.Danger, 26);
            summaryTitle = "无法连接安装源";
            summarySub = check.Error;
        }
        else if (candidate is not null)
        {
            glyphKind = LucideIconKind.Download;
            glyphFg = () => DshTheme.Accent;
            glyphBg = () => DshTheme.WithAlpha(DshTheme.Accent, 26);
            summaryTitle = $"可更新到 {candidate.Version}";
            if (candidate.PublishedAt is { } pub)
                summarySub = $"发布于 {pub.ToLocalTime():yyyy-MM-dd}";
        }
        else if (newer.Count == 0)
        {
            glyphKind = LucideIconKind.Check;
            glyphFg = () => DshTheme.Success;
            glyphBg = () => DshTheme.WithAlpha(DshTheme.Success, 26);
            summaryTitle = "已是最新版本";
            summarySub = $"上次检查于 {check.CheckedAt.ToLocalTime():HH:mm}";
        }
        else
        {
            glyphKind = LucideIconKind.TriangleAlert;
            glyphFg = () => DshTheme.Warning;
            glyphBg = () => DshTheme.WithAlpha(DshTheme.Warning, 31);
            summaryTitle = "没有可直接安装的新版本";
            summarySub = "新版本已弃用、为预发布版本或没有声明组合包，展开查看";
        }

        var glyphIcon = new LucideIcon { Kind = glyphKind, Size = 14, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        DshTheme.Bind(glyphIcon, LucideIcon.ForegroundProperty, glyphFg);
        var glyphCircle = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(999),
            VerticalAlignment = VerticalAlignment.Center,
            Child = glyphIcon,
        };
        DshTheme.Bind(glyphCircle, Border.BackgroundProperty, glyphBg);

        var sumTitleTb = new TextBlock { Text = summaryTitle, FontSize = 14, FontWeight = FontWeight.Medium };
        DshTheme.Bind(sumTitleTb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        var sumTextStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { sumTitleTb } };
        if (!string.IsNullOrWhiteSpace(summarySub))
        {
            var sumSubTb = new TextBlock { Text = summarySub, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
            DshTheme.Bind(sumSubTb, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            sumTextStack.Children.Add(sumSubTb);
        }

        var summaryGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 12,
            MinHeight = 64,
            VerticalAlignment = VerticalAlignment.Center,
        };
        summaryGrid.Children.Add(PlaceCol(glyphCircle, 0));
        summaryGrid.Children.Add(PlaceCol(sumTextStack, 1));

        Control summaryControl;
        if (!hasError && newer.Count > 0)
        {
            // 1:1 对齐 DSH button.versionSummary：整条摘要行可点击展开/收起，右侧纯文字「N 个新版本 ⌄ / 收起 ⌃」
            var expandLabel = new TextBlock
            {
                Text = _detailVersionsExpanded ? "收起" : $"{newer.Count} 个新版本",
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var expandIcon = new LucideIcon
            {
                Kind = _detailVersionsExpanded ? LucideIconKind.ChevronUp : LucideIconKind.ChevronDown,
                Size = 14,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(expandLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            DshTheme.Bind(expandIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
            summaryGrid.Children.Add(PlaceCol(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { expandLabel, expandIcon },
            }, 2));

            var summaryBtn = new Avalonia.Controls.Button
            {
                Theme = DshPopupSurface.MenuItemTheme,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(16, 12),
                BorderThickness = new Thickness(0),
                Cursor = new Cursor(StandardCursorType.Hand),
                Content = summaryGrid,
            };
            var summaryHovered = false;
            var isExpandedNow = _detailVersionsExpanded;
            void RefreshSummaryBg()
            {
                summaryBtn.Background = summaryHovered
                    ? DshTheme.Brush(DshTheme.InteractiveHover)
                    : isExpandedNow
                        ? DshTheme.Brush(DshTheme.Layer3)
                        : Brushes.Transparent;
            }
            DshTheme.Bind(summaryBtn, RefreshSummaryBg);
            summaryBtn.PointerEntered += (_, _) => { summaryHovered = true; RefreshSummaryBg(); };
            summaryBtn.PointerExited += (_, _) => { summaryHovered = false; RefreshSummaryBg(); };
            AutomationProperties.SetAutomationId(summaryBtn, "DshBundleVersionsExpandButton");
            summaryBtn.Click += (_, _) =>
            {
                _detailVersionsExpanded = !_detailVersionsExpanded;
                RenderInstalledDshBundleDetailPage(pkgName);
            };
            summaryControl = summaryBtn;
        }
        else
        {
            if (hasError)
            {
                var retryBtn = new ArcButton { Content = "重试", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
                retryBtn.Click += (_, _) =>
                {
                    if (_bundleVersionChecking.Add(pkgName))
                    {
                        DshBundleVersionsCheckRequested?.Invoke(pkgName);
                        RenderInstalledDshBundleDetailPage(pkgName);
                    }
                };
                summaryGrid.Children.Add(PlaceCol(retryBtn, 2));
            }
            summaryControl = new Border
            {
                Padding = new Thickness(16, 12),
                Background = Brushes.Transparent,
                Child = summaryGrid,
            };
        }

        var panelStack = new StackPanel { Spacing = 0, Children = { summaryControl } };

        if (_detailVersionsExpanded && newer.Count > 0 && check is not null && !hasError)
        {
            var sep = new Border { Height = 0.5 };
            DshTheme.Bind(sep, Border.BackgroundProperty, () => DshTheme.BorderL2);
            panelStack.Children.Add(sep);

            var hasPrereleases = newer.Any(v => v.Prerelease);
            var shownVersions = newer.Where(v => _detailShowPrerelease || !v.Prerelease).ToList();

            var bodyStack = new StackPanel { Spacing = 0, Margin = new Thickness(16, 0) };
            foreach (var v in shownVersions)
            {
                var usable = v.HasBundle && string.IsNullOrWhiteSpace(v.Deprecated);
                var vNum = new TextBlock
                {
                    Text = v.Version,
                    FontSize = 13,
                    FontFamily = DshTheme.MonoFont,
                    FontWeight = FontWeight.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(vNum, TextBlock.ForegroundProperty, () => usable ? DshTheme.LabelPrimary : DshTheme.LabelTertiary);
                var vHead = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { vNum } };
                foreach (var tag in v.Tags)
                    vHead.Children.Add(new ArcBadge { Content = tag, Tone = BadgeTone.Neutral, VerticalAlignment = VerticalAlignment.Center });
                if (v.Prerelease)
                    vHead.Children.Add(new ArcBadge { Content = "预发布", Tone = BadgeTone.Neutral, VerticalAlignment = VerticalAlignment.Center });
                if (!string.IsNullOrWhiteSpace(v.Deprecated))
                    vHead.Children.Add(new ArcBadge { Content = "已弃用", Tone = BadgeTone.Warning, VerticalAlignment = VerticalAlignment.Center });

                var vLeft = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { vHead } };
                if (!v.HasBundle)
                    vLeft.Children.Add(MutedLine("这个版本没有声明组合包，无法安装"));
                else if (!string.IsNullOrWhiteSpace(v.Deprecated))
                    vLeft.Children.Add(MutedLine(v.Deprecated!));

                Control? dateCtrl = null;
                if (v.PublishedAt is { } pubAt)
                {
                    var dTb = new TextBlock
                    {
                        Text = pubAt.ToLocalTime().ToString("yyyy-MM-dd"),
                        FontSize = 12.5,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    DshTheme.Bind(dTb, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                    dateCtrl = dTb;
                }

                Control? actCtrl = null;
                if (usable && !string.Equals(v.Version, bundle.Version, StringComparison.Ordinal))
                {
                    var targetVer = v.Version;
                    var regUrl = check.Registry;
                    var updBtn = new ArcButton
                    {
                        Content = "更新",
                        Variant = v.Prerelease ? ButtonVariant.Ghost : ButtonVariant.Secondary,
                        Size = ControlSize.Small,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    AutomationProperties.SetAutomationId(updBtn, $"DshBundleVersionUpdateButton_{v.Version}");
                    AutomationProperties.SetName(updBtn, $"更新到 {v.Version}");
                    updBtn.Click += (_, _) => OpenUpdateDialog(bundle, targetVer, regUrl);
                    actCtrl = updBtn;
                }

                // 1:1 对齐 DSH .versionRow: 3-column grid (1fr, auto, 56px), gap 16px, padding 12px 0
                var vRowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,60"), ColumnSpacing = 16, MinHeight = 28 };
                vRowGrid.Children.Add(PlaceCol(vLeft, 0));
                if (dateCtrl is not null) vRowGrid.Children.Add(PlaceCol(dateCtrl, 1));
                if (actCtrl is not null) vRowGrid.Children.Add(PlaceCol(actCtrl, 2));

                var vRowBorder = new Border
                {
                    Padding = new Thickness(0, 12),
                    BorderThickness = new Thickness(0, 0, 0, 0.5),
                    Child = vRowGrid,
                };
                DshTheme.Bind(vRowBorder, Border.BorderBrushProperty, () => DshTheme.BorderL2);
                bodyStack.Children.Add(vRowBorder);
            }

            // 当前已安装版本行（无底边线）
            if (!string.IsNullOrWhiteSpace(bundle.Version))
            {
                var instNum = new TextBlock
                {
                    Text = bundle.Version,
                    FontSize = 13,
                    FontFamily = DshTheme.MonoFont,
                    FontWeight = FontWeight.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(instNum, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
                var instRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { instNum, new ArcBadge { Content = "已安装", Tone = BadgeTone.Neutral, VerticalAlignment = VerticalAlignment.Center } },
                };
                bodyStack.Children.Add(new Border
                {
                    Padding = new Thickness(0, 12),
                    Child = instRow,
                });
            }

            // 1:1 对齐 DSH .versionMeta: 顶部 0.5px 线，横排 dl.versionFact（安装源 / 检查于）+ 右侧「显示预发布版本」复选框
            var regLabel = FormatRegistryLabel(check.Registry);
            var metaLeft = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 24,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    BuildVersionFact("安装源", regLabel),
                    BuildVersionFact("检查于", check.CheckedAt.ToLocalTime().ToString("HH:mm")),
                },
            };
            var metaGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
            metaGrid.Children.Add(PlaceCol(metaLeft, 0));
            if (hasPrereleases)
            {
                var preCheck = new CheckBox
                {
                    IsChecked = _detailShowPrerelease,
                    Content = "显示预发布版本",
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                AutomationProperties.SetAutomationId(preCheck, "DshBundleVersionsPrereleaseCheck");
                preCheck.IsCheckedChanged += (_, _) =>
                {
                    _detailShowPrerelease = preCheck.IsChecked == true;
                    RenderInstalledDshBundleDetailPage(pkgName);
                };
                metaGrid.Children.Add(PlaceCol(preCheck, 1));
            }

            var metaBorder = new Border
            {
                Padding = new Thickness(0, 12),
                BorderThickness = new Thickness(0, 0.5, 0, 0),
                Child = metaGrid,
            };
            DshTheme.Bind(metaBorder, Border.BorderBrushProperty, () => DshTheme.BorderL2);
            bodyStack.Children.Add(metaBorder);

            panelStack.Children.Add(bodyStack);
        }

        // 1:1 对齐 DSH .versionPanel（#图1）：浅色模式下为纯白卡片底 + 0.5px BorderL3 + 14px 圆角
        var versionPanel = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(0.5),
            ClipToBounds = true,
            Child = panelStack,
        };
        DshTheme.Bind(versionPanel, Border.BackgroundProperty, () => DshTheme.IsDark ? DshTheme.Layer2 : DshTheme.PageBackground);
        DshTheme.Bind(versionPanel, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        AutomationProperties.SetAutomationId(versionPanel, "DshBundleDetailVersionSection");

        return new StackPanel
        {
            Spacing = 12,
            Children = { headGrid, versionPanel },
        };
    }

    private static StackPanel BuildVersionFact(string label, string value)
    {
        var dt = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var dd = new TextBlock { Text = value, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(dt, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        DshTheme.Bind(dd, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { dt, dd },
        };
    }

    private static string FormatRegistryLabel(string? registry)
    {
        if (string.IsNullOrWhiteSpace(registry)) return "默认安装源";
        if (registry.Contains("npmmirror", StringComparison.OrdinalIgnoreCase)) return "中国大陆镜像源";
        if (registry.Contains("registry.npmjs.org", StringComparison.OrdinalIgnoreCase)) return "npm 官方源";
        return Uri.TryCreate(registry, UriKind.Absolute, out var uri) ? uri.Host : registry;
    }

    private DshBundleVersionEntry? GetUpdateCandidate(string pkgName)
    {
        if (!_bundleVersionChecks.TryGetValue(pkgName, out var check) || !string.IsNullOrWhiteSpace(check.Error))
            return null;
        return check.NewerVersions.FirstOrDefault(v =>
            !v.Prerelease && v.HasBundle && string.IsNullOrWhiteSpace(v.Deprecated));
    }

    private void EnsureAllNpmBundleVersionChecks(bool force)
    {
        if (force)
        {
            _bundleVersionChecks.Clear();
            _bundleVersionChecking.Clear();
            UpdateToolbarUpdatesNote();
        }
        foreach (var bundle in _dshBundles)
        {
            if (!IsNpmRegistryBundle(bundle)) continue;
            if (!force && (_bundleVersionChecks.ContainsKey(bundle.Name) || _bundleVersionChecking.Contains(bundle.Name)))
                continue;
            if (_bundleVersionChecking.Add(bundle.Name))
                DshBundleVersionsCheckRequested?.Invoke(bundle.Name);
        }
    }

    private void UpdateToolbarUpdatesNote()
    {
        // 1:1 对齐 DSH PluginManagerPage.tsx updatesNote()
        var npmBundles = _dshBundles.Where(IsNpmRegistryBundle).ToList();
        if (npmBundles.Count == 0)
        {
            _updatesNoteText.IsVisible = false;
            return;
        }
        foreach (var b in npmBundles)
        {
            if (_bundleVersionChecking.Contains(b.Name) || !_bundleVersionChecks.ContainsKey(b.Name))
            {
                _updatesNoteText.IsVisible = false;
                return;
            }
        }

        var available = npmBundles.Count(b => GetUpdateCandidate(b.Name) is not null);
        var hasFailed = npmBundles.Any(b => _bundleVersionChecks.TryGetValue(b.Name, out var c) && !string.IsNullOrWhiteSpace(c.Error));
        if (available > 0)
        {
            _updatesNoteText.Text = $"{available} 个插件可更新";
            DshTheme.Bind(_updatesNoteText, TextBlock.ForegroundProperty, () => DshTheme.Accent);
        }
        else if (hasFailed)
        {
            _updatesNoteText.Text = "部分插件检查更新失败";
            DshTheme.Bind(_updatesNoteText, TextBlock.ForegroundProperty, () => DshTheme.Danger);
        }
        else
        {
            _updatesNoteText.Text = "所有插件均为最新版本";
            DshTheme.Bind(_updatesNoteText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        }
        _updatesNoteText.IsVisible = true;
    }

    private void BuildUpdateModalShell()
    {
        var backdrop = new Border();
        DshTheme.Bind(backdrop, Border.BackgroundProperty, () => DshTheme.OverlayScrim);
        backdrop.PointerPressed += (_, _) =>
        {
            if (_activeUpdateState?.Phase != "running")
                CloseUpdateDialog();
        };

        _updateModalCard.Width = 460;
        _updateModalCard.MaxWidth = 460;
        _updateModalCard.CornerRadius = new CornerRadius(14);
        _updateModalCard.BorderThickness = new Thickness(1);
        _updateModalCard.Padding = new Thickness(20, 18);
        _updateModalCard.HorizontalAlignment = HorizontalAlignment.Center;
        _updateModalCard.VerticalAlignment = VerticalAlignment.Center;
        DshTheme.Bind(_updateModalCard, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(_updateModalCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(_updateModalCard, () => _updateModalCard.BoxShadow = DshTheme.ModalShadow);
        AutomationProperties.SetAutomationId(_updateModalCard, "DshUpdateDialogCard");

        var (uSlide, uScale) = DshMotion.PrepareModalEntrance(backdrop, _updateModalCard);
        _playUpdateModalEntrance = () => DshMotion.PlayModalEntrance(backdrop, _updateModalCard, uSlide, uScale);

        _updateModalOverlay.Children.Add(backdrop);
        _updateModalOverlay.Children.Add(_updateModalCard);
    }

    private void OpenUpdateDialog(DshBundleInfo bundle, string targetVersion, string? registry)
    {
        _activeUpdateState = new UpdateDialogState
        {
            PackageName = bundle.Name,
            Title = bundle.Title ?? bundle.Name,
            FromVersion = string.IsNullOrWhiteSpace(bundle.Version) ? "当前版本" : bundle.Version!,
            ToVersion = targetVersion,
            Registry = registry,
            Enabled = bundle.Enabled,
            Phase = "confirm",
        };
        RenderUpdateDialog();
        _updateModalOverlay.IsVisible = true;
        _playUpdateModalEntrance?.Invoke();
    }

    private void CloseUpdateDialog()
    {
        if (_activeUpdateState?.Phase == "running") return;
        _activeUpdateState = null;
        _updateModalOverlay.IsVisible = false;
    }

    private void RunActiveBundleUpdate()
    {
        if (_activeUpdateState is null || _activeUpdateState.Phase != "confirm") return;
        var st = _activeUpdateState;
        var reqId = Guid.NewGuid().ToString("N");
        st.RequestId = reqId;
        st.Phase = "running";
        st.Steps.Clear();
        st.Steps.Add("checking");
        st.Output = string.Empty;
        st.Result = null;
        RenderUpdateDialog();

        DshBundleInstallRequested?.Invoke(new InstallDshBundleCommand
        {
            RequestId = reqId,
            Spec = $"{st.PackageName}@{st.ToVersion}",
            Registry = st.Registry,
            Enabled = st.Enabled,
            ExpectedName = st.PackageName,
            ExpectedVersion = st.ToVersion,
            IsUpdate = true,
        });
    }

    private void RenderUpdateDialog()
    {
        var st = _activeUpdateState;
        if (st is null) return;
        var isRunning = st.Phase == "running";

        // 标题行
        var titleTb = new TextBlock
        {
            Text = $"更新 {st.Title}",
            FontSize = 15.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(titleTb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var closeBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            IsEnabled = !isRunning,
            Content = new LucideIcon { Kind = LucideIconKind.X, Size = 14 },
        };
        AutomationProperties.SetAutomationId(closeBtn, "DshUpdateDialogCloseButton");
        closeBtn.Click += (_, _) => CloseUpdateDialog();

        var headGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        headGrid.Children.Add(PlaceCol(titleTb, 0));
        headGrid.Children.Add(PlaceCol(closeBtn, 1));

        var bodyStack = new StackPanel { Spacing = 16 };
        var footerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        if (st.Phase == "confirm")
        {
            // 1:1 对齐 DSH .updateVersions：灰底居中版本迁移块 old › new
            var oldVer = new TextBlock { Text = st.FromVersion, FontSize = 16, FontFamily = DshTheme.MonoFont, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
            var arrowIcon = new LucideIcon { Kind = LucideIconKind.ChevronRight, Size = 14, VerticalAlignment = VerticalAlignment.Center };
            var newVer = new TextBlock { Text = st.ToVersion, FontSize = 16, FontFamily = DshTheme.MonoFont, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
            DshTheme.Bind(oldVer, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            DshTheme.Bind(arrowIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);
            DshTheme.Bind(newVer, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

            var verBanner = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 20),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 16,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { oldVer, arrowIcon, newVer },
                },
            };
            DshTheme.Bind(verBanner, Border.BackgroundProperty, () => DshTheme.Layer2);
            bodyStack.Children.Add(verBanner);

            bodyStack.Children.Add(BuildVersionFact("安装来源", FormatRegistryLabel(st.Registry)));

            var descTb = new TextBlock
            {
                Text = $"将从 {st.FromVersion} 更新到 {st.ToVersion}，期间插件可能短暂停止。安装失败时会保留或重新安装 {st.FromVersion}。",
                FontSize = 13,
                LineHeight = 20,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(descTb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            bodyStack.Children.Add(descTb);

            var cancelBtn = new ArcButton { Content = "取消", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
            AutomationProperties.SetAutomationId(cancelBtn, "DshUpdateDialogCancelButton");
            cancelBtn.Click += (_, _) => CloseUpdateDialog();
            var confirmBtn = new ArcButton { Content = "更新", Variant = ButtonVariant.Primary, Size = ControlSize.Small };
            AutomationProperties.SetAutomationId(confirmBtn, "DshUpdateDialogConfirmButton");
            confirmBtn.Click += (_, _) => RunActiveBundleUpdate();
            footerRow.Children.Add(cancelBtn);
            footerRow.Children.Add(confirmBtn);
        }
        else
        {
            // 执行中 / 完成态（1:1 对齐 DSH UpdateDialog running & done）
            var succeeded = st.Result?.Application == "applied";
            if (st.Phase == "done")
            {
                var outIcon = new LucideIcon
                {
                    Kind = succeeded ? LucideIconKind.Check : LucideIconKind.X,
                    Size = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                DshTheme.Bind(outIcon, LucideIcon.ForegroundProperty, () => succeeded ? DshTheme.Success : DshTheme.Danger);
                var outGlyph = new Border
                {
                    Width = 32,
                    Height = 32,
                    CornerRadius = new CornerRadius(999),
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = outIcon,
                };
                DshTheme.Bind(outGlyph, Border.BackgroundProperty, () =>
                    DshTheme.WithAlpha(succeeded ? DshTheme.Success : DshTheme.Danger, 26));

                var outTitle = new TextBlock
                {
                    Text = succeeded ? $"已更新到 {st.ToVersion}" : $"更新失败，已恢复到 {st.FromVersion}",
                    FontSize = 14,
                    FontWeight = FontWeight.Medium,
                };
                DshTheme.Bind(outTitle, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

                var outDetail = new TextBlock
                {
                    Text = succeeded
                        ? "新版本已经开始运行。"
                        : (!string.IsNullOrWhiteSpace(st.Result?.Error)
                            ? st.Result!.Error!
                            : $"{st.ToVersion} 安装失败，插件已保留或重新安装 {st.FromVersion}。"),
                    FontSize = 12.5,
                    LineHeight = 18,
                    TextWrapping = TextWrapping.Wrap,
                };
                DshTheme.Bind(outDetail, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

                var outGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
                outGrid.Children.Add(PlaceCol(outGlyph, 0));
                outGrid.Children.Add(PlaceCol(new StackPanel { Spacing = 2, Children = { outTitle, outDetail } }, 1));
                bodyStack.Children.Add(outGrid);

                if (!succeeded && !string.IsNullOrWhiteSpace(st.Output))
                {
                    var outToggleBtn = new ArcButton
                    {
                        Variant = ButtonVariant.Ghost,
                        Size = ControlSize.Small,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Content = st.OutputOpen ? "收起安装输出" : "查看安装输出",
                    };
                    outToggleBtn.Click += (_, _) => { st.OutputOpen = !st.OutputOpen; RenderUpdateDialog(); };
                    bodyStack.Children.Add(outToggleBtn);

                    if (st.OutputOpen)
                    {
                        var outLog = new SelectableTextBlock
                        {
                            Text = st.Output,
                            FontSize = 11.5,
                            FontFamily = DshTheme.MonoFont,
                            TextWrapping = TextWrapping.Wrap,
                        };
                        DshTheme.Bind(outLog, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
                        var logBox = new Border
                        {
                            CornerRadius = new CornerRadius(8),
                            Padding = new Thickness(12, 10),
                            MaxHeight = 200,
                            Child = new ScrollViewer { Content = outLog },
                        };
                        DshTheme.Bind(logBox, Border.BackgroundProperty, () => DshTheme.Layer2);
                        bodyStack.Children.Add(logBox);
                    }
                }
            }

            // 步骤列表 .updateSteps
            var stepList = st.Steps.Count > 0 ? st.Steps : ["checking"];
            var stepsStack = new StackPanel { Spacing = 12 };
            for (var i = 0; i < stepList.Count; i++)
            {
                var step = stepList[i];
                var isLast = i == stepList.Count - 1;
                var state = st.Phase == "running"
                    ? (isLast ? "running" : "done")
                    : (succeeded ? "done" : (step == "installing" ? "failed" : "done"));

                var stepLabel = step switch
                {
                    "checking" => $"检查 {st.ToVersion}",
                    "removing" => $"停止并移除 {st.FromVersion}",
                    "installing" => $"从 {FormatRegistryLabel(st.Registry)} 安装 {st.ToVersion}",
                    "restoring" => $"重新安装 {st.FromVersion}",
                    _ => step,
                };

                var dotIcon = new LucideIcon
                {
                    Kind = state switch
                    {
                        "done" => LucideIconKind.Check,
                        "failed" => LucideIconKind.X,
                        _ => LucideIconKind.Loader,
                    },
                    Size = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                DshTheme.Bind(dotIcon, LucideIcon.ForegroundProperty, () => state switch
                {
                    "done" => DshTheme.Success,
                    "failed" => DshTheme.Danger,
                    _ => DshTheme.Accent,
                });
                var dotCircle = new Border
                {
                    Width = 20,
                    Height = 20,
                    CornerRadius = new CornerRadius(999),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = dotIcon,
                };
                DshTheme.Bind(dotCircle, Border.BackgroundProperty, () => state switch
                {
                    "done" => DshTheme.WithAlpha(DshTheme.Success, 30),
                    "failed" => DshTheme.WithAlpha(DshTheme.Danger, 26),
                    _ => DshTheme.WithAlpha(DshTheme.Accent, 24),
                });

                var lbl = new TextBlock { Text = stepLabel, FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                DshTheme.Bind(lbl, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

                var stepGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
                stepGrid.Children.Add(PlaceCol(dotCircle, 0));
                stepGrid.Children.Add(PlaceCol(lbl, 1));
                stepsStack.Children.Add(stepGrid);
            }

            var stepsCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 12),
                Child = stepsStack,
            };
            DshTheme.Bind(stepsCard, Border.BackgroundProperty, () => DshTheme.Layer2);
            bodyStack.Children.Add(stepsCard);

            if (isRunning)
            {
                footerRow.Children.Add(new ArcButton { Content = "正在更新", Variant = ButtonVariant.Secondary, Size = ControlSize.Small, IsEnabled = false });
            }
            else
            {
                var finishBtn = new ArcButton { Content = "完成", Variant = ButtonVariant.Primary, Size = ControlSize.Small };
                AutomationProperties.SetAutomationId(finishBtn, "DshUpdateDialogFinishButton");
                finishBtn.Click += (_, _) => CloseUpdateDialog();
                footerRow.Children.Add(finishBtn);
            }
        }

        _updateModalCard.Child = new StackPanel
        {
            Spacing = 16,
            Children = { headGrid, bodyStack, footerRow },
        };
    }

    private void BuildConfirmUninstallModalShell()
    {
        var backdrop = new Border();
        DshTheme.Bind(backdrop, Border.BackgroundProperty, () => DshTheme.OverlayScrim);
        backdrop.PointerPressed += (_, _) => CloseConfirmUninstallDialog();

        _confirmUninstallCard.Width = 420;
        _confirmUninstallCard.MaxWidth = 420;
        _confirmUninstallCard.CornerRadius = new CornerRadius(14);
        _confirmUninstallCard.BorderThickness = new Thickness(1);
        _confirmUninstallCard.Padding = new Thickness(20, 18);
        _confirmUninstallCard.HorizontalAlignment = HorizontalAlignment.Center;
        _confirmUninstallCard.VerticalAlignment = VerticalAlignment.Center;
        DshTheme.Bind(_confirmUninstallCard, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(_confirmUninstallCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(_confirmUninstallCard, () => _confirmUninstallCard.BoxShadow = DshTheme.ModalShadow);
        AutomationProperties.SetAutomationId(_confirmUninstallCard, "DshConfirmUninstallDialogCard");

        var (cSlide, cScale) = DshMotion.PrepareModalEntrance(backdrop, _confirmUninstallCard);
        _playConfirmUninstallEntrance = () => DshMotion.PlayModalEntrance(backdrop, _confirmUninstallCard, cSlide, cScale);

        _confirmUninstallOverlay.Children.Add(backdrop);
        _confirmUninstallOverlay.Children.Add(_confirmUninstallCard);
    }

    private void OpenConfirmUninstallDialog(DshBundleInfo bundle)
    {
        _pendingUninstallBundle = bundle;
        var title = bundle.Title ?? bundle.Name;
        var titleTb = new TextBlock
        {
            Text = $"卸载「{title}」？",
            FontSize = 15.5,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(titleTb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var descTb = new TextBlock
        {
            Text = "卸载后它提供的功能会消失。",
            FontSize = 13,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(descTb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var cancelBtn = new ArcButton { Content = "取消", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        AutomationProperties.SetAutomationId(cancelBtn, "DshConfirmUninstallCancelButton");
        cancelBtn.Click += (_, _) => CloseConfirmUninstallDialog();

        var confirmBtn = new ArcButton { Content = "卸载", Variant = ButtonVariant.Danger, Size = ControlSize.Small };
        AutomationProperties.SetAutomationId(confirmBtn, "DshConfirmUninstallConfirmButton");
        confirmBtn.Click += (_, _) =>
        {
            var pkg = _pendingUninstallBundle?.Name;
            CloseConfirmUninstallDialog();
            if (!string.IsNullOrWhiteSpace(pkg))
                DshBundleRemoveRequested?.Invoke(pkg);
        };

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancelBtn, confirmBtn },
        };

        _confirmUninstallCard.Child = new StackPanel
        {
            Spacing = 14,
            Children = { titleTb, descTb, footer },
        };
        _confirmUninstallOverlay.IsVisible = true;
        _playConfirmUninstallEntrance?.Invoke();
    }

    private void CloseConfirmUninstallDialog()
    {
        _pendingUninstallBundle = null;
        _confirmUninstallOverlay.IsVisible = false;
    }

    private Control BuildDshBundleRowsSection(DshBundleInfo bundle)
    {
        var rows = bundle.Rows ?? [];
        var running = rows.Count(r => r.Status == "active");
        var failed = rows.Count(r => r.Status == "error");
        var off = rows.Count(r => r.Status == "disabled");

        string? countText = null;
        if (rows.Count > 0)
        {
            var parts = new List<string> { $"共 {rows.Count} 个" };
            if (running > 0) parts.Add($"{running} 运行中");
            if (off > 0) parts.Add($"{off} 已停用");
            if (failed > 0) parts.Add($"{failed} 异常");
            countText = string.Join(" · ", parts);
        }

        var body = new StackPanel { Spacing = 10 };
        var rowsListHost = new StackPanel { Spacing = 0 };

        void PopulateRows(string filter)
        {
            rowsListHost.Children.Clear();
            if (rows.Count == 0)
            {
                rowsListHost.Children.Add(MutedLine("这个插件包不包含任何组件。"));
                return;
            }

            var q = filter.Trim();
            var matched = string.IsNullOrEmpty(q)
                ? rows
                : rows.Where(r =>
                    r.RowId.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || r.ModuleName.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || (r.Diagnostic?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)).ToArray();

            if (matched.Count == 0)
            {
                rowsListHost.Children.Add(MutedLine("没有匹配的组件。"));
                return;
            }

            for (var i = 0; i < matched.Count; i++)
            {
                var r = matched[i];
                var isLast = i == matched.Count - 1;
                var isOff = r.Status == "disabled";
                var isFailed = r.Status == "error";
                var (dotColor, stateLabel) = r.Status switch
                {
                    "active" => ((Func<Color>)(() => DshTheme.Success), "运行中"),
                    "error" => ((Func<Color>)(() => DshTheme.Danger), "异常"),
                    "missing-service" => ((Func<Color>)(() => DshTheme.Warning), "等待依赖"),
                    "client-ui-skipped" => ((Func<Color>)(() => DshTheme.Success), "运行中"),
                    "disabled" => ((Func<Color>)(() => DshTheme.LabelTertiary), "已关闭"),
                    _ => ((Func<Color>)(() => DshTheme.LabelTertiary), "未运行"),
                };

                // 1:1 对齐 DSH RowsSection（#图1）：40×40 行图标优先渲染组件/插件真实图标（30×30），主区依次展示标题 / 简介 / rowId / moduleName
                var sameAsBundle = string.Equals(r.ModuleName, bundle.Name, StringComparison.Ordinal);
                var rowIconDataUrl = !string.IsNullOrWhiteSpace(r.Icon) ? r.Icon : (sameAsBundle ? bundle.Icon : null);
                var rowArtwork = DshArtworkRenderer.TryCreateIconControl(rowIconDataUrl, size: 30);
                Border rowIcon;
                if (rowArtwork is not null)
                {
                    rowIcon = new Border
                    {
                        Width = 40,
                        Height = 40,
                        CornerRadius = new CornerRadius(8),
                        BorderThickness = new Thickness(0.5),
                        Background = Brushes.Transparent,
                        ClipToBounds = true,
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = rowArtwork,
                    };
                    DshTheme.Bind(rowIcon, Border.BorderBrushProperty, () => DshTheme.BorderL3);
                }
                else
                {
                    rowIcon = BuildRowArtworkBox(LucideIconKind.Component);
                }

                var rowKey = $"{bundle.Name}::{r.RowId}";
                var rowOff = isOff || (_disabledBundleRows.TryGetValue(rowKey, out var disabled) && disabled);
                var rowTitleText = !string.IsNullOrWhiteSpace(r.Title)
                    ? r.Title!
                    : (sameAsBundle && !string.IsNullOrWhiteSpace(bundle.Title) ? bundle.Title! : r.RowId);
                var rowDescText = !string.IsNullOrWhiteSpace(r.Description)
                    ? r.Description
                    : (sameAsBundle ? bundle.Description : null);

                var rowTitleTb = new TextBlock
                {
                    Text = rowTitleText,
                    FontSize = 13.5,
                    FontWeight = FontWeight.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(rowTitleTb, TextBlock.ForegroundProperty, () => rowOff ? DshTheme.LabelSecondary : DshTheme.LabelPrimary);

                var rowMain = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { rowTitleTb } };
                if (!string.IsNullOrWhiteSpace(rowDescText))
                {
                    var descTb = new SelectableTextBlock
                    {
                        Text = rowDescText,
                        FontSize = 12,
                        LineHeight = 17,
                        TextWrapping = TextWrapping.Wrap,
                    };
                    DshTheme.Bind(descTb, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                    rowMain.Children.Add(descTb);
                }
                if (!string.Equals(rowTitleText, r.RowId, StringComparison.Ordinal))
                {
                    var ridTb = new SelectableTextBlock
                    {
                        Text = r.RowId,
                        FontSize = 11.5,
                        FontFamily = DshTheme.MonoFont,
                        TextWrapping = TextWrapping.Wrap,
                    };
                    DshTheme.Bind(ridTb, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                    rowMain.Children.Add(ridTb);
                }
                if (!string.Equals(rowTitleText, r.ModuleName, StringComparison.Ordinal))
                {
                    var modTb = new SelectableTextBlock
                    {
                        Text = r.ModuleName,
                        FontSize = 11.5,
                        FontFamily = DshTheme.MonoFont,
                        TextWrapping = TextWrapping.Wrap,
                    };
                    DshTheme.Bind(modTb, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                    rowMain.Children.Add(modTb);
                }

                var effectiveDot = rowOff ? (Func<Color>)(() => DshTheme.LabelTertiary) : dotColor;
                var effectiveLabel = rowOff ? "已关闭" : stateLabel;

                var dot = new Border
                {
                    Width = 6,
                    Height = 6,
                    CornerRadius = new CornerRadius(999),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(dot, Border.BackgroundProperty, effectiveDot);

                var stateTb = new TextBlock
                {
                    Text = effectiveLabel,
                    FontSize = 12.5,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(stateTb, TextBlock.ForegroundProperty, () => isFailed && !rowOff ? DshTheme.Danger : DshTheme.LabelSecondary);

                var rowEnd = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 16,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children = { dot, stateTb },
                        },
                    },
                };
                if (bundle.Enabled)
                {
                    var capturedRowKey = rowKey;
                    var capturedBundleName = bundle.Name;
                    var rowSwitch = new TKCode.Arc.Switch
                    {
                        IsChecked = !rowOff,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    AutomationProperties.SetAutomationId(rowSwitch, $"DshBundleRowSwitch_{r.RowId}");
                    AutomationProperties.SetName(rowSwitch, $"启用组件 {r.RowId}");
                    rowSwitch.IsCheckedChanged += (_, _) =>
                    {
                        _disabledBundleRows[capturedRowKey] = rowSwitch.IsChecked != true;
                        RenderInstalledDshBundleDetailPage(capturedBundleName);
                    };
                    rowEnd.Children.Add(rowSwitch);
                }

                // 1:1 对齐 DSH .rowLine: gap 16px, 无卡片底色, 底边 0.5px solid border-l2 细分隔线
                var line = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                    ColumnSpacing = 16,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                line.Children.Add(PlaceCol(rowIcon, 0));
                line.Children.Add(PlaceCol(rowMain, 1));
                line.Children.Add(PlaceCol(rowEnd, 2));

                var itemStack = new StackPanel { Spacing = 0, Children = { line } };
                if (!string.IsNullOrWhiteSpace(r.Diagnostic))
                {
                    var diagTb = new SelectableTextBlock
                    {
                        Text = r.Diagnostic,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(56, 4, 0, 0),
                    };
                    DshTheme.Bind(diagTb, TextBlock.ForegroundProperty, () => isFailed ? DshTheme.Danger : DshTheme.LabelSecondary);
                    itemStack.Children.Add(diagTb);
                }
                if (r.MissingServices is { Count: > 0 } missing)
                {
                    var missTb = new TextBlock
                    {
                        Text = $"等待依赖：{string.Join("、", missing)}",
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(56, 4, 0, 0),
                    };
                    DshTheme.Bind(missTb, TextBlock.ForegroundProperty, () => DshTheme.WarningText);
                    itemStack.Children.Add(missTb);
                }

                var rowWrap = new Border
                {
                    Padding = new Thickness(2, 12),
                    BorderThickness = isLast ? new Thickness(0) : new Thickness(0, 0, 0, 0.5),
                    Background = Brushes.Transparent,
                    Child = itemStack,
                };
                DshTheme.Bind(rowWrap, Border.BorderBrushProperty, () => DshTheme.BorderL2);
                rowsListHost.Children.Add(rowWrap);
            }
        }

        // 1:1 对齐 DSH ROW_FILTER_THRESHOLD = 10 & .partsFilter width: 200px
        if (rows.Count > 10)
        {
            var filterInput = new ArcInput
            {
                Label = "筛选组件",
                IsLabelVisible = false,
                PlaceholderText = "筛选组件",
                Text = _detailRowsFilterQuery,
                Size = ControlSize.Small,
                Width = 200,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetAutomationId(filterInput, "DshBundleDetailRowsFilter");
            filterInput.TextChanged += (_, _) =>
            {
                _detailRowsFilterQuery = filterInput.Text ?? string.Empty;
                PopulateRows(_detailRowsFilterQuery);
            };
            body.Children.Add(filterInput);
        }

        PopulateRows(_detailRowsFilterQuery);
        body.Children.Add(rowsListHost);

        var section = BuildDetailSectionBlock("包含的组件", countText, body);
        AutomationProperties.SetAutomationId(section, "DshBundleDetailRowsSection");
        return section;
    }

    private void RenderExperimentalPluginDetailPage(string pluginId)
    {
        _subPageHost.Spacing = 0;
        _subPageHost.Children.Clear();
        var item = ExperimentalCatalog.FirstOrDefault(e => string.Equals(e.Id, pluginId, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            OpenExperimentalPluginDetail(null);
            return;
        }

        var enabled = IsExperimentalEnabled(item.Id);
        var capturedId = item.Id;
        var fromMore = _experimentalDetailFromMore;
        var meta = ResolveExperimentalDetailMeta(item.Id);

        // 1. DetailTop：面包屑返回「插件」或「实验性插件」+ 48×48 图标 + 启用开关
        var toggle = new TKCode.Arc.Switch
        {
            IsChecked = enabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(toggle, $"PluginsExperimentalDetailSwitch_{item.Id}");
        AutomationProperties.SetName(toggle, $"启用 {item.Title}");
        toggle.IsCheckedChanged += (_, _) =>
        {
            var next = toggle.IsChecked == true;
            _experimentalStates[capturedId] = next;
            RebuildViewTabs();
            RebuildExperimentalCards();
            ExperimentalPluginToggled?.Invoke(capturedId, next);
            RenderExperimentalPluginDetailPage(capturedId);
        };

        var actionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (item.Id == ExperimentalIds.ChatImport && enabled)
        {
            var importQuickBtn = new ArcButton
            {
                Content = "导入 ZIP…",
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
            };
            AutomationProperties.SetAutomationId(importQuickBtn, "PluginsDetailChatImportButton");
            importQuickBtn.Click += (_, _) => ImportChatZipRequested?.Invoke();
            actionsRow.Children.Add(importQuickBtn);
        }
        actionsRow.Children.Add(toggle);

        _subPageHost.Children.Add(BuildDshDetailTop(
            crumbText: fromMore ? "实验性插件" : "插件",
            onBack: () =>
            {
                if (fromMore) OpenMoreExperimental(true);
                else OpenExperimentalPluginDetail(null);
            },
            iconKind: item.Icon,
            trailingActions: actionsRow));

        // 2. detailMain: 20px Medium 标题 + 实验性标签（无冗余绿标签）+ 12px mono 包名 + 14px 简介
        var titleBlock = new TextBlock
        {
            Text = item.Title,
            FontSize = 20,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(titleBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { titleBlock },
        };
        if (item.ShowExperimentalBadge)
            titleRow.Children.Add(new ArcBadge { Content = "实验性", Tone = BadgeTone.Info, VerticalAlignment = VerticalAlignment.Center });

        var pkgCode = new SelectableTextBlock
        {
            Text = meta.PackageName,
            FontSize = 12,
            FontFamily = DshTheme.MonoFont,
        };
        DshTheme.Bind(pkgCode, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

        var descBlock = new TextBlock
        {
            Text = item.Description,
            FontSize = 14,
            LineHeight = 22,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(descBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        _subPageHost.Children.Add(new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 20, 0, 0),
            Children = { titleRow, pkgCode, descBlock },
        });

        // 3. detailSections: margin-top 32px, gap 32px（对齐 DSH PackageDetail）
        var sections = new StackPanel
        {
            Spacing = 32,
            Margin = new Thickness(0, 32, 0, 0),
        };

        // 专属配置表单（仅本身具备配置项的扩展渲染，不强塞多余的「功能说明」卡片）
        if (item.Id == ExperimentalIds.VoiceInput)
        {
            var voicePanel = BuildVoiceInlineConfigPanel();
            AutomationProperties.SetAutomationId(voicePanel, "PluginsExperimentalVoiceDetailConfig");
            sections.Children.Add(BuildDetailSectionBlock("配置", null, voicePanel));
        }
        else if (item.Id == ExperimentalIds.ComputerUse)
        {
            var cuaPanel = BuildCuaPermissionsInlinePanel();
            AutomationProperties.SetAutomationId(cuaPanel, "PluginsExperimentalCuaDetailConfig");
            sections.Children.Add(BuildDetailSectionBlock("权限与授权", null, cuaPanel));
        }
        else if (item.Id == ExperimentalIds.ChatImport)
        {
            var importAction = new ArcButton
            {
                Content = "选择会话 ZIP 文件导入…",
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Left,
                IsEnabled = enabled,
            };
            importAction.Click += (_, _) => ImportChatZipRequested?.Invoke();
            sections.Children.Add(BuildDetailSectionBlock("会话导入", null, new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    MutedLine("上传 DSH / ChatGPT / Claude 导出的会话 ZIP 文件，每段对话会导入为当前工作区中的一个历史会话。"),
                    importAction,
                },
            }));
        }
        else if (item.Id == ExperimentalIds.CustomPluginMarket && enabled)
        {
            var openDiscoverBtn = new ArcButton
            {
                Content = "打开「发现」标签页",
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            openDiscoverBtn.Click += (_, _) => SelectSection(1);
            sections.Children.Add(BuildDetailSectionBlock("插件索引", $"已配置 {_dshIndexes.Count} 个", openDiscoverBtn));
        }
        else if (item.Id == ExperimentalIds.Connectors && enabled)
        {
            var openConnBtn = new ArcButton
            {
                Content = "打开「连接器」标签页",
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            openConnBtn.Click += (_, _) => SelectSection(2);
            sections.Children.Add(BuildDetailSectionBlock("连接器", $"已配置 {_mcpServers.Count} 个 MCP 服务", openConnBtn));
        }
        else if (item.Id == ExperimentalIds.RalphLoop)
        {
            var openLoopBtn = new ArcButton
            {
                Content = "前往 Agent 循环配置",
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            openLoopBtn.Click += (_, _) => OpenBuiltInPluginDetail(SettingsView.BuiltInPluginIds.AgentLoop);
            sections.Children.Add(BuildDetailSectionBlock("关联配置", null, openLoopBtn));
        }

        // 包含的组件（完全复用 DSH 白底细横线样式）
        var compRows = new StackPanel { Spacing = 0 };
        for (var i = 0; i < meta.Components.Length; i++)
        {
            var (compId, compMod, compDesc) = meta.Components[i];
            var isLast = i == meta.Components.Length - 1;
            var dot = new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(999),
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(dot, Border.BackgroundProperty, () => enabled ? DshTheme.Success : DshTheme.LabelTertiary);
            var stateTb = new TextBlock { Text = enabled ? "运行中" : "已关闭", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            DshTheme.Bind(stateTb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var cIcon = BuildRowArtworkBox(LucideIconKind.Component);
            var cTitle = new TextBlock { Text = compId, FontSize = 13.5, FontWeight = FontWeight.Medium };
            DshTheme.Bind(cTitle, TextBlock.ForegroundProperty, () => enabled ? DshTheme.LabelPrimary : DshTheme.LabelSecondary);
            var cDesc = new TextBlock { Text = compDesc, FontSize = 12, TextWrapping = TextWrapping.Wrap };
            DshTheme.Bind(cDesc, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            var cMod = new TextBlock { Text = compMod, FontSize = 11.5, FontFamily = DshTheme.MonoFont };
            DshTheme.Bind(cMod, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            var cMain = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { cTitle, cDesc, cMod } };

            var stateBox = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { dot, stateTb },
            };
            var line = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                ColumnSpacing = 16,
                VerticalAlignment = VerticalAlignment.Center,
            };
            line.Children.Add(PlaceCol(cIcon, 0));
            line.Children.Add(PlaceCol(cMain, 1));
            line.Children.Add(PlaceCol(stateBox, 2));

            var rowWrap = new Border
            {
                Padding = new Thickness(2, 12),
                BorderThickness = isLast ? new Thickness(0) : new Thickness(0, 0, 0, 0.5),
                Background = Brushes.Transparent,
                Child = line,
            };
            DshTheme.Bind(rowWrap, Border.BorderBrushProperty, () => DshTheme.BorderL2);
            compRows.Children.Add(rowWrap);
        }
        var compSummary = enabled
            ? $"共 {meta.Components.Length} 个 · {meta.Components.Length} 运行中"
            : $"共 {meta.Components.Length} 个 · {meta.Components.Length} 已停用";
        sections.Children.Add(BuildDetailSectionBlock("包含的组件", compSummary, compRows));

        // 来源信息（1:1 DSH dl.facts 白底细线）
        sections.Children.Add(BuildDetailSourceSection(
        [
            ("代码来源", "内置", false),
        ]));

        _subPageHost.Children.Add(sections);
    }

    private void RenderInstalledNativePluginDetailPage(string pluginId)
    {
        _subPageHost.Spacing = 0;
        _subPageHost.Children.Clear();
        var item = _snapshot?.AllItems.FirstOrDefault(i => string.Equals(i.Id, pluginId, StringComparison.Ordinal));
        if (item is null)
        {
            OpenInstalledNativePluginDetail(null);
            return;
        }

        Control? trailing = null;
        if (item.CanUnload)
        {
            var capturedId = item.Id;
            var trashIcon = new LucideIcon { Kind = LucideIconKind.Trash2, Size = 13, VerticalAlignment = VerticalAlignment.Center };
            var trashLabel = new TextBlock { Text = "卸载", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            DshTheme.Bind(trashIcon, LucideIcon.ForegroundProperty, () => DshTheme.Danger);
            DshTheme.Bind(trashLabel, TextBlock.ForegroundProperty, () => DshTheme.Danger);
            var unloadBtn = new ArcButton
            {
                Variant = ButtonVariant.Secondary,
                Size = ControlSize.Small,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { trashIcon, trashLabel },
                },
            };
            AutomationProperties.SetAutomationId(unloadBtn, $"NativePluginDetailUnloadButton_{item.Id}");
            unloadBtn.Click += (_, _) => UnloadRequested?.Invoke(capturedId);
            trailing = unloadBtn;
        }

        _subPageHost.Children.Add(BuildDshDetailTop(
            crumbText: "插件",
            onBack: () => OpenInstalledNativePluginDetail(null),
            iconKind: item.Origin == SlotOccupantOrigin.Installed ? LucideIconKind.Puzzle : LucideIconKind.Layers,
            trailingActions: trailing));

        var titleTb = new TextBlock { Text = item.Name, FontSize = 20, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(titleTb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        var idTb = new SelectableTextBlock { Text = item.Id, FontSize = 12, FontFamily = DshTheme.MonoFont };
        DshTheme.Bind(idTb, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        var descTb = new TextBlock { Text = $"挂载槽位：{item.SlotSummary}", FontSize = 14, LineHeight = 22, TextWrapping = TextWrapping.Wrap };
        DshTheme.Bind(descTb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        _subPageHost.Children.Add(new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 20, 0, 0),
            Children = { titleTb, idTb, descTb },
        });

        var sections = new StackPanel
        {
            Spacing = 32,
            Margin = new Thickness(0, 32, 0, 0),
            Children =
            {
                BuildDetailSourceSection(
                [
                    ("代码来源", string.IsNullOrWhiteSpace(item.SourceLabel) ? "本地插件目录" : item.SourceLabel!, true),
                    ("扩展标识", item.Id, true),
                ]),
            },
        };
        _subPageHost.Children.Add(sections);
    }

    private static Control BuildDetailSectionBlock(string title, string? countText, Control body)
    {
        // 1:1 对齐 DSH .detailSection + .sectionHead: title 14px Medium + 10px gap + count 12px LabelSecondary（左起基线对齐）
        var h = new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        DshTheme.Bind(h, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var head = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Bottom,
            Children = { h },
        };
        if (!string.IsNullOrWhiteSpace(countText))
        {
            var c = new TextBlock
            {
                Text = countText,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 1),
            };
            DshTheme.Bind(c, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            head.Children.Add(c);
        }

        return new StackPanel
        {
            Spacing = 12,
            Children = { head, body },
        };
    }

    private static Control BuildDetailSourceSection(IReadOnlyList<(string Label, string Value, bool Monospace)> facts)
    {
        // 1:1 对齐 DSH .facts: 直接铺在页面底色上（无灰盒子），每行 min-height 44px, padding 8px 2px, 底边 0.5px solid border-l2
        // 左列 dt 13px LabelSecondary，右列 dd 右对齐（code 值套浅底 4px 圆角 12px mono 胶囊）
        var stack = new StackPanel { Spacing = 0 };
        foreach (var (label, value, mono) in facts)
        {
            var dt = new TextBlock
            {
                Text = label,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(dt, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            Control ddControl;
            if (mono)
            {
                var codeText = new SelectableTextBlock
                {
                    Text = value,
                    FontSize = 12,
                    FontFamily = DshTheme.MonoFont,
                    TextWrapping = TextWrapping.Wrap,
                };
                DshTheme.Bind(codeText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 2),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = codeText,
                };
                DshTheme.Bind(pill, Border.BackgroundProperty, () => DshTheme.Layer3);
                ddControl = pill;
            }
            else
            {
                var valTb = new SelectableTextBlock
                {
                    Text = value,
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(valTb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
                ddControl = valTb;
            }

            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = 16,
                MinHeight = 44,
                VerticalAlignment = VerticalAlignment.Center,
            };
            rowGrid.Children.Add(PlaceCol(dt, 0));
            rowGrid.Children.Add(PlaceCol(ddControl, 1));

            var rowBorder = new Border
            {
                Padding = new Thickness(2, 8),
                BorderThickness = new Thickness(0, 0, 0, 0.5),
                Background = Brushes.Transparent,
                Child = rowGrid,
            };
            DshTheme.Bind(rowBorder, Border.BorderBrushProperty, () => DshTheme.BorderL2);
            stack.Children.Add(rowBorder);
        }

        return BuildDetailSectionBlock("来源信息", null, stack);
    }

    private sealed record ExperimentalDetailMeta(
        string PackageName,
        string UsageGuide,
        string? Prerequisite,
        (string ComponentId, string ModuleName, string Description)[] Components);

    private static ExperimentalDetailMeta ResolveExperimentalDetailMeta(string id) => id switch
    {
        ExperimentalIds.VoiceInput => new(
            "@deepseek-ai/dsh-voice-input",
            "启用后在输入框右侧显示麦克风录音按钮，支持本地 Apple Speech、SenseVoice ONNX 离线模型以及云端 Whisper API 三种语音转写引擎。",
            "首次录音需授予 macOS 麦克风权限；使用系统语音识别需授予语音识别权限。",
            [
                ("voice-composer-trigger", "dsh-voice-input/composer", "输入框右侧录音与实时波形控制条"),
                ("voice-transcriber", "dsh-voice-input/runtime", "本地 SenseVoice / Apple Speech / 云端 Whisper 转写服务"),
            ]),
        ExperimentalIds.ReadAloud => new(
            "@deepseek-ai/dsh-read-aloud",
            "启用后在每条已完成的助手回复尾行新增「朗读回复」按钮，点击即可调用系统原生语音引擎播报正文，再次点击停止。",
            null,
            [
                ("read-aloud-action", "dsh-read-aloud/message-action", "助手消息尾行朗读按钮与语音播报控制器"),
            ]),
        ExperimentalIds.CustomPluginMarket => new(
            "@deepseek-ai/dsh-plugin-market",
            "在插件页顶栏挂载「发现」标签页，支持添加 DSH format:1 插件索引源（HTTPS JSON 或 Git 仓库），支持模糊搜索、版本历史查看与安全确认安装。",
            null,
            [
                ("discover-tab", "dsh-plugin-market/ui", "插件页「发现」标签页与索引源管理"),
                ("market-service", "dsh-plugin-market/host", "format:1 索引拉取、搜索与详情服务"),
            ]),
        ExperimentalIds.AutoReview => new(
            "@deepseek-ai/dsh-auto-review",
            "在输入框权限选择器中增加「自动审查」模式：每次工具调用前先由模型按安全策略审查，低风险只读操作自动放行，高风险或写操作自动转交人工审批卡。",
            null,
            [
                ("auto-review-preset", "dsh-auto-review/permission", "权限选择器「自动审查」模式与预审拦截器"),
            ]),
        ExperimentalIds.ForgeWorktree => new(
            "@deepseek-ai/dsh-forge-worktree",
            "在右栏提供变更请求与 Git 工作树追踪：查看当前仓库本地改动、创建隔离 worktree 并关联 GitHub PR / GitLab MR 状态与评审意见。",
            "GitHub PR 需要本机安装并登录 gh CLI；GitLab MR 需要本机安装并登录 glab CLI。",
            [
                ("forge-panel", "dsh-forge-worktree/dock", "右栏变更与 Worktree 追踪视图"),
                ("git-worktree-tools", "dsh-forge-worktree/tools", "工作树隔离与 PR/MR 检查集成"),
            ]),
        ExperimentalIds.Connectors => new(
            "@deepseek-ai/dsh-connectors",
            "在插件页顶栏新增「连接器」标签页，集中增删改查 MCP（Model Context Protocol）服务，实时将外部 MCP 工具挂载到智能体会话中。",
            null,
            [
                ("connectors-tab", "dsh-connectors/ui", "插件页「连接器」标签页与表单"),
                ("mcp-bridge", "dsh-connectors/mcp-runtime", "MCP stdio / SSE 客户端桥接器"),
            ]),
        ExperimentalIds.InspectorProfile => new(
            "@deepseek-ai/dsh-inspector-profile",
            "面向调试与性能分析：在会话顶部「轨迹」与诊断面板展示每轮/每步的上下文构成、耗时分解、缓存命中与工具执行成本。",
            null,
            [
                ("trajectory-inspector", "dsh-inspector-profile/ui", "轨迹时间线与每步遥测诊断视图"),
            ]),
        ExperimentalIds.ComputerUse => new(
            "@deepseek-ai/dsh-cua-bundle",
            "启用后为智能体注册桌面视觉观察与键鼠自动化操作工具，可在受控应用范围内执行点击、输入、快捷键与截屏验证。",
            "macOS 需在「系统设置 → 隐私与安全性」中授予辅助功能与屏幕录制权限。",
            [
                ("cua-tools", "dsh-cua-bundle/tools", "屏幕截屏与键鼠自动化执行工具集"),
                ("cua-permission-guard", "dsh-cua-bundle/guard", "应用白名单授权与系统权限检测"),
            ]),
        ExperimentalIds.Timeline => new(
            "@deepseek-ai/dsh-timeline",
            "在复杂长程任务中启用结构化任务树与阶段进度展示，帮助持续跟踪多步骤目标推进与里程碑达成。",
            null,
            [
                ("timeline-tracker", "dsh-timeline/runtime", "长程任务树与阶段进度跟踪器"),
            ]),
        ExperimentalIds.PersistentTerminal => new(
            "@deepseek-ai/dsh-persistent-terminal",
            "在会话内保持持久化伪终端进程：智能体在多轮工具调用间共享同一 Shell 环境（支持运行开发服务器、REPL 与交互式命令），你也可以随时在右栏终端直接键入接管。",
            null,
            [
                ("persistent-pty", "dsh-persistent-terminal/pty", "跨轮次持久化 PTY 会话管理器"),
                ("terminal-dock-tab", "dsh-persistent-terminal/dock", "右栏实时交互终端面板"),
            ]),
        ExperimentalIds.CotTranslation => new(
            "@deepseek-ai/dsh-cot-translation",
            "当模型输出外语思考过程时，展开「思考」区块可自动翻译为当前界面语言，并支持一键在译文与原文之间切换。",
            null,
            [
                ("cot-translator", "dsh-cot-translation/service", "思考过程按需翻译服务与原文切换"),
            ]),
        ExperimentalIds.SessionSearch => new(
            "@deepseek-ai/dsh-session-search",
            "允许智能体在同工作区的历史会话记录中进行检索与召回，快速定位过往排查结论、命令记录与决策上下文。",
            null,
            [
                ("session-search-tool", "dsh-session-search/tool", "跨历史会话检索与上下文召回工具"),
            ]),
        ExperimentalIds.SessionTitles => new(
            "@deepseek-ai/dsh-session-titles",
            "根据多轮对话演进自动提炼并更新会话标题，而非永远停留在首条消息的前几个字。",
            null,
            [
                ("auto-title-updater", "dsh-session-titles/hook", "多轮会话主题摘要与标题更新器"),
            ]),
        ExperimentalIds.BadgeSkill => new(
            "@deepseek-ai/dsh-badge-skill",
            "为智能体注入项目徽章技能规范，便于在 README、发布说明或 PR 中生成风格统一的构建/状态徽章。",
            null,
            [
                ("badge-skill-provider", "dsh-badge-skill/skill", "内置徽章生成技能与模板"),
            ]),
        ExperimentalIds.RalphLoop => new(
            "@deepseek-ai/dsh-ralph-loop",
            "启用自主迭代循环（Ralph Loop）工具：针对明确目标自动分轮推进、验证结果并在达成或受阻时回报。",
            null,
            [
                ("ralph-loop-tool", "dsh-ralph-loop/tool", "长程目标自动循环执行工具"),
            ]),
        ExperimentalIds.ChatImport => new(
            "@deepseek-ai/dsh-chat-import",
            "启用后在侧栏「新会话」旁及本插件详情页提供会话 ZIP 导入入口，将外部历史对话批量导入为当前工作区的可继续会话。",
            null,
            [
                ("chat-import-action", "dsh-chat-import/ui", "侧栏与插件页 ZIP 导入入口"),
                ("chat-import-parser", "dsh-chat-import/host", "ZIP / JSONL 会话解析与重建服务"),
            ]),
        ExperimentalIds.OfficePreview => new(
            "@deepseek-ai/dsh-office-preview",
            "在右栏文档预览区启用原生 Office 文档（Word / Excel / PowerPoint）只读解析与预览能力。",
            null,
            [
                ("office-preview-renderer", "dsh-office-preview/viewer", "右栏 Office 文档只读渲染器"),
            ]),
        ExperimentalIds.SubagentCodex => new(
            "@deepseek-ai/dsh-subagent-codex",
            "允许主智能体通过子智能体机制委派任务给本机 Codex CLI，复用 Codex 原生登录认证与模型配置。",
            "需要本机已安装并登录 codex CLI。",
            [
                ("subagent-codex-runner", "dsh-subagent-codex/runner", "Codex CLI 子智能体执行适配器"),
            ]),
        ExperimentalIds.SubagentClaudeCode => new(
            "@deepseek-ai/dsh-subagent-claude-code",
            "允许主智能体通过子智能体机制委派任务给本机 Claude Code CLI，复用原生认证与工作区配置。",
            "需要本机已安装并登录 claude CLI。",
            [
                ("subagent-claude-runner", "dsh-subagent-claude-code/runner", "Claude Code CLI 子智能体执行适配器"),
            ]),
        _ => new(
            $"@deepseek-ai/dsh-{id}",
            "官方内置实验性扩展，开启开关后立即生效。",
            null,
            [(id, $"dsh/{id}", "官方内置实验性扩展模块")]),
    };

    // ── 工具方法 ────────────────────────────────────────────────

    private static Border WrapCard(Control child)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12),
            Child = child,
        };
        DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return card;
    }

    private static string ShortLabel(string label)
    {
        var idx = label.IndexOf('（');
        return idx > 0 ? label[..idx] : label;
    }

    private static TextBlock MutedLine(string text)
    {
        var tb = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        return tb;
    }

    private static TextBlock Body(string text) => new()
    {
        Text = text,
        FontSize = 12.5,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static T PlaceCol<T>(T control, int col) where T : Control
    {
        Grid.SetColumn(control, col);
        return control;
    }
}
