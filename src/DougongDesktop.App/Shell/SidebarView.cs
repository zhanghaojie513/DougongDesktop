using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 侧栏工作区搜索会话状态桥：在侧栏内联展开搜索时保持输入框焦点，
/// 合并本地标题/工作区匹配与 Host 端 JSONL 全文搜索结果（1:1 对齐 DSH <c>WorkspaceBrowser.tsx</c>）。
/// </summary>
public sealed class SidebarWorkspaceSearchController
{
    private Action<string, IReadOnlyList<SessionSearchHit>, bool>? _applyHostResults;
    private Action<bool>? _setExpanded;
    private readonly HashSet<string> _expandedWorkspaces = new(WorkspaceCatalog.PathComparer);

    /// <summary>用户手动展开超过 5 条水位线的工作区集合。</summary>
    public bool IsWorkspaceExpanded(string workspacePath) => _expandedWorkspaces.Contains(workspacePath);

    /// <summary>切换指定工作区的 5 条水位折叠状态。</summary>
    public void SetWorkspaceExpanded(string workspacePath, bool expanded)
    {
        if (expanded) _expandedWorkspaces.Add(workspacePath);
        else _expandedWorkspaces.Remove(workspacePath);
    }

    /// <summary>用户停止输入 250ms 后请求 Host 全文搜索。</summary>
    public event Action<string>? HostSearchRequested;

    /// <summary>用户点击已归档会话时触发（DSH 契约：不打开，而是弹 Toast 提示取消归档）。</summary>
    public event Action<string>? ArchivedSessionBlocked;

    /// <summary>在「仅显示已归档」空态点击「查看其他会话」时触发。</summary>
    public event Action? ResetArchivedFilterRequested;

    /// <summary>当前搜索框是否处于展开态。</summary>
    public bool IsExpanded { get; private set; }

    /// <summary>当前搜索关键字。</summary>
    public string Query { get; private set; } = string.Empty;

    internal void Bind(
        Action<string, IReadOnlyList<SessionSearchHit>, bool> applyHostResults,
        Action<bool> setExpanded)
    {
        _applyHostResults = applyHostResults;
        _setExpanded = setExpanded;
    }

    internal void NotifyState(bool expanded, string query)
    {
        IsExpanded = expanded;
        Query = query;
    }

    internal void EmitHostSearch(string query) => HostSearchRequested?.Invoke(query);
    internal void EmitArchivedBlocked(string sessionId) => ArchivedSessionBlocked?.Invoke(sessionId);
    internal void EmitResetArchivedFilter() => ResetArchivedFilterRequested?.Invoke();

    /// <summary>收到 <see cref="SessionsSearchedEvent"/> 后原地刷新搜索结果（不重建 Sidebar、不丢输入框焦点）。</summary>
    public void ApplyHostSearchResults(string query, IReadOnlyList<SessionSearchHit> hits, bool hasMore) =>
        _applyHostResults?.Invoke(query, hits, hasMore);

    /// <summary>外部代码展开或收起侧栏工作区内联搜索。</summary>
    public void SetSearchExpanded(bool expanded) => _setExpanded?.Invoke(expanded);
}

/// <summary>
/// 侧边栏：工作区导航 + 会话列表 + 设置入口。
/// </summary>
/// <remarks>
/// 用 <see cref="Sidebar"/>（Blocks 包）而不是自己拼列表，理由：
/// 折叠成图标栏、筛选框、选中标记滑动、键盘导航都是现成的，
/// 自建这些要几百行且很难做到同等质感。
/// <para>
/// <b>结构照 dsh</b>：工作区作为 section 头，会话作为其下的 item，
/// 设置固定在 <c>Footer</c>。这样会话多了以后仍能靠筛选框找到。
/// </para>
/// </remarks>
public static class SidebarView
{
    /// <summary>设置项固定用这个 key，便于 SelectKey 分派。</summary>
    public const string SettingsKey = "__settings";

    /// <summary>插件入口（dsh 的"插件"导航项）。</summary>
    public const string PluginsKey = "__plugins";

    /// <summary>自动化任务入口。</summary>
    public const string TasksKey = "__tasks";

    /// <summary>"更多"入口。</summary>
    public const string MoreKey = "__more";

    /// <summary>新建会话动作项。</summary>
    public const string NewSessionKey = "__new";

    /// <summary>已激活的 DSH 扩展插件侧边栏入口前缀（如 <c>__dsh_bundle:dsh-context</c>）。</summary>
    public const string DshBundleKeyPrefix = "__dsh_bundle:";

    /// <summary>由已启用的 <c>dsh-context</c> 插件注入的左侧「上下文洞察」入口 Key（对齐 DSH）。</summary>
    public const string ContextInsightsKey = DshBundleKeyPrefix + "dsh-context";

    /// <summary>
    /// 构建侧边栏。
    /// </summary>
    /// <param name="sessions">真实会话列表；null 表示引擎未连接。</param>
    /// <param name="connectionDetail">未连接时的原因，直接显示给用户。</param>
    /// <param name="selectedKey">当前选中的会话 id。</param>
    /// <param name="onSelect">选中回调（会话 id / __settings / __new）。</param>
    public static Sidebar Build(
        IReadOnlyList<SessionSummary>? sessions,
        string? connectionDetail,
        string? selectedKey,
        Action<string> onSelect) =>
        Build(sessions, connectionDetail, selectedKey, onSelect, workspaceOwner: null);

    /// <summary>每个工作区默认展示的会话水位线（对齐 DSH WorkspaceBrowser.tsx：5 条 + 展开其余 N 个会话）。</summary>
    public const int WorkspaceSessionWatermark = 5;

    /// <summary>重置已归档筛选的动作项 Key（对应 DSH「查看其他会话」按钮）。</summary>
    public const string ResetArchivedFilterKey = "__reset_archived_filter";
    private const string WorkspaceExpandPrefix = "__ws_expand:";
    private const string WorkspaceCollapsePrefix = "__ws_collapse:";

