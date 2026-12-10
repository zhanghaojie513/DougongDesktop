using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcBadge = TKCode.Arc.Badge;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 会话中区「编队」标签页（1:1 对齐 DSH <c>dsh-context</c> Multi-Agent Fleet / Pulse 视图）：
/// <list type="number">
/// <item>顶部 Pulse Hero 横幅（<c>AGENT 网络 / 时间</c> · 三柱脉冲灯 · <c>多 Agent 编队</c> · 4 枚实时 KPI 卡）；</item>
/// <item>Agent 网络拓扑卡片（主控 → 子智能体连线与上下文/状态摘要，点击按成员联动筛选全部面板）；</item>
/// <item>「跨 Agent 协作」泳道时间线（按成员分泳道展示委派与回报节点，支持成员搜索）；</item>
/// <item>「协作任务」工作项面板（状态筛选胶囊 + 可展开委派详情 + 真实取消与取回完整结果）；</item>
/// <item>「事件检查」记录流（按委派/回报筛选并检视完整跨 Agent 事件与结算回报）。</item>
/// </list>
/// </summary>
public sealed class SessionFleetPanel : UserControl
{
    private static readonly Color PulseViolet = Color.Parse("#8B5CF6");
    private static readonly Color PulseCyan = Color.Parse("#06B6D4");
    private static readonly Color[] AgentPalette =
    [
        Color.Parse("#6366F1"),
        Color.Parse("#06B6D4"),
        Color.Parse("#F59E0B"),
        Color.Parse("#10B981"),
        Color.Parse("#EC4899"),
        Color.Parse("#8B5CF6"),
    ];

    private readonly TextBlock _statAgentsVal = new() { Text = "1", FontSize = 20, FontWeight = FontWeight.Bold };
    private readonly TextBlock _statRunningVal = new() { Text = "0", FontSize = 20, FontWeight = FontWeight.Bold };
    private readonly TextBlock _statTasksVal = new() { Text = "0", FontSize = 20, FontWeight = FontWeight.Bold };
    private readonly TextBlock _statMessagesVal = new() { Text = "0", FontSize = 20, FontWeight = FontWeight.Bold };

    private readonly Border _selectedAgentChip;
    private readonly TextBlock _selectedAgentChipText = new() { FontSize = 12 };
    private readonly Border[] _beaconBars;
    private readonly DispatcherTimer _beaconTimer;
    private int _beaconTick;

    private readonly StackPanel _networkHost = new() { Spacing = 10 };
    private readonly TextBlock _timelineSubText = new() { FontSize = 11 };
    private readonly TextBox _laneSearchBox;
    private readonly StackPanel _swimlanesHost = new() { Spacing = 0 };

    private readonly TextBlock _tasksSubText = new() { FontSize = 11 };
    private readonly TextBox _taskSearchBox;
    private readonly StackPanel _taskFiltersHost = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly StackPanel _tasksHost = new() { Spacing = 6 };

    private readonly TextBlock _eventsSubText = new() { FontSize = 11 };
    private readonly StackPanel _eventFiltersHost = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly StackPanel _eventsHost = new() { Spacing = 6 };

    private string _leadTitleText = "当前会话";
    private string _leadModelText = "默认模型";
    private bool _leadRunning;
    private int _leadTurns;
    private int _leadSteps;
    private int _leadTotalTokens;
    private double _leadContextRatio;

    private IReadOnlyList<SubagentInfo> _agents = [];
    private IReadOnlyList<TrajectoryTurnView> _trajectory = [];
    private readonly Dictionary<string, SubagentOutcome> _outcomes = new(StringComparer.Ordinal);

    private string? _selectedAgentId;
    private string? _expandedTaskId;
    private string? _selectedEventKey;
    private string _laneQuery = string.Empty;
    private string _taskQuery = string.Empty;
    private string _taskStatusFilter = "all";
    private string _eventKindFilter = "all";

    public event Action? RefreshRequested;
    public event Action<string>? CancelSubagentRequested;
    public event Action<string>? TakeSubagentResultRequested;

    public IReadOnlyList<SubagentInfo> Agents => _agents;
    public string? SelectedAgentId => _selectedAgentId;

