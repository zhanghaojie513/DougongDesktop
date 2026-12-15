using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DougongDesktop.Ui.Core.Theme;
using TKCode.Arc;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 把 dsh 的 <see cref="DshTokens"/> 应用到界面。
/// </summary>
/// <remarks>
/// <b>为什么需要这一层</b>：`DshTokens` 只是 <see cref="Color"/> 常量，
/// 界面不读它们就什么也不会变。生成了不接等于没做。
/// <para>
/// <b>与 Arc 主题的关系</b>：Arc 自己有一套 token（`--arc-*`），负责控件内部
/// 的描边、圆角、动效。这两套**不冲突但会打架**——同一个"容器底色"，
/// Arc 用它的 `Surface`，dsh 用 `bg-layer-2`。当前策略是：
/// <list type="bullet">
/// <item>控件内部细节（按钮、输入框、滚动条）交给 Arc，它做得比我们细</item>
/// <item>**页面级底色、侧边栏填充、主区背景**用 dsh 的值，
/// 因为那是"看起来像不像 dsh"最直接的部分</item>
/// </list>
/// 两者色值不同时，以 dsh 为准的那几块会明显更接近 dsh 的观感。
/// 后续可以把 Arc 的 token 也映射过去（Arc 支持 token 覆盖），但那是 P8a 之后的事。
/// </para>
/// </remarks>
public static class DshTheme
{
    /// <summary>当前是否是深色。</summary>
    public static bool IsDark { get; private set; }

    /// <summary>dsh 的页面底色。</summary>
    public static Color PageBackground => IsDark
        ? DshTokens.Dark.DswAliasBgBase
        : DshTokens.Light.DswAliasBgBase;

    /// <summary>主文字色。</summary>
    public static Color LabelPrimary => IsDark
        ? DshTokens.Dark.DswAliasLabelPrimary
        : DshTokens.Light.DswAliasLabelPrimary;

    /// <summary>二级容器的底色（浅色态映射 DSH <c>bg-module-platform</c> 避免与纯白底板平齐）。</summary>
    public static Color Layer2 => IsDark
        ? DshTokens.Dark.DswAliasBgLayer2
        : DshTokens.Light.DswAliasBgModulePlatform;

    /// <summary>三级容器底色（悬停、选中行；浅色态映射 DSH <c>interactive-bg-hover-solid</c> 保证层级可辨）。</summary>
    public static Color Layer3 => IsDark
        ? DshTokens.Dark.DswAliasBgLayer3
        : DshTokens.Light.DswAliasInteractiveBgHoverSolid;

    /// <summary>
    /// 侧边栏填充色（也是 Windows 标题栏的填充色）。
    /// </summary>
    /// <remarks>
    /// <b>标题栏与侧边栏必须同色</b>——dsh 的 <c>AppFrame.module.css</c> 在
    /// <c>[data-windows-titlebar]</c> 下把 <c>.frame::before</c>（标题栏）与
    /// <c>.frame</c> 都设成 <c>var(--dsw-specific-sidebar-fill)</c>。
    /// 两者不同色会在窗口顶部留一条突兀的分界。
    /// </remarks>
    public static Color SidebarFill => IsDark
        ? DshTokens.Dark.DswSpecificSidebarFill
        : DshTokens.Light.DswSpecificSidebarFill;

    /// <summary>抬升态按钮填充（新会话卡片用它）。</summary>
    public static Color ButtonElevatedFill => IsDark
        ? DshTokens.Dark.DswAliasButtonElevatedFill
        : DshTokens.Light.DswAliasButtonElevatedFill;

    /// <summary>次级文字（时间戳、副标题）。</summary>
    public static Color LabelSecondary => IsDark
        ? DshTokens.Dark.DswAliasLabelSecondary
        : DshTokens.Light.DswAliasLabelSecondary;

    /// <summary>第三级文字（比次级更弱：占位、辅助刻度）。</summary>
    /// <remarks>
    /// 轮次导航条的 hover 预览刻度用它（dsh 的 <c>.markPreview::before</c>）。
    /// </remarks>
    public static Color LabelTertiary => IsDark
        ? DshTokens.Dark.DswAliasLabelTertiary
        : DshTokens.Light.DswAliasLabelTertiary;

