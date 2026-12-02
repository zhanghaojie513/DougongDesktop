using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Collections;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using IpcToolCallItem = DougongDesktop.Ipc.ToolCallItem;
using IpcToolCallStatus = DougongDesktop.Ipc.ToolCallStatus;
using IpcFeedbackRating = DougongDesktop.Ipc.FeedbackRating;
using ArcToolCallItem = TKCode.Arc.ToolCallItem;
using ArcToolCallStatus = TKCode.Arc.ToolCallStatus;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 消息流：按条目类型分派模板，虚拟化渲染。
/// </summary>
/// <remarks>
/// <b>为什么自建 <see cref="ItemsControl"/> 而不用 <c>arc:ChatThread</c></b>：
/// ChatThread 不支持自定义条目模板（它的文档原话："the control builds its own rows,
/// so you supply data, not item templates"），只能放文本/附件/表情。
/// 而 agent 客户端必须在对话里穿插工具卡片、审批、计划——它做不到。
/// <para>
/// <b>未知条目不丢弃、不崩溃</b>：降级为通用卡片。这是 dsh 与 Codex 的共同做法
/// （未注册的工具走 generic card），也是 IPC 契约演进的前提——
/// 服务端加新 kind 时旧客户端不该崩。
/// </para>
/// </remarks>
public sealed class ConversationView : UserControl
{

    private readonly ItemsControl _list;

    /// <summary>内部列表，供诊断读取实际尺寸与条目数。</summary>
    public ItemsControl List => _list;

    /// <summary>滚动视口，供诊断读取视口高度。</summary>
    public ScrollViewer Scroll => _scroll;

    /// <summary>当前条目数。</summary>
    public int Count => _items.Count;

    /// <summary>条目列表的只读视图，供诊断统计"某种条目有几个"。</summary>
    /// <remarks>
    /// <b>暴露只读而不是让诊断去翻控件树</b>：控件树里只有可见的那几个
    /// （虚拟化），统计"已完成消息应有多少反馈条"必须看数据而非控件。
    /// </remarks>
    public IReadOnlyList<ConversationItem> Items => _items;

    /// <summary>
    /// 已实例化的条目容器数。
    /// </summary>
    /// <remarks>
    /// <b>存在的理由是区分两种失败</b>：条目数对但容器数为 0，说明数据进来了、
    /// 模板没匹配上（P3a 的 <c>FuncDataTemplate&lt;object&gt;</c> 踩过，ContentPresenter
    /// 建了但里面是空的）；两者都不为 0 且容器数远小于条目数，才是虚拟化生效。
    /// </remarks>
    public int RenderedContainerCount =>
        _list.GetVisualDescendants().OfType<ContentPresenter>().Count();
    /// <summary>输入区。宿主用它切换生成态与待决锁。</summary>
    public Composer Composer { get; } = new();

    /// <summary>
    /// 顶部信息栏（会话标题 + 状态词 + 右侧工具栏）。
    /// </summary>
    /// <remarks>
    /// dsh 的 <c>.header</c>：<c>min-height: 76px</c>、
    /// <c>padding: 10px 28px 0 20px</c>、底部 <c>0.5px solid border-l3</c>，
    /// 两列 <c>auto minmax(0,1fr)</c>。
    /// <para>
    /// <b>76px 这个高度不是随便定的</b>：它等于侧栏的 tab strip（38px）+
    /// 面板头（38px），这样两边的分隔线能在列边缘对齐。我们的侧栏没有那两层，
    /// 所以只取内容需要的高度，不强凑 76——强凑会在顶部留一块空白。
    /// </para>
    /// </remarks>
    public Border Header { get; } = new();

    /// <summary>审批卡片区：在消息流与输入区之间，常驻、不参与虚拟化。</summary>
    private readonly StackPanel _approvalHost = new() { Spacing = 0 };

    /// <summary>流式进行中的状态行（"深度求索中，用时 N 秒"）。</summary>
    private readonly RunStatusLine _runStatus = new()
    {
        Margin = new Thickness(ConversationMetrics.Gutter, 4, ConversationMetrics.Gutter, 12),
        IsVisible = false,
    };