    public SessionFleetPanel()
    {
        DshTheme.Bind(_statAgentsVal, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        _statRunningVal.Foreground = DshTheme.Brush(PulseCyan);
        DshTheme.Bind(_statTasksVal, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        _statMessagesVal.Foreground = DshTheme.Brush(PulseViolet);
        DshTheme.Bind(_timelineSubText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        DshTheme.Bind(_tasksSubText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        DshTheme.Bind(_eventsSubText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        DshTheme.Bind(_selectedAgentChipText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        // ── 1. Fleet Header（去除无交互装饰性全大写眉标，直切标题与真实活跃脉动） ──
        _beaconBars =
        [
            MakeBeaconBar(8),
            MakeBeaconBar(18),
            MakeBeaconBar(12),
        ];
        foreach (var bar in _beaconBars)
        {
            bar.Transitions =
            [
                new DoubleTransition { Property = Layoutable.HeightProperty, Duration = TimeSpan.FromMilliseconds(220), Easing = DshMotion.EaseInOut() },
            ];
        }

        _beaconTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _beaconTimer.Tick += (_, _) =>
        {
            if (DshMotion.ReducedMotion)
            {
                ResetBeaconIdle();
                return;
            }
            _beaconTick = (_beaconTick + 1) % 6;
            double[] pattern = _beaconTick switch
            {
                0 => [7, 18, 11],
                1 => [13, 12, 17],
                2 => [18, 8, 13],
                3 => [11, 16, 8],
                4 => [8, 19, 14],
                _ => [15, 10, 16],
            };
            for (var i = 0; i < _beaconBars.Length; i++)
                _beaconBars[i].Height = pattern[i];
        };
        DetachedFromVisualTree += (_, _) => _beaconTimer.Stop();

        var beacon = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2.5,
            VerticalAlignment = VerticalAlignment.Center,
            Height = 20,
            Children = { _beaconBars[0], _beaconBars[1], _beaconBars[2] },
        };

        var title = new TextBlock
        {
            Text = "多 Agent 编队",
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var clearFilterBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 18,
            Height = 18,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Content = new LucideIcon { Kind = LucideIconKind.X, Size = 10, Foreground = DshTheme.Brush(PulseViolet) },
        };
        clearFilterBtn.Click += (_, _) => SelectAgent(null);

        _selectedAgentChip = new Border
        {
            CornerRadius = new CornerRadius(999),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 2, 4, 2),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            BorderBrush = DshTheme.Brush(DshTheme.WithAlpha(PulseViolet, 110)),
            Background = DshTheme.Brush(DshTheme.WithAlpha(PulseViolet, 22)),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _selectedAgentChipText, clearFilterBtn },
            },
        };

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 9,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { beacon, title, _selectedAgentChip },
        };

        var subtitle = new TextBlock
        {
            Text = "在同一时间线上，观察 Agent 间的通讯、活跃泳道与委派工作。",
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(subtitle, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var headingStack = new StackPanel
        {
            Spacing = 4,
            Children = { titleRow, subtitle },
        };

        var refreshBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            VerticalAlignment = VerticalAlignment.Top,
            Content = new LucideIcon { Kind = LucideIconKind.RefreshCw, Size = 13 },
        };
        ToolTip.SetTip(refreshBtn, "刷新编队状态");
        AutomationProperties.SetAutomationId(refreshBtn, "FleetRefreshButton");
        refreshBtn.Click += (_, _) => RefreshRequested?.Invoke();

        var statsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Top,
            Children =
            {
                MakeStatTile("Agent", _statAgentsVal, "FleetStatAgents"),
                MakeStatTile("运行中", _statRunningVal, "FleetStatRunning"),
                MakeStatTile("工作项", _statTasksVal, "FleetStatTasks"),
                MakeStatTile("消息", _statMessagesVal, "FleetStatMessages"),
                refreshBtn,
            },
        };

        var heroGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 16,
        };
        Grid.SetColumn(headingStack, 0);
        Grid.SetColumn(statsRow, 1);
        heroGrid.Children.Add(headingStack);
        heroGrid.Children.Add(statsRow);

        var gradientBar = new Border
        {
            Height = 2,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(PulseViolet, 0),
                    new GradientStop(PulseCyan, 0.55),
                    new GradientStop(Colors.Transparent, 1),
                },
            },
        };

        var heroShell = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = new StackPanel
            {
                Spacing = 0,
                Children =
                {
                    new Border { Padding = new Thickness(16, 14, 14, 12), Child = heroGrid },
                    gradientBar,
                },
            },
        };
        AutomationProperties.SetAutomationId(heroShell, "FleetPulseHeader");
        DshTheme.Bind(heroShell, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(heroShell, Border.BorderBrushProperty, () => DshTheme.WithAlpha(PulseViolet, 55));

        // ── 2. Agent 网络拓扑卡片 ──
        var networkCard = BuildSectionCard(
            automationId: "FleetNetworkCard",
            iconKind: LucideIconKind.Network,
            iconColor: PulseViolet,
            title: "Agent 网络",
            subtitleControl: null,
            trailingControl: null,
            body: _networkHost);

        // ── 3. 跨 Agent 协作泳道时间线卡片 ──
        _laneSearchBox = MakeCompactSearchBox("FleetLaneSearchInput", "搜索 Agent…", q =>
        {
            _laneQuery = q;
            RebuildAllBoards();
        });
        var timelineCard = BuildSectionCard(
            automationId: "FleetTimelineCard",
            iconKind: LucideIconKind.Users,
            iconColor: PulseViolet,
            title: "跨 Agent 协作",
            subtitleControl: _timelineSubText,
            trailingControl: _laneSearchBox,
            body: _swimlanesHost);

        // ── 4. 协作任务工作项卡片 ──
        _taskSearchBox = MakeCompactSearchBox("FleetTaskSearchInput", "搜索工作项…", q =>
        {
            _taskQuery = q;
            RebuildAllBoards();
        });
        var tasksCardBody = new StackPanel
        {
            Spacing = 8,
            Children = { _taskFiltersHost, _tasksHost },
        };
        var tasksCard = BuildSectionCard(
            automationId: "FleetTasksCard",
            iconKind: LucideIconKind.ListChecks,
            iconColor: PulseCyan,
            title: "协作任务",
            subtitleControl: _tasksSubText,
            trailingControl: _taskSearchBox,
            body: tasksCardBody);

        // ── 5. 事件检查详情流卡片 ──
        var eventsCardBody = new StackPanel
        {
            Spacing = 8,
            Children = { _eventFiltersHost, _eventsHost },
        };
        var eventsCard = BuildSectionCard(
            automationId: "FleetEventsCard",
            iconKind: LucideIconKind.Activity,
            iconColor: PulseCyan,
            title: "事件检查",
            subtitleControl: _eventsSubText,
            trailingControl: null,
            body: eventsCardBody);

        var bodyStack = new StackPanel
        {
            Spacing = 12,
            MaxWidth = 960,
            Margin = new Thickness(20, 16, 20, 28),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { heroShell, networkCard, timelineCard, tasksCard, eventsCard },
        };

        var scroller = new ScrollArea
        {
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Auto,
            FadeLength = 0,
            Content = bodyStack,
        };
        DshTheme.Bind(scroller, ScrollArea.BackgroundProperty, () => DshTheme.PageBackground);
        Content = scroller;

        RebuildAllBoards();
    }

    public void UpdateLeadSummary(
        string? title,
        string? modelName,
        bool isRunning,
        int turns,
        int steps,
        int totalTokens,
        double contextRatio = 0)
    {
        _leadTitleText = string.IsNullOrWhiteSpace(title) ? "当前会话" : title.Trim();
        _leadModelText = string.IsNullOrWhiteSpace(modelName) ? "默认模型" : modelName.Trim();
        _leadRunning = isRunning;
        _leadTurns = turns;
        _leadSteps = steps;
        _leadTotalTokens = totalTokens;
        _leadContextRatio = Math.Clamp(contextRatio, 0, 1);
        RebuildAllBoards();
    }

    public void ApplySubagents(IReadOnlyList<SubagentInfo> agents)
    {
        _agents = agents ?? [];
        if (_selectedAgentId is not null
            && !string.Equals(_selectedAgentId, TrajectoryProjection.OrchestratorId, StringComparison.Ordinal)
            && !_agents.Any(a => string.Equals(a.Id, _selectedAgentId, StringComparison.Ordinal)))
        {
            _selectedAgentId = null;
        }
        RebuildAllBoards();
    }

    public void ApplyTrajectory(IReadOnlyList<TrajectoryTurnView> turns)
    {
        _trajectory = turns ?? [];
        RebuildAllBoards();
    }

    public void ApplyOutcome(SubagentOutcome? outcome)
    {
        if (outcome is null) return;
        _outcomes[outcome.Id] = outcome;
        _expandedTaskId = outcome.Id;
        _selectedEventKey = $"settled:{outcome.Id}";
        RebuildAllBoards();
    }

    public void SelectAgent(string? agentId)
    {
        _selectedAgentId = string.Equals(_selectedAgentId, agentId, StringComparison.Ordinal) ? null : agentId;
        RebuildAllBoards();
    }

    private void RebuildAllBoards()
    {
        var allEvents = BuildFleetEvents();
        var runningCount = (_leadRunning ? 1 : 0) + _agents.Count(a => a.State == SubagentRunState.Running);
        if (runningCount > 0 && !DshMotion.ReducedMotion)
        {
            if (!_beaconTimer.IsEnabled) _beaconTimer.Start();
        }
        else
        {
            ResetBeaconIdle();
        }

        _statAgentsVal.Text = (1 + _agents.Count).ToString(CultureInfo.InvariantCulture);
        _statRunningVal.Text = runningCount.ToString(CultureInfo.InvariantCulture);
        _statTasksVal.Text = _agents.Count.ToString(CultureInfo.InvariantCulture);
        _statMessagesVal.Text = allEvents.Count.ToString(CultureInfo.InvariantCulture);

        if (_selectedAgentId is not null)
        {
            _selectedAgentChipText.Text = $"正在筛选 · {ResolveAgentDisplayName(_selectedAgentId)}";
            _selectedAgentChip.IsVisible = true;
        }
        else
        {
            _selectedAgentChip.IsVisible = false;
        }

        RebuildNetworkCard();
        RebuildSwimlanesCard(allEvents);
        RebuildTasksCard();
        RebuildEventsCard(allEvents);
    }

    private List<FleetEventRecord> BuildFleetEvents()
    {
        var list = new List<FleetEventRecord>();
        foreach (var sub in _agents.OrderBy(a => a.StartedAt))
        {
            var label = string.IsNullOrWhiteSpace(sub.Label) ? sub.Id : sub.Label;
            list.Add(new FleetEventRecord(
                Key: $"delegation:{sub.Id}",
                Kind: "delegation",
                KindLabel: "委派",
                FromId: TrajectoryProjection.OrchestratorId,
                ToId: sub.Id,
                Timestamp: sub.StartedAt,
                Summary: $"主控创建并委派给 {label}",
                Detail: $"子智能体 ID：{sub.Id}\n执行轮数：{sub.ToolRounds?.ToString(CultureInfo.InvariantCulture) ?? "—"}\n当前状态：{FormatState(sub.State)}"));

            if (sub.State != SubagentRunState.Running)
            {
                _outcomes.TryGetValue(sub.Id, out var outcome);
                var body = outcome?.Text ?? outcome?.Diagnostic ?? (sub.State switch
                {
                    SubagentRunState.Completed => "子智能体已完成执行（点击「查看结果」可拉取完整回报原文）。",
                    SubagentRunState.Failed => "子智能体执行失败。",
                    _ => "子智能体已被取消。",
                });
                list.Add(new FleetEventRecord(
                    Key: $"settled:{sub.Id}",
                    Kind: "settled",
                    KindLabel: "回报",
                    FromId: sub.Id,
                    ToId: TrajectoryProjection.OrchestratorId,
                    Timestamp: sub.StartedAt.AddSeconds(Math.Max(1, (sub.ToolRounds ?? 1) * 2)),
                    Summary: $"{label} 的运行时结算通知 · {FormatState(sub.State)}",
                    Detail: body));
            }
        }

        return list.OrderBy(e => e.Timestamp).ToList();
    }

    private void RebuildNetworkCard()
    {
        _networkHost.Children.Clear();

        var leadSelected = string.Equals(_selectedAgentId, TrajectoryProjection.OrchestratorId, StringComparison.Ordinal);
        var metaParts = new List<string> { _leadModelText, $"{_leadTurns} 轮 · {_leadSteps} 步" };
        if (_leadTotalTokens > 0) metaParts.Add($"{ComposerStatsBar.FormatCompactTokens(_leadTotalTokens)} tok");

        var leadCard = BuildAgentNodeCard(
            agentId: TrajectoryProjection.OrchestratorId,
            name: _leadTitleText,
            role: "主控",
            accent: DshTheme.Accent,
            isRunning: _leadRunning,
            stateLabel: _leadRunning ? "运行中" : _leadTurns > 0 ? "最近一轮已完成" : "空闲",
            stateColor: _leadRunning ? PulseCyan : DshTheme.Success,
            metaLine: string.Join(" · ", metaParts),
            contextRatio: _leadContextRatio,
            selected: leadSelected);

        _networkHost.Children.Add(leadCard);

        if (_agents.Count == 0)
        {
            var hint = new TextBlock
            {
                Text = "当前为单 Agent 模式；当主控通过 subagent 工具委派并行子智能体时，完整编队拓扑与连接线会在此展开。",
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 2, 0, 0),
            };
            DshTheme.Bind(hint, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            _networkHost.Children.Add(hint);
            return;
        }

        var connectorStem = new Border
        {
            Width = 2,
            Height = 14,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(24, 0, 0, 0),
            Background = DshTheme.Brush(DshTheme.WithAlpha(PulseViolet, 140)),
        };
        _networkHost.Children.Add(connectorStem);

        var subGrid = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 10,
            LineSpacing = 10,
            Margin = new Thickness(16, 0, 0, 0),
        };

        for (var i = 0; i < _agents.Count; i++)
        {
            var sub = _agents[i];
            var hue = AgentPalette[i % AgentPalette.Length];
            var stateColor = sub.State switch
            {
                SubagentRunState.Running => PulseCyan,
                SubagentRunState.Completed => DshTheme.Success,
                SubagentRunState.Failed => DshTheme.Danger,
                _ => DshTheme.LabelTertiary,
            };
            var subMeta = new List<string> { $"开始 {sub.StartedAt.ToLocalTime():HH:mm:ss}" };
            if (sub.ToolRounds is { } r) subMeta.Add($"{r} 轮工具");

            var nodeCard = BuildAgentNodeCard(
                agentId: sub.Id,
                name: string.IsNullOrWhiteSpace(sub.Label) ? sub.Id : sub.Label,
                role: "子 Agent",
                accent: hue,
                isRunning: sub.State == SubagentRunState.Running,
                stateLabel: FormatState(sub.State),
                stateColor: stateColor,
                metaLine: string.Join(" · ", subMeta),
                contextRatio: null,
                selected: string.Equals(_selectedAgentId, sub.Id, StringComparison.Ordinal));
            nodeCard.Width = 264;
            subGrid.Children.Add(nodeCard);
        }

        _networkHost.Children.Add(subGrid);
    }

    private Border BuildAgentNodeCard(
        string agentId,
        string name,
        string role,
        Color accent,
        bool isRunning,
        string stateLabel,
        Color stateColor,
        string metaLine,
        double? contextRatio,
        bool selected)
    {
        var capturedId = agentId;
        var avatar = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(8),
            Background = DshTheme.Brush(DshTheme.WithAlpha(accent, 28)),
            BorderThickness = new Thickness(1),
            BorderBrush = DshTheme.Brush(DshTheme.WithAlpha(accent, 90)),
            Child = new LucideIcon
            {
                Kind = string.Equals(agentId, TrajectoryProjection.OrchestratorId, StringComparison.Ordinal)
                    ? LucideIconKind.Bot
                    : LucideIconKind.Cpu,
                Size = 14,
                Foreground = DshTheme.Brush(accent),
            },
        };

        var nameText = new TextBlock
        {
            Text = name,
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(nameText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var rolePill = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5),
            Background = DshTheme.Brush(DshTheme.WithAlpha(accent, 24)),
            Child = new TextBlock { Text = role, FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = DshTheme.Brush(accent) },
        };

        var dot = new Border
        {
            Width = 7,
            Height = 7,
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
            Background = DshTheme.Brush(stateColor),
        };
        var stateTxt = new TextBlock
        {
            Text = stateLabel,
            FontSize = 11.5,
            Foreground = DshTheme.Brush(isRunning ? PulseCyan : DshTheme.LabelSecondary),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var meta = new TextBlock
        {
            Text = metaLine,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        DshTheme.Bind(meta, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var infoStack = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { nameText, rolePill },
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { dot, stateTxt, new TextBlock { Text = "·", FontSize = 11.5, Foreground = DshTheme.Brush(DshTheme.LabelTertiary) }, meta },
                },
            },
        };

        if (contextRatio is { } ratio && ratio > 0)
        {
            var barTrack = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 3, 0, 0),
                ClipToBounds = true,
            };
            DshTheme.Bind(barTrack, Border.BackgroundProperty, () => DshTheme.BorderL1);
            var barFill = new Border
            {
                Height = 4,
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = Math.Max(4, ratio * 180),
                Background = DshTheme.Brush(ratio >= 0.9 ? DshTheme.Danger : ratio >= 0.7 ? DshTheme.WarningText : DshTheme.Success),
            };
            barTrack.Child = barFill;
            infoStack.Children.Add(barTrack);
        }

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(avatar, 0);
        Grid.SetColumn(infoStack, 1);
        rowGrid.Children.Add(avatar);
        rowGrid.Children.Add(infoStack);

        var btn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(10),
            Content = rowGrid,
        };
        DshPopupSurface.ApplyStretchButtonChrome(btn);
        AutomationProperties.SetAutomationId(btn, $"FleetNode_{capturedId}");
        btn.Click += (_, _) => SelectAgent(capturedId);

        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(selected ? 1.5 : 1),
            Child = btn,
        };
        if (selected)
        {
            card.BorderBrush = DshTheme.Brush(PulseViolet);
            card.Background = DshTheme.Brush(DshTheme.WithAlpha(PulseViolet, 16));
        }
        else
        {
            DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.Layer2);
            DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        }

        return card;
    }

    private void RebuildSwimlanesCard(List<FleetEventRecord> allEvents)
    {
        _swimlanesHost.Children.Clear();

        var lanes = new List<(string Id, string Name, string Role, Color Hue, bool Running)>
        {
            (TrajectoryProjection.OrchestratorId, _leadTitleText, "主控", DshTheme.Accent, _leadRunning),
        };
        for (var i = 0; i < _agents.Count; i++)
        {
            var sub = _agents[i];
            lanes.Add((sub.Id, string.IsNullOrWhiteSpace(sub.Label) ? sub.Id : sub.Label, "子 Agent",
                AgentPalette[i % AgentPalette.Length], sub.State == SubagentRunState.Running));
        }

        var visibleLanes = string.IsNullOrWhiteSpace(_laneQuery)
            ? lanes
            : lanes.Where(l => l.Name.Contains(_laneQuery, StringComparison.OrdinalIgnoreCase)
                || l.Id.Contains(_laneQuery, StringComparison.OrdinalIgnoreCase)).ToList();

        var scopedEvents = _selectedAgentId is null
            ? allEvents
            : allEvents.Where(e => string.Equals(e.FromId, _selectedAgentId, StringComparison.Ordinal)
                || string.Equals(e.ToId, _selectedAgentId, StringComparison.Ordinal)).ToList();

        _timelineSubText.Text = $"{scopedEvents.Count}/{allEvents.Count} 条记录 · {visibleLanes.Count} 条泳道";

        if (visibleLanes.Count == 0)
        {
            _swimlanesHost.Children.Add(MakeEmptyLine("没有匹配该搜索的 Agent"));
            return;
        }

        var frame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0.5),
            ClipToBounds = true,
        };
        DshTheme.Bind(frame, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        var laneStack = new StackPanel { Spacing = 0 };

        foreach (var lane in visibleLanes)
        {
            var laneEvents = scopedEvents
                .Where(e => string.Equals(e.FromId, lane.Id, StringComparison.Ordinal)
                    || string.Equals(e.ToId, lane.Id, StringComparison.Ordinal))
                .ToList();

            var capturedId = lane.Id;
            var isSelected = string.Equals(_selectedAgentId, lane.Id, StringComparison.Ordinal);

            var dot = new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(4),
                Background = DshTheme.Brush(lane.Hue),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var nameLbl = new TextBlock
            {
                Text = lane.Name,
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(nameLbl, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

            var metaLbl = new TextBlock
            {
                Text = $"{lane.Role} · {laneEvents.Count} 个事件",
                FontSize = 11.5,
                FontFamily = DshTheme.MonoFont,
            };
            DshTheme.Bind(metaLbl, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

            var labelBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5),
                CornerRadius = new CornerRadius(0),
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 6,
                            Children = { dot, nameLbl },
                        },
                        metaLbl,
                    },
                },
            };
            DshPopupSurface.ApplyStretchButtonChrome(labelBtn);
            labelBtn.Click += (_, _) => SelectAgent(capturedId);

            var labelCol = new Border
            {
                BorderThickness = new Thickness(0, 0, 0.5, 0),
                Child = labelBtn,
            };
            DshTheme.Bind(labelCol, Border.BorderBrushProperty, () => DshTheme.BorderL3);
            if (isSelected)
                labelCol.Background = DshTheme.Brush(DshTheme.WithAlpha(PulseViolet, 18));

            var pillsRow = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                ItemSpacing = 6,
                LineSpacing = 4,
                Margin = new Thickness(10, 6),
                VerticalAlignment = VerticalAlignment.Center,
            };

            if (laneEvents.Count == 0)
            {
                var idleTxt = new TextBlock { Text = lane.Running ? "运行中…" : "暂无跨 Agent 通讯", FontSize = 11 };
                DshTheme.Bind(idleTxt, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                pillsRow.Children.Add(idleTxt);
            }
            else
            {
                foreach (var ev in laneEvents)
                {
                    var capturedKey = ev.Key;
                    var evSelected = string.Equals(_selectedEventKey, ev.Key, StringComparison.Ordinal);
                    var pillColor = ev.Kind == "delegation" ? PulseViolet : PulseCyan;
                    var pillBtn = new ArcButton
                    {
                        Variant = evSelected ? ButtonVariant.Secondary : ButtonVariant.Ghost,
                        Size = ControlSize.Small,
                        Height = 22,
                        MinWidth = 0,
                        MinHeight = 0,
                        Padding = new Thickness(7, 0),
                        CornerRadius = new CornerRadius(6),
                        BorderThickness = new Thickness(1),
                        BorderBrush = DshTheme.Brush(DshTheme.WithAlpha(pillColor, (byte)(evSelected ? 180 : 90))),
                        Content = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 4,
                            Children =
                            {
                                new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(3), Background = DshTheme.Brush(pillColor), VerticalAlignment = VerticalAlignment.Center },
                                new TextBlock { Text = $"{ev.KindLabel} · {ev.Timestamp.ToLocalTime():HH:mm:ss}", FontSize = 11.5, FontFamily = DshTheme.MonoFont, VerticalAlignment = VerticalAlignment.Center },
                            },
                        },
                    };
                    ToolTip.SetTip(pillBtn, ev.Summary);
                    pillBtn.Click += (_, _) =>
                    {
                        _selectedEventKey = capturedKey;
                        RebuildAllBoards();
                    };
                    pillsRow.Children.Add(pillBtn);
                }
            }

            var laneRowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("184,*"),
                MinHeight = 42,
            };
            Grid.SetColumn(labelCol, 0);
            Grid.SetColumn(pillsRow, 1);
            laneRowGrid.Children.Add(labelCol);
            laneRowGrid.Children.Add(pillsRow);

            var laneRowBorder = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 0.5),
                Child = laneRowGrid,
            };
            DshTheme.Bind(laneRowBorder, Border.BorderBrushProperty, () => DshTheme.BorderL1);
            laneStack.Children.Add(laneRowBorder);
        }

        frame.Child = laneStack;
        _swimlanesHost.Children.Add(frame);
    }

    private void RebuildTasksCard()
    {
        _taskFiltersHost.Children.Clear();
        _tasksHost.Children.Clear();

        var agentScoped = _selectedAgentId is null || string.Equals(_selectedAgentId, TrajectoryProjection.OrchestratorId, StringComparison.Ordinal)
            ? _agents
            : _agents.Where(a => string.Equals(a.Id, _selectedAgentId, StringComparison.Ordinal)).ToArray();

        var inProgressCount = agentScoped.Count(a => a.State == SubagentRunState.Running);
        var completedCount = agentScoped.Count(a => a.State == SubagentRunState.Completed);
        var failedCount = agentScoped.Count(a => a.State is SubagentRunState.Failed or SubagentRunState.Cancelled);

        AddFilterPill(_taskFiltersHost, "all", $"全部 {agentScoped.Count}", _taskStatusFilter == "all", v => { _taskStatusFilter = v; RebuildTasksCard(); });
        AddFilterPill(_taskFiltersHost, "running", $"进行中 {inProgressCount}", _taskStatusFilter == "running", v => { _taskStatusFilter = v; RebuildTasksCard(); });
        AddFilterPill(_taskFiltersHost, "completed", $"已完成 {completedCount}", _taskStatusFilter == "completed", v => { _taskStatusFilter = v; RebuildTasksCard(); });
        AddFilterPill(_taskFiltersHost, "failed", $"失败/取消 {failedCount}", _taskStatusFilter == "failed", v => { _taskStatusFilter = v; RebuildTasksCard(); });

        var filtered = agentScoped.Where(a =>
        {
            if (_taskStatusFilter == "running" && a.State != SubagentRunState.Running) return false;
            if (_taskStatusFilter == "completed" && a.State != SubagentRunState.Completed) return false;
            if (_taskStatusFilter == "failed" && a.State is not (SubagentRunState.Failed or SubagentRunState.Cancelled)) return false;
            if (!string.IsNullOrWhiteSpace(_taskQuery))
            {
                var q = _taskQuery;
                if (!a.Label.Contains(q, StringComparison.OrdinalIgnoreCase) && !a.Id.Contains(q, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }).ToList();

        _tasksSubText.Text = $"{filtered.Count}/{_agents.Count} 个工作项";

        if (filtered.Count == 0)
        {
            _tasksHost.Children.Add(MakeEmptyLine(_agents.Count == 0
                ? "当前会话尚未创建委派工作项；当主智能体通过 subagent 工具委派任务时将实时展示在此处。"
                : "当前筛选条件下没有匹配的工作项。"));
            return;
        }

        for (var i = 0; i < filtered.Count; i++)
        {
            var agent = filtered[i];
            var capturedId = agent.Id;
            var hue = AgentPalette[i % AgentPalette.Length];
            var expanded = string.Equals(_expandedTaskId, agent.Id, StringComparison.Ordinal);

            var stateColor = agent.State switch
            {
                SubagentRunState.Running => PulseCyan,
                SubagentRunState.Completed => DshTheme.Success,
                SubagentRunState.Failed => DshTheme.Danger,
                _ => DshTheme.LabelTertiary,
            };

            var kindBadge = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1),
                Background = DshTheme.Brush(DshTheme.WithAlpha(PulseViolet, 24)),
                Child = new TextBlock { Text = "委派", FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = DshTheme.Brush(PulseViolet) },
            };

            var subjectText = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(agent.Label) ? agent.Id : agent.Label,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(subjectText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

            var statusPill = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = DshTheme.Brush(stateColor), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = FormatState(agent.State), FontSize = 11, Foreground = DshTheme.Brush(DshTheme.LabelSecondary), VerticalAlignment = VerticalAlignment.Center },
                },
            };

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (agent.State == SubagentRunState.Running)
            {
                var cancelBtn = new ArcButton
                {
                    Content = "取消",
                    Variant = ButtonVariant.Ghost,
                    Size = ControlSize.Small,
                    Height = 24,
                    MinHeight = 0,
                };
                AutomationProperties.SetAutomationId(cancelBtn, $"FleetCancelSubagent_{capturedId}");
                cancelBtn.Click += (_, _) => CancelSubagentRequested?.Invoke(capturedId);
                actions.Children.Add(cancelBtn);
            }
            else
            {
                var resultBtn = new ArcButton
                {
                    Content = "查看结果",
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    Height = 24,
                    MinHeight = 0,
                };
                AutomationProperties.SetAutomationId(resultBtn, $"FleetResultSubagent_{capturedId}");
                resultBtn.Click += (_, _) => TakeSubagentResultRequested?.Invoke(capturedId);
                actions.Children.Add(resultBtn);
            }

            var expandBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Width = 24,
                Height = 24,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                Content = new TextBlock { Text = expanded ? "▾" : "▸", FontSize = 11 },
            };
            expandBtn.Click += (_, _) =>
            {
                _expandedTaskId = expanded ? null : capturedId;
                RebuildTasksCard();
            };
            actions.Children.Add(expandBtn);

            var headerGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
                ColumnSpacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(kindBadge, 0);
            Grid.SetColumn(subjectText, 1);
            Grid.SetColumn(statusPill, 2);
            Grid.SetColumn(actions, 3);
            headerGrid.Children.Add(kindBadge);
            headerGrid.Children.Add(subjectText);
            headerGrid.Children.Add(statusPill);
            headerGrid.Children.Add(actions);

            var metaLine = new TextBlock
            {
                Text = $"ID：{agent.Id} · 开始：{agent.StartedAt.ToLocalTime():HH:mm:ss}"
                    + (agent.ToolRounds is { } r ? $" · 工具 {r} 轮" : string.Empty),
                FontSize = 11,
                FontFamily = DshTheme.MonoFont,
            };
            DshTheme.Bind(metaLine, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

            var itemBody = new StackPanel
            {
                Spacing = 5,
                Children = { headerGrid, metaLine },
            };

            if (expanded)
            {
                _outcomes.TryGetValue(agent.Id, out var outcome);
                var detailText = outcome is not null
                    ? (outcome.Text ?? outcome.Diagnostic ?? "（子智能体未返回文本）")
                    : agent.State == SubagentRunState.Running
                        ? "子智能体正在执行中…"
                        : "点击右侧「查看结果」可从引擎拉取该子智能体的完整回报。";

                var detailBox = new Border
                {
                    Margin = new Thickness(0, 4, 0, 0),
                    Padding = new Thickness(10, 8),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(0.5),
                    Child = new SelectableTextBlock
                    {
                        Text = detailText,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = 18,
                    },
                };
                DshTheme.Bind(detailBox, Border.BackgroundProperty, () => DshTheme.PageBackground);
                DshTheme.Bind(detailBox, Border.BorderBrushProperty, () => DshTheme.BorderL3);
                itemBody.Children.Add(detailBox);
            }

            var rowCard = new Border
            {
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(3, 1, 1, 1),
                Padding = new Thickness(11, 9),
                Child = itemBody,
            };
            DshTheme.Bind(rowCard, Border.BackgroundProperty, () => DshTheme.Layer2);
            rowCard.BorderBrush = DshTheme.Brush(DshTheme.WithAlpha(hue, 140));
            _tasksHost.Children.Add(rowCard);
        }
    }

    private void RebuildEventsCard(List<FleetEventRecord> allEvents)
    {
        _eventFiltersHost.Children.Clear();
        _eventsHost.Children.Clear();

        var scoped = _selectedAgentId is null
            ? allEvents
            : allEvents.Where(e => string.Equals(e.FromId, _selectedAgentId, StringComparison.Ordinal)
                || string.Equals(e.ToId, _selectedAgentId, StringComparison.Ordinal)).ToList();

        AddFilterPill(_eventFiltersHost, "all", $"全部 {scoped.Count}", _eventKindFilter == "all", v => { _eventKindFilter = v; RebuildEventsCard(allEvents); });
        AddFilterPill(_eventFiltersHost, "delegation", $"委派 {scoped.Count(e => e.Kind == "delegation")}", _eventKindFilter == "delegation", v => { _eventKindFilter = v; RebuildEventsCard(allEvents); });
        AddFilterPill(_eventFiltersHost, "settled", $"回报 {scoped.Count(e => e.Kind == "settled")}", _eventKindFilter == "settled", v => { _eventKindFilter = v; RebuildEventsCard(allEvents); });

        var visible = _eventKindFilter == "all"
            ? scoped
            : scoped.Where(e => e.Kind == _eventKindFilter).ToList();

        _eventsSubText.Text = $"{visible.Count} 条事件";

        if (visible.Count == 0)
        {
            _eventsHost.Children.Add(MakeEmptyLine("这个编队还没有跨 Agent 事件；选择上方时间线节点或委派任务后可在此查看完整记录。"));
            return;
        }

        foreach (var ev in visible)
        {
            var capturedKey = ev.Key;
            var isSelected = string.Equals(_selectedEventKey, ev.Key, StringComparison.Ordinal);
            var badgeColor = ev.Kind == "delegation" ? PulseViolet : PulseCyan;

            var kindPill = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1),
                Background = DshTheme.Brush(DshTheme.WithAlpha(badgeColor, 26)),
                Child = new TextBlock { Text = ev.KindLabel, FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = DshTheme.Brush(badgeColor) },
            };

            var routeText = new TextBlock
            {
                Text = $"{ResolveAgentDisplayName(ev.FromId)} → {ResolveAgentDisplayName(ev.ToId)}",
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(routeText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

            var timeText = new TextBlock
            {
                Text = ev.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                FontSize = 11.5,
                FontFamily = DshTheme.MonoFont,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(timeText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

            var summaryText = new TextBlock
            {
                Text = ev.Summary,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(summaryText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var stack = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                        ColumnSpacing = 8,
                        Children =
                        {
                            PlaceCol(kindPill, 0),
                            PlaceCol(routeText, 1),
                            PlaceCol(timeText, 2),
                        },
                    },
                    summaryText,
                },
            };

            if (isSelected && !string.IsNullOrWhiteSpace(ev.Detail))
            {
                var detailBox = new Border
                {
                    Margin = new Thickness(0, 4, 0, 0),
                    Padding = new Thickness(10, 8),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(0.5),
                    Child = new SelectableTextBlock
                    {
                        Text = ev.Detail,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = 18,
                    },
                };
                DshTheme.Bind(detailBox, Border.BackgroundProperty, () => DshTheme.PageBackground);
                DshTheme.Bind(detailBox, Border.BorderBrushProperty, () => DshTheme.BorderL3);
                stack.Children.Add(detailBox);
            }

            var btn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 8),
                CornerRadius = new CornerRadius(8),
                Content = stack,
            };
            DshPopupSurface.ApplyStretchButtonChrome(btn);
            btn.Click += (_, _) =>
            {
                _selectedEventKey = isSelected ? null : capturedKey;
                RebuildEventsCard(allEvents);
            };

            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Child = btn,
            };
            if (isSelected)
            {
                card.BorderBrush = DshTheme.Brush(badgeColor);
                card.Background = DshTheme.Brush(DshTheme.WithAlpha(badgeColor, 14));
            }
            else
            {
                DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.Layer2);
                DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);
            }

            _eventsHost.Children.Add(card);
        }
    }

    private string ResolveAgentDisplayName(string id)
    {
        if (string.Equals(id, TrajectoryProjection.OrchestratorId, StringComparison.Ordinal))
            return "主控";
        var sub = _agents.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal));
        return sub is not null && !string.IsNullOrWhiteSpace(sub.Label) ? sub.Label : id;
    }

    private static void AddFilterPill(StackPanel host, string value, string label, bool active, Action<string> onSelect)
    {
        var btn = new ArcButton
        {
            Variant = active ? ButtonVariant.Secondary : ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 24,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(6),
            Content = new TextBlock { Text = label, FontSize = 11, FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal },
        };
        btn.Click += (_, _) => onSelect(value);
        host.Children.Add(btn);
    }

    private static Border BuildSectionCard(
        string automationId,
        LucideIconKind iconKind,
        Color iconColor,
        string title,
        Control? subtitleControl,
        Control? trailingControl,
        Control body)
    {
        var icon = new LucideIcon { Kind = iconKind, Size = 14, Foreground = DshTheme.Brush(iconColor), VerticalAlignment = VerticalAlignment.Center };
        var titleBlock = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(titleBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var leftHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, titleBlock },
        };
        if (subtitleControl is not null)
        {
            subtitleControl.VerticalAlignment = VerticalAlignment.Center;
            leftHeader.Children.Add(subtitleControl);
        }

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 10,
            Margin = new Thickness(0, 0, 0, 10),
        };
        Grid.SetColumn(leftHeader, 0);
        headerGrid.Children.Add(leftHeader);
        if (trailingControl is not null)
        {
            Grid.SetColumn(trailingControl, 1);
            headerGrid.Children.Add(trailingControl);
        }

        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12),
            Child = new StackPanel
            {
                Spacing = 0,
                Children = { headerGrid, body },
            },
        };
        AutomationProperties.SetAutomationId(card, automationId);
        DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return card;
    }

    private static TextBox MakeCompactSearchBox(string automationId, string placeholder, Action<string> onChanged)
    {
        var box = new TextBox
        {
            PlaceholderText = placeholder,
            FontSize = 12,
            Width = 160,
            Height = 28,
            MinHeight = 28,
            Padding = new Thickness(8, 4),
            CornerRadius = new CornerRadius(6),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(box, automationId);
        box.TextChanged += (_, _) => onChanged((box.Text ?? string.Empty).Trim());
        return box;
    }

    private static Border MakeStatTile(string label, TextBlock valueBlock, string automationId)
    {
        var dt = new TextBlock { Text = label, FontSize = 11.5 };
        DshTheme.Bind(dt, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var tile = new Border
        {
            MinWidth = 64,
            Padding = new Thickness(9, 6, 9, 5),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Spacing = 1, Children = { dt, valueBlock } },
        };
        AutomationProperties.SetAutomationId(tile, automationId);
        DshTheme.Bind(tile, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(tile, Border.BorderBrushProperty, () => DshTheme.WithAlpha(PulseViolet, 38));
        return tile;
    }

    private void ResetBeaconIdle()
    {
        _beaconTimer.Stop();
        if (_beaconBars.Length == 3)
        {
            _beaconBars[0].Height = 8;
            _beaconBars[1].Height = 18;
            _beaconBars[2].Height = 12;
        }
    }

    private static Border MakeBeaconBar(double height) => new()
    {
        Width = 3,
        Height = height,
        CornerRadius = new CornerRadius(2),
        VerticalAlignment = VerticalAlignment.Center,
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(PulseCyan, 0),
                new GradientStop(PulseViolet, 1),
            },
        },
    };

    private static Control MakeEmptyLine(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 6, 2, 6),
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        return tb;
    }

    private static Control PlaceCol(Control c, int col)
    {
        Grid.SetColumn(c, col);
        return c;
    }

    private static string FormatState(SubagentRunState state) => state switch
    {
        SubagentRunState.Running => "运行中",
        SubagentRunState.Completed => "已完成",
        SubagentRunState.Failed => "失败",
        _ => "已取消",
    };

    private sealed record FleetEventRecord(
        string Key,
        string Kind,
        string KindLabel,
        string FromId,
        string ToId,
        DateTimeOffset Timestamp,
        string Summary,
        string Detail);
}

