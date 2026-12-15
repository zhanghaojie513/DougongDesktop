using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TKCode.Arc.Icons.Lucide;

namespace DougongDesktop.App.Shell;

/// <summary>Toast 语气（对齐 DSH <c>Toast</c> 语义）。</summary>
public enum DshToastTone
{
    Info,
    Success,
    Warning,
}

/// <summary>Toast 尾部的内联操作按钮（如「撤销」「筛选已归档会话」）。</summary>
public sealed record DshToastAction(string Label, Action OnClick);

/// <summary>
/// 轻量 DSH 悬浮 Toast 覆盖层（挂在 <c>ReservedSlots.Overlay</c> 底部居中，不拦截其余区域鼠标事件）。
/// 用于复制 Markdown、归档提示、打开应用失败、反馈已提交等实时操作回执。
/// </summary>
public sealed class DshToastOverlay : Grid
{
    private readonly Border _pill;
    private readonly TranslateTransform _slide;
    private readonly LucideIcon _icon;
    private readonly TextBlock _text;
    private readonly StackPanel _actionsPanel;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _hideTimer;
    private DshToastTone _tone = DshToastTone.Info;
    private bool _showing;

    public DshToastOverlay()
    {
        Background = null;
        IsHitTestVisible = true;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAutomationId(this, "DshToastOverlay");

        _icon = new LucideIcon
        {
            Kind = LucideIconKind.Check,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _text = new TextBlock
        {
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 420,
        };
        DshTheme.Bind(_text, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        _actionsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _icon, _text, _actionsPanel },
        };

        _slide = new TranslateTransform(0, 10);

        _pill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(16, 0, 16, 32),
            Padding = new Thickness(14, 9),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Opacity = 0,
            RenderTransform = _slide,
            IsVisible = false,
            Child = row,
        };
        DshMotion.BindReducedMotion(_pill, () =>
        {
            var dur = DshMotion.Effective(DshMotion.Standard);
            if (dur <= TimeSpan.Zero)
            {
                _slide.Transitions = null;
                _pill.Transitions = null;
                return;
            }
            _slide.Transitions =
            [
                new DoubleTransition { Property = TranslateTransform.YProperty, Duration = dur, Easing = DshMotion.EaseOut() },
            ];
            _pill.Transitions =
            [
                new DoubleTransition { Property = Visual.OpacityProperty, Duration = dur, Easing = DshMotion.EaseOut() },
            ];
        });
        AutomationProperties.SetAutomationId(_pill, "DshToastPill");
        DshTheme.Bind(_pill, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(_pill, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(_pill, () =>
        {
            _pill.BoxShadow = DshTheme.FloatingShadow;
            RefreshIconBrush();
        });

        Children.Add(_pill);

        _timer = new DispatcherTimer();
        _timer.Tick += (_, _) => Dismiss();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(170) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (!_showing)
                _pill.IsVisible = false;
        };
    }

    public bool IsShowing => _showing;
    public string CurrentMessage => _text.Text ?? string.Empty;

    public void Show(
        string message,
        DshToastTone tone = DshToastTone.Info,
        int durationMs = 0,
        IReadOnlyList<DshToastAction>? actions = null)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        _tone = tone;
        _text.Text = message;
        _icon.Kind = tone switch
        {
            DshToastTone.Success => LucideIconKind.CircleCheck,
            DshToastTone.Warning => LucideIconKind.TriangleAlert,
            _ => LucideIconKind.Info,
        };
        RefreshIconBrush();

        _actionsPanel.Children.Clear();
        if (actions is { Count: > 0 })
        {
            _actionsPanel.IsVisible = true;
            for (var i = 0; i < actions.Count; i++)
            {
                if (i > 0)
                {
                    var sep = new TextBlock
                    {
                        Text = "或",
                        FontSize = 12.5,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    DshTheme.Bind(sep, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                    _actionsPanel.Children.Add(sep);
                }

                var action = actions[i];
                var linkText = new TextBlock
                {
                    Text = action.Label,
                    FontSize = 12.5,
                    FontWeight = FontWeight.Medium,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(linkText, TextBlock.ForegroundProperty, () => DshTheme.Accent);

                var btn = new Avalonia.Controls.Button
                {
                    Theme = DshPopupSurface.MenuItemTheme,
                    Content = linkText,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 2),
                    MinWidth = 0,
                    MinHeight = 0,
                    Cursor = new Cursor(StandardCursorType.Hand),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var actionHovered = false;
                void RefreshActionSurface() =>
                    btn.Background = actionHovered
                        ? DshTheme.Brush(DshTheme.WithAlpha(DshTheme.Accent, 28))
                        : Brushes.Transparent;
                DshMotion.AttachHoverSurfaceTransition(btn);
                DshTheme.Bind(btn, RefreshActionSurface);
                btn.PointerEntered += (_, _) => { actionHovered = true; RefreshActionSurface(); };
                btn.PointerExited += (_, _) => { actionHovered = false; RefreshActionSurface(); };
                btn.Click += (_, _) =>
                {
                    Dismiss();
                    action.OnClick();
                };
                _actionsPanel.Children.Add(btn);
            }
        }
        else
        {
            _actionsPanel.IsVisible = false;
        }

        _hideTimer.Stop();
        var wasShowing = _showing;
        _showing = true;
        _pill.IsVisible = true;
        if (DshMotion.ReducedMotion)
        {
            _pill.Opacity = 1;
            _slide.Y = 0;
        }
        else if (!wasShowing)
        {
            _pill.Opacity = 0;
            _slide.Y = 10;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_showing) return;
                _pill.Opacity = 1;
                _slide.Y = 0;
            }, DispatcherPriority.Render);
        }
        else
        {
            _pill.Opacity = 1;
            _slide.Y = 0;
        }
        _timer.Stop();
        var hold = durationMs > 0
            ? durationMs
            : (actions is { Count: > 0 } || tone == DshToastTone.Warning ? 5200 : 2800);
        _timer.Interval = TimeSpan.FromMilliseconds(hold);
        _timer.Start();
    }

    public void Dismiss()
    {
        _timer.Stop();
        _showing = false;
        if (DshMotion.ReducedMotion)
        {
            _hideTimer.Stop();
            _pill.Opacity = 0;
            _slide.Y = -8;
            _pill.IsVisible = false;
            return;
        }
        _pill.Opacity = 0;
        _slide.Y = -8;
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void RefreshIconBrush()
    {
        _icon.Foreground = _tone switch
        {
            DshToastTone.Success => DshTheme.Brush(DshTheme.Success),
            DshToastTone.Warning => DshTheme.Brush(DshTheme.Warning),
            _ => DshTheme.Brush(DshTheme.LabelSecondary),
        };
    }
}