    /// <summary>
    /// 构建侧边栏（支持 1:1 DSH 工作区内联搜索、视图选项菜单、工作区树与添加工作区）。
    /// </summary>
    public static Sidebar Build(
        IReadOnlyList<SessionSummary>? sessions,
        string? connectionDetail,
        string? selectedKey,
        Action<string> onSelect,
        WorkspacePickerOwner? workspaceOwner,
        ContextMenuRegistry? contextMenus = null,
        IReadOnlyList<DshBundleInfo>? activeDshBundles = null,
        SidebarWorkspaceSearchController? searchController = null)
    {
        var search = searchController ?? new SidebarWorkspaceSearchController();
        var sidebar = new Sidebar
        {
            // 对齐 DSH 桌面端：不在侧栏顶部挂独立筛选条，检索内联在「工作区 / 会话」分区标题行内展开
            IsFilterVisible = false,
            FilterPlaceholder = "搜索会话名称",
            NoMatchesText = "无匹配会话",
            IsCollapseButtonVisible = false,
            SelectedKey = selectedKey,
            ExpandedWidth = Columns.SidebarDefault,
        };
        DshTheme.Bind(sidebar, Sidebar.BackgroundProperty, () => DshTheme.SidebarFill);

        // 品牌行：dsh 是 52px 高，带负 margin 抵消根 padding 让分隔线通栏。
        var brandLogo = new Image
        {
            Width = 20,
            Height = 20,
            Stretch = Avalonia.Media.Stretch.Uniform,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var brandTitle = new TextBlock
        {
            Text = "DOUGONG",
            FontSize = 13,
            FontWeight = Avalonia.Media.FontWeight.Bold,
            LetterSpacing = 0.5,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var netLabel = new TextBlock
        {
            Text = "NET",
            FontSize = 10,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
        };
        var netBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 1),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Child = netLabel,
        };
        DshTheme.Bind(brandLogo, () => brandLogo.Source = BrandAssets.Symbol(DshTheme.IsDark));
        DshTheme.Bind(netBadge, Border.BackgroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(netLabel, TextBlock.ForegroundProperty, () => DshTheme.SidebarFill);

        var expandedBrandHeight = OperatingSystem.IsMacOS() ? 36 : Columns.SidebarBrandRowHeight;
        var brandRow = new Border
        {
            Height = expandedBrandHeight,
            Padding = new Thickness(8, 0),
            Child = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Children = { brandLogo, brandTitle, netBadge },
            },
        };

        var newSessionLabel = new TextBlock
        {
            Text = "新会话",
            FontSize = 14,
            FontWeight = Avalonia.Media.FontWeight.Medium,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var newSessionShortcut = new TextBlock
        {
            Text = OperatingSystem.IsMacOS() ? "⌘N" : "Ctrl+N",
            FontSize = 11,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        DshTheme.Bind(newSessionShortcut, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        var (newSessionCard, newSessionContent) = BuildNewSessionCard(onSelect, newSessionLabel, newSessionShortcut);

        // Header = 品牌行 + 新会话卡片（严格对齐 dsh 桌面端：新会话下方不挂工作区下拉条，
        // 工作区切换在空白会话 Hero 中，工作区列表在下方会话分区中展示）。
        var headerStack = new StackPanel
        {
            Children = { brandRow, newSessionCard },
        };

        // 收起态自适应（保留给独立使用 Sidebar.IsCollapsed 的场景）
        const double railColumnWidth = 40;
        void SyncCollapsedHeader()
        {
            var collapsed = sidebar.IsCollapsed;
            brandTitle.IsVisible = !collapsed;
            netBadge.IsVisible = !collapsed;
            newSessionLabel.IsVisible = !collapsed;
            newSessionShortcut.IsVisible = !collapsed;

            brandRow.Width = collapsed ? railColumnWidth : double.NaN;
            brandRow.Height = collapsed ? 36 : expandedBrandHeight;
            brandRow.HorizontalAlignment = collapsed
                ? Avalonia.Layout.HorizontalAlignment.Left
                : Avalonia.Layout.HorizontalAlignment.Stretch;
            brandRow.Margin = collapsed ? new Thickness(0, 0, 0, 4) : default;
            brandRow.Padding = collapsed
                ? new Thickness(0)
                : new Thickness(8, 0);
            if (brandRow.Child is StackPanel bp)
            {
                bp.Spacing = collapsed ? 0 : 6;
                bp.HorizontalAlignment = collapsed
                    ? Avalonia.Layout.HorizontalAlignment.Center
                    : Avalonia.Layout.HorizontalAlignment.Left;
            }

            newSessionContent.ColumnSpacing = collapsed ? 0 : 8;
            newSessionCard.HorizontalAlignment = collapsed
                ? Avalonia.Layout.HorizontalAlignment.Left
                : Avalonia.Layout.HorizontalAlignment.Stretch;
            newSessionCard.HorizontalContentAlignment = collapsed
                ? Avalonia.Layout.HorizontalAlignment.Center
                : Avalonia.Layout.HorizontalAlignment.Stretch;
            newSessionCard.Width = collapsed ? railColumnWidth : double.NaN;
            newSessionCard.Height = Columns.SidebarNewSessionHeight;
            newSessionCard.Padding = collapsed ? new Thickness(0) : new Thickness(10, 0);
            newSessionCard.Margin = collapsed
                ? new Thickness(0, 0, 0, 6)
                : new Thickness(0, 4, 0, 8);
            newSessionCard.CornerRadius = new CornerRadius(collapsed ? Columns.RadiusSm : Columns.RadiusMd);
            // 仅收起态（纯图标）保留悬停提示，展开态已有清晰文字与快捷键，不再弹突兀 ToolTip
            ToolTip.SetTip(newSessionCard, collapsed
                ? (OperatingSystem.IsMacOS() ? "新会话（⌘N）" : "新会话（Ctrl+N）")
                : null);
        }
        sidebar.PropertyChanged += (_, e) =>
        {
            if (e.Property == Sidebar.IsCollapsedProperty)
                SyncCollapsedHeader();
        };
        SyncCollapsedHeader();

        sidebar.Header = headerStack;

        // 底部：设置入口。
        // 注意：Arc.Sidebar.Footer 是通用内容槽，不走 Sections/ItemInvoked；
        // 放 SidebarItem 数据对象会变成点不动的死项，必须放可点击的 Button 并直接回调 onSelect(SettingsKey)。
        var settingsButton = BuildSettingsFooterButton(
            isSelected: string.Equals(selectedKey, SettingsKey, StringComparison.Ordinal),
            onClick: () =>
            {
                sidebar.SelectedKey = null;
                onSelect(SettingsKey);
            });
        sidebar.Footer = settingsButton;
        sidebar.PropertyChanged += (_, ev) =>
        {
            if (ev.Property == Sidebar.SelectedKeyProperty
                && sidebar.SelectedKey is { Length: > 0 } nextKey
                && !string.Equals(nextKey, SettingsKey, StringComparison.Ordinal))
            {
                settingsButton.Variant = ButtonVariant.Ghost;
            }
        };

        // 导航项：dsh 有「插件 / 自动化任务 / 更多」三项，在会话列表之前。
        // 它们不是会话，是全局入口，所以单列一个分区。
        var nav = new SidebarSection
        {
            Header = null,          // 无标题：dsh 的这三项直接跟在品牌行下方
            IsCollapsible = false,
        };

        nav.Items.Add(MakeItem(PluginsKey, "插件",
            TKCode.Arc.Icons.Lucide.LucideIconKind.Blocks));
        nav.Items.Add(MakeItem(TasksKey, "自动化任务",
            TKCode.Arc.Icons.Lucide.LucideIconKind.Clock));

        // 对齐 DSH：按插件真实声明的槽位分流入口：
        // - dsh-context 保留左侧「上下文洞察」跨会话入口（同时在会话顶栏挂「上下文」Tab）；
        // - 声明了 conversation.view 槽位的插件（如 dsh-image-gen →「画廊」）直接挂到会话左上角 Tabs，不再误塞进左侧边栏；
        // - 仅声明独立全局页/路由的插件（如 dsh-media-desk）保留在左侧导航，优先使用其 sidebar.panellist 本地化标签。
        if (activeDshBundles is { Count: > 0 })
        {
            foreach (var bundle in activeDshBundles)
            {
                if (!bundle.Enabled || bundle.Status is not ("active" or "client-ui-skipped"))
                    continue;

                if (string.Equals(bundle.Name, "dsh-context", StringComparison.OrdinalIgnoreCase))
                {
                    nav.Items.Add(MakeItem(ContextInsightsKey, "上下文洞察",
                        TKCode.Arc.Icons.Lucide.LucideIconKind.Layers));
                    continue;
                }

                var hasConversationView = bundle.ClientSlots?.Any(s =>
                    string.Equals(s.SlotName, "conversation.view", StringComparison.Ordinal)) == true;
                if (hasConversationView)
                    continue;

                if (bundle.HasClientBundle || bundle.RouteCount > 0 || bundle.ProjectionCount > 0)
                {
                    var sidebarSlot = bundle.ClientSlots?.FirstOrDefault(s =>
                        string.Equals(s.SlotName, "sidebar.panellist", StringComparison.Ordinal));
                    var label = !string.IsNullOrWhiteSpace(sidebarSlot?.Label)
                        ? sidebarSlot!.Label!
                        : (string.IsNullOrWhiteSpace(bundle.Title) ? bundle.Name : bundle.Title);
                    if (string.Equals(label, "dsh-media-desk", StringComparison.OrdinalIgnoreCase))
                        label = "自媒体工作台";
                    var paren = label.IndexOf(" (", StringComparison.Ordinal);
                    if (paren > 0) label = label[..paren].Trim();
                    nav.Items.Add(MakeItem(DshBundleKeyPrefix + bundle.Name, label,
                        TKCode.Arc.Icons.Lucide.LucideIconKind.Package));
                }
            }
        }

        // 「更多」是动作项而非页面，设 IsAction=true：触发 ItemInvoked 但不抢走当前选中态。
        nav.Items.Add(MakeItem(MoreKey, "更多",
            TKCode.Arc.Icons.Lucide.LucideIconKind.LayoutGrid, isAction: true));

        sidebar.Sections.Add(nav);

        var workspaceSection = new SidebarSection
        {
            Header = SectionHeaderTitleFor(workspaceOwner),
            IsCollapsible = false,
            IsExpanded = true,
        };

        var searchState = new InlineSearchRuntime(
            sidebar,
            workspaceSection,
            sessions,
            connectionDetail,
            selectedKey,
            onSelect,
            workspaceOwner,
            contextMenus,
            search);

        // 对齐 DSH WorkspaceBrowser.tsx：在「工作区 / 会话」分区标题右侧放置内联展开搜索 + 视图选项 + 添加工作区
        sidebar.SectionHeaderTrailingTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<object>(
            sectionObj => ReferenceEquals(sectionObj, workspaceSection),
            (_, _) => searchState.BuildHeaderTrailingControl());

        searchState.PopulateNormalItems();
        sidebar.Sections.Add(workspaceSection);

        // 用 Arc 1.3.2 的 ItemInvoked 事件：点击已选中项也会触发
        sidebar.ItemInvoked += (_, e) =>
        {
            if (e.Item?.Key is not { Length: > 0 } key) return;
            if (key.StartsWith("__ws:", StringComparison.Ordinal))
                return;
            if (key.StartsWith(WorkspaceExpandPrefix, StringComparison.Ordinal))
            {
                search.SetWorkspaceExpanded(key[WorkspaceExpandPrefix.Length..], true);
                searchState.PopulateNormalItems();
                return;
            }
            if (key.StartsWith(WorkspaceCollapsePrefix, StringComparison.Ordinal))
            {
                search.SetWorkspaceExpanded(key[WorkspaceCollapsePrefix.Length..], false);
                searchState.PopulateNormalItems();
                return;
            }
            if (key == ResetArchivedFilterKey)
            {
                workspaceOwner?.SetArchivedFilter(ArchivedFilter.Default);
                search.EmitResetArchivedFilter();
                return;
            }
            if (key.StartsWith("__", StringComparison.Ordinal)
                && key is not (SettingsKey or PluginsKey or TasksKey or MoreKey or NewSessionKey)
                && !key.StartsWith(DshBundleKeyPrefix, StringComparison.Ordinal))
            {
                return;
            }

            // DSH 契约：点击已归档会话时不打开，弹提示让用户先取消归档
            if (workspaceOwner is not null && workspaceOwner.IsArchived(key))
            {
                search.EmitArchivedBlocked(key);
                return;
            }

            if (searchState.IsExpanded && !key.StartsWith("__", StringComparison.Ordinal))
                searchState.SetExpanded(false);

            if (!e.Item.IsAction)
                settingsButton.Variant = ButtonVariant.Ghost;
            onSelect(key);
        };

        return sidebar;
    }

    /// <summary>根据当前分组方式返回分区标题：按工作区/按工作区树显示「工作区」，单列表显示「会话」（对齐 DSH locales.ts）。</summary>
    public static string SectionHeaderTitleFor(WorkspacePickerOwner? workspaceOwner) =>
        workspaceOwner?.ListMode == SessionListMode.Flat ? "会话" : "工作区";

    /// <summary>
    /// 构建 1:1 对齐 DSH <c>ViewOptionsMenu</c> 的「视图选项」三段菜单
    /// （分组方式：按工作区 / 按工作区树 / 单列表；排序方式：手动排序 / 最近更新；筛选会话：隐藏已归档 / 全部对话（显示已归档） / 仅显示已归档）。
    /// </summary>
    public static IReadOnlyList<DshPopupSurface.ActionMenuEntry> BuildViewOptionsMenuEntries(
        WorkspacePickerOwner workspaceOwner)
    {
        ArgumentNullException.ThrowIfNull(workspaceOwner);

        var mode = workspaceOwner.ListMode;
        var order = workspaceOwner.OrderBy;
        var filter = workspaceOwner.ArchivedFilter;

        return
        [
            new("分组方式", IsSectionLabel: true),
            new("按工作区", () => workspaceOwner.SetListMode(SessionListMode.Grouped),
                IsChecked: mode == SessionListMode.Grouped,
                Icon: LucideIconKind.Folder),
            new("按工作区树", () => workspaceOwner.SetListMode(SessionListMode.WorkspaceTree),
                IsChecked: mode == SessionListMode.WorkspaceTree,
                Icon: LucideIconKind.FolderTree),
            new("单列表", () => workspaceOwner.SetListMode(SessionListMode.Flat),
                IsChecked: mode == SessionListMode.Flat,
                Icon: LucideIconKind.List),
            new(string.Empty, IsSeparator: true),
            new("排序方式", IsSectionLabel: true),
            new("手动排序", () => workspaceOwner.SetOrderBy(SessionOrderBy.Manual),
                IsChecked: order == SessionOrderBy.Manual,
                Icon: LucideIconKind.ChevronsUpDown),
            new("最近更新", () => workspaceOwner.SetOrderBy(SessionOrderBy.Updated),
                IsChecked: order == SessionOrderBy.Updated,
                Icon: LucideIconKind.Clock),
            new(string.Empty, IsSeparator: true),
            new("筛选会话", IsSectionLabel: true),
            new("隐藏已归档", () => workspaceOwner.SetArchivedFilter(ArchivedFilter.Default),
                IsChecked: filter == ArchivedFilter.Default,
                Icon: LucideIconKind.Archive),
            new("全部对话（显示已归档）", () => workspaceOwner.SetArchivedFilter(ArchivedFilter.Show),
                IsChecked: filter == ArchivedFilter.Show,
                Icon: LucideIconKind.ListFilter),
            new("仅显示已归档", () => workspaceOwner.SetArchivedFilter(ArchivedFilter.Only),
                IsChecked: filter == ArchivedFilter.Only,
                Icon: LucideIconKind.ArchiveRestore),
        ];
    }

    private sealed class InlineSearchRuntime
    {
        private readonly Sidebar _sidebar;
        private readonly SidebarSection _section;
        private readonly IReadOnlyList<SessionSummary>? _sessions;
        private readonly string? _connectionDetail;
        private readonly string? _selectedKey;
        private readonly Action<string> _onSelect;
        private readonly WorkspacePickerOwner? _workspaceOwner;
        private readonly ContextMenuRegistry? _contextMenus;
        private readonly SidebarWorkspaceSearchController _controller;
        private readonly DispatcherTimer _debounceTimer;

        private string _normalHeader;
        private string _query = string.Empty;
        private bool _hostPending;
        private IReadOnlyList<SessionSearchHit> _hostHits = [];
        private bool _hostHasMore;

        private const double CollapsedSearchWidth = 24;
        private const double CollapsedSearchHeight = 24;
        private const double ExpandedSearchHeight = 30;
        private const double TrailingClusterExpandedWidth = 48;

        private Border? _trailingCluster;
        private TranslateTransform? _trailingSlide;
        private Border? _searchPill;
        private TextBox? _searchInput;
        private Avalonia.Controls.Button? _clearButton;
        private TextBlock? _sectionTitleBlock;
        private TranslateTransform? _titleSlide;

        public bool IsExpanded { get; private set; }

        public InlineSearchRuntime(
            Sidebar sidebar,
            SidebarSection section,
            IReadOnlyList<SessionSummary>? sessions,
            string? connectionDetail,
            string? selectedKey,
            Action<string> onSelect,
            WorkspacePickerOwner? workspaceOwner,
            ContextMenuRegistry? contextMenus,
            SidebarWorkspaceSearchController controller)
        {
            _sidebar = sidebar;
            _section = section;
            _sessions = sessions;
            _connectionDetail = connectionDetail;
            _selectedKey = selectedKey;
            _onSelect = onSelect;
            _workspaceOwner = workspaceOwner;
            _contextMenus = contextMenus;
            _controller = controller;
            _normalHeader = SectionHeaderTitleFor(workspaceOwner);

            _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _debounceTimer.Tick += (_, _) =>
            {
                _debounceTimer.Stop();
                var trimmed = _query.Trim();
                if (trimmed.Length == 0) return;
                _controller.EmitHostSearch(trimmed);
            };

            _controller.Bind(ApplyHostSearchResults, expanded => SetExpanded(expanded));
        }

        public Control BuildHeaderTrailingControl()
        {
            var ease = new CubicEaseInOut();
            var motionDuration = TimeSpan.FromMilliseconds(180);
            var fadeDuration = TimeSpan.FromMilliseconds(120);

            var searchBtn = MakeSidebarHeaderActionButton(
                "SidebarWorkspaceSearchButton",
                LucideIconKind.Search,
                "搜索会话",
                _ =>
                {
                    if (!IsExpanded)
                        SetExpanded(true);
                    else
                        _searchInput?.Focus();
                });
            searchBtn.Width = CollapsedSearchWidth;
            searchBtn.Height = CollapsedSearchHeight;
            searchBtn.VerticalAlignment = VerticalAlignment.Center;

            var optionsBtn = MakeSidebarHeaderActionButton(
                "SidebarWorkspaceViewOptionsButton",
                LucideIconKind.SlidersHorizontal,
                "视图选项",
                anchor =>
                {
                    if (_workspaceOwner is null) return;
                    var entries = BuildViewOptionsMenuEntries(_workspaceOwner);
                    var flyout = DshPopupSurface.CreateActionMenuFlyout(
                        entries, PlacementMode.BottomEdgeAlignedRight, minWidth: 204);
                    flyout.ShowAt(anchor);
                });

            var addBtn = MakeSidebarHeaderActionButton(
                "SidebarWorkspaceAddButton",
                LucideIconKind.FolderPlus,
                "添加工作区",
                _ => _workspaceOwner?.RequestDirectoryFlow(WorkspacePickerSurface.NewSession));

            _trailingSlide = new TranslateTransform(0, 0)
            {
                Transitions =
                [
                    new DoubleTransition { Property = TranslateTransform.XProperty, Duration = motionDuration, Easing = ease },
                ],
            };

            _trailingCluster = new Border
            {
                Width = TrailingClusterExpandedWidth,
                Opacity = 1,
                ClipToBounds = true,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = _trailingSlide,
                Transitions =
                [
                    new DoubleTransition { Property = Layoutable.WidthProperty, Duration = motionDuration, Easing = ease },
                    new DoubleTransition { Property = Visual.OpacityProperty, Duration = fadeDuration, Easing = ease },
                ],
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 2,
                    Margin = new Thickness(2, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { optionsBtn, addBtn },
                },
            };

            _searchInput = new TextBox
            {
                PlaceholderText = "搜索会话名称",
                FontSize = 12.5,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(2, 4, 0, 4),
                MinWidth = 0,
                MinHeight = 24,
                Opacity = 0,
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Transitions =
                [
                    new DoubleTransition { Property = Visual.OpacityProperty, Duration = fadeDuration, Easing = ease },
                ],
            };
            DshTheme.Bind(_searchInput, TextBox.ForegroundProperty, () => DshTheme.LabelPrimary);
            AutomationProperties.SetAutomationId(_searchInput, "SidebarWorkspaceSearchInput");
            AutomationProperties.SetName(_searchInput, "搜索会话名称");

            var clearIcon = new LucideIcon
            {
                Kind = LucideIconKind.X,
                Size = 12,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            DshTheme.Bind(clearIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

            _clearButton = new Avalonia.Controls.Button
            {
                Content = clearIcon,
                Width = 22,
                Height = 22,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(5),
                Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 3, 0),
                Opacity = 0,
                IsHitTestVisible = false,
                Transitions =
                [
                    new DoubleTransition { Property = Visual.OpacityProperty, Duration = fadeDuration, Easing = ease },
                ],
            };
            ToolTip.SetTip(_clearButton, "清除搜索");
            AutomationProperties.SetAutomationId(_clearButton, "SidebarWorkspaceSearchClearButton");
            AutomationProperties.SetName(_clearButton, "清除搜索");
            _clearButton.Click += (_, _) =>
            {
                if (!string.IsNullOrEmpty(_searchInput.Text))
                {
                    _searchInput.Text = string.Empty;
                    _searchInput.Focus();
                }
                else
                {
                    SetExpanded(false);
                }
            };

            var pillGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions($"{CollapsedSearchWidth},*,Auto"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(searchBtn, 0);
            Grid.SetColumn(_searchInput, 1);
            Grid.SetColumn(_clearButton, 2);
            pillGrid.Children.Add(searchBtn);
            pillGrid.Children.Add(_searchInput);
            pillGrid.Children.Add(_clearButton);

            _searchPill = new Border
            {
                Width = CollapsedSearchWidth,
                Height = CollapsedSearchHeight,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(0.75),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                ClipToBounds = true,
                VerticalAlignment = VerticalAlignment.Center,
                Transitions =
                [
                    new DoubleTransition { Property = Layoutable.WidthProperty, Duration = motionDuration, Easing = ease },
                    new DoubleTransition { Property = Layoutable.HeightProperty, Duration = motionDuration, Easing = ease },
                    new BrushTransition { Property = Border.BackgroundProperty, Duration = motionDuration, Easing = ease },
                    new BrushTransition { Property = Border.BorderBrushProperty, Duration = motionDuration, Easing = ease },
                ],
                Child = pillGrid,
            };
            DshTheme.Bind(_searchPill, ApplyPillSurface);
            AutomationProperties.SetAutomationId(_searchPill, "SidebarWorkspaceSearchPill");

            _sidebar.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.BoundsProperty && IsExpanded && _searchPill is not null)
                    _searchPill.Width = ComputeExpandedPillWidth();
            };

            _searchInput.TextChanged += (_, _) => OnQueryChanged(_searchInput.Text ?? string.Empty);
            _searchInput.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    SetExpanded(false);
                }
                else if (e.Key is Key.Up or Key.Down or Key.Home or Key.End or Key.Enter)
                {
                    // 阻止按键冒泡到 Sidebar.OnKeyDown 抢走搜索框焦点
                    e.Handled = true;
                }
            };
            _searchInput.LostFocus += (_, _) =>
            {
                // 对齐 DSH：搜索词为空且失焦时自动收起搜索框，恢复标题与操作按钮
                if (IsExpanded && string.IsNullOrWhiteSpace(_query) && _clearButton?.IsPointerOver != true)
                    SetExpanded(false);
            };

            var host = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 0,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _searchPill, _trailingCluster },
            };

            // 挂载后捕获同行的「工作区 / 会话」标题 TextBlock，赋予 1:1 DSH 的淡出 + 左移 -4px 过渡
            host.AttachedToVisualTree += (_, _) =>
            {
                var headerControl = host.GetVisualAncestors()
                    .OfType<TemplatedControl>()
                    .FirstOrDefault(a => string.Equals(a.GetType().Name, "SidebarSectionHeader", StringComparison.Ordinal));
                if (headerControl is null)
                    return;
                var titleTb = headerControl.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .FirstOrDefault(tb => !host.IsVisualAncestorOf(tb));
                if (titleTb is null || ReferenceEquals(titleTb, _sectionTitleBlock))
                    return;

                _sectionTitleBlock = titleTb;
                _titleSlide = new TranslateTransform(IsExpanded ? -4 : 0, 0)
                {
                    Transitions =
                    [
                        new DoubleTransition { Property = TranslateTransform.XProperty, Duration = motionDuration, Easing = ease },
                    ],
                };
                titleTb.RenderTransform = _titleSlide;
                titleTb.Transitions =
                [
                    new DoubleTransition { Property = Visual.OpacityProperty, Duration = fadeDuration, Easing = ease },
                    new DoubleTransition { Property = Layoutable.MaxWidthProperty, Duration = motionDuration, Easing = ease },
                ];
                titleTb.Opacity = IsExpanded ? 0 : 1;
                titleTb.MaxWidth = IsExpanded ? 0 : 120;
            };

            if (_controller.IsExpanded)
            {
                SetExpanded(true, restoreQuery: _controller.Query);
            }

            return host;
        }

