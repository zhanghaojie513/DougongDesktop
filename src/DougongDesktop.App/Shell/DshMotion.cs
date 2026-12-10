using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 全局统一微动效原语（对齐 DSH 与现代桌面端工艺：100–200ms、显式属性过渡、支持减弱动效开关）。
/// </summary>
public static class DshMotion
{
    public static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(95);
    public static readonly TimeSpan Standard = TimeSpan.FromMilliseconds(160);
    public static readonly TimeSpan Emphasized = TimeSpan.FromMilliseconds(200);

    private static bool _reducedMotion;

    /// <summary>全局减弱动效开关（开启后所有微动效切换为 0ms 即时响应）。</summary>
    public static bool ReducedMotion
    {
        get => _reducedMotion;
        set
        {
            if (_reducedMotion == value) return;
            _reducedMotion = value;
            ReducedMotionChanged?.Invoke();
        }
    }

    /// <summary>减弱动效开关变化通知。</summary>
    public static event Action? ReducedMotionChanged;

    /// <summary>根据当前减弱动效设置返回生效时长。</summary>
    public static TimeSpan Effective(TimeSpan duration) =>
        _reducedMotion ? TimeSpan.Zero : duration;

    public static CubicEaseOut EaseOut() => new();
    public static CubicEaseInOut EaseInOut() => new();

    /// <summary>为按钮/行表面挂载轻快的背景与描边过渡（95ms），替代生硬瞬切。</summary>
    public static void AttachHoverSurfaceTransition(Visual target, bool includeBorder = false)
    {
        var dur = Effective(Fast);
        if (dur <= TimeSpan.Zero) return;

        var list = target.Transitions ?? new Transitions();
        if (target is Border)
        {
            list.Add(new BrushTransition { Property = Border.BackgroundProperty, Duration = dur, Easing = EaseOut() });
            if (includeBorder)
                list.Add(new BrushTransition { Property = Border.BorderBrushProperty, Duration = dur, Easing = EaseOut() });
        }
        else if (target is TemplatedControl)
        {
            list.Add(new BrushTransition { Property = TemplatedControl.BackgroundProperty, Duration = dur, Easing = EaseOut() });
            if (includeBorder)
                list.Add(new BrushTransition { Property = TemplatedControl.BorderBrushProperty, Duration = dur, Easing = EaseOut() });
        }
        target.Transitions = list;
    }

    /// <summary>为任意视觉元素挂载平滑透明度过渡。</summary>
    public static void AttachOpacityTransition(Visual target, TimeSpan? duration = null)
    {
        var dur = Effective(duration ?? Standard);
        if (dur <= TimeSpan.Zero) return;

        var list = target.Transitions ?? new Transitions();
        list.Add(new DoubleTransition { Property = Visual.OpacityProperty, Duration = dur, Easing = EaseOut() });
        target.Transitions = list;
    }

    /// <summary>为折叠指示箭头挂载平滑旋转（0° ↔ 90° 或 0° ↔ 180°）。</summary>
    public static RotateTransform AttachChevronRotation(Visual chevron, double initialAngle = 0)
    {
        var rotate = new RotateTransform(initialAngle);
        if (!_reducedMotion)
        {
            rotate.Transitions =
            [
                new DoubleTransition
                {
                    Property = RotateTransform.AngleProperty,
                    Duration = Standard,
                    Easing = EaseInOut(),
                },
            ];
        }
        chevron.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        chevron.RenderTransform = rotate;
        return rotate;
    }

    /// <summary>为模态弹窗遮罩与卡片准备平滑入场（遮罩淡入 + 卡片轻缩放上浮）。</summary>
    public static (TranslateTransform Slide, ScaleTransform Scale) PrepareModalEntrance(Border backdrop, Border card)
    {
        var slide = new TranslateTransform(0, 0);
        var scale = new ScaleTransform(1, 1);

        if (!_reducedMotion)
        {
            backdrop.Transitions =
            [
                new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(140), Easing = EaseOut() },
            ];
            card.Transitions =
            [
                new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = EaseOut() },
            ];
            slide.Transitions =
            [
                new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = EaseOut() },
            ];
            scale.Transitions =
            [
                new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = EaseOut() },
                new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = EaseOut() },
            ];
        }

        card.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        card.RenderTransform = new TransformGroup { Children = { scale, slide } };
        return (slide, scale);
    }

    /// <summary>触发模态弹窗入场过渡（减弱动效模式下直接落定终态）。</summary>
    public static void PlayModalEntrance(Border backdrop, Border card, TranslateTransform slide, ScaleTransform scale)
    {
        if (_reducedMotion)
        {
            backdrop.Opacity = 1;
            card.Opacity = 1;
            slide.Y = 0;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            return;
        }

        // 先无过渡设置起始帧，下一帧触发目标态插值
        var savedBackdropTransitions = backdrop.Transitions;
        var savedCardTransitions = card.Transitions;
        var savedSlideTransitions = slide.Transitions;
        var savedScaleTransitions = scale.Transitions;

        backdrop.Transitions = null;
        card.Transitions = null;
        slide.Transitions = null;
        scale.Transitions = null;

        backdrop.Opacity = 0;
        card.Opacity = 0;
        slide.Y = 8;
        scale.ScaleX = 0.965;
        scale.ScaleY = 0.965;

        Dispatcher.UIThread.Post(() =>
        {
            backdrop.Transitions = savedBackdropTransitions;
            card.Transitions = savedCardTransitions;
            slide.Transitions = savedSlideTransitions;
            scale.Transitions = savedScaleTransitions;

            backdrop.Opacity = 1;
            card.Opacity = 1;
            slide.Y = 0;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
        }, DispatcherPriority.Render);
    }
}
