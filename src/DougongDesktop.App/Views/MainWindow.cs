using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using DougongDesktop.App.Services;
using DougongDesktop.App.Shell;
using DougongDesktop.Ipc;
using IpcToolCallItem = DougongDesktop.Ipc.ToolCallItem;
using IpcToolCallStatus = DougongDesktop.Ipc.ToolCallStatus;
using IpcFeedbackRating = DougongDesktop.Ipc.FeedbackRating;
using DougongDesktop.Ui.Core;
using TKCode.Arc;

namespace DougongDesktop.App.Views;

/// <summary>
/// 主窗口：装配 AppShell 并注册内置占位内容。
/// </summary>
/// <remarks>
/// <b>内置内容也走 slot 注册</b>——不是直接塞进布局。这样关掉某块 = 该 slot 空着，
/// 将来换成 UI 插件时也不用改外壳。P3b 只不过是把"注册者"从这段代码换成外部程序集。
/// </remarks>
public sealed class MainWindow : TKCode.Arc.ArcWindow
{
    private readonly SlotRegistry _slots = new();
    private readonly ContextMenuRegistry _contextMenus = new();
    private readonly AppShellViewModel _vm = new();

    /// <summary>
    /// 等待会话建立后要发送的第一条消息。
    /// </summary>
    /// <remarks>
    /// 新建会话时正文要先挂起：会话 Id 由服务端生成并随
    /// <c>SessionOpenedEvent</c> 回来，在那之前发不出回合。
    /// </remarks>
    private readonly Dictionary<string, (string Text, string? Skill, IReadOnlyList<string>? Attachments)> _pendingFirstMessages = new();
    private string? _selectedCreateRequest;

    /// <summary>
    /// 排队等待显示的审批。
    /// </summary>
    /// <remarks>
    /// 引擎侧审批是串行的（同一会话不能并发回合），所以队列里通常最多一条。
    /// 队列存在只是为了不丢请求——丢了就是"静默卡死"。
    /// </remarks>
    private readonly Queue<ApprovalRequest> _approvalQueue = new();

    /// <summary>命令面板的占位者 Id（不进 <see cref="BuiltInModules.All"/>，见注册处注释）。</summary>
    private const string CommandPaletteSlug = "builtin.command-palette";

    /// <summary>当前命令面板实例，供诊断确认它真的建出来了。</summary>
    private TKCode.Arc.CommandPaletteDialog? _commandPalette;

