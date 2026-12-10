using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 统一 DSH 居中模态弹窗外壳：规范遮罩层次、14px 圆角、双层投影、右上角关闭钮、Esc/遮罩关闭与平滑入场动效。
/// </summary>
public static class DshModalSurface
{
    public sealed record BuiltModal(
        Grid Root,
        Border Backdrop,
        Border Card,
        TextBlock TitleBlock,
        Action PlayEntrance);

    public static BuiltModal Create(
        string title,
        Control body,
        Control? footer = null,
        double width = 440,
        Action? onDismiss = null,
        string? cardAutomationId = null,
        bool dismissOnBackdropClick = true)
    {
        var backdrop = new Border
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
                    onDismiss();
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
            var closeBtn = new ArcButton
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
            ToolTip.SetTip(closeBtn, "关闭（Esc）");
            AutomationProperties.SetName(closeBtn, "关闭");
            closeBtn.Click += (_, e) =>
            {
                e.Handled = true;
                onDismiss();
            };
            Grid.SetColumn(closeBtn, 1);
            headerGrid.Children.Add(closeBtn);
        }

        var contentStack = new StackPanel { Spacing = 14 };
        contentStack.Children.Add(headerGrid);
        contentStack.Children.Add(body);
        if (footer is not null)
            contentStack.Children.Add(footer);

        var card = new Border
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

        var (slide, scale) = DshMotion.PrepareModalEntrance(backdrop, card);

        var root = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Children = { backdrop, card },
        };
        if (onDismiss is not null)
        {
            root.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    onDismiss();
                }
            };
        }

        return new BuiltModal(
            root,
            backdrop,
            card,
            titleBlock,
            () => DshMotion.PlayModalEntrance(backdrop, card, slide, scale));
    }
}