/// <summary>
/// 1:1 对齐 DSH <c>InputBar.module.css</c> (<c>.dock</c>) + <c>StatsPills.module.css</c> + <c>ContextMeter.module.css</c>
/// 的输入框底部单行居中统计栏：
/// 1) 轮次/步数/实时输出速度（<c>N 轮 M 步 · X tok/s</c>）；
/// 2) 累计 Token 与缓存命中率（<c>YK tok · 缓存命中 Z%</c>）；
/// 3) 上下文占用单色圆环与百分比（<c>◔ P%</c>）。
/// 悬停呈现微弱背景与次级文字高亮，点击弹出与 DSH <c>stat-dialog.module.css</c> / <c>ContextMeter.module.css</c>
/// 一致的实测明细卡片，绝不造假数据。
/// </summary>
public sealed class ComposerStatsBar : UserControl
{
    private readonly StackPanel _row;
    private readonly StatPillSlot _activitySlot;
    private readonly StatPillSlot _usageSlot;
    private readonly StatPillSlot _contextSlot;

    private readonly TextBlock _activityPrimary;
    private readonly TextBlock _activitySep;
    private readonly TextBlock _activitySecondary;
    private readonly TextBlock _usagePrimary;
    private readonly TextBlock _usageSep;
    private readonly TextBlock _usageSecondary;
    private readonly TextBlock _contextLabel;
    private readonly Avalonia.Controls.Shapes.Path _contextRingArc;
    private readonly Avalonia.Controls.Shapes.Path _contextRingTrack;