        private void ApplyPillSurface()
        {
            if (_searchPill is null) return;
            _searchPill.Background = IsExpanded ? DshTheme.Brush(DshTheme.Layer2) : Brushes.Transparent;
            _searchPill.BorderBrush = IsExpanded ? DshTheme.Brush(DshTheme.BorderL4) : Brushes.Transparent;
        }

        private double ComputeExpandedPillWidth()
        {
            var sidebarW = _sidebar.Bounds.Width > 80 ? _sidebar.Bounds.Width : Columns.SidebarDefault;
            return Math.Clamp(sidebarW - 48, 168, 280);
        }

        public void SetExpanded(bool expanded, string? restoreQuery = null)
        {
            IsExpanded = expanded;
            if (!expanded)
            {
                _debounceTimer.Stop();
                _query = string.Empty;
                _hostPending = false;
                _hostHits = [];
                _hostHasMore = false;
                if (_searchInput is not null && !string.IsNullOrEmpty(_searchInput.Text))
                    _searchInput.Text = string.Empty;

                // 1:1 DSH 收起过渡：搜索框平滑缩回放大镜图标，右侧按钮与左侧标题同步滑回
                if (_searchPill is not null)
                {
                    _searchPill.Width = CollapsedSearchWidth;
                    _searchPill.Height = CollapsedSearchHeight;
                }
                ApplyPillSurface();
                if (_searchInput is not null)
                {
                    _searchInput.Opacity = 0;
                    _searchInput.IsHitTestVisible = false;
                }
                if (_clearButton is not null)
                {
                    _clearButton.Opacity = 0;
                    _clearButton.IsHitTestVisible = false;
                }
                if (_trailingCluster is not null)
                {
                    _trailingCluster.Width = TrailingClusterExpandedWidth;
                    _trailingCluster.Opacity = 1;
                    _trailingCluster.IsHitTestVisible = true;
                }
                if (_trailingSlide is not null)
                    _trailingSlide.X = 0;
                if (_sectionTitleBlock is not null)
                {
                    _sectionTitleBlock.Opacity = 1;
                    _sectionTitleBlock.MaxWidth = 120;
                }
                if (_titleSlide is not null)
                    _titleSlide.X = 0;
                _section.Header = _normalHeader;

                _controller.NotifyState(false, string.Empty);
                PopulateNormalItems();
                return;
            }

            // 1:1 DSH 展开过渡（180ms CubicEaseInOut）：
            // 左侧标题淡出并左移 -4px、右侧 [视图选项][添加工作区] 折叠宽度并右移 +4px、
            // 搜索按钮自身平滑向左拉展为通栏圆角搜索输入框并淡入输入区与清除按钮
            if (_sectionTitleBlock is not null)
            {
                _sectionTitleBlock.Opacity = 0;
                _sectionTitleBlock.MaxWidth = 0;
            }
            if (_titleSlide is not null)
                _titleSlide.X = -4;
            if (_trailingCluster is not null)
            {
                _trailingCluster.Width = 0;
                _trailingCluster.Opacity = 0;
                _trailingCluster.IsHitTestVisible = false;
            }
            if (_trailingSlide is not null)
                _trailingSlide.X = 4;
            if (_searchPill is not null)
            {
                _searchPill.Width = ComputeExpandedPillWidth();
                _searchPill.Height = ExpandedSearchHeight;
            }
            ApplyPillSurface();
            if (_searchInput is not null)
            {
                _searchInput.Opacity = 1;
                _searchInput.IsHitTestVisible = true;
                if (restoreQuery is not null)
                    _searchInput.Text = restoreQuery;
            }
            if (_clearButton is not null)
            {
                _clearButton.Opacity = 1;
                _clearButton.IsHitTestVisible = true;
            }

            _controller.NotifyState(true, _query);
            Dispatcher.UIThread.Post(() =>
            {
                _searchInput?.Focus();
                if (_searchInput is not null)
                    _searchInput.CaretIndex = _searchInput.Text?.Length ?? 0;
            });
            if (!string.IsNullOrWhiteSpace(_query))
                PopulateSearchItems();
        }

