using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 设置居中模态弹窗（对齐 dsh 桌面端 <c>ui-settings-general</c> 约 824×800 弹窗形态）。
/// 覆盖在 <c>shell.overlay</c> 层上，打开设置时不踢掉背后的对话流与右栏；
/// 点击遮罩、点击右上角关闭按钮或按 <c>Esc</c> 均可关闭。
/// </summary>
public sealed class SettingsModalOverlay : UserControl
{
    private readonly Border _backdrop;
    private readonly Border _dialogCard;
    private readonly TranslateTransform _cardSlide;
    private readonly ScaleTransform _cardScale;
    private readonly SettingsView _content;
    private readonly ArcButton _closeBtn;
    private bool _closing;

    public SettingsModalOverlay(SettingsView content)
    {
        _content = content;

        _backdrop = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        DshTheme.Bind(_backdrop, Border.BackgroundProperty, () => DshTheme.OverlayScrim);
        _backdrop.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(_backdrop).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                Close();
            }
        };

        var openConfigBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(10, 0),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            Content = new TextBlock
            {
                Text = "打开配置文件",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        AutomationProperties.SetName(openConfigBtn, "打开配置文件");
        openConfigBtn.Click += (_, e) =>
        {
            e.Handled = true;
            OpenConfigFileRequested?.Invoke();
        };

        var closeBtn = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = new LucideIcon { Kind = LucideIconKind.X, Size = 16 },
        };
        AutomationProperties.SetName(closeBtn, "关闭设置（Esc）");
        ToolTip.SetTip(closeBtn, "关闭设置（Esc）");
        closeBtn.Click += (_, e) =>
        {
            e.Handled = true;
            Close();
        };

        _closeBtn = closeBtn;
        var topRightBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 14, 0),
            Children = { openConfigBtn, closeBtn },
        };

        const double outerRadius = 14;
        const double borderWidth = 1;
        const double innerRadius = outerRadius - borderWidth;

        var cardBody = new Panel
        {
            Children = { content, topRightBar },
        };

        // Avalonia 的 Border.ClipToBounds 仅按矩形裁切，不会按 CornerRadius 裁切子控件；
        // SettingsPage 的左侧导航底色与右侧内容区都是直角矩形，直接放进圆角 Border 会在四角穿出冲突。
        // 在内层 cardBody 上挂与内径完全一致的圆角 RectangleGeometry Clip，同时保持外层 _dialogCard 的 BoxShadow 不被裁掉。
        void SyncInnerClip(Size size)
        {
            if (size.Width <= 0 || size.Height <= 0) return;
            cardBody.Clip = new RectangleGeometry(
                new Rect(0, 0, size.Width, size.Height),
                innerRadius,
                innerRadius);
        }

        cardBody.SizeChanged += (_, e) => SyncInnerClip(e.NewSize);

        _dialogCard = new Border
        {
            MaxWidth = 860,
            MaxHeight = 760,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(32, 36, 32, 32),
            CornerRadius = new CornerRadius(outerRadius),
            BorderThickness = new Thickness(borderWidth),
            ClipToBounds = false,
            Child = cardBody,
        };
        DshTheme.Bind(_dialogCard, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(_dialogCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(_dialogCard, () => _dialogCard.BoxShadow = DshTheme.ModalShadow);

        (_cardSlide, _cardScale) = DshMotion.PrepareModalEntrance(_backdrop, _dialogCard);

        // 阻止点击弹窗内部穿透到遮罩层关闭弹窗
        _dialogCard.PointerPressed += (_, e) => e.Handled = true;

        Content = new Panel
        {
            Children = { _backdrop, _dialogCard },
        };
        DshModalSurface.InstallFocusTrap(this, _dialogCard, _closeBtn);
        IsVisible = false;
    }

    public SettingsView SettingsView => _content;

    public bool IsOpen => IsVisible && !_closing;

    public event Action? Closed;

    /// <summary>用户点击弹窗右上角「打开配置文件」按钮。</summary>
    public event Action? OpenConfigFileRequested;

    public void Open(int? sectionIndex = null)
    {
        if (sectionIndex is { } idx)
            _content.SelectSection(idx);
        _closing = false;
        IsHitTestVisible = true;
        IsVisible = true;
        DshMotion.PlayModalEntrance(_backdrop, _dialogCard, _cardSlide, _cardScale);
        DshModalSurface.FocusIntoModal(_dialogCard, _closeBtn);
    }

    public void Close()
    {
        if (!IsVisible || _closing) return;
        _closing = true;
        IsHitTestVisible = false;
        DshMotion.PlayModalExit(_backdrop, _dialogCard, _cardSlide, _cardScale, () =>
        {
            if (!_closing) return;
            _closing = false;
            IsVisible = false;
            IsHitTestVisible = true;
            Closed?.Invoke();
        });
    }
}
