using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;
using DougongDesktop.Presentation;

namespace DougongDesktop.AwAFrontend;

public partial class ConversationWorkspacePage
{
    private readonly State<string?> _dropMessage = new((string?)null);
    private ChatComposer? _composer;
    private ComposerTools? _composerTools;
    private void BindComposer(ChatComposer composer, bool mounted)
    {
        if (mounted) _composer = composer;
        else if (ReferenceEquals(_composer, composer)) _composer = null;
    }
    private void BindComposerTools(ComposerTools tools, bool mounted)
    {
        if (mounted) _composerTools = tools;
        else if (ReferenceEquals(_composerTools, tools)) _composerTools = null;
    }
    private ConversationSession? _dropTarget;

    private bool DropBlocked => Panel != 0 || _palette.Peek() || _renaming != null || HasBlockingOverlay;

    private static bool LocalFile(Uri uri) => uri.IsAbsoluteUri && uri.IsFile && uri.IsLoopback;

    // X11 advertises only a MIME type and Wayland may use file:/// until drop.
    private static bool OffersFiles(DataTransfer data) => data.Files.Count > 0 ||
        data.Uris.Any(LocalFile) || data.Custom.ContainsKey("text/uri-list");

    private void DragFiles(DragEvent e)
    {
        if (e.Type == "dragenter") _dropTarget = Model.Current;
        if (DropBlocked || !OffersFiles(e.Data) || (e.AllowedEffects & DragDropEffects.Copy) == 0)
        {
            _dropMessage.Value = null;
            return;
        }
        var ready = Model.CanWriteDraft && _dropTarget == Model.Current;
        e.Effect = ready ? DragDropEffects.Copy : DragDropEffects.None;
        _dropMessage.Value = ready ? "松开即可将文件添加到当前会话草稿"
            : Model.Current == null ? "请先打开会话" : "当前会话暂时无法添加附件";
    }

    private void LeaveFiles(DragEvent e)
    {
        _dropMessage.Value = null;
        _dropTarget = null;
    }

    private void DropFiles(DragEvent e)
    {
        var target = _dropTarget;
        LeaveFiles(e);
        if (target == null || DropBlocked || (e.AllowedEffects & DragDropEffects.Copy) == 0) return;
        var paths = e.Data.Files.Select(file => file.Path)
            .Concat(e.Data.Uris.Where(uri => LocalFile(uri) && uri.AbsoluteUri != "file:///").Select(uri => uri.LocalPath))
            .ToArray();
        if (paths.Length == 0 || !Model.ImportAttachments(target, paths)) return;
        e.Effect = DragDropEffects.Copy;
        FocusDraft();
    }
}