    private int _turns;
    private int _steps;
    private UsageReportedEvent? _usage;
    private bool _heroMode = true;
    private bool _hasActivityDetails;

    public string ActivityText { get; private set; } = string.Empty;
    public string UsageText { get; private set; } = string.Empty;
    public string ContextText => _contextLabel.Text ?? string.Empty;

    public ComposerStatsBar()
    {
        // 1. Activity pill: 轮次 · 步数 · tok/s (14px Gauge icon, 12px LabelTertiary, muted · sep)
        var gaugeIcon = new LucideIcon { Kind = LucideIconKind.Gauge, Size = 14, VerticalAlignment = VerticalAlignment.Center };
        _activityPrimary = CreatePillText(12);
        _activitySep = CreateSepText();
        _activitySecondary = CreatePillText(12);
        _activitySlot = CreateStatPill(
            "ComposerActivityPill",
            "会话轮次与输出速度",
            gaugeIcon,
            [_activityPrimary, _activitySep, _activitySecondary],
            [gaugeIcon],
            [_activityPrimary, _activitySecondary]);
        _activitySlot.Button.Click += (_, _) =>
        {
            if (_hasActivityDetails) ShowActivityDialog();
        };

        // 2. Usage pill: 累计 tok · 缓存命中 % (14px Database icon, 12px LabelTertiary, muted · sep)
        var dbIcon = new LucideIcon { Kind = LucideIconKind.Database, Size = 14, VerticalAlignment = VerticalAlignment.Center };
        _usagePrimary = CreatePillText(12);
        _usageSep = CreateSepText();
        _usageSecondary = CreatePillText(12);
        _usageSlot = CreateStatPill(
            "ComposerUsagePill",
            "累计 Token 用量与缓存命中率",
            dbIcon,
            [_usagePrimary, _usageSep, _usageSecondary],
            [dbIcon],
            [_usagePrimary, _usageSecondary]);
        _usageSlot.Button.Click += (_, _) => ShowUsageDialog();

        // 3. Context meter: 14×14 严格同心单色圆环（cx=7, cy=7, r=5.5, stroke-width=2px, track=BorderL3, fill=LabelTertiary）+ 13px %
        _contextRingTrack = new Avalonia.Controls.Shapes.Path
        {
            Data = new EllipseGeometry { Center = new Point(7.0, 7.0), RadiusX = 5.5, RadiusY = 5.5 },
            StrokeThickness = 2.0,
            Fill = Brushes.Transparent,
        };
        DshTheme.Bind(_contextRingTrack, Shape.StrokeProperty, () => DshTheme.BorderL3);

        _contextRingArc = new Avalonia.Controls.Shapes.Path
        {
            StrokeThickness = 2.0,
            StrokeLineCap = PenLineCap.Round,
            Fill = Brushes.Transparent,
        };
        DshTheme.Bind(_contextRingArc, Shape.StrokeProperty, () => DshTheme.LabelTertiary);

        var ringCanvas = new Canvas
        {
            Width = 14,
            Height = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _contextRingTrack, _contextRingArc },
        };