    private readonly ScrollArea _scroll;
    private readonly Control _emptyHint;
    private Grid _rootGrid = null!;
    private Control? _composerContextBar;
    private TextBlock? _agentPresetLabel;
    private TKCode.Arc.Button? _agentPresetTrigger;
    private IReadOnlyList<AgentPresetInfo> _agentPresets = [];
    private readonly Border _heroWorkspaceHost = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
    };

    /// <summary>输入框上方的 Agent 模式切换按钮（对齐 DSH <c>AgentPresetSeat</c>，供无头检查使用）。</summary>
    public TKCode.Arc.Button? AgentPresetTrigger => _agentPresetTrigger;

    /// <summary>用户在输入框上方「标准模式 ⌄」菜单中切换 Agent 预设时触发。</summary>
    public event Action<string>? AgentPresetSelected;

    /// <summary>同步引擎返回的 Agent 预设列表到输入框上方模式选择器（对齐 DSH <c>AgentPresetSeat</c>）。</summary>
    public void SetAgentPresets(IReadOnlyList<AgentPresetInfo> presets)
    {
        _agentPresets = presets ?? [];
        if (_agentPresetLabel is null) return;
        var active = _agentPresets.FirstOrDefault(p => p.IsActive);
        _agentPresetLabel.Text = FormatAgentPresetName(active);
    }

    private static string FormatAgentPresetName(AgentPresetInfo? preset) =>
        preset is null || (preset.Id == "builtin-general" && (string.IsNullOrWhiteSpace(preset.Name) || preset.Name == "通用助手"))
            ? "标准模式"
            : preset.Name;

    /// <summary>空状态 Hero 内的工作区选择器（P8d D1，与侧栏共用同一 owner）。</summary>
    public WorkspacePickerControl? HeroWorkspacePicker => _heroWorkspaceHost.Child as WorkspacePickerControl;

    /// <summary>挂载空状态 Hero 的工作区 chip（dsh rc.3 EmptyHero 表面）。</summary>
    public void AttachWorkspacePicker(WorkspacePickerOwner owner)
    {
        _heroWorkspaceHost.Child = WorkspacePickerFactory.Create(owner, WorkspacePickerSurface.EmptyHero);
        _heroWorkspaceHost.IsVisible = true;
    }

    /// <summary>当前显示的条目（按 Id 索引，便于流式更新时就地替换）。</summary>
    private readonly List<ConversationItem> _items = [];

    /// <summary>
    /// 渲染用的根序列：过程组 + 独立条目（M15）。
    /// </summary>
    /// <remarks>
    /// <b>为什么渲染绑它而不是 <c>_items</c></b>：过程组的标题要接在组前面，
    /// 而虚拟化列表按"根"构建容器。直接绑扁平条目就没法插组标题。
    /// <para>
    /// <c>_items</c> 仍是唯一真源——这个列表每次 <see cref="Refresh"/> 从它
    /// 重算，不单独维护状态，避免两份数据不同步。
    /// </para>
    /// </remarks>
    private readonly List<ConversationRoot> _roots = [];

    /// <summary>
    /// 当前的工作详情策略（M16）。
    /// </summary>
    /// <remarks>
    /// 默认 <c>detailed</c>，与 dsh 的 <c>DEFAULT_TRANSCRIPT_VIEW_MODE</c> 一致。
    /// 用户在设置页改档位时经 <see cref="SetPresentation"/> 更新。
    /// </remarks>
    private ChatPresentationPolicy _presentation = ChatPresentation.Resolve(ChatPresentation.DefaultMode);

    /// <summary>
    /// 条目 → 所属轮次。**旁挂而不改契约**。
    /// </summary>
    /// <remarks>
    /// <b>为什么不在 <c>ConversationItem</c> 上加 TurnId</b>：
    /// 那是线格式的一部分，加字段等于改协议，而引擎侧的
    /// <c>ItemAddedEvent</c> 已经带了 TurnId——我们只是没往下传。
    /// 旁挂表让"契约不动"和"分组有依据"两件事同时成立，
    /// 与 <c>_stoppedAssistantIds</c> 是同一手法。
    /// <para>
    /// M15 的轮次分组全靠这张表：没有它就无法判断"哪几条属于同一轮"。
    /// </para>
    /// </remarks>
    private readonly Dictionary<string, string> _itemTurn = new(StringComparer.Ordinal);

    /// <summary>
    /// 轮次 → 状态（M15 折叠判定）。
    /// </summary>
    /// <remarks>
    /// <b>必须旁挂</b>：<see cref="TurnCompletedEvent"/> 不改任何条目，
    /// 但它决定"这一轮的组该不该收起"。契约里没有"条目带轮次状态"这种东西，
    /// 也不该为它加字段（那是改协议）。
    /// <para>
    /// 没有记录的轮次一律当"未关闭"——宁可多摊开，也不要误折正在发生的组。
    /// </para>
    /// </remarks>
    private readonly Dictionary<string, TurnStatus> _turnStatus = new(StringComparer.Ordinal);

    /// <summary>
    /// 自动贴底开关。
    /// </summary>
    /// <remarks>
    /// 用户往上滚看历史时不该被新消息拽回底部——那是最烦人的交互之一。
    /// 只有"本来就在底部附近"时才自动跟随。
    /// <para>
    /// <b>阈值 25px，不是 80px</b>。原实现写 80 是凭手感定的；dsh 的
    /// <c>use-chat-reading.ts:7</c> 定义 <c>FOLLOW_THRESHOLD = 24</c>，
    /// 而采样调用处（同文件 :277）传的是 <c>FOLLOW_THRESHOLD + 1</c>，
    /// 实际生效 25。80 与 25 的可观察差别很大：用户上滚一行（约 20px）时，
    /// 80 仍判定"在底部"并把视图拽回去，25 则正确停止跟随。
    /// </para>
    /// </remarks>
    private bool _stickToBottom = true;

    /// <summary>当前是否处于"贴底"状态，供诊断与按钮显隐。</summary>
    public bool IsStickingToBottom => _stickToBottom;

    /// <summary>上一次 ScrollChanged 时的偏移，用来区分"用户上滚"与"内容变长"。</summary>
    private double _lastOffset;

    /// <summary>上一次 ScrollChanged 时的内容高度，用来识别 ItemsSource 重建导致的高度缩水。</summary>
    private double _lastExtent;

    /// <summary>上一轮的基准是否有效。ItemsSource 重建后为 false，跳过一轮判断。</summary>
    private bool _baselineKnown;

    /// <summary>本轮连续补滚的轮数，防止 ScrollChanged 自激。</summary>
    /// <remarks>
    /// 只在"仍没到底"时递增，到底或用户接管时归零。
    /// 上限 8 轮足够覆盖虚拟化列表的几轮测量（实测 2–3 轮就到底）。
    /// </remarks>
    private int _compensationRounds;

    /// <summary>补滚轮数上限。</summary>
    private const int MaxCompensationRounds = 8;

    private readonly Avalonia.Controls.Button _scrollToBottom;

    /// <summary>会话历史分页窗口与滚动锚点状态（P8g M14）。</summary>
    private readonly ConversationHistoryWindow _historyWindow = new();
    private readonly Border _loadEarlierBar;
    private readonly TKCode.Arc.Button _loadEarlierButton;
    private bool _positioningHistory;
    private double? _lastCompensatedOffset;

    /// <summary>分页历史窗口（供诊断与无头检查断言）。</summary>
    public ConversationHistoryWindow HistoryWindow => _historyWindow;

    /// <summary>顶部「加载更早」容器条（无头检查用）。</summary>
    public Border LoadEarlierBarForProbe => _loadEarlierBar;

    /// <summary>顶部「加载更早」Arc 按钮（无头检查用）。</summary>
    public TKCode.Arc.Button LoadEarlierButtonForProbe => _loadEarlierButton;

    /// <summary>最近一次锚点补偿算出的目标偏移（无头检查用）。</summary>
    public double? LastCompensatedOffsetForProbe => _lastCompensatedOffset;

    public ConversationView()
    {
        _loadEarlierButton = new TKCode.Arc.Button
        {
            Content = "加载更早",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _loadEarlierButton.Click += (_, _) => LoadEarlier();

        _loadEarlierBar = new Border
        {
            IsVisible = false,
            Padding = new Thickness(0, 10, 0, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = _loadEarlierButton,
        };

        _list = new ItemsControl
        {
            ItemsSource = _roots,
            ItemTemplate = new FuncDataTemplate<ConversationRoot>((root, _) =>
                root switch
                {
                    null => null,
                    IndependentRoot independent => BuildItem(independent.Item),
                    TurnProcessRoot turn => BuildTurnProcess(turn),
                    ProcessGroupRoot group => BuildProcessGroup(group),
                    _ => null,
                }),
            // 虚拟化：1000 条不进视觉树，只构建可见的那部分
            ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel?>( 
                () => new VirtualizingStackPanel()),
            Margin = new Thickness(0),
        };

        _emptyHint = BuildEmptyHero();

        var scrollContent = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxWidth = ConversationMetrics.ContentWidthMin + ConversationMetrics.Gutter * 2,
            Children = { _loadEarlierBar, _list, _runStatus },
        };

        _scroll = new ScrollArea
        {
            // 顶部「加载更早」+ 列表 + 状态行放进同一个滚动内容。
            //
            // 状态行必须**在滚动区里**：它是"即将出现新内容"的指示，
            // 放在滚动区外（比如审批区那一行）的话，用户上滚看历史时
            // 它就跟着消失了——而那正是最需要知道"还在跑吗"的时刻。
            //
            // 用 Arc 的 ScrollArea（P8a A13）：常驻细悬浮滚动条贴合 dsh 的 5px 细条；
            // FadeLength 设 0，因为底部已有 36px 专属渐变遮罩，避免双重渐隐。
            Content = scrollContent,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };

        _scrollToBottom = new Avalonia.Controls.Button
        {
            Content = new TKCode.Arc.Icons.Lucide.LucideIcon
            {
                Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronDown,
                Size = 16,
            },
            Width = ConversationMetrics.ScrollToBottomSize,
            Height = ConversationMetrics.ScrollToBottomSize,
            CornerRadius = new CornerRadius(ConversationMetrics.ScrollToBottomSize / 2),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, ConversationMetrics.ScrollToBottomInset),
            IsVisible = false,
            BorderThickness = new Thickness(1),
        };
        DshTheme.Bind(_scrollToBottom, Avalonia.Controls.Button.BackgroundProperty, () => DshTheme.ButtonElevatedFill);
        DshTheme.Bind(_scrollToBottom, Avalonia.Controls.Button.BorderBrushProperty, () => DshTheme.BorderL3);
        AutomationProperties.SetName(_scrollToBottom, "回到底部");

        // 订阅放在按钮构造**之后**：ScrollChanged 会在构造期间触发，
        // 先订阅会拿到 null 的 _scrollToBottom（CS8602 抓到的就是这个顺序问题）
        _scroll.ScrollChanged += (_, _) =>
        {
            var extent = _scroll.Extent.Height;
            var offset = _scroll.Offset.Y;
            var viewport = _scroll.Viewport.Height;

            if (_positioningHistory) return;

            // 布局还没完成（视口或内容为 0）时不做任何判断：
            // 此时的 distance 是个无意义的大数，会把跟随状态打成"已暂停"
            if (viewport <= 0 || extent <= 0)
            {
                _lastOffset = offset;
                _lastExtent = extent;
                _baselineKnown = true;
                return;
            }

            // 基准未知（刚重建过 ItemsSource）：只记录，不判断
            if (!_baselineKnown)
            {
                _lastOffset = offset;
                _lastExtent = extent;
                _baselineKnown = true;
                return;
            }

            var distance = extent - offset - viewport;

            // **区分"用户上滚"与"内容变长"**。
            //
            // 这是第一版写错的地方，症状是"载入后没滚到底"：
            // 内容追加时 Extent 先变大、Offset 还没跟上，`distance`
            // 一瞬间变得很大，于是被判成"用户滚走了"→ 跟随被关掉 →
            // 排队中的滚底回调又被守卫拦下 → 停在中途。
            //
            // 正确的判据不是"离底部多远"，而是**Offset 有没有变小**：
            //   - Offset 变小、且内容没缩水 → 用户往上滚了 → 暂停跟随
            //   - Offset 没变或变大、内容变长  → 系统追加内容 → 继续跟随
            //   - Extent 缩水（ItemsSource 重建）→ 两者的比较无意义，跳过
            var contentShrank = extent < _lastExtent - 0.5;
            var offsetWentUp = offset < _lastOffset - 0.5;

            // 内容又变长了 → 布局在往前推进，允许再补一次滚
            if (extent > _lastExtent + 0.5) _compensationRounds = 0;

            if (!contentShrank && offsetWentUp)
                _stickToBottom = false;
            else if (distance <= ConversationMetrics.FollowThreshold)
                _stickToBottom = true;   // 用户自己滚回来了，重新贴底

            _lastOffset = offset;
            _lastExtent = extent;

            // 不在底部才显示"回到底部"
            _scrollToBottom.IsVisible = !_stickToBottom && extent > viewport;

            // **跟随中但还没到底 → 补滚**。
            //
            // 这是第二个必须补的地方，也是"载入后卡在中途"的真正原因：
            // 虚拟化列表的 Extent 是**分几轮**长出来的——先建可见容器、
            // 再测量、再扩充。每次 Add 只排一次滚底，滚动时 Extent 还没
            // 最终定下来，于是停在半路（实测窄栏停在距底 572px）。
            //
            // 判据加上 `!contentShrank`：重建 ItemsSource 时的缩水是
            // 中间态，那时补滚会把新内容的滚动位置搞乱。
            //
            // 防自激：补滚会再次触发 ScrollChanged，若那时仍没到底会继续
            // 排队，形成"滚一点→再排一次"的活锁，UI 线程永远忙。
            // 上限 8 次；超过就放弃这一轮，等下一次真正的内容增长重置。
            //
            // **原来这里是个死字段**：`_compensating` 有声明、有读、有重置，
            // 但**没有任何一处把它置为 true**——注释写着"只允许一层"，
            // 实际一层也没限。这类"注释描述了不存在的机制"比没注释更糟，
            // 因为它让人以为已经防住了。
            if (_stickToBottom && !contentShrank && distance > 1)
            {
                if (++_compensationRounds <= MaxCompensationRounds)
                    QueueScrollToBottom();
            }
            else
            {
                _compensationRounds = 0;   // 到底了或用户接管了，计数归零
            }
        };

        ToolTip.SetTip(_scrollToBottom, "回到底部");

        _scrollToBottom.Click += (_, _) => ScrollToBottom();

        var grid = new Grid();
        grid.Children.Add(_scroll);
        grid.Children.Add(_emptyHint);
        grid.Children.Add(_scrollToBottom);

        // 轮次导航轨道：右侧竖排刻度（M13），浮在消息流之上。
        // 放在这个 Grid 里（不是外层根 Grid）——它只覆盖消息流区域，
        // 不该盖住顶部信息栏与输入区。
        _turnRail = BuildTurnRail();
        grid.Children.Add(_turnRail);

        // 输入区固定在下方，消息流占剩余空间。
        // 用 Grid 两行而不是把 Composer 叠在 ScrollViewer 上——叠上去会遮住
        // 最后几条消息，而"审批卡片被输入框挡住"正是 P6 判据明确要避免的。
        BuildHeader();

        // 5 行网格：顶栏 | 消息流(或空白态上方弹性留白) | 附着卡片 | 输入区(含上方工作区/模式条) | 空白态下方弹性留白
        // 空白新会话时 Row 4 = 1.15*，让 Hero + 工作区/模式条 + Composer 整体垂直居中（1:1 对齐 dsh）；
        // 有消息后 Row 4 归 0，Composer 贴底、消息流占满中区。
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,1.15*") };
        _rootGrid = root;

        Grid.SetRow(Header, 0);
        root.Children.Add(Header);

        Grid.SetRow(grid, 1);
        root.Children.Add(grid);

        // 后台任务托盘、交付物卡片、审批区与提问附着区在消息流下方、输入区上方：不遮挡输入框（P6 / P8d D2 / D3 / D5），
        // 也不被虚拟化回收；套一层限高 ScrollArea 防止大卡片把消息视口压扁到 0px
        Deliverables.IsVisible = false;
        Deliverables.DismissRequested += () => Deliverables.Apply(null);
        var attachedDock = new ScrollArea
        {
            MaxHeight = 340,
            MaxWidth = ConversationMetrics.ContentWidthMin + ConversationMetrics.Gutter * 2,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Auto,
            FadeLength = 0,
            Content = new StackPanel
            {
                Children = { BackgroundTasks, Deliverables, _approvalHost, _questionHost },
            },
        };
        Grid.SetRow(attachedDock, 2);
        root.Children.Add(attachedDock);

        // 输入区上方工作区与 Agent 模式条（对齐 DSH ConversationRoot.module.css:696-706：同高 28px 透明 Ghost chip，gap 2-4px）
        var agentModePicker = BuildAgentPresetPicker();
        var composerContextBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 8),
            Children = { _heroWorkspaceHost, agentModePicker },
        };
        _composerContextBar = composerContextBar;

        // 对齐 dsh 桌面端中区内容列宽：clamp(680, 中栏宽 × 0.64, 920)，宽屏居中留白、窄屏左右留 16px、底部留 16px
        Composer.HorizontalAlignment = HorizontalAlignment.Stretch;
        Composer.SetHeroMode(true);
        var composerColumn = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxWidth = ConversationMetrics.ContentWidthMin,
            Margin = new Thickness(16, 0, 16, 16),
            Children = { composerContextBar, Composer },
        };
        Grid.SetRow(composerColumn, 3);
        root.Children.Add(composerColumn);

        void SyncContentColumnWidth(double centerWidth)
        {
            if (centerWidth <= 0) return;
            var contentWidth = ConversationMetrics.ContentWidth(centerWidth);
            composerColumn.MaxWidth = contentWidth;
            Composer.MaxWidth = contentWidth;
            var outerWidth = contentWidth + ConversationMetrics.Gutter * 2;
            scrollContent.MaxWidth = outerWidth;
            attachedDock.MaxWidth = outerWidth;
        }

        // 布局完成后同步内容列宽与右侧轮次导航轨道（宽栏居中 clamp(680, 64%, 920)，窄栏自动收缩）
        SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width <= 0) return;
            SyncContentColumnWidth(e.NewSize.Width);
            RefreshTurnRail();
        };

        // 输入区上方的渐变遮罩（dsh `ConversationRoot.module.css:507-530`）。
        var mask = new Border
        {
            Height = ConversationMetrics.ComposerMaskHeight,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
        };
        DshTheme.Bind(mask, () =>
        {
            var bg = DshTheme.PageBackground;
            mask.Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(DshTheme.WithAlpha(bg, 0), 0),
                    new GradientStop(bg, 1),
                },
            };
        });

        Grid.SetRow(mask, 1);
        root.Children.Add(mask);

        Content = root;

        // 发送 / 停止转发给宿主：本类不认识引擎，只负责把意图交出去
        Composer.Submitted += text => MessageSubmitted?.Invoke(text);
        Composer.SubmittedWithAttachments += (text, attachments) =>
            MessageSubmittedWithAttachments?.Invoke(text, attachments);
        Composer.StopRequested += () => StopRequested?.Invoke();
    }


    /// <summary>用户在输入区提交了一条消息。</summary>
    public event Action<string>? MessageSubmitted;

    /// <summary>用户在输入区提交了一条消息并附带附件 / @ 引用路径。</summary>
    public event Action<string, IReadOnlyList<string>>? MessageSubmittedWithAttachments;

    /// <summary>用户请求停止当前回合。</summary>
    public event Action? StopRequested;

    /// <summary>用户点击顶栏右上角「工作区文件」图标。</summary>
    public event Action? OpenFilesRequested;

    /// <summary>用户点击顶栏右上角「刷新会话」图标。</summary>
    public event Action? RefreshSessionRequested;

    /// <summary>用户从顶栏「更多」菜单点击「打开设置」。</summary>
    public event Action? OpenSettingsRequested;

    /// <summary>用户从顶栏「更多」菜单点击「命令面板」。</summary>
    public event Action? OpenCommandPaletteRequested;

    /// <summary>用户从顶栏「更多」菜单切换工作详情模式（compact/standard/detailed/verbose）。</summary>
    public event Action<string>? PresentationModeRequested;

    /// <summary>
    /// 灌入自检数据，验证每种条目的渲染。
    /// </summary>
    /// <remarks>
    /// <b>为什么需要自检模式</b>：没有 provider 时跑不了真实对话，
    /// 而消息流的核心是"每种条目能否正确渲染"——这不需要真实模型。
    /// 它还能覆盖真实对话里难复现的边界：未知 kind、Unknown 状态、超长工具输出。
    /// <para>
    /// 用 <c>DOUGONG_UI_SELFTEST=1</c> 启用。
    /// </para>
    /// </remarks>
    public void LoadSelfTestData()
    {
        // 自检数据里放一条审批，让"审批卡片是否真的渲染出来"可观测。
        // 审批是 P6 唯一会阻塞回合的交互，坏了没人会发现——用户只会以为卡了。
        //
        // 注意：这条只验证**卡片渲染**，不走 MainWindow.ShowApproval，
        // 所以 dump 里"待决锁=False"是符合预期的——锁由宿主在真实事件里上。
        // 真实审批链路的检查在 ApprovalChecks（断言锁与卡片互斥）。
        AddApproval(new ApprovalCard(new ApprovalRequest(
            RequestId: "req-selftest",
            SessionId: "sess-selftest",
            TurnId: "turn-selftest",
            InvocationId: "inv-selftest",
            ToolName: "write_file",
            Summary: "写入文件 README.md",
            ArgumentsJson: "{\"path\":\"README.md\",\"content\":\"…\"}",
            PermissionScope: "Write",
            ExpiresAt: DateTimeOffset.Now.AddMinutes(5),
            MayHaveIrreversibleEffects: true)));

        var now = DateTimeOffset.Now;
        var seq = 0;
        string NextId() => $"selftest-{++seq}";

        // 自检覆盖**三轮**，不是一轮：
        // ① 轮次导航条要求 ≥2 轮才显示，单轮的数据永远验不到它；
        // ② 折叠的"跨轮次必须断组"规则也要多轮才看得见。
        // 每轮都标为已完成——折叠只在 turnClosed 时发生（dsh 语义）。
        const string Turn1 = "turn-selftest-1";
        const string Turn2 = "turn-selftest-2";
        const string Turn3 = "turn-selftest-3";
        const string SelfTestTurnId = Turn2;   // 工具那批挂第 2 轮

        Add(new UserMessageItem { Id = NextId(), At = DateTimeOffset.Now, Text = "帮我读一下 README.md" }, Turn1);

        Add(new AssistantMessageItem
        {
            At = DateTimeOffset.Now,
           Id = NextId(),
            Text = "好的，我先读文件。**这是加粗**，`这是行内代码`。\n\n```csharp\nvar x = 1;\n```",
        }, Turn1);

        // 流式条目：验证 Stream 路径（Push + Complete）
        Add(new AssistantMessageItem
        {
            At = DateTimeOffset.Now,
           Id = NextId(),
            Text = "## 流式渲染验证\n\n这段文字通过 **MarkdownStream.Push** 推入，"
                 + "不是重设 Text。如果标题和加粗都正常，说明 Stream 路径可用。",
            IsStreaming = true,
        }, Turn1);

        // 工具：五种状态各来一个
        foreach (var (status, label, toolName) in new[]
        {
            // 工具名故意取 dsh 表内的不同类别：这样截图里能直接验证
            // 标题合成（已读取文件 → 执行了命令 → …），而不是清一色
            // 落到 tools 的「已调用工具」。
            (IpcToolCallStatus.Succeeded, "成功", "read"),
            (IpcToolCallStatus.Failed, "失败", "bash"),
            (IpcToolCallStatus.Rejected, "被拒绝", "write"),
            (IpcToolCallStatus.Cancelled, "已取消", "web_search"),
            (IpcToolCallStatus.Unknown, "结果未知", "grep"),
        })
        {
            // 挂到自检轮次上并标为已关闭：这样 detailed 档（默认）
            // 才真的会折——不挂轮次的话它们永远当"当前轮"，永远平铺，
            // 分组标题可折这件事就没被验证到。
            Add(new IpcToolCallItem
            {
                At = DateTimeOffset.Now,
                Id = NextId(),
                InvocationId = $"inv-{label}",
                ToolName = toolName,
                ArgumentsJson = "{\"path\":\"README.md\"}",
                ResultText = $"（{label} 的输出）",
                Diagnostic = status == IpcToolCallStatus.Unknown
                    ? "结果未知：可能已执行，请人工核实，不要重试。"
                    : null,
                Status = status,

                // 两段耗时：成功的那条两段都有，其余只演一种情形，
                // 用来验证 §6.6 的四行映射规则都显示对。
                ApprovalElapsed = status switch
                {
                    IpcToolCallStatus.Succeeded => TimeSpan.FromMilliseconds(1200),
                    IpcToolCallStatus.Rejected => TimeSpan.FromMilliseconds(3400),
                    _ => null,
                },
                ExecutionElapsed = status switch
                {
                    IpcToolCallStatus.Succeeded => TimeSpan.FromMilliseconds(45),
                    IpcToolCallStatus.Failed => TimeSpan.FromMilliseconds(12),
                    _ => null,
                },
            }, SelfTestTurnId);
        }

        // 该轮次已结束：上面的工具因此在 standard/detailed 档下默认收起。
        _turnStatus[Turn1] = TurnStatus.Completed;
        _turnStatus[Turn2] = TurnStatus.Completed;
        _turnStatus[Turn3] = TurnStatus.Completed;

        // JSON 输出：验证 Arc 的 JsonOutput 着色与十行折叠
        Add(new IpcToolCallItem
        {
            At = DateTimeOffset.Now,
            Id = NextId(),
            InvocationId = "inv-json",
            ToolName = "read_config",
            ArgumentsJson = "{\"path\":\"appsettings.json\",\"depth\":2}",
            ResultText = "{\"name\":\"dougong\",\"version\":\"0.1.5\",\"features\":[\"ipc\",\"slots\",\"plugins\"],"
                         + "\"limits\":{\"context\":200000,\"output\":8192}}",
            Status = IpcToolCallStatus.Succeeded,
            ExecutionElapsed = TimeSpan.FromMilliseconds(8),
        }, SelfTestTurnId);

        Add(new PlanItem
        {
            At = DateTimeOffset.Now,
           Id = NextId(),
            Steps =
            [
                new PlanStep("读取文件", "completed", "high"),
                new PlanStep("分析内容", "in_progress", "medium"),
                new PlanStep("给出建议", "pending", "low"),
            ],
        }, Turn3);

        Add(new NoticeItem
        {
            At = DateTimeOffset.Now,
           Id = NextId(),
            Level = NoticeLevel.Warning,
            Text = "上下文已压缩：移除 12 条消息，约 48000 → 12000 tokens。模型看到的不再是完整历史。",
        }, Turn3);

        // 推理内容：SDK 0.1.1 起有 ReasoningDelta 实时事件，
        // 但是否出现取决于 provider（只有思考模式的模型才给）
        Add(new ReasoningItem
        {
            At = DateTimeOffset.Now,
           Id = NextId(),
            Text = "（推理示例）用户要看的是默认布局对不对。先确认三栏尺寸，"
                 + "再看消息流里每种条目是否都渲染。等等——这里要注意 JSON 输出那一档，"
                 + "它走的是折叠路径，和纯文本不一样。",
        }, Turn3);

        Add(new AssistantMessageItem
        {
            At = DateTimeOffset.Now,
           Id = NextId(),
            Text = string.Join(Environment.NewLine,
                Enumerable.Range(1, 30).Select(i => $"第 {i} 行：用于测试长文本与滚动。")),
        }, Turn3);

        Console.Error.WriteLine($"[ui] 自检数据已灌入：{_items.Count} 条");
    }

    /// <summary>
    /// 自检：往 composer 加一个附件，验证附件条的渲染。
    /// </summary>
    /// <remarks>
    /// <b>为什么要这一步</b>：附件的真实入口是系统文件选择器，
    /// 自动化测试点不到它。所以这里直接往 <c>Attachments</c> 集合塞一个条目，
    /// 验证"有了附件之后界面上真的看得见"——至于选择器本身，
    /// 那是 Avalonia 的能力，不是我们的逻辑。
    /// </remarks>
    public void LoadAttachmentSelfTest()
    {
        Composer.Inner.Attachments.Add(new AiAttachment
        {
            Id = "attach-selftest",
            Name = "README.md",
            Size = 2150,   // 字节；控件自己格式化
            Kind = AiAttachmentKind.File,
            Status = AiAttachmentStatus.Ready,
        });

        Console.Error.WriteLine($"[ui] 自检附件已加入：{Composer.Inner.Attachments.Count} 个");
    }

    /// <summary>
    /// 灌入压力数据，验证虚拟化。
    /// </summary>
    /// <remarks>
    /// <b>为什么单独一个模式</b>：1000 条消息的滚动性能不能靠看——必须看
    /// 视觉树里实际构建了多少个容器。虚拟化生效时，1000 条只该有
    /// 十几到几十个可视化条目；没生效时会构建全部 1000 个。
    /// <para>
    /// 用 <c>DOUGONG_UI_STRESS=1000</c> 启用（数字为条数）。
    /// </para>
    /// </remarks>
    public void LoadStressData(int count)
    {
        var started = DateTimeOffset.Now;

        for (var i = 1; i <= count; i++)
        {
            // 混合条目类型，更接近真实负载
            if (i % 10 == 0)
            {
                _items.Add(new IpcToolCallItem
                {
                    At = DateTimeOffset.Now,
                    Id = $"stress-{i}",
                    InvocationId = $"inv-{i}",
                    ToolName = "read_file",
                    ArgumentsJson = "{}",
                    ResultText = $"第 {i} 条工具输出",
                    Status = IpcToolCallStatus.Succeeded,
                });
            }
            else
            {
                _items.Add(new AssistantMessageItem
                {
                    At = DateTimeOffset.Now,
                   Id = $"stress-{i}",
                    Text = $"第 {i} 条消息。用于验证虚拟化：如果 1000 条全部构建，"
                         + "视觉树会膨胀到几千个节点，滚动明显发卡。",
                });
            }
        }

        Refresh();

        var elapsed = DateTimeOffset.Now - started;
        Console.Error.WriteLine($"[stress] 灌入 {count} 条，耗时 {elapsed.TotalMilliseconds:0}ms");
    }

    /// <summary>清空（切换会话时）。</summary>
    public void Clear()
    {
        _items.Clear();
        _roots.Clear();
        _itemTurn.Clear();
        _turnStatus.Clear();
        _stoppedAssistantIds.Clear();
        _expandedGroups.Clear();
        _collapsedGroups.Clear();
        _expandedTurns.Clear();
        _collapsedTurns.Clear();
        _expandedReasoning.Clear();
        _expandedSkills.Clear();
        _feedbackRatings.Clear();
        _approvalHost.Children.Clear();
        _approvalCards.Clear();
        _historyWindow.Clear();
        _turnRunning = false;
        _runStatus.Stop();
        _currentTurnId = null;
        _lastCompensatedOffset = null;
        _baselineKnown = false;
        _compensationRounds = 0;
        _lastOffset = 0;
        _lastExtent = 0;
        _list.ItemsSource = null;
        _list.ItemsSource = _roots;
        _emptyHint.IsVisible = true;
        _hasSessionTitle = false;
        SyncHeaderChrome();
        _stickToBottom = true;
        _scrollToBottom.IsVisible = false;
        UpdateLoadEarlierBar();
        RefreshTurnRail();
    }

    /// <summary>
    /// 按分页窗口载入完整会话快照（P8g M14）：首屏仅挂载最新一页轮次，
    /// 更早轮次留在窗口外供顶部「加载更早」按钮与 M13 导航条未加载刻度按需前插。
    /// </summary>
    public void LoadSessionTurns(
        IReadOnlyList<TurnSnapshot> turns,
        int? initialPageTurns = null, bool preserveReadingPosition = false)
    {
        ArgumentNullException.ThrowIfNull(turns);
        var following = !preserveReadingPosition || _stickToBottom;
        var anchor = following ? null : CaptureReadingPosition();
        var selectedTurn = preserveReadingPosition ? _currentTurnId : null;
        if (preserveReadingPosition)
        {
            var oldest = _historyWindow.AllTurnIds.FirstOrDefault(_historyWindow.IsTurnLoaded);
            for (var i = 0; i < turns.Count; i++)
                if (turns[i].Id == oldest)
                {
                    initialPageTurns = turns.Count - i;
                    break;
                }
        }
        Clear();

        var visibleTurns = _historyWindow.LoadSession(turns, initialPageTurns);
        foreach (var turn in visibleTurns)
        {
            RestoreTurnStatus(turn);
            foreach (var item in turn.Items)
            {
                _itemTurn[item.Id] = turn.Id;
                _items.Add(item);
            }

            _currentTurnId = turn.Id;
        }

        if (!following && selectedTurn is not null && _turnStatus.ContainsKey(selectedTurn))
            _currentTurnId = selectedTurn;
        _stickToBottom = following;
        Refresh();
        if (anchor is not null) RestoreReadingPosition(anchor);
        if (_items.Count > 0 && _stickToBottom)
            QueueScrollToBottom();
    }

    /// <summary>
    /// 向前加载更早一页历史轮次并执行滚动锚点补偿（P8g M14）。
    /// </summary>
    /// <returns>本次新前插进消息流的条目数。</returns>
    public int LoadEarlier(int? stepTurns = null)
    {
        return PrependTurns(_historyWindow.LoadEarlier(stepTurns), preservePosition: true);
    }

    public int LoadEarlierThrough(string turnId) =>
        PrependTurns(_historyWindow.LoadThroughTurn(turnId), preservePosition: true);

    private int PrependTurns(IReadOnlyList<TurnSnapshot> earlierTurns, bool preservePosition)
    {
        if (earlierTurns.Count == 0) return 0;
        var anchor = preservePosition ? CaptureReadingPosition() : null;

        var prepended = new List<ConversationItem>();
        foreach (var turn in earlierTurns)
        {
            RestoreTurnStatus(turn);
            foreach (var item in turn.Items)
            {
                _itemTurn[item.Id] = turn.Id;
                prepended.Add(item);
            }
        }

        // 加载历史时主动解除贴底跟随，避免下一帧把用户拽回底部
        _stickToBottom = false;
        _positioningHistory = true;
        try
        {
            _items.InsertRange(0, prepended);
            Refresh();
            if (anchor is not null) RestoreReadingPosition(anchor);
        }
        finally
        {
            _positioningHistory = false;
        }
        return prepended.Count;
    }

    private void RestoreTurnStatus(TurnSnapshot turn)
    {
        _turnStatus[turn.Id] = turn.Status;
        if (turn.Status == TurnStatus.Cancelled && turn.Items.OfType<AssistantMessageItem>().LastOrDefault() is { } last)
            _stoppedAssistantIds.Add(last.Id);
    }

    private void RestoreReadingPosition(ScrollAnchorSnapshot anchor)
    {
        _positioningHistory = true;
        try
        {
            UpdateLayout();
            var offset = ConversationHistoryWindow.ComputeCompensatedOffset(
                anchor.ExtentBefore, anchor.OffsetBefore, _scroll.Extent.Height, _scroll.Viewport.Height);
            if (anchor.AnchorItemId is { } id)
            {
                var index = _roots.FindIndex(root => FirstItem(root).Id == id);
                if (RowTop(index) is { } top) offset = top - anchor.ViewportY;
            }
            SetHistoryOffset(offset);
            _lastCompensatedOffset = _scroll.Offset.Y;
        }
        finally
        {
            _positioningHistory = false;
        }
    }

    private static ConversationItem FirstItem(ConversationRoot root) => root switch
    {
        IndependentRoot independent => independent.Item,
        ProcessGroupRoot group => group.Items[0],
        TurnProcessRoot turn => turn.Groups[0].Items[0],
        _ => throw new ArgumentOutOfRangeException(nameof(root)),
    };

    private ScrollAnchorSnapshot? CaptureReadingPosition()
    {
        if (_scroll.Viewport.Height <= 0) return null;
        var offset = _scroll.Offset.Y;
        var extent = _scroll.Extent.Height;
        foreach (var row in _list.GetRealizedContainers())
        {
            var top = row.TranslatePoint(default, (Control)_scroll.Content!)?.Y;
            if (top is null || top + row.Bounds.Height <= offset || top >= offset + _scroll.Viewport.Height)
                continue;
            var index = _list.IndexFromContainer(row);
            if (index >= 0)
                return new(extent, offset, FirstItem(_roots[index]).Id, top.Value - offset);
        }
        return new(extent, offset, null);
    }

    private double? RowTop(int index)
    {
        if (index < 0 || _scroll.Viewport.Height <= 0) return null;
        if (_list.ContainerFromIndex(index) is null)
        {
            _list.ScrollIntoView(index);
            UpdateLayout();
        }
        return _list.ContainerFromIndex(index)?.TranslatePoint(default, (Control)_scroll.Content!)?.Y;
    }

    private void SetHistoryOffset(double offset)
    {
        _scroll.Offset = new Vector(_scroll.Offset.X, offset);
        _lastOffset = _scroll.Offset.Y;
        _lastExtent = _scroll.Extent.Height;
        _baselineKnown = true;
        var distance = _lastExtent - _lastOffset - _scroll.Viewport.Height;
        _scrollToBottom.IsVisible = _lastExtent > _scroll.Viewport.Height
            && distance > ConversationMetrics.FollowThreshold;
    }

    private void UpdateLoadEarlierBar()
    {
        _loadEarlierBar.IsVisible = _historyWindow.HasEarlier;
        _loadEarlierButton.Content = _historyWindow.FormatLoadEarlierLabel();
    }

    /// <summary>追加条目。</summary>
    public void Add(ConversationItem item)
    {
        _items.Add(item);
        Refresh();

        if (_stickToBottom) QueueScrollToBottom();
    }

    /// <summary>
    /// 新增一个条目，并记录它属于哪个轮次。
    /// </summary>
    /// <param name="turnId">
    /// 所属轮次。<c>ItemAddedEvent</c> 一直带着它，此前在
    /// <c>MainWindow</c> 里被丢掉了——M15 的分组需要它。
    /// </param>
    public void Add(ConversationItem item, string? turnId)
    {
        if (turnId is { Length: > 0 })
        {
            _itemTurn[item.Id] = turnId;
            _historyWindow.RecordLiveTurn(turnId);

            // 最新出现的轮次就是"当前正在读的那一轮"——轨道上它最长。
            // dsh 用滚动位置算 activeTurn；我们没有逐轮的滚动锚点，
            // 用"最后一条消息属于哪轮"是同一含义的近似，且不会指错方向。
            _currentTurnId = turnId;
        }

        Add(item);
    }

    /// <summary>某条目所属的轮次；没记录过返回 null。</summary>
    public string? TurnIdOf(ConversationItem item) =>
        _itemTurn.TryGetValue(item.Id, out var t) ? t : null;

    /// <summary>
    /// 记录一个轮次的状态（M15 折叠判定需要）。
    /// </summary>
    /// <remarks>
    /// <b>为什么要单独的旁挂表</b>：<see cref="TurnCompletedEvent"/> 不改任何条目，
    /// 但从它到达那一刻起，**已有的组**就该按"已关闭"重新判定折叠。
    /// 只靠条目内容和 <see cref="ProcessGrouping"/> 推不出这件事。
    /// <para>
    /// 有记录的轮次但状态是 <see cref="TurnStatus.Running"/>，与"没有记录"
    /// 在折叠判定上等价（都当未关闭处理），所以不必为 TurnStarted 单独写表项。
    /// </para>
    /// </remarks>
    public void SetTurnStatus(string turnId, TurnStatus status)
    {
        if (turnId is not { Length: > 0 }) return;
        _turnStatus[turnId] = status;
        Refresh();
    }

    /// <summary>按轮次分组后的结果（供诊断与 M15 使用）。</summary>
    /// <remarks>
    /// 保持插入顺序：<c>GroupBy</c> 在有序序列上是稳定的，轮次不会乱序。
    /// 没有 TurnId 的条目归入 <c>null</c> 组——自检数据就是这种情况，
    /// 不能因此把它们丢掉或强行塞进某个轮次。
    /// </remarks>
    public IReadOnlyList<(string? TurnId, IReadOnlyList<ConversationItem> Items)> GroupedByTurn() =>
        [.. _items
            .GroupBy(i => TurnIdOf(i))
            .Select(g => (g.Key, (IReadOnlyList<ConversationItem>)[.. g]))];

    /// <summary>已停止的助手消息 Id 集合。</summary>
    /// <remarks>
    /// <b>为什么用旁挂集合而不是给条目加字段</b>：<c>AssistantMessageItem</c>
    /// 是 SDK 的契约 record，只有 <c>Text</c> 与 <c>IsStreaming</c>——
    /// 没有"这轮被用户中止"的表达。不能改 SDK 类型，
    /// 也不该为此加一条假的"已停止"消息（那会写脏会话记录）。
    /// <para>
    /// 代价是不参与持久化：重开会话后标记会消失。当前阶段可以接受——
    /// 会话持久化（P9）尚未做，届时再决定"中止"要不要进日志。
    /// </para>
    /// </remarks>
    private readonly HashSet<string> _stoppedAssistantIds = new(StringComparer.Ordinal);

    /// <summary>给最后一条助手消息打上"已停止"标记。</summary>
    /// <remarks>
    /// 由宿主在收到 <c>TurnCompletedEvent(Cancelled)</c> 时调用。
    /// dsh 的表现是 assistant 尾部一个 11px 灰底小标签
    /// （<c>AssistantMarkdown.tsx:152-154</c>）。
    /// <para>
    /// 标记**最后一条 assistant**：用户点停止时界面上"正在生成"的就是它。
    /// 即使末尾是工具卡（中途停的），被截断的文字仍在最后那条 assistant 里。
    /// </para>
    /// </remarks>
    public void MarkLastAssistantStopped(string? turnId = null)
    {
        // 回合还在跑时不标：那是自相矛盾的状态（"正在生成"和"已停止"
        // 同时出现）。真实调用顺序是先 OnTurnEnded 再标记，
        // 但**不能依赖调用方守顺序**——这类保护要写在自己身上。
        if (_turnRunning) return;

        for (var i = _items.Count - 1; i >= 0; i--)
        {
            if (_items[i] is not AssistantMessageItem assistant || (turnId is not null && TurnIdOf(assistant) != turnId)) continue;

            if (!_stoppedAssistantIds.Add(assistant.Id)) return;   // 已标过

            Refresh();
            return;
        }
    }

    /// <summary>该助手消息是否已被标记为停止。</summary>
    public bool IsStopped(string itemId) => _stoppedAssistantIds.Contains(itemId);

    /// <summary>回合开始：显示并启动"深度求索中"状态行。</summary>
    public void OnTurnStarted()
    {
        _runStatus.IsVisible = true;
        _runStatus.Start(DateTimeOffset.Now);
        _turnRunning = true;

        // 新内容开始产生，用户期待看到它 —— 恢复跟随。
        // 这与 dsh 的行为一致：自己的提交会让阅读位置回到末尾。
        _stickToBottom = true;
        QueueScrollToBottom();
    }

    /// <summary>回合结束：隐藏状态行。</summary>
    public void OnTurnEnded()
    {
        _runStatus.Stop();
        _turnRunning = false;
    }

    /// <summary>当前是否有回合在跑。</summary>
    public bool IsTurnRunning => _turnRunning;

    /// <summary>回合是否在跑。状态行与"已停止"标记互斥用。</summary>
    private bool _turnRunning;

    /// <summary>状态行当前文本（供诊断）。</summary>
    public string RunStatusText => _runStatus.CurrentText;

    /// <summary>
    /// 排到布局之后滚到底。
    /// </summary>
    /// <remarks>
    /// <b>必须延后</b>：刚 <c>Add</c> 完时 <c>ScrollViewer.Extent</c> 还是旧值。
    /// <para>
    /// <b>要重试几轮</b>：自检/首次载入时消息是在窗口显示**之前**灌进去的，
    /// 那时连视口高度都是 0，第一次 <c>ScrollToEnd</c> 什么也不会做。
    /// 实测：只调一次时停在 offset=0（完全没滚），
    /// 窄栏下停在距底 572px。所以要连排几轮，
    /// 每轮都重新判断"是否还在跟随、是否还没到底"。
    /// </para>
    /// <para>
    /// <b>轮数有上限</b>：无限重试会在"内容永远比视口高一像素"时自激。
    /// 6 轮足够覆盖虚拟化列表的几轮测量，再多就是逻辑错了。
    /// </para>
    /// </remarks>
    private void QueueScrollToBottom()
    {
        // 只排两批：一批 Background（布局前），一批 Loaded（布局后）。
        // 用固定优先级而不是"Background + round"——后者是枚举加法，
        // 会撞上相邻优先级的语义，行为不可预期。
        QueueScrollToBottomAt(Avalonia.Threading.DispatcherPriority.Background);
        QueueScrollToBottomAt(Avalonia.Threading.DispatcherPriority.Loaded);
        QueueScrollToBottomAt(Avalonia.Threading.DispatcherPriority.Render);
    }

    private void QueueScrollToBottomAt(Avalonia.Threading.DispatcherPriority priority) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                if (!_stickToBottom) return;   // 排队期间用户可能滚走了
                _scroll.ScrollToEnd();
            },
            priority);

    /// <summary>
    /// 插入一张审批卡片。
    /// </summary>
    /// <remarks>
    /// <b>审批卡片不是 <see cref="ConversationItem"/></b>：它是**交互控件**
    /// （按钮、定时器、答复回调），塞进纯数据条目会让 IPC 契约沾上 UI 概念。
    /// 所以它放在消息流下方的独立区域，不进虚拟化列表。
    /// <para>
    /// <b>为什么在列表外</b>：虚拟化列表只构建可见条目，把带定时器的交互控件
    /// 放进去，滚出视口就会被回收——定时器还在跑，控件已经不在树上，
    /// 表现为"审批莫名其妙消失了"。审批是阻塞性的，必须常驻。
    /// </para>
    /// </remarks>
    public void AddApproval(ApprovalCard card)
    {
        _approvalCards[card.RequestId] = card;
        _approvalHost.Children.Add(card);

        // 强制滚到底：审批不处理回合就停着，出现在视口外等于让会话静默卡住。
        // 这里用**无条件**滚到底：哪怕用户正在看历史，也得让审批进入视野——
        // 它是阻塞性的，看不见就等于卡死。
        _stickToBottom = true;
        QueueScrollToBottom();
    }

    /// <summary>移除一张审批卡片（已答复）。</summary>
    /// <remarks>
    /// <b>答复后保留显示、只把按钮换成结果文字</b>，不整个删掉——
    /// 用户需要看到"我刚才拒了哪个调用"，那是回合记录的一部分。
    /// 这里只把它从"待决"集合里摘掉。
    /// </remarks>
    public void ResolveApproval(string requestId) => _approvalCards.Remove(requestId);

    /// <summary>当前未答复的审批。</summary>
    public IReadOnlyDictionary<string, ApprovalCard> PendingApprovals => _approvalCards;

    private readonly Dictionary<string, ApprovalCard> _approvalCards = new(StringComparer.Ordinal);

    private readonly StackPanel _questionHost = new();
    private readonly Dictionary<string, List<AskUserQuestionCard>> _sessionQuestions = new(StringComparer.Ordinal);
    private string? _questionSessionId;
    public event Action<UserQuestionResponse>? QuestionResponded;

    /// <summary>跨重建保留提问草稿的仓库（P8d D2）。</summary>
    public UserQuestionDraftStore QuestionDrafts { get; } = new();

    /// <summary>后台任务列表与可展开流式输出面板（P8d D5，无任务时不占位）。</summary>
    public BackgroundTasksBar BackgroundTasks { get; } = new();

    /// <summary>回合交付物卡片（P8d D3，无文件改动时不占位，支持展开行级 diff 与直达预览）。</summary>
    public DeliverableCard Deliverables { get; } = new(allowDismiss: true);

    /// <summary>插入一张附着式提问卡片（位于输入区上方，不进虚拟化列表）。</summary>
    public AskUserQuestionCard AddQuestion(UserQuestionRequest request)
    {
        if (!_sessionQuestions.TryGetValue(request.SessionId, out var cards))
            _sessionQuestions[request.SessionId] = cards = [];
        var existing = cards.Find(candidate => candidate.RequestId == request.RequestId);
        if (existing is not null) return existing;

        var card = new AskUserQuestionCard(request, QuestionDrafts);

        cards.Add(card);
        card.Responded += response =>
        {
            QuestionResponded?.Invoke(response);
            if (_questionSessionId == card.SessionId) RefreshQuestions();
        };
        if (_questionSessionId == card.SessionId) RefreshQuestions();
        return card;
    }

    public void SelectQuestionSession(string? sessionId)
    {
        _questionSessionId = sessionId;
        RefreshQuestions();
    }

    private void RefreshQuestions()
    {
        _questionHost.Children.Clear();
        AskUserQuestionCard? pending = null;
        if (_questionSessionId is { } id && _sessionQuestions.TryGetValue(id, out var cards))
        {
            foreach (var card in cards)
            {
                _questionHost.Children.Add(card);
                if (card.HasResponded) continue;
                pending = card;
                break;
            }
        }

        Composer.SetQuestionPending(pending is not null, pending?.Header);
        pending?.Tick();
    }

    /// <summary>
    /// 更新条目（流式文本追加、工具状态变化）。
    /// </summary>
    /// <remarks>
    /// <b>就地替换而不是重建控件</b>：重建会丢滚动位置，而且流式文本每 100ms 追加一次，
    /// 重建会导致明显的闪烁。
    /// <para>
    /// 这里换的是列表里的对象引用，<see cref="ItemsControl"/> 会复用已有容器，
    /// 只有模板内部绑定的值变化。
    /// </para>
    /// </remarks>
    public void Update(ConversationItem item)
    {
        var index = _items.FindIndex(i => i.Id == item.Id);
        if (index < 0)
        {
            Add(item);
            return;
        }

        _items[index] = item;
        Refresh();
    }

    /// <summary>
    /// 把工具条目挪到列表最前面。**只给自检用**。
    /// </summary>
    /// <remarks>
    /// 视口只有 353px，而消息流是虚拟化的——中间那些工具卡永远不会被构建，
    /// 于是 `ToolCall 0 张` 在"视口外"和"构建失败"两种情形下完全一样。
    /// 把工具条目前置能强制它们进入视口，一次运行就能定论。
    /// <para>
    /// <b>不能跟着滚到底</b>：前置的意义就是把工具卡放到**视口顶部**，
    /// 一滚到底就又滚走了——第一版就是这么写的，结果"前置后仍是 0 张"，
    /// 差点被当成构建失败。
    /// </para>
    /// </remarks>
    public void MoveToolsToFrontForProbe()
    {
        var tools = _items.Where(i => i is IpcToolCallItem).ToList();
        if (tools.Count == 0) return;

        _items.RemoveAll(i => i is IpcToolCallItem);
        _items.InsertRange(0, tools);
        Refresh();

        // 明确停在顶部。_stickToBottom 不在这里改——它是用户行为的状态，
        // 这个探针只在自检里跑，不该留下副作用。
        _scroll.Offset = new Avalonia.Vector(_scroll.Offset.X, 0);
    }

    /// <summary>
    /// 应用工作详情策略（M16）。
    /// </summary>
    /// <remarks>
    /// <b>改档位要重建列表</b>：<c>FoldCompletedTurns</c> 直接影响组是否收起，
    /// 而收起状态在构建时就定了。只改字段不重建，界面不会变。
    /// </remarks>
    public void SetPresentation(ChatPresentationPolicy policy)
    {
        _presentation = policy;
        if (_headerMode is not null)
        {
            _headerMode.Text = policy.Mode switch
            {
                TranscriptViewMode.Compact => "紧凑模式",
                TranscriptViewMode.Detailed => "详细模式",
                TranscriptViewMode.Verbose => "完整模式",
                _ => "标准模式",
            };
        }
        Refresh();
    }

    /// <summary>更新顶部信息栏显示的当前会话标题。</summary>
    public void SetHeaderTitle(string? title)
    {
        if (_headerTitle is null) return;
        _hasSessionTitle = !string.IsNullOrWhiteSpace(title);
        var label = _hasSessionTitle ? title!.Trim() : "会话";
        _headerTitle.Text = label;
        ToolTip.SetTip(_headerTitle, label);
        SyncHeaderChrome();
    }

    /// <summary>当前策略（诊断用）。</summary>
    public ChatPresentationPolicy Presentation => _presentation;

    /// <summary>分组结果（诊断用）。</summary>
    public IReadOnlyList<ConversationRoot> Roots => _roots;

    /// <summary>
    /// 滚到会话顶部（自检用）。
    /// </summary>
    /// <remarks>
    /// <b>为什么需要它</b>：自检内容高度 3143px，视口只有 353px，
    /// 列表默认停在底部。要看顶部的用户消息（比如验证气泡没被压成竖排）
    /// 只能滚上去，而无头/无辅助功能权限的环境发不了按键。
    /// 这个钩子只被 <c>DOUGONG_UI_TOPGUARD</c> 调用，不影响正常路径。
    /// </remarks>
    public void ScrollToTopForProbe() => _scroll.Offset = new Avalonia.Vector(_scroll.Offset.X, 0);

    /// <summary>
    /// 滚到第一条推理行（自检用）。
    /// </summary>
    /// <remarks>
    /// <b>为什么要它</b>：自检内容里推理条目排在中后段，视口只有 ~350px，
    /// 不滚就永远看不见——而"看不见"和"没渲染"必须分清。
    /// 只用 <c>BringIntoView</c> 找控件：无头下虚拟化不实体化容器，
    /// 但真实窗口里能拿到。
    /// </remarks>
    public void ScrollToReasoningForProbe()
    {
        // 虚拟化下，视口外的条目根本没实体化——直接找控件必然找不到。
        // 所以先滚到尾部（推理条目在自检数据后段），等实体化后再定位。
        _stickToBottom = false;
        _scroll.Offset = new Avalonia.Vector(_scroll.Offset.X, _scroll.Extent.Height);
    }

    /// <summary>第二轮：条目已实体化后，把推理行滚进视野。</summary>
    public void BringReasoningIntoViewForProbe()
    {
        var row = _list.GetVisualDescendants()
            .OfType<Border>()
            .FirstOrDefault(b => b.GetVisualDescendants()
                .OfType<TKCode.Arc.Icons.Lucide.LucideIcon>()
                .Any(i => i.Kind == TKCode.Arc.Icons.Lucide.LucideIconKind.Brain));

        if (row is null) return;

        row.BringIntoView();
    }

    /// <summary>
    /// 把所有整轮块与过程组都展开（自检用）。
    /// </summary>
    /// <remarks>
    /// <b>为什么要它</b>：<c>standard</c>（桌面默认档）下已完成的轮次默认收起，
    /// 自检内容又全是已完成轮次——不展开的话截图里永远看不到组标题，
    /// 于是"标题没渲染"和"标题被折起来了"分不清。
    /// 展开后走的是与用户点击完全相同的记录路径（<c>_expandedTurns</c> /
    /// <c>_expandedGroups</c>），不是特例渲染。
    /// </remarks>
    public void ExpandEverythingForProbe()
    {
        foreach (var root in _roots)
        {
            switch (root)
            {
                case TurnProcessRoot turn:
                    _collapsedTurns.Remove(TurnKey(turn));
                    _expandedTurns.Add(TurnKey(turn));
                    foreach (var g in turn.Groups)
                    {
                        _collapsedGroups.Remove(GroupKey(g));
                        _expandedGroups.Add(GroupKey(g));
                    }
                    break;

                case ProcessGroupRoot g:
                    _collapsedGroups.Remove(GroupKey(g));
                    _expandedGroups.Add(GroupKey(g));
                    break;
            }
        }

        Refresh();
    }

    /// <summary>
    /// 从扁平条目重算根序列（M15 分组）。
    /// </summary>
    /// <remarks>
    /// <b>每次都全量重算</b>：与 <see cref="Refresh"/> 的既有做法一致——
    /// 条目列表是 <see cref="List{T}"/>，本来就不发集合通知，每次重建
    /// ItemsSource 是既定模式。真到性能成问题时再改成增量，
    /// 现在先保证"两份数据不会不同步"。
    /// </remarks>
    private void RebuildRoots()
    {
        _roots.Clear();
        var grouped = ProcessGrouping.Group(_items, i => TurnIdOf(i));

        // 整轮折叠（dsh 的 whole-Turn folding）：
        // 把同一轮次里**连续的过程组**收拢到一条轮次控制条下面。
        // 回复、输入、分隔符是独立根，不参与外层折叠（README: "every Assistant
        // reply remains outside whole-Turn folding"）。
        _roots.AddRange(ApplyWholeTurnFold(grouped));
    }

    /// <summary>
    /// 把过程组按轮次收拢成"整轮块"，其余根原样保留。
    /// </summary>
    /// <remarks>
    /// <b>只收拢相邻的同轮过程组</b>：中间夹了回复就不是同一段过程了
    /// （README 的完整例子：G1 → 中间回复 → G2，回复把过程分成两段，
    /// 但整轮折叠仍然同时管这两段——那属于"跨段汇总"，本轮不做）。
    /// <para>
    /// 本实现按"连续同轮过程组"聚块，因为这是最常见也最有价值的情形
    /// （推理 + 一串工具）。回复打断后各自成块，块多的时候只是多了几条控制条，
    /// 不会藏错内容——错的方向是"多显示"，不是"藏起来"。
    /// </para>
    /// </remarks>
    private IReadOnlyList<ConversationRoot> ApplyWholeTurnFold(IReadOnlyList<ConversationRoot> roots)
    {
        var result = new List<ConversationRoot>(roots.Count);
        var run = new List<ProcessGroupRoot>();

        void FlushRun()
        {
            if (run.Count == 0) return;

            var turnId = run[0].TurnId;
            var turnStatus = turnId is { } t && _turnStatus.TryGetValue(t, out var s) ? s : (TurnStatus?)null;

            // 这一块过程之后是否还有可见输入（决定整轮可不可折）
            var hasInputAfter = HasInputAfterProcess(turnId);

            result.Add(new TurnProcessRoot(turnId, [.. run], turnStatus, hasInputAfter));
            run.Clear();
        }

        foreach (var root in roots)
        {
            if (root is ProcessGroupRoot g)
            {
                // 轮次变了要断块（不同轮的过程不能共用一个控制条）
                if (run.Count > 0 && run[0].TurnId != g.TurnId) FlushRun();
                run.Add(g);
            }
            else
            {
                FlushRun();
                result.Add(root);
            }
        }

        FlushRun();
        return result;
    }

    /// <summary>
    /// 某轮次的过程内容之后是否还有用户输入。
    /// </summary>
    /// <remarks>
    /// README："Visible input after the first process evidence → Whole-Turn
    /// collapse is unavailable"。过程被输入打断时折起来会藏掉"用户中途说了什么"，
    /// 所以整轮不折，只留组级披露。
    /// </remarks>
    private bool HasInputAfterProcess(string? turnId)
    {
        var sawProcess = false;
        foreach (var item in _items)
        {
            if (TurnIdOf(item) != turnId) continue;

            if (item is ReasoningItem or IpcToolCallItem)
                sawProcess = true;
            else if (sawProcess && item is UserMessageItem)
                return true;
        }

        return false;
    }

    /// <summary>
    /// 渲染整轮过程块：轮次控制条 + 块内各组（外层折叠）。
    /// </summary>
    /// <remarks>
    /// <b>控制条只在可折时出现</b>：不可折的轮次（运行中 / 失败 / 中途有输入）
    /// 不该出现一个点了没反应的东西——README 说这种情况"Whole-Turn collapse
    /// is unavailable"，过程保持展开。
    /// <para>
    /// 控制条文案用"已完成"这类状态词（<c>message.turnProcess.worked</c>）。
    /// 时长后续接上 <see cref="TurnCompletedEvent"/> 时再补。
    /// </para>
    /// </remarks>
    private Control BuildTurnProcess(TurnProcessRoot turn)
    {
        var policy = _presentation;
        var collapsible = ProcessFold.WholeTurnCollapsible(policy, turn.TurnStatus, turn.HasInputAfterProcess);
        var hiddenByDefault = ProcessFold.WholeTurnHiddenByDefault(
            policy, turn.TurnStatus, turn.HasInputAfterProcess);

        var key = TurnKey(turn);
        var userExpanded = _expandedTurns.Contains(key);
        var userCollapsed = _collapsedTurns.Contains(key);

        var bodyOpen = userCollapsed ? false : userExpanded || !hiddenByDefault;

        var body = new StackPanel();
        foreach (var group in turn.Groups)
            body.Children.Add(BuildProcessGroup(group));

        body.IsVisible = bodyOpen;

        var turnChevron = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = bodyOpen
                ? TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronDown
                : TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronRight,
            Size = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var turnText = new TextBlock
        {
            Text = TurnControlText(turn),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(turnChevron, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
        DshTheme.Bind(turnText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var control = new Avalonia.Controls.Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children = { turnChevron, turnText },
            },
            Background = Avalonia.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(ConversationMetrics.Gutter, 4, 12, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            IsVisible = collapsible,
            IsEnabled = collapsible,
            Cursor = collapsible
                ? new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
                : Avalonia.Input.Cursor.Default,
        };
        AutomationProperties.SetName(control, $"{TurnControlText(turn)}，点击展开或收起过程");

        control.Click += (_, _) =>
        {
            var nowOpen = !body.IsVisible;
            // 用户主动展开折叠块时解除自动贴底，避免刚点开就被拉回底部
            if (nowOpen) _stickToBottom = false;
            _expandedTurns.Remove(key);
            _collapsedTurns.Remove(key);
            (nowOpen ? _expandedTurns : _collapsedTurns).Add(key);
            body.IsVisible = nowOpen;
            turnChevron.Kind = nowOpen
                ? TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronDown
                : TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronRight;
        };

        return new StackPanel { Children = { control, body } };
    }

    /// <summary>整轮控制条的文案。</summary>
    /// <remarks>
    /// dsh 的 <c>message.turnProcess.*</c>：完成写 "Completed"（中文「已完成」），
    /// 失败写 "Failed"（「已失败」）。运行中不显示控制条，所以这里没有运行态文案。
    /// </remarks>
    private static string TurnControlText(TurnProcessRoot turn) => turn.TurnStatus switch
    {
        TurnStatus.Failed => "已失败",
        TurnStatus.Cancelled => "已停止",
        _ => "已完成",
    };

    /// <summary>整轮块的稳定标识。</summary>
    private static string TurnKey(TurnProcessRoot turn) =>
        turn.TurnId is { Length: > 0 } id
            ? id
            : string.Join("|", turn.Groups.SelectMany(g => g.Items).Select(i => i.Id));

    /// <summary>
    /// 渲染一个过程组：标题行 + 组内条目。
    /// </summary>
    /// <remarks>
    /// <b>判定全在 <see cref="ProcessFold"/> 里</b>，这里只执行。三件事分开：
    /// 标题显不显示、标题能不能点、组体默认开不开——它们各自取决于不同的
    /// 模式开关，合并成一个布尔值就会互相牵连（第一版就是这么错的）。
    /// <para>
    /// 组体的默认开合还要叠用户手动展开过的事实（<c>_expandedGroups</c>），
    /// 那是用户意图，优先级高于默认值。
    /// </para>
    /// </remarks>
    private Control BuildProcessGroup(ProcessGroupRoot group)
    {
        var policy = _presentation;
        var running = group.IsRunning;

        // 轮次是否已关闭。没有轮次信息的条目按"当前轮"处理——
        // 保守取"未关闭"，宁可多摊开也不要误折正在发生的东西。
        var turnState = group.TurnId is { } tid && _turnStatus.TryGetValue(tid, out var st)
            ? st
            : (TurnStatus?)null;
        var turnClosed = turnState is not null and not TurnStatus.Running;

        var showHeader = ProcessFold.ShowGroupHeader(policy, turnClosed);
        var openByDefault = ProcessFold.GroupBodyOpenByDefault(policy, turnClosed);
        var userExpanded = _expandedGroups.Contains(GroupKey(group));

        // 用户手动开合过就以用户的为准；没动过才用默认
        var bodyOpen = _collapsedGroups.Contains(GroupKey(group))
            ? false
            : userExpanded || openByDefault;

        var body = new StackPanel();
        foreach (var item in group.Items)
            body.Children.Add(BuildItem(item));

        body.IsVisible = bodyOpen;

        var groupChevron = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = bodyOpen
                ? TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronDown
                : TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronRight,
            Size = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var groupLabel = new TextBlock
        {
            // 中文标签：本项目界面是中文（dsh 的 locale.ts 两套都有，用中文那套）
            Text = group.SummaryText(running),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(groupChevron, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
        DshTheme.Bind(groupLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var header = new Avalonia.Controls.Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children = { groupChevron, groupLabel },
            },
            Background = Avalonia.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(ConversationMetrics.Gutter, 4, 12, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            IsVisible = showHeader,
            IsEnabled = showHeader,
            Cursor = showHeader
                ? new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
                : Avalonia.Input.Cursor.Default,
        };
        AutomationProperties.SetName(header, $"{groupLabel.Text}，点击展开或收起");

        header.Click += (_, _) =>
        {
            // 记录的是"用户把这一组拨到哪边"，不是"翻转当前可见性"。
            // 只翻 IsVisible 会在下次 Refresh（新消息到达）时被默认值覆盖回去——
            // 也就是用户刚展开的组自己又合上了。
            var key = GroupKey(group);
            var nowOpen = !body.IsVisible;
            if (nowOpen) _stickToBottom = false;

            _expandedGroups.Remove(key);
            _collapsedGroups.Remove(key);
            (nowOpen ? _expandedGroups : _collapsedGroups).Add(key);

            body.IsVisible = nowOpen;
            groupChevron.Kind = nowOpen
                ? TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronDown
                : TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronRight;
        };

        return new StackPanel { Children = { header, body } };
    }

    /// <summary>组的稳定标识：由成员 Id 拼成，重算后同一组得到同一个键。</summary>
    /// <remarks>
    /// 不能用对象引用：每次 <see cref="Refresh"/> 都会新建 <see cref="ProcessGroupRoot"/>，
    /// 引用一变，用户展开过的状态就全丢了。
    /// </remarks>
    private static string GroupKey(ProcessGroupRoot group) =>
        string.Join("|", group.Items.Select(i => i.Id));

    /// <summary>用户手动展开过的组。</summary>
    private readonly HashSet<string> _expandedGroups = new(StringComparer.Ordinal);

    /// <summary>
    /// 用户手动收起过的组。
    /// </summary>
    /// <remarks>
    /// <b>要单独记一侧，不能只记"展开"</b>：<c>detailed</c> 档下运行中的组默认展开，
    /// 用户把它收起来之后，下一条消息到达触发的 <see cref="Refresh"/> 会重新构建控件——
    /// 只记"展开"的话没法表达"用户明确关掉了这个默认展开的组"，
    /// 它会自己弹开。
    /// </remarks>
    private readonly HashSet<string> _collapsedGroups = new(StringComparer.Ordinal);

    /// <summary>用户手动展开过的整轮块（外层）。</summary>
    private readonly HashSet<string> _expandedTurns = new(StringComparer.Ordinal);

    /// <summary>用户手动收起过的整轮块（外层）。</summary>
    private readonly HashSet<string> _collapsedTurns = new(StringComparer.Ordinal);

    /// <summary>
    /// 用户手动展开过的推理行（第三层）。
    /// </summary>
    /// <remarks>
    /// 按条目 Id 记，不按控件引用：<see cref="Refresh"/> 每次都重建控件，
    /// 引用一变状态就丢——流式过程中每来一段推理都会 Refresh 一次，
    /// 拿引用记的话用户刚展开的行会一直自己合上。
    /// </remarks>
    private readonly HashSet<string> _expandedReasoning = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedSkills = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IpcFeedbackRating> _feedbackRatings = new(StringComparer.Ordinal);

    private TextBlock? _headerTitle;
    private TextBlock? _headerMode;

    /// <summary>
    /// 轮次导航轨道（M13）。为空表示还没建。
    /// </summary>
    /// <remarks>
    /// 叠在消息流右侧（不是单独一列）：它是浮在内容上的指示器，
    /// 占列宽会把中栏再压窄 28px。
    /// </remarks>
    private Canvas? _turnRail;

    /// <summary>轨道上的刻度线，按轮次顺序。</summary>
    private readonly List<(string TurnId, Border Mark)> _turnMarks = [];

    private void Refresh()
    {
        // List<T> 不触发集合通知，重建 ItemsSource 强制刷新。
        // 真正的虚拟化在 ItemsPanel，重建 source 不会重建所有容器。
        RebuildRoots();
        _list.ItemsSource = null;
        _list.ItemsSource = _roots;

        _emptyHint.IsVisible = _items.Count == 0 && !_historyWindow.HasEarlier;
        SyncHeaderChrome();
        UpdateLoadEarlierBar();

        // 轨道刻度跟随轮次变化（M13 + M14 未加载刻度）
        RefreshTurnRail();

        // 重建 source 会让 Offset 归零、Extent 先缩后涨，那些中间态
        // 不该被当成"用户滚走了"。把基准标成未知，下一个 ScrollChanged
        // 只做记录不做判断。
        _baselineKnown = false;
        _compensationRounds = 0;
    }

    // ── 条目构建：按 kind 分派 ──────────────────────────────

    /// <summary>
    /// 建顶部信息栏。
    /// </summary>
    /// <remarks>
    /// 形态照 dsh：左边是会话标题 + 状态词（"你好 · 标准模式"），
    /// 右边是工具栏（文件夹 / 更多 / 刷新 / 侧栏切换）。
    /// <para>
    /// <b>会话标题暂时用静态占位</b>：它应该来自当前会话的摘要，
    /// 而 <see cref="ConversationView"/> 拿不到会话列表（那是主窗口的事）。
    /// 先放固定文字，等 P8d 的会话增强把标题流接进来再替换。
    /// 宁可显示一个明确的占位，也不要显示空——空白让人以为加载失败。
    /// </para>
    /// </remarks>
    private Control? _headerTools;
    private bool _hasSessionTitle;
    private double _leadingChromeInset;
    private bool _rightbarOpen;

    private void UpdateHeaderPadding()
    {
        var left = _leadingChromeInset > 0 ? _leadingChromeInset : 20;
        // 右栏收起时，窗口右上角固定锚定着 AppShell 的 PanelRight 折叠按钮（宽 28 + 右边距 12 = 40px），
        // 中栏顶栏预留 52px 右边距避让，确保图标零碰撞。
        var right = _rightbarOpen ? 16 : 52;
        Header.Padding = new Thickness(left, 0, right, 0);
    }

    /// <summary>
    /// 侧栏隐藏（0px）时，在 macOS 顶栏左侧为系统交通灯与 <c>shell.leading</c> 前导按钮让出安全区。
    /// </summary>
    public void SetLeadingChromeInset(double leftInset)
    {
        _leadingChromeInset = leftInset;
        UpdateHeaderPadding();
    }

    /// <summary>同步右栏展开态以调整中栏顶栏右侧留白（右栏开关本身固定锚定在 AppShell 窗口右上角）。</summary>
    public void SetRightbarOpen(bool open)
    {
        _rightbarOpen = open;
        UpdateHeaderPadding();
    }

    private void SyncHeaderChrome()
    {
        var isEmpty = _emptyHint.IsVisible;
        var showSessionMeta = !isEmpty || _hasSessionTitle;
        if (_headerTitle is not null) _headerTitle.IsVisible = showSessionMeta;
        if (_headerMode is not null) _headerMode.IsVisible = showSessionMeta;
        if (_headerTools is not null) _headerTools.IsVisible = showSessionMeta;
        Header.BorderThickness = showSessionMeta ? new Thickness(0, 0, 0, 0.5) : default;

        if (_rootGrid is { RowDefinitions.Count: > 4 })
        {
            _rootGrid.RowDefinitions[4].Height = isEmpty
                ? new GridLength(1.15, GridUnitType.Star)
                : new GridLength(0);
        }
        if (_composerContextBar is not null)
            _composerContextBar.IsVisible = isEmpty;
        Composer.SetHeroMode(isEmpty);
    }

    private void BuildHeader()
    {
        Header.Height = Columns.MacTopStripHeight;
        Header.Background = Brushes.Transparent;
        UpdateHeaderPadding();
        Header.BorderThickness = default;
        DshTheme.Bind(Header, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        // macOS 侧栏隐藏后顶部条成为窗口最上方拖拽区：空白处按下即可拖窗口
        if (OperatingSystem.IsMacOS())
        {
            Header.PointerPressed += (_, e) =>
            {
                if (e.Source is Control c && c.FindAncestorOfType<Avalonia.Controls.Button>() is not null)
                    return;
                if (e.GetCurrentPoint(Header).Properties.IsLeftButtonPressed)
                    (VisualRoot as Window)?.BeginMoveDrag(e);
            };
        }

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // 标题（空白新会话隐藏，对齐 dsh 干净首屏）
        _headerTitle = new TextBlock
        {
            Text = "会话",
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 360,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };
        Grid.SetColumn(_headerTitle, 0);
        row.Children.Add(_headerTitle);

        // 状态词：随 SetPresentation 同步更新
        _headerMode = new TextBlock
        {
            Text = "标准模式",
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };
        DshTheme.Bind(_headerMode, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        Grid.SetColumn(_headerMode, 1);
        row.Children.Add(_headerMode);

        // 会话顶栏右上角工具条（空白新会话隐藏，对齐 dsh 首屏；右栏折叠开关由 AppShell 固定锚定在窗口右上角）
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };

        var filesBtn = HeaderToolButton(
            TKCode.Arc.Icons.Lucide.LucideIconKind.Folder, "打开工作区文件",
            () => OpenFilesRequested?.Invoke());

        var refreshBtn = HeaderToolButton(
            TKCode.Arc.Icons.Lucide.LucideIconKind.RotateCw, "刷新会话与工作区",
            () => RefreshSessionRequested?.Invoke());

        var moreBtn = HeaderToolButton(
            TKCode.Arc.Icons.Lucide.LucideIconKind.Ellipsis, "更多操作",
            null);
        moreBtn.Click += (_, _) => ShowHeaderMoreMenu(moreBtn);

        tools.Children.Add(filesBtn);
        tools.Children.Add(refreshBtn);
        tools.Children.Add(moreBtn);
        _headerTools = tools;

        Grid.SetColumn(tools, 2);
        row.Children.Add(tools);

        Header.Child = row;
    }

    private void ShowHeaderMoreMenu(Control anchor)
    {
        var menu = new MenuFlyout();
        var modes = new (string Key, string Label, TranscriptViewMode Mode)[]
        {
            ("compact", "过程显示：紧凑", TranscriptViewMode.Compact),
            ("standard", "过程显示：标准", TranscriptViewMode.Standard),
            ("detailed", "过程显示：详细", TranscriptViewMode.Detailed),
            ("verbose", "过程显示：完整", TranscriptViewMode.Verbose),
        };
        foreach (var (key, label, mode) in modes)
        {
            var item = new MenuItem
            {
                Header = label,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = _presentation.Mode == mode,
            };
            var targetKey = key;
            item.Click += (_, _) => PresentationModeRequested?.Invoke(targetKey);
            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());

        var cmdItem = new MenuItem { Header = OperatingSystem.IsMacOS() ? "命令面板（⌘K）" : "命令面板（Ctrl+K）" };
        cmdItem.Click += (_, _) => OpenCommandPaletteRequested?.Invoke();
        menu.Items.Add(cmdItem);

        var settingsItem = new MenuItem { Header = OperatingSystem.IsMacOS() ? "打开设置（⌘,）" : "打开设置（Ctrl+,）" };
        settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke();
        menu.Items.Add(settingsItem);

        menu.ShowAt(anchor);
    }

    /// <summary>顶栏的纯图标按钮（Arc Ghost 按钮，28×28，支持焦点环与浅/深色悬停）。</summary>
    private static TKCode.Arc.Button HeaderToolButton(
        TKCode.Arc.Icons.Lucide.LucideIconKind kind, string label, Action? onClick)
    {
        var button = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Content = new TKCode.Arc.Icons.Lucide.LucideIcon
            {
                Kind = kind,
                Size = 16,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
        if (onClick is not null)
            button.Click += (_, _) => onClick();

        return button;
    }

    private IReadOnlyList<SkillInfo> _knownSkills = [];
    private ContextMenuRegistry? _contextMenus;

    /// <summary>注入当前工作区与用户目录发现的 Skill 清单（用于补全调用卡片的来源与描述，P8d D7）。</summary>
    public void SetKnownSkills(IReadOnlyList<SkillInfo> skills) =>
        _knownSkills = skills ?? [];

    /// <summary>绑定右键菜单扩展注册表（P8e E8），供消息流中的用户/助手消息挂载右键菜单。</summary>
    public void BindContextMenus(ContextMenuRegistry registry) =>
        _contextMenus = registry ?? throw new ArgumentNullException(nameof(registry));

    private Control BuildSkillCard(IpcToolCallItem tool)
    {
        var card = new SkillInvocationCard(
            SkillProjection.ProjectInvocation(tool, _knownSkills),
            initiallyExpanded: _expandedSkills.Contains(tool.Id));
        var itemId = tool.Id;
        card.ExpandedChanged += expanded =>
        {
            if (expanded)
            {
                _stickToBottom = false;
                _expandedSkills.Add(itemId);
            }
            else
            {
                _expandedSkills.Remove(itemId);
            }
        };
        return card;
    }

    private Control BuildItem(ConversationItem item) => item switch
    {
        UserMessageItem user => BuildUserMessage(user),
        AssistantMessageItem assistant => BuildAssistantMessage(assistant),
        IpcToolCallItem tool when SkillProjection.IsSkillToolCall(tool) => BuildSkillCard(tool),
        IpcToolCallItem tool => BuildToolCall(tool),
        PlanItem plan => BuildPlan(plan),
        NoticeItem notice => BuildNotice(notice),
        ReasoningItem reasoning => BuildReasoning(reasoning),

        // 未知 kind：不崩溃、不丢弃，降级为通用卡片
        _ => BuildUnknown(item),
    };

    private Control BuildUserMessage(UserMessageItem item)
    {
        var bodyStack = new StackPanel { Spacing = 6 };

        if (item.Attachments is { Count: > 0 } attachments)
        {
            var chips = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                ItemSpacing = 6,
                LineSpacing = 4,
            };
            foreach (var rawPath in attachments)
            {
                var display = Path.GetFileName(rawPath.TrimEnd('/', '\\'));
                if (string.IsNullOrEmpty(display)) display = rawPath;

                var icon = new TKCode.Arc.Icons.Lucide.LucideIcon
                {
                    Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.Paperclip,
                    Size = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(icon, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

                var label = new TextBlock
                {
                    Text = display,
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(label, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

                var chip = new Border
                {
                    Padding = new Thickness(8, 3),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 4,
                        Children = { icon, label },
                    },
                };
                ToolTip.SetTip(chip, rawPath);
                DshTheme.Bind(chip, Border.BackgroundProperty, () => DshTheme.PageBackground);
                DshTheme.Bind(chip, Border.BorderBrushProperty, () => DshTheme.BorderL3);
                chips.Children.Add(chip);
            }
            bodyStack.Children.Add(chips);
        }

        bodyStack.Children.Add(new TextBlock
        {
            Text = item.Text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
        });

        var bubble = new Border
        {
            Padding = new Thickness(16, 10),
            CornerRadius = new CornerRadius(Columns.RadiusXl),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = bodyStack,
        };
        DshTheme.Bind(bubble, Border.BackgroundProperty, () => DshTheme.Bubble);

        var actions = new MessageActions(item.Text, item.At);

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { bubble, actions },
        };

        void ApplyBubbleLimit()
        {
            var containerWidth = _list.Bounds.Width;
            if (containerWidth <= 0) return;

            var limit = ConversationMetrics.UserBubbleWidth(
                ConversationMetrics.ContentWidth(containerWidth), containerWidth);

            if (limit > 0 && Math.Abs(bubble.MaxWidth - limit) > 0.5)
                bubble.MaxWidth = limit;
        }

        var container = new Border
        {
            Margin = new Thickness(
                ConversationMetrics.Gutter,
                ConversationMetrics.GapDefault,
                ConversationMetrics.Gutter,
                ConversationMetrics.GapDefault),
            Child = stack,
        };

        // 挂在撑满列宽的 container 上而不是右对齐的 stack 上，避免窗口缩窄后再拉宽时气泡永久锁死在窄宽度
        container.SizeChanged += (_, _) => ApplyBubbleLimit();
        container.AttachedToVisualTree += (_, _) => ApplyBubbleLimit();

        if (_contextMenus is not null)
        {
            var msgId = item.Id;
            var msgText = item.Text;
            ContextMenuBuilder.Attach(
                container,
                _contextMenus,
                () => new ContextMenuTarget(
                    Surface: ContextMenuSurfaces.ConversationMessage,
                    TargetId: msgId,
                    DisplayText: msgText,
                    Role: "user"),
                onError: (id, ex) => Console.Error.WriteLine($"[context-menu] {id} 失败：{ex.Message}"));
        }

        return container;
    }

    private Control BuildAssistantMessage(AssistantMessageItem item)
    {
        var markdown = new Markdown();

        if (item.IsStreaming)
        {
            // 流式：用 Stream 属性拿"只解析增量"的能力。
            // Text 每次重设会重解析全文，长回复时明显（实测 500 段后卡顿）。
            var stream = new StreamMark.Avalonia.MarkdownStream(
                pacing: default, smooth: true, fadeDuration: null, profile: default);
            markdown.Stream = stream;
            stream.Push(item.Text);
        }
        else
        {
            markdown.Text = item.Text;
        }

        // 反馈条只挂在**已完成**的消息上：流式中的正文还在变，
        // 那时评价没有意义。这也是 dsh 的做法（动作行在轮次末尾）。
        if (item.IsStreaming)
        {
            return new Border
            {
                Margin = new Thickness(
                    ConversationMetrics.Gutter, ConversationMetrics.GapAssistant,
                    ConversationMetrics.Gutter, ConversationMetrics.GapDefault),
                Padding = new Thickness(2, 4),
                Child = markdown,
            };
        }

        var savedRating = _feedbackRatings.GetValueOrDefault(item.Id, IpcFeedbackRating.None);
        var feedback = new FeedbackBar(item.Id, item.Text, item.At, savedRating);
        feedback.Submitted += (id, rating, reason) =>
        {
            if (rating == IpcFeedbackRating.None) _feedbackRatings.Remove(id);
            else _feedbackRatings[id] = rating;
            FeedbackRequested?.Invoke(id, rating, reason);
        };

        var stack = new StackPanel { Children = { markdown } };

        // 已停止标记：dsh 在 assistant 尾部追加一个 11px 灰底小标签
        if (_stoppedAssistantIds.Contains(item.Id))
        {
            var stoppedLabel = new TextBlock
            {
                Text = "已停止",
                FontSize = 11,
            };
            DshTheme.Bind(stoppedLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var stoppedBadge = new Border
            {
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(8, 2),
                CornerRadius = new CornerRadius(Columns.RadiusSm),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = stoppedLabel,
            };
            DshTheme.Bind(stoppedBadge, Border.BackgroundProperty, () => DshTheme.WithAlpha(DshTheme.LabelPrimary, 12));
            stack.Children.Add(stoppedBadge);
        }

        stack.Children.Add(feedback);

        // 相邻 assistant 消息之间 12px（dsh ChatView.module.css:77-93）。
        // 原来统一 6px：连续几条助手消息会挤成一坨，读起来分不清边界。
        var container = new Border
        {
            Margin = new Thickness(
                ConversationMetrics.Gutter, ConversationMetrics.GapAssistant,
                ConversationMetrics.Gutter, ConversationMetrics.GapDefault),
            Padding = new Thickness(2, 4),
            Child = stack,
        };

        if (_contextMenus is not null)
        {
            var msgId = item.Id;
            var msgText = item.Text;
            ContextMenuBuilder.Attach(
                container,
                _contextMenus,
                () => new ContextMenuTarget(
                    Surface: ContextMenuSurfaces.ConversationMessage,
                    TargetId: msgId,
                    DisplayText: msgText,
                    Role: "assistant"),
                onError: (id, ex) => Console.Error.WriteLine($"[context-menu] {id} 失败：{ex.Message}"));
        }

        return container;
    }

    /// <summary>用户对某条消息做了评价。</summary>
    /// <remarks>
    /// <b>转发给宿主而不是自己发 IPC</b>：<see cref="ConversationView"/> 不认识
    /// 引擎（这是分层的既定点）。主窗口把它接到 <c>SubmitFeedbackCommand</c>。
    /// </remarks>
    public event Action<string, IpcFeedbackRating, string?>? FeedbackRequested;

    /// <summary>工具输出超过这么多行就折叠。</summary>
    /// <remarks>
    /// <b>折叠而不是截断</b>：截断会丢信息，而排查问题往往要看完整输出。
    /// 折叠让长输出不撑爆界面，同时保持可取回。
    /// </remarks>
    private const int CollapseAfterLines = 8;

    private const char NewLineChar = '\n';
    private const string NewLine = "\n";

    /// <summary>
    /// 空状态：dsh 的 Hero。
    /// </summary>
    /// <remarks>
    /// dsh <c>EmptyHero.tsx:132-166</c> 的实际内容是：鱼形 logo（34px）+
    /// 标题 <b>探索未至之境</b>（26/32、500 字重）+ 右上角 <b>预览版</b> 徽章
    /// + 下方"选择工作区"chip。文案出处 <c>locales.ts:79-81</c>。
    /// <para>
    /// <b>原来这里只有一行灰字</b>"还没有消息。在下方输入开始对话。"——
    /// 信息量等于没有。空状态是新用户唯一会看到的界面，
    /// 它得回答"这是什么东西、我该做什么"，而不只是"没有任何消息"。
    /// </para>
    /// <para>
    /// <b>dsh 的 hero 里没有示例问题、推荐提示、快捷操作按钮</b>
    /// （代码里确实没有），所以这里也不加——加了就是偏离，不是增强。
    /// 唯一多出来的"选择工作区"我们不做：桌面端工作区在启动参数里定，
    /// 没有 dsh 那种多工作区切换。做出来会是个点了没反应的 chip。
    /// </para>
    /// </remarks>
    private Control BuildAgentPresetPicker()
    {
        // 对齐 DSH AgentPresetSeat.module.css:18-62（min-height 28, px 8, radius 6, gap 4-5, 13px wt500）
        var presetIcon = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.Orbit,
            Size = 15,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(presetIcon, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, () => DshTheme.LabelPrimary);

        _agentPresetLabel = new TextBlock
        {
            Text = "标准模式",
            FontSize = 13,
            FontWeight = FontWeight.Medium,
            MaxWidth = 220,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(_agentPresetLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var chevron = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronDown,
            Size = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(chevron, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

        var btn = new TKCode.Arc.Button
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            MinWidth = 0,
            MinHeight = 0,
            Height = 28,
            Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { presetIcon, _agentPresetLabel, chevron },
            },
        };
        AutomationProperties.SetAutomationId(btn, "DshAgentPresetTrigger");
        AutomationProperties.SetName(btn, "选择新任务使用的 Agent 预设");
        btn.Click += (_, _) => ShowAgentPresetMenu(btn);
        _agentPresetTrigger = btn;
        return btn;
    }

    private void ShowAgentPresetMenu(Control anchor)
    {
        Flyout? flyout = null;
        var content = BuildAgentPresetMenuContent(closeMenu: () => flyout?.Hide());
        flyout = DshPopupSurface.CreateFlyout(content, PlacementMode.BottomEdgeAlignedLeft);
        flyout.ShowAt(anchor);
    }

    /// <summary>
    /// 构建 DSH 风格的 Agent 模式两行菜单（对齐 <c>AgentPresetSeat.tsx:167-189</c> 与
    /// <c>AgentPresetSeat.module.css:126-144</c>：名称 + 描述双行、选中项右侧勾选标记）。
    /// </summary>
    public Control BuildAgentPresetMenuContent(Action closeMenu)
    {
        var list = new StackPanel { Spacing = 2, Width = 304 };
        var presets = _agentPresets.Count > 0
            ? _agentPresets
            : [new AgentPresetInfo(
                Id: "builtin-general",
                Name: "标准模式",
                Description: "处理代码、文件和资料，适合大多数任务。Agent 会按需使用检索、编辑和终端等工具。",
                SystemPrompt: string.Empty,
                IsBuiltIn: true,
                IsActive: true)];

        foreach (var preset in presets)
        {
            var title = new TextBlock
            {
                Text = FormatAgentPresetName(preset),
                FontSize = 13,
                FontWeight = FontWeight.Medium,
                LineHeight = 20,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

            var descText = string.IsNullOrWhiteSpace(preset.Description) ? "暂无描述。" : preset.Description;
            var desc = new TextBlock
            {
                Text = descText,
                FontSize = 12,
                LineHeight = 16,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 260,
            };
            DshTheme.Bind(desc, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

            var textStack = new StackPanel
            {
                Spacing = 2,
                Children = { title, desc },
            };

            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 8,
            };
            Grid.SetColumn(textStack, 0);
            rowGrid.Children.Add(textStack);

            if (preset.IsActive)
            {
                var check = new TKCode.Arc.Icons.Lucide.LucideIcon
                {
                    Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.Check,
                    Size = 14,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 3, 0, 0),
                };
                DshTheme.Bind(check, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, () => DshTheme.LabelPrimary);
                Grid.SetColumn(check, 1);
                rowGrid.Children.Add(check);
            }

            var itemBtn = DshPopupSurface.CreateMenuItem(
                content: rowGrid,
                minHeight: 0,
                padding: new Thickness(10, 7));
            AutomationProperties.SetAutomationId(itemBtn, $"DshAgentPresetOption:{preset.Id}");
            var presetId = preset.Id;
            itemBtn.Click += (_, _) =>
            {
                closeMenu();
                AgentPresetSelected?.Invoke(presetId);
            };
            list.Children.Add(itemBtn);
        }

        return list;
    }

    private Control BuildEmptyHero()
    {
        // 对齐 DSH HeroShell.module.css:41-76（26/32 wt500 标题 + 右上角 12px 胶囊预览版徽章）
        var logo = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.Sparkles,
            Size = 26,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(logo, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, () => DshTheme.LabelPrimary);

        var title = new TextBlock
        {
            Text = "探索未至之境",
            FontSize = 26,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var badgeText = new TextBlock
        {
            Text = "预览版",
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(badgeText, TextBlock.ForegroundProperty, () => DshTheme.Accent);

        var badge = new Border
        {
            Padding = new Thickness(7, 1),
            CornerRadius = new CornerRadius(999),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
            Child = badgeText,
        };
        DshTheme.Bind(badge, Border.BackgroundProperty, () => DshTheme.WithAlpha(DshTheme.Accent, 32));

        // 对齐 DSH HeroShell.module.css:19-20 & ConversationRoot.module.css:685-687（标题与工作区行间距 12px）
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 14),
            Children = { logo, title, badge },
        };
    }

    /// <summary>
    /// 滚到底部。
    /// </summary>
    /// <remarks>
    /// <b>同时恢复跟随</b>：用户点"回到底部"的意图就是"继续看新内容"，
    /// 只把位置拉过去而不恢复跟随，下一条消息进来又会滚走，
    /// 用户会以为按钮没生效。
    /// <para>
    /// <b>不做动画</b>：dsh 支持 <c>'instant' | 'smooth'</c> 两档，但 Avalonia
    /// 的 <c>ScrollViewer</c> 没有内建平滑滚动 API，自己插值要处理
    /// "动画中途用户又滚动"的打断。当前实现聚焦正确性，先做瞬时跳转——
    /// 它不是视觉差异的重点。
    /// </para>
    /// </remarks>
    private void ScrollToBottom()
    {
        _stickToBottom = true;
        _scrollToBottom.IsVisible = false;

        // 用 ScrollToEnd 而不是自己算 Offset。
        //
        // 自己算的版本会**静默失败**：Extent 还没测量完时算出的目标是旧值，
        // 赋值后看起来"滚了"，实际停在上一版底部（实测距底 572px）。
        // ScrollToEnd 是控件自己的滚动入口，它会等布局就绪再滚。
        _scroll.ScrollToEnd();
    }

    private static Control BuildToolCall(IpcToolCallItem item)
    {
        // 用 Arc 的 ToolCall 卡片；状态由 ToolCallItem.Status 决定。
        // Message 只放一行摘要（诊断原因），完整输出走 Output——
        // 全塞进 Message 会让卡片被长输出撑开。
        var toolItem = new ArcToolCallItem
        {
            Id = item.InvocationId,
            ToolName = item.ToolName,
            Status = MapStatus(item.Status),
            Title = DescribeTitle(item),
            Message = DescribeMessage(item),
            Output = BuildOutput(item.ResultText),
        };

        // Input 是只读集合（没有 AvaloniaProperty，状态变化靠 Id 不重建行），
        // 所以是"构造后往里加"而不是对象初始化器。
        foreach (var argument in ParseInput(item.ArgumentsJson) ?? [])
            toolItem.Input.Add(argument);

        ApplyDuration(toolItem, item);

        return new Border
        {
            Margin = new Thickness(ConversationMetrics.Gutter, 4),
            Child = new ToolCall { Item = toolItem },
        };
    }

    /// <summary>
    /// 把参数 JSON 解析成 Arc 的键值对列表。
    /// </summary>
    /// <remarks>
    /// <b>显示的是"模型传了什么"，不是原始 JSON</b>：Arc 的 Input 区是
    /// 等宽键值列表，比让用户自己在一行压缩 JSON 里找参数清楚得多。
    /// <para>
    /// <b>解析失败要退回原文而不是显示空白</b>：参数不可解析本身就是重要信息
    /// （可能模型吐了坏 JSON）。吞掉它会让用户以为"这个工具没参数"。
    /// </para>
    /// </remarks>
    private static List<ToolCallArgument>? ParseInput(string? argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson) || argumentsJson == "{}")
            return null;

        var list = new List<ToolCallArgument>();

        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);

            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                list.Add(new ToolCallArgument
                {
                    Key = "(参数)",
                    Value = argumentsJson,
                });
                return list;
            }

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                list.Add(new ToolCallArgument
                {
                    Key = prop.Name,
                    Value = prop.Value.ValueKind == JsonValueKind.String
                        ? prop.Value.GetString() ?? ""
                        : prop.Value.GetRawText(),
                });
            }
        }
        catch (JsonException)
        {
            // 坏 JSON：原样给出，不假装没有参数
            list.Add(new ToolCallArgument { Key = "(无法解析的参数)", Value = argumentsJson });
        }

        return list.Count > 0 ? list : null;
    }

    /// <summary>
    /// 按内容形状选 Arc 的输出类型。
    /// </summary>
    /// <remarks>
    /// <b>JSON 用 <see cref="ToolCallJsonOutput"/>，其余用文本</b>：
    /// JSON 那一档自带缩进、着色、超过十行折叠——这些自己实现一遍不会更好。
    /// <para>
    /// <b>判定用"整段能否解析成 JSON 对象或数组"，不是"看起来像 JSON"</b>：
    /// 纯数字、`true`、带引号的字符串都是合法 JSON，但它们当文本显示更自然。
    /// 只认容器类型可以避开这个坑。
    /// </para>
    /// </remarks>
    private static ToolCallOutput? BuildOutput(string? resultText)
    {
        if (string.IsNullOrWhiteSpace(resultText)) return null;

        var trimmed = resultText.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                using var _ = JsonDocument.Parse(resultText);
                return new ToolCallJsonOutput(JsonNode.Parse(resultText)!);
            }
            catch (JsonException)
            {
                // 不是合法 JSON（可能是被截断的）：退回文本，不吞内容
            }
        }

        return new ToolCallTextOutput(resultText);
    }

    /// <summary>
    /// 把两段耗时映射到 Arc 的单一 <c>Duration</c> + <c>Summary</c>。
    /// </summary>
    /// <remarks>
    /// <b>都是 null 时不设 Duration</b>：Arc 的 Duration 是可空值，null 表示不显示。
    /// 用 0 代替会显示出一个假的"瞬间完成"——§6.6 明确禁止。
    /// <para>
    /// <b>Summary 里保留两段的拆分</b>：Arc 只有一个时长槽位，但"审批慢"和"执行慢"
    /// 的排查方向相反。所以合并总分的同时，把拆分写进 Summary。
    /// </para>
    /// </remarks>
    private static void ApplyDuration(ArcToolCallItem toolItem, IpcToolCallItem item)
    {
        var approval = item.ApprovalElapsed;
        var execution = item.ExecutionElapsed;

        if (approval is null && execution is null) return;   // 不显示，不是显示 0

        toolItem.Duration = (approval ?? TimeSpan.Zero) + (execution ?? TimeSpan.Zero);

        toolItem.Summary = (approval, execution) switch
        {
            ({ } a, { } e) => $"审批 {FormatSpan(a)} / 执行 {FormatSpan(e)}",
            (null, { } e) => $"执行 {FormatSpan(e)}",
            ({ } a, null) => $"等待审批 {FormatSpan(a)}",
            _ => null,
        };
    }

    /// <summary>耗时格式化：小于 1 秒用毫秒，否则用一位小数的秒。</summary>
    /// <remarks>
    /// <b>毫秒不取整到 0</b>：工具执行常在几十毫秒，取整后显示"0ms"
    /// 会让人以为没执行。
    /// </remarks>
    private static string FormatSpan(TimeSpan span) => span.TotalSeconds >= 1
        ? $"{span.TotalSeconds:0.0}s"
        : $"{Math.Max(1, (int)span.TotalMilliseconds)}ms";

    /// <summary>
    /// 卡片的补充说明。
    /// </summary>
    /// <remarks>
    /// <b>结果未知的文案必须压过诊断信息</b>：两者都有时，先要让用户看到
    /// "不要重试"——诊断细节是给排查用的，放后面。
    /// </remarks>
    private static string? DescribeMessage(IpcToolCallItem item)
    {
        if (item.Status == IpcToolCallStatus.Unknown)
        {
            return item.Diagnostic is { Length: > 0 } d
                ? $"结果未知，请人工核实，不要重试。（{d}）"
                : "结果未知，请人工核实，不要重试。";
        }

        return item.Diagnostic;
    }

    /// <summary>
    /// IPC 的 <see cref="ToolCallStatus"/> 映射到 Arc 的 <c>ToolCallStatus</c>。
    /// </summary>
    /// <remarks>
    /// <b><see cref="IpcToolCallStatus.Unknown"/> 必须保留语义</b>：Arc 没有"结果未知"这一档。
    /// 不能简单映成 <c>Error</c>——那会让用户以为可以重试，而 <c>Unknown</c>
    /// 的真实含义是"可能执行了但不知道结果，必须人工核实"。
    /// <para>
    /// 所以映成 <c>Error</c>，但在 Message 里显式写清"结果未知，请人工核实，不要重试"。
    /// </para>
    /// </remarks>
    private static ArcToolCallStatus MapStatus(IpcToolCallStatus status) => status switch
    {
        IpcToolCallStatus.Requested => ArcToolCallStatus.Running,
        IpcToolCallStatus.AwaitingApproval => ArcToolCallStatus.Approval,
        IpcToolCallStatus.Running => ArcToolCallStatus.Running,
        IpcToolCallStatus.Succeeded => ArcToolCallStatus.Success,
        IpcToolCallStatus.Failed => ArcToolCallStatus.Error,
        IpcToolCallStatus.Rejected => ArcToolCallStatus.Denied,
        IpcToolCallStatus.Cancelled => ArcToolCallStatus.Error,
        IpcToolCallStatus.Unknown => ArcToolCallStatus.Error,
        _ => ArcToolCallStatus.Error,
    };

    private static string DescribeTitle(IpcToolCallItem item) => item.Status switch
    {
        IpcToolCallStatus.Running or IpcToolCallStatus.Requested => $"正在调用 {item.ToolName}",
        IpcToolCallStatus.AwaitingApproval => $"等待审批：{item.ToolName}",
        IpcToolCallStatus.Succeeded => $"已调用 {item.ToolName}",
        IpcToolCallStatus.Failed => $"{item.ToolName} 失败",
        IpcToolCallStatus.Rejected => $"{item.ToolName} 被拒绝",
        IpcToolCallStatus.Cancelled => $"{item.ToolName} 已取消",

        // 结果未知：文案必须点明"不要重试"
        IpcToolCallStatus.Unknown => $"{item.ToolName}：结果未知，请人工核实，不要重试",

        _ => item.ToolName,
    };

    private static Control BuildPlan(PlanItem item)
    {
        var steps = new Avalonia.Collections.AvaloniaList<AgentPlanStep>();
        foreach (var step in item.Steps)
        {
            steps.Add(new AgentPlanStep
            {
                Title = step.Content,
                State = MapStepState(step.Status),
            });
        }

        return new Border
        {
            Margin = new Thickness(ConversationMetrics.Gutter, 6),
            Child = new AgentPlan { Steps = steps },
        };
    }

    private static AgentPlanStepState MapStepState(string status) => status switch
    {
        "completed" => AgentPlanStepState.Done,
        "in_progress" => AgentPlanStepState.Active,
        _ => AgentPlanStepState.Pending,
    };

    private static Control BuildNotice(NoticeItem item)
    {
        var iconKind = item.Level switch
        {
            NoticeLevel.Error => TKCode.Arc.Icons.Lucide.LucideIconKind.CircleAlert,
            NoticeLevel.Warning => TKCode.Arc.Icons.Lucide.LucideIconKind.TriangleAlert,
            _ => TKCode.Arc.Icons.Lucide.LucideIconKind.Info,
        };

        Color ResolveTone() => item.Level switch
        {
            NoticeLevel.Error => DshTheme.Danger,
            NoticeLevel.Warning => DshTheme.WarningText,
            _ => DshTheme.LabelSecondary,
        };

        var icon = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = iconKind,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0),
        };
        DshTheme.Bind(icon, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, ResolveTone);

        var text = new TextBlock
        {
            Text = item.Text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
        };

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8,
        };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(text, 1);
        row.Children.Add(icon);
        row.Children.Add(text);

        var border = new Border
        {
            Margin = new Thickness(ConversationMetrics.Gutter, 4),
            Padding = new Thickness(12, 8),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            Child = row,
        };
        DshTheme.Bind(border, Border.BackgroundProperty, () => item.Level switch
        {
            NoticeLevel.Error => DshTheme.WithAlpha(DshTheme.Danger, 20),
            NoticeLevel.Warning => DshTheme.WithAlpha(DshTheme.Warning, 20),
            _ => DshTheme.WithAlpha(DshTheme.LabelSecondary, 14),
        });
        return border;
    }

    /// <summary>
    /// 建轮次导航轨道：右侧 28px 竖排刻度（M13）。
    /// </summary>
    /// <remarks>
    /// 几何全部走 <see cref="TurnRail"/>（28 / 10 / 6 / 20×2 都来自 dsh），
    /// 这里只负责摆放与交互。
    /// <para>
    /// <b>为什么用 Canvas 而不是 StackPanel</b>：刻度要靠
    /// <see cref="TurnRail.CenterOf"/> 精确落位，而 StackPanel 会引入自己的
    /// 间距规则；dsh 那边是绝对定位的虚拟列表。
    /// </para>
    /// <para>
    /// <b>初始不显示</b>：宽度 ≤900 或轮次少于 2 时整条没有意义，
    /// 由 <see cref="RefreshTurnRail"/> 在每次刷新时按这两个条件裁决。
    /// </para>
    /// </remarks>
    private Canvas BuildTurnRail()
    {
        var rail = new Canvas
        {
            Width = TurnRail.RailWidth,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = true,
            Background = Avalonia.Media.Brushes.Transparent,
            IsVisible = false,
        };

        // 主题变化时刷新刻度颜色
        DshTheme.Bind(rail, RefreshTurnRail);
        return rail;
    }

    /// <summary>
    /// 按当前轮次重建轨道刻度。
    /// </summary>
    /// <remarks>
    /// <b>每次 Refresh 全量重建</b>：与列表一致的做法。刻度数量等于轮次数，
    /// 增量维护的复杂度不值得——它的元素数比消息少一个量级。
    /// </remarks>
    private void RefreshTurnRail()
    {
        if (_turnRail is null) return;

        // 轮次顺序 = 全量分页轮次（含未加载前缀）+ 实时列表内首次出现顺序
        var turnIds = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var id in _historyWindow.AllTurnIds)
        {
            if (seen.Add(id)) turnIds.Add(id);
        }

        foreach (var item in _items)
        {
            if (TurnIdOf(item) is not { Length: > 0 } id) continue;
            if (seen.Add(id)) turnIds.Add(id);
        }

        // **宽度取列表的，不取自己的**：构造期 ConversationView 自己还没被测量
        // （Bounds.Width 恒 0），而 _list 在布局后会有真实宽度。
        // 用 0 判断会把轨道永久藏起来——实测第一版就是这样，一次都没显示过。
        var width = Bounds.Width > 0 ? Bounds.Width : _list.Bounds.Width;
        var visible = TurnRail.ShouldShow(turnIds.Count, width);
        _turnRail.IsVisible = visible;
        _turnRail.Height = TurnRail.ContentHeight(turnIds.Count);

        if (!visible) return;

        // 已存在的刻度复用，缺的补、多的删
        while (_turnMarks.Count > turnIds.Count)
        {
            _turnRail.Children.Remove(_turnMarks[^1].Mark);
            _turnMarks.RemoveAt(_turnMarks.Count - 1);
        }

        for (var i = 0; i < turnIds.Count; i++)
        {
            if (i >= _turnMarks.Count)
            {
                var mark = BuildTurnMark();
                _turnRail.Children.Add(mark);
                _turnMarks.Add((turnIds[i], mark));
            }

            // 轮次可能因为重排而换位（旧数据被清掉等），把 Tag 同步过去
            var (turnId, markControl) = _turnMarks[i];
            if (turnId != turnIds[i])
            {
                turnId = turnIds[i];
                _turnMarks[i] = (turnId, markControl);
            }
            markControl.Tag = turnId;

            var active = turnId == _currentTurnId;
            var isLoaded = _historyWindow.IsTurnLoaded(turnId);
            var markState = active
                ? TurnMarkState.Active
                : isLoaded
                    ? TurnMarkState.Resting
                    : TurnMarkState.Unloaded;

            var plainTip = isLoaded ? $"第 {i + 1} 轮" : $"第 {i + 1} 轮（未加载，点击加载并跳转）";
            ToolTip.SetTip(markControl, BuildTurnHoverPreview(i + 1, turnId, isLoaded, active));
            AutomationProperties.SetName(markControl, plainTip);

            Canvas.SetTop(markControl, TurnRail.CenterOf(i) - TurnRail.TurnSpacing / 2);
            Canvas.SetRight(markControl, 0);

            ApplyTurnMarkState(markControl, markState, active);
        }

        UpdateTurnRailOffset();
    }

    /// <summary>悬停在 TurnRail 刻度上时显示的轮次预览卡片（对齐 dsh 的 TurnRail hover card）。</summary>
    private Control BuildTurnHoverPreview(int index, string turnId, bool isLoaded, bool isCurrent)
    {
        var promptExcerpt = FindTurnPromptExcerpt(turnId);
        var stateLabel = isCurrent
            ? "当前所在"
            : isLoaded ? "点击跳转" : "未加载 · 点击加载并跳转";

        var header = new TextBlock
        {
            Text = $"第 {index} 轮 · {stateLabel}",
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
        };
        DshTheme.Bind(header, TextBlock.ForegroundProperty, () =>
            isCurrent ? DshTheme.Accent : DshTheme.LabelSecondary);

        var stack = new StackPanel
        {
            Spacing = 3,
            MaxWidth = 260,
        };
        stack.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(promptExcerpt))
        {
            var body = new TextBlock
            {
                Text = promptExcerpt,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            DshTheme.Bind(body, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
            stack.Children.Add(body);
        }

        return stack;
    }

    private string? FindTurnPromptExcerpt(string turnId)
    {
        // 先查当前已挂载条目
        foreach (var item in _items)
        {
            if (TurnIdOf(item) == turnId && item is UserMessageItem u && !string.IsNullOrWhiteSpace(u.Text))
            {
                var trimmed = u.Text.Trim().Replace("\r", " ").Replace("\n", " ");
                return trimmed.Length <= 110 ? trimmed : trimmed[..110] + "…";
            }
        }

        // 未加载的历史轮次查分页窗口缓存
        if (_historyWindow.TryGetTurn(turnId, out var snap))
        {
            var user = snap.Items.OfType<UserMessageItem>().FirstOrDefault(u => !string.IsNullOrWhiteSpace(u.Text));
            if (user is not null)
            {
                var trimmed = user.Text.Trim().Replace("\r", " ").Replace("\n", " ");
                return trimmed.Length <= 110 ? trimmed : trimmed[..110] + "…";
            }
        }

        return null;
    }

    /// <summary>当前正在读的轮次（轨道上显示为最长的一条）。</summary>
    private string? _currentTurnId;

    /// <summary>建一条刻度：视觉为 20×2 横线，命中区扩大到 20×10 且支持键盘焦点。</summary>
    private Border BuildTurnMark()
    {
        var bar = new Border
        {
            Width = TurnRail.MarkWidth,
            Height = TurnRail.MarkHeight,
            CornerRadius = new CornerRadius(TurnRail.MarkHeight / 2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Background = DshTheme.Brush(DshTheme.BorderL4),
        };

        var mark = new Border
        {
            Width = TurnRail.MarkWidth,
            Height = TurnRail.TurnSpacing,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Right,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            Focusable = true,
            Child = bar,
        };

        // 静止态是 scaleX(0.6)：用 RenderTransform 表达，不缩宽度——
        // 缩宽度会让 2px 的线在分数宽下被像素对齐压掉。
        mark.RenderTransformOrigin = new Avalonia.RelativePoint(1, 0.5, Avalonia.RelativeUnit.Relative);
        mark.RenderTransform = new Avalonia.Media.ScaleTransform(TurnRail.ScaleFor(TurnMarkState.Resting), 1);

        // hover：预览态（更长、更亮），dsh 的 .markPreview
        mark.PointerEntered += (_, _) =>
        {
            if (mark.Tag is string id && id == _currentTurnId) return;
            ApplyTurnMarkState(mark, TurnMarkState.Preview, false);
        };

        mark.PointerExited += (_, _) =>
        {
            if (mark.Tag is string id)
            {
                if (id == _currentTurnId) return;
                var restState = _historyWindow.IsTurnLoaded(id)
                    ? TurnMarkState.Resting
                    : TurnMarkState.Unloaded;
                ApplyTurnMarkState(mark, restState, false);
                return;
            }
            ApplyTurnMarkState(mark, TurnMarkState.Resting, false);
        };

        mark.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            if (mark.Tag is string turnId) ScrollToTurn(turnId);
        };

        mark.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space && mark.Tag is string turnId)
            {
                e.Handled = true;
                ScrollToTurn(turnId);
            }
        };

        return mark;
    }

    /// <summary>滚到某一轮的第一条消息。</summary>
    /// <remarks>
    /// <b>按条目在列表中的位置算偏移，不按轮次序号等比换算</b>：
    /// 每轮的消息长度差很多（一个长回答可能是短问题的 50 倍），
    /// 等比换算会落到完全错误的地方。
    /// <para>
    /// 按渲染后的消息根定位；虚拟化容器尚未生成时先让列表实现该行，再读取其坐标。
    /// </para>
    /// </remarks>
    private void ScrollToTurn(string turnId)
    {
        PrependTurns(_historyWindow.LoadThroughTurn(turnId), preservePosition: false);
        var index = _roots.FindIndex(root => TurnIdOf(FirstItem(root)) == turnId);
        if (index < 0) return;

        _stickToBottom = false;
        _positioningHistory = true;
        try
        {
            UpdateLayout();
            if (RowTop(index) is { } top)
                SetHistoryOffset(top);
        }
        finally
        {
            _positioningHistory = false;
        }

        // 记住"用户选了哪一轮"，刻度上它是最长的
        _currentTurnId = turnId;
        RefreshTurnRail();
    }

    /// <summary>把一个刻度拨到指定状态。</summary>
    private static void ApplyTurnMarkState(Border mark, TurnMarkState state, bool active)
    {
        mark.RenderTransform = new Avalonia.Media.ScaleTransform(TurnRail.ScaleFor(state), 1);

        var bar = mark.Child as Border ?? mark;
        bar.Background = DshTheme.Brush(state switch
        {
            TurnMarkState.Active => DshTheme.LabelPrimary,
            TurnMarkState.Preview => DshTheme.LabelTertiary,
            TurnMarkState.Unloaded => DshTheme.BorderL4,
            _ => DshTheme.BorderL4,
        });

        mark.Opacity = state == TurnMarkState.Unloaded ? 0.6 : 1.0;
        _ = active;
    }

    /// <summary>轨道跟着滚动位置上下走（dsh 的刻度是相对整段会话的）。</summary>
    private void UpdateTurnRailOffset()
    {
        if (_turnRail is null || !_turnRail.IsVisible) return;

        // 轨道整体高度固定，不随滚动位移——dsh 的刻度代表"第几轮"，
        // 与当前滚动位置无关。这里只保证它垂直居中于消息流区域。
        var host = _turnRail.Parent as Control;
        if (host is null) return;

        var top = Math.Max(0, (host.Bounds.Height - _turnRail.Height) / 2);
        _turnRail.Margin = new Thickness(0, top, 4, 0);
    }

    /// <summary>当前被选中的轮次（自检用）。</summary>
    public string? CurrentTurnForProbe => _currentTurnId;

    /// <summary>滚动器（自检用，读当前偏移）。</summary>
    public ScrollViewer ScrollForProbe => _scroll;

    /// <summary>轮次导航轨道控件（自检用）。</summary>
    public Canvas? TurnRailForProbe => _turnRail;

    /// <summary>轨道上实际建出的刻度数（自检用）。</summary>
    public int TurnMarkCountForProbe => _turnMarks.Count;

    /// <summary>
    /// 建一条推理行的控件（自检用）。
    /// </summary>
    /// <remarks>
    /// <b>为什么要把构建路径暴露出来</b>：列表用虚拟化面板，
    /// 无头环境下不实体化容器（实测 Bounds 恒 0x0、容器 0 个），
    /// 所以从视觉树里查不到条目控件。
    /// 但"默认收起"这条必须验到**真实控件**——纯函数测不了"正文是否可见"。
    /// 这里返回的就是 <see cref="BuildReasoning"/> 的产物，
    /// 与列表里渲染走的同一段代码，不是另建一条路。
    /// </remarks>
    public Control BuildReasoningForProbe(ReasoningItem item) => BuildReasoning(item);

    /// <summary>
    /// 推理行：默认收起，只显示首行预览；点开后显示全文（第三层折叠）。
    /// </summary>
    /// <remarks>
    /// <b>第三层是独立的一层</b>：整轮 → 过程组 → 单条推理，可见性由外向内生效。
    /// 这里只管自己这一条展开与否，不关心外层开着没开。
    /// <para>
    /// <b>预览文案随状态变化</b>：运行中取「最新一段已完成的首行」，
    /// 完成后取「全文首行」，两者都去掉 <c>**</c> 标记；纯空白块不建行。
    /// 规则见 <see cref="ReasoningPreview"/>，检查
    /// <c>reasoning-preview-matches-dsh-rules</c> 钉住这些语义。
    /// </para>
    /// <para>
    /// <b>展开状态要持久</b>：<see cref="Refresh"/> 会重建所有控件，
    /// 只存在局部变量里的话，流式过程中每来一段推理用户的展开状态就丢一次。
    /// 所以按条目 Id 记到 <c>_expandedReasoning</c>。
    /// </para>
    /// </remarks>
    private Control BuildReasoning(ReasoningItem item)
    {
        // 纯空白推理不产生行（README: "Only reasoning blocks with
        // non-whitespace text produce individual rows"）。流式过程中会先推
        // 一个空块，为它建行会让界面闪一行空气。
        if (!ReasoningPreview.ProducesRow(item.Text))
            return new Panel { IsVisible = false };

        var preview = ReasoningPreview.PreviewFor(
            _presentation, item.Text, item.IsStreaming, _expandedReasoning.Contains(item.Id));

        // 预览为空说明该块没有可显示的首行（未完成的单行）——
        // 这时用一行占位，而不是把整段正文摊开。
        var collapsedLabel = preview ?? "思考中";

        var body = new TextBlock
        {
            Text = item.Text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            FontStyle = FontStyle.Italic,
            Margin = new Thickness(0, 4, 0, 0),
        };
        DshTheme.Bind(body, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var previewText = new TextBlock
        {
            Text = collapsedLabel,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12,
            FontStyle = FontStyle.Italic,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(previewText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var brainIcon = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.Brain,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(brainIcon, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

        var expanded = _expandedReasoning.Contains(item.Id);
        var chevron = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = expanded
                ? TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronDown
                : TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronRight,
            Size = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(chevron, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

        // 用 Grid("Auto,*,Auto") 让 CharacterEllipsis 真正获得有限宽度约束
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 6,
        };
        Grid.SetColumn(brainIcon, 0);
        Grid.SetColumn(previewText, 1);
        Grid.SetColumn(chevron, 2);
        row.Children.Add(brainIcon);
        row.Children.Add(previewText);
        row.Children.Add(chevron);

        var content = new StackPanel { Children = { row, body } };
        body.IsVisible = expanded;

        var host = new Border
        {
            Margin = new Thickness(ConversationMetrics.Gutter, 2),
            Padding = new Thickness(8, 4),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            Focusable = true,
            Child = content,
        };
        AutomationProperties.SetName(host, $"思考过程：{collapsedLabel}");

        void ToggleReasoning()
        {
            var nowExpanded = !body.IsVisible;
            if (nowExpanded) _stickToBottom = false;

            _expandedReasoning.Remove(item.Id);
            if (nowExpanded) _expandedReasoning.Add(item.Id);

            body.IsVisible = nowExpanded;
            row.IsVisible = !nowExpanded;
            chevron.Kind = nowExpanded
                ? TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronDown
                : TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronRight;
        }

        host.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            ToggleReasoning();
        };

        host.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space)
            {
                e.Handled = true;
                ToggleReasoning();
            }
        };

        // 已经展开过的（Refresh 重建时）保持展开态
        if (expanded) row.IsVisible = false;

        return host;
    }

    /// <summary>
    /// 未知 kind 的降级卡片。
    /// </summary>
    private static Control BuildUnknown(ConversationItem item)
    {
        var label = new TextBlock
        {
            Text = $"（未识别的条目类型：{item.GetType().Name}）",
            FontSize = 12,
        };
        DshTheme.Bind(label, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var border = new Border
        {
            Margin = new Thickness(ConversationMetrics.Gutter, 4),
            Padding = new Thickness(12, 8),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            BorderThickness = new Thickness(1),
            Child = label,
        };
        DshTheme.Bind(border, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return border;
    }
}
