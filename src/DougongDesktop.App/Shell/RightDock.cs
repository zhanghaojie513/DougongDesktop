using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
// **必须起别名**：Arc 与 Avalonia 都有 Button。llms.txt 明确要求
// "Always write the arc: prefix. Otherwise names shared with Avalonia
// such as Button resolve to Avalonia's own controls."
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 右栏 dock：文件 / 改动 / 计划 / 轨迹 / 上下文 / 终端 / 浏览器。
/// </summary>
/// <remarks>
/// 对齐 dsh 桌面端右侧工作面板：
/// <list type="bullet">
/// <item>顶部 52px 顶栏（与左栏 topStrip 及中区会话顶栏等高，右侧留出 48px 避让窗口右上角固定锚定的 PanelRight 折叠钮）；</item>
/// <item>顶栏内横向可滚图标+文字+实时计数徽章标签条，全部由 <see cref="TabRegistry"/> 驱动，支持插件扩展与优先级覆写；</item>
/// <item>支持实时切换平铺标签模式与 <see cref="DockLayout"/> 分栏停靠模式，并提供文件实时筛选、快速 @ 引用、系统访达/终端直达。</item>
/// </list>
/// </remarks>
public sealed class RightDock : UserControl, IDisposable
{
    private readonly RightDockTabRegistry _tabRegistry = new();
    private readonly RightDockSurfaceStore _surfaces = new();
    private readonly Dictionary<string, IDisposable> _pluginTabHandles = new(StringComparer.Ordinal);
    private System.Collections.ObjectModel.ObservableCollection<SlotOccupant>? _boundPluginSlot;
    private string? _currentSessionKey;

    private readonly bool _envDockMode;
    private bool _splitDockMode;
    private bool _showingStartLauncher;
    private bool _isMaximized;
    private readonly List<string> _openTabs = [];
    private readonly StackPanel _tabStripPanel = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 2,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Dictionary<string, TabPill> _tabPills = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Control> _tabContentCache = new(StringComparer.Ordinal);
    private readonly ContentControl _bodyHost = new();
    private Border? _headerBar;
    private Control? _startHeaderChip;
    private Control? _tabsScrollContainer;
    private ArcButton? _splitToggleBtn;
    private LucideIcon? _splitToggleIcon;
    private ArcButton? _maximizeToggleBtn;
    private LucideIcon? _maximizeToggleIcon;

    private string _fileFilterQuery = string.Empty;
    private TextBox? _fileFilterBox;
    private TextBlock? _fileCountLabel;
    private ArcButton? _fileFilterClearBtn;
    private ContentControl? _fileListHost;
    private string? _preferredShellPath;

    /// <summary>当前记住的终端 Shell 路径（对齐 DSH ui-sidebar-terminal/TerminalGuide.tsx）。</summary>
    public string? PreferredShellPath => _preferredShellPath;

    /// <summary>右栏 tab 类型注册表（P8e E5）：内置与插件共用。</summary>
    public RightDockTabRegistry TabRegistry => _tabRegistry;

    /// <summary>每会话独立的停靠面状态（P8e E5）。</summary>
    public RightDockSurfaceStore Surfaces => _surfaces;

    /// <summary>当前是否处于分栏停靠（DockLayout）模式。</summary>
    public bool IsSplitDockMode => _splitDockMode;

    /// <summary>当前是否正在展示 DSH「开始」启动器页面。</summary>
    public bool IsShowingStartLauncher => _showingStartLauncher;

    /// <summary>用户点击右栏顶栏「最大化 / 恢复」按钮时触发。</summary>
    public event Action? MaximizeToggleRequested;

    /// <summary>各 tab 的 key。</summary>
    public static class Keys
    {
        public const string Files = "files";
        public const string Changes = "changes";
        public const string Plan = "plan";
        public const string Trajectory = "trajectory";
        public const string Context = "context";
        public const string Terminal = "terminal";
        public const string Browser = "browser";
    }

    /// <summary>当前选中的 tab。</summary>
    public string ActiveTab { get; private set; } = Keys.Files;

    /// <summary>用户切换 tab。</summary>
    public event Action<string>? TabChanged;

    /// <summary>用户点开了某个文件。</summary>
    public event Action<string>? FileSelected;

    /// <summary>用户点了某个目录，要进入它。</summary>
    public event Action<string>? DirectoryRequested;

    /// <summary>用户点了面包屑或上一级按钮，要回到祖先目录。空串表示工作区根。</summary>
    public event Action<string>? DirectoryUpRequested;

    /// <summary>用户点击刷新当前目录（参数为当前相对路径）。</summary>
    public event Action<string>? RefreshDirectoryRequested;

    /// <summary>用户点击在系统文件管理器（访达 / 资源管理器）中显示当前目录。</summary>
    public event Action<string>? RevealDirectoryInOsRequested;

    /// <summary>用户点击在当前目录打开内置终端。</summary>
    public event Action<string>? OpenTerminalInDirectoryRequested;

    /// <summary>用户点击文件行上的 @ 按钮，将相对路径引用到输入框。</summary>
    public event Action<string>? MentionFileRequested;

    /// <summary>当前文件 tab 正在显示哪个目录（相对工作区的路径，根为 <c>""</c>）。</summary>
    public string CurrentDirectory { get; private set; } = string.Empty;

    public RightDock()
    {
        RegisterBuiltInTabs();
        _tabRegistry.Changed += SyncTabsFromRegistry;

        // 两种启动形态：
        //  - `DOUGONG_UI_DOCK=1` 时直接以 Arc DockLayout 为根（保留既有自检与分裂树契约）；
        //  - 默认桌面形态：52px DSH 对齐顶栏（图标标签 + 计数徽章 + 分栏切换 + 快捷菜单）+ 内容宿主。
        _envDockMode = Environment.GetEnvironmentVariable("DOUGONG_UI_DOCK") is "1";
        if (_envDockMode)
        {
            _splitDockMode = true;
            BuildDock();
            Content = _dock;
        }
        else
        {
            PopulateTabStripFromRegistry();
            Content = BuildShellLayout();
        }

        ShowTab(Keys.Files);
    }

    /// <summary>向右栏 tab 注册表注册一个自定义或覆写面板；释放返回句柄即可卸载。</summary>
    public IDisposable RegisterTab(RightDockTabDescriptor descriptor) => _tabRegistry.Register(descriptor);

    private ContextMenuRegistry? _contextMenus;

    /// <summary>绑定右键菜单扩展注册表（P8e E8），供文件树行动态挂载右键菜单。</summary>
    public void BindContextMenus(ContextMenuRegistry registry)
    {
        _contextMenus = registry ?? throw new ArgumentNullException(nameof(registry));
        if (_latestDirectory is not null)
            SetTabContent(Keys.Files, BuildFilesTab(_latestDirectory));
    }

    /// <summary>
    /// 将 <see cref="ReservedSlots.RightDockTabs"/> 插件槽位桥接到 <see cref="TabRegistry"/>，
    /// 使第三方 UI 插件无需修改 RightDock 源码即可贡献右栏 tab。
    /// </summary>
    public void BindPluginSlot(SlotRegistry slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        UnbindPluginSlot();

        var list = slots.GetList(ReservedSlots.RightDockTabs);
        _boundPluginSlot = list;
        list.CollectionChanged += OnPluginSlotChanged;
        SyncPluginOccupants(list);
    }

    /// <summary>
    /// 切换会话停靠面（P8e E5）：记住旧会话停靠的 tab，并恢复新会话上次打开的 tab。
    /// </summary>
    public void SwitchSessionSurface(string? sessionId)
    {
        _surfaces.SaveActiveTab(_currentSessionKey, ActiveTab);
        _currentSessionKey = sessionId;

        var target = _surfaces.GetActiveTab(sessionId, fallback: Keys.Files);
        var resolved = _tabRegistry.Resolve(target);
        if (resolved is not { IsEnabled: true })
            target = Keys.Files;

        SelectTab(target);
    }

    /// <summary>切换到 DSH 桌面端风格的「🧭 开始」启动器页面（空工作台入口）。</summary>
    public void ShowStartLauncher(bool clearOpenTabs = false)
    {
        if (_envDockMode) return;
        if (_splitDockMode)
            ToggleSplitDockMode();
        if (clearOpenTabs)
            _openTabs.Clear();

        _showingStartLauncher = true;
        _bodyHost.Content = BuildStartLauncher();
        SyncHeaderMode();
    }

    /// <summary>关闭已打开的工具标签页；关闭最后一个标签后自动回到「🧭 开始」启动器。</summary>
    public void CloseTab(string key)
    {
        if (_envDockMode) return;
        var idx = _openTabs.IndexOf(key);
        if (idx >= 0) _openTabs.RemoveAt(idx);

        if (_openTabs.Count == 0)
        {
            ShowStartLauncher();
            return;
        }

        if (ActiveTab == key)
        {
            var next = _openTabs[Math.Clamp(idx - 1, 0, _openTabs.Count - 1)];
            SelectTab(next);
        }
        else
        {
            PopulateTabStripFromRegistry();
        }
    }

    /// <summary>同步顶栏「最大化 / 恢复」图标状态。</summary>
    public void SetMaximized(bool maximized)
    {
        _isMaximized = maximized;
        if (_maximizeToggleBtn is null || _maximizeToggleIcon is null) return;
        _maximizeToggleIcon.Kind = maximized ? LucideIconKind.Minimize : LucideIconKind.Maximize;
        var tip = maximized ? "恢复右栏宽度" : "最大化右栏";
        ToolTip.SetTip(_maximizeToggleBtn, tip);
        AutomationProperties.SetName(_maximizeToggleBtn, tip);
    }