        _contextLabel = CreatePillText(13);
        _contextSlot = CreateStatPill(
            "ComposerContextMeter",
            "上下文窗口占用比例",
            ringCanvas,
            [_contextLabel],
            [],
            [_contextLabel],
            ringArc: _contextRingArc);
        _contextSlot.Button.Click += (_, _) => ShowContextDialog();

        _row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
            MinHeight = 22,
            Children = { _activitySlot.Button, _usageSlot.Button, _contextSlot.Button },
        };

        Content = _row;
        IsVisible = false;
    }

    /// <summary>同步 Hero / 对话态：对齐 DSH <c>InputBar.module.css</c>（对话态保留 22px 底部槽位，Hero 空态隐藏）。</summary>
    public void SetHeroMode(bool isHero)
    {
        _heroMode = isHero;
        SyncBarVisibility();
    }

    public void Update(int turns, int steps, UsageReportedEvent? usage)
    {
        _turns = Math.Max(0, turns);
        _steps = Math.Max(0, steps);
        _usage = usage;

        var effectiveTurns = Math.Max(_turns, usage?.TurnCount ?? 0);
        var effectiveSteps = Math.Max(_steps, usage?.StepCount ?? 0);

        // 1. Activity pill
        var hasActivity = effectiveTurns > 0 || effectiveSteps > 0;
        _activitySlot.Button.IsVisible = hasActivity;
        if (hasActivity)
        {
            var counts = effectiveSteps > 0
                ? $"{effectiveTurns} 轮 {effectiveSteps} 步"
                : $"{effectiveTurns} 轮";
            var speed = usage?.OutputTokensPerSecond is { } tps and > 0.05
                ? $"{FormatTokensPerSecond(tps)} tok/s"
                : null;
            _activityPrimary.Text = counts;
            _activitySep.IsVisible = speed is not null;
            _activitySecondary.IsVisible = speed is not null;
            _activitySecondary.Text = speed ?? string.Empty;
            ActivityText = speed is not null ? $"{counts} · {speed}" : counts;
            _hasActivityDetails = (usage?.TotalLlmMs ?? 0) > 0
                || (usage?.TotalToolMs ?? 0) > 0
                || (usage?.AverageTtftMs ?? usage?.LastTtftMs ?? 0) > 0
                || speed is not null;
            _activitySlot.SetInteractive(_hasActivityDetails);
            ToolTip.SetTip(_activitySlot.Button, ActivityText);
            AutomationProperties.SetName(_activitySlot.Button, ActivityText);
        }
        else
        {
            ActivityText = string.Empty;
            _hasActivityDetails = false;
        }

        // 2. Usage pill
        var totalTokens = usage is null
            ? 0
            : (usage.CumulativeInputTokens + usage.CumulativeOutputTokens) is > 0 and var cum
                ? cum
                : (usage.TotalTokens ?? ((usage.InputTokens ?? 0) + (usage.OutputTokens ?? 0)));
        var hasUsage = totalTokens > 0;
        _usageSlot.Button.IsVisible = hasUsage;
        if (hasUsage && usage is not null)
        {
            var tokLabel = $"{FormatCompactTokens(totalTokens)} tok";
            var cachePct = ComputeCacheHitPercent(usage);
            var cacheText = cachePct is not null ? $"缓存命中 {cachePct}%" : null;
            _usagePrimary.Text = tokLabel;
            _usageSep.IsVisible = cacheText is not null;
            _usageSecondary.IsVisible = cacheText is not null;
            _usageSecondary.Text = cacheText ?? string.Empty;
            UsageText = cacheText is not null ? $"{tokLabel} · {cacheText}" : tokLabel;
            _usageSlot.SetInteractive(true);
            ToolTip.SetTip(_usageSlot.Button, UsageText);
            AutomationProperties.SetName(_usageSlot.Button, UsageText);
        }
        else
        {
            UsageText = string.Empty;
        }

        // 3. Context meter
        var ratio = ComputeContextRatio(usage);
        _contextSlot.Button.IsVisible = ratio is not null;
        if (ratio is { } r)
        {
            var clamped = Math.Clamp(r, 0, 1);
            var pct = Math.Min(100, (int)Math.Round(clamped * 100));
            _contextLabel.Text = $"{pct}%";
            _contextRingArc.Data = BuildRingArcGeometry(pct / 100.0);
            _contextSlot.SetInteractive(true);
            var aria = $"上下文已用 {pct}%";
            ToolTip.SetTip(_contextSlot.Button, aria);
            AutomationProperties.SetName(_contextSlot.Button, aria);
        }
        else
        {
            _contextLabel.Text = string.Empty;
            _contextRingArc.Data = null;
        }

        SyncBarVisibility();
    }

    public void Reset()
    {
        _turns = 0;
        _steps = 0;
        _usage = null;
        _hasActivityDetails = false;
        ActivityText = string.Empty;
        UsageText = string.Empty;
        _activityPrimary.Text = string.Empty;
        _activitySecondary.Text = string.Empty;
        _usagePrimary.Text = string.Empty;
        _usageSecondary.Text = string.Empty;
        _contextLabel.Text = string.Empty;
        _contextRingArc.Data = null;
        _activitySlot.Button.IsVisible = false;
        _usageSlot.Button.IsVisible = false;
        _contextSlot.Button.IsVisible = false;
        SyncBarVisibility();
    }

    private void SyncBarVisibility()
    {
        var hasAnyPill = _activitySlot.Button.IsVisible
            || _usageSlot.Button.IsVisible
            || _contextSlot.Button.IsVisible;
        _row.MinHeight = _heroMode ? 0 : 22;
        IsVisible = !_heroMode || hasAnyPill;
    }

    /// <summary>对齐 DSH <c>formatTokensPerSecond</c>：≥10 取整，&lt;10 保留一位小数。</summary>
    public static string FormatTokensPerSecond(double tps)
    {
        var clamped = Math.Max(0, tps);
        return clamped >= 10.0
            ? Math.Round(clamped).ToString("0", CultureInfo.InvariantCulture)
            : (Math.Round(clamped * 10.0) / 10.0).ToString("0.#", CultureInfo.InvariantCulture);
    }

    public static string FormatCompactTokens(int value)
    {
        if (value < 1_000) return value.ToString(CultureInfo.InvariantCulture);
        if (value < 1_000_000)
        {
            var k = value / 1_000.0;
            return k >= 100 ? $"{Math.Round(k):0}K" : $"{k:0.#}K";
        }
        var m = value / 1_000_000.0;
        return m >= 100 ? $"{Math.Round(m):0}M" : $"{m:0.#}M";
    }

    public static string? ComputeCacheHitPercent(UsageReportedEvent usage)
    {
        var cacheRead = usage.CumulativeCacheReadTokens > 0
            ? usage.CumulativeCacheReadTokens
            : (usage.CacheReadTokens ?? 0);
        var cacheWrite = usage.CumulativeCacheWriteTokens > 0
            ? usage.CumulativeCacheWriteTokens
            : (usage.CacheWriteTokens ?? 0);
        var input = usage.CumulativeInputTokens > 0
            ? usage.CumulativeInputTokens
            : (usage.InputTokens ?? 0);
        var denom = Math.Max(input, cacheRead + cacheWrite);
        return FormatCacheHitPercent(cacheRead, denom);
    }

    /// <summary>
    /// 对齐 DSH <c>token-format.ts</c> (<c>formatCacheHitPercent</c>)：
    /// 有计费输入时始终返回百分比（含 <c>0</c>），且部分命中永不四舍五入虚报为 <c>100</c>。
    /// </summary>
    public static string? FormatCacheHitPercent(int cacheReadTokens, int promptTokens)
    {
        if (promptTokens <= 0) return null;
        var clampedRead = Math.Clamp(cacheReadTokens, 0, promptTokens);
        var missed = promptTokens - clampedRead;
        if (missed == 0) return "100";
        if (clampedRead == 0) return "0";

        var pct = clampedRead * 100.0 / promptTokens;
        var rounded = (int)Math.Round(pct, MidpointRounding.AwayFromZero);
        if (rounded < 100)
            return rounded.ToString(CultureInfo.InvariantCulture);

        // 部分命中但四舍五入到 100%：按 DSH 诚实精度展开（如 99.9 / 99.96），永不谎报 100%
        var places = 1;
        while (places < 4)
        {
            var factor = Math.Pow(10, places);
            var truncated = Math.Floor(pct * factor) / factor;
            if (truncated < 100.0)
                return truncated.ToString($"0.{new string('#', places)}", CultureInfo.InvariantCulture);
            places++;
        }
        return "99.99";
    }

    private static double? ComputeContextRatio(UsageReportedEvent? usage)
    {
        if (usage is null) return null;
        if (usage.WindowRatio is { } wr and >= 0) return wr;
        if (usage.ContextWindowTokens is > 0 and var win)
        {
            var used = usage.EstimatedContextTokens ?? usage.VerifiedInputTokens ?? usage.InputTokens;
            if (used is >= 0) return (double)used.Value / win;
        }
        return null;
    }

    private static Geometry? BuildRingArcGeometry(double ratio)
    {
        if (ratio <= 0.001) return null;
        const double cx = 7.0;
        const double cy = 7.0;
        const double r = 5.5;

        var sweepDeg = Math.Min(359.5, ratio * 360.0);
        var rad = (sweepDeg - 90.0) * Math.PI / 180.0;
        var start = new Point(cx, cy - r);
        var end = new Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));

        var fig = new PathFigure { StartPoint = start, IsClosed = false, IsFilled = false };
        fig.Segments!.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(r, r),
            IsLargeArc = sweepDeg > 180.0,
            SweepDirection = SweepDirection.Clockwise,
        });
        var geo = new PathGeometry();
        geo.Figures!.Add(fig);
        return geo;
    }

    private void ShowActivityDialog()
    {
        var effectiveTurns = Math.Max(_turns, _usage?.TurnCount ?? 0);
        var effectiveSteps = Math.Max(_steps, _usage?.StepCount ?? 0);
        var counts = effectiveSteps > 0 ? $"{effectiveTurns} 轮 {effectiveSteps} 步" : $"{effectiveTurns} 轮";
        var rows = new List<(string Label, string Value)>();
        if (_usage?.TotalLlmMs is { } llmMs and > 0)
            rows.Add(("模型用时", FormatDurationMs(llmMs)));
        if (_usage?.TotalToolMs is { } toolMs and > 0)
            rows.Add(("工具调用用时", FormatDurationMs(toolMs)));
        var ttftMs = _usage?.AverageTtftMs ?? _usage?.LastTtftMs;
        if (ttftMs is { } ttft and > 0)
            rows.Add(("首 token 平均（TTFT）", FormatDurationMs(ttft)));
        if (_usage?.OutputTokensPerSecond is { } tps and > 0.05)
            rows.Add(("输出速度（TPS）", $"{FormatTokensPerSecond(tps)} tok/s"));
        if (rows.Count == 0) return;

        ShowStatPopover(_activitySlot, LucideIconKind.Gauge, "会话统计", counts, rows);
    }

    private void ShowUsageDialog()
    {
        if (_usage is null) return;
        var input = _usage.CumulativeInputTokens > 0 ? _usage.CumulativeInputTokens : (_usage.InputTokens ?? 0);
        var output = _usage.CumulativeOutputTokens > 0 ? _usage.CumulativeOutputTokens : (_usage.OutputTokens ?? 0);
        var cacheRead = _usage.CumulativeCacheReadTokens > 0 ? _usage.CumulativeCacheReadTokens : (_usage.CacheReadTokens ?? 0);
        var cacheWrite = _usage.CumulativeCacheWriteTokens > 0 ? _usage.CumulativeCacheWriteTokens : (_usage.CacheWriteTokens ?? 0);
        var total = input + output;
        if (total == 0) total = _usage.TotalTokens ?? 0;
        if (total == 0) return;

        var uncachedInput = Math.Max(0, input - cacheRead - cacheWrite);
        var rows = new List<(string Label, string Value)>();
        if (ComputeCacheHitPercent(_usage) is { } pct)
            rows.Add(("缓存命中", $"{pct}%"));
        rows.Add(("未缓存输入", $"{uncachedInput:N0} tok"));
        rows.Add(("缓存读取", $"{cacheRead:N0} tok"));
        if (cacheWrite > 0)
            rows.Add(("缓存写入", $"{cacheWrite:N0} tok"));
        rows.Add(("输出", $"{output:N0} tok"));

        ShowStatPopover(_usageSlot, LucideIconKind.Database, "Token 用量", $"{total:N0} tok", rows);
    }

    private void ShowContextDialog()
    {
        if (_usage is null) return;
        var ratio = ComputeContextRatio(_usage);
        if (ratio is null) return;
        var clamped = Math.Clamp(ratio.Value, 0, 1);
        var pct = (int)Math.Round(clamped * 100);
        var used = _usage.EstimatedContextTokens ?? _usage.VerifiedInputTokens ?? _usage.InputTokens ?? 0;
        var window = _usage.ContextWindowTokens ?? 0;

        // 对齐 DSH ContextMeter.module.css: 264px 宽，顶行「上下文已用 P%  ~used / window」，4px 三色分段条 + 色块明细行
        var headlinePrefix = new TextBlock { Text = "上下文已用", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var headlinePct = new TextBlock { Text = $"{pct}%", FontSize = 12, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        var figures = new TextBlock
        {
            Text = window > 0 ? $"~{FormatCompactTokens(used)} / {FormatCompactTokens(window)}" : $"{pct}%",
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(headlinePrefix, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        DshTheme.Bind(headlinePct, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(figures, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var leftHead = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { headlinePrefix, headlinePct },
        };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(leftHead, 0);
        Grid.SetColumn(figures, 1);
        header.Children.Add(leftHead);
        header.Children.Add(figures);

        // 4px 分段占用条（系统提示词 / 工具定义 / 对话消息）
        var sysTok = Math.Max(0, _usage.SystemPromptTokens ?? 0);
        var toolTok = Math.Max(0, _usage.ToolDefinitionTokens ?? 0);
        var msgTok = Math.Max(0, _usage.MessageTokens ?? 0);
        var breakdownTotal = sysTok + toolTok + msgTok;
        var barWidth = 240.0;
        var barSegments = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 1,
            HorizontalAlignment = HorizontalAlignment.Left,
        };

        void AddSegment(double fracOfWindow, Func<Color> color)
        {
            if (fracOfWindow <= 0.0001) return;
            var seg = new Border
            {
                Width = Math.Max(2.0, barWidth * Math.Clamp(fracOfWindow, 0, 1)),
                Height = 4,
                CornerRadius = new CornerRadius(1),
            };
            DshTheme.Bind(seg, Border.BackgroundProperty, color);
            barSegments.Children.Add(seg);
        }

        if (breakdownTotal > 0)
        {
            AddSegment(clamped * sysTok / breakdownTotal, () => DshTheme.ChartSystem);
            AddSegment(clamped * toolTok / breakdownTotal, () => DshTheme.ChartTools);
            AddSegment(clamped * msgTok / breakdownTotal, () => DshTheme.ChartMessages);
        }
        else if (clamped > 0)
        {
            AddSegment(clamped, () => DshTheme.LabelTertiary);
        }

        var barTrack = new Border
        {
            Width = barWidth,
            Height = 4,
            CornerRadius = new CornerRadius(999),
            ClipToBounds = true,
            Margin = new Thickness(0, 10, 0, 10),
            Child = barSegments,
        };
        DshTheme.Bind(barTrack, Border.BackgroundProperty, () => DshTheme.InteractiveHover);

        var body = new StackPanel { Width = 240 };
        body.Children.Add(header);
        body.Children.Add(barTrack);

        if (_usage.SystemPromptTokens is not null || _usage.ToolDefinitionTokens is not null || _usage.MessageTokens is not null)
        {
            var rowsPanel = new StackPanel { Spacing = 4, Margin = new Thickness(0, 2, 0, 0) };
            void AddSwatchRow(string label, int tokens, Func<Color> swatchColor)
            {
                var swatch = new Border
                {
                    Width = 8,
                    Height = 8,
                    CornerRadius = new CornerRadius(2),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(swatch, Border.BackgroundProperty, swatchColor);
                var labelTb = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                var valueTb = new TextBlock
                {
                    Text = $"~{FormatCompactTokens(tokens)}",
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(labelTb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
                DshTheme.Bind(valueTb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

                var left = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { swatch, labelTb },
                };
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
                Grid.SetColumn(left, 0);
                Grid.SetColumn(valueTb, 1);
                row.Children.Add(left);
                row.Children.Add(valueTb);
                rowsPanel.Children.Add(row);
            }

            if (_usage.SystemPromptTokens is { } s) AddSwatchRow("系统提示词", s, () => DshTheme.ChartSystem);
            if (_usage.ToolDefinitionTokens is { } t) AddSwatchRow("工具定义", t, () => DshTheme.ChartTools);
            if (_usage.MessageTokens is { } m) AddSwatchRow("对话消息", m, () => DshTheme.ChartMessages);
            body.Children.Add(rowsPanel);
        }

        ShowFlyoutOnSlot(_contextSlot, body, new Thickness(12));
    }

    private static void ShowStatPopover(
        StatPillSlot slot,
        LucideIconKind iconKind,
        string title,
        string trailing,
        IReadOnlyList<(string Label, string Value)> rows)
    {
        var icon = new LucideIcon { Kind = iconKind, Size = 14, VerticalAlignment = VerticalAlignment.Center };
        var titleTb = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        var trailingTb = new TextBlock { Text = trailing, FontSize = 12, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(titleTb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(trailingTb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var titleLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, titleTb },
        };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
        Grid.SetColumn(titleLeft, 0);
        Grid.SetColumn(trailingTb, 1);
        head.Children.Add(titleLeft);
        head.Children.Add(trailingTb);

        var sep = new Border { Height = 0.5, Margin = new Thickness(0, 8, 0, 10) };
        DshTheme.Bind(sep, Border.BackgroundProperty, () => DshTheme.BorderL2);

        var body = new StackPanel { MinWidth = 268 };
        body.Children.Add(head);
        body.Children.Add(sep);

        var details = new StackPanel { Spacing = 6 };
        foreach (var (label, value) in rows)
        {
            var r = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
            var l = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var v = new TextBlock
            {
                Text = value,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(l, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            DshTheme.Bind(v, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            Grid.SetColumn(l, 0);
            Grid.SetColumn(v, 1);
            r.Children.Add(l);
            r.Children.Add(v);
            details.Children.Add(r);
        }
        body.Children.Add(details);

        ShowFlyoutOnSlot(slot, body, new Thickness(16));
    }

    private static void ShowFlyoutOnSlot(StatPillSlot slot, Control body, Thickness padding)
    {
        var flyout = DshPopupSurface.CreateFlyout(body, PlacementMode.Top, padding);
        flyout.Opened += (_, _) => slot.SetOpen(true);
        flyout.Closed += (_, _) => slot.SetOpen(false);
        flyout.ShowAt(slot.Button);
    }

    private static string FormatDurationMs(long ms)
    {
        if (ms < 1000) return $"{ms}毫秒";
        var s = ms / 1000.0;
        if (s < 60) return $"{Math.Round(s * 10) / 10:0.#}秒";
        var whole = (int)Math.Round(s);
        return $"{whole / 60}分{whole % 60}秒";
    }

    private static TextBlock CreatePillText(double fontSize)
    {
        var tb = new TextBlock
        {
            FontSize = fontSize,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        return tb;
    }

    private static TextBlock CreateSepText()
    {
        var tb = new TextBlock
        {
            Text = "·",
            FontSize = 12,
            Margin = new Thickness(6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelCaption);
        return tb;
    }

    private static StatPillSlot CreateStatPill(
        string automationId,
        string accessibleName,
        Control icon,
        Control[] labelParts,
        LucideIcon[] tintIcons,
        TextBlock[] tintLabels,
        Avalonia.Controls.Shapes.Path? ringArc = null)
    {
        var labelStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var part in labelParts)
            labelStack.Children.Add(part);

        var inner = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, labelStack },
        };

        var btn = new Avalonia.Controls.Button
        {
            Theme = DshPopupSurface.MenuItemTheme,
            Height = 22,
            MinHeight = 0,
            MinWidth = 0,
            Padding = new Thickness(8, 1),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            IsVisible = false,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            Content = inner,
        };
        AutomationProperties.SetAutomationId(btn, automationId);
        AutomationProperties.SetName(btn, accessibleName);

        var slot = new StatPillSlot(btn, tintIcons, tintLabels, ringArc);
        DshTheme.Bind(btn, slot.RefreshVisual);
        btn.PointerEntered += (_, _) => slot.SetHovered(true);
        btn.PointerExited += (_, _) => slot.SetHovered(false);
        return slot;
    }

    private sealed class StatPillSlot(
        Avalonia.Controls.Button button,
        LucideIcon[] tintIcons,
        TextBlock[] tintLabels,
        Avalonia.Controls.Shapes.Path? ringArc)
    {
        private bool _hovered;
        private bool _open;
        private bool _interactive = true;

        public Avalonia.Controls.Button Button => button;

        public void SetHovered(bool hovered)
        {
            _hovered = hovered;
            RefreshVisual();
        }

        public void SetOpen(bool open)
        {
            _open = open;
            RefreshVisual();
        }

        public void SetInteractive(bool interactive)
        {
            _interactive = interactive;
            button.Cursor = interactive
                ? new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
                : Avalonia.Input.Cursor.Default;
            RefreshVisual();
        }

        public void RefreshVisual()
        {
            var highlighted = _interactive && (_hovered || _open);
            button.Background = highlighted
                ? DshTheme.Brush(DshTheme.InteractiveHover)
                : Brushes.Transparent;
            var fg = DshTheme.Brush(highlighted ? DshTheme.LabelSecondary : DshTheme.LabelTertiary);
            foreach (var ic in tintIcons) ic.Foreground = fg;
            foreach (var tb in tintLabels) tb.Foreground = fg;
            if (ringArc is not null) ringArc.Stroke = fg;
        }
    }
}
