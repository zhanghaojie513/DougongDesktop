using DougongDesktop.App.Services;

namespace DougongDesktop.AwAFrontend;

public enum DiskAction { Editor, Reveal, Terminal, Default }

public partial class ConversationWorkspacePage
{
    public WorkspaceDesktop Desktop { get; init; } = new();
    private sealed record EditorRequest(string Workspace, string Relative, bool Directory, IReadOnlyList<DesktopAppTarget> Apps);
    private EditorRequest? _editorRequest;

    private void FileAction(DiskAction action, string relative, bool directory) =>
        DiskActionFor(action, Model.Workspace, relative, directory);

    private void DiskActionFor(DiskAction action, string workspace, string relative, bool directory)
    {
        try
        {
            if (action == DiskAction.Default && !directory)
            {
                LaunchDiskAction(() => Desktop.OpenDocument(workspace, relative));
                return;
            }
            var path = WorkspaceDesktop.Resolve(workspace, relative, directory);
            switch (action)
            {
                case DiskAction.Terminal when directory && _dock != null:
                    SetDock(true);
                    _dock.OpenTerminal(path);
                    _notices.Dismiss("workspace");
                    break;
                case DiskAction.Reveal:
                    LaunchDiskAction(() => Desktop.Reveal(path, directory));
                    break;
                case DiskAction.Editor:
                    var editors = Desktop.Editors().OrderByDescending(e => e.Id == Preferences.PreferredEditor).ToArray();
                    CaptureDialogOrigin();
                    _editorRequest = new(workspace, relative, directory, editors);
                    Refresh();
                    break;
            }
        }
        catch (Exception ex) { CommandNotice("无法打开：" + ex.Message); }
    }

    private void EditorOpenChanged(bool open) { if (!open) CancelEditor(); }
    private void CancelEditor() { _editorRequest = null; Refresh(); RestoreDialogOrigin(); }
    private void ChooseEditor(DesktopAppTarget editor)
    {
        if (_editorRequest is not { } request || !request.Apps.Contains(editor)) return;
        CancelEditor();
        LaunchDiskAction(() => Desktop.OpenEditor(editor,
            WorkspaceDesktop.Resolve(request.Workspace, request.Relative, request.Directory)), editor.Id);
    }

    private async void LaunchDiskAction(Func<Task> launch, string? editorId = null)
    {
        if (Root?.Host?.Dispatcher is not { } dispatcher) return;
        try { await launch().ConfigureAwait(false); }
        catch (Exception ex)
        {
            dispatcher.Post(() => { if (IsMounted) CommandNotice("无法打开：" + ex.Message); });
            return;
        }
        if (editorId == null) return;
        dispatcher.Post(() =>
        {
            if (!IsMounted) return;
            try { Preferences.RememberEditor(editorId); }
            catch (Exception ex) { CommandNotice("无法保存编辑器偏好：" + ex.Message); }
        });
    }
}
