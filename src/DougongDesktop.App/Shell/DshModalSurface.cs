using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 统一 DSH 居中模态弹窗外壳：规范遮罩层次、14px 圆角、双层投影、右上角关闭钮、Esc/遮罩关闭、焦点陷阱与平滑出入场动效。
/// </summary>
public static class DshModalSurface
{
    public sealed record BuiltModal(
        Grid Root,
        Border Backdrop,
        Border Card,
        TextBlock TitleBlock,
        Action PlayEntrance,
        Action<Action> PlayExit);

    public static BuiltModal Create(
        string title,
        Control body,
        Control? footer = null,
        double width = 440,
        Action? onDismiss = null,
        string? cardAutomationId = null,
        bool dismissOnBackdropClick = true,
        string closeLabel = "关闭",
        string closeTooltip = "关闭（Esc）")
    {
        var dismissing = false;
        Border backdrop = null!;
        Border card = null!;
        TranslateTransform slide = null!;
        ScaleTransform scale = null!;
        Grid root = null!;
        ArcButton? closeBtn = null;

        void PlayExit(Action onComplete)
        {
            if (dismissing) return;
            dismissing = true;
            root.IsHitTestVisible = false;
            DshMotion.PlayModalExit(backdrop, card, slide, scale, onComplete);
        }

        void TriggerDismiss()
        {
            if (onDismiss is null) return;
            PlayExit(onDismiss);
        }

        backdrop = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        DshTheme.Bind(backdrop, Border.BackgroundProperty, () => DshTheme.OverlayScrim);
        if (dismissOnBackdropClick && onDismiss is not null)
        {
            backdrop.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(backdrop).Properties.IsLeftButtonPressed)
                {
                    e.Handled = true;
                    TriggerDismiss();
                }
            };
        }

        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        DshTheme.Bind(titleBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(titleBlock, 0);
        headerGrid.Children.Add(titleBlock);

        if (onDismiss is not null)
        {
            closeBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Width = 26,
                Height = 26,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = new LucideIcon { Kind = LucideIconKind.X, Size = 14 },
            };
            ToolTip.SetTip(closeBtn, closeTooltip);
            AutomationProperties.SetName(closeBtn, closeLabel);
            closeBtn.Click += (_, e) =>
            {
                e.Handled = true;
                TriggerDismiss();
            };
            Grid.SetColumn(closeBtn, 1);
            headerGrid.Children.Add(closeBtn);
        }

        var contentStack = new StackPanel { Spacing = 14 };
        contentStack.Children.Add(headerGrid);
        contentStack.Children.Add(body);
        if (footer is not null)
            contentStack.Children.Add(footer);

        card = new Border
        {
            Width = width,
            MaxWidth = width,
            Padding = new Thickness(20, 18),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = contentStack,
        };
        if (!string.IsNullOrWhiteSpace(cardAutomationId))
            AutomationProperties.SetAutomationId(card, cardAutomationId);
        DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(card, () => card.BoxShadow = DshTheme.ModalShadow);
        card.PointerPressed += (_, e) => e.Handled = true;

        (slide, scale) = DshMotion.PrepareModalEntrance(backdrop, card);

        root = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Children = { backdrop, card },
        };

        InstallFocusTrap(root, card, closeBtn);

        if (onDismiss is not null)
        {
            root.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    TriggerDismiss();
                }
            };
        }

        return new BuiltModal(
            root,
            backdrop,
            card,
            titleBlock,
            () =>
            {
                dismissing = false;
                root.IsHitTestVisible = true;
                DshMotion.PlayModalEntrance(backdrop, card, slide, scale);
                FocusIntoModal(card, closeBtn);
            },
            PlayExit);
    }

    /// <summary>
    /// 为模态容器安装 WCAG 2.4.3 Tab/Shift+Tab 焦点陷阱，确保键盘焦点始终在模态卡片内部循环。
    /// </summary>
    public static void InstallFocusTrap(Control root, Control card, Control? fallbackFocusTarget = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(card);

        root.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Tab) return;
            var focusables = GetFocusableElements(card);
            if (focusables.Count == 0)
            {
                if (fallbackFocusTarget is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
                {
                    fallbackFocusTarget.Focus(NavigationMethod.Tab);
                    e.Handled = true;
                }
                return;
            }

            var focused = TopLevel.GetTopLevel(card)?.FocusManager?.GetFocusedElement() as InputElement;
            var idx = focused is not null ? focusables.IndexOf(focused) : -1;
            var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

            int nextIdx;
            if (idx < 0)
                nextIdx = shift ? focusables.Count - 1 : 0;
            else
                nextIdx = shift
                    ? (idx - 1 + focusables.Count) % focusables.Count
                    : (idx + 1) % focusables.Count;

            focusables[nextIdx].Focus(NavigationMethod.Tab);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>将初始焦点移入模态卡片内部（若调用方已在卡片内聚焦具体输入框则不抢焦）。</summary>
    public static void FocusIntoModal(Control card, Control? fallbackFocusTarget = null)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!card.IsAttachedToVisualTree() || !card.IsEffectivelyVisible) return;
            var current = TopLevel.GetTopLevel(card)?.FocusManager?.GetFocusedElement() as Visual;
            if (current is not null && (ReferenceEquals(current, card) || current.GetVisualAncestors().Any(a => ReferenceEquals(a, card))))
                return;

            var focusables = GetFocusableElements(card);
            var target = focusables.FirstOrDefault(el => !ReferenceEquals(el, fallbackFocusTarget))
                ?? fallbackFocusTarget
                ?? focusables.FirstOrDefault();
            target?.Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Input);
    }

    private static List<InputElement> GetFocusableElements(Control container)
    {
        var list = new List<InputElement>();
        foreach (var el in container.GetVisualDescendants().OfType<InputElement>())
        {
            if (!el.Focusable || !el.IsEffectivelyVisible || !el.IsEffectivelyEnabled)
                continue;
            if (el is Avalonia.Controls.Primitives.ScrollBar)
                continue;
            list.Add(el);
        }
        return list;
    }
}
