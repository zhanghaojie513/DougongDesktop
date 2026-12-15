using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 交付物卡片（P8d D3）：展示回合产出的文件清单、增删行统计、可展开行级 diff 与直达文档预览入口。
/// </summary>
public sealed class DeliverableCard : UserControl
{
    private readonly StackPanel _rowsHost = new() { Spacing = 0 };
    private readonly TextBlock _headlineText;
    private readonly ArcButton? _dismissButton;
    private readonly HashSet<string> _expandedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (ArcButton DiffButton, Control DiffHost)> _diffHandles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>当前展示的交付物汇总模型。</summary>
    public DeliverableSummary Summary { get; private set; } = DeliverableProjection.Project(null);

    /// <summary>当前已展开行级 diff 的文件相对路径集合。</summary>
    public IReadOnlyCollection<string> ExpandedPaths => _expandedPaths;

    /// <summary>用户点击某份文件的「预览」按钮（参数为相对工作区路径）。</summary>
    public event Action<string>? OpenFileRequested;

    /// <summary>用户点击某份文件的「对比」按钮，在右栏 <c>DiffEditor</c> 中展开完整差异对比。</summary>
    public event Action<DeliverableFileView>? InspectDiffRequested;

    /// <summary>用户点击收起/关闭按钮（仅在允许关闭的附着卡片形态下触发）。</summary>
    public event Action? DismissRequested;

    public DeliverableCard(bool allowDismiss = false)
    {
        _headlineText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var diffIcon = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.FileDiff,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var leftHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(diffIcon, 0);
        Grid.SetColumn(_headlineText, 1);
        leftHeader.Children.Add(diffIcon);
        leftHeader.Children.Add(_headlineText);

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
        };
        Grid.SetColumn(leftHeader, 0);
        headerGrid.Children.Add(leftHeader);

        if (allowDismiss)
        {
            _dismissButton = new ArcButton
            {
                Content = "关闭",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(_dismissButton, "关闭本次交付物卡片");
            _dismissButton.Click += (_, _) => DismissRequested?.Invoke();
            Grid.SetColumn(_dismissButton, 1);
            headerGrid.Children.Add(_dismissButton);
        }

        var frame = new Border
        {
            Margin = new Thickness(12, 4),
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 6,
                Children = { headerGrid, _rowsHost },
            },
        };
        DshTheme.Bind(frame, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(frame, Border.BackgroundProperty, () => DshTheme.Layer2);
        Content = frame;
    }

    /// <summary>刷新交付物文件清单；空列表时隐藏。</summary>
    public void Apply(IReadOnlyList<WorkspaceFileDiff>? files)
    {
        Summary = DeliverableProjection.Project(files);
        IsVisible = Summary.TotalFiles > 0;
        _headlineText.Text = Summary.Headline;
        _expandedPaths.Clear();
        RenderRows();
    }

    /// <summary>切换指定文件的行级差异展开状态（原地切换可见性，保留焦点与其他 diff 滚动位置）。</summary>
    public bool ToggleDiff(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        var expanded = _expandedPaths.Add(relativePath);
        if (!expanded) _expandedPaths.Remove(relativePath);

        if (_diffHandles.TryGetValue(relativePath, out var handle))
        {
            handle.DiffHost.IsVisible = expanded;
            handle.DiffButton.Content = expanded ? "收起差异" : "差异";
        }
        else
        {
            RenderRows();
        }

        return expanded;
    }

    private void RenderRows()
    {
        _rowsHost.Children.Clear();
        _diffHandles.Clear();
        for (var i = 0; i < Summary.Files.Count; i++)
            _rowsHost.Children.Add(BuildFileRow(Summary.Files[i], isFirst: i == 0));
    }

    private static Color ResolveKindColor(WorkspaceFileChangeKind kind) => kind switch
    {
        WorkspaceFileChangeKind.Added => DshTheme.Success,
        WorkspaceFileChangeKind.Deleted => DshTheme.Danger,
        _ => DshTheme.WarningText,
    };

    private Control BuildFileRow(DeliverableFileView file, bool isFirst)
    {
        var kindText = new TextBlock
        {
            Text = file.KindLabel,
            FontSize = 11,
            FontWeight = FontWeight.Medium,
        };
        var kindBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = kindText,
        };
        DshTheme.Bind(kindBadge, () =>
        {
            var c = ResolveKindColor(file.Kind);
            kindBadge.Background = DshTheme.Brush(DshTheme.WithAlpha(c, 24));
            kindText.Foreground = DshTheme.Brush(c);
        });