        private void OnQueryChanged(string text)
        {
            _query = text;
            _controller.NotifyState(IsExpanded, _query);
            var trimmed = text.Trim();
            if (trimmed.Length == 0)
            {
                _debounceTimer.Stop();
                _hostPending = false;
                _hostHits = [];
                _hostHasMore = false;
                PopulateNormalItems();
                return;
            }

            _hostPending = true;
            _hostHits = [];
            _hostHasMore = false;
            PopulateSearchItems();

            _debounceTimer.Stop();
            _debounceTimer.Start();
        }

        private void ApplyHostSearchResults(string query, IReadOnlyList<SessionSearchHit> hits, bool hasMore)
        {
            if (!IsExpanded || !string.Equals(query.Trim(), _query.Trim(), StringComparison.OrdinalIgnoreCase))
                return;

            _hostPending = false;
            _hostHits = hits;
            _hostHasMore = hasMore;
            PopulateSearchItems();
        }

        private void PopulateSearchItems()
        {
            _section.Items.Clear();
            var sessions = _sessions ?? [];
            var result = WorkspaceCatalog.MergeSearchResults(
                sessions,
                _query,
                _hostHits,
                _hostHasMore,
                archivedFilter: _workspaceOwner?.ArchivedFilter ?? ArchivedFilter.Default,
                archivedIds: _workspaceOwner?.ArchivedSet,
                limit: 20);

            if (result.Items.Count == 0)
            {
                _section.Items.Add(new SidebarItem
                {
                    Key = "__search_empty",
                    Label = _hostPending ? "正在搜索会话历史…" : "无匹配会话",
                    IsEnabled = false,
                });
                return;
            }

            foreach (var hit in result.Items)
            {
                var baseTitle = string.IsNullOrWhiteSpace(hit.Session.Title) ? "未命名" : hit.Session.Title;
                var label = string.IsNullOrWhiteSpace(hit.Snippet)
                    ? baseTitle
                    : $"{baseTitle} · {hit.Snippet}";
                var item = new SidebarItem
                {
                    Key = hit.Session.Id,
                    Label = label,
                    Badge = hit.IsArchived ? "已归档" : hit.WorkspaceLabel,
                    IsUnread = hit.Session.HasPendingApproval,
                    TrailingIcon = BuildSessionTrailingControl(
                        hit.Session,
                        isPinned: false,
                        isArchived: hit.IsArchived,
                        showRestingTime: false,
                        workspaceOwner: _workspaceOwner,
                        menus: _contextMenus),
                    Icon = hit.IsArchived
                        ? MakeSubtleIcon(LucideIconKind.Archive)
                        : null,
                };
                _section.Items.Add(item);
            }

            if (_hostPending)
            {
                _section.Items.Add(new SidebarItem
                {
                    Key = "__search_pending",
                    Label = "正在搜索会话历史…",
                    IsEnabled = false,
                });
            }
            else if (result.HasMore)
            {
                _section.Items.Add(new SidebarItem
                {
                    Key = "__search_more",
                    Label = $"仅显示前 {result.Items.Count} 条结果，请缩小搜索范围。",
                    IsEnabled = false,
                });
            }
        }