    /// <summary>最弱说明文字与统计分隔点（dsh 的 <c>--dsw-alias-label-caption</c> / <c>separator-primary</c>）。</summary>
    public static Color LabelCaption => IsDark
        ? DshTokens.Dark.DswAliasLabelCaption
        : DshTokens.Light.DswAliasLabelCaption;

    /// <summary>二级描边（统计弹层标题分隔线等）。</summary>
    public static Color BorderL2 => IsDark
        ? DshTokens.Dark.DswAliasBorderL2
        : DshTokens.Light.DswAliasBorderL2;

    /// <summary>上下文构成图：系统提示词色（随浅/深主题联动 DSH token）。</summary>
    public static Color ChartSystem => IsDark
        ? DshTokens.Dark.DswAliasLabelCaption
        : DshTokens.Light.DswAliasLabelCaption;

    /// <summary>上下文构成图：工具定义色（随浅/深主题联动 DSH token）。</summary>
    public static Color ChartTools => IsDark
        ? DshTokens.Dark.DswAliasStateDonePrimary
        : DshTokens.Light.DswAliasStateDonePrimary;

    /// <summary>上下文构成图：对话消息色（随浅/深主题联动 DSH token）。</summary>
    public static Color ChartMessages => IsDark
        ? DshTokens.Dark.DswAliasBrandPrimaryNewColorprimaryNewColor
        : DshTokens.Light.DswAliasStateBusinessPrimary;

    /// <summary>第三级描边（侧栏与主区的分隔线用它）。</summary>
    public static Color BorderL3 => IsDark
        ? DshTokens.Dark.DswAliasBorderL3
        : DshTokens.Light.DswAliasBorderL3;

    /// <summary>最轻的描边。</summary>
    public static Color BorderL1 => IsDark
        ? DshTokens.Dark.DswAliasBorderL1
        : DshTokens.Light.DswAliasBorderL1;

    /// <summary>第四级描边（最重，用于分隔主区与侧栏）。</summary>
    public static Color BorderL4 => IsDark
        ? DshTokens.Dark.DswAliasBorderL4
        : DshTokens.Light.DswAliasBorderL4;

    /// <summary>品牌主色。</summary>
    public static Color BrandPrimary => IsDark
        ? DshTokens.Dark.DswAliasBrandPrimary
        : DshTokens.Light.DswAliasBrandPrimary;

    /// <summary>交互强调色（浅色 #4176E6 / 深色 #7AAAFF，区别于黑白中性的 BrandPrimary）。</summary>
    public static Color Accent => IsDark
        ? DshTokens.Dark.DswAliasStateBusinessPrimary
        : DshTokens.Light.DswAliasStateBusinessPrimary;

    /// <summary>成功语义色（高对比度，适配浅色与深色）。</summary>
    public static Color Success => IsDark
        ? DshTokens.Dark.DswAliasFileDiffAddedMarker
        : DshTokens.Light.DswAliasFileDiffAddedMarker;

    /// <summary>错误色（dsh 叫 state-error-primary，不叫 danger）。</summary>
    public static Color Danger => IsDark
        ? DshTokens.Dark.DswAliasStateErrorPrimary
        : DshTokens.Light.DswAliasStateErrorPrimary;

    /// <summary>警告色（dsh 叫 state-warn-primary，用于图标/描边）。</summary>
    public static Color Warning => IsDark
        ? DshTokens.Dark.DswAliasStateWarnPrimary
        : DshTokens.Light.DswAliasStateWarnPrimary;

    /// <summary>警告文字色（浅色走 DswAliasStateWarnLabel，比 WarnPrimary 对比度更高）。</summary>
    public static Color WarningText => IsDark
        ? DshTokens.Dark.DswAliasStateWarnPrimary
        : DshTokens.Light.DswAliasStateWarnLabel;

    /// <summary>代码/文件 diff 新增行底色。</summary>
    public static Color DiffAddedBg => IsDark
        ? DshTokens.Dark.DswAliasCodeDiffAdded
        : DshTokens.Light.DswAliasCodeDiffAdded;

    /// <summary>代码/文件 diff 删除行底色。</summary>
    public static Color DiffDeletedBg => IsDark
        ? DshTokens.Dark.DswAliasCodeDiffDeleted
        : DshTokens.Light.DswAliasCodeDiffDeleted;

