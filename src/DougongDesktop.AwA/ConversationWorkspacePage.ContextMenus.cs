using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public partial class ConversationWorkspacePage
{
    private readonly List<IDisposable> _builtIns = [];

    private void RegisterContextMenus()
    {
        const string files = ContextMenuSurfaces.FileTreeItem;
        const string sessions = ContextMenuSurfaces.SidebarSession;
        const string messages = ContextMenuSurfaces.ConversationMessage;
        void Add(string surface, string id, string label, Action<ContextMenuTarget> invoke,
            Func<ContextMenuTarget, bool>? when = null, Func<bool>? enabled = null)
        {
            _builtIns.Add(Extensions.Menus.Register(new("builtin." + id, surface, label,
                target =>
                {
                    if (IsMounted && enabled?.Invoke() != false && when?.Invoke(target) != false) invoke(target);
                }, Priority: 100, Origin: SlotOccupantOrigin.BuiltIn, When: when, IsEnabled: _ => enabled?.Invoke() != false)));
        }

        bool CanBrowse() => Model.Connected && !Model.Opening && !Model.CanSave && !Model.Saving;
        void SelectEntry(ContextMenuTarget target)
        {
            if (Model.Directory is not { } directory) return;
            var prefix = directory.Path.TrimEnd('/', '\\');
            var entry = directory.Entries.FirstOrDefault(e => e.IsDirectory == target.IsDirectory &&
                (prefix.Length == 0 ? e.Name : prefix + "/" + e.Name) == target.TargetId);
            if (entry != null) Model.SelectFile(entry);
        }
        Add(files, "file.open-dir", "进入目录", SelectEntry, t => t.IsDirectory, CanBrowse);
        Add(files, "file.preview", "预览文件", SelectEntry, t => !t.IsDirectory, CanBrowse);
        Add(files, "file.mention", "引用到输入框 (@)", t => Model.MentionFile(t.TargetId),
            t => !t.IsDirectory, () => Model.CanWriteDraft);
        bool LocalTarget(ContextMenuTarget t) => t.TargetId != null && t.Metadata?.GetValueOrDefault("workspace") == Model.Workspace;
        Add(files, "file.default", "用默认应用打开", t => FileAction(DiskAction.Default, t.TargetId!, false),
            t => !t.IsDirectory && LocalTarget(t), CanBrowse);
        Add(files, "file.editor", "在编辑器中打开", t => FileAction(DiskAction.Editor, t.TargetId!, t.IsDirectory), LocalTarget);
        Add(files, "file.reveal", "在文件管理器中显示", t => FileAction(DiskAction.Reveal, t.TargetId!, t.IsDirectory), LocalTarget);
        Add(files, "file.terminal", "在此目录打开终端", t => FileAction(DiskAction.Terminal, t.TargetId!, true),
            t => t.IsDirectory && LocalTarget(t));
        Add(files, "file.copy-path", "复制相对路径", t => CopyText(t.TargetId));
        Add(messages, "msg.copy", "复制消息", t => CopyText(t.DisplayText));
        Add(messages, "msg.quote", "引用到输入框", t => Model.QuoteMessage(t.DisplayText),
            t => !string.IsNullOrWhiteSpace(t.DisplayText), () => Model.CanWriteDraft);
        Add(ContextMenuSurfaces.SidebarWorkspace, "workspace.copy-path", "复制工作区路径", t => CopyText(t.TargetId));
        bool Known(ContextMenuTarget t) => t.TargetId is { Length: > 0 } path && !Hidden(path);
        Add(ContextMenuSurfaces.SidebarWorkspace, "workspace.editor", "在编辑器中打开",
            t => DiskActionFor(DiskAction.Editor, t.TargetId!, "", true), Known);
        Add(ContextMenuSurfaces.SidebarWorkspace, "workspace.reveal", "在文件管理器中显示",
            t => DiskActionFor(DiskAction.Reveal, t.TargetId!, "", true), Known);
        Add(ContextMenuSurfaces.SidebarWorkspace, "workspace.visit", "打开工作区", t => Visit(t.TargetId!),
            t => Known(t) && t.TargetId != Model.Workspace, () => !Model.Opening && !Model.Saving && !Model.CanSave);
        Add(ContextMenuSurfaces.SidebarWorkspace, "workspace.rename", "重命名工作区", t => EditFolder(t.TargetId!, false), Known);
        Add(ContextMenuSurfaces.SidebarWorkspace, "workspace.remove", "从侧栏移除", t => EditFolder(t.TargetId!, true), Known);
        Add(sessions, "session.move-up", "上移会话", t => MoveSession(t.TargetId!, -1), t => Neighbor(t.TargetId, -1) != null);
        Add(sessions, "session.move-down", "下移会话", t => MoveSession(t.TargetId!, 1), t => Neighbor(t.TargetId, 1) != null);
        _builtIns.Add(Extensions.Menus.Register(new("builtin.session.open-in-app", sessions, "在应用中打开", _ => { },
            Priority: 100, Origin: SlotOccupantOrigin.BuiltIn,
            When: target => target.Metadata?.GetValueOrDefault("workspace") is { Length: > 0 } path &&
                Path.IsPathFullyQualified(path) && Directory.Exists(path) && Desktop.Applications().Count > 0,
            SubItemsProvider: target => Desktop.Applications().Select((app, index) =>
                new ContextMenuContribution("builtin.session.open-in-app." + app.Id, sessions, app.Label, _ =>
                {
                    if (!IsMounted || target.Metadata?.GetValueOrDefault("workspace") is not { } path ||
                        !Model.Sessions.Any(s => s.Id == target.TargetId && s.Workspace == path)) return;
                    var result = Desktop.OpenWorkspace(app.Id, path);
                    if (!result.Ok) CommandNotice(result.ErrorMessage ?? "无法打开工作区");
                }, Order: index, Origin: SlotOccupantOrigin.BuiltIn)).ToArray())));
        Add(sessions, "session.restore", "取消归档", t => Restore(t.TargetId!),
            t => t.TargetId != null && Archived(t.TargetId));
        Add(sessions, "session.copy-id", "复制会话 ID", t => CopyText(t.TargetId));
        Add(sessions, "session.pin", "置顶会话", t => SetPinned(t.TargetId!, true),
            t => t.TargetId is { } id && !Preferences.Pinned.Contains(id));
        Add(sessions, "session.unpin", "取消置顶", t => SetPinned(t.TargetId!, false),
            t => t.TargetId is { } id && Preferences.Pinned.Contains(id));
        bool Available(ContextMenuTarget t) => t.TargetId is { } id && !Archived(id) &&
            Model.Sessions.Any(s => s.Id == id);
        Add(sessions, "session.rename", "重命名", t => RenameSession(t.TargetId),
            t => Available(t) && Model.CanRenameSession(t.TargetId));
        Add(sessions, "session.branch", "分叉会话", t => BranchSession(t.TargetId), Available, () => Model.CanStartSession);
        Add(sessions, "session.archive", "归档会话", t => ArchiveSession(t.TargetId), Available, CanBrowse);
    }

    private void SetPinned(string id, bool pinned)
    {
        try { Preferences.SetPinned(id, pinned); Refresh(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { CommandNotice("无法保存置顶设置：" + ex.Message); }
    }

    private async void CopyText(string? text)
    {
        if (string.IsNullOrEmpty(text) || Root?.Host?.Dispatcher is not { } dispatcher) return;
        if (Root.Input.Clipboard is not { } clipboard) { CommandNotice("剪贴板不可用"); return; }
        try
        {
            await clipboard.SetTextAsync(text);
            dispatcher.Post(() => { if (IsMounted) CommandNotice("已复制到剪贴板"); });
        }
        catch (Exception ex) { dispatcher.Post(() => { if (IsMounted) CommandNotice("复制失败：" + ex.Message); }); }
    }
}
