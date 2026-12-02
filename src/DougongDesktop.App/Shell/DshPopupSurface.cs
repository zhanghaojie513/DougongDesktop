using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace DougongDesktop.App.Shell;

/// <summary>
/// DSH 弹出菜单 / 浮层卡片表面与左对齐菜单行（对齐 <c>ui-primitives/Menu.module.css</c>）。
/// </summary>
/// <remarks>
/// 1. 应用未挂载 <c>FluentTheme</c>，Avalonia 原生 <see cref="FlyoutPresenter"/> 默认无实底背景；
///    本类统一用不透明 <see cref="DshTheme.Layer2"/>（浅色 #FFFFFF / 深色 #2C2C2E）卡片包裹内容。
/// 2. <c>TKCode.Arc.Button</c> 内部模板会把内容水平居中，不适合做菜单行；
///    本类提供专用的 <see cref="CreateMenuItem"/>，保证所有弹出菜单行 100% 撑满左对齐（左侧图标/文案、右侧值/勾选）。
/// </remarks>
public static class DshPopupSurface
{
    private const double ShadowClearance = 8;

    private static readonly ControlTheme PresenterTheme = BuildPresenterTheme();
    private static readonly ControlTheme MenuItemTheme = BuildMenuItemTheme();

    /// <summary>
    /// 为无 FluentTheme 的应用注册全局 DSH 风格 <see cref="ToolTip"/> 主题，避免任何原生 ToolTip 透明悬浮裸字。
    /// </summary>
    public static void InstallToolTipTheme(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var theme = new ControlTheme(typeof(ToolTip));
        theme.Setters.Add(new Setter(Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty, new Thickness(9, 5)));
        theme.Setters.Add(new Setter(Avalonia.Controls.Primitives.TemplatedControl.CornerRadiusProperty, new CornerRadius(8)));
        theme.Setters.Add(new Setter(Avalonia.Controls.Primitives.TemplatedControl.BorderThicknessProperty, new Thickness(1)));
        theme.Setters.Add(new Setter(Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty, 12d));
        theme.Setters.Add(new Setter(
            Avalonia.Controls.Primitives.TemplatedControl.TemplateProperty,
            new FuncControlTemplate<ToolTip>((tip, _) =>
            {
                var content = new ContentPresenter
                {
                    [!ContentPresenter.ContentProperty] = tip[!ContentControl.ContentProperty],
                    [!ContentPresenter.ContentTemplateProperty] = tip[!ContentControl.ContentTemplateProperty],
                    MaxWidth = 300,
                };
                var border = new Border
                {
                    [!Border.PaddingProperty] = tip[!Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty],
                    [!Border.CornerRadiusProperty] = tip[!Avalonia.Controls.Primitives.TemplatedControl.CornerRadiusProperty],
                    [!Border.BorderThicknessProperty] = tip[!Avalonia.Controls.Primitives.TemplatedControl.BorderThicknessProperty],
                    Margin = new Thickness(6),
                    Child = content,
                };
                DshTheme.Bind(border, Border.BackgroundProperty, () => DshTheme.Layer2);
                DshTheme.Bind(border, Border.BorderBrushProperty, () => DshTheme.BorderL3);
                DshTheme.Bind(tip, Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty, () => DshTheme.LabelPrimary);
                DshTheme.Bind(border, () =>
                {
                    border.BoxShadow = new BoxShadows(
                        new BoxShadow
                        {
                            OffsetX = 0,
                            OffsetY = 4,
                            Blur = 14,
                            Spread = -2,
                            Color = DshTheme.WithAlpha(DshTheme.LabelPrimary, 26),
                        });
                });
                return border;
            })));

        app.Resources[typeof(ToolTip)] = theme;
    }

