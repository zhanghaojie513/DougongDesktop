using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using IpcToolCallStatus = DougongDesktop.Ipc.ToolCallStatus;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 消息流内的 Skill 调用卡片（P8d D7）。
/// </summary>
public sealed class SkillInvocationCard : UserControl
{
    private readonly Border? _detailPanel;
    private readonly ArcButton? _expandButton;
    private bool _expanded;

    /// <summary>展开态变化回调（供 ConversationView 在列表刷新时保留展开状态）。</summary>
    public event Action<bool>? ExpandedChanged;

    /// <summary>本卡片渲染的投影模型。</summary>
    public SkillInvocationView View { get; }

    /// <summary>详情内容是否处于展开态。</summary>
    public bool IsExpanded => _expanded;

    /// <summary>展开/收起按钮（无详情内容时为 null）。</summary>
    public ArcButton? ExpandButton => _expandButton;

    public SkillInvocationCard(SkillInvocationView view, bool initiallyExpanded = false)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));

        Color ResolveStatusColor() => view.Status switch
        {
            IpcToolCallStatus.Succeeded => DshTheme.Success,
            IpcToolCallStatus.Failed or IpcToolCallStatus.Rejected => DshTheme.Danger,
            IpcToolCallStatus.Cancelled or IpcToolCallStatus.AwaitingApproval => DshTheme.WarningText,
            IpcToolCallStatus.Running => DshTheme.Accent,
            _ => DshTheme.LabelSecondary,
        };

        var skillLabel = new TextBlock
        {
            Text = $"/{view.SkillName}",
            FontFamily = DshTheme.MonoFont,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
        };
        var skillBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = skillLabel,
        };
        DshTheme.Bind(skillBadge, () =>
        {
            skillBadge.Background = DshTheme.Brush(DshTheme.WithAlpha(DshTheme.Accent, 24));
            skillLabel.Foreground = DshTheme.Brush(DshTheme.Accent);
        });

        var statusText = new TextBlock
        {
            Text = view.StatusLabel,
            FontSize = 11,
            FontWeight = FontWeight.Medium,
        };
        var statusBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = statusText,
        };
        DshTheme.Bind(statusBadge, () =>
        {
            var sc = ResolveStatusColor();
            statusBadge.Background = DshTheme.Brush(DshTheme.WithAlpha(sc, 22));
            statusText.Foreground = DshTheme.Brush(sc);
        });

        var leftHeader = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 6,
            LineSpacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TKCode.Arc.Icons.Lucide.LucideIcon
                {
                    Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.Sparkles,
                    Size = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                skillBadge,
                statusBadge,
            },
        };

        if (!string.IsNullOrWhiteSpace(view.SourceLabel))
        {
            var srcLabel = new TextBlock
            {
                Text = view.SourceLabel,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(srcLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            leftHeader.Children.Add(srcLabel);
        }

        if (view.ExecutionElapsed is { } elapsed)
        {
            var elapsedLabel = new TextBlock
            {
                Text = elapsed.TotalSeconds >= 1
                    ? $"{elapsed.TotalSeconds:0.0}s"
                    : $"{Math.Max(1, (int)Math.Round(elapsed.TotalMilliseconds))}ms",
                FontFamily = DshTheme.MonoFont,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(elapsedLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            leftHeader.Children.Add(elapsedLabel);
        }

        var rightHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (!string.IsNullOrWhiteSpace(view.ResultDetail))
        {
            var copy = new CopyButton
            {
                Value = view.ResultDetail,
                IsIconOnly = true,
                Variant = CopyButtonVariant.Plain,
                Label = "复制内容",
                CopiedLabel = "复制成功",
                FailedLabel = "复制失败",
                ResetAfter = TimeSpan.FromMilliseconds(ConversationMetrics.CopyFeedbackMs),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(copy, "复制 Skill 内容");
            AutomationProperties.SetName(copy, $"复制 /{view.SkillName} 内容");
            rightHeader.Children.Add(copy);

            _expandButton = new ArcButton
            {
                Content = "查看内容",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _expandButton.Click += (_, _) => ToggleExpanded();
            rightHeader.Children.Add(_expandButton);
        }

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
        };
        Grid.SetColumn(leftHeader, 0);
        headerGrid.Children.Add(leftHeader);
        Grid.SetColumn(rightHeader, 1);
        headerGrid.Children.Add(rightHeader);

        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(headerGrid);

        if (!string.IsNullOrWhiteSpace(view.Description))
        {
            var desc = new TextBlock
            {
                Text = view.Description,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(desc, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            body.Children.Add(desc);
        }

        if (!string.IsNullOrWhiteSpace(view.Arguments))
        {
            var argsText = new TextBlock
            {
                Text = $"参数：{view.Arguments}",
                FontFamily = DshTheme.MonoFont,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(argsText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            body.Children.Add(argsText);
        }

        if (!string.IsNullOrWhiteSpace(view.ResultSummary))
        {
            var summary = new TextBlock
            {
                Text = view.ResultSummary,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            DshTheme.Bind(summary, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            body.Children.Add(summary);
        }

        if (!string.IsNullOrWhiteSpace(view.ResultDetail))
        {
            _detailPanel = new Border
            {
                IsVisible = initiallyExpanded,
                Margin = new Thickness(0, 4, 0, 0),
                Padding = new Thickness(8, 6),
                CornerRadius = new CornerRadius(6),
                Child = new ScrollArea
                {
                    MaxHeight = 200,
                    Orientation = ScrollAreaOrientation.Vertical,
                    OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
                    FadeLength = 0,
                    Content = new TextBlock
                    {
                        Text = view.ResultDetail,
                        FontFamily = DshTheme.MonoFont,
                        FontSize = 11,
                        TextWrapping = TextWrapping.Wrap,
                    },
                },
            };
            DshTheme.Bind(_detailPanel, Border.BackgroundProperty, () => DshTheme.PageBackground);
            body.Children.Add(_detailPanel);

            if (initiallyExpanded)
            {
                _expanded = true;
                if (_expandButton is not null) _expandButton.Content = "收起";
            }
        }

        var frame = new Border
        {
            Margin = new Thickness(
                ConversationMetrics.Gutter,
                ConversationMetrics.GapDefault,
                ConversationMetrics.Gutter,
                ConversationMetrics.GapDefault),
            Padding = new Thickness(12, 8),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            BorderThickness = new Thickness(1),
            Child = body,
        };
        DshTheme.Bind(frame, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(frame, Border.BackgroundProperty, () => DshTheme.Layer2);
        Content = frame;
    }

    /// <summary>切换详情正文展开态。</summary>
    public void ToggleExpanded()
    {
        if (_detailPanel is null || _expandButton is null) return;
        _expanded = !_expanded;
        _detailPanel.IsVisible = _expanded;
        _expandButton.Content = _expanded ? "收起" : "查看内容";
        ExpandedChanged?.Invoke(_expanded);
    }
}
