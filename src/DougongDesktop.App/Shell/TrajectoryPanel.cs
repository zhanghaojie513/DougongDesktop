using System.Globalization;
using System.Text.Json;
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
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 会话中区「轨迹」全幅视图（1:1 对齐 DSH <c>packages/client/ui-trajectory</c>）：
/// <list type="number">
/// <item>顶置工具栏（时长比例切换、轮次/调用/子调用折叠、实时搜索过滤）；</item>
/// <item>Chrome Network 风格 3 泳道时间线概览（输入 / 模型 / 工具，支持点击选中、横向拖拽框选聚焦与双击复位）；</item>
/// <item>按轮次与请求步骤分组的事件账本表格 + 右侧可关闭「事件详情」检查器抽屉（概述 / 原始内容 / 参数 / 结果 / 计时）。</item>
/// </list>
/// </summary>
public sealed class TrajectoryPanel : UserControl
{
    private const string LedgerColumns = "116,*,140,86";

    private readonly Border _durationToggleBtn;
    private readonly TextBlock _durationToggleLabel;
    private readonly LucideIcon _durationToggleIcon;
    private readonly Border _collapseTurnsBtn;
    private readonly TextBlock _collapseTurnsIcon;
    private readonly Border _collapseCallsBtn;
    private readonly TextBlock _collapseCallsIcon;
    private readonly Border _collapseSubCallsBtn;
    private readonly TextBlock _collapseSubCallsIcon;
    private readonly TextBox _searchBox;
    private readonly Border _clearSearchBtn;

    private readonly TrajectoryTimelineStrip _timelineStrip;
    private readonly Border _rangeChipBar;
    private readonly TextBlock _rangeChipLabel;

    private readonly StackPanel _tableRowsHost;
    private readonly Border _emptyHint;
    private readonly ScrollArea _tableScroll;

    private readonly Border _detailDrawer;
    private readonly TextBlock _detailRoleBadgeText;
    private readonly Border _detailRoleBadge;
    private readonly TextBlock _detailTitleText;
    private readonly StackPanel _detailTabStrip;
    private readonly ContentControl _detailTabBody;

    private IReadOnlyList<TrajectoryTurnView> _turns = [];
    private List<TimelineSpanEntry> _flatEvents = [];
    private readonly HashSet<int> _collapsedTurns = [];
    private readonly HashSet<string> _collapsedCalls = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedSubCalls = new(StringComparer.Ordinal);

    private bool _actualDuration;
    private string _searchQuery = string.Empty;
    private (double Start, double End)? _focusRange;
    private string? _selectedEventId;
    private string _activeDetailTab = "overview";
    private int _selectedTurnIndex = -1;

    public TrajectoryPanel()
    {
        // ── 1. 顶置工具栏（对齐 TrajectoryToolbar.tsx，纯 Border 胶囊避免 Arc.Button 模板裁剪） ──
        _durationToggleIcon = new LucideIcon { Kind = LucideIconKind.Clock, Size = 12, VerticalAlignment = VerticalAlignment.Center };
        _durationToggleLabel = new TextBlock { Text = "时长", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        _durationToggleBtn = MakeToolbarChip(
            "TrajectoryDurationToggle",
            "使用实际时长 / 等宽序列切换",
            () =>
            {
                _actualDuration = !_actualDuration;
                _focusRange = null;
                UpdateToolbarVisuals();
                RebuildView();
            },
            _durationToggleIcon,
            _durationToggleLabel);

        _collapseTurnsIcon = new TextBlock { Text = "⊟", FontSize = 13, FontFamily = DshTheme.MonoFont, VerticalAlignment = VerticalAlignment.Center };
        _collapseTurnsBtn = MakeToolbarChip(
            "TrajectoryCollapseTurnsButton",
            "收起 / 展开所有轮次",
            ToggleAllTurns,
            _collapseTurnsIcon,
            MakeToolbarLabel("轮次"));

        _collapseCallsIcon = new TextBlock { Text = "⊟", FontSize = 13, FontFamily = DshTheme.MonoFont, VerticalAlignment = VerticalAlignment.Center };
        _collapseCallsBtn = MakeToolbarChip(
            "TrajectoryCollapseCallsButton",
            "收起 / 展开所有调用",
            ToggleAllCalls,
            _collapseCallsIcon,
            MakeToolbarLabel("调用"));

        _collapseSubCallsIcon = new TextBlock { Text = "⊟", FontSize = 13, FontFamily = DshTheme.MonoFont, VerticalAlignment = VerticalAlignment.Center };
        _collapseSubCallsBtn = MakeToolbarChip(
            "TrajectoryCollapseSubCallsButton",
            "收起 / 展开所有子调用",
            ToggleAllSubCalls,
            _collapseSubCallsIcon,
            MakeToolbarLabel("子调用"));

        var actionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _durationToggleBtn, _collapseTurnsBtn, _collapseCallsBtn, _collapseSubCallsBtn },
        };

