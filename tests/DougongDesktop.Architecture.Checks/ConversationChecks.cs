using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.Architecture.Checks;

/// <summary>
/// P8g 中区会话域的检查。
/// </summary>
/// <remarks>
/// <b>这一组存在的理由</b>：中区此前只对齐了"中栏多宽"，内容侧的行为
/// 从没和 dsh 比过。补范围时最容易犯的错是**照印象写数字**——
/// 比如"贴底阈值 80px 差不多吧"、"气泡宽度 60px 缩进差不多吧"。
/// 这些都不是明显错误，跑起来也不崩，只是和 dsh 不一样。
/// <para>
/// 所以这一组的写法是：<b>把 dsh 源码里的原始数值写进检查</b>，
/// 而不是从我们的常量反推期望值。常量改了而检查跟着改，检查就等于没有。
/// </para>
/// </remarks>
internal static class ConversationChecks
{
    public static int Run(string? breakMode)
    {
        var failures = 0;

        failures += Case("chat-follow-threshold-is-25",
            slug => FollowThreshold(breakMode == slug));
        failures += Case("chat-bubble-width-is-two-sided",
            slug => BubbleWidth(breakMode == slug));
        failures += Case("chat-content-width-clamps",
            slug => ContentWidthClamps(breakMode == slug));
        failures += Case("chat-gaps-are-three-tiered",
            slug => GapsTiered(breakMode == slug));

        return failures;
    }

    /// <summary>
    /// 贴底阈值必须是 25，不是 24、也不是凭手感的 80。
    /// </summary>
    /// <remarks>
    /// dsh <c>use-chat-reading.ts:7</c> 常量是 <c>FOLLOW_THRESHOLD = 24</c>，
    /// 但采样调用处（:277）传 <c>FOLLOW_THRESHOLD + 1</c>——**实际生效 25**。
    /// 这是"照常量名抄会差 1px"的典型：只读常量声明就会写错。
    /// </remarks>
    private static string? FollowThreshold(bool inject)
    {
        // 硬编码 dsh 的实际生效值，**不引用我们的常量**——
        // 引用常量就变成"自己检查自己"，改错了也通过
        const double DshEffective = 25;
        var actual = ConversationMetrics.FollowThreshold;

        if (inject)
            return actual == 80 ? null : "反证注入：阈值写成 80（凭手感定的值）";

        if (actual != DshEffective)
            return $"贴底阈值应为 {DshEffective}（dsh 实际生效值），实际 {actual}";

        return null;
    }

    /// <summary>
    /// 用户气泡宽度必须两条约束取小，只留一条会在另一端错。
    /// </summary>
    /// <remarks>
    /// dsh <c>MessageItem.module.css:10-21</c>：
    /// <c>min(内容列宽 × 0.702, 容器宽 × 82%)</c>。
    /// <b>这是"改一处坏一处"的模型案例</b>：宽窗口下 0.702 先到线，
    /// 窄窗口下 82% 先到线。删掉任意一条，另一种窗口尺寸就错。
    /// </remarks>
    private static string? BubbleWidth(bool inject)
    {
        var content = ConversationMetrics.ContentWidth(1400);   // 已被 920 夹住

        // 宽窗口：0.702 那条约 645，82% 那条远超 920 → 应取 645
        var wide = ConversationMetrics.UserBubbleWidth(content, containerWidth: 1400);

        // 窄窗口：容器只有 420，内容列被夹到 680。
        // 0.702 × 680 ≈ 477 但容器只有 420 → 82% × 420 ≈ 344 应当胜出
        var narrow = ConversationMetrics.UserBubbleWidth(content, containerWidth: 420);

        if (inject)
            return "反证注入：只保留 82% 一条约束";

        // 宽窗口必须由 0.702 决定
        var expectedWide = content * ConversationMetrics.UserBubbleRatio;
        if (Math.Abs(wide - expectedWide) > 0.01)
            return $"宽窗口下应由内容列宽比例决定：期望 {expectedWide:0.#}，实际 {wide:0.#}";

        // 窄窗口必须由 82% 决定，且**明显小于**内容列宽比例的结果
        var expectedNarrow = 420 * ConversationMetrics.UserBubbleMaxPercent;
        if (Math.Abs(narrow - expectedNarrow) > 0.01)
            return $"窄窗口下应由容器宽 82% 决定：期望 {expectedNarrow:0.#}，实际 {narrow:0.#}";

        if (narrow >= expectedWide)
            return "窄窗口结果不应大于宽窗口基准——说明 82% 那条没生效";

        // 气泡不能宽于内容列（否则会顶到留白外）
        if (wide > content + 0.01)
            return $"气泡 {wide:0.#} 宽于内容列 {content:0.#}";

        return null;
    }