    /// <summary>悬停交互底色（深浅主题均可见，替代写死的半透明黑）。</summary>
    public static Color InteractiveHover => IsDark
        ? DshTokens.Dark.DswAliasInteractiveBgHover
        : DshTokens.Light.DswAliasInteractiveBgHover;

    /// <summary>激活交互底色。</summary>
    public static Color InteractiveActive => IsDark
        ? DshTokens.Dark.DswAliasInteractiveBgActive
        : DshTokens.Light.DswAliasInteractiveBgActive;

    /// <summary>统一模态弹窗半透明遮罩色（走 DSH <c>bg-mask-1</c> token，深浅模式自适应）。</summary>
    public static Color OverlayScrim => IsDark
        ? DshTokens.Dark.DswAliasBgMask1
        : DshTokens.Light.DswAliasBgMask1;

    /// <summary>图片灯箱预览遮罩色（走 DSH <c>bg-mask-photo</c> / <c>bg-mask-3</c> token）。</summary>
    public static Color LightboxScrim => IsDark
        ? DshTokens.Dark.DswAliasBgMaskPhoto
        : DshTokens.Light.DswAliasBgMask3;

    /// <summary>悬浮控件/气泡标准投影（回到底部钮、Toast、菜单）。</summary>
    public static BoxShadows FloatingShadow => new(
        new BoxShadow
        {
            OffsetX = 0,
            OffsetY = 5,
            Blur = 16,
            Spread = -2,
            Color = WithAlpha(Colors.Black, IsDark ? (byte)110 : (byte)32),
        },
        [
            new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 1,
                Blur = 3,
                Spread = 0,
                Color = WithAlpha(Colors.Black, IsDark ? (byte)64 : (byte)16),
            },
        ]);

    /// <summary>居中模态弹窗双层投影。</summary>
    public static BoxShadows ModalShadow => new(
        new BoxShadow
        {
            OffsetX = 0,
            OffsetY = 14,
            Blur = 38,
            Spread = -4,
            Color = WithAlpha(Colors.Black, IsDark ? (byte)140 : (byte)52),
        },
        [
            new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 2,
                Blur = 8,
                Spread = 0,
                Color = WithAlpha(Colors.Black, IsDark ? (byte)70 : (byte)20),
            },
        ]);

    /// <summary>
    /// 等宽字体（代码、路径、工具输出）。
    /// </summary>
    /// <remarks>
    /// <b>首选内嵌的 Geist Mono</b>（<c>WithArcFonts()</c> 已注册
    /// <c>GeistMonoFontCollection</c>），它随包分发，Windows/macOS/Linux 字形一致。
    /// <para>
    /// <b>不要写死 Consolas</b>：那是 Windows 自带字体，macOS 上不存在、
    /// Linux 上通常也没有，会静默回退到系统 monospace——三个平台三种字形，
    /// 而且回退后行宽会变，等宽对齐的键值预览会错位。
    /// 原来 4 处都写的是 <c>"Geist Mono, Consolas, monospace"</c>，
    /// 在 Windows 上看不出问题（Geist 命中），到 Mac 上才暴露。
    /// </para>
    /// </remarks>
    public static FontFamily MonoFont { get; } =
        new("fonts:GeistMono, Geist Mono, Menlo, monospace");

    /// <summary>
    /// 把某个 token 色降成半透明底色，用于"低强度的状态提示"。
    /// </summary>
    /// <remarks>
    /// <b>为什么在代码里算而不是新建一堆 token</b>：dsh 确实有
    /// <c>state-warn-tertiary</c> 这类"浅底"档，但它只覆盖警告色。
    /// 错误/中性没有对应档，而我们需要的只是"同一个色降透明度"。
    /// 按 token 派生能保证深浅主题自动跟随——手写 <c>FromArgb</c>
    /// 做不到这一点，那正是它出问题的原因。
    /// </remarks>
    public static Color WithAlpha(Color color, byte alpha) =>
        Color.FromArgb(alpha, color.R, color.G, color.B);

    /// <summary>
    /// 用户消息气泡底色。
    /// </summary>
    /// <remarks>
    /// 出处 dsh <c>UserMessageBubble.module.css:3</c> 用
    /// <c>--dsw-specific-bubble</c>，它指向浅色主题的
    /// <c>rgb(237,243,254)</c>（淡蓝）与深色主题的 <c>rgb(44,44,46)</c>。
    /// <para>
    /// <b>这里原来写的是手调的淡绿 <c>Color.FromArgb(18,47,111,94)</c></b>——
    /// 一个 token 表里本来就有、却绕过它自己配的颜色。
    /// 淡绿既不属于 dsh 的任何一档，也没有在任何主题下算过对比度。
    /// 这正是"token 表存在的意义"，绕过去等于白建。
    /// </para>
    /// </remarks>
    /// <summary>用户消息气泡底色。</summary>
    public static Color Bubble => IsDark
        ? DshTokens.Dark.DswSpecificBubble
        : DshTokens.Light.DswSpecificBubble;

    /// <summary>文本选中高亮底色（供 SelectableTextBlock / TextBox 共享，浅/深色自适应）。</summary>
    public static Color SelectionFill => IsDark
        ? WithAlpha(Accent, 96)
        : WithAlpha(Accent, 72);

    private static Application? _initializedApp;

    /// <summary>
    /// 按系统主题初始化，并挂上跟随变化的监听（幂等，重复调用不会叠加事件）。
    /// </summary>
    /// <remarks>
    /// <b>跟随 <c>RequestedThemeVariant</c> 而不是自己读注册表</b>：
    /// Avalonia 已经在跨平台地解析"系统当前是深色还是浅色"，
    /// 自己再读一遍会得到两套可能不一致的判断。
    /// </remarks>
    public static void Initialize(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);

        IsDark = app.ActualThemeVariant == ThemeVariant.Dark;
        if (ReferenceEquals(_initializedApp, app)) return;

        if (_initializedApp is { } prev)
            prev.ActualThemeVariantChanged -= OnActualThemeVariantChanged;

        _initializedApp = app;
        app.ActualThemeVariantChanged += OnActualThemeVariantChanged;
    }

    private static void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        var app = sender as Application ?? _initializedApp ?? Application.Current;
        var dark = app?.ActualThemeVariant == ThemeVariant.Dark;
        if (dark == IsDark) return;
        IsDark = dark;
        Updated?.Invoke();
    }

    /// <summary>
    /// 切换外观模式（<c>"system"</c> / <c>"light"</c> / <c>"dark"</c>），同步驱动 Arc 与 dsh token。
    /// </summary>
    public static void ApplyAppearance(string? mode)
    {
        var appearance = mode?.Trim().ToLowerInvariant() switch
        {
            "light" => ArcAppearance.Light,
            "dark" => ArcAppearance.Dark,
            _ => ArcAppearance.System,
        };

        ArcTheme.Apply(t => t.Appearance(appearance));

        var app = _initializedApp ?? Application.Current;
        var dark = appearance switch
        {
            ArcAppearance.Dark => true,
            ArcAppearance.Light => false,
            _ => app?.ActualThemeVariant == ThemeVariant.Dark,
        };

        if (dark != IsDark)
        {
            IsDark = dark;
            Updated?.Invoke();
        }
    }

    /// <summary>主题变化的通知。界面重建时订阅它。</summary>
    public static event Action? Updated;

    /// <summary>转成画刷。每次调用都新建——颜色值会随主题变，缓存反而要失效逻辑。</summary>
    public static IBrush Brush(Color color) => new SolidColorBrush(color);

    /// <summary>
    /// 将控件的任意主题刷新逻辑绑定到 <see cref="Updated"/>，随视觉树挂载自动订阅/卸载，避免内存泄漏。
    /// </summary>
    public static void Bind(Visual target, Action apply)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(apply);

        apply();
        var subscribed = false;

        void Subscribe()
        {
            if (subscribed) return;
            subscribed = true;
            Updated += apply;
        }

        void Unsubscribe()
        {
            if (!subscribed) return;
            subscribed = false;
            Updated -= apply;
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

    /// <summary>
    /// 将控件的画刷属性响应式绑定到 <see cref="DshTheme"/> 语义色，浅/深主题切换时自动重绘。
    /// </summary>
    public static void Bind(
        Visual target,
        AvaloniaProperty<IBrush?> property,
        Func<Color> colorSelector) =>
        Bind(target, () => target.SetValue(property, Brush(colorSelector())));
}
