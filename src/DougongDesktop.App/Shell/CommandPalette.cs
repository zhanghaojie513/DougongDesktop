using Avalonia;
using Avalonia.Input;
using DougongDesktop.App.Services;
using DougongDesktop.Ui.Core;
using TKCode.Arc;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 命令面板（Cmd/Ctrl+K）。
/// </summary>
/// <remarks>
/// <b>用 Arc 的 <see cref="CommandPaletteDialog"/> 而不是自建</b>：它已经处理了
/// Cmd 与 Ctrl 的平台差异、Esc 逐级清除（先清查询再关闭）、上下键共享高亮、
/// 结果分组与空态文案。自建这些细节至少要两百行，而且做不到一致的手感。
/// <para>
/// <b>它注册进 overlay slot，不是挂在窗口上</b>：这样第三方 UI 插件可以注册
/// 自己的命令面板并给出更小的 priority 顶掉内置的，与侧边栏同理。
/// 命令清单本身也在注册时一次性给定——面板不知道命令从哪来。
/// </para>
/// </remarks>
public static class CommandPaletteModule
{
    /// <summary>命令的 Id 前缀，便于从选中结果里分辨来源。</summary>
    public const string NewSession = "conv.new";
    public const string OpenSettings = "app.settings";
    public const string OpenPlugins = "app.plugins";
    public const string OpenTasks = "app.tasks";
    public const string ToggleSidebar = "view.toggle-sidebar";
    public const string ToggleRightbar = "view.toggle-rightbar";
    public const string ThemeLight = "theme.light";
    public const string ThemeDark = "theme.dark";
    public const string ThemeSystem = "theme.system";
    public const string ToggleReducedMotion = "a11y.toggle-reduced-motion";
    public const string CopySessionMarkdown = "conv.copy-markdown";
    public const string ExportSessionLog = "conv.export-log";