        var searchIcon = new LucideIcon { Kind = LucideIconKind.Search, Size = 12, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(searchIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

        _clearSearchBtn = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(4),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new LucideIcon
            {
                Kind = LucideIconKind.X,
                Size = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        _searchBox = new TextBox
        {
            PlaceholderText = "搜索轨迹",
            FontSize = 12,
            BorderThickness = default,
            Background = Brushes.Transparent,
            Padding = new Thickness(0, 2, 0, 2),
            MinHeight = 20,
            Height = 22,
            VerticalContentAlignment = VerticalAlignment.Center,
            Width = 152,
        };
        DshTheme.Bind(_searchBox, TextBox.ForegroundProperty, () => DshTheme.LabelPrimary);
        AutomationProperties.SetAutomationId(_searchBox, "TrajectorySearchInput");
        AutomationProperties.SetName(_searchBox, "搜索轨迹");
        _searchBox.TextChanged += (_, _) =>
        {
            _searchQuery = (_searchBox.Text ?? string.Empty).Trim();
            _clearSearchBtn.IsVisible = _searchQuery.Length > 0;
            RebuildView();
        };
        _clearSearchBtn.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_clearSearchBtn).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            _searchBox.Text = string.Empty;
            _searchQuery = string.Empty;
            _clearSearchBtn.IsVisible = false;
            RebuildView();
        };

        var searchShell = new Border
        {
            Height = 26,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { searchIcon, _searchBox, _clearSearchBtn },
            },
        };
        DshTheme.Bind(searchShell, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(searchShell, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        var toolbarGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(actionsRow, 0);
        Grid.SetColumn(searchShell, 1);
        toolbarGrid.Children.Add(actionsRow);
        toolbarGrid.Children.Add(searchShell);

        var toolbarBorder = new Border
        {
            Height = 36,
            Padding = new Thickness(10, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = toolbarGrid,
        };
        AutomationProperties.SetAutomationId(toolbarBorder, "TrajectoryToolbar");
        DshTheme.Bind(toolbarBorder, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(toolbarBorder, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        // ── 2. 3 泳道时间线概览（对齐 TrajectoryTimeline.tsx） ──
        _timelineStrip = new TrajectoryTimelineStrip();
        AutomationProperties.SetAutomationId(_timelineStrip, "TrajectoryTimeline");
        _timelineStrip.SpanClicked += eventId =>
        {
            _focusRange = null;
            SelectEvent(eventId);
        };
        _timelineStrip.RangeSelected += range =>
        {
            _focusRange = range;
            RebuildView();
        };

        _rangeChipLabel = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(_rangeChipLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        var clearRangeChip = MakeToolbarChip("TrajectoryClearRangeButton", "恢复全部范围", () =>
        {
            _focusRange = null;
            RebuildView();
        }, MakeToolbarLabel("清除范围"));
        _rangeChipBar = new Border
        {
            Padding = new Thickness(12, 4),
            BorderThickness = new Thickness(0, 0, 0, 1),
            IsVisible = false,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _rangeChipLabel, clearRangeChip },
            },
        };
        DshTheme.Bind(_rangeChipBar, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(_rangeChipBar, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        // ── 3. 左侧账本表格（对齐 TrajectoryTable.tsx，纯 Grid 行像素对齐） ──
        var headerRow = BuildTableHeader();

        _tableRowsHost = new StackPanel
        {
            Spacing = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var emptyText = new TextBlock
        {
            Text = "还没有运行轨迹。\n\n发送一条消息后，这里会按「输入 / 模型 / 工具」泳道与轮次账本记录每次请求、思考、工具调用与子智能体执行。",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 380,
        };
        DshTheme.Bind(emptyText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        _emptyHint = new Border
        {
            Padding = new Thickness(24, 56),
            Child = emptyText,
        };

        _tableScroll = new ScrollArea
        {
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Auto,
            FadeLength = 0,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Spacing = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Children = { _emptyHint, _tableRowsHost },
            },
        };

        var ledgerPane = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(ledgerPane, "TrajectoryTable");
        Grid.SetRow(headerRow, 0);
        Grid.SetRow(_tableScroll, 1);
        ledgerPane.Children.Add(headerRow);
        ledgerPane.Children.Add(_tableScroll);

        // ── 4. 右侧事件详情抽屉（对齐 TrajectoryTable details inspector） ──
        _detailRoleBadgeText = new TextBlock { FontSize = 11, FontWeight = FontWeight.SemiBold };
        _detailRoleBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _detailRoleBadgeText,
        };
        _detailTitleText = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(_detailTitleText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var closeDetailBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 26,
            Height = 26,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Content = new LucideIcon { Kind = LucideIconKind.X, Size = 13 },
        };
        ToolTip.SetTip(closeDetailBtn, "关闭详情");
        AutomationProperties.SetAutomationId(closeDetailBtn, "TrajectoryDetailCloseButton");
        closeDetailBtn.Click += (_, _) => CloseDetailDrawer();

        var detailHeaderGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_detailRoleBadge, 0);
        Grid.SetColumn(_detailTitleText, 1);
        Grid.SetColumn(closeDetailBtn, 2);
        detailHeaderGrid.Children.Add(_detailRoleBadge);
        detailHeaderGrid.Children.Add(_detailTitleText);
        detailHeaderGrid.Children.Add(closeDetailBtn);

        var detailHeader = new Border
        {
            Height = 38,
            Padding = new Thickness(12, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = detailHeaderGrid,
        };
        DshTheme.Bind(detailHeader, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        _detailTabStrip = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(10, 6, 10, 0),
        };
        var detailTabsWrap = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = _detailTabStrip,
        };
        DshTheme.Bind(detailTabsWrap, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        _detailTabBody = new ContentControl();
        var detailScroll = new ScrollArea
        {
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Auto,
            FadeLength = 0,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = _detailTabBody,
        };

        var detailLayout = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*"),
        };
        Grid.SetRow(detailHeader, 0);
        Grid.SetRow(detailTabsWrap, 1);
        Grid.SetRow(detailScroll, 2);
        detailLayout.Children.Add(detailHeader);
        detailLayout.Children.Add(detailTabsWrap);
        detailLayout.Children.Add(detailScroll);

        _detailDrawer = new Border
        {
            Width = 380,
            BorderThickness = new Thickness(1, 0, 0, 0),
            IsVisible = false,
            Child = detailLayout,
        };
        AutomationProperties.SetAutomationId(_detailDrawer, "TrajectoryDetailDrawer");
        DshTheme.Bind(_detailDrawer, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(_detailDrawer, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        var splitBody = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Grid.SetColumn(ledgerPane, 0);
        Grid.SetColumn(_detailDrawer, 1);
        splitBody.Children.Add(ledgerPane);
        splitBody.Children.Add(_detailDrawer);

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Grid.SetRow(toolbarBorder, 0);
        Grid.SetRow(_timelineStrip, 1);
        Grid.SetRow(_rangeChipBar, 2);
        Grid.SetRow(splitBody, 3);
        root.Children.Add(toolbarBorder);
        root.Children.Add(_timelineStrip);
        root.Children.Add(_rangeChipBar);
        root.Children.Add(splitBody);

        DshTheme.Bind(root, Panel.BackgroundProperty, () => DshTheme.PageBackground);
        Content = root;
        UpdateToolbarVisuals();
    }

    public int TurnCount => _turns.Count;
    public int EventCount => _flatEvents.Count;
    public bool IsActualDurationMode => _actualDuration;
    public bool IsDetailDrawerOpen => _detailDrawer.IsVisible;
    public string? SelectedEventId => _selectedEventId;

    public TrajectoryTurnView? SelectedTurn =>
        _selectedTurnIndex >= 0 && _selectedTurnIndex < _turns.Count
            ? _turns[_selectedTurnIndex]
            : _turns.LastOrDefault();

    public void SelectTurn(int index)
    {
        if (index < 0 || index >= _turns.Count) return;
        _selectedTurnIndex = index;
        _collapsedTurns.Remove(_turns[index].TurnNumber);
        RebuildView();
    }

    public void SetSearchQuery(string query) => _searchBox.Text = query ?? string.Empty;

    public void SetActualDurationMode(bool actualDuration)
    {
        _actualDuration = actualDuration;
        _focusRange = null;
        UpdateToolbarVisuals();
        RebuildView();
    }

    public void SelectEvent(string eventId)
    {
        _selectedEventId = eventId;
        var entry = _flatEvents.FirstOrDefault(e => string.Equals(e.Row.Id, eventId, StringComparison.Ordinal));
        if (entry is null)
        {
            CloseDetailDrawer();
            return;
        }

        _activeDetailTab = "overview";
        RenderDetailDrawer(entry);
        RebuildView();
    }

    public void CloseDetailDrawer()
    {
        _selectedEventId = null;
        _detailDrawer.IsVisible = false;
        RebuildView();
    }

    public void ApplyTurns(IReadOnlyList<TrajectoryTurnView> turns)
    {
        _turns = turns;
        if (_turns.Count == 0)
        {
            _selectedTurnIndex = -1;
            _selectedEventId = null;
            _focusRange = null;
            _flatEvents = [];
            _detailDrawer.IsVisible = false;
            RebuildView();
            return;
        }

        if (_selectedTurnIndex < 0 || _selectedTurnIndex >= _turns.Count)
            _selectedTurnIndex = _turns.Count - 1;

        RebuildFlatEvents();
        if (_selectedEventId is not null)
        {
            var found = _flatEvents.FirstOrDefault(e => string.Equals(e.Row.Id, _selectedEventId, StringComparison.Ordinal));
            if (found is not null)
                RenderDetailDrawer(found);
            else
                _detailDrawer.IsVisible = false;
        }

        RebuildView();
    }

    private void RebuildFlatEvents()
    {
        var list = new List<TimelineSpanEntry>();
        double cursorSeconds = 0;
        var globalIndex = 0;

        foreach (var turn in _turns)
        {
            var rows = turn.Events is { Count: > 0 }
                ? turn.Events
                : FallbackEventsFromSpans(turn);

            foreach (var row in rows)
            {
                var relStart = Math.Max(0, row.StartSeconds);
                var relEnd = row.EndSeconds is { } e && e >= relStart
                    ? e
                    : relStart + TrajectoryProjection.FallbackSpanSeconds;
                var absStart = cursorSeconds + relStart;
                var absEnd = Math.Max(absStart + 0.05, cursorSeconds + relEnd);

                list.Add(new TimelineSpanEntry(
                    GlobalIndex: globalIndex++,
                    Turn: turn,
                    Row: row,
                    TimelineStart: absStart,
                    TimelineEnd: absEnd));
            }

            cursorSeconds += Math.Max(0.25, turn.DurationSeconds) + 0.15;
        }

        _flatEvents = list;
    }

    private static IReadOnlyList<TrajectoryEventRow> FallbackEventsFromSpans(TrajectoryTurnView turn)
    {
        var list = new List<TrajectoryEventRow>(turn.Spans.Count);
        var step = 0;
        foreach (var s in turn.Spans)
        {
            var kind = s.Kind switch
            {
                TrajectorySpanKind.Thinking => TrajectoryEventKind.Reasoning,
                TrajectorySpanKind.Waiting => TrajectoryEventKind.Waiting,
                _ => string.Equals(s.ToolName, "subagent", StringComparison.Ordinal)
                    ? TrajectoryEventKind.Subtool
                    : TrajectoryEventKind.Tool,
            };
            if (kind == TrajectoryEventKind.Reasoning) step++;
            list.Add(new TrajectoryEventRow(
                TurnNumber: turn.TurnNumber,
                StepNumber: Math.Max(1, step),
                Kind: kind,
                Id: s.Id,
                ParentId: null,
                RoleLabel: kind switch
                {
                    TrajectoryEventKind.Reasoning => "思考",
                    TrajectoryEventKind.Waiting => "等待",
                    TrajectoryEventKind.Subtool => "子工具",
                    _ => "工具",
                },
                Title: s.Label,
                Preview: s.Label,
                FullContent: s.Detail,
                ToolName: s.ToolName,
                ArgumentsJson: null,
                ResultText: s.Detail,
                Diagnostic: s.Status == TrajectorySpanStatus.Failed ? s.Detail : null,
                ModelName: turn.Agents.FirstOrDefault()?.ModelName,
                StartedAt: turn.StartedAt.AddSeconds(s.StartSeconds),
                StartSeconds: s.StartSeconds,
                EndSeconds: s.EndSeconds,
                Status: s.Status,
                IsRunning: s.EndSeconds is null && turn.Status == TurnStatus.Running));
        }

        return list;
    }

    private void RebuildView()
    {
        var hasData = _flatEvents.Count > 0;
        _emptyHint.IsVisible = !hasData;
        _tableRowsHost.Children.Clear();

        HashSet<string>? searchMatches = null;
        if (_searchQuery.Length > 0)
        {
            searchMatches = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in _flatEvents)
            {
                if (MatchesQuery(item.Row, _searchQuery))
                    searchMatches.Add(item.Row.Id);
            }
        }

        _timelineStrip.ApplyData(
            _turns,
            _flatEvents,
            _actualDuration,
            _selectedEventId,
            searchMatches,
            _focusRange);

        if (_focusRange is { } range)
        {
            _rangeChipBar.IsVisible = true;
            _rangeChipLabel.Text = _actualDuration
                ? $"已聚焦时间范围：{FormatSeconds(range.Start)} → {FormatSeconds(range.End)}（按 Esc 或双击时间线恢复）"
                : $"已聚焦事件范围：#{(int)Math.Floor(range.Start) + 1} → #{(int)Math.Ceiling(range.End)}";
        }
        else
        {
            _rangeChipBar.IsVisible = false;
        }

        UpdateToolbarVisuals();

        if (!hasData)
            return;

        var childrenByParent = new Dictionary<string, List<TimelineSpanEntry>>(StringComparer.Ordinal);
        foreach (var entry in _flatEvents)
        {
            if (entry.Row.ParentId is { Length: > 0 } pid)
            {
                if (!childrenByParent.TryGetValue(pid, out var bucket))
                {
                    bucket = [];
                    childrenByParent[pid] = bucket;
                }
                bucket.Add(entry);
            }
        }

        var requestCounter = 0;

        foreach (var turn in _turns)
        {
            var turnEntries = _flatEvents.Where(e => e.Turn.TurnId == turn.TurnId).ToList();
            if (turnEntries.Count == 0) continue;

            var turnCollapsed = _collapsedTurns.Contains(turn.TurnNumber);
            var stepCount = turnEntries.Select(e => e.Row.StepNumber).Where(s => s > 0).Distinct().Count();
            var toolCount = turnEntries.Count(e => e.Row.Kind is TrajectoryEventKind.Tool or TrajectoryEventKind.Subtool);

            _tableRowsHost.Children.Add(BuildTurnHeaderRow(turn, turnCollapsed, stepCount, toolCount));

            if (turnCollapsed)
                continue;

            var lastStep = -1;
            foreach (var entry in turnEntries)
            {
                var row = entry.Row;
                if (IsHiddenByCollapse(row))
                    continue;

                var isMatch = searchMatches is null || searchMatches.Contains(row.Id);
                if (searchMatches is not null && !isMatch && !HasMatchingDescendant(row.Id, childrenByParent, searchMatches))
                    continue;

                if (row.StepNumber > 0 && row.StepNumber != lastStep && row.Kind is TrajectoryEventKind.Reasoning or TrajectoryEventKind.Assistant)
                {
                    lastStep = row.StepNumber;
                    requestCounter++;
                    _tableRowsHost.Children.Add(BuildRequestBoundaryRow(requestCounter, row.StepNumber, row.ModelName));
                }

                var inFocusRange = IsEntryInFocusRange(entry);
                var childCount = childrenByParent.TryGetValue(row.Id, out var kids) ? kids.Count : 0;
                var isRowCollapsed = (row.Kind is TrajectoryEventKind.Reasoning or TrajectoryEventKind.Assistant && _collapsedCalls.Contains(row.Id))
                    || (row.Kind == TrajectoryEventKind.Tool && _collapsedSubCalls.Contains(row.Id));

                _tableRowsHost.Children.Add(BuildEventRow(
                    entry,
                    childCount,
                    isRowCollapsed,
                    isSelected: string.Equals(_selectedEventId, row.Id, StringComparison.Ordinal),
                    dimmed: !inFocusRange || (searchMatches is not null && !isMatch)));
            }
        }
    }

    private bool IsHiddenByCollapse(TrajectoryEventRow row)
    {
        if (row.ParentId is not { Length: > 0 } pid)
            return false;

        if (row.Kind is TrajectoryEventKind.Tool or TrajectoryEventKind.Waiting && _collapsedCalls.Contains(pid))
            return true;

        if (row.Kind == TrajectoryEventKind.Subtool)
        {
            if (_collapsedSubCalls.Contains(pid) || _collapsedCalls.Contains(pid))
                return true;

            var parent = _flatEvents.FirstOrDefault(e => string.Equals(e.Row.Id, pid, StringComparison.Ordinal));
            if (parent?.Row.ParentId is { Length: > 0 } grandPid && _collapsedCalls.Contains(grandPid))
                return true;
        }

        return false;
    }

    private static bool HasMatchingDescendant(
        string id,
        Dictionary<string, List<TimelineSpanEntry>> childrenByParent,
        HashSet<string> matches)
    {
        if (!childrenByParent.TryGetValue(id, out var kids))
            return false;

        foreach (var kid in kids)
        {
            if (matches.Contains(kid.Row.Id) || HasMatchingDescendant(kid.Row.Id, childrenByParent, matches))
                return true;
        }

        return false;
    }

    private bool IsEntryInFocusRange(TimelineSpanEntry entry)
    {
        if (_focusRange is not { } range) return true;
        if (_actualDuration)
            return entry.TimelineEnd >= range.Start && entry.TimelineStart <= range.End;
        return entry.GlobalIndex + 1 >= range.Start && entry.GlobalIndex <= range.End;
    }

    private static bool MatchesQuery(TrajectoryEventRow row, string query) =>
        ContainsIgnoreCase(row.Title, query)
        || ContainsIgnoreCase(row.Preview, query)
        || ContainsIgnoreCase(row.RoleLabel, query)
        || ContainsIgnoreCase(row.ToolName, query)
        || ContainsIgnoreCase(row.ModelName, query)
        || ContainsIgnoreCase(row.FullContent, query)
        || ContainsIgnoreCase(row.ArgumentsJson, query)
        || ContainsIgnoreCase(row.ResultText, query)
        || ContainsIgnoreCase(row.Diagnostic, query);

    private static bool ContainsIgnoreCase(string? source, string needle) =>
        !string.IsNullOrEmpty(source) && source.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static Control BuildTableHeader()
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(LedgerColumns),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var col0 = MakeHeaderCell("事件");
        var col1 = MakeHeaderCell("内容");
        var col2 = MakeHeaderCell("模型 / 工具");
        var col3 = MakeHeaderCell("耗时", HorizontalAlignment.Right);

        Grid.SetColumn(col0, 0);
        Grid.SetColumn(col1, 1);
        Grid.SetColumn(col2, 2);
        Grid.SetColumn(col3, 3);
        grid.Children.Add(col0);
        grid.Children.Add(col1);
        grid.Children.Add(col2);
        grid.Children.Add(col3);

        var border = new Border
        {
            Height = 30,
            Padding = new Thickness(12, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = grid,
        };
        DshTheme.Bind(border, Border.BackgroundProperty, () => DshTheme.SidebarFill);
        DshTheme.Bind(border, Border.BorderBrushProperty, () => DshTheme.BorderL1);
        return border;
    }

    private static TextBlock MakeHeaderCell(string text, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            FontWeight = FontWeight.Medium,
            HorizontalAlignment = align,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        return tb;
    }

    private Control BuildTurnHeaderRow(TrajectoryTurnView turn, bool collapsed, int stepCount, int toolCount)
    {
        var capturedTurn = turn.TurnNumber;
        var chevron = new TextBlock
        {
            Text = collapsed ? "▸" : "▾",
            FontSize = 11,
            Width = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(chevron, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

        var title = new TextBlock
        {
            Text = turn.Title,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var summaryParts = new List<string>();
        if (stepCount > 0) summaryParts.Add($"{stepCount} 个步骤");
        if (toolCount > 0) summaryParts.Add($"{toolCount} 个工具调用");
        if (turn.Agents.Count > 1) summaryParts.Add($"{turn.Agents.Count - 1} 个子智能体");

        var meta = new TextBlock
        {
            Text = string.Join(" · ", summaryParts),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(meta, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

        var dur = new TextBlock
        {
            Text = turn.Status == TurnStatus.Running ? "进行中…" : FormatSeconds(turn.DurationSeconds),
            FontSize = 11.5,
            FontFamily = DshTheme.MonoFont,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        DshTheme.Bind(dur, TextBlock.ForegroundProperty, () =>
            turn.Status == TurnStatus.Running ? DshTheme.Accent : DshTheme.LabelSecondary);

        var leftGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"),
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(chevron, 0);
        Grid.SetColumn(title, 1);
        Grid.SetColumn(meta, 2);
        leftGrid.Children.Add(chevron);
        leftGrid.Children.Add(title);
        leftGrid.Children.Add(meta);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Grid.SetColumn(leftGrid, 0);
        Grid.SetColumn(dur, 1);
        grid.Children.Add(leftGrid);
        grid.Children.Add(dur);

        var row = new Border
        {
            Height = 32,
            Padding = new Thickness(12, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid,
        };
        var hovered = false;
        void RefreshBg()
        {
            row.Background = hovered
                ? DshTheme.Brush(DshTheme.WithAlpha(DshTheme.Accent, 22))
                : DshTheme.Brush(DshTheme.WithAlpha(DshTheme.Accent, 11));
        }
        DshTheme.Bind(row, RefreshBg);
        DshTheme.Bind(row, Border.BorderBrushProperty, () => DshTheme.BorderL1);
        row.PointerEntered += (_, _) => { hovered = true; RefreshBg(); };
        row.PointerExited += (_, _) => { hovered = false; RefreshBg(); };
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            if (!_collapsedTurns.Add(capturedTurn))
                _collapsedTurns.Remove(capturedTurn);
            RebuildView();
        };
        return row;
    }

    private static Control BuildRequestBoundaryRow(int requestNum, int stepNum, string? modelName)
    {
        var dot = new Border
        {
            Width = 5,
            Height = 5,
            CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(dot, Border.BackgroundProperty, () => DshTheme.LabelTertiary);

        var label = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(modelName)
                ? $"请求 #{requestNum} · 第 {stepNum} 步"
                : $"请求 #{requestNum} · 第 {stepNum} 步 · {modelName}",
            FontSize = 10.5,
            FontFamily = DshTheme.MonoFont,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(label, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

        var badge = new Border
        {
            Padding = new Thickness(6, 1),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = label,
        };
        DshTheme.Bind(badge, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(badge, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        var row = new Border
        {
            Height = 24,
            Padding = new Thickness(18, 0, 12, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { dot, badge },
            },
        };
        DshTheme.Bind(row, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(row, Border.BorderBrushProperty, () => DshTheme.BorderL1);
        return row;
    }

    private Control BuildEventRow(
        TimelineSpanEntry entry,
        int childCount,
        bool isCollapsed,
        bool isSelected,
        bool dimmed)
    {
        var row = entry.Row;
        var capturedId = row.Id;
        var indent = row.Kind switch
        {
            TrajectoryEventKind.Tool or TrajectoryEventKind.Waiting => 12.0,
            TrajectoryEventKind.Subtool => 22.0,
            _ => 0.0,
        };

        var roleColor = ResolveKindColor(row.Kind, row.Status == TrajectorySpanStatus.Failed);
        var roleIcon = new LucideIcon
        {
            Kind = row.Kind switch
            {
                TrajectoryEventKind.User => LucideIconKind.User,
                TrajectoryEventKind.Reasoning => LucideIconKind.Brain,
                TrajectoryEventKind.Assistant => LucideIconKind.Sparkles,
                TrajectoryEventKind.Waiting => LucideIconKind.Clock,
                TrajectoryEventKind.Subtool => LucideIconKind.Bot,
                _ => LucideIconKind.Wrench,
            },
            Size = 12,
            Foreground = DshTheme.Brush(roleColor),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var roleText = new TextBlock
        {
            Text = row.RoleLabel,
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            Foreground = DshTheme.Brush(roleColor),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var col0Panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            Margin = new Thickness(indent, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (childCount > 0 && row.Kind is TrajectoryEventKind.Reasoning or TrajectoryEventKind.Assistant or TrajectoryEventKind.Tool)
        {
            var chevronBtn = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(3),
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = isCollapsed ? "▸" : "▾",
                    FontSize = 10,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            chevronBtn.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(chevronBtn).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                var set = row.Kind == TrajectoryEventKind.Tool ? _collapsedSubCalls : _collapsedCalls;
                if (!set.Add(capturedId)) set.Remove(capturedId);
                RebuildView();
            };
            col0Panel.Children.Add(chevronBtn);
        }

        col0Panel.Children.Add(roleIcon);
        col0Panel.Children.Add(roleText);

        var previewText = isCollapsed && childCount > 0
            ? $"{row.Preview}  [已收起 {childCount} 项]"
            : row.Preview;
        var previewBlock = new TextBlock
        {
            Text = previewText,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(previewBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var toolOrModelBlock = new TextBlock
        {
            Text = row.ToolName ?? row.ModelName ?? "—",
            FontSize = 11,
            FontFamily = DshTheme.MonoFont,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(toolOrModelBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

        var durSeconds = row.EndSeconds is { } end ? Math.Max(0, end - row.StartSeconds) : (double?)null;
        var durText = row.IsRunning
            ? "运行中"
            : durSeconds is { } d ? FormatSeconds(d) : "—";

        var statusDot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Center,
            Background = DshTheme.Brush(
                row.Status == TrajectorySpanStatus.Failed
                    ? DshTheme.Danger
                    : row.IsRunning
                        ? DshTheme.Accent
                        : DshTheme.Success),
        };
        var durBlock = new TextBlock
        {
            Text = durText,
            FontSize = 11.5,
            FontFamily = DshTheme.MonoFont,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(durBlock, TextBlock.ForegroundProperty, () =>
            row.Status == TrajectorySpanStatus.Failed ? DshTheme.Danger : DshTheme.LabelSecondary);

        var col3 = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { durBlock, statusDot },
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(LedgerColumns),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        Grid.SetColumn(col0Panel, 0);
        Grid.SetColumn(previewBlock, 1);
        Grid.SetColumn(toolOrModelBlock, 2);
        Grid.SetColumn(col3, 3);
        grid.Children.Add(col0Panel);
        grid.Children.Add(previewBlock);
        grid.Children.Add(toolOrModelBlock);
        grid.Children.Add(col3);

        var border = new Border
        {
            Height = 32,
            Padding = new Thickness(12, 0),
            BorderThickness = new Thickness(0, 0, 0, 1),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.Hand),
            Opacity = dimmed ? 0.28 : 1.0,
            Child = grid,
        };
        AutomationProperties.SetAutomationId(border, $"TrajectoryRow_{row.Id}");

        var hovered = false;
        void RefreshRowBg()
        {
            border.Background = isSelected
                ? DshTheme.Brush(DshTheme.WithAlpha(DshTheme.Accent, 24))
                : hovered
                    ? DshTheme.Brush(DshTheme.InteractiveHover)
                    : DshTheme.Brush(DshTheme.PageBackground);
        }
        DshTheme.Bind(border, RefreshRowBg);
        DshTheme.Bind(border, Border.BorderBrushProperty, () => DshTheme.BorderL1);
        border.PointerEntered += (_, _) => { hovered = true; RefreshRowBg(); };
        border.PointerExited += (_, _) => { hovered = false; RefreshRowBg(); };
        border.PointerPressed += (_, e) =>
        {
            if (e.Handled || !e.GetCurrentPoint(border).Properties.IsLeftButtonPressed) return;
            SelectEvent(capturedId);
        };

        return border;
    }

    private void RenderDetailDrawer(TimelineSpanEntry entry)
    {
        var row = entry.Row;
        var roleColor = ResolveKindColor(row.Kind, row.Status == TrajectorySpanStatus.Failed);
        _detailRoleBadgeText.Text = row.RoleLabel;
        _detailRoleBadgeText.Foreground = DshTheme.Brush(roleColor);
        _detailRoleBadge.Background = DshTheme.Brush(DshTheme.WithAlpha(roleColor, 26));
        _detailTitleText.Text = row.Title;

        var isTool = row.Kind is TrajectoryEventKind.Tool or TrajectoryEventKind.Subtool or TrajectoryEventKind.Waiting;
        var tabs = isTool
            ? new (string Id, string Label)[]
            {
                ("overview", "概述"),
                ("payload", "参数"),
                ("result", "结果"),
                ("timing", "计时"),
            }
            : new (string Id, string Label)[]
            {
                ("overview", "概述"),
                ("raw", "原始内容"),
                ("timing", "计时"),
            };

        if (!tabs.Any(t => string.Equals(t.Id, _activeDetailTab, StringComparison.Ordinal)))
            _activeDetailTab = "overview";

        _detailTabStrip.Children.Clear();
        foreach (var (tabId, tabLabel) in tabs)
        {
            var captured = tabId;
            var active = string.Equals(_activeDetailTab, tabId, StringComparison.Ordinal);
            var lbl = new TextBlock
            {
                Text = tabLabel,
                FontSize = 12,
                FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
                Margin = new Thickness(6, 2, 6, 6),
            };
            DshTheme.Bind(lbl, TextBlock.ForegroundProperty, () =>
                active ? DshTheme.Accent : DshTheme.LabelTertiary);
            var bar = new Border
            {
                Height = 2,
                IsVisible = active,
            };
            DshTheme.Bind(bar, Border.BackgroundProperty, () => DshTheme.Accent);
            var tabBox = new Border
            {
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new StackPanel { Children = { lbl, bar } },
            };
            tabBox.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(tabBox).Properties.IsLeftButtonPressed) return;
                _activeDetailTab = captured;
                RenderDetailDrawer(entry);
            };
            _detailTabStrip.Children.Add(tabBox);
        }

        _detailTabBody.Content = _activeDetailTab switch
        {
            "payload" => BuildCodeDetailSection("参数 JSON", FormatJsonOrFallback(row.ArgumentsJson, "未捕获参数")),
            "result" => BuildCodeDetailSection("结果输出", row.ResultText ?? row.Diagnostic ?? "未捕获结果"),
            "raw" => BuildCodeDetailSection("原始内容", row.FullContent ?? row.Preview),
            "timing" => BuildTimingDetailSection(entry),
            _ => BuildOverviewDetailSection(entry),
        };

        _detailDrawer.IsVisible = true;
    }

    private Control BuildOverviewDetailSection(TimelineSpanEntry entry)
    {
        var row = entry.Row;
        var dur = row.EndSeconds is { } end ? FormatSeconds(Math.Max(0, end - row.StartSeconds)) : "进行中";
        var statusText = row.Status == TrajectorySpanStatus.Failed
            ? "失败"
            : row.IsRunning ? "运行中" : "已完成";

        var stack = new StackPanel { Spacing = 8, Margin = new Thickness(12) };
        stack.Children.Add(BuildKvRow("状态", statusText, row.Status == TrajectorySpanStatus.Failed ? DshTheme.Danger : null));
        stack.Children.Add(BuildKvRow("类型", row.RoleLabel));
        stack.Children.Add(BuildKvRow("轮次 / 步骤", $"第 {row.TurnNumber} 轮 · 第 {Math.Max(1, row.StepNumber)} 步"));
        if (!string.IsNullOrWhiteSpace(row.ModelName))
            stack.Children.Add(BuildKvRow("模型", row.ModelName));
        if (!string.IsNullOrWhiteSpace(row.ToolName))
            stack.Children.Add(BuildKvRow("工具", row.ToolName));
        stack.Children.Add(BuildKvRow("开始时间", row.StartedAt.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)));
        stack.Children.Add(BuildKvRow("耗时", dur));

        if (!string.IsNullOrWhiteSpace(row.Diagnostic))
            stack.Children.Add(BuildKvRow("错误诊断", row.Diagnostic, DshTheme.Danger));

        var previewBody = !string.IsNullOrWhiteSpace(row.FullContent)
            ? row.FullContent
            : !string.IsNullOrWhiteSpace(row.ResultText)
                ? row.ResultText
                : row.Preview;
        if (!string.IsNullOrWhiteSpace(previewBody))
            stack.Children.Add(BuildCodeDetailSection("摘要内容", previewBody, compactMargin: true));

        return stack;
    }

    private Control BuildTimingDetailSection(TimelineSpanEntry entry)
    {
        var row = entry.Row;
        var stack = new StackPanel { Spacing = 8, Margin = new Thickness(12) };
        stack.Children.Add(BuildKvRow("开始时间", row.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)));
        stack.Children.Add(BuildKvRow("Unix 时间戳", $"{row.StartedAt.ToUnixTimeMilliseconds()} ms"));
        stack.Children.Add(BuildKvRow("轮内偏移", FormatSeconds(row.StartSeconds)));
        stack.Children.Add(BuildKvRow("总时长", row.EndSeconds is { } end ? FormatSeconds(Math.Max(0, end - row.StartSeconds)) : "进行中"));
        stack.Children.Add(BuildKvRow("计时来源", row.IsRunning ? "会话时间戳（运行中）" : "会话时间戳"));
        return stack;
    }

    private Control BuildCodeDetailSection(string title, string content, bool compactMargin = false)
    {
        var copyChip = MakeToolbarChip(
            "TrajectoryCopyDetailButton",
            "复制到剪贴板",
            () =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
                    _ = Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(cb, content);
            },
            new LucideIcon { Kind = LucideIconKind.Copy, Size = 11, VerticalAlignment = VerticalAlignment.Center },
            MakeToolbarLabel("复制"));

        var titleText = new TextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(titleText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(titleText, 0);
        Grid.SetColumn(copyChip, 1);
        header.Children.Add(titleText);
        header.Children.Add(copyChip);

        var codeBlock = new SelectableTextBlock
        {
            Text = content,
            FontSize = 11.5,
            FontFamily = DshTheme.MonoFont,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17,
        };
        DshTheme.Bind(codeBlock, SelectableTextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var box = new Border
        {
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = codeBlock,
        };
        DshTheme.Bind(box, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(box, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        return new StackPanel
        {
            Spacing = 6,
            Margin = compactMargin ? new Thickness(0, 6, 0, 0) : new Thickness(12),
            Children = { header, box },
        };
    }

    private static Control BuildKvRow(string key, string value, Color? valueColor = null)
    {
        var k = new TextBlock { Text = key, FontSize = 11.5, Width = 86, VerticalAlignment = VerticalAlignment.Top };
        DshTheme.Bind(k, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        var v = new SelectableTextBlock
        {
            Text = value,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
        };
        if (valueColor is { } c)
            v.Foreground = DshTheme.Brush(c);
        else
            DshTheme.Bind(v, SelectableTextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        Grid.SetColumn(k, 0);
        Grid.SetColumn(v, 1);
        g.Children.Add(k);
        g.Children.Add(v);
        return g;
    }

    private void ToggleAllTurns()
    {
        var turnNumbers = _turns.Select(t => t.TurnNumber).ToArray();
        if (turnNumbers.Length == 0) return;

        var allCollapsed = turnNumbers.All(n => _collapsedTurns.Contains(n));
        if (allCollapsed)
            _collapsedTurns.Clear();
        else
            foreach (var n in turnNumbers) _collapsedTurns.Add(n);

        RebuildView();
    }

    private void ToggleAllCalls()
    {
        var parentIds = _flatEvents
            .Where(e => e.Row.Kind is TrajectoryEventKind.Tool or TrajectoryEventKind.Waiting && e.Row.ParentId is { Length: > 0 })
            .Select(e => e.Row.ParentId!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (parentIds.Length == 0) return;

        var allCollapsed = parentIds.All(id => _collapsedCalls.Contains(id));
        if (allCollapsed)
            _collapsedCalls.Clear();
        else
            foreach (var id in parentIds) _collapsedCalls.Add(id);

        RebuildView();
    }

    private void ToggleAllSubCalls()
    {
        var parentIds = _flatEvents
            .Where(e => e.Row.Kind == TrajectoryEventKind.Subtool && e.Row.ParentId is { Length: > 0 })
            .Select(e => e.Row.ParentId!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (parentIds.Length == 0) return;

        var allCollapsed = parentIds.All(id => _collapsedSubCalls.Contains(id));
        if (allCollapsed)
            _collapsedSubCalls.Clear();
        else
            foreach (var id in parentIds) _collapsedSubCalls.Add(id);

        RebuildView();
    }

    private void UpdateToolbarVisuals()
    {
        _durationToggleBtn.Background = _actualDuration
            ? DshTheme.Brush(DshTheme.InteractiveHover)
            : Brushes.Transparent;
        var durFg = _actualDuration ? DshTheme.LabelPrimary : DshTheme.LabelSecondary;
        _durationToggleLabel.Foreground = DshTheme.Brush(durFg);
        _durationToggleIcon.Foreground = DshTheme.Brush(durFg);

        var allTurnsCollapsed = _turns.Count > 0 && _turns.All(t => _collapsedTurns.Contains(t.TurnNumber));
        _collapseTurnsIcon.Text = allTurnsCollapsed ? "⊞" : "⊟";

        var callParents = _flatEvents
            .Where(e => e.Row.Kind is TrajectoryEventKind.Tool or TrajectoryEventKind.Waiting && e.Row.ParentId is { Length: > 0 })
            .Select(e => e.Row.ParentId!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var allCallsCollapsed = callParents.Length > 0 && callParents.All(id => _collapsedCalls.Contains(id));
        _collapseCallsIcon.Text = allCallsCollapsed ? "⊞" : "⊟";

        var subParents = _flatEvents
            .Where(e => e.Row.Kind == TrajectoryEventKind.Subtool && e.Row.ParentId is { Length: > 0 })
            .Select(e => e.Row.ParentId!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var allSubsCollapsed = subParents.Length > 0 && subParents.All(id => _collapsedSubCalls.Contains(id));
        _collapseSubCallsIcon.Text = allSubsCollapsed ? "⊞" : "⊟";
    }

    private static TextBlock MakeToolbarLabel(string text)
    {
        var tb = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        return tb;
    }

    private static Border MakeToolbarChip(string automationId, string tooltip, Action onClick, params Control[] children)
    {
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var c in children) sp.Children.Add(c);

        var chip = new Border
        {
            Height = 24,
            Padding = new Thickness(7, 0),
            CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Child = sp,
        };
        ToolTip.SetTip(chip, tooltip);
        AutomationProperties.SetAutomationId(chip, automationId);
        AutomationProperties.SetName(chip, tooltip);
        chip.PointerEntered += (_, _) => chip.Background = DshTheme.Brush(DshTheme.InteractiveHover);
        chip.PointerExited += (_, _) => chip.Background = Brushes.Transparent;
        chip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(chip).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            onClick();
        };
        return chip;
    }

    internal static Color ResolveKindColor(TrajectoryEventKind kind, bool failed)
    {
        if (failed) return DshTheme.Danger;
        return kind switch
        {
            TrajectoryEventKind.User => DshTheme.Accent,
            TrajectoryEventKind.Reasoning => Color.Parse("#8B7CF6"),
            TrajectoryEventKind.Assistant => Color.Parse("#6366F1"),
            TrajectoryEventKind.Waiting => DshTheme.LabelSecondary,
            TrajectoryEventKind.Subtool => Color.Parse("#0EA5E9"),
            _ => DshTheme.WarningText,
        };
    }

    private static string FormatJsonOrFallback(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
        }
        catch
        {
            return raw;
        }
    }

    private static string FormatSeconds(double seconds)
    {
        if (seconds < 0) seconds = 0;
        if (seconds < 1.0)
            return $"{Math.Round(seconds * 1000):0} ms";
        if (seconds < 60)
            return $"{seconds.ToString("0.00", CultureInfo.InvariantCulture)}s";

        var mins = (int)(seconds / 60);
        var rem = seconds - mins * 60;
        return $"{mins}m {rem.ToString("00.0", CultureInfo.InvariantCulture)}s";
    }

    internal sealed record TimelineSpanEntry(
        int GlobalIndex,
        TrajectoryTurnView Turn,
        TrajectoryEventRow Row,
        double TimelineStart,
        double TimelineEnd);

    private sealed class TrajectoryTimelineStrip : Border
    {
        private readonly TimelineTrackCanvas _track;

        public event Action<string>? SpanClicked;
        public event Action<(double Start, double End)?>? RangeSelected;

        public TrajectoryTimelineStrip()
        {
            Height = 54;
            BorderThickness = new Thickness(0, 0, 0, 1);
            DshTheme.Bind(this, BackgroundProperty, () => DshTheme.Layer2);
            DshTheme.Bind(this, BorderBrushProperty, () => DshTheme.BorderL1);

            var laneLabels = new Grid
            {
                Width = 46,
                RowDefinitions = new RowDefinitions("*,*,*"),
            };
            var names = new[] { "输入", "模型", "工具" };
            for (var i = 0; i < 3; i++)
            {
                var lbl = new TextBlock
                {
                    Text = names[i],
                    FontSize = 10,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0),
                };
                DshTheme.Bind(lbl, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                Grid.SetRow(lbl, i);
                laneLabels.Children.Add(lbl);
            }

            var labelsBorder = new Border
            {
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = laneLabels,
            };
            DshTheme.Bind(labelsBorder, BorderBrushProperty, () => DshTheme.BorderL1);

            _track = new TimelineTrackCanvas();
            _track.SpanClicked += id => SpanClicked?.Invoke(id);
            _track.RangeSelected += r => RangeSelected?.Invoke(r);

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("46,*"),
            };
            Grid.SetColumn(labelsBorder, 0);
            Grid.SetColumn(_track, 1);
            grid.Children.Add(labelsBorder);
            grid.Children.Add(_track);

            Child = grid;
        }

        public void ApplyData(
            IReadOnlyList<TrajectoryTurnView> turns,
            IReadOnlyList<TimelineSpanEntry> entries,
            bool actualDuration,
            string? selectedEventId,
            HashSet<string>? searchMatches,
            (double Start, double End)? focusRange)
        {
            _track.ApplyData(turns, entries, actualDuration, selectedEventId, searchMatches, focusRange);
        }
    }

    private sealed class TimelineTrackCanvas : Control
    {
        private IReadOnlyList<TimelineSpanEntry> _entries = [];
        private bool _actualDuration;
        private string? _selectedEventId;
        private HashSet<string>? _searchMatches;
        private (double Start, double End)? _focusRange;
        private readonly List<(Rect Rect, TimelineSpanEntry Entry)> _hitRects = [];

        private bool _dragging;
        private double _dragAnchorX;
        private double _dragCurrentX;
        private double? _hoverX;

        public event Action<string>? SpanClicked;
        public event Action<(double Start, double End)?>? RangeSelected;

        public TimelineTrackCanvas()
        {
            Focusable = true;
            Cursor = new Cursor(StandardCursorType.Cross);
        }

        public void ApplyData(
            IReadOnlyList<TrajectoryTurnView> turns,
            IReadOnlyList<TimelineSpanEntry> entries,
            bool actualDuration,
            string? selectedEventId,
            HashSet<string>? searchMatches,
            (double Start, double End)? focusRange)
        {
            _ = turns;
            _entries = entries;
            _actualDuration = actualDuration;
            _selectedEventId = selectedEventId;
            _searchMatches = searchMatches;
            _focusRange = focusRange;
            InvalidateVisual();
        }

        private double TotalDomain => _entries.Count == 0
            ? 1.0
            : _actualDuration
                ? Math.Max(0.25, _entries.Max(e => e.TimelineEnd))
                : Math.Max(1.0, _entries.Count);

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _entries.Count == 0)
                return;

            if (e.ClickCount >= 2)
            {
                RangeSelected?.Invoke(null);
                return;
            }

            Focus();
            var pt = e.GetPosition(this);
            _dragging = true;
            _dragAnchorX = Math.Clamp(pt.X, 0, Math.Max(1, Bounds.Width));
            _dragCurrentX = _dragAnchorX;
            e.Pointer.Capture(this);
            InvalidateVisual();
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var pt = e.GetPosition(this);
            _hoverX = Math.Clamp(pt.X, 0, Math.Max(1, Bounds.Width));

            if (_dragging)
            {
                _dragCurrentX = _hoverX.Value;
                InvalidateVisual();
                return;
            }

            var hit = HitTest(pt);
            if (hit is not null)
            {
                var r = hit.Row;
                var dur = r.EndSeconds is { } end ? FormatSeconds(Math.Max(0, end - r.StartSeconds)) : "进行中";
                ToolTip.SetTip(this, $"{r.RoleLabel} · {r.Title}\n开始于 {r.StartedAt.ToLocalTime():HH:mm:ss.fff} · 耗时 {dur}");
            }
            else
            {
                ToolTip.SetTip(this, "时间线概览；点击选中事件，横向拖动聚焦范围，双击或 Esc 复位");
            }

            InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!_dragging) return;
            _dragging = false;
            e.Pointer.Capture(null);

            var pt = e.GetPosition(this);
            if (Math.Abs(pt.X - _dragAnchorX) < 4)
            {
                var hit = HitTest(pt);
                if (hit is not null)
                    SpanClicked?.Invoke(hit.Row.Id);
                else
                    RangeSelected?.Invoke(null);
            }
            else
            {
                var w = Math.Max(1, Bounds.Width);
                var domain = TotalDomain;
                var a = Math.Min(_dragAnchorX, _dragCurrentX) / w * domain;
                var b = Math.Max(_dragAnchorX, _dragCurrentX) / w * domain;
                RangeSelected?.Invoke((a, b));
            }

            InvalidateVisual();
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            _hoverX = null;
            InvalidateVisual();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.Escape && _focusRange is not null)
            {
                RangeSelected?.Invoke(null);
                e.Handled = true;
            }
        }

        private TimelineSpanEntry? HitTest(Point pt)
        {
            for (var i = _hitRects.Count - 1; i >= 0; i--)
            {
                var (rect, entry) = _hitRects[i];
                if (rect.Inflate(2).Contains(pt))
                    return entry;
            }
            return null;
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            _hitRects.Clear();

            var w = Bounds.Width;
            var h = Bounds.Height;
            if (w <= 2 || h <= 2) return;

            context.FillRectangle(Brushes.Transparent, new Rect(0, 0, w, h));

            if (_entries.Count == 0)
            {
                var ft = new FormattedText(
                    "无计时数据",
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface(FontFamily.Default),
                    11,
                    DshTheme.Brush(DshTheme.LabelTertiary));
                context.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
                return;
            }

            var domain = TotalDomain;
            var laneHeight = h / 3.0;
            var boundaryPen = new Pen(DshTheme.Brush(DshTheme.BorderL3), 0.75);

            int? prevTurn = null;
            foreach (var entry in _entries)
            {
                if (prevTurn is not null && entry.Turn.TurnNumber != prevTurn.Value)
                {
                    var bx = (_actualDuration ? entry.TimelineStart : entry.GlobalIndex) / domain * w;
                    context.DrawLine(boundaryPen, new Point(bx, 0), new Point(bx, h));
                }
                prevTurn = entry.Turn.TurnNumber;
            }

            foreach (var entry in _entries)
            {
                var lane = entry.Row.Kind switch
                {
                    TrajectoryEventKind.User => 0,
                    TrajectoryEventKind.Reasoning or TrajectoryEventKind.Assistant => 1,
                    _ => 2,
                };

                var startVal = _actualDuration ? entry.TimelineStart : entry.GlobalIndex;
                var endVal = _actualDuration ? entry.TimelineEnd : entry.GlobalIndex + 1.0;

                var x = startVal / domain * w + 0.5;
                var sw = Math.Max(3.0, (endVal - startVal) / domain * w - 1.0);
                var y = lane * laneHeight + (laneHeight - 9.0) / 2.0;
                var rect = new Rect(x, y, sw, 9.0);
                _hitRects.Add((rect, entry));

                var baseColor = ResolveKindColor(entry.Row.Kind, entry.Row.Status == TrajectorySpanStatus.Failed);
                var isSelected = string.Equals(_selectedEventId, entry.Row.Id, StringComparison.Ordinal);
                var matchesSearch = _searchMatches is null || _searchMatches.Contains(entry.Row.Id);
                var inRange = _focusRange is null || (endVal >= _focusRange.Value.Start && startVal <= _focusRange.Value.End);

                var alpha = (byte)(!matchesSearch ? 42 : !inRange ? 55 : 230);
                var fill = new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
                context.DrawRectangle(fill, null, rect, 2, 2);

                if (isSelected)
                {
                    var ringPen = new Pen(DshTheme.Brush(DshTheme.Accent), 1.5);
                    context.DrawRectangle(null, ringPen, rect.Inflate(1.5), 3, 3);
                }
            }

            double? selLeft = null;
            double? selRight = null;
            if (_dragging && Math.Abs(_dragCurrentX - _dragAnchorX) >= 3)
            {
                selLeft = Math.Min(_dragAnchorX, _dragCurrentX);
                selRight = Math.Max(_dragAnchorX, _dragCurrentX);
            }
            else if (_focusRange is { } r)
            {
                selLeft = r.Start / domain * w;
                selRight = r.End / domain * w;
            }

            if (selLeft is { } sl && selRight is { } sr && sr > sl)
            {
                var bandBrush = DshTheme.Brush(DshTheme.WithAlpha(DshTheme.Accent, 32));
                var edgeBrush = DshTheme.Brush(DshTheme.Accent);
                context.FillRectangle(bandBrush, new Rect(sl, 0, sr - sl, h));
                context.FillRectangle(edgeBrush, new Rect(sl, 0, 2, h));
                context.FillRectangle(edgeBrush, new Rect(sr - 2, 0, 2, h));
            }
            else if (_hoverX is { } hx)
            {
                var hoverBrush = DshTheme.Brush(DshTheme.WithAlpha(DshTheme.Accent, 140));
                context.FillRectangle(hoverBrush, new Rect(hx, 0, 1.5, h));
            }
        }
    }
}