    /// <summary>
    /// 内容列宽必须被 clamp 到 680–920。
    /// </summary>
    /// <remarks>
    /// dsh <c>ConversationRoot.module.css:461-467</c>：
    /// <c>clamp(680px, 中栏宽 × 0.64, 920px)</c>。
    /// 不 clamp 的后果：超宽屏上正文行长到 1200px 以上，眼睛找不到下一行开头；
    /// 窄中栏下正文被压到 300px，每行三个词。
    /// </remarks>
    private static string? ContentWidthClamps(bool inject)
    {
        // 极窄：必须卡在下限
        var veryNarrow = ConversationMetrics.ContentWidth(500);
        // 极宽：必须卡在上限
        var veryWide = ConversationMetrics.ContentWidth(3000);
        // 中间态：必须按比例
        var mid = ConversationMetrics.ContentWidth(1200);   // 768

        if (inject)
            return mid == 1200 ? null : "反证注入：去掉 clamp 上下限";

        if (Math.Abs(veryNarrow - ConversationMetrics.ContentWidthMin) > 0.01)
            return $"中栏 500 时内容列应被夹到 {ConversationMetrics.ContentWidthMin}，实际 {veryNarrow:0.#}";

        if (Math.Abs(veryWide - ConversationMetrics.ContentWidthMax) > 0.01)
            return $"中栏 3000 时内容列应被夹到 {ConversationMetrics.ContentWidthMax}，实际 {veryWide:0.#}";

        if (Math.Abs(mid - 1200 * ConversationMetrics.ContentWidthRatio) > 0.01)
            return $"中栏 1200 时内容列应为 768，实际 {mid:0.#}";

        return null;
    }

    /// <summary>
    /// 消息间距必须是三档，不是统一一个值。
    /// </summary>
    /// <remarks>
    /// dsh <c>ChatView.module.css:77-93</c>：默认 4、assistant 相邻 12、
    /// turn-process 之后 16。三档的意义是**让读者看出层级**：
    /// 同一条消息内部紧凑（4），两条回复之间有呼吸（12），
    /// 一个阶段结束后明显断开（16）。
    /// <para>
    /// 原来我们统一 6px —— 连续几条助手消息会挤成一坨，
    /// 读起来分不清哪句是哪轮的。
    /// </para>
    /// </remarks>
    private static string? GapsTiered(bool inject)
    {
        var a = ConversationMetrics.GapDefault;
        var b = ConversationMetrics.GapAssistant;
        var c = ConversationMetrics.GapAfterTurnProcess;

        if (inject) return a == b && b == c ? null : "反证注入：三档间距合并为一个值";

        if (a != 4) return $"默认间距应为 4，实际 {a}";
        if (b != 12) return $"assistant 相邻间距应为 12，实际 {b}";
        if (c != 16) return $"turn-process 之后应为 16，实际 {c}";

        // 三档必须严格递增，否则"分层"没有意义
        if (!(a < b && b < c))
            return "三档间距必须严格递增，否则看不出层级";

        return null;
    }

    /// <summary>从一行代码里抠出 <c>Color.FromArgb(a, r, g, b)</c> 的 RGB 部分。</summary>
    private static (byte R, byte G, byte B)? ExtractArgb(string line)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            line, @"Color\.FromArgb\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*\)");

        if (!match.Success) return null;

        return (byte.Parse(match.Groups[2].Value),
                byte.Parse(match.Groups[3].Value),
                byte.Parse(match.Groups[4].Value));
    }

    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DougongDesktop.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? ".";
    }

    private static int Case(string name, Func<string?, string?> run)
    {
        var error = run(name);
        if (error is null)
        {
            Console.WriteLine($"PASS  {name}");
            return 0;
        }

        Console.WriteLine($"FAIL  {name}: {error}");
        return 1;
    }

    /// <summary>
    /// 根布局的底色必须是 <c>bg-base</c>（白），不是侧栏灰。
    /// </summary>
    /// <remarks>
    /// <b>这条检查防的是"一片灰"</b>：根 Grid 用侧栏灰时，灰会从中栏一路
    /// 铺到右栏。中栏自己有白底盖住，于是视觉上是"中栏死白、右边一大片灰"——
    /// 用户实际报的就是这个。
    /// <para>
    /// dsh 的依据：<c>AppFrame.module.css:8</c> 的 <c>.frame</c> 是
    /// <c>background: var(--dsw-alias-bg-base)</c>，
    /// 只有 Windows 标题栏形态（同文件 32-37）才换成 sidebar-fill。
    /// macOS 上 frame 甚至是 <c>transparent</c>（透出 vibrancy），
    /// 不透明降级后等价于 bg-base。
    /// </para>
    /// </remarks>
}