    /// <summary>
    /// 构建面板。
    /// </summary>
    /// <param name="sessions">会话列表；为 null 表示引擎没连上，只放全局命令。</param>
    /// <param name="onRun">命令执行回调，参数是命令 Id。</param>
    /// <param name="workspaces">最近工作区目录列表（可选），支持在命令面板中一键切换工作区。</param>
    public static CommandPaletteDialog Build(
        IReadOnlyList<SessionSummary>? sessions,
        Action<string> onRun,
        IReadOnlyList<string>? workspaces = null)
    {
        var dialog = new CommandPaletteDialog
        {
            PlaceholderText = "搜索命令、工作区或会话",
            EmptyTitle = "没有匹配的命令",
            EmptyDescription = "试试「新建」「设置」「外观」「导出」或会话标题的前几个字",
            IsShortcutEnabled = true,      // Cmd+K / Ctrl+K 在任何位置都聚焦
            CloseOnSelect = true,
            CloseOnEscape = true,
            CloseOnOutsidePress = true,
            PanelTopRatio = 0.18,          // 偏上：留出下方结果列表的空间
        };

        var mod = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
        var items = new List<CommandPaletteItem>
        {
            // 全局命令排在最前：它们是"任何上下文下都该能找到"的
            new()
            {
                Id = NewSession,
                Label = "新建会话",
                Group = "会话",
                Keywords = ["new", "chat", "新", "建"],
                Shortcut = $"{mod}N",
            },
            new()
            {
                Id = CopySessionMarkdown,
                Label = "复制当前会话为 Markdown",
                Group = "会话",
                Keywords = ["copy", "markdown", "md", "复制", "导出"],
            },
            new()
            {
                Id = ExportSessionLog,
                Label = "下载当前 Session 日志",
                Group = "会话",
                Keywords = ["export", "log", "zip", "下载", "日志"],
            },
            new()
            {
                Id = OpenSettings,
                Label = "打开设置",
                Group = "导航",
                Keywords = ["settings", "配置", "provider", "提供商"],
                Shortcut = $"{mod},",
            },
            new()
            {
                Id = OpenPlugins,
                Label = "打开插件",
                Group = "导航",
                Keywords = ["plugins", "扩展", "extension"],
            },
            new()
            {
                Id = OpenTasks,
                Label = "打开自动化任务",
                Group = "导航",
                Keywords = ["tasks", "cron", "schedule", "定时", "自动"],
            },
            new()
            {
                Id = ToggleSidebar,
                Label = "折叠/展开侧边栏",
                Group = "视图",
                Keywords = ["sidebar", "侧栏", "收起"],
                Shortcut = $"{mod}B",
            },
            new()
            {
                Id = ToggleRightbar,
                Label = "折叠/展开右侧工作台",
                Group = "视图",
                Keywords = ["rightbar", "dock", "右栏", "文件", "终端"],
                Shortcut = $"{mod}\\",
            },
            new()
            {
                Id = ThemeLight,
                Label = "外观：浅色模式",
                Group = "外观",
                Keywords = ["theme", "light", "浅色", "亮色"],
            },
            new()
            {
                Id = ThemeDark,
                Label = "外观：深色模式",
                Group = "外观",
                Keywords = ["theme", "dark", "深色", "暗黑"],
            },
            new()
            {
                Id = ThemeSystem,
                Label = "外观：跟随系统",
                Group = "外观",
                Keywords = ["theme", "system", "auto", "系统"],
            },
        };

        var reducedMotionItem = new CommandPaletteItem
        {
            Id = ToggleReducedMotion,
            Label = DshMotion.ReducedMotion ? "恢复界面动效" : "开启减弱动效",
            Group = "外观",
            Keywords = ["motion", "animation", "reduced", "动效", "动画"],
        };
        items.Add(reducedMotionItem);
        DshMotion.BindReducedMotion(dialog, () =>
            reducedMotionItem.Label = DshMotion.ReducedMotion ? "恢复界面动效" : "开启减弱动效");

        if (workspaces is { Count: > 0 })
        {
            foreach (var ws in workspaces)
            {
                if (string.IsNullOrWhiteSpace(ws)) continue;
                var name = Path.GetFileName(ws.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(name)) name = ws;
                items.Add(new CommandPaletteItem
                {
                    Id = "workspace:" + ws,
                    Label = $"切换工作区：{name}",
                    Description = ws,
                    Group = "工作区",
                    Keywords = ["workspace", "folder", "项目", "目录", name, ws],
                });
            }
        }

        // 会话条目：切换会话是命令面板最常用的用途，
        // 不放进来用户就得回到侧边栏逐个找。
        if (sessions is { Count: > 0 })
        {
            foreach (var s in sessions)
            {
                items.Add(new CommandPaletteItem
                {
                    Id = "session:" + s.Id,
                    Label = string.IsNullOrWhiteSpace(s.Title) ? s.Id : s.Title,
                    Description = s.UpdatedAt.ToLocalTime().ToString("MM-dd HH:mm"),
                    Group = "会话",
                    Keywords = [s.Id],
                });
            }
        }

        dialog.ItemsSource = items;

        // `ItemSelected` 在 Arc 1.1.0 弃用，替代者是 `ItemInvoked`。
        // 弃用说明写的是"It is raised together with ItemInvoked"——
        // 即两者同时触发，所以换掉不会让回调跑两次，也不会漏掉。
        dialog.ItemInvoked += (_, e) =>
        {
            if (e.Item?.Id is { Length: > 0 } id) onRun(id);
        };

        return dialog;
    }

    /// <summary>
    /// 把面板包成 overlay 占位者。
    /// </summary>
    /// <remarks>
    /// <b>overlay 的 ItemsControl 设了 <c>IsHitTestVisible=false</c></b>（见
    /// <c>AppShell</c> 注释：普通浮层不该吃掉点击）。命令面板是交互控件，
    /// 所以外面必须再包一层可命中的容器，否则点不进去——这类问题
    /// 在 dump 里表现为"尺寸全对但点不动"。
    /// </remarks>
    public static Avalonia.Controls.Control AsOverlay(CommandPaletteDialog dialog)
    {
        // 面板自身只在打开时显示，容器始终透明、不吃点击
        return new Avalonia.Controls.Panel
        {
            Children = { dialog },
            Background = null,
            IsHitTestVisible = true,
        };
    }
}
