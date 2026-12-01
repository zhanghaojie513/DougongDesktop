using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 后台任务列表与可展开流式输出面板（P8d D5）。
/// </summary>
public sealed class BackgroundTasksBar : UserControl
{
    private sealed class JobRowHandle
    {
        public required Border Root { get; init; }
        public required Border Badge { get; init; }
        public required TextBlock BadgeText { get; init; }
        public required TextBlock CommandText { get; init; }
        public required TextBlock BytesText { get; init; }
        public required ArcButton OutputToggle { get; init; }
        public required ArcButton StopButton { get; init; }
        public required TextBlock DiagnosticText { get; init; }
        public required Border OutputPanel { get; init; }
        public required TextBlock OutputMeta { get; init; }
        public required CopyButton CopyButton { get; init; }
        public required TextBlock OutputText { get; init; }
        public BackgroundJobState LastState { get; set; }
        public int? LastExitCode { get; set; }
    }

    private readonly TextBlock _summaryText;
    private readonly ArcButton _toggleTrayButton;
    private readonly ArcButton _refreshButton;
    private readonly StackPanel _rowsHost = new() { Spacing = 0 };
    private readonly Dictionary<string, JobRowHandle> _rowHandles = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _pollTimer;

    private bool _trayExpanded;

    /// <summary>底层的后台任务与输出缓冲仓库。</summary>
    public BackgroundJobStore Store { get; } = new();

    /// <summary>任务托盘是否已展开。</summary>
    public bool IsTrayExpanded => _trayExpanded;

    /// <summary>用户点击「刷新」。</summary>
    public event Action? RefreshRequested;

    /// <summary>需要按游标拉取某任务的增量输出（参数为 jobId, cursor）。</summary>
    public event Action<string, long>? OutputPollRequested;

    /// <summary>用户点击「停止」终止某个运行中任务（参数为 jobId）。</summary>
    public event Action<string>? StopRequested;

    public BackgroundTasksBar()
    {
        IsVisible = false;

        _summaryText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _refreshButton = new ArcButton
        {
            Content = "刷新",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _refreshButton.Click += (_, _) => RefreshRequested?.Invoke();

        _toggleTrayButton = new ArcButton
        {
            Content = "展开",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _toggleTrayButton.Click += (_, _) => SetTrayExpanded(!_trayExpanded);

        var termIcon = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.Terminal,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var leftHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(termIcon, 0);
        Grid.SetColumn(_summaryText, 1);
        leftHeader.Children.Add(termIcon);
        leftHeader.Children.Add(_summaryText);

        var rightHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _refreshButton, _toggleTrayButton },
        };

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
        };
        Grid.SetColumn(leftHeader, 0);
        headerGrid.Children.Add(leftHeader);
        Grid.SetColumn(rightHeader, 1);
        headerGrid.Children.Add(rightHeader);

        _rowsHost.IsVisible = false;
        _rowsHost.Margin = new Thickness(0, 6, 0, 0);

