using Avalonia;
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
/// <remarks>
/// <b>挂在输入区上方的非虚拟化附着区</b>：无后台任务时 <c>IsVisible = false</c> 不占空间；
/// 有任务时先以紧凑汇总条出现，可一键展开任务清单并逐条展开等宽流式输出（含增量游标轮询、
/// 复制按钮与运行中「停止」操作）。
/// </remarks>
public sealed class BackgroundTasksBar : UserControl
{
    private readonly TextBlock _summaryText;
    private readonly ArcButton _toggleTrayButton;
    private readonly ArcButton _refreshButton;
    private readonly StackPanel _rowsHost = new() { Spacing = 6 };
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

        var leftHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TKCode.Arc.Icons.Lucide.LucideIcon
                {
                    Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.Terminal,
                    Size = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                _summaryText,
            },
        };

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

        Content = new Border
        {
            Margin = new Thickness(12, 4),
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(8),
            BorderBrush = DshTheme.Brush(DshTheme.BorderL3),
            BorderThickness = new Thickness(1),
            Background = DshTheme.Brush(DshTheme.Layer2),
            Child = new StackPanel
            {
                Spacing = 0,
                Children = { headerGrid, _rowsHost },
            },
        };

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pollTimer.Tick += (_, _) => PollExpandedRunningJobs();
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

    /// <summary>应用单条任务的增量输出与最新状态。</summary>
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
            _rowsHost.Children.Clear();
            _rowsHost.IsVisible = false;
            _pollTimer.Stop();
            return;
        }

        var running = Store.RunningCount;
        _summaryText.Text = running > 0
            ? $"后台任务 · {running} 个运行中 / 共 {entries.Count} 个"
            : $"后台任务 · 共 {entries.Count} 个";

        _toggleTrayButton.Content = _trayExpanded ? "收起" : "展开";
        _rowsHost.IsVisible = _trayExpanded;
        _rowsHost.Children.Clear();

        if (_trayExpanded)
        {
            foreach (var entry in entries)
                _rowsHost.Children.Add(BuildJobCard(entry));
        }

        SyncPollingTimer();
    }

    private Control BuildJobCard(BackgroundJobEntry entry)
    {
        var info = entry.Info;
        var stateLabel = BackgroundJobStore.FormatState(info);
        var stateColor = info.State switch
        {
            BackgroundJobState.Running => DshTheme.BrandPrimary,
            BackgroundJobState.Finished when info.ExitCode is null or 0 => DshTheme.LabelPrimary,
            _ => DshTheme.Warning,
        };

        var badge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(DshTheme.WithAlpha(stateColor, 24)),
            Child = new TextBlock
            {
                Text = stateLabel,
                FontSize = 11,
                FontWeight = FontWeight.Medium,
                Foreground = new SolidColorBrush(stateColor),
            },
        };

        var commandText = new TextBlock
        {
            Text = info.Command,
            FontFamily = DshTheme.MonoFont,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTip.SetTip(commandText, $"{info.Id}\n{info.Command}");

        var bytesText = new TextBlock
        {
            Text = BackgroundJobStore.FormatBytes(info.TotalBytes),
            FontFamily = DshTheme.MonoFont,
            FontSize = 11,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var jobId = info.Id;
        var outputToggle = new ArcButton
        {
            Content = entry.IsExpanded ? "收起输出" : "输出",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        outputToggle.Click += (_, _) => ToggleJobOutput(jobId);

        var rowActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { outputToggle },
        };

        if (info.State == BackgroundJobState.Running)
        {
            var stopButton = new ArcButton
            {
                Content = "停止",
                Variant = ButtonVariant.Danger,
                Size = ControlSize.Small,
                VerticalAlignment = VerticalAlignment.Center,
            };
            stopButton.Click += (_, _) => StopRequested?.Invoke(jobId);
            rowActions.Children.Add(stopButton);
        }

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

        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(rowGrid);

        if (!string.IsNullOrWhiteSpace(info.Diagnostic))
        {
            body.Children.Add(new TextBlock
            {
                Text = info.Diagnostic,
                FontSize = 11,
                Foreground = DshTheme.Brush(DshTheme.Warning),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (entry.IsExpanded)
            body.Children.Add(BuildOutputPanel(entry));

        return new Border
        {
            Padding = new Thickness(8, 6),
            CornerRadius = new CornerRadius(6),
            BorderBrush = DshTheme.Brush(DshTheme.BorderL1),
            BorderThickness = new Thickness(1),
            Background = DshTheme.Brush(DshTheme.PageBackground),
            Child = body,
        };
    }

    private static Control BuildOutputPanel(BackgroundJobEntry entry)
    {
        var output = entry.Output;
        var hasText = output.Length > 0;

        var copyBtn = new CopyButton
        {
            Value = output,
            IsIconOnly = true,
            Variant = CopyButtonVariant.Plain,
            ResetAfter = TimeSpan.FromMilliseconds(ConversationMetrics.CopyFeedbackMs),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = hasText,
        };

        var metaLabel = entry.Info.OmittedBytes > 0
            ? $"流式输出（头部已省略 {BackgroundJobStore.FormatBytes(entry.Info.OmittedBytes)}）"
            : "流式输出";

        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var metaText = new TextBlock
        {
            Text = metaLabel,
            FontSize = 11,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(metaText, 0);
        bar.Children.Add(metaText);
        Grid.SetColumn(copyBtn, 1);
        bar.Children.Add(copyBtn);

        var outputText = new TextBlock
        {
            Text = hasText ? output : "（暂无输出，等待任务写入…）",
            FontFamily = DshTheme.MonoFont,
            FontSize = 11,
            Opacity = hasText ? 0.9 : 0.55,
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

        return new Border
        {
            Padding = new Thickness(8, 6),
            CornerRadius = new CornerRadius(6),
            Background = DshTheme.Brush(DshTheme.Layer2),
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { bar, scroll },
            },
        };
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
