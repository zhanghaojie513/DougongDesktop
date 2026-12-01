using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DougongDesktop.App.Services;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 应用外壳：三栏布局 + 五个 slot。
/// </summary>
/// <remarks>
/// <b>结构照 dsh 的分层，但渲染用 Avalonia 原生控件</b>
/// （详见 vault《Dougong-Desktop-Slot机制规格》）。
/// <para>
/// 外壳只负责"把这些位置摆好、把占位者的模板塞进去"，不知道每块内容是什么。
/// 具体内容由内置模块或（将来）UI 插件注册。
/// </para>
/// </remarks>
public sealed class AppShell : UserControl
{
    private readonly SlotRegistry _slots;
    private readonly AppShellViewModel _vm;

    /// <summary>
    /// 初始尺寸算一次。
    /// </summary>
    /// <remarks>
    /// <b>不能只靠 <c>SizeChanged</c></b>：控件被放进窗口时若尺寸已确定，
    /// 事件可能不触发，三栏会停在初值 280/0 上——表现为"右栏明明有插件却不见了"。
    /// 测量完成后补算一次是最稳的。
    /// </remarks>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // 布局还没跑时 Bounds 是 0，延到本帧布局结束再算
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // 内置模块在 AppShell 构造**之后**才注册，所以 slot 变化事件
            // 在初始这一轮不会覆盖到"右栏现在有占位者"这件事——
            // 必须在这里主动探一次，否则右栏永远是空的。
            _rightbarShown = _slots.Resolve(ReservedSlots.RightBar) is not null;

            if (_rightbarShown && _rightbarWidth <= 0 && Bounds.Width > 0)
                _rightbarWidth = PreferredRightbarWidth(Bounds.Width);

            ApplyColumns();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>界面偏好。构造时读一次，拖拽结束后整份写回。</summary>
    /// <summary>界面偏好的存储后端。桌面用文件，web 端换实现即可。</summary>
    private readonly ISettingsStore _store = new Services.FileSettingsStore();

    private AppSettings _settings;

    public AppShell(SlotRegistry slots, AppShellViewModel vm)
    {
        _slots = slots;
        _vm = vm;
        _settings = AppSettings.Load(_store);

        Content = Build();
        DataContext = vm;

        // 框架宽度变了就重算三栏。dsh 用 ResizeObserver + rAF，
        // Avalonia 直接用 SizeChanged——不需要节流，布局本身就是按帧做的。
        SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width <= 0) return;

            // 首次测量：右栏若有占位者，按 45% 给个初始宽
            if (_rightbarWidth <= 0 && _rightbarShown)
                _rightbarWidth = PreferredRightbarWidth(e.NewSize.Width);