    /// <summary>在默认平铺标签模式与 Arc <see cref="DockLayout"/> 分栏停靠模式之间实时切换。</summary>
    public void ToggleSplitDockMode()
    {
        if (_envDockMode) return;

        _splitDockMode = !_splitDockMode;
        if (_splitDockMode)
        {
            _showingStartLauncher = false;
            // 先从单栏宿主卸载共享子面板（如轨迹/上下文/终端/浏览器/预览），避免 DockPane 重复挂载抛异常
            _bodyHost.Content = null;

            if (_dock is null)
                BuildDock();
            else
                PopulateDockFromRegistry();

            // 确保当前活动面板的内容在分栏视图中立即可见
            if (_dockPanes.TryGetValue(ActiveTab, out var activePane) && activePane.Content is null)
            {
                activePane.Content = ActiveTab == Keys.Files && _showingPreview
                    ? GetOrUpdateFilePreviewHost()
                    : BuildBody(ActiveTab);
            }

            _bodyHost.Content = _dock;
        }
        else
        {
            // 从分栏切回单页模式时，先清掉 _bodyHost 与 DockPane 对共享控件的引用避免视觉树重复挂载
            _bodyHost.Content = null;
            foreach (var pane in _dockPanes.Values)
                pane.Content = null;

            if (_openTabs.Count == 0)
            {
                _showingStartLauncher = true;
                _bodyHost.Content = BuildStartLauncher();
            }
            else
            {
                _bodyHost.Content = ActiveTab == Keys.Files && _showingPreview
                    ? GetOrUpdateFilePreviewHost()
                    : BuildBody(ActiveTab);
            }
        }

        SyncHeaderMode();
        UpdateSplitToggleVisual();
    }

    /// <summary>设置文件 tab 的实时过滤关键字（本地过滤当前目录条目，保持输入框焦点不丢失）。</summary>
    public void SetFileFilter(string? query)
    {
        var normalized = query?.Trim() ?? string.Empty;
        if (string.Equals(_fileFilterQuery, normalized, StringComparison.Ordinal))
            return;
        _fileFilterQuery = normalized;
        if (_fileFilterBox is not null && !string.Equals(_fileFilterBox.Text, normalized, StringComparison.Ordinal))
            _fileFilterBox.Text = normalized;
        RefreshFileListInPlace();
    }

    private void RefreshFileListInPlace()
    {
        if (_showingPreview || _latestDirectory is null) return;
        if (_fileListHost is not null)
        {
            var (content, total, visible) = BuildFileListContent(_latestDirectory);
            _fileListHost.Content = content;
            if (_fileCountLabel is not null)
                _fileCountLabel.Text = FormatEntryCount(total, visible);
            if (_fileFilterClearBtn is not null)
                _fileFilterClearBtn.IsVisible = !string.IsNullOrEmpty(_fileFilterQuery);
        }
        else
        {
            SetTabContent(Keys.Files, BuildFilesTab(_latestDirectory));
        }
    }

    private static string FormatEntryCount(int total, int visible) =>
        visible != total ? $"{visible}/{total} 项" : $"{total} 项";

