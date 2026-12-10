using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;

namespace DougongDesktop.App.Shell;

/// <summary>
/// DSH 弹出菜单 / 浮层卡片表面、左对齐菜单行与全局浮层皮肤（对齐 <c>ui-primitives/Menu.module.css</c>）。
/// </summary>
/// <remarks>
/// 1. 应用未挂载 <c>FluentTheme</c>，Avalonia 原生 <see cref="FlyoutPresenter"/>、<see cref="ContextMenu"/>、
///    <see cref="MenuItem"/> 与 <see cref="ToolTip"/> 默认无实底背景；
///    本类统一用不透明 <see cref="DshTheme.Layer2"/>（浅色 #FFFFFF / 深色 #2C2C2E）卡片包裹内容。
/// 2. <c>TKCode.Arc.Button</c> 内部模板会把内容水平居中，不适合做菜单行或整行左对齐按钮；
///    本类提供专用的 <see cref="CreateMenuItem"/> 与 <see cref="ApplyStretchButtonChrome"/>，
///    保证所有弹出菜单行与整行导航按钮 100% 撑满左对齐（左侧图标/文案、右侧值/快捷键/勾选）。
/// </remarks>
public static class DshPopupSurface
{
    private const double ShadowClearance = 8;

    private static readonly ControlTheme PresenterTheme = BuildPresenterTheme();
    internal static readonly ControlTheme MenuItemTheme = BuildMenuItemTheme();

    /// <summary>
    /// 通用弹出菜单项定义（供 <see cref="CreateActionMenuFlyout"/> 统一构建左对齐 DSH 菜单）。
    /// 支持分组标题（<see cref="IsSectionLabel"/>）、分隔线、位图图标（<see cref="ImageIcon"/>）与子菜单（<see cref="SubItems"/>）。
    /// </summary>
    public sealed record ActionMenuEntry(
        string Label,
        Action? OnClick = null,
        string? SecondaryText = null,
        bool IsChecked = false,
        bool IsEnabled = true,
        bool IsDanger = false,
        bool IsSeparator = false,
        LucideIconKind? Icon = null,
        bool IsSectionLabel = false,
        IImage? ImageIcon = null,
        IReadOnlyList<ActionMenuEntry>? SubItems = null);

    /// <summary>
    /// 一次性安装全局不透明浮层与基础输入主题（<see cref="ToolTip"/>、<see cref="ContextMenu"/>/<see cref="MenuItem"/>/<see cref="Separator"/>
    /// 与原生 <see cref="TextBox"/>）。
    /// </summary>
    public static void InstallGlobalThemes(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        InstallToolTipTheme(app);
        InstallContextMenuTheme(app);
        InstallTextBoxTheme(app);
    }