            ApplyColumns();
        };

        // 设置页独占主区：右栏让位。
        //
        // **为什么必须让**：主区在 1280 窗口下只有 424px，而 Arc 的
        // SettingsPage 默认在 720px 以下退化成"横排 pills + 单列内容"。
        // 不让位的话，用户看到的永远是最窄的那种形态——左栏导航、
        // 分区标题、行间距全被压扁，根本不像设置页。
        // dsh 的设置页也是独占的（进去就盖住会话区）。
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.Property != AppShellViewModel.ActivePanelProperty) return;
            ApplySettingsLayout();
        };

        // slot 变化后重取模板：ContentControl 不知道注册表内部变了。
        // 只影响 single/keyed——list 由 ObservableCollection 自动通知。
        slots.Changed += slotKey =>
        {
            if (_contentBySlot.TryGetValue(slotKey, out var content))
            {
                // 必须把 Content 清掉再设回：只换 ContentTemplate 时 Avalonia 会复用
                // 已有的内容实例，模板压根不会重新 Build——实测 Sidebar 一直是 0 个就是这原因。
                var key = content.Content;
                content.Content = null;
                content.ContentTemplate = slots.Resolve(slotKey, key as string);
                content.Content = key;

                if (slotKey == ReservedSlots.Sidebar)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(
                        SyncSidebarCollapsedState,
                        Avalonia.Threading.DispatcherPriority.Loaded);
                }
            }

            // 右栏：有占位者才要轨道（空栏不该白占宽度）。
            // 首次有内容时用 dsh 的 45% 默认宽。
            if (slotKey == ReservedSlots.RightBar)
            {
                var hasOccupant = slots.Resolve(slotKey) is not null;
                if (hasOccupant && !_rightbarShown && Bounds.Width > 0)
                    _rightbarWidth = PreferredRightbarWidth(Bounds.Width);

                _rightbarShown = hasOccupant;
                ApplyColumns();
            }
        };
    }

    /// <summary>single/keyed slot 的 ContentControl，用于响应注册表变化。</summary>
    private readonly Dictionary<string, ContentControl> _contentBySlot = new(StringComparer.Ordinal);

    /// <summary>底部行容器，供诊断读取实际尺寸。</summary>
    public Control? BottomBar { get; private set; }

    /// <summary>引擎状态条（进程级状态 + 模型名）。</summary>
    public EngineStatusBar StatusBar { get; } = new();

    /// <summary>消息流列表，供诊断读取实际尺寸。</summary>
    public Control? ConversationList { get; private set; }

    /// <summary>三栏 Grid。列宽由 <see cref="Columns.Compute"/> 算出后写进这里。</summary>
    private Grid _columns = null!;

    /// <summary>侧边栏列的承载控件。</summary>
    private Grid _sidebarHost = null!;

    /// <summary>右栏列的承载控件。</summary>
    private Control _rightbarHost = null!;

    /// <summary>
    /// 右栏左边界的分隔条：拖动它改右栏宽度（P8g M17）。
    /// </summary>
    /// <remarks>
    /// <b>为什么用叠加层而不是塞进三列 Grid</b>：Grid 是 `像素|*|像素`，
    /// 加一列会把求解器（<see cref="Columns.Compute"/>）的输入打乱。
    /// 叠加层只负责"显示位置 + 接手势"，宽度值仍走同一个求解器——
    /// 这样边界规则（右栏先让步、中栏最低 400）不会被绕过。
    /// </remarks>
    private Border? _splitter;

    /// <summary>拖动中的临时宽度（松手才写盘）。</summary>
    private double? _draggingWidth;

    /// <summary>中栏承载控件（带左上圆角）。</summary>
    private Border _centerHost = null!;

    /// <summary>macOS 侧栏顶部条（折叠态时下移让出交通灯区域）。</summary>
    private Border? _macTopStrip;

    /// <summary>抽屉态（视口 &lt; 768px）浮动展开按钮，防止侧栏完全隐藏后无恢复入口。</summary>
    private Control? _drawerTrigger;

    /// <summary>抽屉态下用户是否手动展开侧栏。</summary>
    private bool _drawerOpen;

    /// <summary>
    /// 窗口标题栏。
    /// </summary>
    /// <remarks>
    /// <b>与侧边栏同色</b>：dsh 的 <c>AppFrame.module.css</c> 把标题栏
    /// (<c>.frame::before</c>) 与框架底色都设成 <c>--dsw-specific-sidebar-fill</c>。
    /// 不同色会在窗口顶部留一条突兀的分界。
    /// <para>
    /// <b>可拖拽</b>：Avalonia 里用 <c>BeginMoveDrag</c>（对应 CSS 的
    /// <c>-webkit-app-region: drag</c>）。
    /// </para>
    /// </remarks>
    /// <summary>
    /// 标题栏左侧内容（收起侧栏 / 应用 / 编辑）。
    /// </summary>
    /// <remarks>
    /// <b>不再是整条标题栏</b>：1.0.0 起标题栏由 <c>ArcWindow</c> 的
    /// <c>TitleBar</c> 提供，它用 <c>CaptionButtons=Auto</c> 处理平台差异——
    /// macOS 用系统交通灯并自己留位，Windows 走系统 caption（含 Aero Snap）。
    /// 这换掉了我们原先手写的平台分支与"截图估出来的 80px 安全区"。
    /// </remarks>
    public Control? TitlebarContent { get; private set; }

    /// <summary>侧边栏偏好宽度（像素）。0 表示收起。</summary>
    private double _sidebarWidth = Columns.SidebarDefault;

    /// <summary>右栏偏好宽度（像素）。0 表示不要轨道。</summary>
    private double _rightbarWidth;

    /// <summary>右栏当前是否要显示（有占位者且未手动关闭）。</summary>
    private bool _rightbarShown;

    /// <summary>
    /// 按当前框架宽度重算三栏。
    /// </summary>
    /// <remarks>
    /// <b>求解顺序由 <see cref="Columns.Compute"/> 保证，这里只负责把结果写进 Grid</b>。
    /// 中栏是 <c>*</c>，所以它的宽度永远是"剩余"，不需要显式设——
    /// 设了反而会和求解器的结果打架。
    /// </remarks>
    /// <summary>
    /// 设置页是否正在显示（它要让右栏让位）。
    /// </summary>
    /// <remarks>
    /// 右栏的占位者仍然注册在 slot 里，只是这一屏不展示。下次切回会话面板时
    /// <see cref="ApplySettingsLayout"/> 会把宽度还给右栏——所以用户之前
    /// 拖好的右栏宽度不会丢，这里只是临时借用。
    /// </remarks>
    private void ApplySettingsLayout()
    {
        // 设置页与插件管理页都用 Arc SettingsPage，需要独占主区让右栏临时让位
        var exclusiveOpen = _vm.ActivePanel is "settings" or "plugins";

        // 借用前的宽度存起来（仅当已有真实正宽度时），切走时原样还回去。
        if (exclusiveOpen && _rightbarWidthBeforeSettings is null && _rightbarWidth > 0)
            _rightbarWidthBeforeSettings = _rightbarWidth;
        else if (!exclusiveOpen && _rightbarWidthBeforeSettings is { } restore)
        {
            _rightbarWidth = restore;
            _rightbarWidthBeforeSettings = null;
        }

        ApplyColumns();
    }

    /// <summary>进设置页前的右栏宽度；null 表示当前不在设置页。</summary>
    private double? _rightbarWidthBeforeSettings;

    private void ApplyColumns()
    {
        if (_columns is null) return;

        var viewport = Bounds.Width;
        if (viewport <= 0) return;

        // 响应式（dsh AppFrame 的同名判断）：
        //  - 视口 < 1024：侧边栏自动收起到轨道（用户手动展开仍生效）
        //  - 视口 < 768：抽屉态，侧边栏不占列宽（手动打开时才临时展开）
        var narrow = viewport < Columns.SidebarAutoCollapse;
        var drawer = viewport < Columns.SidebarDrawerBreakpoint;
        if (!drawer) _drawerOpen = false;

        var sidebarPreference = drawer
            ? (_drawerOpen ? Columns.SidebarDefault : 0)
            : _sidebarWidth == 0 || narrow && !_narrowExpanded
                ? 0                               // 收起（含自动收起）
                : _sidebarWidth;

        var rightbarVisible = _rightbarShown && _vm.ActivePanel is not ("settings" or "plugins");

        var solution = Columns.Compute(
            viewport,
            sidebarPreference,
            rightbarVisible ? _rightbarWidth : 0,
            collapsedWidth: drawer ? 0 : Columns.SidebarCollapsed);

        // 收起时侧边栏自己要知道（它要切到图标轨道布局）。
        // 注意：dsh 是 56px，Arc 的 Sidebar 内建 64px 且写死——
        // 这是已知偏差，记在 docs/dsh-parity-spec.md §9.1。
        _sidebarCollapsed = sidebarPreference == 0;
        SyncSidebarCollapsedState();

        _columns.ColumnDefinitions[0].Width = new GridLength(solution.Sidebar, GridUnitType.Pixel);
        _columns.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
        _columns.ColumnDefinitions[2].Width = new GridLength(solution.Rightbar, GridUnitType.Pixel);

        _rightbarHost.IsVisible = solution.Rightbar > 0;
        if (_drawerTrigger is not null)
            _drawerTrigger.IsVisible = drawer && !_drawerOpen;

        // 分隔条跟着右栏左边界走。右栏收起时不显示（没有可拖的东西）。
        if (_splitter is not null)
        {
            // 位置 = 右栏左边界的 x 坐标；手柄宽 6 居中压在那条线上
            var x = solution.Sidebar + solution.Center;
            _splitter.Margin = new Thickness(x - 3, 0, 0, 0);
            _splitter.IsVisible = solution.Rightbar > 0;
        }

        Layout = solution;
    }

    private void SyncSidebarCollapsedState()
    {
        if (_contentBySlot.TryGetValue(ReservedSlots.Sidebar, out var sidebarContent))
        {
            var arcSidebar = sidebarContent.Presenter?.Child as TKCode.Arc.Sidebar
                ?? sidebarContent.GetVisualDescendants().OfType<TKCode.Arc.Sidebar>().FirstOrDefault();
            if (arcSidebar is not null)
                arcSidebar.IsCollapsed = _sidebarCollapsed;
        }

        StatusBar.SetCompact(_sidebarCollapsed);

        // macOS 收起态轨道宽度仅 56px，与顶部交通灯（x=14..70）水平重叠，
        // 收起时把按钮往下移到交通灯下方，避免重叠点不到。
        if (_macTopStrip is not null)
        {
            _macTopStrip.Padding = _sidebarCollapsed
                ? new Thickness(8, 36, 8, 4)
                : new Thickness(12, 0, 12, 2);
            if (_macTopStrip.Child is Grid stripGrid)
            {
                stripGrid.Height = _sidebarCollapsed
                    ? Columns.SidebarControlRowHeight + 4
                    : Columns.MacTopStripHeight;
            }
        }
    }

    /// <summary>最近一次解算结果，供诊断与测试读取。</summary>
    public Columns.Solution Layout { get; private set; }

    /// <summary>
    /// 展开 / 收起侧边栏。
    /// </summary>
    /// <remarks>
    /// <b>收起不等于消失</b>：dsh 收起后保留 56px 图标轨道。
    /// 把宽度设 0 会让用户失去"从哪点回去"的入口。
    /// </remarks>
    public void ToggleSidebar()
    {
        if (Bounds.Width > 0 && Bounds.Width < Columns.SidebarDrawerBreakpoint)
        {
            _drawerOpen = !_drawerOpen;
            ApplyColumns();
            return;
        }

        // 窄屏下切换的是 narrowExpanded，不是绝对宽度：
        // 否则"自动收起"会在每次尺寸变化后覆盖用户的手动展开
        if (IsNarrow)
        {
            _narrowExpanded = !_narrowExpanded;
            if (_narrowExpanded && _sidebarWidth == 0)
                _sidebarWidth = Columns.SidebarDefault;
        }
        else
        {
            _sidebarWidth = _sidebarWidth == 0 ? Columns.SidebarDefault : 0;
        }

        ApplyColumns();
    }

    /// <summary>右栏是否显示。</summary>
    public bool IsRightbarShown => _rightbarShown;

    /// <summary>侧边栏是否处于收起态（56px 轨道）。</summary>
    private bool _sidebarCollapsed;

    /// <summary>
    /// 窄屏下用户是否手动展开过侧边栏。
    /// </summary>
    /// <remarks>
    /// dsh 的 <c>narrowExpanded</c>：视口 &lt; 1024 时自动收起，但用户手动
    /// 展开后要尊重他的选择，不能每次尺寸变化又收回去。
    /// </remarks>
    private bool _narrowExpanded;

    /// <summary>侧边栏当前是否收起。</summary>
    public bool IsSidebarCollapsed => _sidebarCollapsed;

    /// <summary>侧边栏是否因窄屏自动收起。</summary>
    public bool IsNarrow => Bounds.Width > 0 && Bounds.Width < Columns.SidebarAutoCollapse;

    /// <summary>
    /// 折叠/展开侧边栏。
    /// </summary>
    /// <remarks>
    /// <b>只切 <see cref="ResizablePanel.IsCollapsed"/>，不销毁内容</b>：侧边栏里
    /// 有筛选词和滚动位置，销毁重建会让用户每折叠一次就丢掉当前浏览位置。
    /// </remarks>

    /// <summary>声明五个 slot。必须在任何注册之前调用。</summary>
    public static void DeclareSlots(SlotRegistry slots)
    {
        // main 是 keyed：conversation / plugins / settings 按 key 分派
        slots.Declare(ReservedSlots.Main, SlotKind.Keyed);

        // 三条边栏与覆盖层：都是 single/list
        slots.Declare(ReservedSlots.Sidebar, SlotKind.Single);
        slots.Declare(ReservedSlots.RightBar, SlotKind.Single);
        slots.Declare(ReservedSlots.RightDockTabs, SlotKind.List);
        slots.Declare(ReservedSlots.Bottom, SlotKind.List);
        slots.Declare(ReservedSlots.Overlay, SlotKind.List);
    }

    private Control Build()
    {
        BuildTitlebar();

        // 三栏：侧边栏 | 主区 | 右栏
        //
        // 用 Grid 三列 + 像素求解器（Columns.Compute），不用 Arc 的 ResizablePanels。
        // 原因是 dsh 的列宽语义是**像素 + 求解顺序**，而 ResizablePanels 用百分比：
        //  - 百分比在窗口缩放时漂移，dsh 的像素不漂
        //  - dsh 的"右栏先让步、再整条消失、中栏才允许低于 400"在百分比模型里表达不了
        // 详见 docs/dsh-parity-spec.md §1。
        _columns = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("280,*,0"),
        };

        // 侧边栏 = slot 内容 + 固定底部的状态条。
        //
        // dsh 的侧边栏底部是固定席位（Settings 在那里），状态条跟随这个位置：
        // 进程活没活、连的哪个模型，属于"全局环境信息"，与底部导航同类。
        // 放进 shell.bottom slot 不行——那个 slot 默认是空的，且会被插件顶掉。
        _sidebarHost = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };

        var sidebarSlot = SlotSingle(ReservedSlots.Sidebar);
        Grid.SetRow(sidebarSlot, 0);
        _sidebarHost.Children.Add(sidebarSlot);

        StatusBar.Margin = new Thickness(10, 4, 10, 8);
        Grid.SetRow(StatusBar, 1);
        _sidebarHost.Children.Add(StatusBar);

        // macOS：与交通灯同排的一条 52px 顶部条，右侧放「收起侧栏」。
        //
        // 出处是 dsh 的 `SidebarRoot.tsx:330` 那句注释与
        // `SidebarRoot.module.css:192-204` 的 `.topStrip`：
        //   "macOS hiddenInset titlebar: the strip shares the row with the
        //    traffic lights and keeps the toggle at the sidebar's top-right."
        // 几何：height 52px、justify-content flex-end、padding 0 12px 2px，
        // 28px 的按钮因此居中在 y≈25——正好与交通灯同一条水平线
        // （交通灯 y=18 + 半高 7 = 25）。
        //
        // **它不是我原先写的"给交通灯让位的内边距"**：让位内边距只能把内容推下去，
        // 收起按钮就没地方放了；而 dsh 是拿这一行**当容器**用，
        // 让按钮与交通灯并排。Windows 上不需要这一行——
        // 那边按钮被 CSS 的 `[data-windows-titlebar] .toggle { position: fixed }`
        // 挪进了自绘标题栏（同文件 52-58 行），侧栏品牌行高度归 0。
        if (OperatingSystem.IsMacOS())
        {
            _sidebarHost.RowDefinitions = new RowDefinitions("Auto,*,Auto");

            var topStrip = BuildMacTopStrip();
            Grid.SetRow(topStrip, 0);
            _sidebarHost.Children.Insert(0, topStrip);

            Grid.SetRow(sidebarSlot, 1);
            Grid.SetRow(StatusBar, 2);
        }


        // 侧栏分界：dsh 是 0.5px solid border-l3（.sidebarCol 的 border-right）。
        // 没有它时侧栏的 #F9FAFB 与主区白只差 2 个色阶，视觉上分不开。
        // Grid 没有边框属性，所以外面包一层 Border。
        var sidebarFrame = new Border
        {
            Child = _sidebarHost,
            BorderThickness = new Thickness(0, 0, 0.5, 0),
        };
        DshTheme.Bind(sidebarFrame, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        Grid.SetColumn(sidebarFrame, 0);
        _columns.Children.Add(sidebarFrame);

        // 中栏：外面包一层 Border 做左上圆角（dsh 的 .centerCol）。
        //
        // **圆角只有 Windows 标题栏形态下才有**（dsh 的
        // `[data-windows-titlebar] .centerCol { border-radius: 16px 0 0 0 }`）。
        // 没有标题栏时不圆角——否则白色主区左上角会缺一块，
        // 露出底下侧栏的 #F9FAFB，看起来像"缝隙"。
        var center = SlotKeyed(ReservedSlots.Main);
        _centerHost = new Border
        {
            Child = center,
            CornerRadius = OperatingSystem.IsWindows()
                ? new CornerRadius(Columns.ContentCornerRadius, 0, 0, 0)
                : default,
            ClipToBounds = true,
            Margin = new Thickness(0),
        };
        DshTheme.Bind(_centerHost, Border.BackgroundProperty, () => DshTheme.PageBackground);
        Grid.SetColumn(_centerHost, 1);
        _columns.Children.Add(_centerHost);

        // 右栏
        _rightbarHost = SlotSingle(ReservedSlots.RightBar);
        Grid.SetColumn(_rightbarHost, 2);
        _columns.Children.Add(_rightbarHost);

        // 底部条：list kind，空内容不占位
        var bottom = new ItemsControl
        {
            ItemsSource = _slots.GetList(ReservedSlots.Bottom),
            ItemTemplate = new FuncDataTemplate<SlotOccupant>((o, _) =>
                o is null ? null : SafeBuild(o)),
            IsVisible = false,
        };

        // 覆盖层：命令面板、宠物、Toast。Background=null 允许空白区域透传点击，同时不阻断子项命中测试。
        var overlay = new ItemsControl
        {
            ItemsSource = _slots.GetList(ReservedSlots.Overlay),
            ItemsPanel = new FuncTemplate<Panel?>(() => new Panel()),
            ItemTemplate = new FuncDataTemplate<SlotOccupant>((o, _) =>
                o is null ? null : SafeBuild(o)),
            Background = null,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = true,
        };

        // 底部条有内容时才占位（dsh 原文："空内容不预留空间"）
        void SyncBottomVisibility() =>
            bottom.IsVisible = bottom.ItemsSource is System.Collections.IEnumerable e
                               && e.Cast<object>().Any();

        SyncBottomVisibility();
        if (bottom.ItemsSource is System.Collections.Specialized.INotifyCollectionChanged changed)
            changed.CollectionChanged += (_, _) => SyncBottomVisibility();

        // 抽屉态（<768px）恢复按钮：浮在主区左上角（macOS 避开交通灯）
        var drawerBtn = TitleBarIconButton(TKCode.Arc.Icons.Lucide.LucideIconKind.PanelLeft, "展开侧边栏");
        drawerBtn.HorizontalAlignment = HorizontalAlignment.Left;
        drawerBtn.VerticalAlignment = VerticalAlignment.Top;
        drawerBtn.Margin = OperatingSystem.IsMacOS()
            ? new Thickness(80, 10, 0, 0)
            : new Thickness(8, 8, 0, 0);
        drawerBtn.IsVisible = false;
        drawerBtn.Click += (_, e) =>
        {
            e.Handled = true;
            ToggleSidebar();
        };
        _drawerTrigger = drawerBtn;

        // 三栏 + 右栏分隔条同处 Row 0，避免分隔条盖到 Row 1 的底部状态栏上
        _splitter = BuildRightSplitter();
        var bodyLayer = new Panel
        {
            Children = { _columns, _splitter, drawerBtn },
        };

        var stack = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };

        Grid.SetRow(bodyLayer, 0);
        stack.Children.Add(bodyLayer);

        Grid.SetRow(bottom, 1);
        stack.Children.Add(bottom);
        BottomBar = bottom;

        // **根底是 bg-base（白），不是侧栏灰。**
        var root = new Grid { Background = DshTheme.Brush(DshTheme.PageBackground) };
        DshTheme.Bind(root, Panel.BackgroundProperty, () => DshTheme.PageBackground);
        root.Children.Add(stack);

        root.Children.Add(overlay);

        return root;
    }

    /// <summary>
    /// 右栏首次打开时的宽度：优先用用户拖过并存下的值。
    /// </summary>
    /// <remarks>
    /// <b>仍要过一遍求解器</b>：存的值可能是在更宽的窗口下拖的，
    /// 换到窄窗口后直接套用会挤掉中栏。<see cref="Columns.Compute"/>
    /// 会按当前视口夹取，所以这里只负责"给个偏好值"。
    /// </remarks>
    private double PreferredRightbarWidth(double viewport) =>
        _settings.RightbarWidth ?? Columns.RightbarDefault(viewport);

    /// <summary>
    /// 保存工作详情偏好（M16）。
    /// </summary>
    /// <remarks>
    /// <b>由 AppShell 做而不是 MainWindow</b>：<c>_settings</c> 与 <c>_store</c>
    /// 都在这一层，让上层直接持有它们等于把两套状态分给两个类，
    /// 迟早出现"一处改了另一处没跟上"。
    /// <para>
    /// 只合并三个偏好字段，其余（PaneSizes / RightbarWidth）原样保留——
    /// 覆盖整份设置会把用户拖过的列宽冲掉。
    /// </para>
    /// </remarks>
    public void SaveWorkDetail(string mode, string timing, string replies)
    {
        try
        {
            _settings = new AppSettings
            {
                PaneSizes = _settings.PaneSizes,
                RightbarWidth = _settings.RightbarWidth,
                TranscriptView = mode,
                CollapseTiming = timing,
                FoldedReplies = replies,
                ActiveWorkspace = _settings.ActiveWorkspace,
                RecentWorkspaces = _settings.RecentWorkspaces,
                SessionListMode = _settings.SessionListMode,
                PluginDirectory = _settings.PluginDirectory,
                PluginFeedUrl = _settings.PluginFeedUrl,
                ThemeAppearance = _settings.ThemeAppearance,
            };
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存工作详情偏好失败：{ex.Message}");
        }
    }

    /// <summary>保存主题外观偏好（<c>"system"</c> / <c>"light"</c> / <c>"dark"</c>）。</summary>
    public void SaveThemeAppearance(string? mode)
    {
        try
        {
            var normalized = mode?.Trim().ToLowerInvariant() switch
            {
                "light" => "light",
                "dark" => "dark",
                _ => "system",
            };
            _settings = new AppSettings
            {
                PaneSizes = _settings.PaneSizes,
                RightbarWidth = _settings.RightbarWidth,
                TranscriptView = _settings.TranscriptView,
                CollapseTiming = _settings.CollapseTiming,
                FoldedReplies = _settings.FoldedReplies,
                ActiveWorkspace = _settings.ActiveWorkspace,
                RecentWorkspaces = _settings.RecentWorkspaces,
                SessionListMode = _settings.SessionListMode,
                PluginDirectory = _settings.PluginDirectory,
                PluginFeedUrl = _settings.PluginFeedUrl,
                ThemeAppearance = normalized,
            };
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存主题外观失败：{ex.Message}");
        }
    }

    /// <summary>保存工作区偏好（活动工作区、最近列表与侧栏分组/扁平模式，P8d D1）。</summary>
    public void SaveWorkspacePreferences(
        string? activeWorkspace,
        IReadOnlyList<string> recentWorkspaces,
        SessionListMode listMode)
    {
        try
        {
            _settings = new AppSettings
            {
                PaneSizes = _settings.PaneSizes,
                RightbarWidth = _settings.RightbarWidth,
                TranscriptView = _settings.TranscriptView,
                CollapseTiming = _settings.CollapseTiming,
                FoldedReplies = _settings.FoldedReplies,
                ActiveWorkspace = activeWorkspace,
                RecentWorkspaces = recentWorkspaces.Count > 0 ? [.. recentWorkspaces] : null,
                SessionListMode = WorkspaceCatalog.FormatMode(listMode),
                PluginDirectory = _settings.PluginDirectory,
                PluginFeedUrl = _settings.PluginFeedUrl,
                ThemeAppearance = _settings.ThemeAppearance,
            };
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存工作区偏好失败：{ex.Message}");
        }
    }

    /// <summary>保存本地 UI 插件扫描目录（P8e E1）。</summary>
    public void SavePluginDirectory(string? pluginDirectory)
    {
        try
        {
            var normalized = WorkspaceCatalog.NormalizePath(pluginDirectory);
            _settings = new AppSettings
            {
                PaneSizes = _settings.PaneSizes,
                RightbarWidth = _settings.RightbarWidth,
                TranscriptView = _settings.TranscriptView,
                CollapseTiming = _settings.CollapseTiming,
                FoldedReplies = _settings.FoldedReplies,
                ActiveWorkspace = _settings.ActiveWorkspace,
                RecentWorkspaces = _settings.RecentWorkspaces,
                SessionListMode = _settings.SessionListMode,
                PluginDirectory = normalized.Length > 0 ? normalized : null,
                PluginFeedUrl = _settings.PluginFeedUrl,
                ThemeAppearance = _settings.ThemeAppearance,
            };
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存插件目录失败：{ex.Message}");
        }
    }

    /// <summary>保存插件市场 / NuGet 源地址（P8e E2/E3）。</summary>
    public void SavePluginFeedUrl(string? feedUrl)
    {
        try
        {
            var normalized = string.IsNullOrWhiteSpace(feedUrl) ? null : feedUrl.Trim();
            _settings = new AppSettings
            {
                PaneSizes = _settings.PaneSizes,
                RightbarWidth = _settings.RightbarWidth,
                TranscriptView = _settings.TranscriptView,
                CollapseTiming = _settings.CollapseTiming,
                FoldedReplies = _settings.FoldedReplies,
                ActiveWorkspace = _settings.ActiveWorkspace,
                RecentWorkspaces = _settings.RecentWorkspaces,
                SessionListMode = _settings.SessionListMode,
                PluginDirectory = _settings.PluginDirectory,
                PluginFeedUrl = normalized,
                ThemeAppearance = _settings.ThemeAppearance,
            };
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存插件源地址失败：{ex.Message}");
        }
    }

    /// <summary>当前持久化的设置（只读，供上层回填界面）。</summary>
    public AppSettings Settings => _settings;

    /// <summary>
    /// 右栏左边界的分隔条（P8g M17：列宽可拖拽）。
    /// </summary>
    /// <remarks>
    /// <b>宽度不在这里算</b>：拖动只改 <see cref="_rightbarWidth"/>，
    /// 再交给 <see cref="Columns.Compute"/> 裁决。这样边界规则
    /// （右栏先让步、中栏最低 400、右栏上限 45%）与响应式断点
    /// 全部沿用同一份逻辑，不会出现"拖拽绕过了保护"这种分叉。
    /// <para>
    /// <b>为什么做成 6px 宽</b>：dsh 的拖拽区是 6px（宽容度），
    /// 视觉上是 1px 线。太窄了抓不住，太宽了会挡住内容点击。
    /// 平时透明，悬停/拖动时才显示高亮。
    /// </para>
    /// </remarks>
    private Border BuildRightSplitter()
    {
        var line = new Border
        {
            Width = 1,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var hovered = false;
        var dragging = false;

        void UpdateLineStyle()
        {
            var active = hovered || dragging;
            line.Width = active ? 2 : 1;
            line.Background = DshTheme.Brush(active ? DshTheme.Accent : DshTheme.BorderL3);
        }

        DshTheme.Bind(line, UpdateLineStyle);

        var splitter = new Border
        {
            Width = 6,
            Background = Avalonia.Media.Brushes.Transparent,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeWestEast),
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            // 只贴右侧，不撑满——它跟着右栏左边界走
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = line,
        };
        AutomationProperties.SetName(splitter, "调整右栏宽度");

        var startX = 0.0;
        var startWidth = 0.0;

        splitter.PointerEntered += (_, _) =>
        {
            hovered = true;
            UpdateLineStyle();
        };
        splitter.PointerExited += (_, _) =>
        {
            hovered = false;
            UpdateLineStyle();
        };

        splitter.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(splitter).Properties.IsLeftButtonPressed) return;
            dragging = true;
            startX = e.GetPosition(this).X;
            startWidth = Layout.Rightbar > 0 ? Layout.Rightbar : _rightbarWidth;
            e.Pointer.Capture(splitter);
            UpdateLineStyle();
            e.Handled = true;
        };

        splitter.PointerMoved += (_, e) =>
        {
            if (!dragging) return;

            // 往左拖 = 右栏变宽，所以取反；拖动期间保持在合法下限之上，防止中途中栏让位导致手柄消失
            var delta = startX - e.GetPosition(this).X;
            var maxWidth = Bounds.Width > 0 ? Bounds.Width * Columns.RightbarMaxRatio : double.PositiveInfinity;
            _draggingWidth = Math.Clamp(startWidth + delta, Columns.RightbarMin, Math.Max(Columns.RightbarMin, maxWidth));

            // 立刻反馈，但**不写盘**——松手才持久化，避免拖动过程里
            // 每帧都落一次文件（磁盘 IO 会拖慢手势）
            _rightbarWidth = _draggingWidth.Value;
            ApplyColumns();
            e.Handled = true;
        };

        splitter.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            e.Pointer.Capture(null);
            UpdateLineStyle();
            e.Handled = true;

            // 松手才持久化。存的是**实际生效的宽度**（solution.Rightbar > 0 时），
            // 不是用户拖到的原始值——被边界夹过之后，下次启动该还原成夹取后的结果。
            if (Layout.Rightbar > 0)
            {
                _rightbarWidth = Layout.Rightbar;
                SaveRightbarWidth(Layout.Rightbar);
            }
        };

        splitter.PointerCaptureLost += (_, _) =>
        {
            dragging = false;
            if (Layout.Rightbar > 0) _rightbarWidth = Layout.Rightbar;
            UpdateLineStyle();
        };

        return splitter;
    }

    /// <summary>把右栏宽度写进界面偏好。</summary>
    /// <remarks>
    /// <b>失败不抛</b>：与 <see cref="AppSettings"/> 的既有原则一致——
    /// 存不下布局不该打断用户。
    /// </remarks>
    private void SaveRightbarWidth(double width)
    {
        try
        {
            var current = AppSettings.Load(_store);
            _settings = new AppSettings
            {
                PaneSizes = current.PaneSizes,
                RightbarWidth = width,
                TranscriptView = current.TranscriptView,
                CollapseTiming = current.CollapseTiming,
                FoldedReplies = current.FoldedReplies,
                ActiveWorkspace = current.ActiveWorkspace,
                RecentWorkspaces = current.RecentWorkspaces,
                SessionListMode = current.SessionListMode,
                PluginDirectory = current.PluginDirectory,
                PluginFeedUrl = current.PluginFeedUrl,
                ThemeAppearance = current.ThemeAppearance,
            };
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存右栏宽度失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 建标题栏：标题文字 + 拖拽。
    /// </summary>
    /// <remarks>
    /// <b>只做 dsh 有的部分</b>：dsh 的 Windows caption row 只有一个可拖拽的
    /// 空白条（内容由宿主自绘），没有自绘最小化/最大化/关闭按钮——
    /// 那些是 Electron 的原生控件。我们保留 Avalonia 的原生窗口按钮
    /// （`ExtendClientAreaToDecorationsHint` 会让它们浮在标题栏右侧），
    /// 只负责把左边这块涂成与侧边栏一致的颜色。
    /// </remarks>
    private void BuildTitlebar()
    {
        // **只填左侧内容，不设 Height/Background**：那是 ArcWindow 的 TitleBar
        // 自己的事，我们设了反而会盖掉它按平台算出的高度与配色。

        // 形态照 dsh 的 Windows caption：左侧「收起侧栏图标 + 应用 + 编辑」。
        // 不显示项目名——dsh 那里也没有，标题信息在侧栏品牌行。
        //
        // **窗口按钮交给 Arc 的 TitleBar**（1.0.0 起）：
        // 它的 CaptionButtons 是 Auto，在 macOS 选 System（用系统交通灯并
        // 自己留出让位的空间），在 Windows/Linux 选 Drawn（自绘 —/□/✕）。
        // 这正是我们原先手写的那段平台分支，但比我们做得全——
        // 它还处理了 Windows 的系统菜单与 Snap Layouts。
        //
        // 所以这里既不再判断 IsMacOS，也不再有 MacTrafficLightInset
        // 那个"截图估出来的 80px"。左侧内容由 TitleBar 自动放在交通灯右边。
        // **「应用 / 编辑」只在 Windows 上有**——这是 dsh 的实际行为，
        // 不是我们的取舍。证据（dsh `apps/desktop/src/preload-windows.ts`）：
        //
        //   export function syncWindowsAppearance(): void {
        //     if (process.platform !== 'win32') return   // ← macOS 直接返回
        //
        // 那个菜单（`installWindowsMenu`）正是给 Windows 自绘标题栏配的：
        // Windows 上 `titleBarStyle: 'hidden'` 抹掉了原生标题栏，所以菜单、
        // 拖拽区、窗口按钮都得自己画。macOS 上是 `titleBarStyle: 'hiddenInset'`
        // ——原生交通灯还在，菜单栏在屏幕顶部（系统菜单栏），标题栏里不需要
        // 也不该再放一份「应用 / 编辑」。
        //
        // 同时 macOS 也没有 `data-windows-titlebar` 标记（同文件）：
        // 那 40px 自绘标题栏只在 Windows 生效。macOS 交给系统交通灯，
        // 左栏内容贴着它排。
        // **macOS 不建标题栏内容**：那边整条标题栏都不存在（dsh 的 hiddenInset），
        // 「收起侧栏」已改放在侧栏顶部的 52px 条里（BuildMacTopStrip）。
        // 若这里仍然返回内容，ArcWindow 会把它塞进一条并不显示的标题栏，
        // 按钮就永远点不到了。
        if (OperatingSystem.IsMacOS())
        {
            TitlebarContent = null;
            return;
        }

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };

        content.Children.Add(BuildSidebarToggleButton());

        if (OperatingSystem.IsWindows())
        {
            content.Children.Add(BuildMenuButton("应用"));
            content.Children.Add(BuildMenuButton("编辑"));
        }

        TitlebarContent = content;
    }

    /// <summary>
    /// macOS 侧栏顶部的 52px 条：与交通灯同排，右端放「收起侧栏」。
    /// </summary>
    /// <remarks>
    /// 几何照 dsh 的 <c>.topStrip</c>（<c>SidebarRoot.module.css:192-204</c>）：
    /// 高 52、右对齐、<c>padding: 0 12px 2px</c>。那 2px 底边把 28px 按钮
    /// 推到 y≈25，与交通灯中心线齐平——折叠/展开时按钮不会上下跳。
    /// <para>
    /// <b>整条要能拖窗口</b>：它占据窗口最顶上一行，不拖的话用户会以为窗口卡住。
    /// 按钮本身不参与拖拽（否则点不动）。
    /// </para>
    /// </remarks>
    private Control BuildMacTopStrip()
    {
        var toggle = TitleBarIconButton(
            TKCode.Arc.Icons.Lucide.LucideIconKind.PanelLeft, "折叠或展开侧边栏（⌘B）");

        toggle.Click += (_, e) =>
        {
            e.Handled = true;
            ToggleSidebar();
        };

        var strip = new Grid
        {
            Height = Columns.MacTopStripHeight,

            // dsh 的 `padding: 0 12px 2px`。Grid 没有 Padding 属性，
            // 用 Border 包一层来承担（底边那 2px 是对齐交通灯中心线用的）。
        };

        // 右对齐（dsh: justify-content: flex-end）
        toggle.HorizontalAlignment = HorizontalAlignment.Right;
        toggle.VerticalAlignment = VerticalAlignment.Center;
        strip.Children.Add(toggle);

        var framed = new Border
        {
            Padding = new Thickness(12, 0, 12, 2),
            Child = strip,
        };
        _macTopStrip = framed;

        // 拖拽：条上空白处按下即拖窗口。指到按钮时不接管。
        framed.PointerPressed += (_, e) =>
        {
            if (e.Source is Control c && (c == toggle || c.FindAncestorOfType<Avalonia.Controls.Button>() is not null))
                return;

            if (e.GetCurrentPoint(framed).Properties.IsLeftButtonPressed)
                (VisualRoot as Window)?.BeginMoveDrag(e);
        };

        return framed;
    }

    /// <summary>标题栏的纯图标按钮（走 Arc Ghost 按钮，自带焦点环、浅/深悬停与无障碍名）。</summary>
    private static ArcButton TitleBarIconButton(
        TKCode.Arc.Icons.Lucide.LucideIconKind kind, string accessibleName)
    {
        var button = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = new TKCode.Arc.Icons.Lucide.LucideIcon
            {
                Kind = kind,
                Size = 16,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Width = Columns.SidebarControlRowHeight,
            Height = Columns.SidebarControlRowHeight,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 4, 0),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, accessibleName);
        ToolTip.SetTip(button, accessibleName);

        return button;
    }

    /// <summary>
    /// 标题栏左侧的收起/展开侧栏按钮。
    /// </summary>
    private Control BuildSidebarToggleButton()
    {
        var shortcut = OperatingSystem.IsMacOS() ? "⌘B" : "Ctrl+B";
        var button = TitleBarIconButton(
            TKCode.Arc.Icons.Lucide.LucideIconKind.PanelLeft, $"折叠或展开侧边栏（{shortcut}）");

        button.Click += (_, e) =>
        {
            e.Handled = true;
            ToggleSidebar();
        };

        return button;
    }

    /// <summary>
    /// 标题栏的菜单按钮（应用 / 编辑）。
    /// </summary>
    private static Control BuildMenuButton(string label)
    {
        var button = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = new TextBlock
            {
                Text = label,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Height = Columns.SidebarControlRowHeight,
            Padding = new Thickness(8, 0),
            Margin = new Thickness(0, 0, 2, 0),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, label);

        // 菜单内容待接（P9）。先给出可见反馈，不让点击像坏了
        button.Click += (_, e) =>
        {
            e.Handled = true;
            Console.Error.WriteLine($"[ui] 菜单「{label}」尚未实现（P9 设置域）");
        };

        return button;
    }

    /// <summary>single slot：ContentControl + ContentTemplate。</summary>
    private Control SlotSingle(string slotKey)
    {
        var control = new ContentControl
        {
            Content = slotKey,
            ContentTemplate = _slots.Resolve(slotKey),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };

        _contentBySlot[slotKey] = control;
        return control;
    }

    /// <summary>keyed slot：按当前选中的面板 key 取模板。</summary>
    private Control SlotKeyed(string slotKey)
    {
        var control = new ContentControl
        {
            Content = _vm.ActivePanel,
            ContentTemplate = _slots.Resolve(slotKey, _vm.ActivePanel),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };

        _contentBySlot[slotKey] = control;

        // 面板切换时重取模板（keyed 按 ActivePanel 分派）
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.Property != AppShellViewModel.ActivePanelProperty) return;
            control.Content = _vm.ActivePanel;
            control.ContentTemplate = _slots.Resolve(slotKey, _vm.ActivePanel);
        };

        return control;
    }

    /// <summary>安全构建占位者内容：异常隔离在 slot 层。</summary>
    private Control SafeBuild(SlotOccupant occupant)
    {
        var built = _slots.BuildSafely(occupant.Template,
            (id, ex) => System.Diagnostics.Debug.WriteLine($"[slot] {occupant.Id} 构建失败：{ex.Message}"),
            DataContext);

        return built ?? new TextBlock
        {
            Text = $"{occupant.Id} 加载失败",
            Opacity = 0.5,
            Margin = new Avalonia.Thickness(8),
        };
    }
}

/// <summary>外壳的视图模型：只持有"当前选中哪个面板"这类界面状态。</summary>
public sealed class AppShellViewModel : AvaloniaObject
{
    public static readonly AvaloniaProperty<string?> ActivePanelProperty =
        AvaloniaProperty.Register<AppShellViewModel, string?>(nameof(ActivePanel),
            defaultValue: ReservedSlots.Conversation);

    /// <summary>
    /// 当前 main 面板的 key。
    /// </summary>
    /// <remarks>
    /// <b><see cref="ReservedSlots.Conversation"/> 是保留 key</b>：切到插件页再切回来，
    /// 会话实例保持存活（不销毁、不重建）。做错会让用户丢掉会话上下文。
    /// </remarks>
    public string? ActivePanel
    {
        get => (string?)GetValue(ActivePanelProperty);
        set => SetValue(ActivePanelProperty, value);
    }
}
