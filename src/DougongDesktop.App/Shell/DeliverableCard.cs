using Avalonia;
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
/// <remarks>
/// <b>不依赖 internal 的 <c>AiDiffText</c></b>（经 DLL 元数据核实其为 <c>NotPublic</c>），
/// 由宿主在回合前后采样中小型文本原文、经 <see cref="DeliverableProjection"/> 投影出逐行差异，
/// 复用 Arc <see cref="ScrollArea"/>、<see cref="CopyButton"/> 与 <see cref="ArcButton"/> 渲染，
/// 同时复用于中区会话附着交付卡与右栏「改动」tab。
/// </remarks>
public sealed class DeliverableCard : UserControl
{
    private readonly StackPanel _rowsHost = new() { Spacing = 6 };
    private readonly TextBlock _headlineText;
    private readonly ArcButton? _dismissButton;
    private readonly HashSet<string> _expandedPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>当前展示的交付物汇总模型。</summary>
    public DeliverableSummary Summary { get; private set; } = DeliverableProjection.Project(null);

    /// <summary>当前已展开行级 diff 的文件相对路径集合。</summary>
    public IReadOnlyCollection<string> ExpandedPaths => _expandedPaths;

    /// <summary>用户点击某份文件的「预览」按钮（参数为相对工作区路径）。</summary>
    public event Action<string>? OpenFileRequested;

    /// <summary>用户点击收起/关闭按钮（仅在允许关闭的附着卡片形态下触发）。</summary>
    public event Action? DismissRequested;

    public DeliverableCard(bool allowDismiss = false)
    {
        _headlineText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var leftHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TKCode.Arc.Icons.Lucide.LucideIcon
                {
                    Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.FileDiff,
                    Size = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                _headlineText,
            },
        };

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
                Content = "收起",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _dismissButton.Click += (_, _) => DismissRequested?.Invoke();
            Grid.SetColumn(_dismissButton, 1);
            headerGrid.Children.Add(_dismissButton);
        }

        Content = new Border
        {
            Margin = new Thickness(12, 4),
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(8),
            BorderBrush = DshTheme.Brush(DshTheme.BorderL3),
            BorderThickness = new Thickness(1),
            Background = DshTheme.Brush(DshTheme.Layer2),
            Child = new StackPanel
            {
                Spacing = 8,
                Children = { headerGrid, _rowsHost },
            },
        };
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

    /// <summary>切换指定文件的行级差异展开状态。</summary>
    public bool ToggleDiff(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        var expanded = _expandedPaths.Add(relativePath);
        if (!expanded) _expandedPaths.Remove(relativePath);
        RenderRows();
        return expanded;
    }

    private void RenderRows()
    {
        _rowsHost.Children.Clear();
        foreach (var file in Summary.Files)
            _rowsHost.Children.Add(BuildFileRow(file));
    }

    private Control BuildFileRow(DeliverableFileView file)
    {
        var kindColor = file.Kind switch
        {
            WorkspaceFileChangeKind.Added => DshTheme.BrandPrimary,
            WorkspaceFileChangeKind.Deleted => DshTheme.Danger,
            _ => DshTheme.Warning,
        };

        var kindBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(DshTheme.WithAlpha(kindColor, 24)),
            Child = new TextBlock
            {
                Text = file.KindLabel,
                FontSize = 11,
                FontWeight = FontWeight.Medium,
                Foreground = new SolidColorBrush(kindColor),
            },
        };

        var pathText = new TextBlock
        {
            Text = file.Path,
            FontFamily = DshTheme.MonoFont,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTip.SetTip(pathText, file.Path);

        var statText = new TextBlock
        {
            Text = file.StatSummary,
            FontFamily = DshTheme.MonoFont,
            FontSize = 11,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var capturedPath = file.Path;
        if (file.HasInlineDiff)
        {
            var isExpanded = _expandedPaths.Contains(capturedPath);
            var diffButton = new ArcButton
            {
                Content = isExpanded ? "收起差异" : "差异",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                VerticalAlignment = VerticalAlignment.Center,
            };
            diffButton.Click += (_, _) => ToggleDiff(capturedPath);
            actions.Children.Add(diffButton);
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
            stack.Children.Add(new TextBlock
            {
                Text = file.Note,
                FontSize = 11,
                Opacity = 0.68,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (file.HasInlineDiff && _expandedPaths.Contains(capturedPath))
            stack.Children.Add(BuildDiffViewer(file));

        return new Border
        {
            Padding = new Thickness(8, 6),
            CornerRadius = new CornerRadius(6),
            BorderBrush = DshTheme.Brush(DshTheme.BorderL1),
            BorderThickness = new Thickness(1),
            Background = DshTheme.Brush(DshTheme.PageBackground),
            Child = stack,
        };
    }

    private static Control BuildDiffViewer(DeliverableFileView file)
    {
        var copy = new CopyButton
        {
            Value = file.RawUnifiedDiff ?? string.Empty,
            IsIconOnly = true,
            Variant = CopyButtonVariant.Plain,
            ResetAfter = TimeSpan.FromMilliseconds(ConversationMetrics.CopyFeedbackMs),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var label = new TextBlock
        {
            Text = $"行级差异（{file.StatSummary}）",
            FontSize = 11,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(label, 0);
        header.Children.Add(label);
        Grid.SetColumn(copy, 1);
        header.Children.Add(copy);

        var linesStack = new StackPanel { Spacing = 1 };
        foreach (var line in file.DiffLines)
        {
            IBrush bg = line.Kind switch
            {
                DeliverableDiffLineKind.Added => new SolidColorBrush(Color.FromArgb(28, 46, 160, 67)),
                DeliverableDiffLineKind.Removed => new SolidColorBrush(Color.FromArgb(28, 248, 81, 73)),
                DeliverableDiffLineKind.HunkHeader => new SolidColorBrush(DshTheme.WithAlpha(DshTheme.BrandPrimary, 16)),
                _ => Brushes.Transparent,
            };

            linesStack.Children.Add(new Border
            {
                Background = bg,
                Padding = new Thickness(4, 1),
                Child = new TextBlock
                {
                    Text = line.Text,
                    FontFamily = DshTheme.MonoFont,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                },
            });
        }

        var scroll = new ScrollArea
        {
            MaxHeight = 200,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            Content = linesStack,
        };

        return new Border
        {
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(6),
            Background = DshTheme.Brush(DshTheme.Layer2),
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { header, scroll },
            },
        };
    }
}