    /// <summary>
    /// 用不透明 DSH 卡片容器包装弹出内容（供弹出层渲染与无头单测共用）。
    /// </summary>
    public static Border Wrap(Control content, Thickness? padding = null)
    {
        ArgumentNullException.ThrowIfNull(content);

        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = padding ?? new Thickness(4),
            Margin = new Thickness(ShadowClearance),
            Child = content,
        };
        DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(card, () =>
        {
            card.BoxShadow = new BoxShadows(
                new BoxShadow
                {
                    OffsetX = 0,
                    OffsetY = 6,
                    Blur = 20,
                    Spread = -2,
                    Color = DshTheme.WithAlpha(DshTheme.LabelPrimary, 28),
                },
                [
                    new BoxShadow
                    {
                        OffsetX = 0,
                        OffsetY = 1,
                        Blur = 4,
                        Spread = 0,
                        Color = DshTheme.WithAlpha(DshTheme.LabelPrimary, 14),
                    },
                ]);
        });
        return card;
    }

    /// <summary>
    /// 创建一个带有不透明 DSH 卡片表面且与锚点边缘严格对齐的 <see cref="Flyout"/>。
    /// </summary>
    public static Flyout CreateFlyout(
        Control content,
        PlacementMode placement,
        Thickness? padding = null)
    {
        // 抵消 Wrap 的 8px 阴影留白，使可见卡片边缘与触发器左右边缘齐平，并与触发器保持 4px 间距
        var horizontalOffset = placement switch
        {
            PlacementMode.TopEdgeAlignedLeft or PlacementMode.BottomEdgeAlignedLeft => -ShadowClearance,
            PlacementMode.TopEdgeAlignedRight or PlacementMode.BottomEdgeAlignedRight => ShadowClearance,
            _ => 0d,
        };
        var verticalOffset = placement switch
        {
            PlacementMode.Top or PlacementMode.TopEdgeAlignedLeft or PlacementMode.TopEdgeAlignedRight => -4d,
            PlacementMode.Bottom or PlacementMode.BottomEdgeAlignedLeft or PlacementMode.BottomEdgeAlignedRight => 4d,
            _ => 0d,
        };

        return new Flyout
        {
            Placement = placement,
            HorizontalOffset = horizontalOffset,
            VerticalOffset = verticalOffset,
            FlyoutPresenterTheme = PresenterTheme,
            Content = Wrap(content, padding),
        };
    }

    /// <summary>
    /// 创建一条 DSH 弹出菜单行按钮：内容 100% 水平撑满（严禁居中），自带浅/深主题响应式悬停与按压底色。
    /// </summary>
    public static Avalonia.Controls.Button CreateMenuItem(
        Control content,
        double minHeight = 34,
        Thickness? padding = null,
        bool isEnabled = true)
    {
        var btn = new Avalonia.Controls.Button
        {
            Theme = MenuItemTheme,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            MinWidth = 0,
            MinHeight = minHeight,
            Padding = padding ?? new Thickness(8, 5),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            IsEnabled = isEnabled,
            Cursor = isEnabled ? new Cursor(StandardCursorType.Hand) : Cursor.Default,
            Content = content,
        };

        var hovered = false;
        void RefreshChrome()
        {
            btn.Opacity = btn.IsEnabled ? 1.0 : 0.45;
            if (!btn.IsEnabled)
                btn.Background = Brushes.Transparent;
            else if (btn.IsPressed)
                btn.Background = DshTheme.Brush(DshTheme.InteractiveActive);
            else if (hovered)
                btn.Background = DshTheme.Brush(DshTheme.InteractiveHover);
            else
                btn.Background = Brushes.Transparent;
        }

        DshTheme.Bind(btn, RefreshChrome);
        btn.PointerEntered += (_, _) => { hovered = true; RefreshChrome(); };
        btn.PointerExited += (_, _) => { hovered = false; RefreshChrome(); };
        btn.PropertyChanged += (_, e) =>
        {
            if (e.Property == Avalonia.Controls.Button.IsPressedProperty
                || e.Property == InputElement.IsEnabledProperty)
                RefreshChrome();
        };

        return btn;
    }

    private static ControlTheme BuildPresenterTheme()
    {
        var theme = new ControlTheme(typeof(FlyoutPresenter));
        theme.Setters.Add(new Setter(Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty, Brushes.Transparent));
        theme.Setters.Add(new Setter(Avalonia.Controls.Primitives.TemplatedControl.BorderThicknessProperty, new Thickness(0)));
        theme.Setters.Add(new Setter(Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty, new Thickness(0)));
        theme.Setters.Add(new Setter(Layoutable.MinWidthProperty, 0d));
        theme.Setters.Add(new Setter(Layoutable.MinHeightProperty, 0d));
        theme.Setters.Add(new Setter(
            Avalonia.Controls.Primitives.TemplatedControl.TemplateProperty,
            new FuncControlTemplate<FlyoutPresenter>((presenter, _) =>
                new ContentPresenter
                {
                    [!ContentPresenter.ContentProperty] = presenter[!ContentControl.ContentProperty],
                    [!ContentPresenter.ContentTemplateProperty] = presenter[!ContentControl.ContentTemplateProperty],
                })));
        return theme;
    }

    private static ControlTheme BuildMenuItemTheme()
    {
        var theme = new ControlTheme(typeof(Avalonia.Controls.Button));
        theme.Setters.Add(new Setter(
            Avalonia.Controls.Primitives.TemplatedControl.TemplateProperty,
            new FuncControlTemplate<Avalonia.Controls.Button>((button, _) =>
                new Border
                {
                    [!Border.BackgroundProperty] = button[!Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty],
                    [!Border.BorderBrushProperty] = button[!Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty],
                    [!Border.BorderThicknessProperty] = button[!Avalonia.Controls.Primitives.TemplatedControl.BorderThicknessProperty],
                    [!Border.CornerRadiusProperty] = button[!Avalonia.Controls.Primitives.TemplatedControl.CornerRadiusProperty],
                    [!Decorator.PaddingProperty] = button[!Avalonia.Controls.Primitives.TemplatedControl.PaddingProperty],
                    Child = new ContentPresenter
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Center,
                        [!ContentPresenter.HorizontalContentAlignmentProperty] = button[!ContentControl.HorizontalContentAlignmentProperty],
                        [!ContentPresenter.VerticalContentAlignmentProperty] = button[!ContentControl.VerticalContentAlignmentProperty],
                        [!ContentPresenter.ContentProperty] = button[!ContentControl.ContentProperty],
                        [!ContentPresenter.ContentTemplateProperty] = button[!ContentControl.ContentTemplateProperty],
                    },
                })));
        return theme;
    }
}
