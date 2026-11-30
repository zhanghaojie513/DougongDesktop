using Avalonia;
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
/// <remarks>
/// <b>不回退到通用 JSON ToolCall 卡片</b>：Skill 调用承载的是 `/skill-name` 规范加载与执行，
/// 专用卡片把技能名、来源徽标、加载状态、耗时与可展开正文分清，用户一眼就能看出
/// 模型实际加载了哪份 Skill。
/// </remarks>
public sealed class SkillInvocationCard : UserControl
{
    private readonly Border? _detailPanel;
    private readonly ArcButton? _expandButton;
    private bool _expanded;

    /// <summary>本卡片渲染的投影模型。</summary>
    public SkillInvocationView View { get; }

    /// <summary>详情内容是否处于展开态。</summary>
    public bool IsExpanded => _expanded;

    /// <summary>展开/收起按钮（无详情内容时为 null）。</summary>
    public ArcButton? ExpandButton => _expandButton;

    public SkillInvocationCard(SkillInvocationView view)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));

        var statusColor = view.Status switch
        {
            IpcToolCallStatus.Succeeded => DshTheme.BrandPrimary,
            IpcToolCallStatus.Failed or IpcToolCallStatus.Rejected => DshTheme.Danger,
            IpcToolCallStatus.Cancelled or IpcToolCallStatus.AwaitingApproval => DshTheme.Warning,
            _ => DshTheme.LabelSecondary,
        };

        var skillBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(DshTheme.WithAlpha(DshTheme.BrandPrimary, 24)),
            Child = new TextBlock
            {
                Text = $"/{view.SkillName}",
                FontFamily = DshTheme.MonoFont,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = DshTheme.Brush(DshTheme.BrandPrimary),
            },
        };

        var statusBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(DshTheme.WithAlpha(statusColor, 22)),
            Child = new TextBlock
            {
                Text = view.StatusLabel,
                FontSize = 11,
                FontWeight = FontWeight.Medium,
                Foreground = new SolidColorBrush(statusColor),
            },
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
            leftHeader.Children.Add(new TextBlock
            {
                Text = view.SourceLabel,
                FontSize = 11,
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        if (view.ExecutionElapsed is { } elapsed)
        {
            leftHeader.Children.Add(new TextBlock
            {
                Text = elapsed.TotalSeconds >= 1
                    ? $"{elapsed.TotalSeconds:0.0}s"
                    : $"{elapsed.TotalMilliseconds:0}ms",
                FontFamily = DshTheme.MonoFont,
                FontSize = 11,
                Opacity = 0.6,
                VerticalAlignment = VerticalAlignment.Center,
            });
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
                ResetAfter = TimeSpan.FromMilliseconds(ConversationMetrics.CopyFeedbackMs),
                VerticalAlignment = VerticalAlignment.Center,
            };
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
            body.Children.Add(new TextBlock
            {
                Text = view.Description,
                FontSize = 12,
                Opacity = 0.8,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (!string.IsNullOrWhiteSpace(view.Arguments))
        {
            body.Children.Add(new TextBlock
            {
                Text = $"参数：{view.Arguments}",
                FontFamily = DshTheme.MonoFont,
                FontSize = 11,
                Opacity = 0.72,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (!string.IsNullOrWhiteSpace(view.ResultSummary))
        {
            body.Children.Add(new TextBlock
            {
                Text = view.ResultSummary,
                FontSize = 11,
                Opacity = 0.7,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        if (!string.IsNullOrWhiteSpace(view.ResultDetail))
        {
            _detailPanel = new Border
            {
                IsVisible = false,
                Margin = new Thickness(0, 4, 0, 0),
                Padding = new Thickness(8, 6),
                CornerRadius = new CornerRadius(6),
                Background = DshTheme.Brush(DshTheme.PageBackground),
                BorderBrush = DshTheme.Brush(DshTheme.BorderL1),
                BorderThickness = new Thickness(1),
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
            body.Children.Add(_detailPanel);
        }

        Content = new Border
        {
            Margin = new Thickness(
                ConversationMetrics.Gutter,
                ConversationMetrics.GapDefault,
                ConversationMetrics.Gutter,
                ConversationMetrics.GapDefault),
            Padding = new Thickness(12, 8),
            CornerRadius = new CornerRadius(8),
            BorderBrush = DshTheme.Brush(DshTheme.BorderL3),
            BorderThickness = new Thickness(1),
            Background = DshTheme.Brush(DshTheme.Layer2),
            Child = body,
        };
    }

    /// <summary>切换详情正文展开态。</summary>
    public void ToggleExpanded()
    {
        if (_detailPanel is null || _expandButton is null) return;
        _expanded = !_expanded;
        _detailPanel.IsVisible = _expanded;
        _expandButton.Content = _expanded ? "收起" : "查看内容";
    }
}