    /// <summary>外壳实例。构造后不为 null。</summary>
    private AppShell Shell { get; } = null!;
    private readonly EngineClient _engine = new(
        log: msg => Console.Error.WriteLine($"[ui] {msg}"),
        dispatch: callback =>
        {
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) callback();
            else Avalonia.Threading.Dispatcher.UIThread.Post(callback);
        });
    private readonly Dictionary<string, IDisposable> _handles = new(StringComparer.Ordinal);
    private string? _connectionDetail;

    /// <summary>当前连接状态。设置页要把它翻成中文再显示。</summary>
    private EngineConnectionState? _connectionState;
    private string? _selectedSessionId;
    private string? _displayedSnapshotId;
    private string? _fileNavigationRequest;
    private int? _pendingPreviewLine;
    private int? _pendingPreviewColumn;
    private readonly Dictionary<string, WorkspaceChangedEvent> _sessionChanges = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UsageReportedEvent> _sessionUsage = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<TurnUsageInfo>> _sessionTurnUsages = new(StringComparer.Ordinal);
    private IReadOnlyList<MemoryEntryInfo> _lastMemories = [];
    private IReadOnlyList<McpServerConfig> _lastMcpServers = [];
    private ProjectMemoriesEvent? _lastProjectMemories;
    private TaskHandoffsEvent? _lastHandoffs;
    private readonly HashSet<string> _pendingHandoffCreates = new(StringComparer.Ordinal);
    private IReadOnlyList<ScheduledTaskInfo> _lastScheduledTasks = [];
    private IReadOnlyList<AgentPresetInfo> _lastAgentPresets = [];
    private BuiltInPluginsConfigSnapshot? _lastBuiltInPluginsConfig;
    private AutomationTasksView? _tasksView;
    private const string TextPromptModalSlug = "builtin.prompt.modal";
    private const string ToastOverlaySlug = "builtin.toast.overlay";
    private const string FeedbackModalSlug = "builtin.feedback.modal";
    private const string ExportLogModalSlug = "builtin.export-log.modal";
    private readonly DshToastOverlay _toastOverlay = new();
    private readonly SidebarWorkspaceSearchController _sidebarSearchController = new();
    private (TextBlock Title, TextBlock Description)? _exportLogModal;
    private IReadOnlyList<SessionSummary>? _currentSessions;
    private readonly ConversationView _conversation = new();

    /// <summary>右栏 dock（P7）。</summary>
    private readonly RightDock _rightDock = new();

    /// <summary>会话轨迹聚合仓库（P8d D4），按轮次把实时事件投影给右栏 Trajectory tab。</summary>
    private readonly TrajectorySessionStore _trajectory = new();

    /// <summary>工作区选择器唯一 owner（P8d D1）：空白 Hero 与侧栏共用同一份状态。</summary>
    private readonly WorkspacePickerOwner _workspaceOwner = new();

    /// <summary>设置面板（P8c），惰性构建——不进设置页就不该付构造成本。</summary>
    private SettingsView? _settingsView;

    /// <summary>设置居中模态弹窗（对齐 dsh 桌面端弹窗形态，挂在 shell.overlay）。</summary>
    private SettingsModalOverlay? _settingsModal;
    private const string SettingsModalSlug = "builtin.settings-modal";

    /// <summary>最近一次引擎返回的提供商与子智能体配置快照。</summary>
    private ProviderConfigSnapshot? _lastProviderConfig;

    /// <summary>插件管理面板（P8e E1），惰性构建。</summary>
    private PluginsView? _pluginsView;

    /// <summary>最近一次 UI 插件扫描诊断结果（供插件管理页展示）。</summary>
    private IReadOnlyList<ExtensionLoadResult> _lastPluginResults = [];

    /// <summary>当前生效的 UI 插件扫描目录与来源说明。</summary>
    private string? _activePluginDir;
    private string _pluginDirSource = "未配置";
    private FileSystemWatcher? _uiPluginDirWatcher;
    private Avalonia.Threading.DispatcherTimer? _uiPluginReloadDebounce;
    private bool _suppressPluginDirWatch;

    /// <summary>NuGet Flat Container 插件安装器与市场检索客户端（P8e E2/E3）。</summary>
    private readonly NuGetPluginInstaller _pluginInstaller = new(activate: action => Avalonia.Threading.Dispatcher.UIThread.Invoke(action));
    private readonly PluginMarketplaceClient _pluginMarketplace;
    private CancellationTokenSource? _marketplaceSearchCts;

    /// <summary>已发现的 Skill 清单（用于 `/` 斜杠命令补全与调用卡片，P8d D7）。</summary>
    private IReadOnlyList<SkillInfo> _discoveredSkills = [];

    /// <summary>
    /// 最近一次的模型目录。
    /// </summary>
    /// <remarks>
    /// <b>必须缓存</b>：<c>models/list</c> 在连接后立刻返回，而设置页是惰性构建的。
    /// 用户完全可能先看会话、过一会儿才点开设置——那时事件早就过去了。
    /// 不缓存的话设置页会一直显示"—"，看起来像"引擎没报目录"。
    /// </remarks>
    private (IReadOnlyList<ModelInfo> Models, IReadOnlyList<string> Providers, string? Current)? _lastCatalog;

    /// <summary>最近一次的权限预设状态。</summary>
    /// <remarks>
    /// <b>同样要缓存</b>：<c>permission/listed</c> 在连接后立刻返回，
    /// 而设置页是惰性构建的。不缓存的话，用户先看会话再点设置会看到空下拉。
    /// </remarks>
    private PermissionPresetState? _lastPermissionState;

    private readonly UiExtensionLoader _uiPlugins;

    /// <summary>
    /// 架构守卫的条数，只用于设置页的"诊断"分区展示。
    /// </summary>
    /// <remarks>
    /// <b>为什么写死而不是运行时统计</b>：检查工程不引用 App（守分层），
    /// App 也拿不到它的结果。这个数字只是给用户看的"确实有守卫在跑"，
    /// 精确性不影响功能。**但它会随检查数变化**——改检查数时这里要同步，
    /// `settingsDiagnosticsReportsCheckCount` 那条无头检查会盯着。
    /// </remarks>
    private const int ArchitectureCheckCount = 99;

    public MainWindow()
    {
        Title = "Dougong Desktop";
        Width = 1280;
        Height = 820;

        // 扩展客户区：让原生标题栏消失，改由 AppShell 自绘 40px 那条。
        //
        // **为什么不用原生标题栏**：Windows 原生标题栏的颜色由 DWM 管，
        // Avalonia 没有着色 API。dsh 是 Electron，能用 titleBarOverlay 把
        // 标题栏设成与侧栏同色；我们不扩展客户区就只能留一条系统灰，
        // 与侧栏的 #F9FAFB 明显不同——那正是"看起来不像"的第一眼来源。
        //
        // 代价：窗口按钮（最小化/最大化/关闭）要自己画。
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = Ui.Core.Columns.TitlebarHeight;

        // **macOS 不显示那条独立标题栏**——照 dsh 的 `hiddenInset` 形态。
        //
        // dsh 在 macOS 上设的是（apps/desktop/src/main.ts:279-287）：
        //   titleBarStyle: 'hiddenInset'
        //   trafficLightPosition: { x: 16, y: 18 }
        //   vibrancy: 'sidebar'
        // 也就是说交通灯**嵌在侧栏内部**，窗口顶部没有一条独立的标题行，
        // 内容直接从顶端开始。而 Windows 是 `titleBarStyle: 'hidden'` +
        // `titleBarOverlay`（同文件 273-277），那条 40px caption 是 Windows 专有的。
        //
        // 我们此前在 macOS 上也画了那条 40px 标题栏，于是：
        // ①多出一行把内容整体下推，窗口显得局促（用户反馈"小窗口"）；
        // ②那行还写着「Dougong Desktop」，而 dsh 的 macOS 窗口没有标题文字。
        //
        // 关掉后 ArcWindow 的内容会顶到窗口顶部，同时窗口仍可拖拽/双击最大化
        // （`ArcWindow.IsTitleBarVisible` 的文档：without it the content reaches
        // the top of the window, which still extends into the decorations）。
        // 交通灯的让位改由侧栏顶部内边距承担，见 AppShell 的 SidebarTopInset。
        if (OperatingSystem.IsMacOS())
        {
            // 仅隐藏标题栏绘制，保留窗口无障碍标题与系统窗口菜单名称
            IsTitleBarVisible = false;
        }

        // 窗口图标用真实品牌资源（品牌规格：纯黑白，无渐变），用完释放流
        using (var iconStream = Avalonia.Platform.AssetLoader.Open(
            new Uri("avares://DougongDesktop.App/Assets/dougong.ico")))
        {
            Icon = new Avalonia.Controls.WindowIcon(iconStream);
        }

        // 页面底色响应式绑定 dsh bg-base，切浅/深主题自动重绘
        DshTheme.Bind(this, BackgroundProperty, () => DshTheme.PageBackground);

        // 毛玻璃：dsh 的 macOS 侧边栏是半透明叠加窗口 vibrancy。
        // Avalonia 12 有 AcrylicBlur（Windows）/Blur/Mica，先按能力降级声明；
        // 实际生效的级别在 Opened 里读 TransparencyLevel 确认，
        // 拿不到时退化为不透明——不能假设某个平台支持。
        TransparencyLevelHint =
        [
            WindowTransparencyLevel.AcrylicBlur,
            WindowTransparencyLevel.Blur,
            WindowTransparencyLevel.None,
        ];
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        AppShell.DeclareSlots(_slots);
        _rightDock.BindPluginSlot(_slots);
        _rightDock.BindContextMenus(_contextMenus);
        _conversation.BindContextMenus(_contextMenus);
        RegisterBuiltInContextMenus();
        // 带诊断日志：uiPlugin 的 register/build/render 三段耗时写 diagnostics.jsonl。
        // P3b 台账 #5 要求的埋点——第三方插件涌入前才拿得到这份数据。
        _uiPlugins = new UiExtensionLoader(
            _slots,
            msg => Console.Error.WriteLine(msg),
            new DiagnosticsLog(),
            _contextMenus);
        _pluginMarketplace = new PluginMarketplaceClient(installer: _pluginInstaller);
        RegisterBuiltInModules();

        var shell = new AppShell(_slots, _vm);
        Content = shell;
        Shell = shell;
        shell.NewSessionRequested += () => OnSidebarSelect(SidebarView.NewSessionKey);
        shell.TitlebarActionRequested += OnTitlebarActionRequested;
        shell.SidebarHiddenChanged += hidden =>
            _conversation.SetLeadingChromeInset(OperatingSystem.IsMacOS() && hidden ? 148 : 0);
        shell.RightbarVisibilityChanged += open => _conversation.SetRightbarOpen(open);
        shell.RightbarMaximizedChanged += max => _rightDock.SetMaximized(max);
        _rightDock.MaximizeToggleRequested += () => shell.ToggleRightbarMaximized();

        // 对齐 dsh 桌面端：默认空白启动时右栏收起且内容停在「🧭 开始」启动器；
        // 仅在专项右栏自检模式下自动展开。
        var autoExpandRightbar = Environment.GetEnvironmentVariable("DOUGONG_UI_DOCK") is "1"
            || Environment.GetEnvironmentVariable("DOUGONG_UI_TERMINAL") is "1"
            || Environment.GetEnvironmentVariable("DOUGONG_UI_BROWSER") is "1"
            || Environment.GetEnvironmentVariable("DOUGONG_UI_DELIVERABLE") is "1";
        if (!autoExpandRightbar)
        {
            _rightDock.ShowStartLauncher(clearOpenTabs: true);
            shell.SetRightbarVisible(false);
        }

        // 恢复上次关闭时的窗口几何尺寸、位置与最大化状态
        RestoreWindowGeometry(shell.Settings);
        Closing += (_, _) => SaveCurrentWindowGeometry();

        // macOS 原生顶部菜单栏（文件 / 编辑 / 视图）
        if (OperatingSystem.IsMacOS())
            InstallMacNativeMenu();

        // 全局拖拽本地文件到窗口 → 自动作为附件加入输入区
        Avalonia.Input.DragDrop.SetAllowDrop(this, true);
        Avalonia.Input.DragDrop.AddDragOverHandler(this, OnWindowDragOver);
        Avalonia.Input.DragDrop.AddDragLeaveHandler(this, OnWindowDragLeave);
        Avalonia.Input.DragDrop.AddDropHandler(this, OnWindowDrop);

        // 启动时立刻恢复持久化主题外观、减弱动效与工作详情策略（不等用户打开设置页才生效）
        if (!string.IsNullOrWhiteSpace(shell.Settings.ThemeAppearance))
            DshTheme.ApplyAppearance(shell.Settings.ThemeAppearance);
        DshMotion.ReducedMotion = shell.Settings.ReducedMotion == true;

        _conversation.SetPresentation(ChatPresentation.Resolve(
            ChatPresentation.ParseMode(shell.Settings.TranscriptView),
            ChatPresentation.ParseTiming(shell.Settings.CollapseTiming),
            ChatPresentation.ParseReplies(shell.Settings.FoldedReplies)));

        // 全局快捷键：与命令面板标示的 ⌘/Ctrl+N、⌘/Ctrl+,、⌘/Ctrl+B 对齐，并支持 Esc 退出预览/子页面
        KeyDown += OnWindowKeyDown;

        // P8d D1 + DSH WorkspaceBrowser：工作区、分组/排序/归档筛选与置顶/归档集合全部从 AppSettings 恢复
        var initialWorkspace = shell.Settings.ActiveWorkspace
            ?? Environment.GetEnvironmentVariable("DOUGONG_WORKSPACE")
            ?? WorkspaceCatalog.EnsureDefaultWorkspacePath();
        _workspaceOwner.Initialize(
            activeWorkspace: initialWorkspace,
            recentWorkspaces: shell.Settings.RecentWorkspaces,
            listMode: WorkspaceCatalog.ParseMode(shell.Settings.SessionListMode),
            isReady: false,
            orderBy: WorkspaceCatalog.ParseOrderBy(shell.Settings.SessionOrderBy),
            archivedFilter: WorkspaceCatalog.ParseArchivedFilter(shell.Settings.ArchivedFilter),
            pinnedSessionIds: shell.Settings.PinnedSessionIds,
            archivedSessionIds: shell.Settings.ArchivedSessionIds,
            manualSessionOrder: shell.Settings.ManualSessionOrder,
            workspaceTitles: shell.Settings.WorkspaceTitles,
            deletedWorkspaces: shell.Settings.DeletedWorkspaces);

        // 挂载全局 DSH 悬浮 Toast 覆盖层（仅胶囊自身命中测试，不阻挡任何点击）
        _handles[ToastOverlaySlug] = _slots.Register(ReservedSlots.Overlay, new SlotOccupant(
            ToastOverlaySlug,
            Priority: 220,
            MakeTemplate(() => _toastOverlay))
        {
            Origin = SlotOccupantOrigin.BuiltIn,
        });

        _conversation.AttachWorkspacePicker(_workspaceOwner);
        _workspaceOwner.WorkspaceChanged += OnWorkspaceChanged;
        _workspaceOwner.ViewPreferencesChanged += OnWorkspaceViewPreferencesChanged;
        _workspaceOwner.DirectoryFlowRequested += _surface => _ = PickWorkspaceDirectoryAsync();
        _sidebarSearchController.HostSearchRequested += query => _ = RequestSearchSessionsAsync(query);
        _sidebarSearchController.ArchivedSessionBlocked += _ =>
            ShowToast("已归档对话暂时无法查看，请取消归档后查看", DshToastTone.Warning);
        _sidebarSearchController.ResetArchivedFilterRequested += RefreshSidebar;
        RefreshSidebar();


        // 标题栏左侧内容注入 ArcWindow 的 TitleBar。
        // 必须在这里做：AppShell 构造时才 BuildTitlebar() 生成内容，
        // 而 ArcWindow.TitleBar 在基类构造时就有了。
        if (TitleBar is { } bar && shell.TitlebarContent is { } left)
            bar.LeftContent = left;

        // 输入区 → 引擎。三段式：确保有会话 → 发回合 → 把本地消息先显示出来
        _conversation.QuestionResponded += response => _ = RespondUserQuestionAsync(response);
        _conversation.MessageSubmittedWithAttachments += (text, attachments) =>
            _ = SubmitAsync(text, userSkill: null, attachments: attachments);

        // 斜杠命令：/ 开头能选的是"全局动作" + 已发现的 Skill（P8d D7）
        _conversation.Composer.SetCommands(BuildSlashCommands());
        _conversation.Composer.CommandWithTextInvoked += RunSlashCommandWithText;
        _conversation.Composer.FeedbackCommandRequested += ShowSessionFeedbackModal;
        _conversation.Composer.ExportLogCommandRequested += () => _ = RequestExportSessionLogAsync();
        _conversation.Composer.FilesPicked += count =>
        {
            if (count > 0) ShowToast($"已添加 {count} 个附件");
        };
        _conversation.Composer.GoalActionRequested += action => _ = SendGoalActionAsync(action);
        _conversation.Composer.GoalEditRequested += goal => OpenGoalPromptModal(goal);
        _conversation.BackgroundTasks.RefreshRequested += () => _ = RequestJobsListAsync();
        _conversation.BackgroundTasks.OutputPollRequested += (jobId, cursor) => _ = RequestJobOutputAsync(jobId, cursor);
        _conversation.BackgroundTasks.StopRequested += jobId => _ = StopJobAsync(jobId);
        _conversation.Deliverables.OpenFileRequested += path =>
        {
            shell.SetRightbarVisible(true);
            _ = RequestFilePreviewAsync(path);
        };
        _conversation.Deliverables.InspectDiffRequested += file =>
        {
            shell.SetRightbarVisible(true);
            _rightDock.OpenFileDiff(file);
        };
        _conversation.DeliveredFileOpenRequested += path =>
        {
            shell.SetRightbarVisible(true);
            _ = RequestFilePreviewAsync(path);
        };
        _conversation.PlanReviewApproved += approvedPlan =>
        {
            var prompt = string.IsNullOrWhiteSpace(approvedPlan)
                ? "已批准上述实施计划，请按照计划开始执行。"
                : $"已批准上述实施计划，请按照以下确认后的步骤开始执行：\n\n{approvedPlan}";
            _ = SubmitAsync(prompt);
        };
        _conversation.PlanReviewRevisionRequested += _ =>
        {
            _conversation.Composer.SetText("关于刚才的计划，请调整以下内容：");
            _conversation.Composer.FocusInput();
        };

        // 用户在 composer 里换了模型：携带 ProviderId 发 provider/update 持久化并热切换（支持跨提供商）。
        _conversation.Composer.ModelChangedWithProvider += (modelId, providerId) =>
            _ = SendModelSwitchAsync(modelId, providerId);
        _conversation.Composer.SetReasoningEffort(shell.Settings.ReasoningEffort);
        _conversation.Composer.EffortChanged += effort =>
        {
            var key = Composer.EffortToKey(effort);
            shell.SaveReasoningEffort(key);
            _ = SendBuiltInPluginsUpdateAsync(new UpdateBuiltInPluginsConfigCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ReasoningEffort = key ?? string.Empty,
            });
        };
        _conversation.Composer.SetAgentTeamMode(shell.Settings.AgentTeamEnabled ?? false);
        _conversation.Composer.AgentTeamModeChanged += enabled =>
        {
            shell.SaveAgentTeamEnabled(enabled);
            _ = SendBuiltInPluginsUpdateAsync(new UpdateBuiltInPluginsConfigCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                AgentTeamEnabled = enabled,
            });
        };
        _conversation.Composer.ConfigureModelsRequested += () => OpenSettingsModal(sectionIndex: 1);
        _conversation.Composer.PermissionPresetRequested += key => _ = SendPermissionSwitchAsync(key);
        _conversation.AgentPresetSelected += id => _ = SendActivateAgentPresetAsync(id);
        _conversation.StopRequested += () => _ = StopTurnAsync();

        // 中间会话顶栏「…」菜单与「编队」Tab 真实动作接线（1:1 对齐 DSH sessionHeader）
        _conversation.OpenInAppTargetsProvider = () => OpenInAppService.DetectInstalledTargets();
        _conversation.OpenInAppRequested += OpenWorkspaceInApp;
        _conversation.CopySessionMarkdownRequested += md =>
            Console.Error.WriteLine($"[ui] 已复制会话为 Markdown（{md.Length} 字符）。");
        _conversation.CopySessionMarkdownCompleted += ok =>
            ShowToast(
                ok ? "Session 已复制为 Markdown" : "无法写入剪贴板，请检查剪贴板权限后重试",
                ok ? DshToastTone.Success : DshToastTone.Warning);
        _conversation.ExportSessionLogRequested += () => _ = RequestExportSessionLogAsync();
        _conversation.SessionFeedbackRequested += ShowSessionFeedbackModal;
        _conversation.ContextTabActivated += () => _ = RequestDshContextSnapshotAsync();
        _conversation.FleetTabActivated += () => _ = RequestSubagentsListAsync();
        void OpenPluginMarketplace()
        {
            _vm.ActivePanel = "plugins";
            _pluginsView?.SelectSection(1);
        }

        void StartCreatePluginFlow(string prompt)
        {
            _vm.ActivePanel = ReservedSlots.Conversation;
            _conversation.SelectSessionTab(ConversationView.SessionTabs.Chat);
            _ = SendActivateAgentPresetAsync("builtin-creator");
            _conversation.Composer.SetText(prompt);
            _conversation.Composer.FocusInput();
        }

        _conversation.BrowsePluginsRequested += OpenPluginMarketplace;
        _conversation.CreateViewPluginRequested += () => StartCreatePluginFlow("创建一个 DSH 会话视图插件。");
        _rightDock.BrowsePluginsRequested += OpenPluginMarketplace;
        _rightDock.CreatePluginRequested += () => StartCreatePluginFlow("创建一个 DSH 右侧栏工具插件。");
        _conversation.FleetView.RefreshRequested += () => _ = RequestSubagentsListAsync();
        _conversation.FleetView.CancelSubagentRequested += id => _ = SendCancelSubagentAsync(id);
        _conversation.FleetView.TakeSubagentResultRequested += id => _ = SendTakeSubagentResultAsync(id);

        // 右栏：点目录进入、点文件经 fs/read 在右栏内预览（P8e E7）、刷新/访达/终端/@ 引用
        _rightDock.WorkingDirectory = _workspaceOwner.ActiveWorkspace ?? WorkspaceCatalog.EnsureDefaultWorkspacePath();
        _rightDock.TaskContext.Requested += command => _ = SendTaskContextAsync(command);
        _rightDock.DirectoryRequested += path => _ = RequestDirectoryAsync(path);
        _rightDock.DirectoryUpRequested += path => _ = RequestDirectoryAsync(path);
        _rightDock.RefreshDirectoryRequested += path => _ = RequestDirectoryAsync(path);
        _rightDock.RevealDirectoryInOsRequested += RevealWorkspaceDirectoryInOs;
        _rightDock.OpenTerminalInDirectoryRequested += OpenWorkspaceTerminalInDirectory;
        _rightDock.MentionFileRequested += path =>
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            _conversation.Composer.SetText($"@{path} ");
            _conversation.Composer.FocusInput();
        };
        _rightDock.FilePreviewClosed += () =>
        {
            _fileNavigationRequest = null;
            _pendingPreviewLine = null;
            _pendingPreviewColumn = null;
        };
        _rightDock.FileSelected += path => _ = RequestFilePreviewAsync(path);
        _rightDock.FileOpenExternallyRequested += OpenWorkspaceFileExternally;
        _rightDock.FileSaveRequested += (path, content) => _ = RequestFileSaveAsync(path, content);

        // 窗口关闭时回收引擎 IPC、右栏持有的 PTY 子进程、原生 WebView、位图与插件市场网络句柄
        Closed += (_, _) =>
        {
            StopSpeaking();
            _voiceRecorder.Dispose();
            _uiPluginReloadDebounce?.Stop();
            _uiPluginDirWatcher?.Dispose();
            _uiPluginDirWatcher = null;
            _marketplaceSearchCts?.Cancel();
            _marketplaceSearchCts?.Dispose();
            _pluginMarketplace.Dispose();
            _pluginInstaller.Dispose();
            _rightDock.Dispose();
            _ = _engine.DisposeAsync();
        };

        // 消息反馈 → 引擎（宿主侧只落本地诊断，不改会话状态）
        _conversation.FeedbackRequested += (itemId, rating, reason) =>
            _ = SendFeedbackAsync(itemId, rating, reason);
        _conversation.ReadAloudRequested += SpeakAssistantText;
        _conversation.BranchRequested += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_selectedSessionId))
                _ = SendBranchSessionAsync(_selectedSessionId);
        };
        _conversation.SetReadAloudEnabled(
            shell.Settings.ExperimentalPlugins?.TryGetValue(PluginsView.ExperimentalIds.ReadAloud, out var initialReadAloud) == true
            && initialReadAloud);
        _conversation.ReasoningTranslationRequested += (itemId, text) =>
            _ = SendTranslateReasoningAsync(itemId, text);
        _conversation.SetCotTranslationEnabled(
            shell.Settings.ExperimentalPlugins?.TryGetValue(PluginsView.ExperimentalIds.CotTranslation, out var initialCot) == true
            && initialCot);
        _conversation.Composer.SetVoiceInputEnabled(
            shell.Settings.ExperimentalPlugins?.TryGetValue(PluginsView.ExperimentalIds.VoiceInput, out var initialVoice) == true
            && initialVoice);
        _conversation.Composer.VoiceStartRequested += () => _ = StartVoiceRecordingAsync();
        _conversation.Composer.VoiceStopRequested += () => _ = StopAndTranscribeVoiceAsync();
        _conversation.Composer.VoiceCancelRequested += CancelVoiceRecording;
        _voiceRecorder.LevelUpdated += (rms, ms) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (_conversation.Composer.VoiceState == Composer.VoiceInputUiState.Recording)
                    _conversation.Composer.SetVoiceState(Composer.VoiceInputUiState.Recording, rms, ms);
            });
        _voiceRecorder.ErrorOccurred += err =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _conversation.Composer.SetVoiceState(Composer.VoiceInputUiState.Idle);
                _conversation.Add(new NoticeItem
                {
                    At = DateTimeOffset.Now,
                    Id = $"notice-{Guid.NewGuid():N}"[..16],
                    Level = NoticeLevel.Warning,
                    Text = $"语音录音失败：{err}",
                });
            });

        LoadUiPlugins();

        // 设置页 / 插件管理页 / 插件市场自检：设置统一走居中模态窗，避免重复挂载同一 _settingsView 实例。
        if (Environment.GetEnvironmentVariable("DOUGONG_UI_SETTINGS") is "1")
            OpenSettingsModal();
        else if (Environment.GetEnvironmentVariable("DOUGONG_UI_MARKETPLACE") is "1")
        {
            _vm.ActivePanel = "plugins";
            _pluginsView?.SelectSection(1);
            SeedSelfTestMarketplace();
        }
        else if (Environment.GetEnvironmentVariable("DOUGONG_UI_PLUGINS_PAGE") is "1")
            _vm.ActivePanel = "plugins";

        // 自检模式：没 provider 时也能验证消息流与轨迹渲染
        if (Environment.GetEnvironmentVariable("DOUGONG_UI_SELFTEST") is "1")
        {
            var now = DateTimeOffset.Now;
            _conversation.Add(new UserMessageItem { Id="u", At=now, Text="检查项目文档并更新 README.md" }, "turn-live");
            _conversation.Add(new DougongDesktop.Ipc.ToolCallItem {Id="read",InvocationId="read",At=now,ToolName="read_file",ArgumentsJson="{\"path\":\"README.md\"}",ResultText="项目说明",ExecutionElapsed=TimeSpan.FromMilliseconds(152),Status=DougongDesktop.Ipc.ToolCallStatus.Succeeded}, "turn-live");
            _conversation.Add(new DougongDesktop.Ipc.ToolCallItem {Id="lost",InvocationId="lost",At=now,ToolName="read_file",ArgumentsJson="{\"path\":\"docs/plan.md\"}",Diagnostic="文件不存在",Status=DougongDesktop.Ipc.ToolCallStatus.Failed}, "turn-live");
            _conversation.Add(new DougongDesktop.Ipc.ToolCallItem {Id="write",InvocationId="inv-live",At=now,ToolName="write_file",ArgumentsJson="{\"path\":\"README.md\"}",Status=DougongDesktop.Ipc.ToolCallStatus.AwaitingApproval}, "turn-live");

            // 自检也验证"运行中"这条路径：没有 provider 时跑不到
            // TurnStarted → TurnCompleted 的真实往返，但状态行的
            // 渲染与计时可以直接驱动。**不验证就等于没接上**。
            //
            // 两个开关分开：DOUGONG_UI_RUNNING=1 只看状态行（回合进行中），
            // =2 走完整流程（起 → 停 → 标已停止）。合在一起会造出
            // "正在跑又已停止"的自相矛盾状态，而那正是要防的东西。
            switch (Environment.GetEnvironmentVariable("DOUGONG_UI_RUNNING"))
            {
                case "1":
                    _conversation.OnTurnStarted();
                    break;

                case "2":
                    _conversation.OnTurnStarted();
                    _conversation.OnTurnEnded();
                    _conversation.MarkLastAssistantStopped();
                    break;
            }
        }

        // 审批自检：走真实的 ShowApproval 路径，验证待决锁真的上了。
        // 与 LoadSelfTestData 里那张卡片不同——那张只验证渲染，
        // 这条验证"有审批时输入区被锁"。
        if (Environment.GetEnvironmentVariable("DOUGONG_UI_APPROVAL") is "1")
        {
            ShowApproval(new ApprovalRequest(
                RequestId: "req-live",
                SessionId: "sess-live",
                TurnId: "turn-live",
                InvocationId: "inv-live",
                ToolName: "write_file",
                Summary: "写入文件 README.md",
                ArgumentsJson: "{\"path\":\"README.md\"}",
                PermissionScope: "Write",
                ExpiresAt: DateTimeOffset.Now.AddMinutes(5),
                MayHaveIrreversibleEffects: true));
        }

        // 提问卡片自检（P8d D2）：走真实 ShowUserQuestion 路径，验证附着卡片 + 多题草稿 + 计时等待
        if (Environment.GetEnvironmentVariable("DOUGONG_UI_QUESTION") is "1")
        {
            _conversation.SelectQuestionSession("sess-live");
            ShowUserQuestion(new UserQuestionRequest(
                RequestId: "q-selftest",
                SessionId: "sess-live",
                TurnId: "turn-live",
                InvocationId: "inv-q-live",
                Questions:
                [
                    new UserQuestionPrompt(
                        Id: "q1",
                        Header: "部署方式",
                        Question: "希望采用哪种发布形态？",
                        Options:
                        [
                            new UserQuestionOption("独立安装包", "包含运行时，开箱即用"),
                            new UserQuestionOption("框架依赖", "体积更小，需本机已装 .NET"),
                        ],
                        MultiSelect: false),
                    new UserQuestionPrompt(
                        Id: "q2",
                        Header: "验收项",
                        Question: "本次需要附带哪些检查？",
                        Options:
                        [
                            new UserQuestionOption("无头 UI 检查"),
                            new UserQuestionOption("截图回归"),
                        ],
                        MultiSelect: true),
                ],
                ExpiresAt: DateTimeOffset.Now.AddMinutes(10)));
        }

        // 目标条带自检（P8d D6）：无 provider 时也能预览输入区顶部的目标上下文条带
        if (Environment.GetEnvironmentVariable("DOUGONG_UI_GOAL") is "1")
        {
            _conversation.Composer.SetGoal(new SessionGoalSnapshot(
                Id: "goal-selftest",
                Revision: 2,
                Objective: "完成 P8d 会话增强并保持全部架构与无头 UI 检查全绿",
                Phase: GoalPhaseKind.Active,
                RoundsStarted: 2,
                MaxGoalRounds: 8));
        }

        // 分页加载自检（P8g M14）：构造 16 轮历史会话，验证顶部「加载更早」与右侧未加载刻度
        if (Environment.GetEnvironmentVariable("DOUGONG_UI_PAGINATION") is "1")
        {
            var baseTime = DateTimeOffset.Now.AddMinutes(-32);
            var turns = Enumerable.Range(1, 16)
                .Select(i => new TurnSnapshot(
                    Id: $"turn-page-{i:D2}",
                    StartedAt: baseTime.AddMinutes(i * 2 - 2),
                    Status: TurnStatus.Completed,
                    Items:
                    [
                        new UserMessageItem
                        {
                            Id = $"u-page-{i:D2}",
                            At = baseTime.AddMinutes(i * 2 - 2),
                            Text = $"第 {i} 轮提问：演示消息分页与滚动锚点补偿",
                        },
                        new AssistantMessageItem
                        {
                            Id = $"a-page-{i:D2}",
                            At = baseTime.AddMinutes(i * 2 - 1),
                            Text = $"第 {i} 轮回复：点击顶部「加载更早」将向前加载历史轮次，同时保持当前阅读位置不跳动。",
                            IsStreaming = false,
                        },
                    ]))
                .ToArray();
            _conversation.LoadSessionTurns(turns);
        }

        // 后台任务自检（P8d D5）：灌入运行中与已完成任务及流式输出，便于无 provider 预览
        if (Environment.GetEnvironmentVariable("DOUGONG_UI_JOBS") is "1")
        {
            var runningJob = new BackgroundJobInfo(
                Id: "job-build-1",
                Owner: "sess-selftest",
                Command: "dotnet build DougongDesktop.slnx -c Release",
                State: BackgroundJobState.Running,
                StartedAt: DateTimeOffset.Now.AddSeconds(-18),
                NextCursor: 92,
                TotalBytes: 92);
            var doneJob = new BackgroundJobInfo(
                Id: "job-test-0",
                Owner: "sess-selftest",
                Command: "bash scripts/all-checks.sh",
                State: BackgroundJobState.Finished,
                StartedAt: DateTimeOffset.Now.AddMinutes(-2),
                ExitCode: 0,
                NextCursor: 48,
                TotalBytes: 48);
            _conversation.BackgroundTasks.ApplyList([runningJob, doneJob]);
            _conversation.BackgroundTasks.ApplyOutput(runningJob, "正在确定要还原的项目…\nDougongDesktop.App -> bin/Release/net11.0/DougongDesktop.App.dll\n");
            _conversation.BackgroundTasks.ToggleJobOutput(runningJob.Id);
        }

        // Skill 引用与调用卡片自检（P8d D7）
        if (Environment.GetEnvironmentVariable("DOUGONG_UI_SKILL") is "1")
        {
            ApplyDiscoveredSkills(
            [
                new SkillInfo(
                    Name: "code-review",
                    Description: "按项目架构守卫检查变更与边界违规",
                    WhenToUse: "提交前复审代码变更",
                    Source: "workspace",
                    UserInvocable: true,
                    ModelInvocable: true),
            ]);
            _conversation.Add(new IpcToolCallItem
            {
                Id = "skill-selftest-1",
                At = DateTimeOffset.Now,
                InvocationId = "inv-skill-1",
                ToolName = "skill",
                ArgumentsJson = "{\"name\":\"code-review\",\"arguments\":\"src/DougongDesktop.App\"}",
                ResultText = "# Code Review Skill\n1. 检查分层边界\n2. 核对反证检查\n3. 确认 0 警告 0 错误",
                Status = IpcToolCallStatus.Succeeded,
                ExecutionElapsed = TimeSpan.FromMilliseconds(180),
            });
        }

        // 交付物卡片自检（P8d D3）：无 provider 时也能预览文件改动与行级 diff
        if (Environment.GetEnvironmentVariable("DOUGONG_UI_DELIVERABLE") is "1")
        {
            var sampleFiles = new WorkspaceFileDiff[]
            {
                new(
                    Path: "src/DougongDesktop.App/Shell/DeliverableCard.cs",
                    Kind: WorkspaceFileChangeKind.Added,
                    BeforeLength: null,
                    AfterLength: 2048,
                    LinesAdded: 4,
                    LinesRemoved: 0,
                    UnifiedDiff: "+ public sealed class DeliverableCard : UserControl\n+ {\n+     public DeliverableSummary Summary { get; private set; }\n+ }"),
                new(
                    Path: "docs/dsh-parity-progress.md",
                    Kind: WorkspaceFileChangeKind.Modified,
                    BeforeLength: 12000,
                    AfterLength: 12320,
                    LinesAdded: 1,
                    LinesRemoved: 1,
                    UnifiedDiff: "- | D3 | ⬜ | 交付物卡片 |\n+ | D3 | ✅ | 交付物卡片 |"),
            };
            _conversation.Deliverables.Apply(sampleFiles);
            _conversation.Deliverables.ToggleDiff("docs/dsh-parity-progress.md");
            _rightDock.ApplyWorkspaceChanges(new WorkspaceChangedEvent
            {
                Sequence = 0,
                Diff = "新增：DeliverableCard.cs\n修改：docs/dsh-parity-progress.md",
                HasChanges = true,
                Files = sampleFiles,
            });
        }

        // 压力模式：验证虚拟化（1000 条只该构建少量容器）
        if (int.TryParse(Environment.GetEnvironmentVariable("DOUGONG_UI_STRESS"), out var stress) && stress > 0)
            _conversation.LoadStressData(stress);

        Opened += async (_, _) =>
        {
            // A8 验证：TransparencyLevelHint 只是"我请求这些"，
            // 实际生效的是 TransparencyLevel——平台可能一个都不支持。
            // 不读这个值就不知道毛玻璃到底有没有开。
            Console.Error.WriteLine(
                $"[shell] 毛玻璃 请求={string.Join("/", TransparencyLevelHint)} " +
                $"实际={ActualTransparencyLevel} " +
                $"{(ActualTransparencyLevel == WindowTransparencyLevel.None ? "（未生效，已降级为不透明）" : "（生效）")}");

            DumpLayout();

            try
            {
                await Task.CompletedTask;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("[ui] 连接流程异常：" + ex);
            }

            // 连接后再 dump：第一次 dump 时侧边栏还是占位内容，
            // 用它判断最终状态会误判（实测踩过）
            await Task.Delay(500);
            {
var now = DateTimeOffset.Now.AddSeconds(-8);
var agents = new SubagentInfo[]{new("worker-a","文档校验",SubagentRunState.Completed,now.AddSeconds(-7),"turn-a",3),new("worker-b","构建检查",SubagentRunState.Running,now.AddSeconds(1),"turn-live",2)};
var bundle = new DshBundleInfo("dsh-context","1.0","上下文洞察",null,null,null,true,true,"active",null,1,2,0,[],HasClientBundle:true,ProjectionCount:3,RouteCount:15,ClientSlots:[new("conversation.view","context","上下文标签")]);
var usage = new UsageReportedEvent { Sequence=29, SessionId="sample", TurnCount=2, StepCount=7, EstimatedContextTokens=12800, ContextWindowTokens=32000, SystemPromptTokens=2200, ToolDefinitionTokens=840, CumulativeInputTokens=9300, CumulativeOutputTokens=2100, CumulativeCacheReadTokens=4100 };
var json = """{"value":{"sample":{"contextTimeline":{"counts":{"turns":2,"steps":7},"current":{"total":12800}}}}}""";
HandoffEntryInfo Entry(string path) => new("handoff-1", 1, path, "draft",
    new("sample", "完善项目使用说明", ["文档构建通过"], "完成目录核对", [], [], [], "更新 README.md 的安装步骤", [], [], ["README.md"]), "abcd", "main", now, [], now);
                    var turns = new TurnSnapshot[]{
                    new("turn-a",now.AddSeconds(-8), TurnStatus.Completed,[
                        new UserMessageItem {Id="qa",At=now.AddSeconds(-8),Text="核对项目文档"},
                        new AssistantMessageItem {Id="aa",At=now.AddSeconds(-2),Text="已核对项目结构，准备更新说明。"}
                    ]),new("turn-live",now, TurnStatus.Running,[
                        new UserMessageItem { Id="u", At=now, Text="检查项目文档并更新 README.md" },
                        new DougongDesktop.Ipc.ToolCallItem {Id="read",InvocationId="read",At=now.AddSeconds(1),ToolName="read_file",ArgumentsJson="{\"path\":\"README.md\"}",ResultText="项目说明",ExecutionElapsed=TimeSpan.FromMilliseconds(152),Status=DougongDesktop.Ipc.ToolCallStatus.Succeeded},
                        new DougongDesktop.Ipc.ToolCallItem {Id="lost",InvocationId="lost",At=now.AddSeconds(2),ToolName="read_file",ArgumentsJson="{\"path\":\"docs/plan.md\"}",Diagnostic="文件不存在",Status=DougongDesktop.Ipc.ToolCallStatus.Failed},
                        new DougongDesktop.Ipc.ToolCallItem {Id="write",InvocationId="inv-live",At=now.AddSeconds(3),ToolName="write_file",ArgumentsJson="{\"path\":\"README.md\"}",Status=DougongDesktop.Ipc.ToolCallStatus.AwaitingApproval}])};

            var samplePath=Environment.CurrentDirectory;
            _trajectory.LoadSnapshot(new SessionSnapshot("sample","更新项目文档",samplePath,1,turns,true,"Test"));
            _trajectory.OnSubagentsListed(agents, DateTimeOffset.Now);
            RefreshTrajectory();

var original="namespace Workshop;\n\npublic static class Project\n{\n    public static int Limit => 10;\n\n    public static string Name => \"Demo\";\n}\n";
var updated=original.Replace("10","32").Replace("Demo","Dougong");
var demoDiff=new WorkspaceFileDiff("src/Project.cs",WorkspaceFileChangeKind.Modified,original.Length,updated.Length,LinesAdded:2,LinesRemoved:2,UnifiedDiff:"@@ -5,3 +5,3 @@\n-    public static int Limit => 10;\n+    public static int Limit => 32;\n \n-    public static string Name => \"Demo\";\n+    public static string Name => \"Dougong\";",BeforeText:original,AfterText:updated);

            Shell!.SetRightbarVisible(true);
            switch(Environment.GetEnvironmentVariable("SCENE"))
            {
                case "OpenPalette": if (_commandPalette != null) _commandPalette.IsOpen = true; break;
                case "StartRename": OpenRenameSessionModal("sample","更新项目文档");break;
                case "files": _rightDock.ShowFileLoading(demoDiff.Path); _rightDock.ApplyFilePreview(new FileReadEvent{ Sequence=38,RequestId="demo",Path=demoDiff.Path,TextContent=updated}); break;
                case "changes": _rightDock.OpenFileDiff(DougongDesktop.Ui.Core.DeliverableProjection.Project([demoDiff]).Files[0]);break;
                case "browser": case "terminal": _rightDock.SelectTab(Environment.GetEnvironmentVariable("SCENE")!);break;
                case "Tasks":
                    var pane=new TaskHandoffsPanel();
                    pane.SetContext(samplePath,"sample");
                    pane.Apply(new TaskHandoffsEvent {Sequence=25,Workspace=samplePath,Items=[Entry(samplePath)]});
                    Content = new ScrollViewer {Content = new Border {Padding=new Avalonia.Thickness(32),Child=pane}};
                    break;
                case "OpenFleet":
                    _conversation.SelectSessionTab(ConversationView.SessionTabs.Fleet);
                    _conversation.ApplyUsage(usage, "Test"); _conversation.FleetView.ApplySubagents(agents);
                    break;
                case "OpenTrajectory":
                    _conversation.SelectSessionTab(ConversationView.SessionTabs.Trajectory);
                    break;
                case "Context":
                    _conversation.SetActiveDshBundles([bundle]);
                    _conversation.SelectSessionTab(ConversationView.SessionTabs.Context);
                    _conversation.ContextView.UpdateUsage(2,7,usage);
                    _conversation.ContextView.UpdateSessionSummary(new("sample","更新项目文档",2,1,3,0,12,10,0,65,[("user","用户",11,"检查项目文档并更新 README.md"),("tool","工具",20,"read_file")]));
                    _conversation.ContextView.ApplyLiveSnapshot(json);
                    break;
            }}

            // 滚动自检：有些条目在视口外，虚拟化不会构建它们。
            // 不滚下去就永远看不到"工具卡到底能不能构建"——
            // 而 `ToolCall 0 张` 在"视口外"和"构建失败"两种情况下完全相同。
            if (Environment.GetEnvironmentVariable("DOUGONG_UI_SCROLL") is "end")
            {
                _conversation.Scroll.ScrollToEnd();
                await Task.Delay(600);
                Console.Error.WriteLine("[shell] 已滚到底（滚动自检）");
            }

            // 工具卡自检：把工具条目临时挪到最前面，确保它们进入视口。
            // 滚到底也覆盖不到中间那 6 张工具卡（视口只有 353px），
            // 而"看着像没渲染"和"确实没渲染"必须分清。
            if (Environment.GetEnvironmentVariable("DOUGONG_UI_TOOLFIRST") is "1")
            {
                _conversation.MoveToolsToFrontForProbe();
                await Task.Delay(400);
                Console.Error.WriteLine("[shell] 工具条目已前置（工具卡自检）");
            }

            // 顶部守卫自检：停在列表顶部，看首屏（用户气泡 / 分组标题）。
            // 与 TOOLFIRST 互斥使用——两者都要控制滚动位置。
            // 全部展开：standard 档下已完成轮次默认收起，不展开就看不到组标题，
            // 也就分不清"没渲染"和"折起来了"。
            if (Environment.GetEnvironmentVariable("DOUGONG_UI_EXPANDALL") is "1")
            {
                _conversation.ExpandEverythingForProbe();
                await Task.Delay(400);
                Console.Error.WriteLine("[shell] 已展开全部整轮块与过程组（折叠自检）");
            }

            if (Environment.GetEnvironmentVariable("DOUGONG_UI_REASONING") is "1")
            {
                _conversation.ScrollToReasoningForProbe();
                await Task.Delay(600);
                _conversation.BringReasoningIntoViewForProbe();
                await Task.Delay(400);
                Console.Error.WriteLine("[shell] 已滚到推理行（第三层折叠自检）");
            }

            if (Environment.GetEnvironmentVariable("DOUGONG_UI_TOPGUARD") is "1")
            {
                _conversation.ScrollToTopForProbe();
                await Task.Delay(400);
                Console.Error.WriteLine("[shell] 已停在列表顶部（首屏自检）");
            }

            DumpLayout(layoutSettled: true);

            // 目录导航自检：模拟"在右栏点进子目录"。
            //
            // 为什么需要这个开关：根目录加载只能证明 RequestDirectoryAsync
            // 被调用一次。P8b 复核前，目录点击压根没接到这条链上——
            // 而那时 @ 引用项 18 个照样是绿的。所以要验的是**第二次**请求，
            // 以及它带来的是累加（> 第一次）而不是替换（= 子目录条目数）。
            // 终端自检：切到右栏的终端 tab，并灌一段带转义序列的内容。
            if (Environment.GetEnvironmentVariable("DOUGONG_UI_TERMINAL") is "1")
            {
                _rightDock.SelectTab("terminal");
                Console.Error.WriteLine(
                    $"[shell] 终端面板 核心就绪={_rightDock.Terminal?.IsCoreReady} PTY运行={_rightDock.Terminal?.IsPtyRunning}");
            }

            if (Environment.GetEnvironmentVariable("DOUGONG_UI_TRAJECTORY") is "1")
            {
                _conversation.SelectSessionTab(ConversationView.SessionTabs.Trajectory);
                Console.Error.WriteLine(
                    $"[shell] 轨迹面板 轮次={_conversation.TrajectoryView.TurnCount}");
            }

            if (Environment.GetEnvironmentVariable("DOUGONG_UI_BROWSER") is { Length: > 0 } browserArg)
            {
                _rightDock.SelectTab(RightDock.Keys.Browser);
                if (browserArg != "1")
                    _rightDock.OpenUrlInBrowser(browserArg);
                Console.Error.WriteLine(
                    $"[shell] 浏览器面板 内核={_rightDock.Browser?.Adapter.EngineName} 已附着={_rightDock.Browser?.IsNativeAttached}");
            }

            if (Environment.GetEnvironmentVariable("DOUGONG_UI_NAV") is "1")
            {
                var before = _conversation.Composer.Inner.ContextItems.Count;
                Console.Error.WriteLine($"[nav] 导航前 @ 引用项 {before} 个");

                await RequestDirectoryAsync("src");

                // **等条件成立，不等固定时长**。
                // 第一版写的是 await Task.Delay(800)，结果两轮里有一轮
                // 响应慢于 800ms，打印出"未增长，替换或未生效"——
                // 自检自己抖动，等于把人往错误结论上引。
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < deadline
                       && _conversation.Composer.Inner.ContextItems.Count <= before)
                {
                    await Task.Delay(50);
                }

                var after = _conversation.Composer.Inner.ContextItems.Count;
                Console.Error.WriteLine(
                    $"[nav] 导航后 @ 引用项 {after} 个" +
                    (after > before ? "（**累加，符合预期**）" : "（**未增长，替换或未生效**）"));

                // 回退验证：回到工作区根，右栏当前目录必须变回 ""。
                //
                // **这条测的是下游动作，不是面包屑本身**：自检模式没有鼠标，
                // 点不了面包屑按钮。"按钮点击 → DirectoryUpRequested" 那一段
                // 由静态检查 dock-directory-nav-is-two-way 覆盖（事件有触发点、
                // 装配根有订阅）；这里只证明"回退路径真的把状态改回来了"。
                await RequestDirectoryAsync(string.Empty);

                var backDeadline = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < backDeadline && _rightDock.CurrentDirectory.Length != 0)
                    await Task.Delay(50);

                Console.Error.WriteLine(
                    $"[nav] 回退后 CurrentDirectory='{_rightDock.CurrentDirectory}'" +
                    (_rightDock.CurrentDirectory.Length == 0
                        ? "（**已回到工作区根，符合预期**）"
                        : "（**仍在子目录，回退未生效**）"));
            }
        };
    }

    /// <summary>
    /// 注册内置占位内容。
    /// </summary>
    /// <remarks>
    /// 用 priority 100 段（内置标准层）。第三方 UI 插件想覆盖时注册更小的值即可
    /// ——这是《Slot 机制规格》§2 定的约定。
    /// </remarks>
    /// <summary>
    /// 按 <see cref="BuiltInModules.All"/> 的**声明顺序**注册内置模块。
    /// </summary>
    /// <remarks>
    /// 顺序来自清单，不是这里的代码顺序——加模块只改清单，不用找插入点。
    /// <para>
    /// 句柄统一收进 <c>_handles</c>：漏存会导致后来的注册删不掉旧的，
    /// 而"同 priority 先注册者胜"会让界面永远停在占位内容（P3a 踩过）。
    /// </para>
    /// </remarks>
    private void RegisterBuiltInModules()
    {
        const int BuiltIn = 100;
        const SlotOccupantOrigin Origin = SlotOccupantOrigin.BuiltIn;

        foreach (var module in BuiltInModules.All)
        {
            // 占位用更大的 priority：它是"没人提供时兜底"，插件注册后该顶掉它。
            // 真正的内置功能仍用 BuiltIn(100)，插件要替换必须显式给更小值。
            var priority = module.Kind == BuiltInModuleKind.Placeholder
                ? BuiltInModules.PlaceholderPriority
                : BuiltIn;

            var handle = _slots.Register(module.SlotKey, new SlotOccupant(
                module.Id, priority, MakeTemplate(() => BuildModule(module)), module.Key)
            {
                Origin = Origin,
            });

            _handles[module.Id] = handle;
        }

        // 注册自动化任务独占面板（不改动 BuiltInModules.All 计数，保持内置包清单稳定）
        _handles["builtin.tasks"] = _slots.Register(ReservedSlots.Main, new SlotOccupant(
            "builtin.tasks", BuiltIn, MakeTemplate(BuildAutomationTasksPanel), "tasks")
        {
            Origin = Origin,
        });

        // 注册已激活 DSH 扩展插件全局工作台面板（如 dsh-context 注入的左侧「上下文洞察」页）
        _handles["builtin.dsh-plugin"] = _slots.Register(ReservedSlots.Main, new SlotOccupant(
            "builtin.dsh-plugin", BuiltIn, MakeTemplate(BuildDshPluginWorkspacePanel), "dsh-plugin")
        {
            Origin = Origin,
        });

        RegisterCommandPalette();
    }

    private DshPluginWorkspaceView? _dshPluginWorkspaceView;
    private string _activeDshWorkspaceBundle = "dsh-context";

    private Control BuildDshPluginWorkspacePanel()
    {
        if (_dshPluginWorkspaceView is null)
        {
            _dshPluginWorkspaceView = new DshPluginWorkspaceView();
            _dshPluginWorkspaceView.RefreshRequested += bundleName =>
            {
                if (string.Equals(bundleName, "dsh-context", StringComparison.OrdinalIgnoreCase))
                    _ = RequestDshContextSnapshotAsync();
                else
                    _ = RequestDshPluginStateAsync();
            };
            _dshPluginWorkspaceView.OpenPluginsRequested += () => _vm.ActivePanel = "plugins";
            _dshPluginWorkspaceView.OpenSessionContextRequested += sid =>
            {
                SelectSession(sid);
                _vm.ActivePanel = ReservedSlots.Conversation;
                _ = OpenSessionAsync(sid);
                _conversation.SelectSessionTab(ConversationView.SessionTabs.Context);
            };
        }

        var bundle = _lastDshBundles?.FirstOrDefault(b =>
            string.Equals(b.Name, _activeDshWorkspaceBundle, StringComparison.OrdinalIgnoreCase));
        _dshPluginWorkspaceView.ShowBundle(bundle, _activeDshWorkspaceBundle, _currentSessions, _lastDshEnvironment?.ClientHostUrl);
        return _dshPluginWorkspaceView;
    }

    private Control BuildAutomationTasksPanel()
    {
        if (_tasksView is null)
        {
            _tasksView = new AutomationTasksView();
            _tasksView.SaveTaskRequested += task => _ = SendSaveScheduledTaskAsync(task);
            _tasksView.DeleteTaskRequested += id => _ = SendDeleteScheduledTaskAsync(id);
            _tasksView.RunTaskRequested += id => _ = SendRunScheduledTaskAsync(id);
            _tasksView.OpenSessionRequested += sid =>
            {
                _vm.ActivePanel = ReservedSlots.Conversation;
                SelectSession(sid);
                _ = OpenSessionAsync(sid);
            };
            _tasksView.OpenBackgroundJobsRequested += () =>
            {
                _vm.ActivePanel = ReservedSlots.Conversation;
                _conversation.BackgroundTasks.SetTrayExpanded(true);
                _ = RequestJobsListAsync();
            };
            _tasksView.BackToConversationRequested += () =>
            {
                _vm.ActivePanel = ReservedSlots.Conversation;
                RefreshSidebar();
            };
        }

        _tasksView.SetWorkspace(_workspaceOwner.ActiveWorkspace);
        _tasksView.SetTasks(_lastScheduledTasks);
        return _tasksView;
    }

    private void RestoreWindowGeometry(AppSettings settings)
    {
        if (settings.WindowWidth is { } w && w >= 640)
            Width = w;
        if (settings.WindowHeight is { } h && h >= 480)
            Height = h;
        if (settings.WindowX is { } x && settings.WindowY is { } y)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new Avalonia.PixelPoint(x, y);
        }
        if (settings.WindowMaximized == true)
            WindowState = WindowState.Maximized;
    }

    private void SaveCurrentWindowGeometry()
    {
        if (Shell is null) return;
        var maximized = WindowState == WindowState.Maximized;
        // 最大化时保留已有正常尺寸，避免下次取消最大化时铺满全屏
        var w = maximized ? (Shell.Settings.WindowWidth ?? Width) : Width;
        var h = maximized ? (Shell.Settings.WindowHeight ?? Height) : Height;
        int? x = maximized ? Shell.Settings.WindowX : Position.X;
        int? y = maximized ? Shell.Settings.WindowY : Position.Y;
        Shell.SaveWindowBounds(w, h, x, y, maximized);
    }

    private void InstallMacNativeMenu()
    {
        var menu = new NativeMenu();

        var fileMenu = new NativeMenu();
        var newSessionItem = new NativeMenuItem("新会话")
        {
            Gesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.N, Avalonia.Input.KeyModifiers.Meta),
        };
        newSessionItem.Click += (_, _) => OnSidebarSelect(SidebarView.NewSessionKey);
        var openWsItem = new NativeMenuItem("打开工作区…")
        {
            Gesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.O, Avalonia.Input.KeyModifiers.Meta),
        };
        openWsItem.Click += (_, _) => _ = PickWorkspaceDirectoryAsync();
        fileMenu.Items.Add(newSessionItem);
        fileMenu.Items.Add(openWsItem);
        menu.Items.Add(new NativeMenuItem("文件") { Menu = fileMenu });

        var editMenu = new NativeMenu();
        var clearItem = new NativeMenuItem("清空当前消息流");
        clearItem.Click += (_, _) => RunSlashCommandWithText("clear", null);
        var goalItem = new NativeMenuItem("设置会话目标…");
        goalItem.Click += (_, _) => OpenGoalPromptModal(_conversation.Composer.GoalStrip.CurrentGoal);
        editMenu.Items.Add(clearItem);
        editMenu.Items.Add(goalItem);
        menu.Items.Add(new NativeMenuItem("编辑") { Menu = editMenu });

        var viewMenu = new NativeMenu();
        var toggleSidebarItem = new NativeMenuItem("切换侧边栏")
        {
            Gesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.B, Avalonia.Input.KeyModifiers.Meta),
        };
        toggleSidebarItem.Click += (_, _) => Shell?.ToggleSidebar();
        var toggleRightItem = new NativeMenuItem("切换右栏");
        toggleRightItem.Click += (_, _) => Shell?.ToggleRightbar();
        var paletteItem = new NativeMenuItem("命令面板")
        {
            Gesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.K, Avalonia.Input.KeyModifiers.Meta),
        };
        paletteItem.Click += (_, _) => { if (_commandPalette is not null) _commandPalette.IsOpen = true; };
        var settingsItem = new NativeMenuItem("设置…")
        {
            Gesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.OemComma, Avalonia.Input.KeyModifiers.Meta),
        };
        settingsItem.Click += (_, _) => OpenSettingsModal();
        viewMenu.Items.Add(toggleSidebarItem);
        viewMenu.Items.Add(toggleRightItem);
        viewMenu.Items.Add(new NativeMenuItemSeparator());
        viewMenu.Items.Add(paletteItem);
        viewMenu.Items.Add(settingsItem);
        menu.Items.Add(new NativeMenuItem("视图") { Menu = viewMenu });

        NativeMenu.SetMenu(this, menu);
    }

    private void OnTitlebarActionRequested(string action)
    {
        switch (action)
        {
            case "new-session": OnSidebarSelect(SidebarView.NewSessionKey); break;
            case "open-workspace": _ = PickWorkspaceDirectoryAsync(); break;
            case "command-palette":
                if (_commandPalette is not null) _commandPalette.IsOpen = true;
                break;
            case "settings": OpenSettingsModal(); break;
            case "toggle-rightbar": Shell?.ToggleRightbar(); break;
            case "clear-conversation": RunSlashCommandWithText("clear", null); break;
            case "edit-goal": OpenGoalPromptModal(_conversation.Composer.GoalStrip.CurrentGoal); break;
            case "focus-input": _conversation.Composer.FocusInput(); break;
            case "quit": Close(); break;
        }
    }

    private void OnWindowDragOver(object? sender, Avalonia.Input.DragEventArgs e)
    {
        var files = Avalonia.Input.DataTransferExtensions.TryGetFiles(e.DataTransfer);
        var hasFiles = files is { Length: > 0 };
        e.DragEffects = hasFiles
            ? Avalonia.Input.DragDropEffects.Copy
            : Avalonia.Input.DragDropEffects.None;
        _conversation.SetFileDropOverlay(hasFiles);
        e.Handled = true;
    }

    private void OnWindowDragLeave(object? sender, Avalonia.Input.DragEventArgs e)
    {
        _conversation.SetFileDropOverlay(false);
    }

    private void OnWindowDrop(object? sender, Avalonia.Input.DragEventArgs e)
    {
        _conversation.SetFileDropOverlay(false);
        var files = Avalonia.Input.DataTransferExtensions.TryGetFiles(e.DataTransfer);
        if (files is not { Length: > 0 }) return;
        var added = _conversation.Composer.AddDroppedFiles(files);
        if (added > 0)
        {
            _vm.ActivePanel = ReservedSlots.Conversation;
            _conversation.Composer.FocusInput();
            _toastOverlay?.Show($"已添加 {added} 个附件");
        }
        e.Handled = true;
    }

    /// <summary>注册内置右键菜单项（P8e E8：文件树与消息流表面，供第三方插件同表面追加或按低 Priority 覆写）。</summary>
    private void RegisterBuiltInContextMenus()
    {
        const int BuiltIn = 100;
        const SlotOccupantOrigin Origin = SlotOccupantOrigin.BuiltIn;

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.file.open-dir",
            Surface: ContextMenuSurfaces.FileTreeItem,
            Label: "进入目录",
            Execute: target =>
            {
                if (!string.IsNullOrWhiteSpace(target.TargetId))
                    _ = RequestDirectoryAsync(target.TargetId);
            },
            Group: "primary",
            Order: 10,
            Priority: BuiltIn,
            When: target => target.IsDirectory,
            Origin: Origin));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.file.preview",
            Surface: ContextMenuSurfaces.FileTreeItem,
            Label: "预览文件",
            Execute: target =>
            {
                if (!string.IsNullOrWhiteSpace(target.TargetId))
                    _ = RequestFilePreviewAsync(target.TargetId);
            },
            Group: "primary",
            Order: 10,
            Priority: BuiltIn,
            When: target => !target.IsDirectory,
            Origin: Origin));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.file.mention",
            Surface: ContextMenuSurfaces.FileTreeItem,
            Label: "引用到输入框 (@)",
            Execute: target =>
            {
                if (string.IsNullOrWhiteSpace(target.TargetId)) return;
                _conversation.Composer.SetText($"@{target.TargetId} ");
                _conversation.Composer.FocusInput();
            },
            Group: "compose",
            Order: 20,
            Priority: BuiltIn,
            When: target => !target.IsDirectory,
            Origin: Origin));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.file.copy-path",
            Surface: ContextMenuSurfaces.FileTreeItem,
            Label: "复制相对路径",
            Execute: target =>
            {
                if (!string.IsNullOrWhiteSpace(target.TargetId))
                    _ = CopyTextToClipboardAsync(target.TargetId);
            },
            Group: "clipboard",
            Order: 30,
            Priority: BuiltIn,
            Origin: Origin));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.msg.copy",
            Surface: ContextMenuSurfaces.ConversationMessage,
            Label: "复制消息文本",
            Execute: target =>
            {
                if (!string.IsNullOrWhiteSpace(target.DisplayText))
                    _ = CopyTextToClipboardAsync(target.DisplayText);
            },
            Group: "clipboard",
            Order: 10,
            Priority: BuiltIn,
            When: target => !string.IsNullOrWhiteSpace(target.DisplayText),
            Origin: Origin));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.msg.quote",
            Surface: ContextMenuSurfaces.ConversationMessage,
            Label: "引用到输入框",
            Execute: target =>
            {
                if (string.IsNullOrWhiteSpace(target.DisplayText)) return;
                var snippet = target.DisplayText.Trim();
                if (snippet.Length > 240) snippet = snippet[..240] + "…";
                _conversation.Composer.SetText($"> {snippet.Replace("\n", "\n> ")}\n\n");
                _conversation.Composer.FocusInput();
            },
            Group: "compose",
            Order: 20,
            Priority: BuiltIn,
            When: target => !string.IsNullOrWhiteSpace(target.DisplayText),
            Origin: Origin));

        // 侧边栏工作区行右键 & 「…」菜单（1:1 对齐 DSH dsh-client-ui-workspace/index.ts + open-in-app/context-menus.tsx：
        // 重命名 / 在 Finder 中显示（或 在文件夹显示） / 分隔线 / 删除工作区）
        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.workspace.rename",
            Surface: ContextMenuSurfaces.SidebarWorkspace,
            Label: "重命名",
            Execute: target =>
            {
                if (string.IsNullOrWhiteSpace(target.TargetId)) return;
                OpenRenameWorkspaceModal(target.TargetId, target.DisplayText);
            },
            Group: "workspace",
            Order: 100,
            Priority: BuiltIn,
            When: target => !string.IsNullOrWhiteSpace(target.TargetId),
            Origin: Origin,
            IconKey: "rename"));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.workspace.reveal",
            Surface: ContextMenuSurfaces.SidebarWorkspace,
            Label: OperatingSystem.IsMacOS() ? "在 Finder 中显示" : "在文件夹显示",
            Execute: target =>
            {
                if (string.IsNullOrWhiteSpace(target.TargetId)) return;
                var managerId = OperatingSystem.IsMacOS() ? "finder"
                    : OperatingSystem.IsWindows() ? "explorer" : "filemanager";
                var (ok, _) = OpenInAppService.Launch(managerId, target.TargetId);
                if (!ok)
                    ShowToast("无法显示文件位置，请重试", DshToastTone.Warning);
            },
            Group: "workspace",
            Order: 200,
            Priority: BuiltIn,
            When: target => !string.IsNullOrWhiteSpace(target.TargetId),
            IsEnabled: target => !string.IsNullOrWhiteSpace(target.TargetId) && Directory.Exists(target.TargetId),
            Origin: Origin,
            IconKey: "reveal"));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.workspace.delete",
            Surface: ContextMenuSurfaces.SidebarWorkspace,
            Label: "删除工作区",
            Execute: target =>
            {
                if (string.IsNullOrWhiteSpace(target.TargetId)) return;
                var display = string.IsNullOrWhiteSpace(target.DisplayText)
                    ? _workspaceOwner.DisplayNameOf(target.TargetId)
                    : target.DisplayText;
                OpenDeleteWorkspaceConfirmModal(target.TargetId, display);
            },
            Group: "danger",
            Order: 300,
            Priority: BuiltIn,
            When: target => !string.IsNullOrWhiteSpace(target.TargetId),
            IsDanger: true,
            Origin: Origin,
            IconKey: "delete"));

        // 侧边栏会话右键 & 「…」菜单（1:1 对齐 DSH session-actions/context-menus.tsx + session-open-with.ts + shortcuts.ts：
        // 置顶/取消置顶 (100) · 重命名 ⌥⌘G (200) · 分叉会话 ⌥⌘F (300) | 复制 Session ID (450) · 在应用中打开 › (500) | 归档会话 ⇧⌘A / 取消归档 (600)）
        var renameShortcut = OperatingSystem.IsMacOS() ? "⌥ ⌘ G" : "Ctrl+Alt+G";
        var forkShortcut = OperatingSystem.IsMacOS() ? "⌥ ⌘ F" : "Ctrl+Alt+F";
        var archiveShortcut = OperatingSystem.IsMacOS() ? "⇧ ⌘ A" : "Ctrl+Shift+A";

        string? ResolveSessionDirectory(ContextMenuTarget target)
        {
            if (target.Metadata is not null
                && target.Metadata.TryGetValue("cwd", out var metaCwd)
                && !string.IsNullOrWhiteSpace(metaCwd)
                && Directory.Exists(metaCwd))
            {
                return metaCwd;
            }
            if (!string.IsNullOrWhiteSpace(target.TargetId))
            {
                var found = _currentSessions?.FirstOrDefault(s => string.Equals(s.Id, target.TargetId, StringComparison.Ordinal))?.Workspace;
                if (!string.IsNullOrWhiteSpace(found) && Directory.Exists(found))
                    return found;
            }
            return null;
        }

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.session.pin",
            Surface: ContextMenuSurfaces.SidebarSession,
            Label: "置顶会话",
            Execute: target =>
            {
                if (string.IsNullOrWhiteSpace(target.TargetId)) return;
                _workspaceOwner.TogglePinSession(target.TargetId);
            },
            Group: "session.primary",
            Order: 100,
            Priority: BuiltIn,
            When: target => !string.IsNullOrWhiteSpace(target.TargetId)
                && !_workspaceOwner.IsArchived(target.TargetId)
                && !_workspaceOwner.IsPinned(target.TargetId),
            Origin: Origin,
            IconKey: "pin"));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.session.unpin",
            Surface: ContextMenuSurfaces.SidebarSession,
            Label: "取消置顶",
            Execute: target =>
            {
                if (string.IsNullOrWhiteSpace(target.TargetId)) return;
                _workspaceOwner.TogglePinSession(target.TargetId);
            },
            Group: "session.primary",
            Order: 100,
            Priority: BuiltIn,
            When: target => !string.IsNullOrWhiteSpace(target.TargetId)
                && !_workspaceOwner.IsArchived(target.TargetId)
                && _workspaceOwner.IsPinned(target.TargetId),
            Origin: Origin,
            IconKey: "unpin"));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.session.rename",
            Surface: ContextMenuSurfaces.SidebarSession,
            Label: "重命名",
            Execute: target =>
            {
                if (string.IsNullOrWhiteSpace(target.TargetId)) return;
                OpenRenameSessionModal(target.TargetId, target.DisplayText);
            },
            Group: "session.primary",
            Order: 200,
            Priority: BuiltIn,
            Origin: Origin,
            IconKey: "rename",
            ShortcutText: renameShortcut));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.session.branch",
            Surface: ContextMenuSurfaces.SidebarSession,
            Label: "分叉会话",
            Execute: target =>
            {
                if (!string.IsNullOrWhiteSpace(target.TargetId))
                    _ = SendBranchSessionAsync(target.TargetId);
            },
            Group: "session.primary",
            Order: 300,
            Priority: BuiltIn,
            Origin: Origin,
            IconKey: "fork",
            ShortcutText: forkShortcut));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.session.copy-id",
            Surface: ContextMenuSurfaces.SidebarSession,
            Label: "复制 Session ID",
            Execute: target =>
            {
                if (string.IsNullOrWhiteSpace(target.TargetId)) return;
                _ = CopyTextWithToastAsync(target.TargetId, "Session ID 已复制", "复制失败，请重试");
            },
            Group: "session.id",
            Order: 450,
            Priority: BuiltIn,
            Origin: Origin,
            IconKey: "copy"));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.session.open-in-app",
            Surface: ContextMenuSurfaces.SidebarSession,
            Label: "在应用中打开",
            Execute: _ => { },
            Group: "session.id",
            Order: 500,
            Priority: BuiltIn,
            When: target => ResolveSessionDirectory(target) is not null
                && OpenInAppService.DetectInstalledTargets().Count > 0,
            Origin: Origin,
            IconKey: "open-in-app",
            SubItemsProvider: target =>
            {
                var dir = ResolveSessionDirectory(target);
                if (dir is null) return [];
                var apps = OpenInAppService.DetectInstalledTargets();
                if (apps.Count == 0) return [];
                return apps.Select((app, idx) => new ContextMenuContribution(
                    Id: $"builtin.session.open-in-app.{app.Id}",
                    Surface: ContextMenuSurfaces.SidebarSession,
                    Label: app.Label,
                    Execute: _ => OpenWorkspaceInApp(app.Id, dir),
                    Group: "open-in-app",
                    Order: idx,
                    Priority: BuiltIn,
                    Origin: Origin,
                    IconKey: $"app:{app.Id}")).ToArray();
            }));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.session.archive",
            Surface: ContextMenuSurfaces.SidebarSession,
            Label: "归档会话",
            Execute: target =>
            {
                if (string.IsNullOrWhiteSpace(target.TargetId)) return;
                ArchiveSessionWithToast(target.TargetId);
            },
            Group: "session.archive",
            Order: 600,
            Priority: BuiltIn,
            When: target => !string.IsNullOrWhiteSpace(target.TargetId)
                && !_workspaceOwner.IsArchived(target.TargetId),
            Origin: Origin,
            IconKey: "archive",
            ShortcutText: archiveShortcut));

        _contextMenus.Register(new ContextMenuContribution(
            Id: "builtin.session.unarchive",
            Surface: ContextMenuSurfaces.SidebarSession,
            Label: "取消归档",
            Execute: target =>
            {
                if (string.IsNullOrWhiteSpace(target.TargetId)) return;
                _workspaceOwner.SetArchived(target.TargetId, false);
            },
            Group: "session.archive",
            Order: 600,
            Priority: BuiltIn,
            When: target => !string.IsNullOrWhiteSpace(target.TargetId)
                && _workspaceOwner.IsArchived(target.TargetId),
            Origin: Origin,
            IconKey: "unarchive"));
    }

    private void ArchiveSessionWithToast(string sessionId)
    {
        if (_workspaceOwner.SetArchived(sessionId, true))
        {
            if (_selectedSessionId == sessionId)
                SelectSession(null);
            ShowToast(
                "会话已归档，可",
                DshToastTone.Info,
                actions:
                [
                    new DshToastAction("撤销", () => _workspaceOwner.SetArchived(sessionId, false)),
                    new DshToastAction("筛选已归档会话", () => _workspaceOwner.SetArchivedFilter(ArchivedFilter.Show)),
                ]);
        }
    }

    /// <summary>1:1 对齐 DSH <c>WorkspaceDialogs.tsx</c>：重命名工作区弹窗（含实时重名冲突校验）。</summary>
    private void OpenRenameWorkspaceModal(string workspacePath, string? currentTitle)
    {
        if (_handles.Remove(TextPromptModalSlug, out var old))
            old.Dispose();

        void Dismiss()
        {
            if (_handles.Remove(TextPromptModalSlug, out var h))
                h.Dispose();
        }

        var initial = string.IsNullOrWhiteSpace(currentTitle)
            ? _workspaceOwner.DisplayNameOf(workspacePath)
            : currentTitle.Trim();

        var input = new TKCode.Arc.Input
        {
            Text = initial,
            PlaceholderText = "工作区名称",
            Size = TKCode.Arc.ControlSize.Small,
        };
        var errorBlock = new TextBlock
        {
            FontSize = 12,
            IsVisible = false,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        DshTheme.Bind(errorBlock, TextBlock.ForegroundProperty, () => DshTheme.Danger);

        var cancelBtn = new TKCode.Arc.Button
        {
            Content = "取消",
            Variant = TKCode.Arc.ButtonVariant.Secondary,
            Size = TKCode.Arc.ControlSize.Small,
        };
        cancelBtn.Click += (_, _) => Dismiss();

        var okBtn = new TKCode.Arc.Button
        {
            Content = "重命名",
            Variant = TKCode.Arc.ButtonVariant.Primary,
            Size = TKCode.Arc.ControlSize.Small,
            IsEnabled = false,
        };

        void Validate()
        {
            var trimmed = input.Text?.Trim() ?? string.Empty;
            var dup = trimmed.Length > 0 && _workspaceOwner.HasDuplicateWorkspaceTitle(workspacePath, trimmed);
            errorBlock.Text = dup ? $"已存在名为“{trimmed}”的工作区。" : string.Empty;
            errorBlock.IsVisible = dup;
            okBtn.IsEnabled = trimmed.Length > 0
                && !string.Equals(trimmed, initial, StringComparison.Ordinal)
                && !dup;
        }

        void Submit()
        {
            Validate();
            if (!okBtn.IsEnabled) return;
            var trimmed = input.Text!.Trim();
            Dismiss();
            _workspaceOwner.RenameWorkspace(workspacePath, trimmed);
        }

        input.TextChanged += (_, _) => Validate();
        okBtn.Click += (_, _) => Submit();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; Submit(); }
            else if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; Dismiss(); }
        };

        var body = new StackPanel { Spacing = 8, Children = { input, errorBlock } };
        var footer = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Children = { cancelBtn, okBtn },
        };

        var modal = DshModalSurface.Create(
            title: "重命名工作区",
            body: body,
            footer: footer,
            width: 420,
            onDismiss: Dismiss,
            cardAutomationId: "RenameWorkspaceModalCard");

        _handles[TextPromptModalSlug] = _slots.Register(ReservedSlots.Overlay, new SlotOccupant(
            TextPromptModalSlug,
            Priority: 140,
            MakeTemplate(() => modal.Root))
        {
            Origin = SlotOccupantOrigin.BuiltIn,
        });

        modal.PlayEntrance();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => input.Focus());
    }

    /// <summary>1:1 对齐 DSH <c>WorkspaceDialogs.tsx</c>：删除工作区确认弹窗（不删文件夹与日志，会话归入「未分组」）。</summary>
    private void OpenDeleteWorkspaceConfirmModal(string workspacePath, string displayName)
    {
        if (_handles.Remove(TextPromptModalSlug, out var old))
            old.Dispose();

        void Dismiss()
        {
            if (_handles.Remove(TextPromptModalSlug, out var h))
                h.Dispose();
        }

        var desc = new TextBlock
        {
            Text = $"将把“{displayName}”从工作区列表中移除。文件夹与会话记录会保留，其会话将显示在“未分组”下。",
            FontSize = 13,
            LineHeight = 20,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        DshTheme.Bind(desc, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var cancelBtn = new TKCode.Arc.Button
        {
            Content = "取消",
            Variant = TKCode.Arc.ButtonVariant.Secondary,
            Size = TKCode.Arc.ControlSize.Small,
        };
        cancelBtn.Click += (_, _) => Dismiss();

        var deleteLabel = new TextBlock
        {
            Text = "删除工作区",
            FontSize = 13,
            FontWeight = Avalonia.Media.FontWeight.Medium,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        DshTheme.Bind(deleteLabel, TextBlock.ForegroundProperty, () => DshTheme.Danger);
        var deleteBtn = new TKCode.Arc.Button
        {
            Content = deleteLabel,
            Variant = TKCode.Arc.ButtonVariant.Secondary,
            Size = TKCode.Arc.ControlSize.Small,
        };
        deleteBtn.Click += (_, _) =>
        {
            Dismiss();
            _workspaceOwner.DeleteWorkspace(workspacePath);
        };

        var footer = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Children = { cancelBtn, deleteBtn },
        };

        var modal = DshModalSurface.Create(
            title: "删除工作区",
            body: desc,
            footer: footer,
            width: 440,
            onDismiss: Dismiss,
            cardAutomationId: "DeleteWorkspaceModalCard");

        _handles[TextPromptModalSlug] = _slots.Register(ReservedSlots.Overlay, new SlotOccupant(
            TextPromptModalSlug,
            Priority: 140,
            MakeTemplate(() => modal.Root))
        {
            Origin = SlotOccupantOrigin.BuiltIn,
        });

        modal.PlayEntrance();
    }

    private void OpenRenameSessionModal(string sessionId, string? currentTitle)
    {
        ShowTextPromptModal(
            title: "重命名会话",
            placeholder: "输入新的会话标题",
            initialValue: currentTitle ?? string.Empty,
            confirmText: "保存",
            onConfirm: newTitle => _ = SendRenameSessionAsync(sessionId, newTitle));
    }

    private void OpenGoalPromptModal(SessionGoalSnapshot? existing)
    {
        if (string.IsNullOrWhiteSpace(_selectedSessionId))
        {
            _conversation.Add(new NoticeItem
            {
                At = DateTimeOffset.Now,
                Id = $"notice-{Guid.NewGuid():N}"[..16],
                Level = NoticeLevel.Info,
                Text = "请先创建或打开一个会话后再设置会话目标。",
            });
            return;
        }

        var isEdit = existing is not null;
        ShowTextPromptModal(
            title: isEdit ? "编辑会话目标" : "设置会话目标",
            placeholder: "例如：重构登录模块并补充单元测试",
            initialValue: existing?.Objective ?? string.Empty,
            confirmText: isEdit ? "更新目标" : "创建目标",
            onConfirm: objective =>
                _ = SendGoalActionAsync(isEdit ? GoalCommandAction.Edit : GoalCommandAction.Create, objective));
    }

    /// <summary>通用居中文本输入弹层（复用 ReservedSlots.Overlay，供会话重命名与目标编辑使用）。</summary>
    private void ShowTextPromptModal(
        string title,
        string placeholder,
        string initialValue,
        string confirmText,
        Action<string> onConfirm)
    {
        if (_handles.Remove(TextPromptModalSlug, out var oldHandle))
            oldHandle.Dispose();

        void Dismiss()
        {
            if (_handles.Remove(TextPromptModalSlug, out var h))
                h.Dispose();
        }

        var input = new TKCode.Arc.Input
        {
            Text = initialValue,
            PlaceholderText = placeholder,
            IsLabelVisible = false,
            Size = TKCode.Arc.ControlSize.Small,
        };

        void Submit()
        {
            var value = input.Text?.Trim();
            if (string.IsNullOrWhiteSpace(value)) return;
            Dismiss();
            onConfirm(value);
        }

        var cancelBtn = new TKCode.Arc.Button
        {
            Content = "取消",
            Variant = TKCode.Arc.ButtonVariant.Secondary,
            Size = TKCode.Arc.ControlSize.Small,
        };
        cancelBtn.Click += (_, _) => Dismiss();

        var okBtn = new TKCode.Arc.Button
        {
            Content = confirmText,
            Variant = TKCode.Arc.ButtonVariant.Primary,
            Size = TKCode.Arc.ControlSize.Small,
        };
        okBtn.Click += (_, _) => Submit();

        input.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; Submit(); }
            else if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; Dismiss(); }
        };

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Children = { cancelBtn, okBtn },
        };

        var modal = DshModalSurface.Create(
            title: title,
            body: input,
            footer: buttons,
            width: 420,
            onDismiss: Dismiss,
            cardAutomationId: "TextPromptModalCard");

        _handles[TextPromptModalSlug] = _slots.Register(ReservedSlots.Overlay, new SlotOccupant(
            TextPromptModalSlug,
            Priority: 140,
            MakeTemplate(() => modal.Root))
        {
            Origin = SlotOccupantOrigin.BuiltIn,
        });

        modal.PlayEntrance();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => input.Focus());
    }

    private async Task SendRenameSessionAsync(string sessionId, string newTitle)
    {
        try
        {
            await _engine.SendAsync(new RenameSessionCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sessionId,
                Title = newTitle,
            });
            if (string.Equals(_selectedSessionId, sessionId, StringComparison.Ordinal))
                _conversation.SetHeaderTitle(newTitle);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 重命名会话失败：{ex.Message}");
        }
    }

    private async Task SendDeleteSessionAsync(string sessionId)
    {
        try
        {
            await _engine.SendAsync(new DeleteSessionCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sessionId,
            });
            _sessionChanges.Remove(sessionId);
            _sessionUsage.Remove(sessionId);
            _sessionTurnUsages.Remove(sessionId);
            if (string.Equals(_selectedSessionId, sessionId, StringComparison.Ordinal))
            {
                SelectSession(null);
                _conversation.Clear();
                _conversation.SetHeaderTitle(null);
                _conversation.Composer.SetGoal(null);
                _trajectory.Clear();
                RefreshTrajectory();
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 删除会话失败：{ex.Message}");
        }
    }

    private async Task SendBranchSessionAsync(string sessionId)
    {
        try
        {
            var reqId = Guid.NewGuid().ToString("N");
            _selectedCreateRequest = reqId;
            await _engine.SendAsync(new BranchSessionCommand
            {
                RequestId = reqId,
                SessionId = sessionId,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 分支会话失败：{ex.Message}");
        }
    }

    private void OpenWorkspaceFileExternally(string relativePath)
    {
        try
        {
            var baseWs = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory;
            var root = Path.GetFullPath(baseWs);
            var target = Path.GetFullPath(Path.Combine(root, relativePath));
            var rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var inside = target.Equals(root, StringComparison.OrdinalIgnoreCase)
                         || target.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
            if (!inside || !File.Exists(target)) return;

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 外部打开文件失败：{ex.Message}");
        }
    }

    private void RevealWorkspaceDirectoryInOs(string relativePath)
    {
        try
        {
            var baseWs = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory;
            var root = Path.GetFullPath(baseWs);
            var target = string.IsNullOrWhiteSpace(relativePath)
                ? root
                : Path.GetFullPath(Path.Combine(root, relativePath));
            var rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var inside = target.Equals(root, StringComparison.OrdinalIgnoreCase)
                         || target.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
            if (!inside || !Directory.Exists(target)) return;

            if (OperatingSystem.IsMacOS())
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "open",
                    ArgumentList = { target },
                    UseShellExecute = false,
                });
            }
            else
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = target,
                    UseShellExecute = true,
                });
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 打开目录失败：{ex.Message}");
        }
    }

    private void OpenWorkspaceTerminalInDirectory(string relativePath)
    {
        try
        {
            var baseWs = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory;
            var root = Path.GetFullPath(baseWs);
            var target = string.IsNullOrWhiteSpace(relativePath)
                ? root
                : Path.GetFullPath(Path.Combine(root, relativePath));
            var rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var inside = target.Equals(root, StringComparison.OrdinalIgnoreCase)
                         || target.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
            if (!inside || !Directory.Exists(target)) return;

            _rightDock.SelectTab(RightDock.Keys.Terminal);
            if (_rightDock.Terminal is { } term && !string.IsNullOrWhiteSpace(relativePath))
            {
                var escaped = target.Replace("'", "'\\''");
                term.SendInput(System.Text.Encoding.UTF8.GetBytes($"cd '{escaped}'\n"));
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 在终端切换目录失败：{ex.Message}");
        }
    }

    private async Task CopyTextToClipboardAsync(string text)
    {
        try
        {
            if (Clipboard is { } cb)
                await cb.SetTextAsync(text);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 复制到剪贴板失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 把命令面板注册进 overlay slot。
    /// </summary>
    /// <remarks>
    /// <b>它不在 <see cref="BuiltInModules.All"/> 里</b>：那张表描述的是"占据某个固定位置的
    /// 内容块"，而命令面板是浮层。放进 overlay 的额外好处是第三方 UI 插件可以注册
    /// 自己的命令面板顶掉它。
    /// <para>
    /// <b>会话列表变化时要重建命令项</b>：命令面板里的会话条目是构建时快照的，
    /// 不重建会表现为"新建的会话在 Cmd+K 里搜不到"。
    /// </para>
    /// </remarks>
    private void RegisterCommandPalette()
    {
        RebuildCommandPalette();
    }

    /// <summary>重建命令面板的占位者（会话列表变了就调一次）。</summary>
    private void RebuildCommandPalette()
    {
        if (_handles.Remove(CommandPaletteSlug, out var old)) old.Dispose();

        _handles[CommandPaletteSlug] = _slots.Register(ReservedSlots.Overlay, new SlotOccupant(
            CommandPaletteSlug,
            Priority: 100,      // 内置层：插件想替换给更小值
            Template: MakeTemplate(() =>
            {
                _commandPalette = CommandPaletteModule.Build(_currentSessions, RunCommand, _workspaceOwner.RecentWorkspaces);
                return CommandPaletteModule.AsOverlay(_commandPalette);
            }))
        {
            Origin = SlotOccupantOrigin.BuiltIn,
        });
    }

    /// <summary>
    /// 把连接状态翻成中文，附上细节。
    /// </summary>
    /// <remarks>
    /// <b>必须翻</b>：这个值直接显示在设置页的"诊断"里，混进一个
    /// <c>Connected</c> 会在满屏中文里格外突兀——而且它不是给开发者看的
    /// 日志，是给用户看的状态。
    /// </remarks>
    private static string DescribeConnection(EngineConnectionState state, string? detail)
    {
        var word = state switch
        {
            EngineConnectionState.Connected => "已连接 · " + DougongDesktop.App.Services.DesktopMonitorStatus.Summary(),
            EngineConnectionState.Connecting => "连接中",
            EngineConnectionState.Starting => "启动中",
            EngineConnectionState.Failed => "连接失败",
            EngineConnectionState.Disconnected => "未连接",
            _ => state.ToString(),
        };

        return string.IsNullOrWhiteSpace(detail) ? word : $"{word} · {detail}";
    }

    /// <summary>
    /// 构建（并补齐数据）设置面板。
    /// </summary>
    /// <remarks>
    /// <b>为什么要在这里补喂</b>：<c>models/list</c> 只在连接时发一次，
    /// 而设置页是惰性构建的。用户先看会话、之后再点设置是完全正常的路径——
    /// 那时缓存里已有目录，补一次就对了。不补的话，首次打开设置页
    /// 会看到一片"—"，很容易被当成"引擎没报模型目录"。
    /// </remarks>
    private SettingsView EnsureSettingsView()
    {
        if (_settingsView is null)
        {
            _settingsView = new SettingsView();
            // 仅在首次构建时绑定事件，防止反复打开设置叠加重复回调
            _settingsView.PermissionPresetRequested += key => _ = SendPermissionSwitchAsync(key);
            _settingsView.WorkDetailRequested += SaveWorkDetail;
            _settingsView.ThemeAppearanceRequested += OnThemeAppearanceRequested;
            _settingsView.ReducedMotionRequested += OnReducedMotionRequested;
            _settingsView.NotificationsRequested += enabled => Shell?.SaveNotificationsEnabled(enabled);
            _settingsView.MemorySaveRequested += (k, v, scope) => _ = SendSaveMemoryAsync(k, v, scope);
            _settingsView.MemoryDeleteRequested += id => _ = SendDeleteMemoryAsync(id);
            _settingsView.ProjectDecisions.Requested += command => _ = SendProjectMemoryAsync(command);
            _settingsView.TaskHandoffs.Requested += command => _ = SendTaskHandoffAsync(command);
            _settingsView.AutoHarness.RefreshRequested += () => _ = SendVoiceCommandAsync(new GetHarnessOverviewCommand { RequestId = Guid.NewGuid().ToString("N") });
            _settingsView.AutoHarness.ReviewRequested += command => _ = SendVoiceCommandAsync(command);
            _settingsView.TaskHandoffs.ContextLinkRequested += reference =>
            {
                _rightDock.TaskContext.LinkHandoff(reference);
                _rightDock.SelectTab(RightDock.Keys.Context);
            };
            _settingsView.McpServerSaveRequested += srv => _ = SendSaveMcpServerAsync(srv);
            _settingsView.McpServerDeleteRequested += id => _ = SendDeleteMcpServerAsync(id);
            _settingsView.ProviderConfigSaveRequested += cmd => _ = SendProviderConfigUpdateAsync(cmd);
            _settingsView.ProviderProfileDeleteRequested += pid => _ = SendDeleteProviderProfileAsync(pid);
            _settingsView.FetchProviderModelsRequested += cmd => _ = SendFetchProviderModelsAsync(cmd);
            _settingsView.AgentPresetSaveRequested += preset => _ = SendSaveAgentPresetAsync(preset);
            _settingsView.AgentPresetDeleteRequested += id => _ = SendDeleteAgentPresetAsync(id);
            _settingsView.AgentPresetActivateRequested += id => _ = SendActivateAgentPresetAsync(id);
            _settingsView.ModelSelectWithProviderRequested += (modelId, providerId) =>
                _ = SendModelSwitchAsync(modelId, providerId);
            _settingsView.BuiltInPluginsUpdateRequested += cmd => _ = SendBuiltInPluginsUpdateAsync(cmd);
            _settingsView.ReconnectRequested += () => _ = ReconnectEngineAsync();
            _settingsView.OpenPluginsRequested += () =>
            {
                _settingsModal?.Close();
                _vm.ActivePanel = "plugins";
            };
            _settingsView.OpenBuiltInPluginInManagerRequested += pluginId =>
            {
                _settingsModal?.Close();
                _vm.ActivePanel = "plugins";
                _pluginsView?.OpenBuiltInPluginDetail(pluginId);
            };
        }

        if (_lastCatalog is { } catalog)
            _settingsView.SetModelCatalog(catalog.Models, catalog.Providers, catalog.Current);

        if (_lastProviderConfig is { } providerCfg)
            _settingsView.SetProviderConfig(providerCfg);

        _settingsView.SetPlugins(_uiPlugins.Loaded);

        _settingsView.SetDiagnostics(
            engineState: _connectionState is { } st ? DescribeConnection(st, _connectionDetail) : "未连接",
            providerProtocol: _lastProviderConfig?.Protocol
                ?? Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_PROTOCOL")
                ?? "openai",
            checkCount: ArchitectureCheckCount);

        if (_lastPermissionState is { } presets)
            _settingsView.SetPermissionPresets(presets);

        _settingsView.SetWorkDetail(
            Shell?.Settings.TranscriptView,
            Shell?.Settings.CollapseTiming,
            Shell?.Settings.FoldedReplies);

        _settingsView.SetThemeAppearance(Shell?.Settings.ThemeAppearance);
        _settingsView.SetReducedMotion(Shell?.Settings.ReducedMotion == true);
        _settingsView.SetNotificationsEnabled(Shell?.Settings.NotificationsEnabled ?? true);
        _settingsView.SetMemories(_lastMemories);
        _settingsView.ProjectDecisions.SetWorkspace(_workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory);
        _settingsView.TaskHandoffs.SetContext(_workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory, _selectedSessionId);
        if (_lastHandoffs is { } handoffs) _settingsView.TaskHandoffs.Apply(handoffs);
        if (_lastProjectMemories is { } decisions) _settingsView.ProjectDecisions.Apply(decisions);
        _settingsView.SetMcpServers(_lastMcpServers);
        _settingsView.SetAgentPresets(_lastAgentPresets);
        _settingsView.SetExperimentalStates(Shell?.Settings.ExperimentalPlugins);
        _settingsView.SetDshBundles(_lastDshBundles);
        if (_lastBuiltInPluginsConfig is { } builtInCfg)
            _settingsView.SetBuiltInPluginsConfig(builtInCfg);

        return _settingsView;
    }

    private Control BuildSettingsPanel() => EnsureSettingsView();

    /// <summary>以 dsh 桌面端居中模态弹窗形式打开设置（不顶掉背后的对话与右栏）。</summary>
    private void OpenSettingsModal(int? sectionIndex = null)
    {
        var view = EnsureSettingsView();
        if (_settingsModal is null)
        {
            _settingsModal = new SettingsModalOverlay(view);
            _settingsModal.Closed += () => RefreshSidebar();
            _settingsModal.OpenConfigFileRequested += OpenProviderConfigFile;
            _handles[SettingsModalSlug] = _slots.Register(ReservedSlots.Overlay, new SlotOccupant(
                SettingsModalSlug,
                Priority: 120,
                MakeTemplate(() => _settingsModal))
            {
                Origin = SlotOccupantOrigin.BuiltIn,
            });
        }

        _settingsModal.Open(sectionIndex);
        _ = RequestProviderConfigAsync();
        _ = RequestMemoriesAndMcpAsync();
        _ = RequestAgentPresetsAsync();
        _ = RequestDshPluginStateAsync();
        _ = SendVoiceCommandAsync(new GetHarnessOverviewCommand { RequestId = Guid.NewGuid().ToString("N") });
    }

    private void OpenProviderConfigFile()
    {
        try
        {
            var dir = AppSettings.DirectoryPath;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "provider-config.json");
            if (!File.Exists(path))
                File.WriteAllText(path, "{}\n");

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 打开配置文件失败：{ex.Message}");
        }
    }

    private async Task SendDeleteProviderProfileAsync(string providerId)
    {
        try
        {
            await _engine.SendAsync(new DeleteProviderProfileCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ProviderId = providerId,
            });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[ui] 删除提供商档案失败：{ex.Message}"); }
    }

    private async Task SendFetchProviderModelsAsync(FetchProviderModelsCommand cmd)
    {
        try
        {
            await _engine.SendAsync(cmd);
        }
        catch (Exception ex)
        {
            _settingsView?.ApplyFetchedProviderModels(new ProviderModelsFetchedEvent
            {
                Sequence = 0,
                RequestId = cmd.RequestId,
                ProviderId = cmd.ProviderId,
                Models = [],
                Error = $"无法连接到本地引擎：{ex.Message}",
            });
        }
    }

    private async Task RequestAgentPresetsAsync()
    {
        try
        {
            await _engine.SendAsync(new ListAgentPresetsCommand { RequestId = Guid.NewGuid().ToString("N") });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[ui] 拉取 Agent 预设失败：{ex.Message}"); }
    }

    private async Task SendSaveAgentPresetAsync(AgentPresetInfo preset)
    {
        try
        {
            await _engine.SendAsync(new SaveAgentPresetCommand { RequestId = Guid.NewGuid().ToString("N"), Preset = preset });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[ui] 保存 Agent 预设失败：{ex.Message}"); }
    }

    private async Task SendDeleteAgentPresetAsync(string id)
    {
        try
        {
            await _engine.SendAsync(new DeleteAgentPresetCommand { RequestId = Guid.NewGuid().ToString("N"), Id = id });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[ui] 删除 Agent 预设失败：{ex.Message}"); }
    }

    private async Task SendActivateAgentPresetAsync(string id)
    {
        try
        {
            await _engine.SendAsync(new ActivateAgentPresetCommand { RequestId = Guid.NewGuid().ToString("N"), Id = id });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[ui] 激活 Agent 预设失败：{ex.Message}"); }
    }

    private async Task RequestMemoriesAndMcpAsync()
    {
        try
        {
            await _engine.SendAsync(new TaskHandoffCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Workspace = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory,
            });
            await _engine.SendAsync(new ProjectMemoryCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Workspace = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory,
            });
            await _engine.SendAsync(new ListMemoriesCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Workspace = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory,
            });
            await _engine.SendAsync(new ListMcpServersCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
            });
            await _engine.SendAsync(new GetBuiltInPluginsConfigCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 拉取记忆、MCP 或内置插件配置失败：{ex.Message}");
        }
    }

    private async Task SendBuiltInPluginsUpdateAsync(UpdateBuiltInPluginsConfigCommand cmd)
    {
        try
        {
            await _engine.SendAsync(cmd with { RequestId = Guid.NewGuid().ToString("N") });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 保存内置插件配置失败：{ex.Message}");
            var fallback = _lastBuiltInPluginsConfig ?? new BuiltInPluginsConfigSnapshot(
                new SubagentPluginConfig(),
                new WebSearchPluginConfig(),
                new AgentLoopPluginConfig(),
                new ShellPluginConfig());
            _settingsView?.SetBuiltInPluginsConfig(fallback, saved: false, error: ex.Message);
            _pluginsView?.SetBuiltInPluginsConfig(fallback, saved: false, error: ex.Message);
        }
    }

    private async Task SendSaveMemoryAsync(string key, string value, string scope)
    {
        try
        {
            await _engine.SendAsync(new SaveMemoryCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Key = key,
                Value = value,
                Scope = scope,
                Workspace = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory,
            });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[ui] 保存记忆失败：{ex.Message}"); }
    }

    private async Task SendDeleteMemoryAsync(string artifactId)
    {
        try
        {
            await _engine.SendAsync(new DeleteMemoryCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ArtifactId = artifactId,
                Workspace = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory,
            });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[ui] 删除记忆失败：{ex.Message}"); }
    }

    private async Task SendTaskHandoffAsync(TaskHandoffCommand command)
    {
        try
        {
            if (command.Operation == "resume") _pendingHandoffCreates.Add(command.RequestId);
            await _engine.SendAsync(command);
        }
        catch
        {
            _pendingHandoffCreates.Remove(command.RequestId);
            _settingsView?.TaskHandoffs.ShowTransportError(command.RequestId);
        }
    }

    private async Task SendTaskContextAsync(TaskContextCommand command)
    {
        try { await _engine.SendAsync(command); }
        catch { _rightDock.TaskContext.ShowTransportError(command.RequestId); }
    }

    private async Task SendProjectMemoryAsync(ProjectMemoryCommand command)
    {
        try { await _engine.SendAsync(command); }
        catch { _settingsView?.ProjectDecisions.ShowTransportError(command.RequestId); }
    }

    private async Task SendSaveMcpServerAsync(McpServerConfig server)
    {
        try
        {
            await _engine.SendAsync(new SaveMcpServerCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Server = server,
            });
        }
        catch (Exception ex) { Console.Error.WriteLine("[ui] 保存 MCP 配置失败：" + ex.Message); }
    }

    private async Task SendDeleteMcpServerAsync(string id)
    {
        try
        {
            await _engine.SendAsync(new DeleteMcpServerCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Id = id,
            });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[ui] 删除 MCP 配置失败：{ex.Message}"); }
    }

    private async Task RequestScheduledTasksAsync()
    {
        try
        {
            await _engine.SendAsync(new ListScheduledTasksCommand { RequestId = Guid.NewGuid().ToString("N") });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[ui] 拉取定时任务失败：{ex.Message}"); }
    }

    private async Task SendSaveScheduledTaskAsync(ScheduledTaskInfo task)
    {
        try
        {
            await _engine.SendAsync(new SaveScheduledTaskCommand { RequestId = Guid.NewGuid().ToString("N"), Task = task });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[ui] 保存定时任务失败：{ex.Message}"); }
    }

    private async Task SendDeleteScheduledTaskAsync(string id)
    {
        try
        {
            await _engine.SendAsync(new DeleteScheduledTaskCommand { RequestId = Guid.NewGuid().ToString("N"), Id = id });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[ui] 删除定时任务失败：{ex.Message}"); }
    }

    private async Task SendRunScheduledTaskAsync(string id)
    {
        try
        {
            await _engine.SendAsync(new RunScheduledTaskCommand { RequestId = Guid.NewGuid().ToString("N"), Id = id });
        }
        catch (Exception ex) { Console.Error.WriteLine($"[ui] 手动运行定时任务失败：{ex.Message}"); }
    }

    private void RefreshComposerModels()
    {
        if (_lastProviderConfig is null) return;

        var (models, providers) = ModelProjection.BuildConfiguredComposerModels(
            _lastProviderConfig,
            _lastCatalog?.Models);

        _conversation.Composer.SetModels(models, providers);
        var currentModel = !string.IsNullOrWhiteSpace(_lastProviderConfig.Model)
            ? _lastProviderConfig.Model
            : _lastCatalog?.Current;
        _conversation.Composer.SelectModel(currentModel);
        _conversation.Composer.SetNeedsModelConfiguration(models.Count == 0);
    }

    private async Task RequestProviderConfigAsync()
    {
        try
        {
            await _engine.SendAsync(new GetProviderConfigCommand { RequestId = Guid.NewGuid().ToString("N") });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 读取提供商配置失败：{ex.Message}");
        }
    }

    private async Task SendProviderConfigUpdateAsync(UpdateProviderConfigCommand cmd)
    {
        try
        {
            await _engine.SendAsync(cmd);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 更新提供商配置失败：{ex.Message}");
            if (_lastProviderConfig is { } cfg)
                _settingsView?.SetProviderConfig(cfg, saved: false, error: ex.Message);
        }
    }

    private Task SendModelSwitchAsync(string modelId, string? providerId = null)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return Task.CompletedTask;
        return SendProviderConfigUpdateAsync(new UpdateProviderConfigCommand
        {
            RequestId = Guid.NewGuid().ToString("N"),
            ProviderId = string.IsNullOrWhiteSpace(providerId) ? null : providerId.Trim(),
            Model = modelId.Trim(),
        });
    }

    private async Task ReconnectEngineAsync()
    {
        try
        {
            var ok = await _engine.ConnectAsync();
            if (!ok) return;
            await _engine.SendAsync(new ListSessionsCommand { RequestId = Guid.NewGuid().ToString("N") });
            await _engine.SendAsync(new ListModelsCommand { RequestId = Guid.NewGuid().ToString("N") });
            await _engine.SendAsync(new GetProviderConfigCommand { RequestId = Guid.NewGuid().ToString("N") });
            await _engine.SendAsync(new GetBuiltInPluginsConfigCommand { RequestId = Guid.NewGuid().ToString("N") });
            await _engine.SendAsync(new ListPermissionPresetsCommand { RequestId = Guid.NewGuid().ToString("N") });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 重连引擎失败：{ex.Message}");
        }
    }

    private void OnThemeAppearanceRequested(string mode)
    {
        DshTheme.ApplyAppearance(mode);
        Shell?.SaveThemeAppearance(mode);
    }

    private void OnReducedMotionRequested(bool enabled)
    {
        DshMotion.ReducedMotion = enabled;
        Shell?.SaveReducedMotion(enabled);
        _settingsView?.SetReducedMotion(enabled);
        RebuildCommandPalette();
        ShowToast(enabled ? "已开启减弱动效" : "已恢复界面动效");
    }

    private void OnWindowKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        var primary = OperatingSystem.IsMacOS()
            ? Avalonia.Input.KeyModifiers.Meta
            : Avalonia.Input.KeyModifiers.Control;

        if (e.KeyModifiers == primary)
        {
            switch (e.Key)
            {
                case Avalonia.Input.Key.N:
                    e.Handled = true;
                    OnSidebarSelect(SidebarView.NewSessionKey);
                    return;
                case Avalonia.Input.Key.OemComma:
                    e.Handled = true;
                    OnSidebarSelect(SidebarView.SettingsKey);
                    return;
                case Avalonia.Input.Key.B:
                    e.Handled = true;
                    Shell?.ToggleSidebar();
                    return;
                case Avalonia.Input.Key.OemPipe:
                case Avalonia.Input.Key.OemBackslash:
                    e.Handled = true;
                    Shell?.ToggleRightbar();
                    return;
                case Avalonia.Input.Key.P:
                    e.Handled = true;
                    Shell?.SetRightbarVisible(true);
                    _rightDock.SelectTab(RightDock.Keys.Files);
                    _ = RequestDirectoryAsync(_rightDock.CurrentDirectory);
                    return;
                case Avalonia.Input.Key.T:
                    e.Handled = true;
                    Shell?.SetRightbarVisible(true);
                    _rightDock.SelectTab(RightDock.Keys.Browser);
                    return;
            }
        }

        // 对齐 DSH shortcuts.ts：⌥⌘G 重命名会话 / ⌥⌘F 分叉会话 / ⇧⌘A 归档会话
        if (e.KeyModifiers == (primary | Avalonia.Input.KeyModifiers.Alt))
        {
            if (e.Key == Avalonia.Input.Key.G && !string.IsNullOrWhiteSpace(_selectedSessionId))
            {
                var current = _currentSessions?.FirstOrDefault(s => string.Equals(s.Id, _selectedSessionId, StringComparison.Ordinal));
                if (current is not null && !_workspaceOwner.IsArchived(current.Id))
                {
                    e.Handled = true;
                    OpenRenameSessionModal(current.Id, current.Title);
                    return;
                }
            }
            if (e.Key == Avalonia.Input.Key.F && !string.IsNullOrWhiteSpace(_selectedSessionId))
            {
                e.Handled = true;
                _ = SendBranchSessionAsync(_selectedSessionId);
                return;
            }
        }

        if (e.KeyModifiers == (primary | Avalonia.Input.KeyModifiers.Shift)
            && e.Key == Avalonia.Input.Key.A
            && !string.IsNullOrWhiteSpace(_selectedSessionId)
            && !_workspaceOwner.IsArchived(_selectedSessionId))
        {
            e.Handled = true;
            ArchiveSessionWithToast(_selectedSessionId);
            return;
        }

        // ^ `（Control + 反引号）对齐 dsh「新建终端」快捷键
        if (e.KeyModifiers == Avalonia.Input.KeyModifiers.Control
            && e.Key == Avalonia.Input.Key.OemTilde)
        {
            e.Handled = true;
            Shell?.SetRightbarVisible(true);
            _rightDock.SelectTab(RightDock.Keys.Terminal);
            return;
        }

        if (e.Key == Avalonia.Input.Key.Escape && e.KeyModifiers == Avalonia.Input.KeyModifiers.None)
        {
            if (_settingsModal is { IsOpen: true })
            {
                _settingsModal.Close();
                e.Handled = true;
                return;
            }

            if (_rightDock.Preview is not null && _rightDock.ActiveTab == RightDock.Keys.Files
                && _rightDock.Preview.CurrentPath is not null)
            {
                _rightDock.CloseFilePreview();
                e.Handled = true;
                return;
            }

            if (_vm.ActivePanel is "settings" or "plugins" or "tasks" or "dsh-plugin")
            {
                _vm.ActivePanel = ReservedSlots.Conversation;
                e.Handled = true;
            }
        }
    }

    /// <summary>构建（并补齐数据）插件管理与市场面板（P8e E1 + E2 + E3）。</summary>
    private Control BuildPluginsPanel()
    {
        if (_pluginsView is null)
        {
            _pluginsView = new PluginsView();
            _pluginsView.UnloadRequested += UnloadUiPlugin;
            _pluginsView.ReloadRequested += ReloadUiPlugins;
            _pluginsView.BrowseDirectoryRequested += () => _ = PickPluginDirectoryAsync();
            _pluginsView.ClearDirectoryRequested += ClearPluginDirectory;
            _pluginsView.MarketplaceSearchRequested += query => _ = SearchMarketplaceAsync(query);
            _pluginsView.MarketplaceFeedChanged += OnMarketplaceFeedChanged;
            _pluginsView.MarketplaceInstallRequested += entry => _ = InstallMarketplaceEntryAsync(entry);
            _pluginsView.NuGetPackageInstallRequested += (id, ver) => _ = InstallNuGetPackageAsync(id, ver);
            _pluginsView.InstallLocalPackageRequested += () => _ = PickAndInstallLocalNupkgAsync();
            _pluginsView.UninstallPackageRequested += UninstallNuGetPackage;
            _pluginsView.BuiltInPluginsUpdateRequested += cmd => _ = SendBuiltInPluginsUpdateAsync(cmd);
            _pluginsView.McpServerSaveRequested += srv => _ = SendSaveMcpServerAsync(srv);
            _pluginsView.McpServerDeleteRequested += id => _ = SendDeleteMcpServerAsync(id);
            _pluginsView.ExperimentalPluginToggled += OnExperimentalPluginToggled;
            _pluginsView.ImportChatZipRequested += () => _ = PickAndImportChatZipAsync();
            _pluginsView.VoiceConfigSaveRequested += cmd => _ = SendVoiceCommandAsync(cmd);
            _pluginsView.VoicePrepareRequested += origin => _ = SendVoiceCommandAsync(new PrepareVoiceModelCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ModelOrigin = origin,
            });
            _pluginsView.VoiceCancelPrepareRequested += () => _ = SendVoiceCommandAsync(new CancelVoicePrepareCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
            });
            _pluginsView.VoiceStatusRefreshRequested += () => _ = SendVoiceCommandAsync(new GetVoiceStatusCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
            });
            _pluginsView.CuaStatusRefreshRequested += () => _ = SendVoiceCommandAsync(new GetCuaStatusCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
            });
            _pluginsView.CuaOpenPrivacySettingsRequested += pane => _ = SendVoiceCommandAsync(new OpenCuaPrivacySettingsCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Pane = pane,
            });
            _pluginsView.CuaRevokeAppRequested += bundleId => _ = SendVoiceCommandAsync(new SetCuaAppAuthorizationCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                BundleId = bundleId,
                Authorized = false,
            });
            _pluginsView.DshMarketIndexesChanged += urls => _ = SendDshCommandAsync(new SetDshMarketIndexesCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Urls = urls,
                Language = "zh",
            });
            _pluginsView.DshMarketSearchRequested += cmd => _ = SendDshCommandAsync(cmd);
            _pluginsView.DshMarketDetailRequested += cmd => _ = SendDshCommandAsync(cmd);
            _pluginsView.DshBundleInspectRequested += (spec, reg) => _ = SendDshCommandAsync(new InspectDshBundleCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Spec = spec,
                Registry = reg,
            });
            _pluginsView.DshBundleInstallRequested += cmd => _ = SendDshCommandAsync(cmd);
            _pluginsView.DshBundleInstallCancelRequested += targetId => _ = SendDshCommandAsync(new CancelDshInstallCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                TargetRequestId = targetId,
            });
            _pluginsView.DshBundleToggleRequested += (name, on) => _ = SendDshCommandAsync(new ToggleDshBundleCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Name = name,
                Enabled = on,
            });
            _pluginsView.DshBundleRemoveRequested += name => _ = SendDshCommandAsync(new RemoveDshBundleCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Name = name,
            });
            _pluginsView.DshBundlesRefreshRequested += () => _ = RequestDshPluginStateAsync();
            _pluginsView.DshBundleVersionsCheckRequested += pkgName => _ = SendDshCommandAsync(new CheckDshBundleVersionsCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                PackageName = pkgName,
            });
            _pluginsView.OpenBuiltInPluginInventoryRequested += () => OpenSettingsModal(sectionIndex: 3);
            _pluginsView.SetFeedUrl(ResolvePluginFeedUrl());
        }

        _pluginsView.SetExperimentalStates(Shell?.Settings.ExperimentalPlugins);
        if (_lastProviderConfig is { } providerCfg)
            _pluginsView.SetProviderConfig(providerCfg);
        if (_lastBuiltInPluginsConfig is { } builtInCfg)
            _pluginsView.SetBuiltInPluginsConfig(builtInCfg);
        _pluginsView.SetMcpServers(_lastMcpServers);
        if (_lastDshIndexes is not null)
            _pluginsView.ApplyDshMarketIndexes(_lastDshIndexes);
        if (_lastDshBundles is not null)
            _pluginsView.ApplyDshBundles(_lastDshBundles, _lastDshEnvironment);
        _ = RequestDshPluginStateAsync();

        RefreshPluginsViews();
        return _pluginsView;
    }

    private readonly object _ttsGate = new();
    private System.Diagnostics.Process? _ttsProcess;
    private string? _ttsSpeakingText;
    private readonly Platform.VoiceAudioRecorder _voiceRecorder = new();
    private bool _syncedLocalExperimentalToEngine;
    private IReadOnlyList<DshMarketIndexSummary>? _lastDshIndexes;
    private IReadOnlyList<DshBundleInfo>? _lastDshBundles;
    private DshEnvironmentStatus? _lastDshEnvironment;

    private async Task RequestDshPluginStateAsync()
    {
        try
        {
            await _engine.SendAsync(new ListDshMarketIndexesCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Language = "zh",
            });
            await _engine.SendAsync(new ListDshBundlesCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Language = "zh",
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 拉取 DSH 插件与索引状态失败：{ex.Message}");
        }
    }

    private async Task SendCompactSessionAsync(string sessionId, string? instruction)
    {
        try
        {
            await _engine.SendAsync(new CompactSessionCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sessionId,
                Instruction = instruction,
            });
        }
        catch (Exception ex)
        {
            _conversation.Add(new NoticeItem
            {
                At = DateTimeOffset.Now,
                Id = $"notice-{Guid.NewGuid():N}"[..16],
                Level = NoticeLevel.Warning,
                Text = $"手动压缩上下文失败：{ex.Message}",
            });
        }
    }

    private async Task SendTranslateReasoningAsync(string itemId, string text)
    {
        var sid = _selectedSessionId;
        if (string.IsNullOrWhiteSpace(sid) || string.IsNullOrWhiteSpace(text)) return;
        try
        {
            await _engine.SendAsync(new TranslateTextCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sid,
                ItemId = itemId,
                Text = text,
                TargetLanguage = "zh-Hans",
                Provider = "auto",
            });
        }
        catch (Exception ex)
        {
            _conversation.ApplyReasoningTranslation(itemId, null, null, ex.Message);
        }
    }

    private async Task SendVoiceCommandAsync(ClientCommand cmd)
    {
        try
        {
            await _engine.SendAsync(cmd);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 发送语音命令失败：{ex.Message}");
        }
    }

    private async Task StartVoiceRecordingAsync()
    {
        if (!_conversation.Composer.VoiceInputEnabled) return;
        var err = await _voiceRecorder.StartAsync();
        if (!string.IsNullOrWhiteSpace(err))
        {
            _conversation.Composer.SetVoiceState(Composer.VoiceInputUiState.Idle);
            _conversation.Add(new NoticeItem
            {
                At = DateTimeOffset.Now,
                Id = $"notice-{Guid.NewGuid():N}"[..16],
                Level = NoticeLevel.Warning,
                Text = err,
            });
            return;
        }
        _conversation.Composer.SetVoiceState(Composer.VoiceInputUiState.Recording, 0.15, 0);
    }

    private void CancelVoiceRecording()
    {
        _voiceRecorder.Cancel();
        _conversation.Composer.SetVoiceState(Composer.VoiceInputUiState.Idle);
    }

    private async Task StopAndTranscribeVoiceAsync()
    {
        _conversation.Composer.SetVoiceState(Composer.VoiceInputUiState.Transcribing);
        var (wavBytes, err) = await _voiceRecorder.StopAndReadWavAsync();
        if (!string.IsNullOrWhiteSpace(err) || wavBytes is null)
        {
            _conversation.Composer.SetVoiceState(Composer.VoiceInputUiState.Idle);
            _conversation.Add(new NoticeItem
            {
                At = DateTimeOffset.Now,
                Id = $"notice-{Guid.NewGuid():N}"[..16],
                Level = NoticeLevel.Warning,
                Text = err ?? "未捕获到录音内容。",
            });
            return;
        }

        try
        {
            await _engine.SendAsync(new TranscribeVoiceCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = _selectedSessionId ?? "default",
                AudioBase64 = Convert.ToBase64String(wavBytes),
            });
        }
        catch (Exception ex)
        {
            _conversation.Composer.SetVoiceState(Composer.VoiceInputUiState.Idle);
            _conversation.Add(new NoticeItem
            {
                At = DateTimeOffset.Now,
                Id = $"notice-{Guid.NewGuid():N}"[..16],
                Level = NoticeLevel.Warning,
                Text = $"发送语音转写请求失败：{ex.Message}",
            });
        }
    }

    private async Task SendDshCommandAsync(ClientCommand cmd)
    {
        try
        {
            await _engine.SendAsync(cmd);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 发送 DSH 插件命令失败（{cmd.GetType().Name}）：{ex.Message}");
        }
    }

    private void OnExperimentalPluginToggled(string pluginId, bool enabled)
    {
        Shell?.SaveExperimentalPlugin(pluginId, enabled);
        _settingsView?.SetExperimentalStates(Shell?.Settings.ExperimentalPlugins);

        if (string.Equals(pluginId, PluginsView.ExperimentalIds.ReadAloud, StringComparison.OrdinalIgnoreCase))
        {
            _conversation.SetReadAloudEnabled(enabled);
            if (!enabled) StopSpeaking();
        }
        if (string.Equals(pluginId, PluginsView.ExperimentalIds.CotTranslation, StringComparison.OrdinalIgnoreCase))
        {
            _conversation.SetCotTranslationEnabled(enabled);
        }
        if (string.Equals(pluginId, PluginsView.ExperimentalIds.VoiceInput, StringComparison.OrdinalIgnoreCase))
        {
            _conversation.Composer.SetVoiceInputEnabled(enabled);
            if (!enabled) CancelVoiceRecording();
            else _ = SendVoiceCommandAsync(new GetVoiceStatusCommand { RequestId = Guid.NewGuid().ToString("N") });
        }
        if (string.Equals(pluginId, PluginsView.ExperimentalIds.ComputerUse, StringComparison.OrdinalIgnoreCase) && enabled)
        {
            _ = SendVoiceCommandAsync(new GetCuaStatusCommand { RequestId = Guid.NewGuid().ToString("N") });
        }

        _ = SendBuiltInPluginsUpdateAsync(new UpdateBuiltInPluginsConfigCommand
        {
            RequestId = Guid.NewGuid().ToString("N"),
            ExperimentalFlags = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                [pluginId] = enabled,
            },
        });
    }

    private void SpeakAssistantText(string rawText)
    {
        var cleaned = CleanTextForSpeech(rawText);
        if (string.IsNullOrWhiteSpace(cleaned)) return;

        lock (_ttsGate)
        {
            var wasSame = _ttsProcess is { HasExited: false }
                          && string.Equals(_ttsSpeakingText, cleaned, StringComparison.Ordinal);
            StopSpeakingLocked();
            if (wasSame) return;

            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                };

                if (OperatingSystem.IsMacOS())
                {
                    psi.FileName = "/usr/bin/say";
                    psi.ArgumentList.Add(cleaned);
                }
                else if (OperatingSystem.IsWindows())
                {
                    psi.FileName = "powershell";
                    psi.ArgumentList.Add("-NoProfile");
                    psi.ArgumentList.Add("-Command");
                    psi.ArgumentList.Add("Add-Type -AssemblyName System.Speech; (New-Object System.Speech.Synthesis.SpeechSynthesizer).Speak($env:DOUGONG_TTS_TEXT)");
                    psi.Environment["DOUGONG_TTS_TEXT"] = cleaned;
                }
                else
                {
                    psi.FileName = "espeak-ng";
                    psi.ArgumentList.Add(cleaned);
                }

                var proc = System.Diagnostics.Process.Start(psi);
                if (proc is not null)
                {
                    _ttsProcess = proc;
                    _ttsSpeakingText = cleaned;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[tts] 启动系统朗读失败：{ex.Message}");
            }
        }
    }

    private void StopSpeaking()
    {
        lock (_ttsGate)
            StopSpeakingLocked();
    }

    private void StopSpeakingLocked()
    {
        _ttsSpeakingText = null;
        if (_ttsProcess is null) return;
        try
        {
            if (!_ttsProcess.HasExited)
                _ttsProcess.Kill(entireProcessTree: true);
        }
        catch
        {
            // 进程已退出，忽略
        }
        finally
        {
            _ttsProcess.Dispose();
            _ttsProcess = null;
        }
    }

    private static string CleanTextForSpeech(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var text = System.Text.RegularExpressions.Regex.Replace(raw, @"```[\s\S]*?```", " 代码片段。 ");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\[([^\]]+)\]\([^\)]+\)", "$1");
        text = text.Replace("`", string.Empty).Replace("#", string.Empty).Replace("*", string.Empty);
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length > 4000 ? text[..4000] : text;
    }

    private async Task PickAndImportChatZipAsync()
    {
        try
        {
            var provider = StorageProvider;
            if (provider is null || !provider.CanOpen) return;

            var picked = await provider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "选择导出的聊天记录 ZIP 文件",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new Avalonia.Platform.Storage.FilePickerFileType("ZIP 归档")
                    {
                        Patterns = ["*.zip"],
                    },
                ],
            });

            var localPath = picked.FirstOrDefault()?.Path.LocalPath;
            if (string.IsNullOrWhiteSpace(localPath)) return;

            _pluginsView?.SetChatImportStatus("正在导入会话归档…", isError: false);
            await _engine.SendAsync(new ImportSessionsCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ZipPath = localPath,
                Workspace = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 导入聊天记录 ZIP 失败：{ex.Message}");
            _pluginsView?.SetChatImportStatus($"导入失败：{ex.Message}", isError: true);
        }
    }

    /// <summary>同步刷新插件管理页与设置页中的插件清单。</summary>
    private void RefreshPluginsViews()
    {
        var filter = _pluginsView?.CurrentFilter ?? PluginFilterKind.All;
        var installedPackages = NuGetPluginInstaller.ListInstalled(_activePluginDir);
        _pluginsView?.Apply(
            PluginManagerCatalog.Build(
                BuiltInModules.All,
                _uiPlugins.Loaded,
                _lastPluginResults,
                _activePluginDir,
                _pluginDirSource,
                filter),
            installedPackages);
        _settingsView?.SetPlugins(_uiPlugins.Loaded);
    }

    /// <summary>解析当前生效的插件市场 / NuGet 源地址。</summary>
    private string ResolvePluginFeedUrl()
    {
        var envFeed = Environment.GetEnvironmentVariable("DOUGONG_PLUGIN_FEED");
        if (!string.IsNullOrWhiteSpace(envFeed))
            return envFeed.Trim();

        if (!string.IsNullOrWhiteSpace(Shell?.Settings.PluginFeedUrl))
            return Shell.Settings.PluginFeedUrl.Trim();

        return NuGetPluginInstaller.DefaultServiceIndexUrl;
    }

    /// <summary>确保有可用的落盘安装目录（未配置时自动启用默认托管目录）。</summary>
    private string EnsurePluginInstallDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_activePluginDir))
        {
            Directory.CreateDirectory(_activePluginDir);
            return _activePluginDir;
        }

        var defaultDir = AppSettings.DefaultPluginsPath;
        Directory.CreateDirectory(defaultDir);
        _activePluginDir = defaultDir;
        _pluginDirSource = "默认托管目录";
        Shell?.SavePluginDirectory(defaultDir);
        return defaultDir;
    }

    /// <summary>在插件市场中异步检索并更新界面。</summary>
    private async Task SearchMarketplaceAsync(string query)
    {
        if (_pluginsView is null) return;

        _marketplaceSearchCts?.Cancel();
        _marketplaceSearchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _marketplaceSearchCts = cts;

        var feedUrl = ResolvePluginFeedUrl();
        _pluginsView.ClearMarketplaceStatus();
        _pluginsView.SetMarketplaceLoading(true, $"正在从 {feedUrl} 检索…");

        var result = await _pluginMarketplace.SearchAsync(query, feedUrl, includePrerelease: true, ct: cts.Token);
        if (cts.IsCancellationRequested) return;

        var installedPackages = NuGetPluginInstaller.ListInstalled(_activePluginDir);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            _pluginsView?.ApplyMarketplaceResult(result, installedPackages);
        });
    }

    /// <summary>切换插件市场 / NuGet 源地址并持久化。</summary>
    private void OnMarketplaceFeedChanged(string? feedUrl)
    {
        Shell?.SavePluginFeedUrl(feedUrl);
        _pluginsView?.SetFeedUrl(ResolvePluginFeedUrl());
        _ = SearchMarketplaceAsync(_pluginsView?.MarketplaceSearchField.Text?.Trim() ?? string.Empty);
    }

    /// <summary>从插件市场条目安装或更新插件包，并立即热加载。</summary>
    private async Task InstallMarketplaceEntryAsync(MarketplacePluginEntry entry)
    {
        if (_pluginsView is null) return;

        _pluginsView.SetPackageInstalling(entry.PackageId, true);
        _pluginsView.SetMarketplaceStatus(
            TKCode.Arc.AlertTone.Info,
            "正在安装插件包",
            $"正在下载并解包 {entry.PackageId} {entry.Version}…");

        try
        {
            var installRoot = EnsurePluginInstallDirectory();
            NuGetPackageInstallResult result;

            if (!string.IsNullOrWhiteSpace(entry.LocalPackagePath) && File.Exists(entry.LocalPackagePath))
            {
                result = await Task.Run(() => _pluginInstaller.InstallFromNupkgFile(
                    entry.LocalPackagePath,
                    installRoot,
                    sourceLabel: entry.SourceName,
                    loader: _uiPlugins, expectedPackageId: entry.PackageId, expectedVersion: entry.Version));
            }
            else
            {
                var feedUrl = string.IsNullOrWhiteSpace(entry.SourceUrl)
                    ? ResolvePluginFeedUrl()
                    : entry.SourceUrl;
                result = await _pluginInstaller.InstallAsync(
                    entry.PackageId,
                    entry.Version,
                    installRoot,
                    feedUrl,
                    loader: _uiPlugins);
            }

            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                HandleNuGetInstallResult(entry.PackageId, result));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui-plugin] 安装市场包 {entry.PackageId} 异常：{ex.Message}");
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                _pluginsView?.SetMarketplaceStatus(TKCode.Arc.AlertTone.Danger, "安装失败", ex.Message));
        }
        finally
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                _pluginsView?.SetPackageInstalling(entry.PackageId, false));
        }
    }

    /// <summary>按 NuGet 包 ID（与可选版本）经 Flat Container 直接安装并热加载。</summary>
    private async Task InstallNuGetPackageAsync(string packageId, string? version)
    {
        if (_pluginsView is null) return;

        _pluginsView.SetPackageInstalling(packageId, true);
        _pluginsView.SetMarketplaceStatus(
            TKCode.Arc.AlertTone.Info,
            "正在通过 NuGet 安装",
            $"正在从插件源拉取 {packageId}{(version is null ? "（最新稳定版）" : " " + version)}…");

        _suppressPluginDirWatch = true;
        try
        {
            var installRoot = EnsurePluginInstallDirectory();
            var feedUrl = ResolvePluginFeedUrl();
            var result = await _pluginInstaller.InstallAsync(
                packageId,
                version,
                installRoot,
                feedUrl,
                loader: _uiPlugins);

            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                HandleNuGetInstallResult(packageId, result));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui-plugin] 安装 NuGet 包 {packageId} 异常：{ex.Message}");
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                _pluginsView?.SetMarketplaceStatus(TKCode.Arc.AlertTone.Danger, "NuGet 安装失败", ex.Message));
        }
        finally
        {
            _uiPluginReloadDebounce?.Stop();
            _suppressPluginDirWatch = false;
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                _pluginsView?.SetPackageInstalling(packageId, false));
        }
    }

    /// <summary>打开系统文件选择器挑选本地 <c>.nupkg</c> 文件并离线安装。</summary>
    private async Task PickAndInstallLocalNupkgAsync()
    {
        _pluginsView?.SetLocalInstallBusy(true);
        try
        {
            var provider = StorageProvider;
            if (provider is null || !provider.CanOpen) return;

            var picked = await provider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
            {
                Title = "选择本地 .nupkg 插件包",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new Avalonia.Platform.Storage.FilePickerFileType("NuGet 插件包")
                    {
                        Patterns = ["*.nupkg"],
                    },
                ],
            });

            var localPath = picked.FirstOrDefault()?.Path.LocalPath;
            if (string.IsNullOrWhiteSpace(localPath)) return;

            var installRoot = EnsurePluginInstallDirectory();
            _suppressPluginDirWatch = true;
            try
            {
                var result = await Task.Run(() => _pluginInstaller.InstallFromNupkgFile(
                    localPath,
                    installRoot,
                    loader: _uiPlugins));

                HandleNuGetInstallResult(result.Package?.PackageId ?? Path.GetFileName(localPath), result);
            }
            finally
            {
                _uiPluginReloadDebounce?.Stop();
                _suppressPluginDirWatch = false;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui-plugin] 安装本地 .nupkg 失败：{ex.Message}");
            _pluginsView?.SetMarketplaceStatus(
                TKCode.Arc.AlertTone.Danger,
                "本地包安装失败",
                ex.Message);
        }
        finally
        {
            _pluginsView?.SetLocalInstallBusy(false);
        }
    }

    /// <summary>卸载 NuGet 托管插件包（先热卸载 ALC 再删磁盘目录）。</summary>
    private void UninstallNuGetPackage(string packageId)
    {
        if (string.IsNullOrWhiteSpace(_activePluginDir)) return;

        _suppressPluginDirWatch = true;
        bool removed;
        try
        {
            removed = NuGetPluginInstaller.Uninstall(_activePluginDir, packageId, _uiPlugins);
        }
        finally
        {
            _uiPluginReloadDebounce?.Stop();
            _suppressPluginDirWatch = false;
        }
        if (!removed)
        {
            _pluginsView?.SetMarketplaceStatus(
                TKCode.Arc.AlertTone.Warning,
                "卸载未完成",
                $"请确认 {packageId} 的安装目录存在、可写且未被占用。");
            return;
        }

        Console.Error.WriteLine($"[ui-plugin] 已卸载并移除 NuGet 包：{packageId}");
        _pluginsView?.SetMarketplaceStatus(
            TKCode.Arc.AlertTone.Success,
            "已卸载插件包",
            $"已卸载 {packageId} 并释放对应插件槽位。");
        RefreshPluginsViews();
    }

    private void HandleNuGetInstallResult(string packageId, NuGetPackageInstallResult result)
    {
        if (!result.Succeeded || result.Package is null)
        {
            Console.Error.WriteLine($"[ui-plugin] 安装 {packageId} 失败：{result.Error}");
            _pluginsView?.SetMarketplaceStatus(
                TKCode.Arc.AlertTone.Danger,
                $"安装 {packageId} 失败",
                result.Error ?? "未知错误");
            return;
        }

        _lastPluginResults = [.. _lastPluginResults, .. result.LoadResults];
        var loadedCount = result.LoadResults.Count(r => r.Status == ExtensionLoadStatus.Loaded);
        var failedCount = result.LoadResults.Count(r => r.Status is ExtensionLoadStatus.Failed or ExtensionLoadStatus.Rejected or ExtensionLoadStatus.Ambiguous);

        var summary = loadedCount > 0
            ? $"已安装 {result.Package.PackageId} v{result.Package.Version}（{result.Package.TargetFramework}），并立即热加载 {loadedCount} 个 UI 插件。"
            : failedCount > 0
                ? $"已解包 {result.Package.PackageId} v{result.Package.Version}，但加载出现 {failedCount} 条异常，请查看「目录与诊断」。"
                : $"已解包 {result.Package.PackageId} v{result.Package.Version}（{result.Package.TargetFramework}），包内不含 IDesktopUiExtension 实现。";

        Console.Error.WriteLine($"[ui-plugin] {summary}");
        _pluginsView?.SetMarketplaceStatus(
            failedCount > 0 ? TKCode.Arc.AlertTone.Warning : TKCode.Arc.AlertTone.Success,
            loadedCount > 0 ? "插件已安装并生效" : "插件包已解包",
            summary);
        RefreshPluginsViews();
    }

    /// <summary>无外网自检用：在 <c>DOUGONG_UI_MARKETPLACE=1</c> 下填充示例市场结果便于视觉验收。</summary>
    private void SeedSelfTestMarketplace()
    {
        if (_pluginsView is null) return;
        var sample = new MarketplaceSearchResult(
            Query: "dougong",
            FeedUrl: ResolvePluginFeedUrl(),
            SourceLabel: "自检索引",
            Entries:
            [
                new MarketplacePluginEntry(
                    PackageId: "Sample.Dougong.RightPanel",
                    Version: "1.2.0",
                    Title: "示例右栏扩展",
                    Description: "往右栏停靠面注册自定义预览与快捷操作",
                    Authors: "Dougong Community",
                    Tags: ["dougong", "ui-plugin", "right-dock"],
                    Downloads: 12400,
                    SourceName: "自检索引",
                    SourceUrl: NuGetPluginInstaller.DefaultServiceIndexUrl,
                    SlotHint: ReservedSlots.RightDockTabs),
            ],
            TotalHits: 1);
        _pluginsView.ApplyMarketplaceResult(sample, NuGetPluginInstaller.ListInstalled(_activePluginDir));
    }

    /// <summary>卸载指定第三方 UI 插件并同步刷新视图。</summary>
    private void UnloadUiPlugin(string extensionId)
    {
        if (!_uiPlugins.Unload(extensionId)) return;
        Console.Error.WriteLine($"[ui-plugin] 已卸载插件：{extensionId}");
        RefreshPluginsViews();
    }

    /// <summary>卸载当前已加载插件后重新扫描生效目录。</summary>
    private void ReloadUiPlugins()
    {
        foreach (var id in _uiPlugins.Loaded.Select(p => p.Extension.Id).ToArray())
            _uiPlugins.Unload(id);

        LoadUiPlugins();
        RefreshPluginsViews();
        _ = RequestSkillsAsync();
    }

    /// <summary>通过系统目录选择器设置本地 UI 插件目录并立即重新扫描。</summary>
    private async Task PickPluginDirectoryAsync()
    {
        try
        {
            var provider = StorageProvider;
            if (provider is null || !provider.CanPickFolder) return;

            var picked = await provider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
            {
                Title = "选择 UI 插件目录",
                AllowMultiple = false,
            });

            var local = picked.FirstOrDefault()?.Path.LocalPath;
            if (string.IsNullOrWhiteSpace(local)) return;

            Shell?.SavePluginDirectory(local);
            ReloadUiPlugins();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui-plugin] 选择插件目录失败：{ex.Message}");
        }
    }

    /// <summary>清除本地持久化的插件目录配置并重新扫描。</summary>
    private void ClearPluginDirectory()
    {
        Shell?.SavePluginDirectory(null);
        ReloadUiPlugins();
    }

    /// <summary>按模块声明构建控件。</summary>
    private Control BuildModule(BuiltInModule module) => module.Kind switch
    {
        // 对话区：真实消息流，不是占位
        _ when module.Id == "builtin.conversation" => _conversation,

        // 插件管理：真实面板，不是占位（P8e E1）
        _ when module.Id == "builtin.plugins" => BuildPluginsPanel(),

        // 设置：真实面板，不是占位（P8c）
        _ when module.Id == "builtin.settings" => BuildSettingsPanel(),

        BuiltInModuleKind.Sidebar => SidebarView.Build(
            _currentSessions,
            _connectionDetail,
            _vm.ActivePanel == "dsh-plugin"
                ? SidebarView.DshBundleKeyPrefix + _activeDshWorkspaceBundle
                : _selectedSessionId,
            OnSidebarSelect,
            _workspaceOwner,
            _contextMenus,
            _lastDshBundles,
            _sidebarSearchController),

        BuiltInModuleKind.RightDock => _rightDock,

        BuiltInModuleKind.Placeholder => Placeholder(
            module.Title ?? module.Id, module.Subtitle ?? ""),

        _ => throw new ArgumentOutOfRangeException(nameof(module)),
    };

    /// <summary>
    /// 加载 UI 插件。
    /// </summary>
    /// <remarks>
    /// <b>环境变量优先于本地持久化目录</b>：<c>DOUGONG_UI_PLUGINS</c> 仍覆盖
    /// <see cref="AppSettings.PluginDirectory"/>，方便命令行自检与临时调试。
    /// <para>
    /// <b>加载失败不能让 App 起不来</b>：与 agent 插件不同，UI 插件失败只是少一块，
    /// 同时把失败结果记入 <see cref="_lastPluginResults"/> 供插件管理页展示。
    /// </para>
    /// </remarks>
    private void LoadUiPlugins()
    {
        var envDir = Environment.GetEnvironmentVariable("DOUGONG_UI_PLUGINS");
        string? dir;
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            dir = envDir.Trim();
            _pluginDirSource = "环境变量 DOUGONG_UI_PLUGINS";
        }
        else if (!string.IsNullOrWhiteSpace(Shell?.Settings.PluginDirectory))
        {
            dir = Shell.Settings.PluginDirectory;
            _pluginDirSource = "本地设置";
        }
        else
        {
            dir = AppSettings.DefaultPluginsPath;
            _pluginDirSource = "默认托管目录";
        }

        _activePluginDir = dir;
        EnsureUiPluginDirectoryWatcher(dir);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            _lastPluginResults = [];
            return;
        }

        try
        {
            var results = _uiPlugins.LoadFromDirectory(dir);
            _lastPluginResults = results;

            foreach (var r in results.Where(r => r.IsUserVisible))
            {
                Console.Error.WriteLine(
                    $"[ui-plugin] {r.AssemblyFile}: {r.Status} " +
                    $"{(r.ExtensionId is null ? "" : r.ExtensionId + " ")}{r.Reason}");
            }

            Console.Error.WriteLine($"[ui-plugin] 共加载 {_uiPlugins.Loaded.Count} 个插件");
        }
        catch (Exception ex)
        {
            _lastPluginResults = [ExtensionLoadResult.Failed(dir, ex.Message)];
            Console.Error.WriteLine($"[ui-plugin] 加载目录失败：{ex.Message}");
        }
    }

    /// <summary>监听原生 .NET / NuGet 插件托管目录的清单变更，让创造模式安装 .nupkg 后自动热加载。</summary>
    private void EnsureUiPluginDirectoryWatcher(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return;
        try
        {
            Directory.CreateDirectory(dir);
            if (_uiPluginDirWatcher is not null
                && string.Equals(_uiPluginDirWatcher.Path, dir, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _uiPluginDirWatcher?.Dispose();
            var watcher = new FileSystemWatcher(dir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                EnableRaisingEvents = true,
            };

            void OnPluginFsChanged(object? _, FileSystemEventArgs e)
            {
                if (_suppressPluginDirWatch) return;
                var name = Path.GetFileName(e.FullPath);
                if (!string.Equals(name, NuGetPluginInstaller.ManifestFileName, StringComparison.OrdinalIgnoreCase)
                    && !name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(name, "SKILL.md", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    _uiPluginReloadDebounce ??= new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                    _uiPluginReloadDebounce.Stop();
                    _uiPluginReloadDebounce.Tick -= OnDebouncedPluginReload;
                    _uiPluginReloadDebounce.Tick += OnDebouncedPluginReload;
                    _uiPluginReloadDebounce.Start();
                });
            }

            watcher.Created += OnPluginFsChanged;
            watcher.Changed += OnPluginFsChanged;
            watcher.Deleted += OnPluginFsChanged;
            watcher.Renamed += (_, e) => OnPluginFsChanged(null, e);
            _uiPluginDirWatcher = watcher;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui-plugin] 监听插件目录失败（不影响正常加载）：{ex.Message}");
        }
    }

    private void OnDebouncedPluginReload(object? sender, EventArgs e)
    {
        _uiPluginReloadDebounce?.Stop();
        if (_suppressPluginDirWatch) return;
        _suppressPluginDirWatch = true;
        try
        {
            ReloadUiPlugins();
        }
        finally
        {
            _suppressPluginDirWatch = false;
        }
    }

    /// <summary>连接引擎，成功后就拉一次会话列表。</summary>
    private async Task ConnectEngineAsync()
    {
        _engine.StateChanged += (state, detail) =>
        {
            Console.Error.WriteLine($"[ui] 引擎状态 {state}{(detail is null ? "" : "：" + detail)}");
            _connectionDetail = detail;
            _connectionState = state;

            // 设置页开着时同步刷新；没开就跳过（下次打开时会补喂一次）。
            _settingsView?.SetDiagnostics(
                engineState: DescribeConnection(state, detail),
                providerProtocol:
                    Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_PROTOCOL") ?? "openai",
                checkCount: ArchitectureCheckCount);
        };

        _engine.EventReceived += OnEngineEvent;

        var ok = await _engine.ConnectAsync();
        if (!ok)
        {
            Console.Error.WriteLine("[ui] 引擎连接失败，会话列表不可用");
            RefreshSidebar();
            return;
        }

        await _engine.SendAsync(new ListSessionsCommand { RequestId = Guid.NewGuid().ToString("N") });

        // 右栏文件 tab 一打开就要有内容，不等用户手动切
        await RequestDirectoryAsync(string.Empty);

        // 模型目录：composer 的模型 pill 需要它。
        // 不请求的话 pill 会是空的——Arc 在 Models 为空时直接隐藏它。
        await _engine.SendAsync(new ListModelsCommand
        {
            RequestId = Guid.NewGuid().ToString("N"),
        });

        // 当前模型提供商与子智能体配置快照（设置弹窗「模型 / 插件」用）。
        await _engine.SendAsync(new GetProviderConfigCommand
        {
            RequestId = Guid.NewGuid().ToString("N"),
        });

        // 权限预设：和模型目录一样，连接后拉一次。
        await _engine.SendAsync(new ListPermissionPresetsCommand
        {
            RequestId = Guid.NewGuid().ToString("N"),
        });

        // Skill 清单、记忆、MCP、Agent 预设、定时任务与已安装 DSH 扩展插件：连接后立即拉取，
        // 让已启用的 DSH 插件（如 dsh-context）在启动后立刻注入左侧「上下文洞察」与会话「上下文」标签。
        await RequestSkillsAsync();
        await RequestMemoriesAndMcpAsync();
        await RequestAgentPresetsAsync();
        await RequestScheduledTasksAsync();
        await RequestDshPluginStateAsync();
    }

    private async Task RequestDshContextSnapshotAsync()
    {
        if (_engine.State != EngineConnectionState.Connected) return;
        try
        {
            await _engine.SendAsync(new InvokeDshRouteCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                RoutePath = "/api/dsh-context/snapshot",
                HttpMethod = "POST",
                BodyJson = "{}",
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 调用 dsh-context 快照路由失败：{ex.Message}");
        }
    }

    private void ApplyDshBundlesToShell(IReadOnlyList<DshBundleInfo>? bundles)
    {
        var clientHostUrl = _lastDshEnvironment?.ClientHostUrl;
        _conversation.SetActiveDshBundles(bundles, clientHostUrl);
        _rightDock.SetActiveDshBundles(bundles, clientHostUrl);
        if (_dshPluginWorkspaceView is not null)
        {
            var active = bundles?.FirstOrDefault(b =>
                string.Equals(b.Name, _activeDshWorkspaceBundle, StringComparison.OrdinalIgnoreCase));
            if (active is null || !active.Enabled)
            {
                if (_vm.ActivePanel == "dsh-plugin")
                    _vm.ActivePanel = ReservedSlots.Conversation;
            }
            else
            {
                _dshPluginWorkspaceView.ShowBundle(active, _activeDshWorkspaceBundle, _currentSessions, clientHostUrl);
            }
        }
        RefreshSidebar();
    }

    /// <summary>
    /// 保存工作详情偏好。
    /// </summary>
    /// <remarks>
    /// <b>这些偏好只影响客户端渲染</b>，不发给引擎——与权限预设不同。
    /// dsh 也把它们存在客户端的 settings 文档里。
    /// <para>
    /// 写盘失败不抛（与 <see cref="AppSettings"/> 的既有原则一致）：
    /// 存不下偏好不该打断用户。
    /// </para>
    /// </remarks>
    private void SaveWorkDetail(string mode, string timing, string replies)
    {
        Shell?.SaveWorkDetail(mode, timing, replies);

        // **改档位要立刻作用到会话区**：不重建的话，用户改了"啰嗦"
        // 却发现过程还是收着——那正是"调了不生效的开关"。
        _conversation.SetPresentation(ChatPresentation.Resolve(
            ChatPresentation.ParseMode(mode),
            ChatPresentation.ParseTiming(timing),
            ChatPresentation.ParseReplies(replies)));
    }

    /// <summary>把用户选的预设发给引擎。</summary>
    /// <remarks>
    /// <b>只发不猜</b>：引擎回 <c>permission/listed</c>（带当前真实状态），
    /// 界面照它渲染。本地先改再等服务端确认，会把"切换失败"显示成"成功"。
    /// </remarks>
    private async Task SendPermissionSwitchAsync(string key)
    {
        try
        {
            await _engine.SendAsync(new SwitchPermissionPresetCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Key = key,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 切换权限到 {key} 失败：{ex.Message}");
        }
    }

    private void OnEngineEvent(ServerEvent evt)
    {
        switch (evt)
        {
            case SessionListedEvent listed:
                Console.Error.WriteLine($"[ui] 会话列表：{listed.Sessions.Count} 条");
                _currentSessions = listed.Sessions;
                _workspaceOwner.SyncSessions(listed.Sessions);
                _dshPluginWorkspaceView?.UpdateSessions(listed.Sessions);
                RefreshSidebar();
                break;

            case EngineStatusEvent status:
                Console.Error.WriteLine($"[ui] 引擎：{status.State} · {status.Detail}");
                break;

            case PermissionPresetListedEvent presets:
                Console.Error.WriteLine(
                    $"[ui] 权限预设：当前={presets.State.CurrentKey}，" +
                    $"可选 {presets.State.Options.Count} 档" +
                    (presets.Error is { Length: > 0 } ? $"（错误：{presets.Error}）" : ""));
                _lastPermissionState = presets.State;
                _conversation.Composer.SetPermissionPresets(presets.State);
                // 只有设置页建过才喂——它是惰性的
                _settingsView?.SetPermissionPresets(presets.State);
                break;

            case ModelsListedEvent listed:
                Console.Error.WriteLine(
                    $"[ui] 模型目录：{listed.Models.Count} 个 / {listed.Providers.Count} 家，" +
                    $"当前={listed.CurrentModelId ?? "(未配置)"}");

                // 缓存一份：设置页是惰性构建的，可能在这个事件之后才打开。
                _lastCatalog = (listed.Models, listed.Providers, listed.CurrentModelId);

                // 对话输入框只展示用户已配置/环境变量就绪提供商的模型（对齐 dsh），不把未配置的 660+ 模型全部塞进去。
                RefreshComposerModels();

                // 设置页保留完整能力表供用户参考与搜索。
                _settingsView?.SetModelCatalog(
                    listed.Models, listed.Providers, listed.CurrentModelId);

                _trajectory.SetModelName(listed.CurrentModelId);
                RefreshTrajectory();
                break;

            case ProviderConfigEvent providerEvt:
                _lastProviderConfig = providerEvt.Config;
                _settingsView?.SetProviderConfig(providerEvt.Config, providerEvt.Saved, providerEvt.Error);
                _pluginsView?.SetProviderConfig(providerEvt.Config);
                RefreshComposerModels();
                if (!string.IsNullOrWhiteSpace(providerEvt.Error) && _settingsModal?.IsOpen != true)
                {
                    _conversation.Add(new NoticeItem
                    {
                        At = DateTimeOffset.Now,
                        Id = $"notice-{Guid.NewGuid():N}"[..16],
                        Level = NoticeLevel.Warning,
                        Text = providerEvt.Error,
                    });
                }
                break;

            case ProviderModelsFetchedEvent fetchedModelsEvt:
                _settingsView?.ApplyFetchedProviderModels(fetchedModelsEvt);
                break;

            case CommandFailedEvent failed:
                if (failed.RequestId is { } failedRequestId)
                {
                    _pendingHandoffCreates.Remove(failedRequestId);
                    _settingsView?.TaskHandoffs.ShowTransportError(failedRequestId, failed.Message);
                }
                Console.Error.WriteLine($"[ui] 命令失败（{failed.Method ?? "unknown"} / {failed.Reason}）：{failed.Message}");
                _conversation.Add(new NoticeItem
                {
                    At = DateTimeOffset.Now,
                    Id = $"notice-{Guid.NewGuid():N}"[..16],
                    Level = NoticeLevel.Error,
                    Text = failed.Message,
                });
                break;

            case SubagentsListedEvent subs:
                _fleetSubagents.Clear();
                foreach (var a in subs.Agents) _fleetSubagents[a.Id] = a;
                _conversation.FleetView.ApplySubagents([.. _fleetSubagents.Values.OrderByDescending(a => a.StartedAt)]);
                if (subs.Outcome is not null)
                    _conversation.FleetView.ApplyOutcome(subs.Outcome);
                _trajectory.OnSubagentsListed(subs.Agents, DateTimeOffset.Now);
                RefreshTrajectory();
                break;

            case SubagentUpdatedEvent subUpdated:
                _fleetSubagents[subUpdated.Agent.Id] = subUpdated.Agent;
                _conversation.FleetView.ApplySubagents([.. _fleetSubagents.Values.OrderByDescending(a => a.StartedAt)]);
                _trajectory.OnSubagentUpdated(subUpdated.Agent, DateTimeOffset.Now);
                RefreshTrajectory();
                break;

            case SessionLogExportedEvent exportedLog:
                _ = SaveExportedSessionLogAsync(exportedLog);
                break;

            case SessionsSearchedEvent searched:
                _sidebarSearchController.ApplyHostSearchResults(searched.Query, searched.Hits, searched.HasMore);
                break;

            case WorkspaceChangedEvent changed:
                if (changed.SessionId is { } owner)
                {
                    _sessionChanges[owner] = changed;
                    if (owner != _selectedSessionId) break;
                }
                Console.Error.WriteLine(
                    changed.HasChanges
                        ? $"[ui] 本回合改动：{changed.Diff}"
                        : "[ui] 本回合没有文件改动");
                _rightDock.ApplyWorkspaceChanges(changed);
                _conversation.Deliverables.Apply(changed.HasChanges ? changed.Files : null);
                break;

            case TaskContextEvent taskContext:
                if (taskContext.SessionId == _selectedSessionId)
                    _rightDock.TaskContext.Apply(taskContext);
                break;

            case UsageReportedEvent usage:
                _sessionUsage[usage.SessionId] = usage;
                if (string.Equals(usage.SessionId, _selectedSessionId, StringComparison.Ordinal))
                {
                    _rightDock.ApplyUsage(usage);
                    _conversation.ApplyUsage(usage, _lastProviderConfig?.Model);
                }
                break;

            case DirectoryListedEvent listed when listed.RequestId is not null && listed.RequestId == _fileNavigationRequest:
                Console.Error.WriteLine(
                    $"[ui] 目录 '{listed.Path}'：{listed.Entries.Count} 项" +
                    (listed.Error is { Length: > 0 } ? $"（错误：{listed.Error}）" : ""));
                _rightDock.ApplyDirectory(listed);

                // 同一份目录数据也给 composer 的 "@" 引用用。
                //
                // **累加而不是替换**：右栏点进 src 之后，根目录的文件
                // 仍应该能被 "@" 引用到。替换会让列表只剩最后浏览的那一层，
                // 用户刚看过的根目录文件就"消失"了。
                foreach (var item in ContextItemProjection.FromDirectory(listed))
                    _conversation.Composer.AddContextItem(item);

                // 分组标题也要设，否则 Arc 的默认是英文 "Files"/"Docs"
                _conversation.Composer.SetMentionGroups(ContextItemProjection.Groups);
                break;

            case FileReadEvent fileRead when fileRead.RequestId is not null && fileRead.RequestId == _fileNavigationRequest:
                _rightDock.ApplyFilePreview(fileRead, _pendingPreviewLine, _pendingPreviewColumn);
                _pendingPreviewLine = null;
                _pendingPreviewColumn = null;
                break;

            case FileSavedEvent fileSaved:
                _rightDock.ApplyFileSaved(fileSaved);
                ShowToast(string.IsNullOrEmpty(fileSaved.Error)
                    ? $"已保存 {fileSaved.Path}"
                    : fileSaved.Error);
                break;

            case TurnStartedEvent started when started.SessionId == _selectedSessionId:
                _rightDock.TaskContext.SetRunning(true, started.TurnId);
                // 生成中：发送键变停止键（Arc 的 AiComposer 自带这个切换）
                _conversation.Composer.SetGenerating(true);
                // 消息流末尾的"深度求索中"状态行：回答"在跑吗、跑多久了"
                _conversation.OnTurnStarted();

                _trajectory.OnTurnStarted(started.TurnId, DateTimeOffset.Now);
                RefreshTrajectory();
                break;

            case ItemAddedEvent added when added.SessionId == _selectedSessionId:
                // 把 TurnId 一起传下去：M15 的轮次分组需要它，
                // 此前在这里被丢掉了（事件有、视图没有）。
                _conversation.Add(added.Item, added.TurnId);
                _trajectory.OnItemAdded(added.TurnId, added.Item);
                RefreshTrajectory();

                // 右栏的计划 tab 跟着消息流更新（全量替换）。
                // "改动" tab 不靠这里——它用宿主推来的 FileVersionSet 比对结果
                if (added.Item is PlanItem plan)
                {
                    _rightDock.ApplyPlan(plan);
                }

                break;

            case ItemUpdatedEvent updated when updated.SessionId == _selectedSessionId:
                _conversation.Update(updated.Item);
                _trajectory.OnItemUpdated(updated.Item);
                RefreshTrajectory();
                break;

            case SessionOpenedEvent opened:
                if (opened.RequestId is { } handoffRequest && _pendingHandoffCreates.Remove(handoffRequest))
                {
                    _settingsView?.TaskHandoffs.CompleteResume(handoffRequest);
                    _settingsModal?.Close();
                    _vm.ActivePanel = ReservedSlots.Conversation;
                    SelectSession(opened.Snapshot.Id);
                    if (opened.HandoffInput is { Length: > 0 } input)
                        _ = SendFirstTurnAsync(opened.Snapshot.Id, input, null, null);
                }
                if (opened.RequestId is { } requestId && _pendingFirstMessages.Remove(requestId, out var first))
                {
                    if (requestId == _selectedCreateRequest)
                        SelectSession(opened.Snapshot.Id);
                    _ = SendFirstTurnAsync(opened.Snapshot.Id, first.Text, first.Skill, first.Attachments);
                }
                else if (opened.RequestId is { } branchReq && branchReq == _selectedCreateRequest)
                {
                    _selectedCreateRequest = null;
                    SelectSession(opened.Snapshot.Id);
                }
                if (opened.Snapshot.Id != _selectedSessionId) break;
                _conversation.Composer.SetGenerating(opened.Snapshot.IsRunning);
                if (opened.Snapshot.IsRunning && !_conversation.IsTurnRunning)
                    _conversation.OnTurnStarted();
                else if (!opened.Snapshot.IsRunning && _conversation.IsTurnRunning)
                    _conversation.OnTurnEnded();
                // 切会话：按分页窗口载入快照（P8g M14），首屏展示最新一页，更早轮次支持「加载更早」与锚点补偿
                if (opened.LatestUsage is { } snapshotUsage)
                    _sessionUsage[opened.Snapshot.Id] = snapshotUsage;
                if (opened.TurnUsages is { Count: > 0 } snapshotTurnUsages)
                    _sessionTurnUsages[opened.Snapshot.Id] = snapshotTurnUsages;
                _conversation.LoadSessionTurns(opened.Snapshot.Turns, preserveReadingPosition: _displayedSnapshotId == opened.Snapshot.Id);
                _displayedSnapshotId = opened.Snapshot.Id;
                var effectiveUsage = opened.LatestUsage ?? _sessionUsage.GetValueOrDefault(opened.Snapshot.Id);
                var effectiveTurnUsages = opened.TurnUsages ?? _sessionTurnUsages.GetValueOrDefault(opened.Snapshot.Id);
                _conversation.ApplyTurnUsages(effectiveTurnUsages);
                _rightDock.ApplyUsage(effectiveUsage);
                _conversation.ApplyUsage(effectiveUsage, opened.Snapshot.ModelName ?? _lastProviderConfig?.Model);
                _rightDock.ApplyPlan(opened.Snapshot.Turns.SelectMany(t => t.Items).OfType<PlanItem>().LastOrDefault());
                _trajectory.LoadSnapshot(opened.Snapshot);
                RefreshTrajectory();
                var isBlankNewSession = opened.Snapshot.Turns.Count == 0
                    && string.Equals(opened.Snapshot.Title?.Trim(), "新会话", StringComparison.Ordinal);
                _conversation.SetHeaderTitle(isBlankNewSession ? null : opened.Snapshot.Title);
                _conversation.SetSessionAgentPreset(opened.Snapshot.AgentPresetId, opened.Snapshot.AgentPresetName);

                if (!string.IsNullOrWhiteSpace(opened.Snapshot.Workspace))
                    _workspaceOwner.AddWorkspace(opened.Snapshot.Workspace, select: true);

                _rightDock.SwitchSessionSurface(opened.Snapshot.Id);
                if (opened.Snapshot.IsRunning && opened.Snapshot.Turns.LastOrDefault(t => t.Status == TurnStatus.Running) is { } runningTurn)
                    _rightDock.TaskContext.SetRunning(true, runningTurn.Id);

                break;

            case ApprovalRequestedEvent approval:
                if (_selectedSessionId is null || string.Equals(approval.Request.SessionId, _selectedSessionId, StringComparison.Ordinal))
                {
                    ShowApproval(approval.Request);
                }
                if (!IsActive)
                {
                    DesktopNotifier.Notify(
                        "Dougong 需要审批",
                        $"工具「{approval.Request.ToolName}」正在等待你的确认：{approval.Request.Summary}",
                        Shell?.Settings.NotificationsEnabled ?? true);
                }
                break;

            case UserQuestionRequestedEvent question:
                ShowUserQuestion(question.Request);
                if (!IsActive)
                {
                    var qTitle = question.Request.Questions.FirstOrDefault()?.Header ?? "澄清提问";
                    DesktopNotifier.Notify(
                        "Dougong 需要你的回复",
                        $"模型提出了问题：{qTitle}",
                        Shell?.Settings.NotificationsEnabled ?? true);
                }
                break;

            case TaskHandoffsEvent handoffResult:
                if (handoffResult.RequestId is { } failedRequest) _pendingHandoffCreates.Remove(failedRequest);
                _lastHandoffs = handoffResult with { Selected = null, Inspection = null };
                _settingsView?.TaskHandoffs.Apply(handoffResult);
                break;

            case ProjectMemoriesEvent projectMemories:
                _lastProjectMemories = projectMemories;
                _settingsView?.ProjectDecisions.Apply(projectMemories);
                break;

            case MemoriesListedEvent memEvt:
                _lastMemories = memEvt.Items;
                _settingsView?.SetMemories(memEvt.Items);
                break;

            case McpServersListedEvent mcpEvt:
                _lastMcpServers = mcpEvt.Servers;
                _settingsView?.SetMcpServers(mcpEvt.Servers);
                _pluginsView?.SetMcpServers(mcpEvt.Servers);
                break;

            case ScheduledTasksListedEvent tasksEvt:
                _lastScheduledTasks = tasksEvt.Tasks;
                _tasksView?.SetTasks(tasksEvt.Tasks, tasksEvt.Error);
                break;

            case AgentPresetsListedEvent agentPresetsEvt:
                _lastAgentPresets = agentPresetsEvt.Presets;
                _conversation.SetAgentPresets(agentPresetsEvt.Presets);
                _settingsView?.SetAgentPresets(agentPresetsEvt.Presets);
                // 切入/切出创造模式时同步刷新斜杠技能列表（dsh-doc 仅在创造模式显示）
                _ = RequestSkillsAsync();
                break;

            case BuiltInPluginsConfigEvent builtInPluginsEvt:
                _lastBuiltInPluginsConfig = builtInPluginsEvt.Config;
                _settingsView?.SetBuiltInPluginsConfig(
                    builtInPluginsEvt.Config,
                    saved: builtInPluginsEvt.Saved,
                    error: builtInPluginsEvt.Error);
                _pluginsView?.SetBuiltInPluginsConfig(
                    builtInPluginsEvt.Config,
                    saved: builtInPluginsEvt.Saved,
                    error: builtInPluginsEvt.Error);

                if (!string.IsNullOrWhiteSpace(builtInPluginsEvt.Config.ReasoningEffort))
                {
                    Shell?.SaveReasoningEffort(builtInPluginsEvt.Config.ReasoningEffort);
                    _conversation.Composer.SetReasoningEffort(builtInPluginsEvt.Config.ReasoningEffort);
                }
                if (builtInPluginsEvt.Config.AgentTeamEnabled is { } serverAgentTeam)
                {
                    Shell?.SaveAgentTeamEnabled(serverAgentTeam);
                    _conversation.Composer.SetAgentTeamMode(serverAgentTeam);
                }

                if (builtInPluginsEvt.Config.ExperimentalFlags is { Count: > 0 } serverFlags)
                {
                    foreach (var (flagId, flagOn) in serverFlags)
                        Shell?.SaveExperimentalPlugin(flagId, flagOn);
                    _settingsView?.SetExperimentalStates(Shell?.Settings.ExperimentalPlugins);
                    _pluginsView?.SetExperimentalStates(Shell?.Settings.ExperimentalPlugins);
                    _conversation.SetReadAloudEnabled(
                        serverFlags.TryGetValue(PluginsView.ExperimentalIds.ReadAloud, out var raOn) && raOn);
                    _conversation.SetCotTranslationEnabled(
                        serverFlags.TryGetValue(PluginsView.ExperimentalIds.CotTranslation, out var cotOn) && cotOn);
                    var voiceOn = serverFlags.TryGetValue(PluginsView.ExperimentalIds.VoiceInput, out var vOn) && vOn;
                    _conversation.Composer.SetVoiceInputEnabled(voiceOn);
                    if (voiceOn)
                        _ = SendVoiceCommandAsync(new GetVoiceStatusCommand { RequestId = Guid.NewGuid().ToString("N") });
                    if (builtInPluginsEvt.Saved)
                        _ = RequestSkillsAsync();
                }
                else if (!_syncedLocalExperimentalToEngine
                         && !builtInPluginsEvt.Saved
                         && Shell?.Settings.ExperimentalPlugins is { Count: > 0 } localFlags)
                {
                    _syncedLocalExperimentalToEngine = true;
                    _ = SendBuiltInPluginsUpdateAsync(new UpdateBuiltInPluginsConfigCommand
                    {
                        RequestId = Guid.NewGuid().ToString("N"),
                        ExperimentalFlags = new Dictionary<string, bool>(localFlags, StringComparer.OrdinalIgnoreCase),
                    });
                }
                break;

            case SessionsImportedEvent importedEvt:
                if (!string.IsNullOrWhiteSpace(importedEvt.Error))
                {
                    _pluginsView?.SetChatImportStatus(importedEvt.Error, isError: true);
                }
                else
                {
                    _pluginsView?.SetChatImportStatus(
                        $"已成功导入 {importedEvt.ImportedCount} 个会话到左侧历史列表。",
                        isError: false);
                }
                break;

            case GoalUpdatedEvent goalEvt:
                if (string.Equals(goalEvt.SessionId, _selectedSessionId, StringComparison.Ordinal))
                {
                    _conversation.Composer.SetGoal(goalEvt.Goal);
                }
                if (goalEvt.Error is { Length: > 0 } goalErr)
                    Console.Error.WriteLine($"[ui] 目标操作提示：{goalErr}");
                break;

            case JobsListedEvent jobsEvt:
                if (string.Equals(jobsEvt.SessionId, _selectedSessionId, StringComparison.Ordinal))
                {
                    _conversation.BackgroundTasks.ApplyList(jobsEvt.Jobs);
                }
                break;

            case JobOutputEvent jobOutEvt:
                if (string.Equals(jobOutEvt.SessionId, _selectedSessionId, StringComparison.Ordinal))
                {
                    _conversation.BackgroundTasks.ApplyOutput(jobOutEvt.Job, jobOutEvt.OutputDelta);
                }
                break;

            case SkillsListedEvent skillsEvt:
                ApplyDiscoveredSkills(skillsEvt.Skills);
                break;

            case DshMarketIndexesListedEvent dshIdxEvt:
                _lastDshIndexes = dshIdxEvt.Indexes;
                _pluginsView?.ApplyDshMarketIndexes(dshIdxEvt.Indexes, dshIdxEvt.Error);
                if (dshIdxEvt.Error is null && dshIdxEvt.Indexes.Count > 0)
                {
                    var activeUrl = dshIdxEvt.Indexes[0].Url;
                    _ = SendDshCommandAsync(new SearchDshMarketCommand
                    {
                        RequestId = Guid.NewGuid().ToString("N"),
                        IndexUrl = activeUrl,
                        Language = "zh",
                    });
                }
                break;

            case DshMarketSearchResultEvent dshSearchEvt:
                _pluginsView?.ApplyDshMarketSearchResult(dshSearchEvt);
                break;

            case DshMarketDetailEvent dshDetailEvt:
                _pluginsView?.ApplyDshMarketDetail(dshDetailEvt);
                break;

            case DshBundlesListedEvent dshBundlesEvt:
                _lastDshBundles = dshBundlesEvt.Bundles;
                _lastDshEnvironment = dshBundlesEvt.Environment;
                _pluginsView?.ApplyDshBundles(dshBundlesEvt.Bundles, dshBundlesEvt.Environment, dshBundlesEvt.Error);
                _settingsView?.SetDshBundles(_lastDshBundles);
                ApplyDshBundlesToShell(_lastDshBundles);
                break;

            case DshBundleInspectedEvent dshInspectEvt:
                _pluginsView?.ApplyDshBundleInspection(dshInspectEvt.Inspection);
                break;

            case DshBundleVersionsEvent dshVersionsEvt:
                _pluginsView?.ApplyDshBundleVersions(dshVersionsEvt);
                break;

            case DshInstallProgressEvent dshProgEvt:
                _pluginsView?.ApplyDshInstallProgress(dshProgEvt);
                break;

            case DshBundleChangedEvent dshChangedEvt:
                if (dshChangedEvt.Bundles is not null) _lastDshBundles = dshChangedEvt.Bundles;
                if (dshChangedEvt.Environment is not null) _lastDshEnvironment = dshChangedEvt.Environment;
                _pluginsView?.ApplyDshBundleChanged(dshChangedEvt);
                if (dshChangedEvt.Bundles is not null)
                {
                    _settingsView?.SetDshBundles(_lastDshBundles);
                    ApplyDshBundlesToShell(_lastDshBundles);
                }
                break;

            case DshRouteResponseEvent dshRouteEvt:
                if (string.Equals(dshRouteEvt.RoutePath, "/api/dsh-context/snapshot", StringComparison.Ordinal))
                {
                    var err = dshRouteEvt.Ok ? null : (dshRouteEvt.Error ?? $"HTTP {dshRouteEvt.Status}");
                    _conversation.ContextView.ApplyLiveSnapshot(dshRouteEvt.BodyJson, err);
                    _dshPluginWorkspaceView?.ApplyContextSnapshot(dshRouteEvt.BodyJson, err);
                }
                break;

            case SessionCompactedEvent compactedEvt when compactedEvt.SessionId == _selectedSessionId:
                if (compactedEvt.Applied && compactedEvt.EstimatedTokensAfter > 0)
                {
                    var prevUsage = _sessionUsage.GetValueOrDefault(compactedEvt.SessionId);
                    var windowTokens = prevUsage?.ContextWindowTokens is > 0
                        ? prevUsage.ContextWindowTokens.Value
                        : 128_000;
                    var afterRatio = Math.Clamp((double)compactedEvt.EstimatedTokensAfter / windowTokens, 0, 1);
                    var updatedUsage = prevUsage is not null
                        ? prevUsage with
                        {
                            EstimatedContextTokens = compactedEvt.EstimatedTokensAfter,
                            MessageTokens = compactedEvt.EstimatedTokensAfter,
                            WindowRatio = afterRatio,
                        }
                        : new UsageReportedEvent
                        {
                            Sequence = compactedEvt.Sequence,
                            SessionId = compactedEvt.SessionId,
                            EstimatedContextTokens = compactedEvt.EstimatedTokensAfter,
                            MessageTokens = compactedEvt.EstimatedTokensAfter,
                            ContextWindowTokens = windowTokens,
                            WindowRatio = afterRatio,
                        };
                    _sessionUsage[compactedEvt.SessionId] = updatedUsage;
                    _rightDock.ApplyUsage(updatedUsage);
                    _conversation.ApplyUsage(updatedUsage, _lastProviderConfig?.Model);
                }

                var compactNotice = !string.IsNullOrWhiteSpace(compactedEvt.Error)
                    ? $"手动压缩失败：{compactedEvt.Error}"
                    : compactedEvt.Applied
                        ? (compactedEvt.Diagnostic ?? $"已手动压缩会话上下文，合并 {compactedEvt.RemovedMessages} 条历史消息。")
                        : (compactedEvt.Diagnostic ?? "当前上下文暂无需压缩。");
                _conversation.Add(new NoticeItem
                {
                    At = DateTimeOffset.Now,
                    Id = $"notice-{Guid.NewGuid():N}"[..16],
                    Level = !string.IsNullOrWhiteSpace(compactedEvt.Error) ? NoticeLevel.Warning : NoticeLevel.Info,
                    Text = compactNotice,
                });
                break;

            case TextTranslatedEvent trEvt when trEvt.SessionId == _selectedSessionId:
                _conversation.ApplyReasoningTranslation(trEvt.ItemId, trEvt.TranslatedText, trEvt.Provider, trEvt.Error);
                break;

            case VoiceStatusEvent voiceStatusEvt:
                _pluginsView?.ApplyVoiceStatus(voiceStatusEvt);
                break;

            case CuaStatusEvent cuaStatusEvt:
                _pluginsView?.ApplyCuaStatus(cuaStatusEvt);
                break;

            case HarnessOverviewEvent harnessEvt:
                _settingsView?.AutoHarness.Apply(harnessEvt);
                break;

            case VoiceTranscribedEvent voiceTrEvt:
                _conversation.Composer.SetVoiceState(Composer.VoiceInputUiState.Idle);
                if (!string.IsNullOrWhiteSpace(voiceTrEvt.Error))
                {
                    _conversation.Add(new NoticeItem
                    {
                        At = DateTimeOffset.Now,
                        Id = $"notice-{Guid.NewGuid():N}"[..16],
                        Level = NoticeLevel.Warning,
                        Text = $"语音转写失败：{voiceTrEvt.Error}",
                    });
                }
                else if (!string.IsNullOrWhiteSpace(voiceTrEvt.Text))
                {
                    _conversation.Composer.AppendDraftText(voiceTrEvt.Text);
                }
                else
                {
                    _conversation.Add(new NoticeItem
                    {
                        At = DateTimeOffset.Now,
                        Id = $"notice-{Guid.NewGuid():N}"[..16],
                        Level = NoticeLevel.Info,
                        Text = "未识别到清晰语音，请靠近麦克风重试。",
                    });
                }
                break;

            case TurnCompletedEvent done when done.SessionId == _selectedSessionId:
                _rightDock.TaskContext.SetRunning(false, done.TurnId);
                _conversation.Composer.SetGenerating(false);
                _conversation.OnTurnEnded();

                // 记下轮次终态：M15 的折叠判定要用它——"已关闭"才折，
                // 失败/取消的轮次永远摊开。TurnCompleted 不改任何条目，
                // 所以这条信息只能这样传下去。
                _conversation.SetTurnStatus(done.TurnId, done.Status);

                // 用户中止的回合：给最后一条助手消息打"已停止"标记。
                //
                // dsh 只有这一种情况下会在正文尾部挂标签
                // （AssistantMarkdown.tsx:152-154）；失败走的是 turn-error
                // 那一行，不重复标。这里只认 Cancelled。
                if (done.Status == TurnStatus.Cancelled)
                    _conversation.MarkLastAssistantStopped(done.TurnId);

                _trajectory.OnTurnCompleted(done.TurnId, done.Status, DateTimeOffset.Now);
                RefreshTrajectory();

                if (!IsActive)
                {
                    var statusText = done.Status switch
                    {
                        TurnStatus.Completed => "当前回合已完成。",
                        TurnStatus.Failed => $"回合执行失败：{done.Diagnostic ?? "请查看详情"}",
                        TurnStatus.Cancelled => "回合已取消。",
                        _ => "回合已结束。",
                    };
                    DesktopNotifier.Notify(
                        "Dougong Desktop",
                        statusText,
                        Shell?.Settings.NotificationsEnabled ?? true);
                }
                break;
        }
    }

    /// <summary>
    /// 侧边栏数据变化后重新注册。
    /// </summary>
    /// <remarks>
    /// 先 Dispose 旧句柄再注册新的——否则同 priority 下"先注册者胜"
    /// 会让界面停在旧内容（P3a 踩过）。句柄从 <c>_handles</c> 里取。
    /// </remarks>
    private void RefreshSidebar()
    {
        var module = BuiltInModules.Find("builtin.sidebar");
        if (module is null) return;

        if (_handles.TryGetValue(module.Id, out var old)) old.Dispose();

        _handles[module.Id] = _slots.Register(module.SlotKey, new SlotOccupant(
            module.Id, 100, MakeTemplate(() => BuildModule(module)), module.Key)
        {
            Origin = SlotOccupantOrigin.BuiltIn,
        });

        // 命令面板里的会话条目是构建时快照，会话列表变了必须重建，
        // 否则新建的会话在 Cmd+K 里搜不到——这不是崩溃，是"新东西搜不到"，
        // 用户只会以为功能坏了。
        RebuildCommandPalette();
    }

    /// <summary>
    /// 执行命令面板选中的命令。
    /// </summary>
    /// <remarks>
    /// <b>会话命令走 <c>session:</c> 前缀</b>而不是另开一个字段：命令 Id 是
    /// 字符串，加前缀就等于在同一个平面里分了类，不需要给 <c>CommandPaletteItem</c>
    /// 额外挂枚举——将来插件注册的命令也照这个约定加前缀即可。
    /// </remarks>
    private void RunCommand(string commandId)
    {
        if (commandId.StartsWith("session:", StringComparison.Ordinal))
        {
            OnSidebarSelect(commandId["session:".Length..]);
            return;
        }

        if (commandId.StartsWith("workspace:", StringComparison.Ordinal))
        {
            var path = commandId["workspace:".Length..];
            if (!string.IsNullOrWhiteSpace(path))
            {
                _workspaceOwner.AddWorkspace(path, select: true);
                _vm.ActivePanel = ReservedSlots.Conversation;
                ShowToast($"已切换工作区：{Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}");
            }
            return;
        }

        switch (commandId)
        {
            case CommandPaletteModule.NewSession:
                OnSidebarSelect(SidebarView.NewSessionKey);
                break;

            case CommandPaletteModule.CopySessionMarkdown:
                _ = _conversation.CopySessionAsMarkdownAsync();
                break;

            case CommandPaletteModule.ExportSessionLog:
                _ = RequestExportSessionLogAsync();
                break;

            case CommandPaletteModule.OpenSettings:
                OpenSettingsModal();
                break;

            case CommandPaletteModule.OpenPlugins:
                _vm.ActivePanel = "plugins";
                break;

            case CommandPaletteModule.OpenTasks:
                OnSidebarSelect(SidebarView.TasksKey);
                break;

            case CommandPaletteModule.ToggleSidebar:
                Shell.ToggleSidebar();
                break;

            case CommandPaletteModule.ToggleRightbar:
                Shell.ToggleRightbar();
                break;

            case CommandPaletteModule.ThemeLight:
                OnThemeAppearanceRequested("light");
                _settingsView?.SetThemeAppearance("light");
                break;

            case CommandPaletteModule.ThemeDark:
                OnThemeAppearanceRequested("dark");
                _settingsView?.SetThemeAppearance("dark");
                break;

            case CommandPaletteModule.ThemeSystem:
                OnThemeAppearanceRequested("system");
                _settingsView?.SetThemeAppearance("system");
                break;

            case CommandPaletteModule.ToggleReducedMotion:
                OnReducedMotionRequested(!DshMotion.ReducedMotion);
                break;

            default:
                Console.Error.WriteLine($"[ui] 未实现的命令：{commandId}");
                break;
        }
    }

    /// <summary>
    /// 发送一条消息。
    /// </summary>
    /// <remarks>
    /// <b>没有当前会话时先建一个</b>：用户打开应用直接打字是最自然的入口，
    /// 让他先去侧边栏点"新建会话"才能开始说话是多余的仪式。
    /// <para>
    /// <b>先本地回显用户消息</b>：引擎会把它作为条目发回来，但那是异步的。
    /// 不等回显会让用户按了回车之后界面毫无变化——看起来像没发出去。
    /// 用本地条目保证"按下即有反馈"，服务端的同名条目到达时按 Id 覆盖。
    /// </para>
    /// </remarks>
    private async Task SubmitAsync(
        string text,
        string? userSkill = null,
        IReadOnlyList<string>? attachments = null)
    {
        var payloadAttachments = attachments is { Count: > 0 } ? attachments : null;
        string? createId = null;
        try
        {
            if (_selectedSessionId is null)
            {
                // CreateSessionCommand 的响应是 SessionOpenedEvent，
                // 会话 Id 在事件里回来——这里不能自己编一个。
                // 所以先把待发的正文挂起，等 SessionOpenedEvent 到达再补发回合。
                // 直接 return 会把用户刚输入的内容丢掉。
                createId = Guid.NewGuid().ToString("N");
                _pendingFirstMessages[createId] = (text, userSkill, payloadAttachments);
                _selectedCreateRequest = createId;

                await _engine.SendAsync(new CreateSessionCommand
                {
                    RequestId = createId,
                    Workspace = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory,
                    Title = text.Length > 24 ? text[..24] : text,
                });

                return;
            }

            await _engine.SendAsync(new StartTurnCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = _selectedSessionId,
                Input = text,
                UserSkill = userSkill,
                Attachments = payloadAttachments,
            });
        }
        catch (Exception ex)
        {
            if (createId is not null)
            {
                _pendingFirstMessages.Remove(createId);
                if (_selectedCreateRequest == createId) _selectedCreateRequest = null;
            }
            Console.Error.WriteLine($"[ui] 发送失败：{ex.Message}");
            _conversation.Add(new NoticeItem
            {
                At = DateTimeOffset.Now,
                Id = $"notice-{Guid.NewGuid():N}"[..16],
                Level = NoticeLevel.Error,
                Text = $"消息没有发出去：{ex.Message}",
            });
        }
    }

    /// <summary>
    /// 显示审批卡片、上待决锁。
    /// </summary>
    /// <remarks>
    /// <b>单一待决锁</b>：同一时刻只允许一条未答复的审批。引擎侧本来就是串行的
    /// （同一会话不能并发回合），但界面必须自己也守这条——否则第二条审批到达时
    /// 会出现两张卡片，用户答完第一张后第二张的答案可能配错回合。
    /// <para>
    /// <b>同一 RequestId 重复到达要忽略</b>：重连或重同步可能重放事件，
    /// 重复插入会出现两张一模一样的卡片，而答了其中一张另一张仍可点。
    /// </para>
    /// </remarks>
    private void ShowApproval(ApprovalRequest request)
    {
        if (_conversation.PendingApprovals.ContainsKey(request.RequestId))
        {
            Console.Error.WriteLine($"[ui] 重复的审批请求已忽略：{request.RequestId}");
            return;
        }

        // 单一待决锁：已有未答复的审批时，新的这条**必须排队**而不是丢弃。
        // 丢弃的话引擎侧的审批器会一直阻塞到 5 分钟超时——用户看到的是
        // "回合莫名其妙卡死"，而根本不知道有一条审批被界面吞了。
        if (_conversation.PendingApprovals.Count > 0)
        {
            _approvalQueue.Enqueue(request);
            Console.Error.WriteLine($"[ui] 已有待决审批，新的请求排队：{request.RequestId}");
            return;
        }

        var card = new ApprovalCard(request);
        card.Decided += (decision, reason) =>
        {
            _conversation.ResolveApproval(request.RequestId);
            _conversation.Composer.SetApprovalPending(false);
            _ = RespondApprovalAsync(request.RequestId, decision, reason);

            // 展示排队中的下一条（如果有）
            ShowNextQueuedApproval();
        };

        _conversation.AddApproval(card);
        _conversation.Composer.SetApprovalPending(true, request.ToolName);
    }

    /// <summary>显示队列里的下一条审批。</summary>
    private void ShowNextQueuedApproval()
    {
        if (_conversation.PendingApprovals.Count > 0) return;
        if (!_approvalQueue.TryDequeue(out var next)) return;

        ShowApproval(next);
    }

    /// <summary>把审批答复送回引擎。</summary>
    /// <remarks>
    /// <b>失败只记日志，不改界面状态</b>：卡片已经把"已允许"显示出来了。
    /// 这里再回滚会让界面反复横跳；而且真正的事实由引擎的审批器决定——
    /// 它收不到答复就按超时拒绝处理，回合会自己结束。
    /// </remarks>
    private async Task RespondApprovalAsync(string requestId, ApprovalDecision decision, string? reason)
    {
        try
        {
            await _engine.SendAsync(new RespondApprovalCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Response = new ApprovalResponse(requestId, decision, reason),
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 审批答复发送失败：{ex.Message}");
        }
    }

    /// <summary>显示附着式提问卡片并上待决锁（P8d D2）。</summary>
    private void ShowUserQuestion(UserQuestionRequest request) =>
        _conversation.AddQuestion(request);

    private async Task RespondUserQuestionAsync(UserQuestionResponse response)
    {
        try
        {
            await _engine.SendAsync(new RespondUserQuestionCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Response = response,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 提问答复发送失败：{ex.Message}");
        }
    }

    /// <summary>向引擎发送会话目标控制动作（P8d D6）。</summary>
    private async Task SendGoalActionAsync(GoalCommandAction action, string? objective = null)
    {
        if (_selectedSessionId is not { } sessionId)
        {
            // 自检或尚未建会话时允许本地清空预览条带
            if (action == GoalCommandAction.Clear)
                _conversation.Composer.SetGoal(null);
            return;
        }

        try
        {
            await _engine.SendAsync(new UpdateGoalCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sessionId,
                Action = action,
                Objective = objective,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 目标操作 {action} 失败：{ex.Message}");
        }
    }

    private async Task RequestJobsListAsync()
    {
        if (_selectedSessionId is not { } sessionId) return;
        try
        {
            await _engine.SendAsync(new ListJobsCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sessionId,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 查询后台任务失败：{ex.Message}");
        }
    }

    private async Task RequestJobOutputAsync(string jobId, long cursor)
    {
        if (_selectedSessionId is not { } sessionId) return;
        try
        {
            await _engine.SendAsync(new ReadJobOutputCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sessionId,
                JobId = jobId,
                Cursor = cursor,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 拉取后台任务输出失败：{ex.Message}");
        }
    }

    private async Task StopJobAsync(string jobId)
    {
        if (_selectedSessionId is not { } sessionId) return;
        try
        {
            await _engine.SendAsync(new StopJobCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sessionId,
                JobId = jobId,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 停止后台任务失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 斜杠命令清单。
    /// </summary>
    /// <remarks>
    /// <b>只放已实现的</b>：Arc 会把命令列给用户，点了没反应比没有更糟。
    /// 现在能用的只有"清空对话"和"打开设置"——它们是纯本地动作，
    /// 不依赖引擎状态。
    /// <para>
    /// dsh 的 <c>ui-commands</c> 有更多（/model、/permission、/compact…）。
    /// 那些要等对应功能实现后再加，现在加等于给假入口。
    /// </para>
    /// </remarks>
    private IReadOnlyList<TKCode.Arc.AiCommand> BuildSlashCommands()
    {
        var commands = new List<TKCode.Arc.AiCommand>
        {
            new()
            {
                Id = "new",
                Name = "new",
                Description = "开启一个新会话",
            },
            new()
            {
                Id = "model",
                Name = "model",
                Description = "切换模型（可附带模型名，如 /model deepseek-reasoner；不带参数打开模型设置）",
            },
            new()
            {
                Id = "permission",
                Name = "permission",
                Description = "切换权限预设（如 /permission ask 或 /permission auto；不带参数打开权限设置）",
            },
            new()
            {
                Id = "goal",
                Name = "goal",
                Description = "创建或编辑当前会话目标（如 /goal 完成代码重构；不带参数弹出编辑框）",
            },
            new()
            {
                Id = "plan",
                Name = "plan",
                Description = "进入计划模式：先只读探索并制定完整实施方案，确认后再执行（如 /plan 重构插件模块）",
            },
            new()
            {
                Id = "feedback",
                Name = "feedback",
                Description = "发送关于当前会话的反馈",
            },
            new()
            {
                Id = "compact",
                Name = "compact",
                Description = "压缩以上对话内容（可附带保留重点，如 /compact 保留接口契约）",
            },
            new()
            {
                Id = "export",
                Name = "export",
                Description = "将当前会话内容导出为 ZIP",
            },
            new()
            {
                Id = "clear",
                Name = "clear",
                Description = "清空当前消息流（不删除会话）",
            },
            new()
            {
                Id = "plugins",
                Name = "plugins",
                Description = "打开插件管理",
            },
            new()
            {
                Id = "browser",
                Name = "browser",
                Description = "打开右栏内置浏览器（可附带网址，例如 /browser http://localhost:3000）",
            },
            new()
            {
                Id = "settings",
                Name = "settings",
                Description = "打开设置",
            },
        };

        foreach (var skill in SkillProjection.ToSlashCommands(_discoveredSkills))
        {
            commands.Add(new TKCode.Arc.AiCommand
            {
                Id = skill.CommandId,
                Name = skill.Name,
                Description = skill.Description,
            });
        }

        return commands;
    }

    private void ApplyDiscoveredSkills(IReadOnlyList<SkillInfo> skills)
    {
        _discoveredSkills = skills ?? [];
        _conversation.SetKnownSkills(_discoveredSkills);
        _conversation.Composer.SetCommands(BuildSlashCommands());
    }

    private async Task RequestSkillsAsync()
    {
        try
        {
            await _engine.SendAsync(new ListSkillsCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Workspace = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 拉取 Skill 清单失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 执行斜杠命令（内置命令本地执行，`/skill-name` 转成模型 Skill 调用回合）。
    /// </summary>
    private void RunSlashCommandWithText(string commandId, string? extraText)
    {
        if (SkillProjection.TryParseSkillCommandId(commandId, out var skillName))
        {
            var skill = _discoveredSkills.FirstOrDefault(s => s.Name == skillName && s.UserInvocable);
            if (skill is null) return;
            if (skill.ModelInvocable)
                _ = SubmitAsync(SkillProjection.FormatInvocationPrompt(skillName, extraText));
            else
                _ = SubmitAsync($"/{skillName} {extraText}".TrimEnd(), skillName);
            return;
        }

        switch (commandId)
        {
            case "new":
                SelectSession(null);
                _conversation.Clear();
                _conversation.SetHeaderTitle(null);
                _conversation.Composer.SetGoal(null);
                _trajectory.Clear();
                RefreshTrajectory();
                _conversation.Composer.FocusInput();
                break;

            case "model":
                if (!string.IsNullOrWhiteSpace(extraText))
                    _ = SendModelSwitchAsync(extraText.Trim());
                else
                    _conversation.Composer.OpenModelSelector();
                break;

            case "permission":
                if (!string.IsNullOrWhiteSpace(extraText))
                    _ = SendPermissionSwitchAsync(extraText.Trim());
                else
                    _conversation.Composer.OpenPermissionSelector();
                break;

            case "feedback":
                ShowSessionFeedbackModal();
                break;

            case "export":
                _ = RequestExportSessionLogAsync();
                break;

            case "goal":
                if (!string.IsNullOrWhiteSpace(extraText))
                {
                    var action = _conversation.Composer.GoalStrip.CurrentGoal is not null
                        ? GoalCommandAction.Edit
                        : GoalCommandAction.Create;
                    _ = SendGoalActionAsync(action, extraText.Trim());
                }
                else
                {
                    OpenGoalPromptModal(_conversation.Composer.GoalStrip.CurrentGoal);
                }
                break;

            case "plan":
                var planPrompt = string.IsNullOrWhiteSpace(extraText)
                    ? "请先调用 enter_plan_mode 进入计划模式，只读调研当前任务并提交完整方案供我审阅。"
                    : $"请先调用 enter_plan_mode 进入计划模式，只读调研以下任务并通过 exit_plan_mode 提交完整实施计划：{extraText.Trim()}";
                _ = SubmitAsync(planPrompt);
                break;

            case "compact":
                if (string.IsNullOrWhiteSpace(_selectedSessionId))
                {
                    _conversation.Add(new NoticeItem
                    {
                        At = DateTimeOffset.Now,
                        Id = $"notice-{Guid.NewGuid():N}"[..16],
                        Level = NoticeLevel.Info,
                        Text = "当前尚未开始会话，发送消息后可使用 /compact 手动压缩上下文。",
                    });
                    break;
                }
                _conversation.Add(new NoticeItem
                {
                    At = DateTimeOffset.Now,
                    Id = $"notice-{Guid.NewGuid():N}"[..16],
                    Level = NoticeLevel.Info,
                    Text = string.IsNullOrWhiteSpace(extraText)
                        ? "正在手动压缩当前会话上下文…"
                        : $"正在按重点「{extraText.Trim()}」手动压缩当前会话上下文…",
                });
                _ = SendCompactSessionAsync(_selectedSessionId, extraText?.Trim());
                break;

            case "clear":
                _conversation.Clear();
                _trajectory.Clear();
                RefreshTrajectory();
                break;

            case "plugins":
                _vm.ActivePanel = "plugins";
                break;

            case "browser":
                if (!string.IsNullOrWhiteSpace(extraText))
                    _rightDock.OpenUrlInBrowser(extraText.Trim());
                else
                    _rightDock.SelectTab(RightDock.Keys.Browser);
                break;

            case "settings":
                OpenSettingsModal();
                break;

            default:
                // 不认识的命令：如实说明，不静默吞掉
                Console.Error.WriteLine($"[ui] 未实现的斜杠命令：{commandId}");
                _conversation.Add(new NoticeItem
                {
                    At = DateTimeOffset.Now,
                    Id = $"notice-{Guid.NewGuid():N}"[..16],
                    Level = NoticeLevel.Warning,
                    Text = $"命令 /{commandId} 还没有实现。",
                });
                break;
        }
    }

    /// <summary>请求某个目录的内容（右栏文件树）。</summary>
    private async Task RequestDirectoryAsync(string path)
    {
        var request = _fileNavigationRequest = Guid.NewGuid().ToString("N");
        try
        {
            await _engine.SendAsync(new ListDirectoryCommand
            {
                RequestId = request,
                Path = path,
                Workspace = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 列目录失败：{ex.Message}");
            if (_fileNavigationRequest == request)
                _rightDock.ApplyDirectory(new DirectoryListedEvent
                {
                    Sequence = 0, RequestId = request, Path = path, Entries = [], Error = ex.Message,
                });
        }
    }

    /// <summary>请求读取工作区内单个文件用于右栏预览（P8e E7，支持 path:line[:col] / path#Lline 定位）。</summary>
    private async Task RequestFilePreviewAsync(string rawPath)
    {
        var (path, line, col) = DocumentPreviewClassifier.ParseFileTarget(rawPath);
        _pendingPreviewLine = line;
        _pendingPreviewColumn = col;
        _rightDock.ShowFileLoading(path);
        var request = _fileNavigationRequest = Guid.NewGuid().ToString("N");
        try
        {
            await _engine.SendAsync(new ReadFileCommand
            {
                RequestId = request,
                Path = path,
                Workspace = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 读取文件预览失败：{ex.Message}");
            if (_fileNavigationRequest != request) return;
            _pendingPreviewLine = null;
            _pendingPreviewColumn = null;
            _rightDock.ApplyFilePreview(new FileReadEvent
            {
                Sequence = 0,
                Path = path,
                Error = $"无法读取文件：{ex.Message}",
            });
        }
    }

    /// <summary>将右栏 CodeEditor 中的修改安全写回当前工作区文件。</summary>
    private async Task RequestFileSaveAsync(string path, string content)
    {
        try
        {
            await _engine.SendAsync(new WriteFileCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Path = path,
                Content = content,
                Workspace = _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 保存文件失败：{ex.Message}");
            ShowToast($"保存失败：{ex.Message}");
        }
    }

    /// <summary>补发新会话的首条消息。</summary>
    private async Task SendFirstTurnAsync(
        string sessionId,
        string text,
        string? userSkill,
        IReadOnlyList<string>? attachments = null)
    {
        try
        {
            await _engine.SendAsync(new StartTurnCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sessionId,
                Input = text,
                UserSkill = userSkill,
                Attachments = attachments is { Count: > 0 } ? attachments : null,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 补发首条消息失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 提交消息反馈。
    /// </summary>
    /// <remarks>
    /// <b>失败只记日志</b>：反馈是锦上添花，发不出去不该打扰用户。
    /// 界面上那边已经显示"已记录"了——回滚那个显示比静默失败更糟。
    /// </remarks>
    private async Task SendFeedbackAsync(
        string itemId, IpcFeedbackRating rating, string? reason)
    {
        try
        {
            await _engine.SendAsync(new SubmitFeedbackCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                ItemId = itemId,
                Rating = rating,
                Reason = reason,
                SessionId = _selectedSessionId,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 反馈提交失败：{ex.Message}");
        }
    }

    /// <summary>取消当前回合。</summary>
    private async Task StopTurnAsync()
    {
        if (_selectedSessionId is not { } sessionId) return;

        try
        {
            await _engine.SendAsync(new CancelTurnCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sessionId,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 取消失败：{ex.Message}");
        }
    }

    /// <summary>侧边栏选中回调。</summary>
    private void OnSidebarSelect(string key)
    {
        switch (key)
        {
            case SidebarView.PluginsKey:
                _vm.ActivePanel = "plugins";
                break;

            case SidebarView.SettingsKey:
                OpenSettingsModal();
                break;

            case SidebarView.TasksKey:
                _vm.ActivePanel = "tasks";
                _ = RequestScheduledTasksAsync();
                break;

            case SidebarView.MoreKey:
                if (_commandPalette is not null)
                    _commandPalette.IsOpen = true;
                break;

            case SidebarView.NewSessionKey:
                _conversation.Clear();
                _trajectory.Clear();
                RefreshTrajectory();
                _vm.ActivePanel = ReservedSlots.Conversation;
                SelectSession(null);
                _rightDock.SwitchSessionSurface(null);
                RefreshSidebar();
                break;

            case "__offline":
            case "__empty":
                break;

            default:
                if (key.StartsWith(SidebarView.DshBundleKeyPrefix, StringComparison.Ordinal))
                {
                    _activeDshWorkspaceBundle = key[SidebarView.DshBundleKeyPrefix.Length..];
                    _vm.ActivePanel = "dsh-plugin";
                    if (_dshPluginWorkspaceView is not null)
                    {
                        var active = _lastDshBundles?.FirstOrDefault(b =>
                            string.Equals(b.Name, _activeDshWorkspaceBundle, StringComparison.OrdinalIgnoreCase));
                        _dshPluginWorkspaceView.ShowBundle(active, _activeDshWorkspaceBundle, _currentSessions, _lastDshEnvironment?.ClientHostUrl);
                    }
                    if (string.Equals(_activeDshWorkspaceBundle, "dsh-context", StringComparison.OrdinalIgnoreCase))
                        _ = RequestDshContextSnapshotAsync();
                    break;
                }
                SelectSession(key);
                _vm.ActivePanel = ReservedSlots.Conversation;
                _ = OpenSessionAsync(key);
                break;
        }
    }

    private void SelectSession(string? sessionId)
    {
        if (_selectedSessionId != sessionId || sessionId is null)
        {
            _displayedSnapshotId = null;
            _rightDock.CloseFilePreview();
            _fileNavigationRequest = null;
            _rightDock.ApplyPlan(null);
            _rightDock.ApplyWorkspaceChanges(sessionId is not null ? _sessionChanges.GetValueOrDefault(sessionId) : null);
            _rightDock.TaskContext.SetSession(sessionId, _workspaceOwner.ActiveWorkspace ?? Environment.CurrentDirectory);
            // A previous run's bundle is never displayed as the newly selected task's active context.
            _rightDock.TaskContext.Apply(null);
            var restoredUsage = sessionId is not null ? _sessionUsage.GetValueOrDefault(sessionId) : null;
            _rightDock.ApplyUsage(restoredUsage);
            _conversation.ApplyUsage(restoredUsage, _lastProviderConfig?.Model);
            _trajectory.Clear();
            RefreshTrajectory();
            _approvalQueue.Clear();
            _conversation.Composer.SetApprovalPending(false);
            var selectedSummary = sessionId is null
                ? null
                : _currentSessions?.FirstOrDefault(s => s.Id == sessionId);
            _conversation.SetHeaderTitle(selectedSummary?.Title);
            _conversation.SetSessionAgentPreset(selectedSummary?.AgentPresetId, selectedSummary?.AgentPresetName);
            _ = RequestDirectoryAsync(string.Empty);
        }
        _selectedCreateRequest = null;
        _selectedSessionId = sessionId;
        _engine.AttachedSessionId = sessionId;
        _conversation.SetActiveSessionId(sessionId);
        _rightDock.SetActiveSessionId(sessionId);
        _conversation.Composer.SetGenerating(false);
        if (_conversation.IsTurnRunning) _conversation.OnTurnEnded();
        _conversation.SelectQuestionSession(sessionId);
        _conversation.Composer.SetGoal(null);
        _conversation.BackgroundTasks.Clear();
        _conversation.Deliverables.Apply(null);
    }

    private async Task OpenSessionAsync(string sessionId)
    {
        try
        {
            await _engine.SendAsync(new OpenSessionCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sessionId,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 打开会话失败：{ex.Message}");
        }
    }

    private void OnWorkspaceChanged(string workspace)
    {
        _rightDock.WorkingDirectory = workspace;
        _rightDock.TaskContext.SetSession(_selectedSessionId, workspace);
        _settingsView?.ProjectDecisions.SetWorkspace(workspace);
        _settingsView?.TaskHandoffs.SetContext(workspace, _selectedSessionId);
        _ = RequestMemoriesAndMcpAsync();
        _conversation.Composer.SetContextItems([]);
        Shell?.SaveWorkspacePreferences(
            _workspaceOwner.ActiveWorkspace,
            _workspaceOwner.RecentWorkspaces,
            _workspaceOwner.ListMode,
            _workspaceOwner.OrderBy,
            _workspaceOwner.ArchivedFilter,
            _workspaceOwner.PinnedSessionIds,
            _workspaceOwner.ArchivedSessionIds,
            _workspaceOwner.ManualSessionOrder,
            _workspaceOwner.WorkspaceTitles,
            _workspaceOwner.DeletedWorkspaces);
        RefreshSidebar();
        _ = RequestDirectoryAsync(string.Empty);
        _ = RequestSkillsAsync();
    }

    private void OnWorkspaceViewPreferencesChanged()
    {
        Shell?.SaveWorkspacePreferences(
            _workspaceOwner.ActiveWorkspace,
            _workspaceOwner.RecentWorkspaces,
            _workspaceOwner.ListMode,
            _workspaceOwner.OrderBy,
            _workspaceOwner.ArchivedFilter,
            _workspaceOwner.PinnedSessionIds,
            _workspaceOwner.ArchivedSessionIds,
            _workspaceOwner.ManualSessionOrder,
            _workspaceOwner.WorkspaceTitles,
            _workspaceOwner.DeletedWorkspaces);
        RefreshSidebar();
    }

    private void ShowToast(
        string message,
        DshToastTone tone = DshToastTone.Info,
        int durationMs = 0,
        IReadOnlyList<DshToastAction>? actions = null) =>
        _toastOverlay.Show(message, tone, durationMs, actions);

    private async Task CopyTextWithToastAsync(string text, string successMessage, string failMessage)
    {
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
            {
                await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(cb, text);
                ShowToast(successMessage, DshToastTone.Success);
                return;
            }
        }
        catch
        {
            // fall through
        }

        ShowToast(failMessage, DshToastTone.Warning);
    }

    private async Task RequestSearchSessionsAsync(string query)
    {
        try
        {
            await _engine.SendAsync(new SearchSessionsCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Query = query,
                Limit = 20,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 搜索会话历史失败：{ex.Message}");
        }
    }

    private async Task PickWorkspaceDirectoryAsync()
    {
        try
        {
            var provider = StorageProvider;
            if (provider is null || !provider.CanPickFolder)
            {
                ShowToast("目录选择器不可用", DshToastTone.Warning);
                return;
            }

            var picked = await provider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
            {
                Title = "添加工作区",
                AllowMultiple = false,
            });

            var local = picked.FirstOrDefault()?.Path.LocalPath;
            if (string.IsNullOrWhiteSpace(local)) return;
            var norm = WorkspaceCatalog.NormalizePath(local);
            if (!Directory.Exists(norm))
            {
                ShowToast("无法打开文件夹", DshToastTone.Warning);
                return;
            }

            var alreadyKnown = _workspaceOwner.RecentWorkspaces.Contains(norm, WorkspaceCatalog.PathComparer);
            _workspaceOwner.AddWorkspace(norm, select: true);
            if (alreadyKnown)
                ShowToast($"已切换到工作区“{WorkspaceCatalog.DisplayNameOf(norm)}”", DshToastTone.Info);
            else
                ShowToast($"已添加工作区“{WorkspaceCatalog.DisplayNameOf(norm)}”", DshToastTone.Success);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 选择工作区目录失败：{ex.Message}");
            ShowToast("无法打开文件夹", DshToastTone.Warning);
        }
    }

    private readonly Dictionary<string, SubagentInfo> _fleetSubagents = new(StringComparer.Ordinal);

    private void RefreshTrajectory()
    {
        var views = _trajectory.BuildViews();
        _conversation.TrajectoryView.ApplyTurns(views);
        _conversation.FleetView.ApplyTrajectory(views);
    }

    private async Task RequestSubagentsListAsync()
    {
        if (_selectedSessionId is not { Length: > 0 } sid) return;
        try
        {
            await _engine.SendAsync(new ListSubagentsCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sid,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 拉取编队子智能体列表失败：{ex.Message}");
        }
    }

    private async Task SendCancelSubagentAsync(string subagentId)
    {
        if (_selectedSessionId is not { Length: > 0 } sid) return;
        try
        {
            await _engine.SendAsync(new CancelSubagentCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sid,
                SubagentId = subagentId,
                Reason = "用户在编队视图中取消",
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 取消子智能体失败：{ex.Message}");
        }
    }

    private async Task SendTakeSubagentResultAsync(string subagentId)
    {
        if (_selectedSessionId is not { Length: > 0 } sid) return;
        try
        {
            await _engine.SendAsync(new TakeSubagentResultCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sid,
                SubagentId = subagentId,
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 获取子智能体结果失败：{ex.Message}");
        }
    }

    private async Task RequestExportSessionLogAsync()
    {
        if (_selectedSessionId is not { Length: > 0 } sid)
        {
            ShowToast("请先选择一个会话", DshToastTone.Warning);
            return;
        }

        ShowExportLogModal(
            title: "正在导出 Session",
            description: $"Session：{sid} 正在准备包含指定 Session、子 Session 和附件的 ZIP 文件");

        try
        {
            await _engine.SendAsync(new ExportSessionLogCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                SessionId = sid,
                Format = "zip",
            });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 导出 Session 日志失败：{ex.Message}");
            ShowExportLogModal(
                title: "Session 导出失败",
                description: $"Session：{sid} 无法启动 Session 导出。（{ex.Message}）");
        }
    }

    private async Task SaveExportedSessionLogAsync(SessionLogExportedEvent evt)
    {
        var hasZip = !string.IsNullOrWhiteSpace(evt.ZipBase64);
        if (!string.IsNullOrWhiteSpace(evt.Error) || (!hasZip && evt.Content is null))
        {
            var err = evt.Error ?? "内容为空";
            Console.Error.WriteLine($"[ui] 导出 Session 日志失败：{err}");
            ShowExportLogModal(
                title: "Session 导出失败",
                description: $"Session：{evt.SessionId} {err}");
            return;
        }

        try
        {
            var provider = StorageProvider;
            if (provider is null || !provider.CanSave)
            {
                DismissExportLogModal();
                ShowToast("当前环境不支持保存文件", DshToastTone.Warning);
                return;
            }

            var saved = await provider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
            {
                Title = hasZip ? "保存 Session 日志 (.zip)" : "保存 Session 日志 (.jsonl)",
                SuggestedFileName = evt.FileName,
                DefaultExtension = hasZip ? "zip" : "jsonl",
                FileTypeChoices = hasZip
                    ? [new Avalonia.Platform.Storage.FilePickerFileType("Session 日志压缩包 (.zip)") { Patterns = ["*.zip"] }]
                    : [new Avalonia.Platform.Storage.FilePickerFileType("JSON Lines 日志") { Patterns = ["*.jsonl"] }],
            });

            var targetPath = saved?.Path.LocalPath;
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                DismissExportLogModal();
                return;
            }

            if (hasZip)
            {
                var bytes = Convert.FromBase64String(evt.ZipBase64!);
                await File.WriteAllBytesAsync(targetPath, bytes);
            }
            else
            {
                await File.WriteAllTextAsync(targetPath, evt.Content!, System.Text.Encoding.UTF8);
            }

            ShowExportLogModal(
                title: "Session 导出已开始下载",
                description: $"Session：{evt.SessionId} 已导出至 {targetPath}");
            Console.Error.WriteLine($"[ui] Session 日志已保存到：{targetPath}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ui] 保存 Session 日志失败：{ex.Message}");
            ShowExportLogModal(
                title: "Session 导出失败",
                description: $"Session：{evt.SessionId} {ex.Message}");
        }
    }

    private void DismissExportLogModal()
    {
        if (_handles.Remove(ExportLogModalSlug, out var old))
            old.Dispose();
        _exportLogModal = null;
    }

    private void ShowExportLogModal(string title, string description)
    {
        if (_exportLogModal is { } existing)
        {
            existing.Title.Text = title;
            existing.Description.Text = description;
            return;
        }

        var descBlock = new TextBlock
        {
            Text = description,
            FontSize = 13,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            LineHeight = 20,
        };
        DshTheme.Bind(descBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var closeBtn = new TKCode.Arc.Button
        {
            Content = "关闭",
            Variant = TKCode.Arc.ButtonVariant.Primary,
            Size = TKCode.Arc.ControlSize.Small,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
        };
        closeBtn.Click += (_, _) => DismissExportLogModal();

        var modal = DshModalSurface.Create(
            title: title,
            body: descBlock,
            footer: closeBtn,
            width: 440,
            onDismiss: DismissExportLogModal,
            cardAutomationId: "ExportSessionLogModalCard");

        _exportLogModal = (modal.TitleBlock, descBlock);
        _handles[ExportLogModalSlug] = _slots.Register(ReservedSlots.Overlay, new SlotOccupant(
            ExportLogModalSlug,
            Priority: 150,
            MakeTemplate(() => modal.Root))
        {
            Origin = SlotOccupantOrigin.BuiltIn,
        });
        modal.PlayEntrance();
    }

    /// <summary>1:1 对齐 DSH <c>FeedbackDialog.tsx</c>：7 项反馈分类胶囊 + 多行反馈详情 + 提交回执 Toast。</summary>
    private void ShowSessionFeedbackModal()
    {
        if (_handles.Remove(FeedbackModalSlug, out var old))
            old.Dispose();

        void Dismiss()
        {
            if (_handles.Remove(FeedbackModalSlug, out var h))
                h.Dispose();
        }

        var categories = new (string Key, string Label)[]
        {
            ("task-result", "任务结果"),
            ("instruction-following", "指令理解与遵循"),
            ("product-interaction", "产品功能与交互"),
            ("service-stability", "稳定性和速度"),
            ("resource-cost", "资源使用与费用"),
            ("security-privacy-permission", "安全隐私与权限"),
            ("other", "其他"),
        };

        string? selectedCategory = null;
        var chipButtons = new List<(string Key, Avalonia.Controls.Button Btn, TextBlock Text)>();
        var chipsPanel = new WrapPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 8,
        };

        void RefreshChipStyles()
        {
            foreach (var (key, btn, txt) in chipButtons)
            {
                var active = string.Equals(selectedCategory, key, StringComparison.Ordinal);
                btn.Background = active
                    ? DshTheme.Brush(DshTheme.WithAlpha(DshTheme.Accent, 24))
                    : DshTheme.Brush(DshTheme.Layer2);
                btn.BorderBrush = active
                    ? DshTheme.Brush(DshTheme.Accent)
                    : DshTheme.Brush(DshTheme.BorderL3);
                txt.Foreground = active
                    ? DshTheme.Brush(DshTheme.Accent)
                    : DshTheme.Brush(DshTheme.LabelPrimary);
            }
        }

        foreach (var (key, label) in categories)
        {
            var capturedKey = key;
            var txt = new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            var chip = new Avalonia.Controls.Button
            {
                Content = txt,
                Padding = new Avalonia.Thickness(11, 5),
                CornerRadius = new Avalonia.CornerRadius(14),
                BorderThickness = new Avalonia.Thickness(1),
                MinWidth = 0,
                MinHeight = 0,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            };
            Avalonia.Automation.AutomationProperties.SetAutomationId(chip, $"SessionFeedbackCategory_{capturedKey}");
            chip.Click += (_, _) =>
            {
                selectedCategory = string.Equals(selectedCategory, capturedKey, StringComparison.Ordinal) ? null : capturedKey;
                RefreshChipStyles();
            };
            chipButtons.Add((capturedKey, chip, txt));
            chipsPanel.Children.Add(chip);
        }
        DshTheme.Bind(chipsPanel, RefreshChipStyles);

        var detailBox = new TextBox
        {
            PlaceholderText = "填写详情以帮助我们改进体验，提交内容会包括当前对话的日志",
            AcceptsReturn = true,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Height = 110,
            FontSize = 13,
            Padding = new Avalonia.Thickness(10, 8),
            CornerRadius = new Avalonia.CornerRadius(8),
            BorderThickness = new Avalonia.Thickness(1),
        };
        DshTheme.Bind(detailBox, TextBox.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(detailBox, TextBox.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(detailBox, TextBox.ForegroundProperty, () => DshTheme.LabelPrimary);
        Avalonia.Automation.AutomationProperties.SetAutomationId(detailBox, "SessionFeedbackDetailInput");

        var closeBtn = new TKCode.Arc.Button
        {
            Content = "关闭",
            Variant = TKCode.Arc.ButtonVariant.Secondary,
            Size = TKCode.Arc.ControlSize.Small,
        };
        closeBtn.Click += (_, _) => Dismiss();

        var submitBtn = new TKCode.Arc.Button
        {
            Content = "提交",
            Variant = TKCode.Arc.ButtonVariant.Primary,
            Size = TKCode.Arc.ControlSize.Small,
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(submitBtn, "SessionFeedbackSubmitButton");
        submitBtn.Click += (_, _) =>
        {
            var note = detailBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(selectedCategory) && string.IsNullOrWhiteSpace(note))
            {
                ShowToast("请选择反馈分类或填写反馈详情", DshToastTone.Warning);
                return;
            }
            var payload = string.IsNullOrWhiteSpace(selectedCategory)
                ? note
                : string.IsNullOrWhiteSpace(note)
                    ? $"[{selectedCategory}]"
                    : $"[{selectedCategory}] {note}";
            Dismiss();
            _ = SendFeedbackAsync($"session:{_selectedSessionId ?? "none"}", Ipc.FeedbackRating.Down, payload);
            ShowToast("感谢你的反馈", DshToastTone.Success);
        };

        var footer = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Children = { closeBtn, submitBtn },
        };

        var bodyStack = new StackPanel
        {
            Spacing = 12,
            Children = { chipsPanel, detailBox },
        };

        var modal = DshModalSurface.Create(
            title: "提交反馈",
            body: bodyStack,
            footer: footer,
            width: 460,
            onDismiss: Dismiss,
            cardAutomationId: "SessionFeedbackModalCard");

        _handles[FeedbackModalSlug] = _slots.Register(ReservedSlots.Overlay, new SlotOccupant(
            FeedbackModalSlug,
            Priority: 150,
            MakeTemplate(() => modal.Root))
        {
            Origin = SlotOccupantOrigin.BuiltIn,
        });

        modal.PlayEntrance();
        Avalonia.Threading.Dispatcher.UIThread.Post(() => detailBox.Focus());
    }

    private void OpenWorkspaceInApp(string appId) => OpenWorkspaceInApp(appId, null);

    private void OpenWorkspaceInApp(string appId, string? explicitDirectory)
    {
        var sessionWorkspace = _selectedSessionId is { Length: > 0 } sid
            ? _currentSessions?.FirstOrDefault(s => s.Id == sid)?.Workspace
            : null;
        var dir = !string.IsNullOrWhiteSpace(explicitDirectory) && Directory.Exists(explicitDirectory)
            ? explicitDirectory
            : !string.IsNullOrWhiteSpace(sessionWorkspace) && Directory.Exists(sessionWorkspace)
                ? sessionWorkspace
                : _workspaceOwner.ActiveWorkspace;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            dir = Environment.CurrentDirectory;

        var (ok, error) = OpenInAppService.Launch(appId, dir);
        if (ok)
        {
            Shell?.SavePreferredOpenInApp(appId);
        }
        else
        {
            Console.Error.WriteLine($"[ui] 在应用中打开 ({appId}) 失败：{error}");
            ShowToast("打开失败，请重试", DshToastTone.Warning);
        }
    }

    /// <summary>在自检模式下把示例会话条目同步喂入轨迹仓库，便于无 provider 时直观验收 Trajectory 视图。</summary>
    private void SeedSelfTestTrajectory()
    {
        _trajectory.Clear();
        _trajectory.SetModelName("selftest-model");

        var t0 = DateTimeOffset.Now.AddSeconds(-12);
        const string TurnId = "turn-selftest-trajectory";
        _trajectory.OnTurnStarted(TurnId, t0);

        var offset = 0.0;
        foreach (var item in _conversation.Items)
        {
            var stamped = item with { At = t0.AddSeconds(offset) };
            _trajectory.OnItemAdded(TurnId, stamped);
            offset += item is IpcToolCallItem { ApprovalElapsed: { } w, ExecutionElapsed: { } e }
                ? Math.Max(0.4, (w + e).TotalSeconds)
                : 0.6;
        }

        _trajectory.OnTurnCompleted(TurnId, TurnStatus.Completed, t0.AddSeconds(offset + 0.5));
        RefreshTrajectory();
    }

    private static Control Placeholder(string title, string subtitle)
    {
        var sub = new TextBlock
        {
            Text = subtitle,
            FontSize = 12,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        };
        DshTheme.Bind(sub, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        return new Border
        {
            Padding = new Avalonia.Thickness(20),
            Child = new StackPanel
            {
                Spacing = 8,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = title,
                        FontSize = 16,
                        FontWeight = Avalonia.Media.FontWeight.SemiBold,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    },
                    sub,
                },
            },
        };
    }

    /// <summary>
    /// 造一个 slot 模板。
    /// </summary>
    /// <remarks>
    /// <b>必须用 <c>FuncDataTemplate.Create</c>（无类型约束），不能用 <c>FuncDataTemplate&lt;object&gt;</c></b>。
    /// 后者只在数据是 <c>object</c> 时才匹配；而 slot 的 <c>ContentControl.Content</c> 放的是
    /// <c>string</c>（slot key），类型不匹配 → <c>ContentPresenter</c> 建了但里面是空的。
    /// 实测表现就是 <c>Sidebar 0</c>：模板有、子节点有、但真正的控件没被构建。
    /// </remarks>
    /// <summary>
    /// 造一个 slot 模板。
    /// </summary>
    /// <remarks>
    /// <b>用带 <c>match</c> 的重载，不要用 <c>FuncDataTemplate&lt;object&gt;</c></b>。
    /// 泛型版本只在"数据类型是 <c>object</c>"时匹配，而 slot 的
    /// <c>ContentControl.Content</c> 放的是 <c>string</c>（slot key）——
    /// 类型不匹配时 <c>ContentPresenter</c> 会建出来但里面是空的。
    /// 实测表现：<c>Sidebar 0</c>（模板有、子节点有、真正的控件没构建）。
    /// <para>
    /// 传一个恒真的 <c>match</c> 让它对任意数据生效。
    /// </para>
    /// </remarks>
    private static Avalonia.Controls.Templates.IDataTemplate MakeTemplate(Func<Control> build) =>
        new Avalonia.Controls.Templates.FuncDataTemplate(
            match: _ => true,
            build: (_, _) => build());

    /// <summary>
    /// 把布局实测结果打到 stderr。
    /// </summary>
    /// <remarks>
    /// <b>用 dump 不用截图</b>：P2 的经验是截图受裁切与 DPI 影响会误判成布局 bug，
    /// 而 Bounds 非零能确定"真的参与了布局"。
    /// </remarks>
    private void DumpLayout(bool layoutSettled = false)
    {
        var shell = Content as Control;
        Console.Error.WriteLine($"[shell] 窗口 {ClientSize.Width:0} x {ClientSize.Height:0}");

        void Report(string name, Control? c)
        {
            if (c is null) { Console.Error.WriteLine($"[shell] {name,-22} MISSING"); return; }
            var b = c.Bounds;
            Console.Error.WriteLine($"[shell] {name,-22} {b.Width,7:0.0} x {b.Height,-7:0.0} {(b.Width > 0 && b.Height > 0 ? "OK" : "ZERO")}");
        }

        Report("AppShell", shell);

        if (shell is not null)
        {
            var hdr = _conversation.Header;
            Report("ConvHeader", hdr);
            var hb = hdr.GetVisualDescendants().OfType<Avalonia.Controls.Button>().ToArray();
            Console.Error.WriteLine($"[shell] 顶栏按钮 {hb.Length} 个：" +
                string.Join(",", hb.Select(b => $"{b.Bounds.Width:0}x{b.Bounds.Height:0}")));
        }

        // 标题栏：1.0.0 起由 ArcWindow.TitleBar 提供，不再是我们自建的那条。
        // 断言三件事：它存在、左侧内容已注入、窗口按钮由 Arc 按平台决定。
        if (shell is AppShell barHost)
        {
            // macOS 上标题栏整个关掉（照 dsh 的 hiddenInset），此时 TitleBar 为 null——
            // 那不是缺陷，是预期形态，所以这里要区分"该有却没有"与"本来就不该有"。
            var tb = TitleBar;
            if (tb is null)
            {
                Console.Error.WriteLine(
                    $"[shell] 标题栏 (无) IsTitleBarVisible={IsTitleBarVisible} "
                    + $"（macOS 预期：False，交通灯浮在侧栏上）");
            }
            else
            {
                Report("ArcWindow.TitleBar", tb);
                Console.Error.WriteLine(
                    $"[shell] 标题栏 CaptionButtons={tb.CaptionButtons}（Auto=macOS 用系统交通灯）");
            }

            if (tb?.LeftContent is null)
                Console.Error.WriteLine("[shell] 标题栏 LeftContent **(空)**——收起侧栏按钮没注进去");
            else
                Console.Error.WriteLine("[shell] 标题栏 LeftContent 已注入");

            // 自绘按钮只应出现在"我们自己塞的左侧内容"里；
            // 整条标题栏上的窗口按钮由 Arc 管，我们不该再画一套。
            var ownButtons = barHost.TitlebarContent?.GetVisualDescendants()
                .OfType<Avalonia.Controls.Button>().Count() ?? 0;
            // 期望值按平台分：dsh 的「应用/编辑」只在 Windows 有
            // （preload-windows.ts 在非 win32 直接 return）。
            var expected = OperatingSystem.IsWindows() ? 3 : 1;
            Console.Error.WriteLine(
                $"[shell] 标题栏 LeftContent 内按钮 {ownButtons} 个（期望 {expected}：" +
                (OperatingSystem.IsWindows() ? "收起侧栏 + 应用 + 编辑）" : "仅收起侧栏）"));

            var sidebar = _conversation.GetVisualDescendants()
                .OfType<TKCode.Arc.Sidebar>().FirstOrDefault();
            if (sidebar is not null)
            {
                var sbBrush = sidebar.Background as Avalonia.Media.ISolidColorBrush;
                Console.Error.WriteLine(
                    $"[shell] 侧栏实际底色 {sbBrush?.Color.ToString() ?? "(无)"} " +
                    $"期望 {DshTheme.SidebarFill}");
            }
        }

        // dsh 配色是否真的应用：读实际 Background，不看代码写了什么
        var bg = Background as Avalonia.Media.ISolidColorBrush;
        Console.Error.WriteLine(
            $"[shell] 底色 {bg?.Color.ToString() ?? "(无)"} 深色={DshTheme.IsDark} " +
            $"（dsh light={Ui.Core.Theme.DshTokens.Light.DswAliasBgBase} " +
            $"dark={Ui.Core.Theme.DshTokens.Dark.DswAliasBgBase}）");

        // dsh 对照：三栏宽度必须等于求解器结果（不是"看起来差不多"）
        if (shell is AppShell host)
        {
            var lay = host.Layout;
            Console.Error.WriteLine(
                $"[shell] dsh 三栏 sidebar={lay.Sidebar:0} center={lay.Center:0} rightbar={lay.Rightbar:0}" +
                $"（期望 sidebar {Columns.SidebarDefault:0} / 右栏 {(host.IsRightbarShown ? "45%" : "0")}）");
        }
        // 按类型取 FirstOrDefault 会拿到消息流里的 ItemsControl（那是最大的一个），
        // 不是底部条。改成从 AppShell 拿它自己持有的引用。
        if (shell is AppShell appShell)
        {
            Report("Bottom(list)", appShell.BottomBar);
            // **List 的 Bounds 是内容高度，不是视口**。实测踩过：
            // 看到 List=658 就以为布局溢出（因为 658+174+161+40 > 820），
            // 实际视口只有 356，658 是"可滚动的内容总高"。
            // 判断布局是否溢出要看 Scroll 的视口，不是 List 的 Bounds。
            Report("Conversation.List", _conversation.List);
            Report("Conversation.Scroll", _conversation.Scroll);
            Console.Error.WriteLine($"[shell] 消息条目数 {_conversation.Count}");

        // 分组自检：外层整轮块、内层过程组、独立条目各有多少
        var roots = _conversation.Roots;
        var turns = roots.OfType<TurnProcessRoot>().ToArray();
        var looseGroups = roots.OfType<ProcessGroupRoot>().ToArray();
        var allGroups = turns.SelectMany(t => t.Groups).Concat(looseGroups).ToArray();
        Console.Error.WriteLine(
            $"[shell] 分组 根={roots.Count} 整轮块={turns.Length} 组={allGroups.Length} "
            + $"独立={roots.Count - turns.Length - looseGroups.Length}"
            + (allGroups.Length > 0
                ? $" 组大小=[{string.Join(",", allGroups.Select(g => g.Items.Count))}]"
                : ""));

        }

        // 三栏不用 Arc 的 ResizablePanels：dsh 的列宽是"像素 + 求解顺序"，
        // 而 ResizablePanels 用百分比（见 AppShell.cs 三栏处注释）。
        // 所以这里数到 0 是**预期**，这条诊断只用来确认没有半路又换回 Arc。
        var panels = shell?.GetVisualDescendants().OfType<ResizablePanel>().ToArray() ?? [];
        Console.Error.WriteLine(
            $"[shell] ResizablePanel 数量 {panels.Length}" +
            (panels.Length == 0 ? "（预期 0：三栏是 Grid+像素求解）" : "（**意外**：三栏应走 Grid）"));
        foreach (var p in panels)
            Report($"  panel:{p.Id}", p);

        // 统计关键控件的真实实例数——截图可能受合成影响，控件树不会
        var all = shell?.GetVisualDescendants().ToArray() ?? [];
        Console.Error.WriteLine($"[shell] 视觉树节点数 {all.Length}");
        Console.Error.WriteLine($"[shell] ContentControl {all.OfType<ContentControl>().Count()}");
        Console.Error.WriteLine($"[shell] AgentStatus {all.OfType<TKCode.Arc.AgentStatus>().Count()}");

        // Sidebar 光有实例和有尺寸不算数。P3a-3 踩过：Bounds 是 404x780 全对，
        // 但 visualChildren=0——UseArcBlocks() 漏了，ControlTheme 没应用。
        // 所以这里要报**内部渲染**，否则"实例在"会被当成"渲染出来了"。
        foreach (var sidebar in all.OfType<TKCode.Arc.Sidebar>())
        {
            var sbg = sidebar.Background as Avalonia.Media.ISolidColorBrush;
            Console.Error.WriteLine(
                $"[shell] Sidebar.Background={sbg?.Color.ToString() ?? "(null)"} " +
                $"期望={DshTheme.SidebarFill}");
            var kids = sidebar.GetVisualChildren().Count();
            Console.Error.WriteLine(
                $"[shell] Sidebar 内部 {(kids > 0 ? "OK" : "空壳")} visualChildren={kids}");
        }

        // 消息条目同理：条目数对但容器数为 0，说明模板没匹配上（P3a 踩过）。
        Console.Error.WriteLine(
            $"[shell] 消息容器 {_conversation.RenderedContainerCount} / 条目 {_conversation.Count}");

        // 消息反馈（P8b）：反馈条要出现在**可见的**已完成消息上。
        //
        // 不能拿"总 assistant 数 − 流式数"当期望值：消息流是虚拟化的，
        // 视口外的条目不构建控件。第一次这么写得到"期望 2 实际 1"，
        // 差点误判成漏建——实际是第三条（30 行长文本）滚出了视口。
        //
        // 正确口径：可见的 assistant 容器里，非流式几个就该有几个反馈条。
        var visibleAssistant = _conversation.GetVisualDescendants()
            .OfType<Border>()
            .Count(b => b.Child is StackPanel sp && sp.Children.OfType<Markdown>().Any());
        var bars = _conversation.GetVisualDescendants().OfType<FeedbackBar>().Count();
        // "@" 引用项：要确认它们真的装进去了（SetContextItems 之前没有调用者）
        var mentions = _conversation.Composer.Inner.ContextItems.Count;
        Console.Error.WriteLine(
            $"[shell] @ 引用项 {mentions} 个（期望 > 0，来自 fs/list）");

        Console.Error.WriteLine(
            $"[shell] 反馈条 {bars} 个 / 可见 assistant 容器 {visibleAssistant} 个" +
            (bars <= visibleAssistant ? "（不多于可见容器，符合预期）" : "（**多于可见容器，可疑**）"));

        // P8g 中区会话域：这几个元素都是新加的，必须能在 dump 里看到，
        // 否则"接进装配但没验证"——这一类本仓库已经踩过多次。
        var actions = _conversation.GetVisualDescendants().OfType<MessageActions>().ToArray();
        var bottomButton = _conversation.GetVisualDescendants()
            .OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => b.Width == ConversationMetrics.ScrollToBottomSize);
        // 空状态 Hero：判的是**整块是否真的显示**，不是里面某个 TextBlock 的标志。
        //
        // 第一版查 `TextBlock.IsVisible`，得到"13 条消息时 Hero 仍显示"的假警报：
        // 父容器隐藏后，子元素的 IsVisible 仍是 true——`IsVisible` 是**自身标志**，
        // 不等于"实际可见"。要看渲染树上是否真有它，用 IsEffectivelyVisible。
        var heroTitle = _conversation.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(t => t.Text == "探索未至之境");
        var heroVisible = heroTitle?.IsEffectivelyVisible == true;
        var mask = _conversation.GetVisualDescendants()
            .OfType<Border>()
            .Count(b => Math.Abs(b.Height - ConversationMetrics.ComposerMaskHeight) < 0.5);

        // **判据而不是日志**：下面三行带 OK/坏 的标记，是为了让人扫一眼看出
        // 哪个坏了；但真正把它当检查用的前提是"读得懂坏的表现"。
        // 曾经这里全是纯打印，曲线救国地"看过一眼就算验了"。
        //
        // **口径**：动作行只会出现在用户消息上，而虚拟化列表不构建视口外
        // 的条目。所以"0 个"不等于没接上——窄栏下用户消息可能早已滚出视口。
        //
        // 判据改成：**可见的用户气泡**有几个，动作行就该有几个。
        // 气泡的可靠标识是它绑定了 MessageActions 兄弟节点（不是靠 FontSize 猜）。
        var userBubbles = _conversation.GetVisualDescendants()
            .OfType<Border>()
            .Count(b => b.Child is StackPanel sp
                        && sp.Children.OfType<MessageActions>().Any());
        var actionsOk = actions.Length == userBubbles;

        Console.Error.WriteLine(
            $"[shell] 用户消息 气泡 {userBubbles} / 动作行 {actions.Length}" +
            (actions.Length > 0 ? $" 首个：复制态={actions[0].ShowingCopied}" : "") +
            (actionsOk ? " OK" : "（**气泡与动作行数不符 = 复制功能没接上**）"));

        Console.Error.WriteLine(
            $"[shell] 空状态 Hero {(_conversation.Count == 0 ? "应显示" : "应隐藏")}" +
            $" 实际={(heroVisible ? "显示" : "隐藏")}" +
            ((heroVisible == (_conversation.Count == 0)) ? " OK" : "（**与条目数不符**）") +
            $" / 渐变遮罩 {mask} 个" + (mask == 1 ? " OK" : "（**遮罩数量不对**）"));

        Console.Error.WriteLine(
            $"[shell] 回到底部按钮 {(bottomButton is null ? "**缺失**" : $"{bottomButton.Width:0}×{bottomButton.Height:0} OK")}" +
            $" / 可见性={(bottomButton?.IsVisible == true ? "显示" : "隐藏")}");

        // P1：流式状态行与已停止标记。
        var runLine = _conversation.GetVisualDescendants().OfType<RunStatusLine>().FirstOrDefault();
        var stoppedBadges = _conversation.GetVisualDescendants().OfType<TextBlock>()
            .Count(t => t.Text == "已停止" && t.IsEffectivelyVisible);

        Console.Error.WriteLine(
            $"[shell] 运行状态行 {(runLine is null ? "**缺失**" : "存在")}" +
            $" 可见={(runLine?.IsEffectivelyVisible == true ? "是" : "否")}" +
            (string.IsNullOrEmpty(_conversation.RunStatusText) ? "" : $" 文本=\"{_conversation.RunStatusText}\"") +
            $" / 已停止标记 {stoppedBadges} 个");

        // 贴底：内容高于视口时**必须**在底部。
        // 这是 P8g 里唯一有真实失败史的判据——第一版写完运行时
        // 停在距底 572px，界面看起来"滚了一点但没到底"，
        // 而所有静态检查都是绿的。
        //
        // **只在窗口已显示时判**：Opened 里第一次 dump 时布局还没跑完
        // （Extent 已有值但 Offset 必然是 0），那时报"没在底部"是误报。
        // 误报比漏报更伤——它教会人忽略这条输出。
        var dist = _conversation.Scroll.Extent.Height
                   - _conversation.Scroll.Offset.Y
                   - _conversation.Scroll.Viewport.Height;
        var overflow = _conversation.Scroll.Extent.Height > _conversation.Scroll.Viewport.Height;
        var atBottom = !overflow || Math.Abs(dist) <= ConversationMetrics.FollowThreshold;

        Console.Error.WriteLine(
            $"[shell] 贴底状态={(_conversation.IsStickingToBottom ? "跟随中" : "已暂停")}" +
            $"，偏移={_conversation.Scroll.Offset.Y:0.#}/{_conversation.Scroll.Extent.Height:0.#}" +
            $" 视口={_conversation.Scroll.Viewport.Height:0.#}，距底={dist:0.#}" +
            (!layoutSettled
                ? "（布局未完成，不判定）"
                : atBottom ? " OK" : "（**溢出却没在底部**）"));

        // 右栏 dock（P7）：面板展开不够，要看到 tab 数与内容真的建出来了。
        // P3a 踩过"尺寸全对但里面是空的"，右栏同样可能重演。
        //
        // **两种承载方式要分开报**：Dock 模式下根本没有 `TabItem`，
        // 照旧报"tab 0 个（期望 5）"会把人引向错误结论——第一次跑
        // DOUGONG_UI_DOCK=1 就出现了这条假警报。
        if (_rightDock.DockPanes is { } panes)
        {
            var dockRoot = (_rightDock.Content as DockLayout)?.Root?.GetType().Name ?? "(null)";
            Console.Error.WriteLine(
                $"[shell] RightDock Dock 模式：pane {panes.Count} 个，" +
                $"根={dockRoot}，当前={_rightDock.ActiveTab}");
        }
        else
        {
            var tabs = _rightDock.GetVisualDescendants().OfType<TKCode.Arc.TabItem>().ToArray();
            Console.Error.WriteLine(
                $"[shell] RightDock tab {tabs.Length} 个（期望 7），" +
                $"可用 {tabs.Count(t => t.IsEnabled)}，当前={_rightDock.ActiveTab}，" +
                $"内容={(tabs.FirstOrDefault(t => t.IsSelected)?.Content is null ? "**空**" : "有")}");
        }

        // 审批卡片（P6）：卡片在、尺寸非零、按钮数量正确。
        // 审批坏了的表现是"回合静默卡住"，用户完全看不出是卡片没渲染。
        var approvals = _conversation.PendingApprovals.Values.ToArray();
        foreach (var card in approvals)
        {
            Report($"ApprovalCard", card);
            var buttons = card.GetVisualDescendants().OfType<TKCode.Arc.Button>().Count();
            Console.Error.WriteLine(
                $"[shell] 审批卡片 {card.RequestId} 按钮 {buttons} 个" +
                $"（期望 4）过期={card.IsExpired}");
        }
        if (approvals.Length == 0)
            Console.Error.WriteLine("[shell] 审批卡片            (无待决)");

        // 输入区（P6）：光有实例不算数，要确认它有非零尺寸、且锁状态正确。
        // AiComposer 是复合控件，尺寸为 0 时的表现是"输入框完全看不见"，
        // 而那在截图里容易被当成布局留白。
        Report("Composer", _conversation.Composer);
        Console.Error.WriteLine(
            $"[shell] Composer 尺寸 {_conversation.Composer.Inner.Bounds.Width:0} x " +
            $"{_conversation.Composer.Inner.Bounds.Height:0} " +
            $"待决锁={_conversation.Composer.IsApprovalPending}");

        // 工具卡片（P5）：确认 Input 真解析出键值对、Duration 真按规则映射。
        // 光看"卡片在"不够——Input 解析失败和"这个工具本来就没参数"在界面上一样。
        //
        // **0 张不等于坏了**：消息流是虚拟化的，视口外的条目不构建控件。
        // 视口只有 353px 时，排在中间的工具卡本来就看不见。
        // 用 DOUGONG_UI_TOOLFIRST=1 把工具条目前置，才能真正验证构建路径。
        var toolCards = all.OfType<TKCode.Arc.ToolCall>().ToArray();
        var withInput = toolCards.Count(c => c.Item?.Input?.Count > 0);
        var withDuration = toolCards.Count(c => c.Item?.Duration is not null);
        var withSummary = toolCards.Count(c => c.Item?.Summary is { Length: > 0 });
        var dataTools = _conversation.Items.Count(i => i is IpcToolCallItem);
        Console.Error.WriteLine(
            $"[shell] ToolCall {toolCards.Length} 张" +
            $"（有 Input {withInput}、有 Duration {withDuration}、有 Summary {withSummary}）" +
            $" / 数据侧工具条目 {dataTools} 条" +
            (toolCards.Length == 0 && dataTools > 0 ? "（视口外未构建，可加 DOUGONG_UI_TOOLFIRST=1 验证）" : ""));

        // 命令面板：光有实例不算数，要确认命令列表真的装上去了
        // （P3a 踩过的坑：控件在、尺寸对、里面是空的）
        if (_commandPalette is null)
        {
            Console.Error.WriteLine("[shell] CommandPalette        MISSING");
        }
        else
        {
            var count = _commandPalette.ItemsSource?.Count() ?? 0;
            Console.Error.WriteLine(
                $"[shell] CommandPalette        命令 {count} 条 {(count > 0 ? "OK" : "空列表")} " +
                $"shortcut={_commandPalette.IsShortcutEnabled}");
        }

        Console.Error.WriteLine("[shell] DUMP-END");
    }
}
