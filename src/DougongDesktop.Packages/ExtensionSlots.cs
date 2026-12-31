namespace DougongDesktop.Ui.Core;

/// <summary>
/// 占位者的来源。
/// </summary>
/// <remarks>
/// <b>为什么用"来源"而不是"标记"区分内置与第三方</b>：优先级数值（100 段 = 内置）
/// 只是约定，任何代码都能写 100 冒充内置。来源是注册时由调用方声明的结构信息，
/// 保留 key 的访问控制才有依据。
/// <para>
/// 参考 dsh：它的内置组合包不是"特殊类型"，而是**从安装目录解析**的普通包——
/// 用解析位置区分来源，而不是给包打标记。我们这里对应地由加载器声明来源：
/// 内置模块由 App 注册时标 <see cref="BuiltIn"/>，P3b 的外部程序集标 <see cref="Installed"/>。
/// </para>
/// </remarks>
public enum SlotOccupantOrigin
{
    /// <summary>随产品发布的内置模块。</summary>
    BuiltIn,

    /// <summary>第三方安装的 UI 插件。</summary>
    Installed,
}

/// <summary>保留的 slot key。</summary>
public static class ReservedSlots
{
    public const string Main = "main";

    /// <summary>
    /// 会话界面。
    /// </summary>
    /// <remarks>
    /// <b>语义是"内置专用"，不是"谁都别用"</b>。第一版把这条写成注册时一律拒绝，
    /// 结果内置实现自己都注册不进去，App 启动直接抛异常。
    /// <para>
    /// 正确语义：内置实现可以注册，**外部 UI 插件不能覆盖它**（用 priority 也不行）。
    /// 占用它会让人切走后丢掉会话上下文——那个代价由内置实现承担是合理的，
    /// 交给第三方则不可接受。
    /// </para>
    /// <para>
    /// 实现放在加载器那层（P3b 判断插件来源），不在注册表这层——
    /// 注册表不知道谁在调它。
    /// </para>
    /// </remarks>
    public const string Conversation = "conversation";

    public const string Sidebar = "shell.leading";
    public const string RightBar = "shell.trailing";
    public const string RightDockTabs = "rightdock.tabs";
    public const string Bottom = "shell.bottom";
    public const string Overlay = "shell.overlay";
}