        public void PopulateNormalItems()
        {
            _section.Items.Clear();

            if (_sessions is null)
            {
                _section.Items.Add(new SidebarItem
                {
                    Key = "__offline",
                    Label = _connectionDetail ?? "引擎未连接",
                    IsEnabled = false,
                });
                return;
            }

            var mode = _workspaceOwner?.ListMode ?? SessionListMode.Grouped;
            var orderBy = _workspaceOwner?.OrderBy ?? SessionOrderBy.Updated;
            var archivedFilter = _workspaceOwner?.ArchivedFilter ?? ArchivedFilter.Default;
            var pinnedIds = _workspaceOwner?.PinnedSet;
            var archivedIds = _workspaceOwner?.ArchivedSet;
            var manualOrder = _workspaceOwner?.ManualSessionOrder;
            var knownWorkspaces = _workspaceOwner?.RecentWorkspaces;
            var workspaceTitles = _workspaceOwner?.WorkspaceTitles;
            var deletedWorkspaces = _workspaceOwner?.DeletedWorkspaces;

            if (mode == SessionListMode.Flat)
            {
                var flatSessions = WorkspaceCatalog.FlattenSessions(
                    _sessions, orderBy, archivedFilter, pinnedIds, archivedIds, manualOrder);

                if (flatSessions.Count == 0)
                {
                    AppendEmptyStateItems(_section, archivedFilter);
                    return;
                }

                var multiWorkspace = flatSessions
                    .Select(s => WorkspaceCatalog.NormalizePath(s.Workspace))
                    .Where(p => p.Length > 0)
                    .Distinct(WorkspaceCatalog.PathComparer)
                    .Skip(1)
                    .Any();

                foreach (var s in flatSessions)
                    _section.Items.Add(MakeSessionItem(s, multiWorkspace, pinnedIds, archivedIds, _workspaceOwner, _contextMenus));
                return;
            }

            if (mode == SessionListMode.WorkspaceTree)
            {
                var treeNodes = WorkspaceCatalog.BuildWorkspaceTree(
                    _sessions,
                    _workspaceOwner?.ActiveWorkspace,
                    knownWorkspaces,
                    orderBy,
                    archivedFilter,
                    pinnedIds,
                    archivedIds,
                    manualOrder,
                    workspaceTitles,
                    deletedWorkspaces);

                if (treeNodes.Count == 0)
                {
                    AppendEmptyStateItems(_section, archivedFilter);
                    return;
                }

                foreach (var node in treeNodes)
                    _section.Items.Add(BuildWorkspaceTreeItem(node, pinnedIds, archivedIds, _contextMenus));
                return;
            }

            // 按工作区分组模式（1:1 对齐 DSH：包含已登记但尚无会话的工作区文件夹）
            var groups = WorkspaceCatalog.GroupSessions(
                _sessions,
                _workspaceOwner?.ActiveWorkspace,
                knownWorkspaces,
                orderBy,
                archivedFilter,
                pinnedIds,
                archivedIds,
                manualOrder,
                workspaceTitles,
                deletedWorkspaces);

            if (groups.Count == 0)
            {
                if (archivedFilter == ArchivedFilter.Only)
                {
                    AppendEmptyStateItems(_section, archivedFilter);
                    return;
                }

                var activePath = _workspaceOwner?.ActiveWorkspace;
                var activeLabel = string.IsNullOrWhiteSpace(activePath)
                    ? WorkspaceCatalog.DefaultWorkspaceDisplayName
                    : _workspaceOwner!.DisplayNameOf(activePath);
                var wsFolder = MakeWorkspaceFolderItem(activePath ?? string.Empty, activeLabel, _workspaceOwner, _onSelect, _contextMenus);
                wsFolder.Items.Add(new SidebarItem
                {
                    Key = "__empty",
                    Label = "暂无会话",
                    IsEnabled = false,
                });
                _section.Items.Add(wsFolder);
                return;
            }

            foreach (var group in groups)
            {
                var folderItem = MakeWorkspaceFolderItem(group.WorkspacePath, group.DisplayName, _workspaceOwner, _onSelect, _contextMenus);
                if (group.Sessions.Count == 0)
                {
                    folderItem.Items.Add(new SidebarItem
                    {
                        Key = $"__empty:{group.WorkspacePath}",
                        Label = "暂无会话",
                        IsEnabled = false,
                    });
                }
                else
                {
                    AppendWatermarkedSessions(
                        folderItem, group.WorkspacePath, group.Sessions, pinnedIds, archivedIds);
                }

                _section.Items.Add(folderItem);
            }
        }

        private void AppendWatermarkedSessions(
            SidebarItem folderItem,
            string workspacePath,
            IReadOnlyList<SessionSummary> sessions,
            IReadOnlySet<string>? pinnedIds,
            IReadOnlySet<string>? archivedIds)
        {
            var expanded = _controller.IsWorkspaceExpanded(workspacePath);
            var overLimit = sessions.Count > WorkspaceSessionWatermark;
            if (!overLimit || expanded)
            {
                foreach (var s in sessions)
                    folderItem.Items.Add(MakeSessionItem(s, includeWorkspacePrefix: false, pinnedIds, archivedIds, _workspaceOwner, _contextMenus));
                if (overLimit)
                {
                    folderItem.Items.Add(new SidebarItem
                    {
                        Key = WorkspaceCollapsePrefix + workspacePath,
                        Label = "收起",
                        IsAction = true,
                        Icon = MakeSubtleIcon(LucideIconKind.ChevronUp),
                    });
                }
                return;
            }

            var visible = new List<SessionSummary>(WorkspaceSessionWatermark);
            for (var i = 0; i < WorkspaceSessionWatermark; i++)
                visible.Add(sessions[i]);

            // 若当前选中会话超出水位线，始终保留可见（避免选中项凭空消失）
            if (!string.IsNullOrWhiteSpace(_selectedKey)
                && !visible.Any(s => string.Equals(s.Id, _selectedKey, StringComparison.Ordinal))
                && sessions.FirstOrDefault(s => string.Equals(s.Id, _selectedKey, StringComparison.Ordinal)) is { } activeHidden)
            {
                visible[^1] = activeHidden;
            }

            foreach (var s in visible)
                folderItem.Items.Add(MakeSessionItem(s, includeWorkspacePrefix: false, pinnedIds, archivedIds, _workspaceOwner, _contextMenus));

            var hiddenCount = sessions.Count - visible.Count;
            if (hiddenCount > 0)
            {
                folderItem.Items.Add(new SidebarItem
                {
                    Key = WorkspaceExpandPrefix + workspacePath,
                    Label = $"展开其余 {hiddenCount} 个会话",
                    IsAction = true,
                    Icon = MakeSubtleIcon(LucideIconKind.ChevronDown),
                });
            }
        }

        private SidebarItem BuildWorkspaceTreeItem(
            WorkspaceTreeNode node,
            IReadOnlySet<string>? pinnedIds,
            IReadOnlySet<string>? archivedIds,
            ContextMenuRegistry? contextMenus)
        {
            var folderItem = MakeWorkspaceFolderItem(node.WorkspacePath, node.DisplayName, _workspaceOwner, _onSelect, contextMenus);

            foreach (var child in node.Children)
                folderItem.Items.Add(BuildWorkspaceTreeItem(child, pinnedIds, archivedIds, contextMenus));

            if (node.Sessions.Count == 0 && node.Children.Count == 0)
            {
                folderItem.Items.Add(new SidebarItem
                {
                    Key = $"__empty:{node.WorkspacePath}",
                    Label = "暂无会话",
                    IsEnabled = false,
                });
            }
            else if (node.Sessions.Count > 0)
            {
                AppendWatermarkedSessions(folderItem, node.WorkspacePath, node.Sessions, pinnedIds, archivedIds);
            }

            return folderItem;
        }

        private static void AppendEmptyStateItems(SidebarSection section, ArchivedFilter filter)
        {
            if (filter == ArchivedFilter.Only)
            {
                section.Items.Add(new SidebarItem
                {
                    Key = "__empty_archived",
                    Label = "暂无已归档会话",
                    IsEnabled = false,
                });
                section.Items.Add(new SidebarItem
                {
                    Key = ResetArchivedFilterKey,
                    Label = "查看其他会话",
                    IsAction = true,
                    Icon = MakeSubtleIcon(LucideIconKind.ArrowLeft),
                });
                return;
            }

            section.Items.Add(new SidebarItem
            {
                Key = "__empty",
                Label = "暂无会话",
                IsEnabled = false,
            });
        }

