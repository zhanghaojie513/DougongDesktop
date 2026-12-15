using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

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

    /// <summary>将控件的动效配置绑定到 <see cref="ReducedMotionChanged"/>，随视觉树挂载自动订阅/卸载。</summary>
    public static void BindReducedMotion(Visual target, Action apply)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(apply);

        apply();
        var subscribed = false;

        void Subscribe()
        {
            if (subscribed) return;
            subscribed = true;
            ReducedMotionChanged += apply;
        }

        void Unsubscribe()
        {
            if (!subscribed) return;
            subscribed = false;
            ReducedMotionChanged -= apply;
        }

        if (target.IsAttachedToVisualTree())
            Subscribe();

        target.AttachedToVisualTree += (_, _) =>
        {
            apply();
            Subscribe();
        };
        target.DetachedFromVisualTree += (_, _) => Unsubscribe();
    }

    /// <summary>为按钮/行表面挂载轻快的背景与描边过渡（95ms），替代生硬瞬切，并实时响应减弱动效切换。</summary>
    public static void AttachHoverSurfaceTransition(Visual target, bool includeBorder = false)
    {
        BrushTransition? bgTransition = null;
        BrushTransition? borderTransition = null;

        void Apply()
        {
            var dur = Effective(Fast);
            var list = target.Transitions;
            if (bgTransition is not null) list?.Remove(bgTransition);
            if (borderTransition is not null) list?.Remove(borderTransition);
            bgTransition = null;
            borderTransition = null;

            if (dur <= TimeSpan.Zero) return;

            list ??= new Transitions();
            if (target is Border)
            {
                bgTransition = new BrushTransition { Property = Border.BackgroundProperty, Duration = dur, Easing = EaseOut() };
                list.Add(bgTransition);
                if (includeBorder)
                {
                    borderTransition = new BrushTransition { Property = Border.BorderBrushProperty, Duration = dur, Easing = EaseOut() };
                    list.Add(borderTransition);
                }
            }
            else if (target is TemplatedControl)
            {
                bgTransition = new BrushTransition { Property = TemplatedControl.BackgroundProperty, Duration = dur, Easing = EaseOut() };
                list.Add(bgTransition);
                if (includeBorder)
                {
                    borderTransition = new BrushTransition { Property = TemplatedControl.BorderBrushProperty, Duration = dur, Easing = EaseOut() };
                    list.Add(borderTransition);
                }
            }
            target.Transitions = list;
        }

        BindReducedMotion(target, Apply);
    }

    /// <summary>为任意视觉元素挂载平滑透明度过渡，并实时响应减弱动效切换。</summary>
    public static void AttachOpacityTransition(Visual target, TimeSpan? duration = null)
    {
        var baseDur = duration ?? Standard;
        DoubleTransition? opacityTransition = null;

        void Apply()
        {
            var dur = Effective(baseDur);
            var list = target.Transitions;
            if (opacityTransition is not null) list?.Remove(opacityTransition);
            opacityTransition = null;

            if (dur <= TimeSpan.Zero) return;

            list ??= new Transitions();
            opacityTransition = new DoubleTransition { Property = Visual.OpacityProperty, Duration = dur, Easing = EaseOut() };
            list.Add(opacityTransition);
            target.Transitions = list;
        }

        BindReducedMotion(target, Apply);
    }

    /// <summary>为折叠指示箭头挂载平滑旋转（0° ↔ 90° 或 0° ↔ 180°），并实时响应减弱动效切换。</summary>
    public static RotateTransform AttachChevronRotation(Visual chevron, double initialAngle = 0)
    {
        var rotate = new RotateTransform(initialAngle);
        chevron.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        chevron.RenderTransform = rotate;

        void Apply()
        {
            var dur = Effective(Standard);
            rotate.Transitions = dur <= TimeSpan.Zero
                ? null
                :
                [
                    new DoubleTransition
                    {
                        Property = RotateTransform.AngleProperty,
                        Duration = dur,
                        Easing = EaseInOut(),
                    },
                ];
        }

        BindReducedMotion(chevron, Apply);
        return rotate;
    }

    private static void ConfigureModalTransitions(
        Border backdrop,
        Border card,
        TranslateTransform slide,
        ScaleTransform scale,
        int backdropMs,
        int cardMs)
    {
        if (_reducedMotion)
        {
            backdrop.Transitions = null;
            card.Transitions = null;
            slide.Transitions = null;
            scale.Transitions = null;
            return;
        }

        backdrop.Transitions =
        [
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(backdropMs), Easing = EaseOut() },
        ];
        card.Transitions =
        [
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(cardMs), Easing = EaseOut() },
        ];
        slide.Transitions =
        [
            new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(cardMs), Easing = EaseOut() },
        ];
        scale.Transitions =
        [
            new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(cardMs), Easing = EaseOut() },
            new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = TimeSpan.FromMilliseconds(cardMs), Easing = EaseOut() },
        ];
    }

    /// <summary>为模态弹窗遮罩与卡片准备平滑入场（遮罩淡入 + 卡片轻缩放上浮）。</summary>
    public static (TranslateTransform Slide, ScaleTransform Scale) PrepareModalEntrance(Border backdrop, Border card)
    {
        var slide = new TranslateTransform(0, 0);
        var scale = new ScaleTransform(1, 1);

        ConfigureModalTransitions(backdrop, card, slide, scale, backdropMs: 140, cardMs: 180);

        card.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        card.RenderTransform = new TransformGroup { Children = { scale, slide } };
        return (slide, scale);
    }

    /// <summary>触发模态弹窗入场过渡（减弱动效模式下直接落定终态）。</summary>
    public static void PlayModalEntrance(Border backdrop, Border card, TranslateTransform slide, ScaleTransform scale)
    {
        if (_reducedMotion)
        {
            ConfigureModalTransitions(backdrop, card, slide, scale, backdropMs: 0, cardMs: 0);
            backdrop.Opacity = 1;
            card.Opacity = 1;
            slide.Y = 0;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            return;
        }

        // 先无过渡设置起始帧，下一帧再装回过渡触发目标态插值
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
            ConfigureModalTransitions(backdrop, card, slide, scale, backdropMs: 140, cardMs: 180);

            backdrop.Opacity = 1;
            card.Opacity = 1;
            slide.Y = 0;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
        }, DispatcherPriority.Render);
    }

    /// <summary>触发模态弹窗退场过渡（减弱动效或未挂视觉树时立即同步回调，避免阻塞无头测试）。</summary>
    public static void PlayModalExit(
        Border backdrop,
        Border card,
        TranslateTransform slide,
        ScaleTransform scale,
        Action onComplete)
    {
        ArgumentNullException.ThrowIfNull(onComplete);

        if (_reducedMotion || !backdrop.IsAttachedToVisualTree())
        {
            ConfigureModalTransitions(backdrop, card, slide, scale, backdropMs: 0, cardMs: 0);
            backdrop.Opacity = 0;
            card.Opacity = 0;
            slide.Y = 6;
            scale.ScaleX = 0.97;
            scale.ScaleY = 0.97;
            onComplete();
            return;
        }

        ConfigureModalTransitions(backdrop, card, slide, scale, backdropMs: 120, cardMs: 140);
        backdrop.Opacity = 0;
        card.Opacity = 0;
        slide.Y = 6;
        scale.ScaleX = 0.97;
        scale.ScaleY = 0.97;

        var completed = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(145) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (completed) return;
            completed = true;
            onComplete();
        };
        timer.Start();
    }
}