    private Control BuildShellLayout()
    {
        var header = BuildHeaderBar();
        Grid.SetRow(header, 0);
        Grid.SetRow(_bodyHost, 1);

        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Children = { header, _bodyHost },
        };
        DshTheme.Bind(grid, Panel.BackgroundProperty, () => DshTheme.PageBackground);
        return grid;
    }

    private Control BuildHeaderBar()
    {
        // 1) 「🧭 开始」标题（展示启动器页面时显示，1:1 对齐 dsh 桌面端右栏顶栏）
        var startTitle = new TextBlock
        {
            Text = "开始",
            FontSize = 13,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(startTitle, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var startHeaderChip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            IsVisible = _showingStartLauncher,
            Children = { BuildCompassIcon(15, DshTheme.LabelSecondary), startTitle },
        };
        _startHeaderChip = startHeaderChip;

        // 2) 已打开的工具标签条（打开文件/上下文/终端/浏览器等之后展示，每张标签带关闭钮，末尾带 + 返回开始）
        var tabScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = _tabStripPanel,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = !_showingStartLauncher,
        };
        _tabsScrollContainer = tabScroll;

        var leftHost = new Panel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { startHeaderChip, tabScroll },
        };

        // 3) 右侧 2 颗工具按钮（紧挨 AppShell 锚定在最右的 PanelRight 折叠钮，组成与 dsh 完全一致的 [分栏] [最大化] [收起右栏] 三连图标）
        var splitIcon = new LucideIcon { Kind = LucideIconKind.Columns2, Size = 15 };
        DshTheme.Bind(splitIcon, LucideIcon.ForegroundProperty, () =>
            _splitDockMode ? DshTheme.Accent : DshTheme.LabelSecondary);
        _splitToggleIcon = splitIcon;

        var splitBtn = MakeHeaderIconButton(splitIcon, "切换分栏停靠视图", ToggleSplitDockMode);
        AutomationProperties.SetAutomationId(splitBtn, "RightDockSplitToggleButton");
        _splitToggleBtn = splitBtn;

        var maxIcon = new LucideIcon { Kind = LucideIconKind.Maximize, Size = 14 };
        DshTheme.Bind(maxIcon, LucideIcon.ForegroundProperty, () =>
            _isMaximized ? DshTheme.Accent : DshTheme.LabelSecondary);
        _maximizeToggleIcon = maxIcon;

        var maxBtn = MakeHeaderIconButton(maxIcon, "最大化右栏", () => MaximizeToggleRequested?.Invoke());
        AutomationProperties.SetAutomationId(maxBtn, "RightDockMaximizeButton");
        _maximizeToggleBtn = maxBtn;

        var rightTools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            Children = { splitBtn, maxBtn },
        };

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(leftHost, 0);
        Grid.SetColumn(rightTools, 1);
        row.Children.Add(leftHost);
        row.Children.Add(rightTools);

        // 与左栏 52px topStrip、中栏 52px 会话顶栏严格对齐；
        // 右侧预留 44px 给 AppShell 窗口右上角固定锚定的 PanelRight 折叠/展开按钮，三连图标间距严格一致。
        var header = new Border
        {
            Height = Columns.MacTopStripHeight,
            Padding = new Thickness(12, 0, 44, 0),
            BorderThickness = _showingStartLauncher ? default : new Thickness(0, 0, 0, 0.5),
            Background = Brushes.Transparent,
            Child = row,
        };
        DshTheme.Bind(header, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        _headerBar = header;

        if (OperatingSystem.IsMacOS())
        {
            header.PointerPressed += (_, e) =>
            {
                if (e.Source is Control c && c.FindAncestorOfType<Avalonia.Controls.Button>() is not null)
                    return;
                if (e.GetCurrentPoint(header).Properties.IsLeftButtonPressed)
                    (VisualRoot as Window)?.BeginMoveDrag(e);
            };
        }

        UpdateSplitToggleVisual();
        return header;
    }

    private void SyncHeaderMode()
    {
        if (_startHeaderChip is not null)
            _startHeaderChip.IsVisible = _showingStartLauncher && !_splitDockMode;
        if (_tabsScrollContainer is not null)
            _tabsScrollContainer.IsVisible = !_showingStartLauncher || _splitDockMode;
        if (_headerBar is not null)
            _headerBar.BorderThickness = _showingStartLauncher && !_splitDockMode
                ? default
                : new Thickness(0, 0, 0, 0.5);
    }

    /// <summary>构建与 DSH 桌面端 1:1 对齐的「🧭 开始」右栏启动器页面（尺寸与交互对齐 ui-sidebar-right/GuideBody.module.css 与 ui-sidebar-terminal/TerminalGuide.tsx）。</summary>
    private Control BuildStartLauncher()
    {
        var isMac = OperatingSystem.IsMacOS();

        // 对齐 GuideBody.module.css:35-39：56px 罗盘水印，距首张卡片 30px（16px margin + 14px StackPanel gap）
        var emblem = BuildCompassIcon(56, DshTheme.LabelTertiary);
        emblem.Opacity = 0.32;
        emblem.HorizontalAlignment = HorizontalAlignment.Center;
        emblem.Margin = new Thickness(0, 0, 0, 16);

        var filesCard = BuildLauncherCard(
            iconKind: LucideIconKind.Folder,
            iconColor: () => DshTheme.WarningText,
            title: "工作区文件",
            subtitle: "浏览会话工作区的文件",
            shortcut: isMac ? "⌘ P" : "Ctrl+P",
            onChevronClick: null,
            onClick: _ =>
            {
                SelectTab(Keys.Files);
                RefreshDirectoryRequested?.Invoke(CurrentDirectory);
            });

        var contextCard = BuildLauncherCard(
            iconKind: LucideIconKind.Layers,
            iconColor: () => DshTheme.Danger,
            title: "上下文",
            subtitle: "查看上下文的构成、统计、演变。",
            shortcut: null,
            onChevronClick: null,
            onClick: _ => SelectTab(Keys.Context));

        var trajectoryCard = BuildLauncherCard(
            iconKind: LucideIconKind.Sparkles,
            iconColor: () => DshTheme.Accent,
            title: "轨迹",
            subtitle: "查看思考、工具调用与子智能体协作时间线。",
            shortcut: null,
            onChevronClick: null,
            onClick: _ => SelectTab(Keys.Trajectory));

        // 对齐 DSH TerminalGuide.tsx:55-82：点卡片正文按当前记住的 Shell 启动终端，点标题旁「⌄」弹出真实可用 Shell 下拉菜单
        var terminalCard = BuildLauncherCard(
            iconKind: LucideIconKind.Terminal,
            iconColor: () => DshTheme.Accent,
            title: "新建终端",
            subtitle: "在会话工作区运行命令",
            shortcut: isMac ? "^ `" : "Ctrl+`",
            onChevronClick: ShowTerminalShellMenu,
            onClick: _ => OpenTerminalAtCurrentDirectory(_preferredShellPath));

        var browserCard = BuildLauncherCard(
            iconKind: LucideIconKind.Globe,
            iconColor: () => DshTheme.Accent,
            title: "浏览器",
            subtitle: "浏览网页",
            shortcut: isMac ? "⌘ T" : "Ctrl+T",
            onChevronClick: null,
            onClick: _ => SelectTab(Keys.Browser));

        var moreCard = BuildLauncherCard(
            iconKind: LucideIconKind.LayoutGrid,
            iconColor: () => DshTheme.LabelSecondary,
            title: "更多工具",
            subtitle: null,
            shortcut: null,
            onChevronClick: null,
            onClick: ShowMoreToolsMenu);

        // 对齐 GuideBody.module.css:14, 51：14px 卡片间距，380px 统一宽列
        var cards = new StackPanel
        {
            Spacing = 14,
            MaxWidth = 380,
            MinWidth = 240,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children =
            {
                emblem,
                filesCard,
                contextCard,
                trajectoryCard,
                terminalCard,
                browserCard,
                moreCard,
            },
        };

        var centered = new Grid
        {
            Margin = new Thickness(24, 14),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { cards },
        };

        return new ScrollArea
        {
            Content = centered,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
    }

    private Control BuildLauncherCard(
        LucideIconKind iconKind,
        Func<Color> iconColor,
        string title,
        string? subtitle,
        string? shortcut,
        Action<Control>? onChevronClick,
        Action<Control> onClick)
    {
        var hasDesc = !string.IsNullOrWhiteSpace(subtitle);
        var icon = new LucideIcon
        {
            Kind = iconKind,
            Size = hasDesc ? 22 : 20,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
        };
        DshTheme.Bind(icon, LucideIcon.ForegroundProperty, iconColor);

        // 对齐 GuideBody.module.css:73-81：固定 26×26 图标槽，确保所有卡片文字左缘严格对齐
        var iconBox = new Border
        {
            Width = 26,
            Height = 26,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Child = icon,
        };

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        DshTheme.Bind(titleText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        Control titleHeader = titleText;
        if (onChevronClick is not null)
        {
            var chevron = new LucideIcon
            {
                Kind = LucideIconKind.ChevronDown,
                Size = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(chevron, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);
            var chevronBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Content = chevron,
                Width = 22,
                Height = 22,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(5),
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(chevronBtn, "RightDockTerminalShellMenuButton");
            AutomationProperties.SetName(chevronBtn, "选择终端 Shell");
            ToolTip.SetTip(chevronBtn, "选择启动终端的 Shell");
            chevronBtn.Click += (_, e) =>
            {
                e.Handled = true;
                onChevronClick(chevronBtn);
            };
            titleHeader = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { titleText, chevronBtn },
            };
        }

        var textStack = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { titleHeader },
        };

        if (hasDesc)
        {
            var subText = new TextBlock
            {
                Text = subtitle,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false,
            };
            DshTheme.Bind(subText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            textStack.Children.Add(subText);
        }

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(iconBox, 0);
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(iconBox);
        grid.Children.Add(textStack);

        if (!string.IsNullOrWhiteSpace(shortcut))
        {
            var kbd = new TextBlock
            {
                Text = shortcut,
                FontSize = 12,
                FontFamily = DshTheme.MonoFont,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            DshTheme.Bind(kbd, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            Grid.SetColumn(kbd, 2);
            grid.Children.Add(kbd);
        }

        // Background 为 null 时空白区透传命中给底层 button，而标题旁 chevronBtn 仍可独立点击（对齐 DSH TerminalGuide.tsx）
        var contentPadding = new Border
        {
            Padding = new Thickness(20, 14),
            Background = null,
            Child = grid,
        };

        var button = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(14),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent,
        };
        AutomationProperties.SetName(button, title);

        // Border 在外层直接 Stretch，避免 ArcButton 内部水平 StackPanel 把卡片宽度收缩成文字宽度；
        // button 在底层铺满整卡，contentPadding 叠在上方仅让 chevronBtn 拦截点击，其余区域透传给 button
        var frame = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(0.5),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = hasDesc ? 64 : 56,
            ClipToBounds = true,
            Tag = "RightDockLauncherCard",
            Child = new Panel
            {
                Children = { button, contentPadding },
            },
        };
        DshTheme.Bind(frame, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(frame, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        frame.PointerEntered += (_, _) => frame.Background = DshTheme.Brush(DshTheme.Layer2);
        frame.PointerExited += (_, _) => frame.Background = DshTheme.Brush(DshTheme.PageBackground);
        button.Click += (_, _) => onClick(frame);
        return frame;
    }

    /// <summary>发现本机可用的交互式 Shell 列表（对齐 DSH ui-sidebar-terminal/TerminalGuide.tsx）。</summary>
    public static IReadOnlyList<(string Name, string Path)> DiscoverAvailableShells()
    {
        var found = new List<(string Name, string Path)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string name, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var trimmed = path.Trim();
            if (!seen.Add(trimmed)) return;
            if (File.Exists(trimmed))
                found.Add((name, trimmed));
        }

        if (OperatingSystem.IsWindows())
        {
            var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            TryAdd("PowerShell", Path.Combine(sys, "WindowsPowerShell", "v1.0", "powershell.exe"));
            TryAdd("命令提示符 (cmd)", Path.Combine(sys, "cmd.exe"));
        }
        else
        {
            var envShell = Environment.GetEnvironmentVariable("SHELL");
            if (!string.IsNullOrWhiteSpace(envShell))
                TryAdd($"{Path.GetFileName(envShell)}（默认）", envShell);

            TryAdd("zsh", "/bin/zsh");
            TryAdd("bash", "/bin/bash");
            TryAdd("fish", "/opt/homebrew/bin/fish");
            TryAdd("fish", "/usr/local/bin/fish");
            TryAdd("fish", "/usr/bin/fish");
            TryAdd("sh", "/bin/sh");
        }

        return found;
    }

    private void ShowTerminalShellMenu(Control anchor)
    {
        var menu = new MenuFlyout();
        var shells = DiscoverAvailableShells();
        var activeShell = _preferredShellPath ?? Environment.GetEnvironmentVariable("SHELL");

        if (shells.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "未检测到可用 Shell", IsEnabled = false });
        }
        else
        {
            foreach (var (name, path) in shells)
            {
                var capturedPath = path;
                var item = new MenuItem
                {
                    Header = $"{name}  ({path})",
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = string.Equals(activeShell, path, StringComparison.OrdinalIgnoreCase),
                };
                item.Click += (_, _) =>
                {
                    _preferredShellPath = capturedPath;
                    OpenTerminalAtCurrentDirectory(capturedPath);
                };
                menu.Items.Add(item);
            }
        }

        menu.ShowAt(anchor);
    }

    private void ShowMoreToolsMenu(Control anchor)
    {
        var menu = new MenuFlyout();

        void AddToolItem(string key, string label)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => SelectTab(key);
            menu.Items.Add(item);
        }

        AddToolItem(Keys.Changes, "改动 — 查看本回合文件差异");
        AddToolItem(Keys.Plan, "计划 — 查看多步骤执行计划");
        AddToolItem(Keys.Trajectory, "轨迹 — 查看推理与工具时间线");

        // 动态补充第三方插件通过 rightdock.tabs 注册的工具面板
        var builtInKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            Keys.Files, Keys.Changes, Keys.Plan, Keys.Trajectory, Keys.Context, Keys.Terminal, Keys.Browser,
        };
        var pluginTabs = _tabRegistry.ResolveAll().Where(t => !builtInKeys.Contains(t.Key) && t.IsEnabled).ToArray();
        if (pluginTabs.Length > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var p in pluginTabs)
                AddToolItem(p.Key, p.Title);
        }

        menu.Items.Add(new Separator());
        var revealItem = new MenuItem
        {
            Header = OperatingSystem.IsMacOS() ? "在访达中显示工作区" : "在文件管理器中显示工作区",
        };
        revealItem.Click += (_, _) => RevealDirectoryInOsRequested?.Invoke(CurrentDirectory);
        menu.Items.Add(revealItem);

        menu.ShowAt(anchor);
    }

    /// <summary>绘制与 DSH「开始」一致的矢量指南针图标（纯几何 Path，零硬编码色值）。</summary>
    private static Control BuildCompassIcon(double size, Color color)
    {
        var icon = new PathIcon
        {
            Width = size,
            Height = size,
            Data = Geometry.Parse(
                "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm0 1.8a8.2 8.2 0 1 1 0 16.4 8.2 8.2 0 0 1 0-16.4zm3.9 4.3-5.2 2.4-2.6 5.4 5.2-2.4 2.6-5.4zm-3.9 3a1 1 0 1 1 0 2 1 1 0 0 1 0-2z"),
            Foreground = DshTheme.Brush(color),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        DshTheme.Bind(icon, PathIcon.ForegroundProperty, () =>
            size >= 32 ? DshTheme.LabelTertiary : DshTheme.LabelSecondary);
        return icon;
    }

    private void UpdateSplitToggleVisual()
    {
        if (_splitToggleBtn is null) return;
        var tip = _splitDockMode ? "返回单栏标签视图" : "切换分栏停靠视图";
        ToolTip.SetTip(_splitToggleBtn, tip);
        AutomationProperties.SetName(_splitToggleBtn, tip);
        _splitToggleBtn.Variant = _splitDockMode ? ButtonVariant.Secondary : ButtonVariant.Ghost;
        if (_splitToggleIcon is not null)
        {
            _splitToggleIcon.Foreground = DshTheme.Brush(
                _splitDockMode ? DshTheme.Accent : DshTheme.LabelSecondary);
        }
    }

    private void OpenTerminalAtCurrentDirectory() => OpenTerminalAtCurrentDirectory(_preferredShellPath);

    private void OpenTerminalAtCurrentDirectory(string? shellPath)
    {
        SelectTab(Keys.Terminal);
        if (!string.IsNullOrWhiteSpace(shellPath) && _terminal is not null)
        {
            _terminal.StartShell(
                WorkingDirectory,
                new Services.PtyStartOptions(WorkingDirectory: WorkingDirectory, Shell: shellPath));
        }
        OpenTerminalInDirectoryRequested?.Invoke(CurrentDirectory);
    }

    private static ArcButton MakeHeaderIconButton(Control icon, string tooltip, Action? onClick)
    {
        var btn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = icon,
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(btn, tooltip);
        AutomationProperties.SetName(btn, tooltip);
        if (onClick is not null)
            btn.Click += (_, _) => onClick();
        return btn;
    }

    private static ArcButton MakeCompactToolButton(LucideIconKind kind, string tooltip, Action onClick, bool isEnabled = true)
    {
        var icon = new LucideIcon { Kind = kind, Size = 13 };
        DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
        var btn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = icon,
            Width = 24,
            Height = 24,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            IsEnabled = isEnabled,
        };
        ToolTip.SetTip(btn, tooltip);
        AutomationProperties.SetName(btn, tooltip);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void RegisterBuiltInTabs()
    {
        // 内置 7 个 tab 全部走 TabRegistry（Priority=100、Origin=BuiltIn），
        // 第三方插件可用更小 Priority 覆写或用新 key 扩展，不再写死两份重复数组。
        _tabRegistry.Register(new RightDockTabDescriptor(Keys.Files, "文件", () => BuildFilesTab(), Order: 10, Priority: 100, IsEnabled: true, Placement: RightDockTabPlacement.Tool, Origin: SlotOccupantOrigin.BuiltIn));
        _tabRegistry.Register(new RightDockTabDescriptor(Keys.Changes, "改动", () => BuildChangesTab(), Order: 20, Priority: 100, IsEnabled: true, Placement: RightDockTabPlacement.Tool, Origin: SlotOccupantOrigin.BuiltIn));
        _tabRegistry.Register(new RightDockTabDescriptor(Keys.Plan, "计划", () => BuildPlanTab(), Order: 30, Priority: 100, IsEnabled: true, Placement: RightDockTabPlacement.Tool, Origin: SlotOccupantOrigin.BuiltIn));
        _tabRegistry.Register(new RightDockTabDescriptor(Keys.Trajectory, "轨迹", () => BuildTrajectoryTab(), Order: 40, Priority: 100, IsEnabled: true, Placement: RightDockTabPlacement.Tool, Origin: SlotOccupantOrigin.BuiltIn));
        _tabRegistry.Register(new RightDockTabDescriptor(Keys.Context, "上下文", () => BuildContextTab(), Order: 50, Priority: 100, IsEnabled: true, Placement: RightDockTabPlacement.Tool, Origin: SlotOccupantOrigin.BuiltIn));
        _tabRegistry.Register(new RightDockTabDescriptor(Keys.Terminal, "终端", () => BuildTerminalTab(), Order: 60, Priority: 100, IsEnabled: true, Placement: RightDockTabPlacement.Document, Origin: SlotOccupantOrigin.BuiltIn));
        _tabRegistry.Register(new RightDockTabDescriptor(Keys.Browser, "浏览器", () => BuildBrowserTab(), Order: 70, Priority: 100, IsEnabled: true, Placement: RightDockTabPlacement.Document, Origin: SlotOccupantOrigin.BuiltIn));
    }

    /// <summary>Dock 模式下的布局（仅 <c>DOUGONG_UI_DOCK=1</c> 或手动切换分栏模式时非空）。</summary>
    private DockLayout? _dock;

    /// <summary>Dock 模式下的 pane（诊断用）。</summary>
    public IReadOnlyDictionary<string, DockPane>? DockPanes => _dockPanes;

    private readonly Dictionary<string, DockPane> _dockPanes = new(StringComparer.Ordinal);

    /// <summary>
    /// 用 Arc 的 <see cref="DockLayout"/> 承载由 <see cref="TabRegistry"/> 解析出的全部 tab（P8e E4/E5）。
    /// </summary>
    private void BuildDock()
    {
        _dock = new DockLayout();
        PopulateDockFromRegistry();
    }

    private void PopulateDockFromRegistry()
    {
        if (_dock is null) return;

        var tools = new List<object>();
        var docs = new List<object>();
        var nextKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var tab in _tabRegistry.ResolveAll())
        {
            nextKeys.Add(tab.Key);
            if (!_dockPanes.TryGetValue(tab.Key, out var pane))
            {
                pane = new DockPane
                {
                    Id = tab.Key,
                    Title = tab.Title,
                    IsEnabled = tab.IsEnabled,
                    CanClose = false,
                    CanFloat = true,
                };
                // 预置非惰性外部进程面板的内容，避免在 Dock 模式点开其他标签页看到空白
                if (tab.Key is not (Keys.Terminal or Keys.Browser))
                    pane.Content = BuildBody(tab.Key);
                _dockPanes[tab.Key] = pane;
            }
            else
            {
                pane.Title = tab.Title;
                pane.IsEnabled = tab.IsEnabled;
            }

            (tab.Placement == RightDockTabPlacement.Document ? docs : tools).Add(pane);
        }

        foreach (var stale in _dockPanes.Keys.Where(k => !nextKeys.Contains(k)).ToArray())
            _dockPanes.Remove(stale);

        _dock.ToolsSource = tools;
        _dock.DocumentsSource = docs;
    }

    private sealed class TabPill
    {
        public required ArcButton Button { get; init; }
        public required LucideIcon Icon { get; init; }
        public required TextBlock Label { get; init; }
        public required Border BadgeBorder { get; init; }
        public required TextBlock BadgeText { get; init; }
    }

    private static LucideIconKind IconForTab(string key) => key switch
    {
        Keys.Files => LucideIconKind.Folder,
        Keys.Changes => LucideIconKind.FileDiff,
        Keys.Plan => LucideIconKind.ListChecks,
        Keys.Trajectory => LucideIconKind.Sparkles,
        Keys.Context => LucideIconKind.Layers,
        Keys.Terminal => LucideIconKind.Terminal,
        Keys.Browser => LucideIconKind.Globe,
        _ => LucideIconKind.Blocks,
    };

    private void PopulateTabStripFromRegistry()
    {
        var descriptors = _tabRegistry.ResolveAll();
        var descriptorMap = descriptors.ToDictionary(t => t.Key, StringComparer.Ordinal);
        var nextKeys = new HashSet<string>(descriptorMap.Keys, StringComparer.Ordinal);

        // 清理已卸载的插件标签
        _openTabs.RemoveAll(k => !nextKeys.Contains(k));
        foreach (var stale in _tabPills.Keys.Where(k => !nextKeys.Contains(k)).ToArray())
        {
            _tabPills.Remove(stale);
            _tabContentCache.Remove(stale);
        }

        _tabStripPanel.Children.Clear();

        // 只展示已打开的工具标签（按打开顺序），每个标签附带 × 关闭按钮，末尾附带 + 返回「🧭 开始」启动器
        foreach (var key in _openTabs)
        {
            if (!descriptorMap.TryGetValue(key, out var tab)) continue;
            if (!_tabPills.TryGetValue(tab.Key, out var pill))
            {
                var capturedKey = tab.Key;
                var icon = new LucideIcon { Kind = IconForTab(tab.Key), Size = 13 };
                var label = new TextBlock
                {
                    Text = tab.Title,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var badgeText = new TextBlock
                {
                    FontSize = 10,
                    FontWeight = FontWeight.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(badgeText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
                var badgeBorder = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(5, 1),
                    Margin = new Thickness(2, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsVisible = false,
                    Child = badgeText,
                };
                DshTheme.Bind(badgeBorder, Border.BackgroundProperty, () => DshTheme.Layer3);

                var closeIcon = new LucideIcon { Kind = LucideIconKind.X, Size = 11 };
                DshTheme.Bind(closeIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);
                var closeBtn = new ArcButton
                {
                    Variant = ButtonVariant.Ghost,
                    Size = ControlSize.Small,
                    Content = closeIcon,
                    Width = 18,
                    Height = 18,
                    MinWidth = 0,
                    MinHeight = 0,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(4),
                    Margin = new Thickness(2, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ToolTip.SetTip(closeBtn, $"关闭「{tab.Title}」");
                AutomationProperties.SetName(closeBtn, $"关闭{tab.Title}");
                closeBtn.Click += (_, e) =>
                {
                    e.Handled = true;
                    CloseTab(capturedKey);
                };

                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { icon, label, badgeBorder, closeBtn },
                };

                var btn = new ArcButton
                {
                    Variant = ButtonVariant.Ghost,
                    Size = ControlSize.Small,
                    Content = row,
                    Height = 28,
                    MinWidth = 0,
                    MinHeight = 0,
                    Padding = new Thickness(8, 0, 5, 0),
                    CornerRadius = new CornerRadius(6),
                    IsEnabled = tab.IsEnabled,
                };
                AutomationProperties.SetAutomationId(btn, $"RightDockTab_{tab.Key}");
                AutomationProperties.SetName(btn, tab.Title);
                ToolTip.SetTip(btn, tab.Title);
                btn.Click += (_, _) =>
                {
                    if (_splitDockMode && !_envDockMode)
                        ToggleSplitDockMode();
                    SelectTab(capturedKey);
                };

                pill = new TabPill
                {
                    Button = btn,
                    Icon = icon,
                    Label = label,
                    BadgeBorder = badgeBorder,
                    BadgeText = badgeText,
                };
                DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () =>
                    ActiveTab == capturedKey ? DshTheme.LabelPrimary : DshTheme.LabelSecondary);
                DshTheme.Bind(label, TextBlock.ForegroundProperty, () =>
                    ActiveTab == capturedKey ? DshTheme.LabelPrimary : DshTheme.LabelSecondary);

                _tabPills[tab.Key] = pill;
            }
            else
            {
                pill.Label.Text = tab.Title;
                pill.Button.IsEnabled = tab.IsEnabled;
                AutomationProperties.SetName(pill.Button, tab.Title);
                ToolTip.SetTip(pill.Button, tab.Title);
            }

            _tabStripPanel.Children.Add(pill.Button);
        }

        // 末尾的「+」按钮：随时回到「🧭 开始」启动器打开更多工具
        var addIcon = new LucideIcon { Kind = LucideIconKind.CirclePlus, Size = 14 };
        DshTheme.Bind(addIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
        var addTabBtn = MakeHeaderIconButton(addIcon, "打开更多工具（开始）", () => ShowStartLauncher(clearOpenTabs: false));
        addTabBtn.Width = 26;
        addTabBtn.Height = 26;
        _tabStripPanel.Children.Add(addTabBtn);

        UpdateTabPillSelectionVisuals();
        RefreshAllBadges();
    }

    private void UpdateTabPillSelectionVisuals()
    {
        foreach (var (key, pill) in _tabPills)
        {
            var active = key == ActiveTab;
            pill.Button.Variant = active ? ButtonVariant.Secondary : ButtonVariant.Ghost;
            pill.Label.FontWeight = active ? FontWeight.Medium : FontWeight.Normal;
            pill.Icon.Foreground = DshTheme.Brush(active ? DshTheme.LabelPrimary : DshTheme.LabelSecondary);
            pill.Label.Foreground = DshTheme.Brush(active ? DshTheme.LabelPrimary : DshTheme.LabelSecondary);
        }
    }

    private void SetBadge(string key, string? text)
    {
        if (!_tabPills.TryGetValue(key, out var pill)) return;
        var visible = !string.IsNullOrWhiteSpace(text);
        pill.BadgeText.Text = text ?? string.Empty;
        pill.BadgeBorder.IsVisible = visible;
    }

    private void RefreshAllBadges()
    {
        // 改动文件数
        var changeCount = _latestDiff is { HasChanges: true, Files.Count: > 0 } ? _latestDiff.Files.Count : 0;
        SetBadge(Keys.Changes, changeCount > 0 ? changeCount.ToString() : null);

        // 计划完成进度
        if (_latestPlan is { Steps.Count: > 0 } plan)
        {
            var done = plan.Steps.Count(s => string.Equals(s.Status, "completed", StringComparison.OrdinalIgnoreCase));
            SetBadge(Keys.Plan, $"{done}/{plan.Steps.Count}");
        }
        else
        {
            SetBadge(Keys.Plan, null);
        }

        // 轨迹轮次
        SetBadge(Keys.Trajectory, _latestTrajectory.Count > 0 ? _latestTrajectory.Count.ToString() : null);

        // 上下文占用率
        if (_latestUsage is { } usage)
        {
            var used = usage.EstimatedContextTokens ?? usage.VerifiedInputTokens ?? usage.InputTokens ?? 0;
            var window = usage.ContextWindowTokens ?? 0;
            var ratio = usage.WindowRatio ?? (window > 0 ? Math.Clamp((double)used / window, 0, 1) : 0);
            SetBadge(Keys.Context, ratio > 0 ? $"{ratio * 100:0}%" : null);
        }
        else
        {
            SetBadge(Keys.Context, null);
        }
    }

    private void SyncTabsFromRegistry()
    {
        if (_dock is not null)
            PopulateDockFromRegistry();
        if (!_envDockMode)
            PopulateTabStripFromRegistry();

        // 若当前选中的 tab 已被卸载或禁用，自动回退到第一个可用 tab
        var current = _tabRegistry.Resolve(ActiveTab);
        if (current is not { IsEnabled: true })
        {
            var fallback = _tabRegistry.ResolveAll().FirstOrDefault(t => t.IsEnabled)?.Key ?? Keys.Files;
            SelectTab(fallback);
        }
        else
        {
            var body = ActiveTab == Keys.Files && _showingPreview
                ? GetOrUpdateFilePreviewHost()
                : BuildBody(ActiveTab);
            if (_splitDockMode && _dockPanes.TryGetValue(ActiveTab, out var pane))
                pane.Content = body;
            else if (!_envDockMode)
            {
                _tabContentCache[ActiveTab] = body;
                _bodyHost.Content = body;
                UpdateTabPillSelectionVisuals();
            }
        }
    }

    private void OnPluginSlotChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_boundPluginSlot is not null)
            SyncPluginOccupants(_boundPluginSlot);
    }

    private void SyncPluginOccupants(IReadOnlyList<SlotOccupant> occupants)
    {
        var liveIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var occ in occupants)
        {
            liveIds.Add(occ.Id);
            if (_pluginTabHandles.ContainsKey(occ.Id)) continue;

            var key = string.IsNullOrWhiteSpace(occ.Key) ? occ.Id : occ.Key;
            var title = string.IsNullOrWhiteSpace(occ.Key) ? occ.Id : occ.Key;
            var handle = _tabRegistry.Register(new RightDockTabDescriptor(
                Key: key,
                Title: title,
                BuildContent: () => occ.Template.Build(key) ?? Hint($"插件面板 {occ.Id} 返回了空控件"),
                Order: 100,
                Priority: occ.Priority,
                IsEnabled: true,
                Placement: RightDockTabPlacement.Tool,
                Origin: occ.Origin));

            _pluginTabHandles[occ.Id] = handle;
        }

        foreach (var staleId in _pluginTabHandles.Keys.Where(id => !liveIds.Contains(id)).ToArray())
        {
            _pluginTabHandles[staleId].Dispose();
            _pluginTabHandles.Remove(staleId);
        }
    }

    private void UnbindPluginSlot()
    {
        if (_boundPluginSlot is not null)
        {
            _boundPluginSlot.CollectionChanged -= OnPluginSlotChanged;
            _boundPluginSlot = null;
        }

        foreach (var handle in _pluginTabHandles.Values)
            handle.Dispose();
        _pluginTabHandles.Clear();
    }

    /// <summary>终端启动时的工作目录（默认当前工作区目录）。</summary>
    private string _workingDirectory = Environment.CurrentDirectory;
    private readonly Dictionary<string, TerminalPanel> _terminals = new(WorkspaceCatalog.PathComparer);

    public string WorkingDirectory
    {
        get => _workingDirectory;
        set
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
            if (WorkspaceCatalog.PathComparer.Equals(path, _workingDirectory)) return;
            _workingDirectory = path;
            CurrentDirectory = string.Empty;
            _fileFilterQuery = string.Empty;
            _latestDirectory = null;
            _showingPreview = false;
            _preview?.Clear();
            SetTabContent(Keys.Files, BuildFilesTab());
            _terminals.TryGetValue(path, out _terminal);
            if (ActiveTab == Keys.Terminal || (_dockPanes.TryGetValue(Keys.Terminal, out var pane) && pane.Content is not null))
                SetTabContent(Keys.Terminal, BuildTerminalTab());
        }
    }

    /// <summary>
    /// 终端面板（P8f F1–F4）。惰性创建——不点这个 tab 就不加载原生库、也不起 shell 进程；
    /// 创建后跨 tab 切换保持存活，窗口关闭时通过 <see cref="Dispose"/> 回收。
    /// </summary>
    private TerminalPanel? _terminal;

    /// <summary>终端面板实例（诊断与自检用）。</summary>
    public TerminalPanel? Terminal => _terminal;

    /// <summary>
    /// 内置浏览器面板（P8f F5）。惰性创建，跨 tab 切换保活，窗口关闭时通过 <see cref="Dispose"/> 回收。
    /// </summary>
    private BrowserPanel? _browser;

    /// <summary>内置浏览器面板实例（诊断与自检用）。</summary>
    public BrowserPanel? Browser => _browser;

    /// <summary>切到浏览器 tab 并按安全白名单打开指定 URL。</summary>
    public bool OpenUrlInBrowser(string url)
    {
        SelectTab(Keys.Browser);
        return _browser?.Navigate(url) ?? false;
    }

    /// <summary>回收右栏持有的外部资源（终端 PTY 子进程、原生 WebView 与插件槽位监听）。</summary>
    public void Dispose()
    {
        _tabRegistry.Changed -= SyncTabsFromRegistry;
        UnbindPluginSlot();
        foreach (var terminal in _terminals.Values) terminal.Dispose();
        _terminals.Clear();
        _terminal = null;
        _browser?.Dispose();
        _browser = null;
        _preview?.Dispose();
        _preview = null;
    }

    /// <summary>按 key 选中某个 tab（同步标签选中态与内容面板）。</summary>
    public void SelectTab(string key)
    {
        if (!_tabRegistry.Contains(key)) return;
        ShowTab(key);
    }

    private Control BuildTerminalTab()
    {
        if (_terminal is null)
        {
            _terminal = _terminals[WorkingDirectory] = new TerminalPanel(workingDirectory: WorkingDirectory);

            if (Environment.GetEnvironmentVariable("DOUGONG_UI_TERMINAL") is "1")
            {
                // VT 自检模式：灌一段带转义序列的内容，不额外起交互式 shell。
                _terminal.Probe();
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(_preferredShellPath))
                    _terminal.StartShell(WorkingDirectory, new Services.PtyStartOptions(WorkingDirectory: WorkingDirectory, Shell: _preferredShellPath));
                else
                    _terminal.StartShell(WorkingDirectory);
            }
        }

        return _terminal;
    }

    private Control BuildBrowserTab()
    {
        _browser ??= new BrowserPanel();
        return _browser;
    }

    /// <summary>切换 tab 并加载内容（两种承载方式都支持）。</summary>
    public void ShowTab(string key)
    {
        ActiveTab = key;
        _showingStartLauncher = false;
        _surfaces.SaveActiveTab(_currentSessionKey, key);

        if (!_openTabs.Contains(key, StringComparer.Ordinal))
            _openTabs.Add(key);

        var body = key == Keys.Files && _showingPreview
            ? GetOrUpdateFilePreviewHost()
            : BuildBody(key);

        if (_splitDockMode && _dockPanes.TryGetValue(key, out var pane))
        {
            pane.Content = body;
        }
        else if (!_envDockMode)
        {
            _tabContentCache[key] = body;
            _bodyHost.Content = body;
            PopulateTabStripFromRegistry();
            SyncHeaderMode();
        }

        TabChanged?.Invoke(key);
    }

    /// <summary>把内容塞给某个 tab——两种承载方式都认。</summary>
    private void SetTabContent(string key, Control content)
    {
        _tabContentCache[key] = content;
        if (_splitDockMode && _dockPanes.TryGetValue(key, out var pane))
        {
            pane.Content = content;
        }
        else if (!_envDockMode && !_showingStartLauncher && ActiveTab == key)
        {
            _bodyHost.Content = content;
        }
    }

    /// <summary>轨迹面板实例（P8d D4，诊断与自检用）。</summary>
    public TrajectoryPanel? Trajectory => _trajectory;

    private TrajectoryPanel? _trajectory;
    private IReadOnlyList<TrajectoryTurnView> _latestTrajectory = [];

    /// <summary>最新一次模型调用与上下文占用遥测（用于「上下文」tab 实时刷新）。</summary>
    private UsageReportedEvent? _latestUsage;
    private ContentControl? _contextHost;
    private ScrollArea? _contextScroll;

    /// <summary>用户点击文档预览顶栏「外部打开」时触发（相对工作区路径）。</summary>
    public event Action<string>? FileOpenExternallyRequested;

    /// <summary>用引擎推送的 Token 与上下文构成数据刷新「上下文」tab。</summary>
    public void ApplyUsage(UsageReportedEvent? usage)
    {
        _latestUsage = usage;
        if (_contextHost is not null)
            _contextHost.Content = RenderContextBody(usage);
        RefreshAllBadges();
    }

    private Control BuildContextTab()
    {
        _contextHost ??= new ContentControl();
        _contextHost.Content = RenderContextBody(_latestUsage);
        _contextScroll ??= new ScrollArea
        {
            Content = _contextHost,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        return _contextScroll;
    }

    private static Control RenderContextBody(UsageReportedEvent? usage)
    {
        if (usage is null)
        {
            var empty = new TextBlock
            {
                Text = "本会话尚未产生模型调用。\n发送消息后将在此实时显示上下文窗口占用、结构分解（系统提示 / 工具定义 / 消息历史）与 provider 实测 Token 用量。",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12.5,
                Margin = new Thickness(14),
            };
            DshTheme.Bind(empty, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            return empty;
        }

        var root = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(14, 12),
        };

        // 1. 上下文窗口占用条
        var usedCtx = usage.EstimatedContextTokens ?? usage.VerifiedInputTokens ?? usage.InputTokens ?? 0;
        var window = usage.ContextWindowTokens ?? 0;
        var ratio = usage.WindowRatio ?? (window > 0 ? Math.Clamp((double)usedCtx / window, 0, 1) : 0);

        var ratioText = window > 0
            ? $"{FormatTokenCount(usedCtx)} / {FormatTokenCount(window)}（{ratio * 100:0.#}%）"
            : $"{FormatTokenCount(usedCtx)} tokens";

        var barFill = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = Math.Max(4, Math.Min(1.0, ratio) * 240),
        };
        DshTheme.Bind(barFill, Border.BackgroundProperty, () =>
            ratio >= 0.9 ? DshTheme.Danger : ratio >= 0.7 ? DshTheme.WarningText : DshTheme.Accent);

        var barTrack = new Border
        {
            Height = 6,
            Width = 240,
            CornerRadius = new CornerRadius(3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = barFill,
        };
        DshTheme.Bind(barTrack, Border.BackgroundProperty, () => DshTheme.BorderL3);

        root.Children.Add(MakeUsageCard(
            "上下文窗口占用（估算）",
            [
                ("当前占用", ratioText),
                ("系统提示词", FormatOptionalTokens(usage.SystemPromptTokens)),
                ("工具定义 Schema", FormatOptionalTokens(usage.ToolDefinitionTokens)),
                ("可见对话历史", FormatOptionalTokens(usage.MessageTokens)),
                ("最近实测输入基准", FormatOptionalTokens(usage.VerifiedInputTokens)),
            ],
            footer: barTrack));

        // 2. 本轮实测 Token 用量
        root.Children.Add(MakeUsageCard(
            "最近一次调用（Provider 实测）",
            [
                ("输入 Token", FormatOptionalTokens(usage.InputTokens)),
                ("输出 Token", FormatOptionalTokens(usage.OutputTokens)),
                ("缓存读取（命中）", FormatOptionalTokens(usage.CacheReadTokens)),
                ("缓存写入", FormatOptionalTokens(usage.CacheWriteTokens)),
                ("本次合计", FormatOptionalTokens(usage.TotalTokens)),
            ]));

        // 3. 会话累计用量
        root.Children.Add(MakeUsageCard(
            "本会话累计实测用量",
            [
                ("累计输入", FormatTokenCount(usage.CumulativeInputTokens)),
                ("累计输出", FormatTokenCount(usage.CumulativeOutputTokens)),
                ("累计缓存命中", FormatTokenCount(usage.CumulativeCacheReadTokens)),
                ("累计总计", FormatTokenCount(usage.CumulativeInputTokens + usage.CumulativeOutputTokens)),
            ]));

        return root;
    }

    private static Control MakeUsageCard(
        string title,
        IReadOnlyList<(string Label, string Value)> rows,
        Control? footer = null)
    {
        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 6),
        };
        DshTheme.Bind(titleBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(titleBlock);

        foreach (var (label, value) in rows)
        {
            var left = new TextBlock { Text = label, FontSize = 12 };
            DshTheme.Bind(left, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var right = new TextBlock
            {
                Text = value,
                FontSize = 12,
                FontFamily = DshTheme.MonoFont,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            DshTheme.Bind(right, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 8,
            };
            Grid.SetColumn(left, 0);
            Grid.SetColumn(right, 1);
            row.Children.Add(left);
            row.Children.Add(right);
            stack.Children.Add(row);
        }

        if (footer is not null)
        {
            footer.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(footer);
        }

        var card = new Border
        {
            Padding = new Thickness(12, 10),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
        DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return card;
    }

    private static string FormatOptionalTokens(int? count) =>
        count is { } v ? FormatTokenCount(v) : "—";

    private static string FormatTokenCount(int count) =>
        count >= 1000 ? $"{count:N0}" : count.ToString();

    private Control BuildTrajectoryTab()
    {
        if (_trajectory is null)
        {
            _trajectory = new TrajectoryPanel();
            _trajectory.ApplyTurns(_latestTrajectory);
        }

        return _trajectory;
    }

    /// <summary>用最新的轮次投影刷新轨迹 tab。</summary>
    public void ApplyTrajectory(IReadOnlyList<TrajectoryTurnView> turns)
    {
        _latestTrajectory = turns;
        _trajectory?.ApplyTurns(turns);
        RefreshAllBadges();
    }

    private Control BuildBody(string key) =>
        _tabRegistry.Resolve(key)?.BuildContent() ?? BuildNotImplemented(key);

    /// <summary>文档预览面板实例（P8e E7，诊断与自检用）。</summary>
    public DocumentPreviewPanel? Preview => _preview;

    private DirectoryListedEvent? _latestDirectory;
    private DocumentPreviewPanel? _preview;
    private Grid? _filePreviewHost;
    private ContentControl? _previewBreadcrumbHost;
    private bool _showingPreview;

    /// <summary>把引擎回来的目录内容填进文件 tab。</summary>
    public void ApplyDirectory(DirectoryListedEvent listed)
    {
        // 出错时不推进 CurrentDirectory：用户点了 src/ 但读失败，
        // 面包屑若跟着变成 src，他会以为自己已经在 src 里
        if (listed.Error is not { Length: > 0 })
        {
            var nextDir = listed.Path ?? string.Empty;
            if (!string.Equals(nextDir, CurrentDirectory, StringComparison.Ordinal))
                _fileFilterQuery = string.Empty;
            CurrentDirectory = nextDir;
        }

        _latestDirectory = listed;
        _showingPreview = false;
        SetTabContent(Keys.Files, BuildFilesTab(listed));
    }

    /// <summary>在文件 tab 内切入文档预览加载态（点击文件时自动切回文件 tab 防止预览加载在隐藏页）。</summary>
    public void ShowFileLoading(string path)
    {
        EnsurePreviewPanel().ShowLoading(path);
        _showingPreview = true;
        if (ActiveTab != Keys.Files || _showingStartLauncher)
            SelectTab(Keys.Files);
        SetTabContent(Keys.Files, GetOrUpdateFilePreviewHost());
    }

    /// <summary>用引擎返回的 <see cref="FileReadEvent"/> 渲染文档预览（P8e E7）。</summary>
    public void ApplyFilePreview(FileReadEvent file)
    {
        EnsurePreviewPanel().Apply(file);
        _showingPreview = true;
        SetTabContent(Keys.Files, GetOrUpdateFilePreviewHost());
    }

    /// <summary>关闭文档预览，回到当前目录的文件树。</summary>
    public event Action? FilePreviewClosed;

    public void CloseFilePreview()
    {
        if (!_showingPreview) return;
        FilePreviewClosed?.Invoke();
        _showingPreview = false;
        SetTabContent(Keys.Files, BuildFilesTab(_latestDirectory));
    }

    private DocumentPreviewPanel EnsurePreviewPanel()
    {
        if (_preview is not null) return _preview;
        _preview = new DocumentPreviewPanel();
        _preview.CloseRequested += CloseFilePreview;
        _preview.OpenExternallyRequested += path => FileOpenExternallyRequested?.Invoke(path);
        return _preview;
    }

    private Control GetOrUpdateFilePreviewHost()
    {
        if (_filePreviewHost is null)
        {
            _previewBreadcrumbHost = new ContentControl();
            _filePreviewHost = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*"),
                Children =
                {
                    _previewBreadcrumbHost,
                    PlaceRow(EnsurePreviewPanel(), 1),
                },
            };
        }

        _previewBreadcrumbHost!.Content = BuildFilesToolbar(totalEntries: null, visibleEntries: null, showFilter: false);
        return _filePreviewHost;
    }

    private static Control PlaceRow(Control c, int row)
    {
        Grid.SetRow(c, row);
        return c;
    }

    /// <summary>把最新的计划填进计划 tab。</summary>
    public void ApplyPlan(PlanItem? plan)
    {
        _latestPlan = plan;
        SetTabContent(Keys.Plan, BuildPlanTab());
        RefreshAllBadges();
    }

    private PlanItem? _latestPlan;

    private Control BuildFilesTab(DirectoryListedEvent? listed = null)
    {
        listed ??= _latestDirectory;
        _fileFilterBox = null;
        _fileCountLabel = null;
        _fileFilterClearBtn = null;
        _fileListHost = null;

        if (listed is null)
        {
            return Hint("正在读取工作区目录…");
        }

        if (listed.Error is { Length: > 0 })
        {
            return new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*"),
                Children =
                {
                    BuildFilesToolbar(totalEntries: 0, visibleEntries: 0, showFilter: false),
                    PlaceRow(Hint(listed.Error), 1),
                },
            };
        }

        if (listed.Entries.Count == 0)
        {
            return new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*"),
                Children =
                {
                    BuildFilesToolbar(totalEntries: 0, visibleEntries: 0, showFilter: false),
                    PlaceRow(Hint("（空目录）"), 1),
                },
            };
        }

        var (listContent, total, visible) = BuildFileListContent(listed);
        _fileListHost = new ContentControl { Content = listContent };

        var scroll = new ScrollArea
        {
            Content = _fileListHost,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        return new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Children =
            {
                BuildFilesToolbar(total, visible, showFilter: true),
                PlaceRow(scroll, 1),
            },
        };
    }

    private (Control Content, int Total, int Visible) BuildFileListContent(DirectoryListedEvent listed)
    {
        var orderedEntries = listed.Entries
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var filtered = string.IsNullOrEmpty(_fileFilterQuery)
            ? orderedEntries
            : orderedEntries
                .Where(e => e.Name.Contains(_fileFilterQuery, StringComparison.OrdinalIgnoreCase))
                .ToArray();

        var list = new StackPanel { Spacing = 1, Margin = new Thickness(8, 6) };

        if (filtered.Length == 0)
        {
            list.Children.Add(Hint($"当前目录未匹配到包含「{_fileFilterQuery}」的文件或文件夹。"));
        }
        else
        {
            foreach (var entry in filtered)
            {
                var path = string.IsNullOrEmpty(listed.Path)
                    ? entry.Name
                    : $"{listed.Path}/{entry.Name}";

                var icon = new LucideIcon
                {
                    Kind = IconForEntry(entry),
                    Size = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () =>
                    entry.IsDirectory ? DshTheme.Accent : DshTheme.LabelSecondary);

                var label = new TextBlock
                {
                    Text = entry.IsDirectory ? $"{entry.Name}/" : entry.Name,
                    FontSize = 12.5,
                    FontWeight = entry.IsDirectory ? FontWeight.Medium : FontWeight.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = entry.IsDirectory ? FontFamily.Default : DshTheme.MonoFont,
                };
                DshTheme.Bind(label, TextBlock.ForegroundProperty, () =>
                    entry.IsDirectory ? DshTheme.LabelPrimary : DshTheme.LabelSecondary);

                var rowGrid = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                    ColumnSpacing = 7,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(icon, 0);
                Grid.SetColumn(label, 1);
                rowGrid.Children.Add(icon);
                rowGrid.Children.Add(label);

                if (!entry.IsDirectory && entry.Size > 0)
                {
                    var sizeText = new TextBlock
                    {
                        Text = FormatFileSize(entry.Size),
                        FontSize = 11,
                        FontFamily = DshTheme.MonoFont,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    DshTheme.Bind(sizeText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                    Grid.SetColumn(sizeText, 2);
                    rowGrid.Children.Add(sizeText);
                }

                var mainBtn = DshPopupSurface.CreateMenuItem(
                    content: rowGrid,
                    minHeight: 28,
                    padding: new Thickness(7, 4));
                mainBtn.CornerRadius = new CornerRadius(6);
                ToolTip.SetTip(mainBtn, path);

                if (entry.IsDirectory)
                    mainBtn.Click += (_, _) => DirectoryRequested?.Invoke(path);
                else
                    mainBtn.Click += (_, _) => FileSelected?.Invoke(path);

                if (_contextMenus is not null)
                {
                    var capturedName = entry.Name;
                    var capturedIsDir = entry.IsDirectory;
                    ContextMenuBuilder.Attach(
                        mainBtn,
                        _contextMenus,
                        () => new ContextMenuTarget(
                            Surface: ContextMenuSurfaces.FileTreeItem,
                            TargetId: path,
                            DisplayText: capturedName,
                            IsDirectory: capturedIsDir),
                        onError: (id, ex) => Console.Error.WriteLine($"[context-menu] {id} 失败：{ex.Message}"));
                }

                if (entry.IsDirectory)
                {
                    list.Children.Add(mainBtn);
                }
                else
                {
                    var capturedPath = path;
                    var mentionBtn = MakeCompactToolButton(
                        LucideIconKind.AtSign,
                        $"引用 {entry.Name} 到输入框 (@)",
                        () => MentionFileRequested?.Invoke(capturedPath));
                    mentionBtn.VerticalAlignment = VerticalAlignment.Center;

                    var entryRow = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                        ColumnSpacing = 2,
                    };
                    Grid.SetColumn(mainBtn, 0);
                    Grid.SetColumn(mentionBtn, 1);
                    entryRow.Children.Add(mainBtn);
                    entryRow.Children.Add(mentionBtn);
                    list.Children.Add(entryRow);
                }
            }
        }

        if (listed.Truncated is { Length: > 0 })
            list.Children.Add(Hint(listed.Truncated));

        return (list, orderedEntries.Length, filtered.Length);
    }

    private Control BuildFilesToolbar(int? totalEntries, int? visibleEntries, bool showFilter)
    {
        var breadcrumb = BuildBreadcrumb();

        var parentPath = GetParentDirectory(CurrentDirectory);
        var upBtn = MakeCompactToolButton(
            LucideIconKind.CornerLeftUp,
            "返回上一级目录",
            () => DirectoryUpRequested?.Invoke(parentPath),
            isEnabled: !string.IsNullOrEmpty(CurrentDirectory));

        var refreshBtn = MakeCompactToolButton(
            LucideIconKind.RefreshCw,
            "刷新当前目录",
            () => RefreshDirectoryRequested?.Invoke(CurrentDirectory));

        var revealBtn = MakeCompactToolButton(
            LucideIconKind.FolderOpen,
            OperatingSystem.IsMacOS() ? "在访达中显示" : "在文件管理器中显示",
            () => RevealDirectoryInOsRequested?.Invoke(CurrentDirectory));

        var terminalBtn = MakeCompactToolButton(
            LucideIconKind.Terminal,
            "在此目录打开终端",
            OpenTerminalAtCurrentDirectory);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { upBtn, refreshBtn, revealBtn, terminalBtn },
        };

        var topRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(breadcrumb, 0);
        Grid.SetColumn(actions, 1);
        topRow.Children.Add(breadcrumb);
        topRow.Children.Add(actions);

        var outerStack = new StackPanel { Spacing = 6 };
        outerStack.Children.Add(topRow);

        if (showFilter)
        {
            var filterBox = new TextBox
            {
                Text = _fileFilterQuery,
                PlaceholderText = "筛选当前目录文件…",
                FontSize = 12,
                MinHeight = 28,
                Height = 28,
                Padding = new Thickness(8, 4),
                CornerRadius = new CornerRadius(6),
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(filterBox, "RightDockFileFilterBox");
            DshTheme.Bind(filterBox, TextBox.BackgroundProperty, () => DshTheme.Layer2);
            DshTheme.Bind(filterBox, TextBox.BorderBrushProperty, () => DshTheme.BorderL3);
            DshTheme.Bind(filterBox, TextBox.ForegroundProperty, () => DshTheme.LabelPrimary);

            filterBox.TextChanged += (_, _) =>
            {
                var next = filterBox.Text?.Trim() ?? string.Empty;
                if (string.Equals(next, _fileFilterQuery, StringComparison.Ordinal)) return;
                _fileFilterQuery = next;
                RefreshFileListInPlace();
            };
            _fileFilterBox = filterBox;

            var countText = totalEntries is { } total
                ? FormatEntryCount(total, visibleEntries ?? total)
                : string.Empty;

            var countLabel = new TextBlock
            {
                Text = countText,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 2, 0),
            };
            DshTheme.Bind(countLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            _fileCountLabel = countLabel;

            var clearBtn = MakeCompactToolButton(LucideIconKind.X, "清除筛选", () => SetFileFilter(string.Empty));
            clearBtn.IsVisible = !string.IsNullOrEmpty(_fileFilterQuery);
            _fileFilterClearBtn = clearBtn;

            var filterRow = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                ColumnSpacing = 4,
            };
            Grid.SetColumn(filterBox, 0);
            Grid.SetColumn(clearBtn, 1);
            Grid.SetColumn(countLabel, 2);
            filterRow.Children.Add(filterBox);
            filterRow.Children.Add(clearBtn);
            filterRow.Children.Add(countLabel);
            outerStack.Children.Add(filterRow);
        }

        var container = new Border
        {
            Padding = new Thickness(10, 8, 10, 8),
            BorderThickness = new Thickness(0, 0, 0, 0.5),
            Child = outerStack,
        };
        DshTheme.Bind(container, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return container;
    }

    private static string GetParentDirectory(string path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        var idx = path.LastIndexOf('/');
        return idx <= 0 ? string.Empty : path[..idx];
    }

    private static LucideIconKind IconForEntry(DirectoryEntry entry)
    {
        if (entry.IsDirectory) return LucideIconKind.Folder;
        var ext = Path.GetExtension(entry.Name).ToLowerInvariant();
        return ext switch
        {
            ".cs" or ".ts" or ".tsx" or ".js" or ".jsx" or ".py" or ".go" or ".rs" or ".java" or ".cpp" or ".c" or ".h" or ".sh" or ".zsh" or ".csproj" or ".slnx" or ".xaml" or ".axaml" or ".html" or ".css" => LucideIconKind.FileCode,
            ".json" or ".jsonc" or ".jsonl" => LucideIconKind.FileJson,
            ".md" or ".txt" or ".yml" or ".yaml" or ".toml" or ".xml" or ".ini" or ".env" or ".log" => LucideIconKind.FileText,
            _ => LucideIconKind.File,
        };
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / (1024.0 * 1024.0):0.#} MB";
    }

    /// <summary>文件 tab 顶部的路径面包屑：每一级可点，点了回到那一级。</summary>
    private Control BuildBreadcrumb()
    {
        var breadcrumb = new Breadcrumb
        {
            Label = "工作区路径",
            OverflowLabel = "显示隐藏路径",
            MaxVisibleItems = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        breadcrumb.Items.Add(new BreadcrumbItem
        {
            Content = "工作区",
            Tag = string.Empty,
        });

        var accumulated = string.Empty;
        foreach (var part in CurrentDirectory.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            accumulated = accumulated.Length == 0 ? part : $"{accumulated}/{part}";
            breadcrumb.Items.Add(new BreadcrumbItem
            {
                Content = part,
                Tag = accumulated,
            });
        }

        breadcrumb.ItemClick += (_, e) =>
        {
            if (e.Item is BreadcrumbItem { Tag: string target } && target != CurrentDirectory)
                DirectoryUpRequested?.Invoke(target);
        };

        return breadcrumb;
    }

    /// <summary>改动 tab：显示回合前后由 SDK 版本比对得出的真实差异。</summary>
    private Control BuildChangesTab()
    {
        if (_latestDiff is null)
        {
            return Hint("还没有运行过回合。\n\n" +
                        "回合结束后这里会显示本回合的文件改动。");
        }

        if (!_latestDiff.HasChanges)
        {
            return Hint("本回合没有改动文件。\n\n" +
                        "（比对的是文件内容哈希，改动后又改回去不会被误报。）");
        }

        // P8d D3：有结构化文件交付物时，顶部加总览条 + 可展开行级 diff 与预览直达的 DeliverableCard
        if (_latestDiff.Files is { Count: > 0 } files)
        {
            var addedFiles = files.Count(f => f.Kind == WorkspaceFileChangeKind.Added);
            var modifiedFiles = files.Count(f => f.Kind == WorkspaceFileChangeKind.Modified);
            var deletedFiles = files.Count(f => f.Kind == WorkspaceFileChangeKind.Deleted);
            var totalAdd = files.Sum(f => f.LinesAdded);
            var totalDel = files.Sum(f => f.LinesRemoved);

            var summaryLeft = new TextBlock
            {
                Text = $"共 {files.Count} 个改动文件（+{addedFiles} 新增 · ~{modifiedFiles} 修改 · -{deletedFiles} 删除）",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            DshTheme.Bind(summaryLeft, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var deltaPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (totalAdd > 0)
            {
                var addTb = new TextBlock
                {
                    Text = $"+{totalAdd}",
                    FontSize = 11.5,
                    FontFamily = DshTheme.MonoFont,
                    FontWeight = FontWeight.Medium,
                };
                DshTheme.Bind(addTb, TextBlock.ForegroundProperty, () => DshTheme.Success);
                deltaPanel.Children.Add(addTb);
            }
            if (totalDel > 0)
            {
                var delTb = new TextBlock
                {
                    Text = $"-{totalDel}",
                    FontSize = 11.5,
                    FontFamily = DshTheme.MonoFont,
                    FontWeight = FontWeight.Medium,
                };
                DshTheme.Bind(delTb, TextBlock.ForegroundProperty, () => DshTheme.Danger);
                deltaPanel.Children.Add(delTb);
            }

            var summaryGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 8,
            };
            Grid.SetColumn(summaryLeft, 0);
            Grid.SetColumn(deltaPanel, 1);
            summaryGrid.Children.Add(summaryLeft);
            summaryGrid.Children.Add(deltaPanel);

            var summaryBar = new Border
            {
                Padding = new Thickness(12, 8),
                BorderThickness = new Thickness(0, 0, 0, 0.5),
                Child = summaryGrid,
            };
            DshTheme.Bind(summaryBar, Border.BorderBrushProperty, () => DshTheme.BorderL3);

            var card = new DeliverableCard(allowDismiss: false);
            card.Apply(files);
            card.OpenFileRequested += path => FileSelected?.Invoke(path);

            var scroll = new ScrollArea
            {
                Content = card,
                Orientation = ScrollAreaOrientation.Vertical,
                OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
                FadeLength = 0,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            };

            return new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*"),
                Children = { summaryBar, PlaceRow(scroll, 1) },
            };
        }

        var list = new StackPanel { Spacing = 6, Margin = new Thickness(12, 10) };

        var lines = _latestDiff.Diff.Split(
            new[] { '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var line in lines)
        {
            list.Children.Add(new TextBlock
            {
                Text = line,
                FontSize = 11.5,
                FontFamily = DshTheme.MonoFont,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 17,
            });
        }

        var note = new TextBlock
        {
            Text = "只显示变更描述（长度/存在性变化），没有行级差异——" +
                   "当前记录仅保存内容哈希，未保留原文。",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
        };
        DshTheme.Bind(note, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        list.Children.Add(note);

        return new ScrollArea
        {
            Content = list,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
    }

    private WorkspaceChangedEvent? _latestDiff;

    /// <summary>把回合结束时的改动填进改动 tab。</summary>
    public void ApplyWorkspaceChanges(WorkspaceChangedEvent? changed)
    {
        _latestDiff = changed;
        SetTabContent(Keys.Changes, BuildChangesTab());
        RefreshAllBadges();
    }

    private Control BuildPlanTab()
    {
        if (_latestPlan is null || _latestPlan.Steps.Count == 0)
        {
            return Hint("还没有计划。\n\n模型在开始多步骤任务时会声明计划，之后每完成一步更新。");
        }

        var total = _latestPlan.Steps.Count;
        var done = _latestPlan.Steps.Count(s => string.Equals(s.Status, "completed", StringComparison.OrdinalIgnoreCase));
        var ratio = total > 0 ? Math.Clamp((double)done / total, 0, 1) : 0;

        var titleTb = new TextBlock
        {
            Text = "任务计划进度",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
        };
        DshTheme.Bind(titleTb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var statTb = new TextBlock
        {
            Text = $"已完成 {done} / {total}（{ratio * 100:0}%）",
            FontSize = 11.5,
            FontFamily = DshTheme.MonoFont,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        DshTheme.Bind(statTb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(titleTb, 0);
        Grid.SetColumn(statTb, 1);
        headerRow.Children.Add(titleTb);
        headerRow.Children.Add(statTb);

        var fillBar = new Border
        {
            Height = 5,
            CornerRadius = new CornerRadius(2.5),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = Math.Max(done > 0 ? 6 : 0, ratio * 220),
        };
        DshTheme.Bind(fillBar, Border.BackgroundProperty, () =>
            done == total ? DshTheme.Success : DshTheme.Accent);

        var trackBar = new Border
        {
            Height = 5,
            Width = 220,
            CornerRadius = new CornerRadius(2.5),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = fillBar,
        };
        DshTheme.Bind(trackBar, Border.BackgroundProperty, () => DshTheme.BorderL3);

        var summaryBox = new Border
        {
            Padding = new Thickness(12, 10),
            BorderThickness = new Thickness(0, 0, 0, 0.5),
            Child = new StackPanel
            {
                Spacing = 6,
                Children = { headerRow, trackBar },
            },
        };
        DshTheme.Bind(summaryBox, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        var steps = new Avalonia.Collections.AvaloniaList<TKCode.Arc.AgentPlanStep>();
        foreach (var step in _latestPlan.Steps)
        {
            steps.Add(new TKCode.Arc.AgentPlanStep
            {
                Title = step.Content,
                State = step.Status switch
                {
                    "completed" => TKCode.Arc.AgentPlanStepState.Done,
                    "in_progress" => TKCode.Arc.AgentPlanStepState.Active,
                    _ => TKCode.Arc.AgentPlanStepState.Pending,
                },
            });
        }

        var scroll = new ScrollArea
        {
            Content = new Border
            {
                Margin = new Thickness(8, 6),
                Child = new TKCode.Arc.AgentPlan { Steps = steps },
            },
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };

        return new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Children = { summaryBox, PlaceRow(scroll, 1) },
        };
    }

    private static Control BuildNotImplemented(string key) => Hint($"未知面板：{key}");

    private static Control Hint(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18,
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        return new Border
        {
            Padding = new Thickness(14, 18),
            Child = tb,
        };
    }
}