        private static SidebarItem MakeSessionItem(
            SessionSummary s,
            bool includeWorkspacePrefix,
            IReadOnlySet<string>? pinnedIds,
            IReadOnlySet<string>? archivedIds,
            WorkspacePickerOwner? workspaceOwner,
            ContextMenuRegistry? contextMenus)
        {
            var title = string.IsNullOrWhiteSpace(s.Title) ? "未命名" : s.Title;
            var wsTag = includeWorkspacePrefix && !string.IsNullOrWhiteSpace(s.Workspace)
                ? $"[{WorkspaceCatalog.DisplayNameOf(s.Workspace, workspaceOwner?.WorkspaceTitles)}] "
                : string.Empty;
            var isArchived = archivedIds is not null && archivedIds.Contains(s.Id);
            var isPinned = !isArchived && pinnedIds is not null && pinnedIds.Contains(s.Id);

            return new SidebarItem
            {
                TrailingIcon = BuildSessionTrailingControl(
                    s,
                    isPinned: isPinned,
                    isArchived: isArchived,
                    showRestingTime: !isArchived,
                    workspaceOwner: workspaceOwner,
                    menus: contextMenus),
                Key = s.Id,
                Label = $"{wsTag}{title}",
                // 1:1 对齐 DSH Rows.module.css：非归档行的时间戳与置顶标放进 TrailingIcon 以便悬停时平滑替换为 […][归档][置顶]；
                // 已归档行保留「已归档」徽标并在悬停时临时隐去
                Badge = isArchived ? "已归档" : null,
                IsUnread = !isArchived && s.HasPendingApproval,
                Icon = isArchived ? MakeSubtleIcon(LucideIconKind.Archive) : null,
            };
        }