    /// <summary>
    /// 为未挂载 FluentTheme 的应用注册全局 DSH 风格 <see cref="TextBox"/> 主题（含 <c>PART_ScrollViewer</c>、
    /// <c>PART_TextPresenter</c>、IME 预编辑绑定、占位符与浅/深色光标选区），避免裸 <see cref="TextBox"/>
    /// 因缺少 ControlTemplate 而渲染为 0px 无法输入。
    /// </summary>
    public static void InstallTextBoxTheme(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var theme = new ControlTheme(typeof(TextBox));
        theme.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent));
        theme.Setters.Add(new Setter(TemplatedControl.BorderBrushProperty, Brushes.Transparent));
        theme.Setters.Add(new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)));
        theme.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(4, 2)));
        theme.Setters.Add(new Setter(InputElement.CursorProperty, new Cursor(StandardCursorType.Ibeam)));
        theme.Setters.Add(new Setter(
            TemplatedControl.TemplateProperty,
            new FuncControlTemplate<TextBox>((tb, ns) =>
            {
                DshTheme.Bind(tb, TextBox.CaretBrushProperty, () => DshTheme.LabelPrimary);
                DshTheme.Bind(tb, TextBox.SelectionBrushProperty, () => DshTheme.WithAlpha(DshTheme.Accent, 72));
                DshTheme.Bind(tb, TextBox.SelectionForegroundBrushProperty, () => DshTheme.LabelPrimary);

                var placeholder = new TextBlock
                {
                    Name = "PART_Watermark",
                    IsHitTestVisible = false,
                    [!TextBlock.TextProperty] = tb[!TextBox.PlaceholderTextProperty],
                    [!TextBlock.TextAlignmentProperty] = tb[!TextBox.TextAlignmentProperty],
                    [!TextBlock.TextWrappingProperty] = tb[!TextBox.TextWrappingProperty],
                    [!Layoutable.HorizontalAlignmentProperty] = tb[!TextBox.HorizontalContentAlignmentProperty],
                    [!Layoutable.VerticalAlignmentProperty] = tb[!TextBox.VerticalContentAlignmentProperty],
                };
                DshTheme.Bind(placeholder, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

                var presenter = new TextPresenter
                {
                    Name = "PART_TextPresenter",
                    [!TextPresenter.TextProperty] = tb[!TextBox.TextProperty],
                    [!TextPresenter.CaretIndexProperty] = tb[!TextBox.CaretIndexProperty],
                    [!TextPresenter.SelectionStartProperty] = tb[!TextBox.SelectionStartProperty],
                    [!TextPresenter.SelectionEndProperty] = tb[!TextBox.SelectionEndProperty],
                    [!TextPresenter.TextAlignmentProperty] = tb[!TextBox.TextAlignmentProperty],
                    [!TextPresenter.TextWrappingProperty] = tb[!TextBox.TextWrappingProperty],
                    [!TextPresenter.LineHeightProperty] = tb[!TextBox.LineHeightProperty],
                    [!TextPresenter.LetterSpacingProperty] = tb[!TextBox.LetterSpacingProperty],
                    [!TextPresenter.PasswordCharProperty] = tb[!TextBox.PasswordCharProperty],
                    [!TextPresenter.RevealPasswordProperty] = tb[!TextBox.RevealPasswordProperty],
                    [!TextPresenter.SelectionBrushProperty] = tb[!TextBox.SelectionBrushProperty],
                    [!TextPresenter.SelectionForegroundBrushProperty] = tb[!TextBox.SelectionForegroundBrushProperty],
                    [!TextPresenter.CaretBrushProperty] = tb[!TextBox.CaretBrushProperty],
                    [!TextPresenter.CaretBlinkIntervalProperty] = tb[!TextBox.CaretBlinkIntervalProperty],
                    [!Layoutable.HorizontalAlignmentProperty] = tb[!TextBox.HorizontalContentAlignmentProperty],
                    [!Layoutable.VerticalAlignmentProperty] = tb[!TextBox.VerticalContentAlignmentProperty],
                }.RegisterInNameScope(ns);

                void RefreshPlaceholder()
                {
                    placeholder.IsVisible = string.IsNullOrEmpty(tb.Text)
                        && string.IsNullOrEmpty(presenter.PreeditText)
                        && !string.IsNullOrEmpty(tb.PlaceholderText);
                }
                tb.PropertyChanged += (_, e) =>
                {
                    if (e.Property == TextBox.TextProperty
                        || e.Property == TextBox.PlaceholderTextProperty)
                        RefreshPlaceholder();
                };
                presenter.PropertyChanged += (_, e) =>
                {
                    if (e.Property == TextPresenter.PreeditTextProperty)
                        RefreshPlaceholder();
                };
                RefreshPlaceholder();

                var textLayer = new Panel
                {
                    Children = { placeholder, presenter },
                };

                var scroll = new ScrollViewer
                {
                    Name = "PART_ScrollViewer",
                    AllowAutoHide = true,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    IsScrollChainingEnabled = false,
                    Content = textLayer,
                }.RegisterInNameScope(ns);

                return new Border
                {
                    Name = "PART_BorderElement",
                    [!Border.BackgroundProperty] = tb[!TemplatedControl.BackgroundProperty],
                    [!Border.BorderBrushProperty] = tb[!TemplatedControl.BorderBrushProperty],
                    [!Border.BorderThicknessProperty] = tb[!TemplatedControl.BorderThicknessProperty],
                    [!Border.CornerRadiusProperty] = tb[!TemplatedControl.CornerRadiusProperty],
                    [!Decorator.PaddingProperty] = tb[!TemplatedControl.PaddingProperty],
                    Child = scroll,
                };
            })));

        app.Resources[typeof(TextBox)] = theme;
    }

    /// <summary>
    /// 为无 FluentTheme 的应用注册全局 DSH 风格 <see cref="ContextMenu"/> / <see cref="MenuItem"/> / <see cref="Separator"/> 主题，
    /// 保证文件树、侧栏会话与消息右键菜单全部拥有不透明实底卡片与左对齐悬停行。
    /// </summary>
    public static void InstallContextMenuTheme(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var contextMenuTheme = new ControlTheme(typeof(Avalonia.Controls.ContextMenu));
        contextMenuTheme.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent));
        contextMenuTheme.Setters.Add(new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)));
        contextMenuTheme.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(0)));
        contextMenuTheme.Setters.Add(new Setter(
            TemplatedControl.TemplateProperty,
            new FuncControlTemplate<Avalonia.Controls.ContextMenu>((_, ns) =>
            {
                var itemsPresenter = new ItemsPresenter
                {
                    Name = "PART_ItemsPresenter",
                }.RegisterInNameScope(ns);
                KeyboardNavigation.SetTabNavigation(itemsPresenter, KeyboardNavigationMode.Continue);

                var scroll = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    MaxHeight = 360,
                    Content = itemsPresenter,
                };

                var card = Wrap(scroll, new Thickness(4));
                card.MinWidth = 176;
                DshTheme.Bind(card, Avalonia.Controls.Documents.TextElement.ForegroundProperty, () => DshTheme.LabelPrimary);
                return card;
            })));
        app.Resources[typeof(Avalonia.Controls.ContextMenu)] = contextMenuTheme;

        var menuItemTheme = new ControlTheme(typeof(MenuItem));
        menuItemTheme.Setters.Add(new Setter(Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Stretch));
        menuItemTheme.Setters.Add(new Setter(Layoutable.MinHeightProperty, 30d));
        menuItemTheme.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(10, 5)));
        menuItemTheme.Setters.Add(new Setter(TemplatedControl.FontSizeProperty, 13d));
        menuItemTheme.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent));
        menuItemTheme.Setters.Add(new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)));
        menuItemTheme.Setters.Add(new Setter(
            TemplatedControl.TemplateProperty,
            new FuncControlTemplate<MenuItem>((item, ns) =>
            {
                var headerPresenter = new ContentPresenter
                {
                    Name = "PART_HeaderPresenter",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    [!ContentPresenter.ContentProperty] = item[!HeaderedSelectingItemsControl.HeaderProperty],
                    [!ContentPresenter.ContentTemplateProperty] = item[!HeaderedSelectingItemsControl.HeaderTemplateProperty],
                }.RegisterInNameScope(ns);

                var row = new Border
                {
                    Name = "PART_LayoutRoot",
                    CornerRadius = new CornerRadius(7),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    [!Border.PaddingProperty] = item[!TemplatedControl.PaddingProperty],
                    Background = Brushes.Transparent,
                    Child = headerPresenter,
                }.RegisterInNameScope(ns);

                var hovered = false;
                void RefreshRow()
                {
                    row.Opacity = item.IsEnabled ? 1.0 : 0.45;
                    row.Background = item.IsEnabled && hovered
                        ? DshTheme.Brush(DshTheme.InteractiveHover)
                        : Brushes.Transparent;
                }

                DshTheme.Bind(row, RefreshRow);
                item.PointerEntered += (_, _) => { hovered = true; RefreshRow(); };
                item.PointerExited += (_, _) => { hovered = false; RefreshRow(); };
                item.PropertyChanged += (_, e) =>
                {
                    if (e.Property == InputElement.IsEnabledProperty)
                        RefreshRow();
                };

                return row;
            })));
        app.Resources[typeof(MenuItem)] = menuItemTheme;

        var separatorTheme = new ControlTheme(typeof(Separator));
        separatorTheme.Setters.Add(new Setter(Layoutable.HeightProperty, 1d));
        separatorTheme.Setters.Add(new Setter(Layoutable.MarginProperty, new Thickness(6, 4)));
        separatorTheme.Setters.Add(new Setter(Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Stretch));
        separatorTheme.Setters.Add(new Setter(
            TemplatedControl.TemplateProperty,
            new FuncControlTemplate<Separator>((_, _) =>
            {
                var line = new Border
                {
                    Height = 1,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                DshTheme.Bind(line, Border.BackgroundProperty, () => DshTheme.BorderL4);
                return line;
            })));
        app.Resources[typeof(Separator)] = separatorTheme;
    }

    /// <summary>
    /// 用统一的 DSH 不透明卡片与左对齐菜单行构建操作菜单 <see cref="Flyout"/>，
    /// 替代未挂 FluentTheme 时会透明或样式失配的原生 <see cref="MenuFlyout"/>。
    /// </summary>
    public static Flyout CreateActionMenuFlyout(
        IReadOnlyList<ActionMenuEntry> entries,
        PlacementMode placement = PlacementMode.BottomEdgeAlignedLeft,
        double minWidth = 188,
        double maxWidth = 320,
        Action? onAnyLeafInvoked = null)
    {
        ArgumentNullException.ThrowIfNull(entries);

        Flyout? flyout = null;
        Flyout? activeSubFlyout = null;
        var list = new StackPanel
        {
            Spacing = 2,
            MinWidth = minWidth,
            MaxWidth = maxWidth,
        };
        var focusableButtons = new List<(Avalonia.Controls.Button Btn, Action? OpenSub)>();

        foreach (var entry in entries)
        {
            if (entry.IsSeparator)
            {
                var sep = new Border
                {
                    Height = 1,
                    Margin = new Thickness(6, 3),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                DshTheme.Bind(sep, Border.BackgroundProperty, () => DshTheme.BorderL4);
                list.Children.Add(sep);
                continue;
            }

            if (entry.IsSectionLabel)
            {
                var sectionLabel = new TextBlock
                {
                    Text = entry.Label,
                    FontSize = 11.5,
                    FontWeight = FontWeight.Medium,
                    Margin = new Thickness(10, 6, 10, 2),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                DshTheme.Bind(sectionLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                list.Children.Add(sectionLabel);
                continue;
            }

            var label = new TextBlock
            {
                Text = entry.Label,
                FontSize = 13,
                FontWeight = entry.IsChecked ? FontWeight.Medium : FontWeight.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var capturedDanger = entry.IsDanger;
            DshTheme.Bind(label, TextBlock.ForegroundProperty, () =>
                capturedDanger ? DshTheme.Danger : DshTheme.LabelPrimary);

            var hasLeadingVisual = entry.ImageIcon is not null || entry.Icon.HasValue;
            var hasSubItems = entry.SubItems is { Count: > 0 };
            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions(hasLeadingVisual ? "Auto,*,Auto,Auto" : "*,Auto,Auto"),
                ColumnSpacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var labelCol = hasLeadingVisual ? 1 : 0;
            if (entry.ImageIcon is { } imgIcon)
            {
                var image = new Image
                {
                    Source = imgIcon,
                    Width = 14,
                    Height = 14,
                    Stretch = Stretch.Uniform,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(image, 0);
                rowGrid.Children.Add(image);
            }
            else if (entry.Icon is { } iconKind)
            {
                var icon = new LucideIcon
                {
                    Kind = iconKind,
                    Size = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () =>
                    capturedDanger ? DshTheme.Danger : DshTheme.LabelSecondary);
                Grid.SetColumn(icon, 0);
                rowGrid.Children.Add(icon);
            }
            Grid.SetColumn(label, labelCol);
            rowGrid.Children.Add(label);

            if (!string.IsNullOrWhiteSpace(entry.SecondaryText))
            {
                var secondary = new TextBlock
                {
                    Text = entry.SecondaryText,
                    FontSize = 11.5,
                    FontFamily = DshTheme.MonoFont,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 150,
                };
                DshTheme.Bind(secondary, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                Grid.SetColumn(secondary, labelCol + 1);
                rowGrid.Children.Add(secondary);
            }

            if (entry.IsChecked)
            {
                var check = new LucideIcon
                {
                    Kind = LucideIconKind.Check,
                    Size = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(check, LucideIcon.ForegroundProperty, () => DshTheme.LabelPrimary);
                Grid.SetColumn(check, labelCol + 2);
                rowGrid.Children.Add(check);
            }
            else if (hasSubItems)
            {
                var chevron = new LucideIcon
                {
                    Kind = LucideIconKind.ChevronRight,
                    Size = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(chevron, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);
                Grid.SetColumn(chevron, labelCol + 2);
                rowGrid.Children.Add(chevron);
            }

            var btn = CreateMenuItem(
                content: rowGrid,
                minHeight: 32,
                padding: new Thickness(10, 5),
                isEnabled: entry.IsEnabled);

            if (hasSubItems)
            {
                var subItems = entry.SubItems!;
                void OpenSubMenu()
                {
                    if (activeSubFlyout is not null)
                    {
                        activeSubFlyout.Hide();
                        activeSubFlyout = null;
                    }
                    var subFlyout = CreateActionMenuFlyout(
                        subItems,
                        PlacementMode.RightEdgeAlignedTop,
                        minWidth: 184,
                        maxWidth: 280,
                        onAnyLeafInvoked: () =>
                        {
                            flyout?.Hide();
                            onAnyLeafInvoked?.Invoke();
                        });
                    activeSubFlyout = subFlyout;
                    subFlyout.ShowAt(btn);
                }

                btn.Click += (_, _) => OpenSubMenu();
                if (entry.IsEnabled)
                    focusableButtons.Add((btn, OpenSubMenu));
            }
            else
            {
                var capturedAction = entry.OnClick;
                btn.Click += (_, _) =>
                {
                    activeSubFlyout?.Hide();
                    flyout?.Hide();
                    onAnyLeafInvoked?.Invoke();
                    capturedAction?.Invoke();
                };
                if (entry.IsEnabled)
                    focusableButtons.Add((btn, null));
            }
            list.Children.Add(btn);
        }

        // 统一弹出菜单键盘导航（↑/↓/Home/End/→ 展开子菜单/Esc 关闭）
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                activeSubFlyout?.Hide();
                flyout?.Hide();
                return;
            }
            if (focusableButtons.Count == 0) return;

            var currentIdx = focusableButtons.FindIndex(item => item.Btn.IsFocused);
            if (e.Key == Key.Down)
            {
                e.Handled = true;
                var next = currentIdx < 0 ? 0 : (currentIdx + 1) % focusableButtons.Count;
                focusableButtons[next].Btn.Focus();
            }
            else if (e.Key == Key.Up)
            {
                e.Handled = true;
                var prev = currentIdx <= 0 ? focusableButtons.Count - 1 : currentIdx - 1;
                focusableButtons[prev].Btn.Focus();
            }
            else if (e.Key == Key.Home)
            {
                e.Handled = true;
                focusableButtons[0].Btn.Focus();
            }
            else if (e.Key == Key.End)
            {
                e.Handled = true;
                focusableButtons[^1].Btn.Focus();
            }
            else if (e.Key == Key.Right && currentIdx >= 0 && focusableButtons[currentIdx].OpenSub is { } openSub)
            {
                e.Handled = true;
                openSub();
            }
        };

        flyout = CreateFlyout(list, placement);
        flyout.Opened += (_, _) =>
        {
            if (focusableButtons.Count > 0)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => focusableButtons[0].Btn.Focus());
        };
        flyout.Closed += (_, _) =>
        {
            activeSubFlyout?.Hide();
            activeSubFlyout = null;
        };
        return flyout;
    }

    /// <summary>
    /// 覆写 <see cref="TKCode.Arc.Button"/> 的居中模板，使其在整行按钮场景（侧栏「新会话」/「设置」、
    /// 撑满宽度的工作区触发器等）下 100% 遵循 <see cref="ContentControl.HorizontalContentAlignment"/>，
    /// 同时保留 Arc Button 类型与浅/深主题响应式表面。
    /// </summary>
    public static void ApplyStretchButtonChrome(
        TKCode.Arc.Button button,
        Func<bool>? isSecondarySurface = null)
    {
        ArgumentNullException.ThrowIfNull(button);

        button.Template = new FuncControlTemplate<TKCode.Arc.Button>((btn, _) =>
            new Border
            {
                [!Border.BackgroundProperty] = btn[!TemplatedControl.BackgroundProperty],
                [!Border.BorderBrushProperty] = btn[!TemplatedControl.BorderBrushProperty],
                [!Border.BorderThicknessProperty] = btn[!TemplatedControl.BorderThicknessProperty],
                [!Border.CornerRadiusProperty] = btn[!TemplatedControl.CornerRadiusProperty],
                [!Decorator.PaddingProperty] = btn[!TemplatedControl.PaddingProperty],
                Child = new ContentPresenter
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Center,
                    [!ContentPresenter.HorizontalContentAlignmentProperty] = btn[!ContentControl.HorizontalContentAlignmentProperty],
                    [!ContentPresenter.VerticalContentAlignmentProperty] = btn[!ContentControl.VerticalContentAlignmentProperty],
                    [!ContentPresenter.ContentProperty] = btn[!ContentControl.ContentProperty],
                    [!ContentPresenter.ContentTemplateProperty] = btn[!ContentControl.ContentTemplateProperty],
                },
            });

        var hovered = false;
        void RefreshChrome()
        {
            var secondary = isSecondarySurface?.Invoke() ?? (button.Variant == ButtonVariant.Secondary);
            button.Opacity = button.IsEnabled ? 1.0 : 0.45;
            button.BorderThickness = secondary ? new Thickness(1) : new Thickness(0);
            button.BorderBrush = secondary ? DshTheme.Brush(DshTheme.BorderL3) : Brushes.Transparent;

            if (!button.IsEnabled)
            {
                button.Background = secondary ? DshTheme.Brush(DshTheme.Layer2) : Brushes.Transparent;
            }
            else if (button.IsPressed)
            {
                button.Background = DshTheme.Brush(DshTheme.InteractiveActive);
            }
            else if (hovered)
            {
                button.Background = DshTheme.Brush(DshTheme.InteractiveHover);
            }
            else
            {
                button.Background = secondary ? DshTheme.Brush(DshTheme.Layer2) : Brushes.Transparent;
            }
        }

        DshMotion.AttachHoverSurfaceTransition(button, includeBorder: true);
        DshTheme.Bind(button, TemplatedControl.ForegroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(button, RefreshChrome);
        button.PointerEntered += (_, _) => { hovered = true; RefreshChrome(); };
        button.PointerExited += (_, _) => { hovered = false; RefreshChrome(); };
        button.PropertyChanged += (_, e) =>
        {
            if (e.Property == Avalonia.Controls.Button.IsPressedProperty
                || e.Property == InputElement.IsEnabledProperty
                || e.Property == TKCode.Arc.Button.VariantProperty)
                RefreshChrome();
        };
    }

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

        DshMotion.AttachHoverSurfaceTransition(btn);
        DshTheme.Bind(btn, RefreshChrome);
        btn.PointerEntered += (_, _) => { hovered = true; RefreshChrome(); };
        btn.PointerExited += (_, _) => { hovered = false; RefreshChrome(); };
        btn.GotFocus += (_, _) => { hovered = true; RefreshChrome(); };
        btn.LostFocus += (_, _) => { hovered = false; RefreshChrome(); };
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