        var pathText = new TextBlock
        {
            Text = file.Path,
            FontFamily = DshTheme.MonoFont,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var statText = new TextBlock
        {
            Text = file.StatSummary,
            FontFamily = DshTheme.MonoFont,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(statText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var capturedPath = file.Path;
        ArcButton? diffButton = null;
        Control? diffViewer = null;
        if (file.HasInlineDiff)
        {
            var isExpanded = _expandedPaths.Contains(capturedPath);
            diffButton = new ArcButton
            {
                Content = isExpanded ? "收起差异" : "差异",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                VerticalAlignment = VerticalAlignment.Center,
            };
            diffButton.Click += (_, _) => ToggleDiff(capturedPath);
            actions.Children.Add(diffButton);
        }

        if (file.HasDiffTexts)
        {
            var capturedFile = file;
            var compareButton = new ArcButton
            {
                Content = "对比",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(compareButton, "在 DiffEditor 中并排/行内对比");
            AutomationProperties.SetName(compareButton, $"对比 {file.Path}");
            compareButton.Click += (_, _) => InspectDiffRequested?.Invoke(capturedFile);
            actions.Children.Add(compareButton);
        }

        if (file.CanOpenPreview)
        {
            var openButton = new ArcButton
            {
                Content = "预览",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                VerticalAlignment = VerticalAlignment.Center,
            };
            openButton.Click += (_, _) => OpenFileRequested?.Invoke(capturedPath);
            actions.Children.Add(openButton);
        }

        var topGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = 8,
        };
        Grid.SetColumn(kindBadge, 0);
        topGrid.Children.Add(kindBadge);
        Grid.SetColumn(pathText, 1);
        topGrid.Children.Add(pathText);
        Grid.SetColumn(statText, 2);
        topGrid.Children.Add(statText);
        Grid.SetColumn(actions, 3);
        topGrid.Children.Add(actions);

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(topGrid);

        if (!string.IsNullOrWhiteSpace(file.Note))
        {
            var noteText = new TextBlock
            {
                Text = file.Note,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(noteText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            stack.Children.Add(noteText);
        }

        if (file.HasInlineDiff && diffButton is not null)
        {
            diffViewer = BuildDiffViewer(file);
            diffViewer.IsVisible = _expandedPaths.Contains(capturedPath);
            _diffHandles[capturedPath] = (diffButton, diffViewer);
            stack.Children.Add(diffViewer);
        }

        var row = new Border
        {
            Padding = new Thickness(4, 6),
            BorderThickness = isFirst ? new Thickness(0) : new Thickness(0, 1, 0, 0),
            Child = stack,
        };
        DshTheme.Bind(row, Border.BorderBrushProperty, () => DshTheme.BorderL1);
        return row;
    }

    private static Control BuildDiffViewer(DeliverableFileView file)
    {
        var copy = new CopyButton
        {
            Value = file.RawUnifiedDiff ?? string.Empty,
            IsIconOnly = true,
            Variant = CopyButtonVariant.Plain,
            Label = "复制差异",
            CopiedLabel = "复制成功",
            FailedLabel = "复制失败",
            ResetAfter = TimeSpan.FromMilliseconds(ConversationMetrics.CopyFeedbackMs),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(copy, "复制差异");
        AutomationProperties.SetName(copy, $"复制 {file.Path} 的差异");

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var label = new TextBlock
        {
            Text = $"行级差异（{file.StatSummary}）",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(label, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        Grid.SetColumn(label, 0);
        header.Children.Add(label);
        Grid.SetColumn(copy, 1);
        header.Children.Add(copy);

        var linesStack = new StackPanel { Spacing = 1 };
        foreach (var line in file.DiffLines)
        {
            var lineKind = line.Kind;
            var lineBorder = new Border
            {
                Padding = new Thickness(4, 1),
                Child = new TextBlock
                {
                    Text = line.Text,
                    FontFamily = DshTheme.MonoFont,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            if (lineKind != DeliverableDiffLineKind.Context)
            {
                DshTheme.Bind(lineBorder, Border.BackgroundProperty, () => lineKind switch
                {
                    DeliverableDiffLineKind.Added => DshTheme.DiffAddedBg,
                    DeliverableDiffLineKind.Removed => DshTheme.DiffDeletedBg,
                    DeliverableDiffLineKind.HunkHeader => DshTheme.WithAlpha(DshTheme.Accent, 18),
                    _ => Colors.Transparent,
                });
            }

            linesStack.Children.Add(lineBorder);
        }

        var scroll = new ScrollArea
        {
            MaxHeight = 200,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            Content = linesStack,
        };

        var well = new Border
        {
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(6),
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { header, scroll },
            },
        };
        DshTheme.Bind(well, Border.BackgroundProperty, () => DshTheme.PageBackground);
        return well;
    }
}