        private static LucideIcon MakeSubtleIcon(LucideIconKind kind)
        {
            var icon = new LucideIcon
            {
                Kind = kind,
                Size = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);
            return icon;
        }
    }

    private static SidebarItem MakeWorkspaceFolderItem(
        string workspacePath,
        string displayName,
        WorkspacePickerOwner? workspaceOwner = null,
        Action<string>? onSelect = null,
        ContextMenuRegistry? contextMenus = null)
    {
        var isRealWorkspace = !string.IsNullOrWhiteSpace(workspacePath) && workspacePath != "default";
        var folderIcon = new LucideIcon
        {
            Kind = isRealWorkspace ? LucideIconKind.FolderOpen : LucideIconKind.Folder,
            Size = 15,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(folderIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

        var folderItem = new SidebarItem
        {
            Key = $"__ws:{workspacePath}",
            Label = displayName,
            IsAction = true,
            IsExpanded = true,
            Icon = folderIcon,
        };

        var rowHovered = false;
        var menuOpen = false;
        void RefreshFolderGlyph()
        {
            if (rowHovered)
                folderIcon.Kind = folderItem.IsExpanded ? LucideIconKind.ChevronDown : LucideIconKind.ChevronRight;
            else
                folderIcon.Kind = folderItem.IsExpanded ? LucideIconKind.FolderOpen : LucideIconKind.Folder;
        }
        folderItem.PropertyChanged += (_, ev) =>
        {
            if (ev.Property == SidebarItem.IsExpandedProperty)
                RefreshFolderGlyph();
        };

        // 1:1 对齐 DSH ProjectRow (Rows.tsx:314-344)：
        // 所有工作区行均隐藏 Arc 右侧折叠箭头（改由左侧文件夹图标在悬停时切换为展开箭头）；
        // 仅真实工作区行在悬停/菜单展开时于行最右缘显示 [… 更多操作] + [📝 新会话] 并挂载完整右键菜单；
        // 「未分组」无真实后端工作区，不展示右侧按钮与工作区菜单。
        if (!isRealWorkspace)
        {
            folderItem.TrailingIcon = CreateSidebarRowRightSlotAnchor(
                rightSlot: null,
                hideChevron: true,
                onRowAttached: (row, _) =>
                {
                    row.PointerEntered += (_, _) =>
                    {
                        rowHovered = true;
                        RefreshFolderGlyph();
                    };
                    row.PointerExited += (_, _) =>
                    {
                        rowHovered = false;
                        RefreshFolderGlyph();
                    };
                });
            return folderItem;
        }

        var rowActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Opacity = 0,
            IsVisible = false,
            IsHitTestVisible = false,
        };
        DshMotion.AttachOpacityTransition(rowActions, DshMotion.Fast);

        TemplatedControl? attachedRow = null;
        var workspaceTooltip = $"{displayName}\n{AbbreviateHomePath(workspacePath)}";

        void SyncWorkspaceRowChrome()
        {
            var showActions = rowHovered || menuOpen;
            rowActions.IsVisible = showActions;
            rowActions.IsHitTestVisible = showActions;
            rowActions.Opacity = showActions ? 1 : 0;
            rowActions.Margin = showActions ? new Thickness(6, 0, 0, 0) : new Thickness(0);
            RefreshFolderGlyph();
            if (attachedRow is not null)
                ToolTip.SetTip(attachedRow, menuOpen ? null : workspaceTooltip);
        }

        if (contextMenus is not null)
        {
            var moreBtn = MakeRowHoverIconButton(
                LucideIconKind.Ellipsis,
                tooltip: $"工作区“{displayName}”的操作",
                automationName: $"工作区“{displayName}”的操作",
                automationId: "WorkspaceMoreButton");
            var capturedPath = workspacePath;
            var capturedName = displayName;
            moreBtn.Click += (_, e) =>
            {
                e.Handled = true;
                var target = new ContextMenuTarget(
                    ContextMenuSurfaces.SidebarWorkspace,
                    capturedPath,
                    capturedName,
                    IsDirectory: true);
                var flyout = BuildActionFlyoutFromRegistry(contextMenus, target, minWidth: 184);
                if (flyout is null) return;
                menuOpen = true;
                SyncWorkspaceRowChrome();
                flyout.Closed += (_, _) =>
                {
                    menuOpen = false;
                    rowHovered = attachedRow?.IsPointerOver == true;
                    SyncWorkspaceRowChrome();
                };
                flyout.ShowAt(moreBtn);
            };
            rowActions.Children.Add(moreBtn);
        }

        if (workspaceOwner is not null && onSelect is not null)
        {
            var shortcutHint = OperatingSystem.IsMacOS() ? "⌘N" : "Ctrl+N";
            var newBtn = MakeRowHoverIconButton(
                LucideIconKind.SquarePen,
                tooltip: $"新会话（{shortcutHint}）",
                automationName: $"在“{displayName}”中新建会话",
                automationId: "WorkspaceNewSessionButton");
            var capturedPath = workspacePath;
            newBtn.Click += (_, e) =>
            {
                e.Handled = true;
                folderItem.IsExpanded = true;
                workspaceOwner.SelectWorkspace(capturedPath);
                onSelect(NewSessionKey);
            };
            rowActions.Children.Add(newBtn);
        }

        folderItem.TrailingIcon = CreateSidebarRowRightSlotAnchor(
            rightSlot: rowActions.Children.Count > 0 ? rowActions : null,
            hideChevron: true,
            onRowAttached: (row, _) =>
            {
                attachedRow = row;
                ToolTip.SetTip(row, workspaceTooltip);
                row.PointerEntered += (_, _) =>
                {
                    rowHovered = true;
                    SyncWorkspaceRowChrome();
                };
                row.PointerExited += (_, _) =>
                {
                    rowHovered = false;
                    SyncWorkspaceRowChrome();
                };
                if (contextMenus is not null)
                {
                    var capturedPath = workspacePath;
                    var capturedName = displayName;
                    var menu = ContextMenuBuilder.Attach(
                        row,
                        contextMenus,
                        () => new ContextMenuTarget(
                            ContextMenuSurfaces.SidebarWorkspace,
                            capturedPath,
                            capturedName,
                            IsDirectory: true));
                    menu.Opened += (_, _) =>
                    {
                        menuOpen = true;
                        SyncWorkspaceRowChrome();
                    };
                    menu.Closed += (_, _) =>
                    {
                        menuOpen = false;
                        rowHovered = row.IsPointerOver;
                        SyncWorkspaceRowChrome();
                    };
                }
            });

        return folderItem;
    }

    private static readonly object SidebarRightSlotTag = new();

    /// <summary>
    /// 在 <see cref="SidebarItem.TrailingIcon"/> 放置零宽锚点，挂载到 <c>SidebarRow</c> 后
    /// 将 <paramref name="rightSlot"/> 放入模板 <c>PART_TextGroup</c> 的最右 <c>Auto</c> 列，
    /// 使静息时间与悬停按钮严格贴齐行右缘（1:1 对齐 DSH <c>.title { flex: 1 }</c> 布局），
    /// 彻底避免 <c>SidebarInlinePanel</c> 把按钮紧贴在短标题后面。
    /// </summary>
    private static Control CreateSidebarRowRightSlotAnchor(
        Control? rightSlot,
        bool hideChevron,
        Action<TemplatedControl, Control?>? onRowAttached = null)
    {
        var anchor = new Border
        {
            Width = 0,
            Height = 0,
            IsHitTestVisible = false,
            Tag = rightSlot,
        };

        TemplatedControl? wiredRow = null;
        anchor.AttachedToVisualTree += (_, _) =>
        {
            var row = anchor.FindAncestorOfType<TemplatedControl>();
            if (row is null) return;

            var inlineTrailing = anchor.GetVisualAncestors()
                .OfType<Control>()
                .FirstOrDefault(c => string.Equals(c.Name, "PART_Trailing", StringComparison.Ordinal));
            if (inlineTrailing is not null)
                inlineTrailing.IsVisible = false;

            var textGroup = row.GetVisualDescendants()
                .OfType<Grid>()
                .FirstOrDefault(g => string.Equals(g.Name, "PART_TextGroup", StringComparison.Ordinal));

            Control? badgeVisual = null;
            if (textGroup is not null)
            {
                badgeVisual = textGroup.Children
                    .OfType<Control>()
                    .FirstOrDefault(c => string.Equals(c.Name, "PART_Badge", StringComparison.Ordinal));

                var chevron = textGroup.Children
                    .OfType<Control>()
                    .FirstOrDefault(c => string.Equals(c.Name, "PART_Chevron", StringComparison.Ordinal));

                if (hideChevron && chevron is not null)
                {
                    chevron.IsVisible = false;
                    chevron.Width = 0;
                    chevron.MaxWidth = 0;
                    chevron.Margin = new Thickness(0);
                    chevron.Opacity = 0;
                    chevron.IsHitTestVisible = false;
                }

                if (rightSlot is not null)
                {
                    for (var i = textGroup.Children.Count - 1; i >= 0; i--)
                    {
                        if (ReferenceEquals(textGroup.Children[i].Tag, SidebarRightSlotTag)
                            && !ReferenceEquals(textGroup.Children[i], rightSlot))
                        {
                            textGroup.Children.RemoveAt(i);
                        }
                    }

                    int targetCol;
                    if (chevron is not null)
                    {
                        targetCol = Grid.GetColumn(chevron);
                    }
                    else
                    {
                        textGroup.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
                        targetCol = textGroup.ColumnDefinitions.Count - 1;
                    }

                    if (rightSlot.Parent is Panel oldParent && !ReferenceEquals(oldParent, textGroup))
                        oldParent.Children.Remove(rightSlot);

                    rightSlot.Tag = SidebarRightSlotTag;
                    rightSlot.HorizontalAlignment = HorizontalAlignment.Right;
                    rightSlot.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(rightSlot, targetCol);
                    if (!textGroup.Children.Contains(rightSlot))
                        textGroup.Children.Add(rightSlot);
                }
            }

            if (!ReferenceEquals(row, wiredRow))
            {
                wiredRow = row;
                onRowAttached?.Invoke(row, badgeVisual);
            }
        };

        anchor.DetachedFromVisualTree += (_, _) =>
        {
            if (rightSlot?.Parent is Panel parent)
                parent.Children.Remove(rightSlot);
        };

        return anchor;
    }

    private static Avalonia.Controls.Button MakeRowHoverIconButton(
        LucideIconKind iconKind,
        string tooltip,
        string automationName,
        string automationId,
        bool isActiveTint = false)
    {
        var icon = new LucideIcon
        {
            Kind = iconKind,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var hovered = false;
        void RefreshIcon() =>
            icon.Foreground = DshTheme.Brush(
                hovered
                    ? DshTheme.LabelPrimary
                    : isActiveTint ? DshTheme.LabelSecondary : DshTheme.LabelTertiary);
        DshTheme.Bind(icon, RefreshIcon);

        var btn = new Avalonia.Controls.Button
        {
            Theme = DshPopupSurface.MenuItemTheme,
            Width = 22,
            Height = 22,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = icon,
        };
        DshMotion.AttachHoverSurfaceTransition(btn);
        ToolTip.SetTip(btn, tooltip);
        AutomationProperties.SetName(btn, automationName);
        AutomationProperties.SetAutomationId(btn, automationId);
        btn.PointerEntered += (_, _) =>
        {
            hovered = true;
            RefreshIcon();
            btn.Background = DshTheme.Brush(DshTheme.InteractiveHover);
        };
        btn.PointerExited += (_, _) =>
        {
            hovered = false;
            RefreshIcon();
            btn.Background = Brushes.Transparent;
        };
        return btn;
    }

    private static Flyout? BuildActionFlyoutFromRegistry(
        ContextMenuRegistry registry,
        ContextMenuTarget target,
        double minWidth = 176)
    {
        var groups = registry.ResolveGroups(target);
        if (groups.Count == 0) return null;

        var entries = new List<DshPopupSurface.ActionMenuEntry>();
        for (var g = 0; g < groups.Count; g++)
        {
            if (g > 0)
                entries.Add(new DshPopupSurface.ActionMenuEntry(string.Empty, IsSeparator: true));
            foreach (var resolved in groups[g])
            {
                entries.Add(ToActionMenuEntry(resolved.Contribution, resolved.Enabled, target));
            }
        }

        return DshPopupSurface.CreateActionMenuFlyout(entries, PlacementMode.BottomEdgeAlignedRight, minWidth: minWidth);
    }

    private static DshPopupSurface.ActionMenuEntry ToActionMenuEntry(
        ContextMenuContribution contribution,
        bool isEnabled,
        ContextMenuTarget target)
    {
        var isDanger = contribution.IsDanger || string.Equals(contribution.Group, "danger", StringComparison.OrdinalIgnoreCase);
        var appImage = ContextMenuBuilder.ResolveAppIcon(contribution.IconKey);
        var iconKind = appImage is not null
            ? null
            : ContextMenuBuilder.ResolveIconKind(contribution.IconKey)
                ?? (contribution.IconKey?.StartsWith("app:", StringComparison.OrdinalIgnoreCase) == true
                    ? LucideIconKind.ArrowUpRight
                    : (LucideIconKind?)null);

        IReadOnlyList<DshPopupSurface.ActionMenuEntry>? subEntries = null;
        if (contribution.SubItemsProvider is not null)
        {
            try
            {
                var subs = contribution.SubItemsProvider(target);
                if (subs.Count > 0)
                {
                    subEntries = subs
                        .Select(s => ToActionMenuEntry(s, isEnabled && (s.IsEnabled?.Invoke(target) ?? true), target))
                        .ToArray();
                }
            }
            catch
            {
                // 隔离插件/本地探测异常
            }
        }

        return new DshPopupSurface.ActionMenuEntry(
            contribution.Label,
            subEntries is { Count: > 0 } ? null : () => ContextMenuRegistry.ExecuteSafely(contribution, target),
            IsDanger: isDanger,
            IsEnabled: isEnabled,
            Icon: iconKind,
            ImageIcon: appImage,
            SecondaryText: contribution.ShortcutText,
            SubItems: subEntries);
    }

    private static bool InvokeRegisteredContribution(
        ContextMenuRegistry? registry,
        ContextMenuTarget target,
        string contributionId)
    {
        if (registry is null) return false;
        var groups = registry.ResolveGroups(target);
        foreach (var group in groups)
        {
            foreach (var resolved in group)
            {
                if (resolved.Enabled
                    && string.Equals(resolved.Contribution.Id, contributionId, StringComparison.Ordinal))
                {
                    ContextMenuRegistry.ExecuteSafely(resolved.Contribution, target);
                    return true;
                }
            }
        }
        return false;
    }

    private static string AbbreviateHomePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home) && path.StartsWith(home, StringComparison.Ordinal))
        {
            var rest = path[home.Length..];
            if (rest.Length == 0 || rest[0] == Path.DirectorySeparatorChar || rest[0] == Path.AltDirectorySeparatorChar)
                return "~" + rest;
        }
        return path;
    }

    private static Control BuildSessionTrailingControl(
        SessionSummary session,
        bool isPinned,
        bool isArchived,
        bool showRestingTime,
        WorkspacePickerOwner? workspaceOwner,
        ContextMenuRegistry? menus)
    {
        var title = string.IsNullOrWhiteSpace(session.Title) ? "未命名" : session.Title;
        var metadata = string.IsNullOrWhiteSpace(session.Workspace)
            ? null
            : new Dictionary<string, string>(StringComparer.Ordinal) { ["cwd"] = session.Workspace };
        var target = new ContextMenuTarget(ContextMenuSurfaces.SidebarSession, session.Id, title, Metadata: metadata);

        // 1) 静息层（对齐 DSH Rows.tsx:736-745 rowResting：相对时间 + 已置顶图钉标记）
        var rowResting = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        if (showRestingTime)
        {
            var timeText = new TextBlock
            {
                Text = FormatRelative(session.UpdatedAt),
                FontSize = 11,
                FontFeatures = new FontFeatureCollection { new FontFeature { Tag = "tnum", Value = 1 } },
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(timeText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            rowResting.Children.Add(timeText);
        }
        if (isPinned && !isArchived)
        {
            var pinMarker = new LucideIcon
            {
                Kind = LucideIconKind.Pin,
                Size = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(pinMarker, LucideIcon.ForegroundProperty, () => DshTheme.LabelCaption);
            ToolTip.SetTip(pinMarker, "已置顶");
            AutomationProperties.SetName(pinMarker, "已置顶");
            rowResting.Children.Add(pinMarker);
        }
        rowResting.IsVisible = rowResting.Children.Count > 0;

        // 2) 悬停操作层（1:1 对齐 DSH Rows.tsx:750-761 + ArchiveSession.tsx + PinSession.tsx：
        //    [… 更多操作] [归档/取消归档] [置顶/取消置顶(归档行不显示)]）
        var rowActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Opacity = 0,
            IsVisible = false,
            IsHitTestVisible = false,
        };
        DshMotion.AttachOpacityTransition(rowActions, DshMotion.Fast);

        var rowHovered = false;
        var menuOpen = false;
        TemplatedControl? attachedRow = null;
        Control? badgeVisual = null;
        var badgeHasText = false;

        var hoverLines = new List<string> { title };
        if (!string.IsNullOrWhiteSpace(session.Workspace))
            hoverLines.Add(AbbreviateHomePath(session.Workspace));
        var statusSuffix = isArchived
            ? "已归档"
            : session.HasPendingApproval
                ? "等待审批"
                : isPinned
                    ? "已置顶"
                    : null;
        var timeLine = $"更新于 {FormatRelative(session.UpdatedAt)}" + (statusSuffix is null ? string.Empty : $" · {statusSuffix}");
        hoverLines.Add(timeLine);
        var sessionTooltip = string.Join("\n", hoverLines);

        Panel? container = null;

        void SyncSessionRowChrome()
        {
            var showActions = rowHovered || menuOpen;
            rowActions.IsVisible = showActions && rowActions.Children.Count > 0;
            rowActions.IsHitTestVisible = rowActions.IsVisible;
            rowActions.Opacity = rowActions.IsVisible ? 1 : 0;

            rowResting.IsVisible = !showActions && rowResting.Children.Count > 0;
            if (container is not null)
            {
                var slotVisible = rowActions.IsVisible || rowResting.IsVisible;
                container.IsVisible = slotVisible;
                container.Margin = slotVisible ? new Thickness(6, 0, 0, 0) : new Thickness(0);
            }
            if (badgeVisual is not null && badgeHasText)
                badgeVisual.IsVisible = !showActions;
            if (attachedRow is not null)
                ToolTip.SetTip(attachedRow, menuOpen ? null : sessionTooltip);
        }

        if (menus is not null)
        {
            var moreBtn = MakeRowHoverIconButton(
                LucideIconKind.Ellipsis,
                tooltip: $"会话“{title}”的操作",
                automationName: $"会话“{title}”的操作",
                automationId: "SessionMoreButton");
            moreBtn.Click += (_, e) =>
            {
                e.Handled = true;
                var flyout = BuildActionFlyoutFromRegistry(menus, target, minWidth: 204);
                if (flyout is null) return;
                menuOpen = true;
                SyncSessionRowChrome();
                flyout.Closed += (_, _) =>
                {
                    menuOpen = false;
                    rowHovered = attachedRow?.IsPointerOver == true;
                    SyncSessionRowChrome();
                };
                flyout.ShowAt(moreBtn);
            };
            rowActions.Children.Add(moreBtn);
        }

        // 悬停快捷按钮 1（DSH order 100）：归档会话 / 取消归档
        if (menus is not null || workspaceOwner is not null)
        {
            var archiveLabel = isArchived ? "取消归档" : "归档会话";
            var archiveBtn = MakeRowHoverIconButton(
                isArchived ? LucideIconKind.ArchiveRestore : LucideIconKind.Archive,
                tooltip: archiveLabel,
                automationName: archiveLabel,
                automationId: "SessionArchiveButton");
            archiveBtn.Click += (_, e) =>
            {
                e.Handled = true;
                var contributionId = isArchived ? "builtin.session.unarchive" : "builtin.session.archive";
                if (!InvokeRegisteredContribution(menus, target, contributionId))
                    workspaceOwner?.SetArchived(session.Id, !isArchived);
            };
            rowActions.Children.Add(archiveBtn);
        }

        // 悬停快捷按钮 2（DSH order 200）：置顶会话 / 取消置顶（已归档行不展示，对齐 DSH PinSession.tsx:32）
        if (!isArchived && (menus is not null || workspaceOwner is not null))
        {
            var pinLabel = isPinned ? "取消置顶" : "置顶会话";
            var pinBtn = MakeRowHoverIconButton(
                isPinned ? LucideIconKind.PinOff : LucideIconKind.Pin,
                tooltip: pinLabel,
                automationName: pinLabel,
                automationId: "SessionPinButton",
                isActiveTint: isPinned);
            pinBtn.Click += (_, e) =>
            {
                e.Handled = true;
                var contributionId = isPinned ? "builtin.session.unpin" : "builtin.session.pin";
                if (!InvokeRegisteredContribution(menus, target, contributionId))
                    workspaceOwner?.TogglePinSession(session.Id);
            };
            rowActions.Children.Add(pinBtn);
        }

        container = new Panel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            IsVisible = rowResting.IsVisible,
            Margin = rowResting.IsVisible ? new Thickness(6, 0, 0, 0) : new Thickness(0),
            Children = { rowResting, rowActions },
        };

        return CreateSidebarRowRightSlotAnchor(
            rightSlot: container,
            hideChevron: false,
            onRowAttached: (row, foundBadge) =>
            {
                attachedRow = row;
                badgeVisual = foundBadge;
                badgeHasText = foundBadge is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text);
                ToolTip.SetTip(row, sessionTooltip);
                row.PointerEntered += (_, _) =>
                {
                    rowHovered = true;
                    SyncSessionRowChrome();
                };
                row.PointerExited += (_, _) =>
                {
                    rowHovered = false;
                    SyncSessionRowChrome();
                };
                // 对齐 DSH Rows.tsx:722-729：双击会话行直接触发重命名
                if (!isArchived && menus is not null)
                {
                    row.DoubleTapped += (_, e) =>
                    {
                        if (e.Source is Control src && src.FindAncestorOfType<Avalonia.Controls.Button>() is not null)
                            return;
                        e.Handled = true;
                        InvokeRegisteredContribution(menus, target, "builtin.session.rename");
                    };
                }
                if (menus is not null)
                {
                    var menu = ContextMenuBuilder.Attach(row, menus, () => target);
                    menu.Opened += (_, _) =>
                    {
                        menuOpen = true;
                        SyncSessionRowChrome();
                    };
                    menu.Closed += (_, _) =>
                    {
                        menuOpen = false;
                        rowHovered = row.IsPointerOver;
                        SyncSessionRowChrome();
                    };
                }
                SyncSessionRowChrome();
            });
    }

    private static TKCode.Arc.Button MakeSidebarHeaderActionButton(
        string automationId,
        TKCode.Arc.Icons.Lucide.LucideIconKind iconKind,
        string tooltip,
        Action<Control> onClick)
    {
        var icon = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = iconKind,
            Size = 13,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        };
        DshTheme.Bind(icon, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

        var btn = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 22,
            Height = 22,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            Content = icon,
        };
        ToolTip.SetTip(btn, tooltip);
        AutomationProperties.SetAutomationId(btn, automationId);
        AutomationProperties.SetName(btn, tooltip);
        btn.Click += (_, _) => onClick(btn);
        return btn;
    }

    private static (TKCode.Arc.Button Button, Grid Content) BuildNewSessionCard(
        Action<string> onSelect, TextBlock label, TextBlock shortcut)
    {
        // 对齐 dsh 桌面端规格：占满侧栏宽，左侧图标 + 文字，右侧快捷键提示
        var icon = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.CirclePlus,
            Size = 15,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(label, 1);
        Grid.SetColumn(shortcut, 2);
        content.Children.Add(icon);
        content.Children.Add(label);
        content.Children.Add(shortcut);

        var button = new TKCode.Arc.Button
        {
            Content = content,
            Variant = ButtonVariant.Secondary,
            Height = Columns.SidebarNewSessionHeight,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(10, 0),
            Margin = new Thickness(0, 4, 0, 8),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            CornerRadius = new CornerRadius(Columns.RadiusMd),
        };
        // 覆写 Arc.Button 默认居中模板，让「+ 新会话」贴左、快捷键贴右，严格对齐 dsh 侧栏
        DshPopupSurface.ApplyStretchButtonChrome(button);
        AutomationProperties.SetName(button, "新会话");

        button.Click += (_, _) => onSelect(NewSessionKey);
        return (button, content);
    }

    /// <summary>侧栏底部的「设置」按钮（Arc.Sidebar.Footer 承载真实按钮而非 SidebarItem）。</summary>
    private static TKCode.Arc.Button BuildSettingsFooterButton(bool isSelected, Action onClick)
    {
        var content = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Children =
            {
                new TKCode.Arc.Icons.Lucide.LucideIcon
                {
                    Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.Settings,
                    Size = 16,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                },
                new TextBlock
                {
                    Text = "设置",
                    FontSize = 14,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                },
            },
        };

        var button = new TKCode.Arc.Button
        {
            Content = content,
            Variant = isSelected ? ButtonVariant.Secondary : ButtonVariant.Ghost,
            Height = Columns.SidebarSessionRowHeight,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(10, 0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            CornerRadius = new CornerRadius(Columns.RadiusSm),
        };
        // 覆写 Arc.Button 默认居中模板，使底部「设置」与上方导航项左缘对齐
        DshPopupSurface.ApplyStretchButtonChrome(button);
        AutomationProperties.SetName(button, "设置");

        button.Click += (_, _) =>
        {
            button.Variant = ButtonVariant.Secondary;
            onClick();
        };

        return button;
    }

    /// <summary>造一个侧边栏项。</summary>
    private static SidebarItem MakeItem(
        string key,
        string label,
        TKCode.Arc.Icons.Lucide.LucideIconKind? icon = null,
        bool isAction = false)
    {
        var item = new SidebarItem { Key = key, Label = label, IsAction = isAction };

        // Icon 是 object 类型，可以直接放控件。LucideIcon 是 ArcGlyph 派生，
        // 会跟随前景色与字号——比自己拼 Path 省事且缩放正确。
        if (icon is { } kind)
        {
            item.Icon = new TKCode.Arc.Icons.Lucide.LucideIcon
            {
                Kind = kind,
                Size = 16,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
        }

        return item;
    }

    /// <summary>
    /// 相对时间：dsh 的会话行尾显示"1小时""2小时""9天"这种。
    /// </summary>
    /// <remarks>
    /// <b>为什么不用绝对时间</b>：绝对时间要用户自己算"那是多久前"。
    /// 找回"刚才那个会话"时，相对时间更快。
    /// </remarks>
    private static string? FormatRelative(DateTimeOffset at)
    {
        var span = DateTimeOffset.Now - at;

        if (span < TimeSpan.Zero) return "刚刚";
        if (span.TotalMinutes < 1) return "刚刚";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes}分钟";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours}小时";
        if (span.TotalDays < 30) return $"{(int)span.TotalDays}天";

        return at.ToLocalTime().ToString("MM-dd");
    }
}
