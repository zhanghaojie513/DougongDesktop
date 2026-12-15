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
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopColumnAnimation();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // 布局还没跑时 Bounds 是 0，延到本帧布局结束再算
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // 内置模块在 AppShell 构造**之后**才注册，所以 slot 变化事件
            // 在初始这一轮不会覆盖到"右栏现在有占位者"这件事——
            // 必须在这里主动探一次，否则右栏永远是空的；若宿主已显式设定收起态则尊重该选择。
            var hasOccupant = _slots.Resolve(ReservedSlots.RightBar) is not null;
            _rightbarShown = hasOccupant && (_rightbarExplicitState ?? true);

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
        if (_settings.SidebarWidth is { } savedSidebarWidth)
            _sidebarWidth = Columns.ClampWidth(savedSidebarWidth, Columns.SidebarMin, Columns.SidebarMax);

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
            // 首次有内容时用 dsh 的 45% 默认宽；若宿主或用户已显式指定展开/收起态则保持。
            if (slotKey == ReservedSlots.RightBar)
            {
                var hasOccupant = slots.Resolve(slotKey) is not null;
                var nextShown = hasOccupant && (_rightbarExplicitState ?? true);
                if (nextShown && !_rightbarShown && Bounds.Width > 0)
                    _rightbarWidth = PreferredRightbarWidth(Bounds.Width);

                _rightbarShown = nextShown;
                ApplyColumns();
            }
        };
    }

    /// <summary>single/keyed slot 的 ContentControl，用于响应注册表变化。</summary>
    private readonly Dictionary<string, ContentControl> _contentBySlot = new(StringComparer.Ordinal);

    /// <summary>底部行容器，供诊断读取实际尺寸。</summary>
    public Control? BottomBar { get; private set; }

    /// <summary>消息流列表，供诊断读取实际尺寸。</summary>
    public Control? ConversationList { get; private set; }

    /// <summary>三栏 Grid。列宽由 <see cref="Columns.Compute"/> 算出后写进这里。</summary>
    private Grid _columns = null!;

    /// <summary>侧边栏列的承载控件。</summary>
    private Grid _sidebarHost = null!;

    /// <summary>侧边栏外框（含右侧 0.5px 分隔线；收起态整栏隐藏时同步隐藏，避免左侧留细线）。</summary>
    private Border _sidebarFrame = null!;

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
    private Border? _sidebarSplitter;
    private Border? _splitter;

    /// <summary>拖动中的临时宽度（松手才写盘）。</summary>
    private double? _draggingWidth;

    /// <summary>中栏承载控件（带左上圆角）。</summary>
    private Border _centerHost = null!;

    /// <summary>
    /// macOS 侧栏完全收起时的顶部前导控制组（对齐 dsh <c>shell.leading</c> / <c>HeaderLeadingControls</c>）：
    /// 紧贴系统交通灯右侧，提供「展开侧边栏」与「新会话」入口。
    /// </summary>
    private Control? _leadingControls;

    /// <summary>
    /// 固定锚定在窗口右上角的右栏展开/收起按钮（对齐 dsh 桌面端 <c>PanelRight</c> 切换钮）：
    /// 无论右栏展开或收起，按钮都停留在窗口右上角同一坐标（与左侧折叠按钮对称），不会跳到窗口中间。
    /// </summary>
    private ArcButton? _rightbarToggleBtn;
    private TKCode.Arc.Icons.Lucide.LucideIcon? _rightbarToggleIcon;

    /// <summary>窗口右上角固定锚定的右栏折叠/展开按钮（供自检与诊断读取）。</summary>
    public Control? RightbarToggleControl => _rightbarToggleBtn;

    /// <summary>抽屉态下用户是否手动展开侧栏。</summary>
    private bool _drawerOpen;

    /// <summary>上次广播的侧栏隐藏态，避免重复触发回调。</summary>
    private bool _lastSidebarHidden;

    /// <summary>上次广播的右栏可见态，用于同步中区右上角「右栏开关」按钮。</summary>
    private bool _lastRightbarVisible;

    /// <summary>用户点击侧栏隐藏态顶部「新会话」按钮时触发。</summary>
    public event Action? NewSessionRequested;

    /// <summary>Windows 标题栏「应用 / 编辑」下拉菜单触发的动作标识。</summary>
    public event Action<string>? TitlebarActionRequested;

    /// <summary>侧栏是否完全隐藏（列宽为 0）发生变化时触发，供主区顶栏留出交通灯与前导按钮安全区。</summary>
    public event Action<bool>? SidebarHiddenChanged;

    /// <summary>右栏实际可见态发生变化时触发。</summary>
    public event Action<bool>? RightbarVisibilityChanged;

    /// <summary>右栏最大化/恢复态发生变化时触发。</summary>
    public event Action<bool>? RightbarMaximizedChanged;

    /// <summary>右栏当前是否处于最大化宽度态。</summary>
    public bool IsRightbarMaximized => _rightbarMaximized;

    private bool _rightbarMaximized;
    private double? _rightbarWidthBeforeMaximize;

    /// <summary>侧栏当前是否完全隐藏（列宽为 0）。</summary>
    public bool IsSidebarHidden => Layout.Sidebar <= 0;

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

    /// <summary>宿主或用户显式设定的右栏可见态；null 表示尚未显式切换（跟随是否有占位者）。</summary>
    private bool? _rightbarExplicitState;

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
        // 设置页、插件管理页与自动化任务页需要独占主区让右栏临时让位
        var exclusiveOpen = _vm.ActivePanel is "settings" or "plugins" or "tasks";

        // 借用前的宽度存起来（仅当已有真实正宽度时），切走时原样还回去。
        if (exclusiveOpen && _rightbarWidthBeforeSettings is null && _rightbarWidth > 0)
            _rightbarWidthBeforeSettings = _rightbarWidth;
        else if (!exclusiveOpen && _rightbarWidthBeforeSettings is { } restore)
        {
            _rightbarWidth = restore;
            _rightbarWidthBeforeSettings = null;
        }

        ApplyColumns(animate: true);
    }

    /// <summary>进设置页前的右栏宽度；null 表示当前不在设置页。</summary>
    private double? _rightbarWidthBeforeSettings;

    // ── 左右栏平滑折叠/展开动画（对齐 dsh AppFrame.module.css:17：300ms cubic-bezier(0.4, 0, 0.2, 1)）──
    /// <summary>左右栏折叠/展开过渡时长（对齐 dsh <c>--ds-transition-duration-slow: 0.3s</c>）。</summary>
    public static readonly TimeSpan ColumnTransitionDuration = TimeSpan.FromMilliseconds(300);

    private Avalonia.Threading.DispatcherTimer? _columnAnimTimer;
    private long _columnAnimStartTicks;
    private double _animFromSidebar;
    private double _animToSidebar;
    private double _animFromRightbar;
    private double _animToRightbar;
    private double _animFullSidebarWidth;
    private double _animFullRightbarWidth;
    private double _visualSidebarWidth;
    private double _visualRightbarWidth;
    private bool _hasVisualLayout;
    private Control? _macTopStripToggleBtn;

    /// <summary>当前视觉上正在渲染的左栏像素宽度（动画期间位于起止宽度之间）。</summary>
    public double VisualSidebarWidth => _visualSidebarWidth;

    /// <summary>当前视觉上正在渲染的右栏像素宽度（动画期间位于起止宽度之间）。</summary>
    public double VisualRightbarWidth => _visualRightbarWidth;

    /// <summary>当前是否正处于左右栏平滑过渡动画中。</summary>
    public bool IsColumnAnimating => _columnAnimTimer?.IsEnabled == true;

    /// <summary>供无头检查确定性推进列宽动画时间轴（不依赖真实时钟睡眠）。</summary>
    public void AdvanceColumnAnimationForTest(double elapsedMs)
    {
        if (!IsColumnAnimating) return;
        StepColumnAnimation(elapsedMs);
    }

    private void StopColumnAnimation()
    {
        if (_columnAnimTimer is not null)
            _columnAnimTimer.Stop();
    }

    private static double EvaluateDshEaseInOut(double u)
    {
        // 精确求值 CSS cubic-bezier(0.4, 0, 0.2, 1)（对齐 dsh --ds-ease-in-out）
        if (u <= 0) return 0;
        if (u >= 1) return 1;

        var t = u;
        for (var i = 0; i < 6; i++)
        {
            var inv = 1 - t;
            var x = 3 * inv * inv * t * 0.4 + 3 * inv * t * t * 0.2 + t * t * t;
            var dx = 3 * inv * inv * 0.4 + 6 * inv * t * (0.2 - 0.4) + 3 * t * t * (1 - 0.2);
            if (Math.Abs(dx) < 1e-6) break;
            t = Math.Clamp(t - (x - u) / dx, 0, 1);
        }

        var invT = 1 - t;
        return 3 * invT * t * t + t * t * t;
    }

    private void ApplyVisualColumnWidths(
        double sidebarWidth,
        double rightbarWidth,
        bool animating,
        double fullSidebarWidth,
        double fullRightbarWidth)
    {
        if (_columns is null) return;

        var s = Math.Max(0, sidebarWidth);
        var r = Math.Max(0, rightbarWidth);
        _visualSidebarWidth = s;
        _visualRightbarWidth = r;
        _hasVisualLayout = true;

        _columns.ColumnDefinitions[0].Width = new GridLength(s, GridUnitType.Pixel);
        _columns.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
        _columns.ColumnDefinitions[2].Width = new GridLength(r, GridUnitType.Pixel);

        var sidebarVis = s > 0.5 || (animating && _animToSidebar > 0.5);
        var rightbarVis = r > 0.5 || (animating && _animToRightbar > 0.5);

        _sidebarFrame.IsVisible = sidebarVis;
        _rightbarHost.IsVisible = rightbarVis;

        // 动画期间锁定内层内容宽度并锚定滑出边缘，避免折叠过程中文字与图标被逐帧挤压重排；
        // 动画结束后立刻恢复 Stretch，保证后续拖拽调整宽度与响应式排版不受影响。
        if (animating && sidebarVis && fullSidebarWidth > 0 && s < fullSidebarWidth - 0.5)
        {
            _sidebarHost.Width = fullSidebarWidth;
            _sidebarHost.HorizontalAlignment = HorizontalAlignment.Right;
            _sidebarFrame.Opacity = 0.35 + 0.65 * Math.Clamp(s / fullSidebarWidth, 0, 1);
        }
        else
        {
            _sidebarHost.Width = double.NaN;
            _sidebarHost.HorizontalAlignment = HorizontalAlignment.Stretch;
            _sidebarFrame.Opacity = 1.0;
        }

        if (_rightbarHost is Border rb && rb.Child is Control rightContent)
        {
            if (animating && rightbarVis && fullRightbarWidth > 0 && r < fullRightbarWidth - 0.5)
            {
                rightContent.Width = fullRightbarWidth;
                rightContent.HorizontalAlignment = HorizontalAlignment.Left;
                _rightbarHost.Opacity = 0.35 + 0.65 * Math.Clamp(r / fullRightbarWidth, 0, 1);
            }
            else
            {
                rightContent.Width = double.NaN;
                rightContent.HorizontalAlignment = HorizontalAlignment.Stretch;
                _rightbarHost.Opacity = 1.0;
            }
        }

        var viewport = Bounds.Width;
        if (_sidebarSplitter is not null)
        {
            _sidebarSplitter.Margin = new Thickness(s - 3, 0, 0, 0);
            _sidebarSplitter.IsVisible = !animating && sidebarVis;
        }

        if (_splitter is not null)
        {
            var rightEdgeX = Math.Max(s, viewport - r);
            _splitter.Margin = new Thickness(rightEdgeX - 3, 0, 0, 0);
            _splitter.IsVisible = !animating && rightbarVis;
        }
    }

    private void StartColumnAnimation(double targetSidebar, double targetRightbar)
    {
        _animFromSidebar = _visualSidebarWidth;
        _animToSidebar = targetSidebar;
        _animFromRightbar = _visualRightbarWidth;
        _animToRightbar = targetRightbar;
        _animFullSidebarWidth = Math.Max(_animFromSidebar, _animToSidebar);
        _animFullRightbarWidth = Math.Max(_animFromRightbar, _animToRightbar);
        _columnAnimStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();

        if (_columnAnimTimer is null)
        {
            _columnAnimTimer = new Avalonia.Threading.DispatcherTimer(Avalonia.Threading.DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16),
            };
            _columnAnimTimer.Tick += (_, _) =>
            {
                var elapsedMs = System.Diagnostics.Stopwatch.GetElapsedTime(_columnAnimStartTicks).TotalMilliseconds;
                StepColumnAnimation(elapsedMs);
            };
        }

        // 先锁定首帧动画状态（确保展开时立即可见并从 0 滑出、折叠时从原宽平滑收起）
        ApplyVisualColumnWidths(
            _animFromSidebar,
            _animFromRightbar,
            animating: true,
            _animFullSidebarWidth,
            _animFullRightbarWidth);

        if (!_columnAnimTimer.IsEnabled)
            _columnAnimTimer.Start();
    }

    private void StepColumnAnimation(double elapsedMs)
    {
        var durationMs = ColumnTransitionDuration.TotalMilliseconds;
        var raw = durationMs > 0 ? Math.Clamp(elapsedMs / durationMs, 0, 1) : 1;
        if (raw >= 1)
        {
            StopColumnAnimation();
            ApplyVisualColumnWidths(_animToSidebar, _animToRightbar, animating: false, 0, 0);
            return;
        }

        var eased = EvaluateDshEaseInOut(raw);
        var curSidebar = _animFromSidebar + (_animToSidebar - _animFromSidebar) * eased;
        var curRightbar = _animFromRightbar + (_animToRightbar - _animFromRightbar) * eased;
        ApplyVisualColumnWidths(
            curSidebar,
            curRightbar,
            animating: true,
            _animFullSidebarWidth,
            _animFullRightbarWidth);
    }

    private void ApplyColumns(bool animate = false)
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

        var rightbarVisible = _rightbarShown && _vm.ActivePanel is not ("settings" or "plugins" or "tasks");

        // 对齐 dsh 桌面端（AppFrame.tsx）：
        //   const collapsedWidth = darwin || windowsTitlebar ? 0 : SIDEBAR_COLLAPSED
        // 桌面端收起侧栏直接整栏隐藏（0px），不留 Web 端风格的 56/64px 图标轨道；
        // macOS 在交通灯右侧挂载 shell.leading（展开侧栏 + 新会话），Windows/Linux 用标题栏左侧按钮恢复。
        var solution = Columns.Compute(
            viewport,
            sidebarPreference,
            rightbarVisible ? _rightbarWidth : 0,
            collapsedWidth: 0);

        var sidebarHidden = solution.Sidebar <= 0;
        _sidebarCollapsed = sidebarHidden;
        SyncSidebarCollapsedState();

        var rightbarActuallyVisible = solution.Rightbar > 0;
        var shouldAnimate = animate
            && !DshMotion.ReducedMotion
            && _hasVisualLayout
            && (Math.Abs(_visualSidebarWidth - solution.Sidebar) > 0.5
                || Math.Abs(_visualRightbarWidth - solution.Rightbar) > 0.5);

        if (shouldAnimate)
        {
            StartColumnAnimation(solution.Sidebar, solution.Rightbar);
        }
        else
        {
            StopColumnAnimation();
            ApplyVisualColumnWidths(solution.Sidebar, solution.Rightbar, animating: false, 0, 0);
        }

        if (_macTopStripToggleBtn is not null)
            _macTopStripToggleBtn.IsVisible = !sidebarHidden;
        if (_leadingControls is not null)
            _leadingControls.IsVisible = OperatingSystem.IsMacOS() && sidebarHidden;

        // macOS 侧栏隐藏时，设置/插件/任务页没有 ConversationView.Header，给中栏补 52px 顶距避开交通灯与前导按钮
        var exclusiveOpen = _vm.ActivePanel is "settings" or "plugins" or "tasks";
        _centerHost.Padding = OperatingSystem.IsMacOS() && sidebarHidden && exclusiveOpen
            ? new Thickness(0, Columns.MacTopStripHeight, 0, 0)
            : default;

        // 窗口右上角固定锚定的右栏折叠/展开按钮（对齐 dsh 桌面端）
        if (_rightbarToggleBtn is not null)
        {
            var hasRightbarOccupant = _slots.Resolve(ReservedSlots.RightBar) is not null;
            _rightbarToggleBtn.IsVisible = hasRightbarOccupant && !exclusiveOpen;
            var shortcut = OperatingSystem.IsMacOS() ? "⌘\\" : "Ctrl+\\";
            var tip = rightbarActuallyVisible ? $"收起右栏（{shortcut}）" : $"展开右栏（{shortcut}）";
            AutomationProperties.SetName(_rightbarToggleBtn, tip);
            ToolTip.SetTip(_rightbarToggleBtn, tip);
            if (_rightbarToggleIcon is not null)
            {
                _rightbarToggleIcon.Foreground = DshTheme.Brush(
                    rightbarActuallyVisible ? DshTheme.LabelPrimary : DshTheme.LabelSecondary);
            }
        }

        Layout = solution;

        if (_lastSidebarHidden != sidebarHidden)
        {
            _lastSidebarHidden = sidebarHidden;
            SidebarHiddenChanged?.Invoke(sidebarHidden);
        }

        if (_lastRightbarVisible != rightbarActuallyVisible)
        {
            _lastRightbarVisible = rightbarActuallyVisible;
            RightbarVisibilityChanged?.Invoke(rightbarActuallyVisible);
        }
    }

    private void SyncSidebarCollapsedState()
    {
        if (_contentBySlot.TryGetValue(ReservedSlots.Sidebar, out var sidebarContent))
        {
            var arcSidebar = sidebarContent.Presenter?.Child as TKCode.Arc.Sidebar
                ?? sidebarContent.GetVisualDescendants().OfType<TKCode.Arc.Sidebar>().FirstOrDefault();
            if (arcSidebar is not null)
                arcSidebar.IsCollapsed = false;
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
            ApplyColumns(animate: true);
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

        ApplyColumns(animate: true);
    }

    /// <summary>右栏是否显示。</summary>
    public bool IsRightbarShown => _rightbarShown;

    /// <summary>展开 / 收起右栏（供窗口右上角固定锚定的 PanelRight 按钮调用）。</summary>
    public void ToggleRightbar() => SetRightbarVisible(!_rightbarShown);

    /// <summary>在默认/用户偏好宽度与最大可用宽度（70% 视口）之间切换右栏大小（对齐 dsh 右栏顶栏最大化钮）。</summary>
    public void ToggleRightbarMaximized()
    {
        if (!_rightbarShown || Bounds.Width <= 0) return;

        if (!_rightbarMaximized)
        {
            _rightbarWidthBeforeMaximize = _rightbarWidth > 0
                ? _rightbarWidth
                : PreferredRightbarWidth(Bounds.Width);
            _rightbarWidth = Math.Floor(Bounds.Width * Columns.RightbarMaxRatio);
            _rightbarMaximized = true;
        }
        else
        {
            _rightbarWidth = _rightbarWidthBeforeMaximize ?? PreferredRightbarWidth(Bounds.Width);
            _rightbarWidthBeforeMaximize = null;
            _rightbarMaximized = false;
        }

        ApplyColumns(animate: true);
        RightbarMaximizedChanged?.Invoke(_rightbarMaximized);
    }

    /// <summary>显式展开或收起右栏。</summary>
    public void SetRightbarVisible(bool visible)
    {
        if (visible && _slots.Resolve(ReservedSlots.RightBar) is null)
            return;

        _rightbarExplicitState = visible;
        _rightbarShown = visible;
        if (!visible && _rightbarMaximized)
        {
            _rightbarWidth = _rightbarWidthBeforeMaximize ?? _rightbarWidth;
            _rightbarWidthBeforeMaximize = null;
            _rightbarMaximized = false;
            RightbarMaximizedChanged?.Invoke(false);
        }
        if (visible && _rightbarWidth <= 0 && Bounds.Width > 0)
            _rightbarWidth = PreferredRightbarWidth(Bounds.Width);

        ApplyColumns(animate: true);
    }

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

        // 侧边栏：对齐 dsh 桌面端，底部直接以侧栏自身的「设置」收尾，
        // 不在左下角挂 Web 端风格的"已连接"常驻状态条（连接状态与诊断见设置页）。
        _sidebarHost = new Grid { RowDefinitions = new RowDefinitions("*") };

        var sidebarSlot = SlotSingle(ReservedSlots.Sidebar);
        Grid.SetRow(sidebarSlot, 0);
        _sidebarHost.Children.Add(sidebarSlot);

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
            _sidebarHost.RowDefinitions = new RowDefinitions("Auto,*");

            var topStrip = BuildMacTopStrip();
            Grid.SetRow(topStrip, 0);
            _sidebarHost.Children.Insert(0, topStrip);

            Grid.SetRow(sidebarSlot, 1);
        }


        // 侧栏分界：dsh 是 0.5px solid border-l3（.sidebarCol 的 border-right）。
        // 没有它时侧栏的 #F9FAFB 与主区白只差 2 个色阶，视觉上分不开。
        // Grid 没有边框属性，所以外面包一层 Border。
        var sidebarFrame = new Border
        {
            Child = _sidebarHost,
            BorderThickness = new Thickness(0, 0, 0.5, 0),
            ClipToBounds = true,
        };
        DshTheme.Bind(sidebarFrame, Border.BackgroundProperty, () => DshTheme.SidebarFill);
        DshTheme.Bind(sidebarFrame, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        _sidebarFrame = sidebarFrame;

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

        // 右栏：外包 0.5px 左侧细分隔线（与 _sidebarFrame 右侧 0.5px 分隔线对称，对齐 dsh）
        var rightbarFrame = new Border
        {
            Child = SlotSingle(ReservedSlots.RightBar),
            BorderThickness = new Thickness(0.5, 0, 0, 0),
            ClipToBounds = true,
        };
        DshTheme.Bind(rightbarFrame, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(rightbarFrame, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        _rightbarHost = rightbarFrame;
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

        // macOS 侧栏隐藏时的顶部前导控制组（dsh shell.leading / HeaderLeadingControls）：
        // 紧贴交通灯右侧（x=78, y=10，高 28px，与 ConvHeader 48px 顶栏中心线 y=24 对齐）。
        var expandBtn = TitleBarIconButton(
            TKCode.Arc.Icons.Lucide.LucideIconKind.PanelLeft, "展开侧边栏（⌘B）");
        expandBtn.Margin = default;
        expandBtn.Click += (_, e) =>
        {
            e.Handled = true;
            ToggleSidebar();
        };

        var newSessionBtn = TitleBarIconButton(
            TKCode.Arc.Icons.Lucide.LucideIconKind.SquarePen, "新会话（⌘N）");
        newSessionBtn.Margin = default;
        newSessionBtn.Click += (_, e) =>
        {
            e.Handled = true;
            NewSessionRequested?.Invoke();
        };

        var leadingControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(78, 12, 0, 0),
            IsVisible = false,
            Children = { expandBtn, newSessionBtn },
        };
        _leadingControls = leadingControls;

        // 窗口右上角固定锚定的右栏展开/收起按钮（对齐 dsh 桌面端：与左栏顶部收起钮同处 y=12, 28×28 对称位置）
        var rightbarToggleIcon = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.PanelRight,
            Size = 16,
        };
        DshTheme.Bind(rightbarToggleIcon, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, () =>
            Layout.Rightbar > 0 ? DshTheme.LabelPrimary : DshTheme.LabelSecondary);
        _rightbarToggleIcon = rightbarToggleIcon;

        var rightbarShortcut = OperatingSystem.IsMacOS() ? "⌘\\" : "Ctrl+\\";
        var rightbarToggleBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = rightbarToggleIcon,
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 12, 0),
            IsVisible = false,
        };
        AutomationProperties.SetAutomationId(rightbarToggleBtn, "RightbarToggleButton");
        AutomationProperties.SetName(rightbarToggleBtn, $"展开右栏（{rightbarShortcut}）");
        ToolTip.SetTip(rightbarToggleBtn, $"展开右栏（{rightbarShortcut}）");
        rightbarToggleBtn.Click += (_, e) =>
        {
            e.Handled = true;
            ToggleRightbar();
        };
        _rightbarToggleBtn = rightbarToggleBtn;

        // 三栏 + 左右分隔条同处 Row 0，避免分隔条盖到 Row 1 的底部状态栏上
        _sidebarSplitter = BuildSidebarSplitter();
        _splitter = BuildRightSplitter();
        var bodyLayer = new Panel
        {
            Children = { _columns, _sidebarSplitter, _splitter, leadingControls, rightbarToggleBtn },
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
    private AppSettings CloneWith(
        double[]? paneSizes = null,
        double? rightbarWidth = null,
        double? sidebarWidth = null,
        string? transcriptView = null,
        string? collapseTiming = null,
        string? foldedReplies = null,
        string? activeWorkspace = null,
        bool setActiveWorkspace = false,
        string[]? recentWorkspaces = null,
        bool setRecentWorkspaces = false,
        string? sessionListMode = null,
        string? sessionOrderBy = null,
        string? archivedFilter = null,
        string[]? pinnedSessionIds = null,
        bool setPinnedSessionIds = false,
        string[]? archivedSessionIds = null,
        bool setArchivedSessionIds = false,
        string[]? manualSessionOrder = null,
        bool setManualSessionOrder = false,
        Dictionary<string, string>? workspaceTitles = null,
        bool setWorkspaceTitles = false,
        string[]? deletedWorkspaces = null,
        bool setDeletedWorkspaces = false,
        string? preferredOpenInApp = null,
        bool setPreferredOpenInApp = false,
        string? pluginDirectory = null,
        bool setPluginDirectory = false,
        string? pluginFeedUrl = null,
        bool setPluginFeedUrl = false,
        string? themeAppearance = null,
        bool? reducedMotion = null,
        double? windowWidth = null,
        double? windowHeight = null,
        int? windowX = null,
        int? windowY = null,
        bool? windowMaximized = null,
        bool? notificationsEnabled = null,
        bool? agentTeamEnabled = null,
        string? reasoningEffort = null,
        bool setReasoningEffort = false,
        Dictionary<string, bool>? experimentalPlugins = null,
        AppSettings? source = null)
    {
        var s = source ?? _settings;
        return new AppSettings
        {
            PaneSizes = paneSizes ?? s.PaneSizes,
            RightbarWidth = rightbarWidth ?? s.RightbarWidth,
            SidebarWidth = sidebarWidth ?? s.SidebarWidth,
            TranscriptView = transcriptView ?? s.TranscriptView,
            CollapseTiming = collapseTiming ?? s.CollapseTiming,
            FoldedReplies = foldedReplies ?? s.FoldedReplies,
            ActiveWorkspace = setActiveWorkspace ? activeWorkspace : s.ActiveWorkspace,
            RecentWorkspaces = setRecentWorkspaces ? recentWorkspaces : s.RecentWorkspaces,
            SessionListMode = sessionListMode ?? s.SessionListMode,
            SessionOrderBy = sessionOrderBy ?? s.SessionOrderBy,
            ArchivedFilter = archivedFilter ?? s.ArchivedFilter,
            PinnedSessionIds = setPinnedSessionIds ? pinnedSessionIds : s.PinnedSessionIds,
            ArchivedSessionIds = setArchivedSessionIds ? archivedSessionIds : s.ArchivedSessionIds,
            ManualSessionOrder = setManualSessionOrder ? manualSessionOrder : s.ManualSessionOrder,
            WorkspaceTitles = setWorkspaceTitles ? workspaceTitles : s.WorkspaceTitles,
            DeletedWorkspaces = setDeletedWorkspaces ? deletedWorkspaces : s.DeletedWorkspaces,
            PreferredOpenInApp = setPreferredOpenInApp ? preferredOpenInApp : s.PreferredOpenInApp,
            PluginDirectory = setPluginDirectory ? pluginDirectory : s.PluginDirectory,
            PluginFeedUrl = setPluginFeedUrl ? pluginFeedUrl : s.PluginFeedUrl,
            ThemeAppearance = themeAppearance ?? s.ThemeAppearance,
            ReducedMotion = reducedMotion ?? s.ReducedMotion,
            WindowWidth = windowWidth ?? s.WindowWidth,
            WindowHeight = windowHeight ?? s.WindowHeight,
            WindowX = windowX ?? s.WindowX,
            WindowY = windowY ?? s.WindowY,
            WindowMaximized = windowMaximized ?? s.WindowMaximized,
            NotificationsEnabled = notificationsEnabled ?? s.NotificationsEnabled,
            AgentTeamEnabled = agentTeamEnabled ?? s.AgentTeamEnabled,
            ReasoningEffort = setReasoningEffort ? reasoningEffort : s.ReasoningEffort,
            ExperimentalPlugins = experimentalPlugins ?? s.ExperimentalPlugins,
        };
    }

    public void SaveWorkDetail(string mode, string timing, string replies)
    {
        try
        {
            _settings = CloneWith(transcriptView: mode, collapseTiming: timing, foldedReplies: replies);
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
            _settings = CloneWith(themeAppearance: normalized);
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存主题外观失败：{ex.Message}");
        }
    }

    /// <summary>保存减弱动效偏好。</summary>
    public void SaveReducedMotion(bool enabled)
    {
        try
        {
            _settings = CloneWith(reducedMotion: enabled);
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存减弱动效偏好失败：{ex.Message}");
        }
    }

    /// <summary>保存系统桌面通知开关。</summary>
    public void SaveNotificationsEnabled(bool enabled)
    {
        try
        {
            _settings = CloneWith(notificationsEnabled: enabled);
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存通知偏好失败：{ex.Message}");
        }
    }

    /// <summary>保存插件页「实验性插件」单个开关状态。</summary>
    public void SaveExperimentalPlugin(string id, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        try
        {
            var next = _settings.ExperimentalPlugins is { } existing
                ? new Dictionary<string, bool>(existing, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            next[id.Trim()] = enabled;
            _settings = CloneWith(experimentalPlugins: next);
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存实验性插件偏好失败：{ex.Message}");
        }
    }

    /// <summary>保存「启用智能体团队协作」开关。</summary>
    public void SaveAgentTeamEnabled(bool enabled)
    {
        try
        {
            _settings = CloneWith(agentTeamEnabled: enabled);
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存智能体团队协作偏好失败：{ex.Message}");
        }
    }

    /// <summary>保存模型推理等级偏好（low / medium / high / xhigh / max）。</summary>
    public void SaveReasoningEffort(string? effort)
    {
        try
        {
            var normalized = string.IsNullOrWhiteSpace(effort) ? null : effort.Trim().ToLowerInvariant();
            _settings = CloneWith(reasoningEffort: normalized, setReasoningEffort: true);
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存推理等级偏好失败：{ex.Message}");
        }
    }

    /// <summary>保存主窗口尺寸、位置与最大化状态。</summary>
    public void SaveWindowBounds(double width, double height, int? x, int? y, bool maximized)
    {
        try
        {
            var current = AppSettings.Load(_store);
            _settings = CloneWith(
                windowWidth: width >= 640 ? width : current.WindowWidth,
                windowHeight: height >= 480 ? height : current.WindowHeight,
                windowX: x ?? current.WindowX,
                windowY: y ?? current.WindowY,
                windowMaximized: maximized,
                source: current);
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存窗口几何失败：{ex.Message}");
        }
    }

    /// <summary>保存工作区偏好（活动工作区、最近列表与侧栏分组/排序/筛选/置顶/归档状态）。</summary>
    public void SaveWorkspacePreferences(
        string? activeWorkspace,
        IReadOnlyList<string> recentWorkspaces,
        SessionListMode listMode,
        SessionOrderBy? orderBy = null,
        ArchivedFilter? archivedFilter = null,
        IReadOnlyList<string>? pinnedSessionIds = null,
        IReadOnlyList<string>? archivedSessionIds = null,
        IReadOnlyList<string>? manualSessionOrder = null,
        IReadOnlyDictionary<string, string>? workspaceTitles = null,
        IReadOnlySet<string>? deletedWorkspaces = null)
    {
        try
        {
            _settings = CloneWith(
                activeWorkspace: activeWorkspace,
                setActiveWorkspace: true,
                recentWorkspaces: recentWorkspaces.Count > 0 ? [.. recentWorkspaces] : null,
                setRecentWorkspaces: true,
                sessionListMode: WorkspaceCatalog.FormatMode(listMode),
                sessionOrderBy: orderBy is { } ob ? WorkspaceCatalog.FormatOrderBy(ob) : null,
                archivedFilter: archivedFilter is { } af ? WorkspaceCatalog.FormatArchivedFilter(af) : null,
                pinnedSessionIds: pinnedSessionIds is not null ? [.. pinnedSessionIds] : null,
                setPinnedSessionIds: pinnedSessionIds is not null,
                archivedSessionIds: archivedSessionIds is not null ? [.. archivedSessionIds] : null,
                setArchivedSessionIds: archivedSessionIds is not null,
                manualSessionOrder: manualSessionOrder is not null ? [.. manualSessionOrder] : null,
                setManualSessionOrder: manualSessionOrder is not null,
                workspaceTitles: workspaceTitles is { Count: > 0 }
                    ? new Dictionary<string, string>(workspaceTitles, WorkspaceCatalog.PathComparer)
                    : null,
                setWorkspaceTitles: workspaceTitles is not null,
                deletedWorkspaces: deletedWorkspaces is { Count: > 0 } ? [.. deletedWorkspaces] : null,
                setDeletedWorkspaces: deletedWorkspaces is not null);
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存工作区偏好失败：{ex.Message}");
        }
    }

    /// <summary>保存「在应用中打开」上次选中的应用 ID。</summary>
    public void SavePreferredOpenInApp(string? appId)
    {
        try
        {
            var normalized = string.IsNullOrWhiteSpace(appId) ? null : appId.Trim();
            _settings = CloneWith(preferredOpenInApp: normalized, setPreferredOpenInApp: true);
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存默认打开应用失败：{ex.Message}");
        }
    }

    /// <summary>保存本地 UI 插件扫描目录（P8e E1）。</summary>
    public void SavePluginDirectory(string? pluginDirectory)
    {
        try
        {
            var normalized = WorkspaceCatalog.NormalizePath(pluginDirectory);
            _settings = CloneWith(
                pluginDirectory: normalized.Length > 0 ? normalized : null,
                setPluginDirectory: true);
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
            _settings = CloneWith(pluginFeedUrl: normalized, setPluginFeedUrl: true);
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
    /// 侧栏右边界分隔条：拖拽调整侧栏宽度（264..420px），松手后写入 <c>AppSettings.SidebarWidth</c>。
    /// </summary>
    private Border BuildSidebarSplitter()
    {
        var line = new Border
        {
            Width = 1,
            HorizontalAlignment = HorizontalAlignment.Center,
            Transitions =
            [
                new Avalonia.Animation.DoubleTransition
                {
                    Property = Avalonia.Layout.Layoutable.WidthProperty,
                    Duration = DshMotion.Effective(DshMotion.Fast),
                    Easing = DshMotion.EaseOut(),
                },
                new Avalonia.Animation.BrushTransition
                {
                    Property = Border.BackgroundProperty,
                    Duration = DshMotion.Effective(DshMotion.Fast),
                    Easing = DshMotion.EaseOut(),
                },
            ],
        };
        var hovered = false;
        var dragging = false;

        void UpdateLineStyle()
        {
            var active = hovered || dragging;
            line.Width = active ? 2 : 1;
            line.Background = active
                ? DshTheme.Brush(DshTheme.Accent)
                : Avalonia.Media.Brushes.Transparent;
        }

        DshTheme.Bind(line, UpdateLineStyle);

        var splitter = new Border
        {
            Width = 6,
            Background = Avalonia.Media.Brushes.Transparent,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeWestEast),
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = line,
        };
        AutomationProperties.SetName(splitter, "调整侧边栏宽度");

        var startX = 0.0;
        var startWidth = Columns.SidebarDefault;

        splitter.PointerEntered += (_, _) => { hovered = true; UpdateLineStyle(); };
        splitter.PointerExited += (_, _) => { hovered = false; UpdateLineStyle(); };

        splitter.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(splitter).Properties.IsLeftButtonPressed) return;
            dragging = true;
            startX = e.GetPosition(this).X;
            startWidth = Layout.Sidebar > 0 ? Layout.Sidebar : _sidebarWidth;
            e.Pointer.Capture(splitter);
            UpdateLineStyle();
            e.Handled = true;
        };

        splitter.PointerMoved += (_, e) =>
        {
            if (!dragging) return;
            var delta = e.GetPosition(this).X - startX;
            _sidebarWidth = Columns.ClampWidth(startWidth + delta, Columns.SidebarMin, Columns.SidebarMax);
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

            if (Layout.Sidebar > 0)
            {
                _sidebarWidth = Layout.Sidebar;
                SaveSidebarWidth(Layout.Sidebar);
            }
        };

        splitter.PointerCaptureLost += (_, _) =>
        {
            dragging = false;
            if (Layout.Sidebar > 0) _sidebarWidth = Layout.Sidebar;
            UpdateLineStyle();
        };

        return splitter;
    }

    private void SaveSidebarWidth(double width)
    {
        try
        {
            var current = AppSettings.Load(_store);
            _settings = CloneWith(sidebarWidth: width, source: current);
            _settings.Save(_store);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[shell] 保存侧栏宽度失败：{ex.Message}");
        }
    }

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
            Transitions =
            [
                new Avalonia.Animation.DoubleTransition
                {
                    Property = Avalonia.Layout.Layoutable.WidthProperty,
                    Duration = DshMotion.Effective(DshMotion.Fast),
                    Easing = DshMotion.EaseOut(),
                },
                new Avalonia.Animation.BrushTransition
                {
                    Property = Border.BackgroundProperty,
                    Duration = DshMotion.Effective(DshMotion.Fast),
                    Easing = DshMotion.EaseOut(),
                },
            ],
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
            _settings = CloneWith(rightbarWidth: width, source: current);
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
            TKCode.Arc.Icons.Lucide.LucideIconKind.PanelLeft, "收起侧边栏（⌘B）");
        toggle.Margin = default;
        _macTopStripToggleBtn = toggle;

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
            Background = Brushes.Transparent,
            Padding = new Thickness(12, 0, 12, 2),
            Child = strip,
        };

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
            MinWidth = 0,
            MinHeight = 0,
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
    /// 标题栏的菜单按钮（Windows 专属：应用 / 编辑，统一走 DSH 不透明左对齐弹出菜单）。
    /// </summary>
    private Control BuildMenuButton(string label)
    {
        var entries = new List<DshPopupSurface.ActionMenuEntry>();
        void AddMenuItem(string text, string actionKey, string? shortcut = null) =>
            entries.Add(new DshPopupSurface.ActionMenuEntry(
                text,
                () => TitlebarActionRequested?.Invoke(actionKey),
                SecondaryText: shortcut));

        if (label == "应用")
        {
            AddMenuItem("新会话", "new-session", "Ctrl+N");
            AddMenuItem("选择工作区…", "open-workspace", "Ctrl+O");
            entries.Add(new DshPopupSurface.ActionMenuEntry(string.Empty, IsSeparator: true));
            AddMenuItem("命令面板", "command-palette", "Ctrl+K");
            AddMenuItem("设置", "settings", "Ctrl+,");
            entries.Add(new DshPopupSurface.ActionMenuEntry(string.Empty, IsSeparator: true));
            AddMenuItem("切换右栏", "toggle-rightbar");
            AddMenuItem("退出", "quit");
        }
        else
        {
            AddMenuItem("清空当前消息流", "clear-conversation");
            AddMenuItem("设置会话目标…", "edit-goal");
            entries.Add(new DshPopupSurface.ActionMenuEntry(string.Empty, IsSeparator: true));
            AddMenuItem("聚焦输入框", "focus-input");
        }

        var flyout = DshPopupSurface.CreateActionMenuFlyout(entries, PlacementMode.BottomEdgeAlignedLeft, minWidth: 204);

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
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(8, 0),
            Margin = new Thickness(0, 0, 2, 0),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            VerticalAlignment = VerticalAlignment.Center,
            Flyout = flyout,
        };
        AutomationProperties.SetName(button, label);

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
