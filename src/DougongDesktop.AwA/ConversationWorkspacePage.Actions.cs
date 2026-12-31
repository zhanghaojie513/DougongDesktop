using AwAUI.Platform;
using AwAUI.UI;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public partial class ConversationWorkspacePage
{
    private DougongDesktop.Presentation.ConversationSession? _feedbackSession;
    private Element? _dialogOrigin;

    private void CaptureDialogOrigin() => _dialogOrigin = Root?.FocusManager.FocusedElement;

    private void RestoreDialogOrigin()
    {
        var origin = _dialogOrigin;
        _dialogOrigin = null;
        Root?.RequestAfterLayout(() =>
        {
            if (!IsMounted || _renaming != null || Panel != 0 || HasBlockingOverlay) return;
            if (origin is { IsAttached: true, IsFocusable: true } && origin.GetBoundingClientRect().Width > 0) origin.Focus();
        });
    }

    private void CloseFeedback() { _feedbackSession = null; Refresh(); RestoreDialogOrigin(); }

    private Node MoreTrigger => new AwA.Arc.Button
    {
        Class = "session-more", Variant = AwA.Arc.ButtonVariant.Ghost,
        Children = [new Text("更多操作")], Disabled = Model.Opening
    };

    private IReadOnlyList<AwA.Arc.ArcMenuItem> SessionMenu(DougongDesktop.Presentation.ConversationSession session)
    {
        var workspace = Model.Workspace;
        AwA.Arc.ArcMenuItem Command(string id, string label, Action action) =>
            new(id, label, OnClick: () =>
            {
                if (Panel == 0 && !Model.Opening && Model.Current == session && Model.Workspace == workspace) action();
            });
        return
        [
            Command("copy", "复制会话为 Markdown", CopySession),
            Command("export", "导出会话日志", SessionData),
            Command("trace", "查看会话轨迹", OpenTrajectory),
            Command("editor", "在编辑器中打开工作区", () => DiskActionFor(DiskAction.Editor, workspace, "", true)),
            Command("reveal", "在文件管理器中显示工作区", () => DiskActionFor(DiskAction.Reveal, workspace, "", true)),
            Command("terminal", "在工作区打开终端", () => DiskActionFor(DiskAction.Terminal, workspace, "", true)),
            Command("feedback", "会话反馈", () => { CaptureDialogOrigin(); _feedbackSession = session; Refresh(); })
        ];
    }

    private WorkspaceDock? _dock;
    private readonly State<bool> _dockSplit = new(false);
    private readonly State<bool> _canSplit = new(false);
    private void SyncDockMode(bool split, bool available)
    {
        _dockSplit.Value = split;
        _canSplit.Value = available;
    }
    private void ToggleDockSplit() => _dock?.ToggleSplit();

    private void MountDock(WorkspaceDock? dock) => _dock = dock;
    private readonly State<bool> _sidebar = new(true);
    private string? _renaming;
    private Element? _renameOrigin;
    private readonly State<string> _title = new("");
    private string? _undoArchive;
    private bool Archived(string id) => Preferences.Archived.Contains(id);
    private string ArchiveLabel => Preferences.ArchiveFilter switch
    {
        "only" => "仅已归档", "show" => "全部会话", _ => "未归档"
    };
    private void CycleFilter() => SaveArchive(null, Preferences.ArchiveFilter switch
    {
        "default" => "only", "only" => "show", _ => "default"
    });

    private string? Hit(string id) => Model.SearchResults?.Hits.FirstOrDefault(h => h.SessionId == id)?.Snippet;

    private bool SaveArchive(string? id, string filter)
    {
        try
        {
            Preferences.SaveArchive(id, filter);
            Refresh();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            CommandNotice("无法保存归档设置：" + ex.Message);
            Refresh();
            return false;
        }
    }

    private void Archive() => ArchiveSession(Model.Current?.Id);

    private void ArchiveSession(string? id)
    {
        if (id == null || !Model.HasSession(id) || Model.Opening || Archived(id)) return;
        var current = id == Model.Current?.Id;
        if (current && (Model.Saving || Model.CanSave)) return;
        if (!SaveArchive(id, Preferences.ArchiveFilter)) return;
        _undoArchive = id;
        _notices.Show(new AwA.Arc.ToastOptions
        {
            Id = "archive", Title = "会话已归档", ActionLabel = "撤销",
            OnAction = () => Restore(id)
        });
        _sidebar.Value = true;
        SaveVisibility();
        if (current)
        {
            Model.Deselect();
            ClosePanel();
        }
        Refresh();
    }

    private void Restore(string id)
    {
        if (!Archived(id) || !SaveArchive(id, Preferences.ArchiveFilter)) return;
        if (_undoArchive == id) { _undoArchive = null; _notices.Dismiss("archive"); }
    }

    private void StartRename() => RenameSession(Model.Current?.Id);

    private void RenameSession(string? id)
    {
        if (id == null || !Model.CanRenameSession(id) || Archived(id)) return;
        _renameOrigin = Root?.FocusManager.FocusedElement;
        var isCurrent = Model.Current is { } current && current.Id == id;
        if (isCurrent)
        {
            ClosePanel();
            _title.Value = Model.Current!.Title;
        }
        else
        {
            _title.Value = Model.Sessions.First(s => s.Id == id).Title;
        }
        _renaming = id;
        Refresh();
    }

    private void RenameOpenChanged(bool open) { if (!open) CancelRename(); }
    private void EditTitle(string value) => _title.Value = value;
    private void CancelRename()
    {
        var origin = _renameOrigin;
        _renameOrigin = null;
        _renaming = null;
        Refresh();
        Root?.RequestAfterLayout(() =>
        {
            if (!IsMounted || _renaming != null || Panel != 0 || HasBlockingOverlay) return;
            if (origin is { IsAttached: true, IsFocusable: true } && origin.GetBoundingClientRect().Width > 0) origin.Focus();
        });
    }
    private void SaveTitle()
    {
        if (_renaming is not { } id || !Model.CanRenameSession(id) || Archived(id) || string.IsNullOrWhiteSpace(_title.Value)) return;
        Model.Rename(id, _title.Value);
        CancelRename();
    }

    private void Branch() => BranchSession(Model.Current?.Id);

    private void BranchSession(string? id)
    {
        if (id == null || !Model.CanStartSession || !Model.HasSession(id) || Archived(id)) return;
        ClosePanel();
        Model.Branch(id);
    }

    private void ClearSearch() => Model.SetQuery("");

    private void NewSession()
    {
        if (!Model.CanStartSession) return;
        ClosePanel();
        ClearSearch();
        _drawer.Value = false;
        Model.Create();
    }

    private readonly State<bool> _recent = new(false);
    private IEnumerable<string> RecentFolders => Preferences.RecentWorkspaces.Where(path => path != Model.Workspace);
    private void ToggleRecent() => _recent.Value = !_recent.Peek();
    private void Visit(string folder) { _recent.Value = false; SwitchWorkspace(folder); }

    private readonly Ref<Element> _results = new();
    private static IEnumerable<Element> SessionButtons(Element root)
    {
        if (root.HasClass("session-button")) yield return root;
        else foreach (var child in root.Children)
            foreach (var button in SessionButtons(child)) yield return button;
    }

    private bool NavigateResults(PhysicalKey key)
    {
        if (key is not (PhysicalKey.ArrowUp or PhysicalKey.ArrowDown or PhysicalKey.Enter or PhysicalKey.NumpadEnter or PhysicalKey.Escape) ||
            !SidebarExpanded || _results.Current is not { } list || Root?.FocusManager.FocusedElement is not { } focus)
            return false;
        var inQuery = focus.Id == "session-query";
        if (!inQuery && !focus.HasClass("session-button")) return false;
        if (key == PhysicalKey.Escape)
        {
            if (Model.Query.Length == 0) return false;
            ClearSearch();
            return true;
        }
        if (key is PhysicalKey.Enter or PhysicalKey.NumpadEnter)
        {
            if (!inQuery) return false; // Arc handles the focused button.
            Model.SearchHistory();
            return true;
        }
        if (!Model.CanStartSession) return false;
        var buttons = SessionButtons(list).ToArray();
        if (buttons.Length == 0) return false;
        var index = Array.IndexOf(buttons, focus);
        var next = key == PhysicalKey.ArrowDown ? (index + 1) % buttons.Length :
            index <= 0 ? buttons.Length - 1 : index - 1;
        buttons[next].Focus();
        _ = list.ScrollController?.ScrollIntoView(buttons[next]);
        return true;
    }

    private void SelectDock(string pane)
    {
        SetDock(true);
        _dock?.Select(pane);
    }

    private void OpenDock(string pane)
    {
        SelectDock(pane);
        if (pane == "files" && Model.File is null) Model.RefreshDirectory();
    }

    private bool DecisionShortcut(PhysicalKey key, Element? focus)
    {
        if (key is not (PhysicalKey.Escape or PhysicalKey.Enter or PhysicalKey.NumpadEnter) || Active != null ||
            Model.Current?.Decision is not { } decision || !Model.CanRespond) return false;

        // Use the focused component and the exact queued request. A stale card must never
        // dismiss the next request, even if the engine advances before the next frame.
        for (var owner = focus?.Owner; owner != null; owner = owner.ParentComponent)
        {
            if (owner is ConversationApproval approval && ReferenceEquals(approval.Request, decision.Approval))
            {
                if (key != PhysicalKey.Escape) return false;
                approval.Deny();
                return true;
            }
            if (owner is ConversationQuestion question && ReferenceEquals(question.Request, decision.Question))
            {
                if (key == PhysicalKey.Escape) question.Cancel();
                else if (focus?.Id == "question-custom") question.Answer();
                else return false;
                return true;
            }
        }
        return false;
    }

    private void OnShortcut(KeyEvent e)
    {
        if (_palette.Peek() || e.DefaultPrevented || HasBlockingOverlay) return;
        var focus = Root?.FocusManager.FocusedElement;
        var key = e.PhysicalKey;
        if (focus is InputElement { IsComposing: true } composing)
        {
            if (key is PhysicalKey.Enter or PhysicalKey.NumpadEnter)
            {
                for (Component? owner = composing.Owner; owner is not null; owner = owner.ParentComponent)
                {
                    if (owner is AwA.Arc.ChatComposer)
                    {
                        e.PreventDefault();
                        e.StopPropagation();
                        return;
                    }
                }
            }
            return;
        }
        if (e.IsRepeat) return;
        var primary = AwA.Arc.ArcPlatformShortcuts.PrimaryModifier();
        if (WorkspaceActionsAvailable && e.Modifiers == KeyModifiers.None &&
            (DecisionShortcut(key, focus) || NavigateResults(key)))
        {
            e.PreventDefault();
            e.StopPropagation();
            return;
        }
        if (key == PhysicalKey.Escape && e.Modifiers == KeyModifiers.None)
        {
            // Let Arc dismiss its find widget before closing the document.
            for (var node = focus; node != null; node = node.Parent)
                if (node.GetAttribute("data-slot") == "arc-code-editor-find") return;
            if (Panel != 0) { if (_management?.ClearTraceRange() != true) { if (_management is { } page) page.RequestClose(); else Back(); } }
            else if (_renaming != null) CancelRename();
            else if (Active != null) ClosePanel();
            else if (_composerTools?.DismissOpenMenu() == true) { }
            else if (_drawer.Peek()) ToggleSidebar();
            else if (_mobileDock.Peek()) ToggleDock();
            else if (DockShown && _dock?.Selected == "files" && Model.File != null && !Model.Saving && !Model.CanSave)
                Model.CloseFile();
            else return;
        }
        else if (!WorkspaceActionsAvailable) return;
        else if (e.Modifiers == KeyModifiers.Control && key == PhysicalKey.Backquote) OpenDock("terminal");
        else if (e.Modifiers == primary)
        {
            switch (key)
            {
                case PhysicalKey.KeyK: OpenPalette(); break;
                case PhysicalKey.KeyN: NewSession(); break;
                case PhysicalKey.KeyO when AwA.Arc.ArcPlatformShortcuts.IsApplePlatform: PickWorkspace(); break;
                case PhysicalKey.Comma: Settings(); break;
                case PhysicalKey.KeyB: ToggleSidebar(); break;
                case PhysicalKey.Backslash or PhysicalKey.IntlBackslash: ToggleDock(); break;
                case PhysicalKey.KeyP: OpenDock("files"); break;
                case PhysicalKey.KeyT: OpenDock("browser"); break;
                default: return;
            }
        }
        else if (e.Modifiers == (primary | KeyModifiers.Alt) && Model.Current != null)
        {
            if (key == PhysicalKey.KeyG) StartRename();
            else if (key == PhysicalKey.KeyF) Branch();
            else return;
        }
        else if (e.Modifiers == (primary | KeyModifiers.Shift) && key == PhysicalKey.KeyA && Model.Current != null) Archive();
        else return;
        e.PreventDefault();
        e.StopPropagation();
    }
}