        var frame = new Border
        {
            Margin = new Thickness(12, 4),
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 0,
                Children = { headerGrid, _rowsHost },
            },
        };
        DshTheme.Bind(frame, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(frame, Border.BackgroundProperty, () => DshTheme.Layer2);
        Content = frame;

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pollTimer.Tick += (_, _) => PollExpandedRunningJobs();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SyncPollingTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _pollTimer.Stop();
    }

    /// <summary>应用服务端发来的后台任务清单。</summary>
    public void ApplyList(IReadOnlyList<BackgroundJobInfo> jobs)
    {
        Store.ApplyList(jobs);
        Render();
        if (!_trayExpanded) return;

        foreach (var entry in Store.Entries)
        {
            if (entry.IsExpanded && entry.Info.State != BackgroundJobState.Running
                && entry.Cursor < entry.Info.NextCursor)
                OutputPollRequested?.Invoke(entry.Info.Id, entry.Cursor);
        }
    }

    /// <summary>应用单条任务的增量输出与最新状态（原地更新，不破坏滚动位置与焦点）。</summary>
    public void ApplyOutput(BackgroundJobInfo job, string outputDelta)
    {
        Store.ApplyOutput(job, outputDelta);
        Render();
    }

    /// <summary>清空全部后台任务并隐藏托盘。</summary>
    public void Clear()
    {
        _pollTimer.Stop();
        Store.Clear();
        _trayExpanded = false;
        _rowHandles.Clear();
        _rowsHost.Children.Clear();
        Render();
    }

    /// <summary>展开或收起任务列表托盘。</summary>
    public void SetTrayExpanded(bool expanded)
    {
        _trayExpanded = expanded;
        Render();
        if (_trayExpanded)
            PollExpandedRunningJobs();
    }

    /// <summary>切换某条任务的流式输出展开态；展开时立即请求一次增量输出。</summary>
    public void ToggleJobOutput(string jobId)
    {
        var expanded = Store.ToggleExpanded(jobId);
        if (expanded)
            _trayExpanded = true;

        Render();

        if (expanded && Store.Find(jobId) is { } entry)
            OutputPollRequested?.Invoke(entry.Info.Id, entry.Cursor);
    }

    private void Render()
    {
        var entries = Store.Entries;
        IsVisible = entries.Count > 0;

        if (entries.Count == 0)
        {
            _rowHandles.Clear();
            _rowsHost.Children.Clear();
            _rowsHost.IsVisible = false;
            _pollTimer.Stop();
            return;
        }

        var running = Store.RunningCount;
        var summary = running > 0
            ? $"后台任务 · {running} 个运行中 / 共 {entries.Count} 个"
            : $"后台任务 · 共 {entries.Count} 个";
        _summaryText.Text = summary;
        ToolTip.SetTip(_summaryText, summary);

        _toggleTrayButton.Content = _trayExpanded ? "收起" : "展开";
        _rowsHost.IsVisible = _trayExpanded;

        if (_trayExpanded)
        {
            var activeIds = new HashSet<string>(entries.Select(e => e.Info.Id), StringComparer.Ordinal);
            foreach (var stale in _rowHandles.Keys.Where(id => !activeIds.Contains(id)).ToArray())
            {
                if (_rowHandles.Remove(stale, out var handle))
                    _rowsHost.Children.Remove(handle.Root);
            }

            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (!_rowHandles.TryGetValue(entry.Info.Id, out var handle))
                {
                    handle = CreateJobRow(entry);
                    _rowHandles[entry.Info.Id] = handle;
                }

                UpdateJobRow(handle, entry, isFirst: i == 0);

                var currentIdx = _rowsHost.Children.IndexOf(handle.Root);
                if (currentIdx < 0)
                    _rowsHost.Children.Insert(Math.Min(i, _rowsHost.Children.Count), handle.Root);
                else if (currentIdx != i)
                {
                    _rowsHost.Children.RemoveAt(currentIdx);
                    _rowsHost.Children.Insert(Math.Min(i, _rowsHost.Children.Count), handle.Root);
                }
            }
        }

        SyncPollingTimer();
    }

    private static Color ResolveStateColor(BackgroundJobState state, int? exitCode) => state switch
    {
        BackgroundJobState.Running => DshTheme.Accent,
        BackgroundJobState.Finished when exitCode is null or 0 => DshTheme.Success,
        BackgroundJobState.Finished => DshTheme.Danger,
        _ => DshTheme.WarningText,
    };

    private JobRowHandle CreateJobRow(BackgroundJobEntry entry)
    {
        var jobId = entry.Info.Id;
        var badgeText = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeight.Medium,
        };
        var badge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeText,
        };

        var commandText = new TextBlock
        {
            FontFamily = DshTheme.MonoFont,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var bytesText = new TextBlock
        {
            FontFamily = DshTheme.MonoFont,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(bytesText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var outputToggle = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        outputToggle.Click += (_, _) => ToggleJobOutput(jobId);

        var stopButton = new ArcButton
        {
            Content = "停止",
            Variant = ButtonVariant.Danger,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        stopButton.Click += (_, _) => StopRequested?.Invoke(jobId);

        var rowActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { outputToggle, stopButton },
        };

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = 8,
        };
        Grid.SetColumn(badge, 0);
        rowGrid.Children.Add(badge);
        Grid.SetColumn(commandText, 1);
        rowGrid.Children.Add(commandText);
        Grid.SetColumn(bytesText, 2);
        rowGrid.Children.Add(bytesText);
        Grid.SetColumn(rowActions, 3);
        rowGrid.Children.Add(rowActions);

        var diagnosticText = new TextBlock
        {
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };
        DshTheme.Bind(diagnosticText, TextBlock.ForegroundProperty, () => DshTheme.WarningText);

        var copyBtn = new CopyButton
        {
            IsIconOnly = true,
            Variant = CopyButtonVariant.Plain,
            Label = "复制输出",
            CopiedLabel = "复制成功",
            FailedLabel = "复制失败",
            ResetAfter = TimeSpan.FromMilliseconds(ConversationMetrics.CopyFeedbackMs),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(copyBtn, "复制输出");
        AutomationProperties.SetName(copyBtn, "复制任务输出");

        var outputMeta = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(outputMeta, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(outputMeta, 0);
        bar.Children.Add(outputMeta);
        Grid.SetColumn(copyBtn, 1);
        bar.Children.Add(copyBtn);

        var outputText = new TextBlock
        {
            FontFamily = DshTheme.MonoFont,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
        };

        var scroll = new ScrollArea
        {
            MaxHeight = 180,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            Content = outputText,
        };

        // 展平嵌套：不再套双层卡片边框，用底色凹槽承载流式输出
        var outputPanel = new Border
        {
            IsVisible = false,
            Padding = new Thickness(8, 6),
            CornerRadius = new CornerRadius(6),
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { bar, scroll },
            },
        };
        DshTheme.Bind(outputPanel, Border.BackgroundProperty, () => DshTheme.PageBackground);

        var body = new StackPanel
        {
            Spacing = 6,
            Children = { rowGrid, diagnosticText, outputPanel },
        };

        var root = new Border
        {
            Padding = new Thickness(4, 6),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = body,
        };
        DshTheme.Bind(root, Border.BorderBrushProperty, () => DshTheme.BorderL1);

        var handle = new JobRowHandle
        {
            Root = root,
            Badge = badge,
            BadgeText = badgeText,
            CommandText = commandText,
            BytesText = bytesText,
            OutputToggle = outputToggle,
            StopButton = stopButton,
            DiagnosticText = diagnosticText,
            OutputPanel = outputPanel,
            OutputMeta = outputMeta,
            CopyButton = copyBtn,
            OutputText = outputText,
            LastState = entry.Info.State,
            LastExitCode = entry.Info.ExitCode,
        };

        DshTheme.Bind(badge, () =>
        {
            var c = ResolveStateColor(handle.LastState, handle.LastExitCode);
            badge.Background = DshTheme.Brush(DshTheme.WithAlpha(c, 24));
            badgeText.Foreground = DshTheme.Brush(c);
        });

        return handle;
    }

    private static void UpdateJobRow(JobRowHandle handle, BackgroundJobEntry entry, bool isFirst)
    {
        var info = entry.Info;
        handle.Root.BorderThickness = isFirst ? new Thickness(0) : new Thickness(0, 1, 0, 0);

        handle.LastState = info.State;
        handle.LastExitCode = info.ExitCode;
        var stateColor = ResolveStateColor(info.State, info.ExitCode);
        handle.BadgeText.Text = BackgroundJobStore.FormatState(info);
        handle.Badge.Background = DshTheme.Brush(DshTheme.WithAlpha(stateColor, 24));
        handle.BadgeText.Foreground = DshTheme.Brush(stateColor);

        handle.CommandText.Text = info.Command;
        ToolTip.SetTip(handle.CommandText, $"{info.Id}\n{info.Command}");

        handle.BytesText.Text = BackgroundJobStore.FormatBytes(info.TotalBytes);
        handle.OutputToggle.Content = entry.IsExpanded ? "收起输出" : "输出";
        handle.StopButton.IsVisible = info.State == BackgroundJobState.Running;

        var hasDiag = !string.IsNullOrWhiteSpace(info.Diagnostic);
        handle.DiagnosticText.IsVisible = hasDiag;
        handle.DiagnosticText.Text = hasDiag ? info.Diagnostic : string.Empty;

        handle.OutputPanel.IsVisible = entry.IsExpanded;
        if (entry.IsExpanded)
        {
            var output = entry.Output;
            var hasText = output.Length > 0;
            handle.OutputMeta.Text = info.OmittedBytes > 0
                ? $"流式输出（头部已省略 {BackgroundJobStore.FormatBytes(info.OmittedBytes)}）"
                : "流式输出";
            handle.CopyButton.Value = output;
            handle.CopyButton.IsEnabled = hasText;
            var display = hasText ? output : "（暂无输出，等待任务写入…）";
            if (!string.Equals(handle.OutputText.Text, display, StringComparison.Ordinal))
                handle.OutputText.Text = display;
            handle.OutputText.Foreground = DshTheme.Brush(hasText ? DshTheme.LabelPrimary : DshTheme.LabelSecondary);
        }
    }

    private void SyncPollingTimer()
    {
        var shouldPoll = _trayExpanded
            && Store.Entries.Any(e => e.IsExpanded && e.Info.State == BackgroundJobState.Running);

        if (shouldPoll)
        {
            if (!_pollTimer.IsEnabled) _pollTimer.Start();
        }
        else if (_pollTimer.IsEnabled)
        {
            _pollTimer.Stop();
        }
    }

    private void PollExpandedRunningJobs()
    {
        if (!_trayExpanded) return;
        foreach (var entry in Store.Entries)
        {
            if (entry.IsExpanded && entry.Info.State == BackgroundJobState.Running)
                OutputPollRequested?.Invoke(entry.Info.Id, entry.Cursor);
        }
    }
}
