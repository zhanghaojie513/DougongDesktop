using AwAUI.UI;
using AwA.Arc;
using DougongDesktop.Presentation;

namespace DougongDesktop.AwAFrontend;

public partial class ConversationWorkspacePage
{
    private readonly State<bool> _palette = new(false);
    private readonly ToastStore _notices = new();
    private Element? _paletteOrigin;
    private static string ModifierLabel => ArcPlatformShortcuts.IsApplePlatform ? ArcPlatformShortcuts.PrimaryModifierLabel() : ArcPlatformShortcuts.PrimaryModifierLabel() + "+";
    private static string PaletteLabel => $"命令 {ModifierLabel}K";

    private void OpenPalette()
    {
        if (Panel != 0 || _renaming != null || Active?.Slot == DougongDesktop.Ui.Core.ReservedSlots.Overlay) return;
        _paletteOrigin = Root?.FocusManager.FocusedElement;
        _notices.Clear();
        _palette.Value = true;
    }

    private void ClosePalette() => _palette.Value = false;
    private void RestorePaletteFocus()
    {
        var origin = _paletteOrigin;
        _paletteOrigin = null;
        Root?.RequestAfterLayout(() =>
        {
            if (!IsMounted || _palette.Peek() || Panel != 0 || Model.Opening || Active != null || HasBlockingOverlay) return;
            if (origin is { IsAttached: true, IsFocusable: true } && origin.GetBoundingClientRect().Width > 0 && origin.Focus()) return;
            _composer?.FocusInput();
        });
    }

    private IEnumerable<PaletteEntry> PaletteEntries()
    {
        if (Model.CanStartSession)
            yield return new("新建会话", "会话", "new chat", NewSession, ModifierLabel + "N");
        if (Model.Current != null && !Model.Opening)
        {
            yield return new("查看智能体编队", "会话", "fleet 成员 主控 委派", OpenFleet);
            yield return new("查看会话轨迹", "会话", "trajectory timeline 工具 调用", OpenTrajectory);
            yield return new("复制当前会话为 Markdown", "会话", "copy md", CopySession);
            yield return new("导出当前会话日志", "会话", "export log zip jsonl 下载", SessionData);
        }
        yield return new("打开设置", "导航", "settings 配置 provider 提供商", Settings, ModifierLabel + ",");
        foreach (var route in ConversationWorkspace.SettingsRoutes)
            yield return new("设置 · " + ManagementPage.RouteTitle(route), "设置", "settings " + route, () => OpenSettings(route));
        yield return new("打开插件管理", "导航", "plugins 扩展 extension", Plugins);
        yield return new("打开自动化任务", "导航", "tasks cron schedule 定时", () => { ClosePanel(); ShowManagement(5); });
        yield return new("打开任务中心", "导航", "handoff 交接 后台", Tasks);
        yield return new(SidebarLabel, "视图", "sidebar 侧边栏 折叠 展开", ToggleSidebar, ModifierLabel + "B");
        yield return new(DockLabel, "视图", "rightbar dock 右侧工作台 文件 终端", ToggleDock, ModifierLabel + "\\");
        yield return new("浅色模式", "外观", "theme light 亮色", () => SetTheme(ProbeAppearance.Light));
        yield return new("深色模式", "外观", "theme dark 暗黑", () => SetTheme(ProbeAppearance.Dark));
        yield return new("跟随系统", "外观", "theme system auto", () => SetTheme(ProbeAppearance.System));
        yield return new(Preferences.Reduced ? "恢复界面动效" : "开启减弱动效", "外观", "motion animation reduced 动画",
            () => SetTheme(Preferences.Appearance, !Preferences.Reduced));
        if (Model.Opening || Model.CanSave || Model.Saving) yield break;
        yield return new("选择工作区", "工作区", "workspace folder 目录 项目", PickWorkspace);
        foreach (var path in Preferences.RecentWorkspaces.Concat(Model.Sessions.Select(s => s.Workspace))
            .Where(Path.IsPathFullyQualified).Distinct().Where(p => p != Model.Workspace && !Hidden(p)))
            yield return new("切换工作区 · " + FolderLabel(path), "工作区", "workspace folder 目录 项目", () => SwitchWorkspace(path));
        if (!Model.Connected) yield break;
        foreach (var session in Model.Sessions)
        {
            var baseTitle = string.IsNullOrWhiteSpace(session.Title) ? session.Id : session.Title;
            var title = Archived(session.Id) ? baseTitle + "（已归档）" : baseTitle;
            yield return new(title, "切换会话", $"session {session.Id} {session.Workspace}",
                () => SelectSession(session.Id), session.UpdatedAt.ToLocalTime().ToString("MM-dd HH:mm"));
        }
    }

    private void SwitchWorkspace(string path)
    {
        if (Model.Opening || Model.CanSave || Model.Saving) return;
        if (!Directory.Exists(path)) { CommandNotice("工作区目录不可用：" + path); return; }
        ClosePanel();
        Model.ChooseWorkspace(path);
        try { Preferences.RememberWorkspace(Model.Workspace); }
        catch (Exception ex) { CommandNotice("无法保存最近工作区：" + ex.Message); }
    }

    private void SetTheme(ProbeAppearance appearance, bool? reduced = null)
    {
        try { Preferences.Save(appearance, reduced ?? Preferences.Reduced); }
        catch (Exception ex) { CommandNotice("外观设置保存失败：" + ex.Message); }
    }

    private void CommandNotice(string message) =>
        _notices.Show(new ToastOptions { Id = "workspace", Title = message });

    private async void CopySession()
    {
        if (Model.Current is not { } session || Root?.Host?.Dispatcher is not { } dispatcher) return;
        if (Root.Input.Clipboard is not { } clipboard) { CommandNotice("剪贴板不可用"); return; }
        string result;
        try
        {
            await clipboard.SetTextAsync(SessionMarkdown.Format(session.Title, session.Items.Select(row => row.Item)));
            result = "已复制会话 Markdown";
        }
        catch (Exception ex) { result = "复制失败：" + ex.Message; }
        dispatcher.Post(() => { if (IsMounted && Model.Current == session) CommandNotice(result); });
    }
}
