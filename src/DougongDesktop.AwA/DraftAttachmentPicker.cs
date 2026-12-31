using AwAUI.UI;
using DougongDesktop.Presentation;

namespace DougongDesktop.AwAFrontend;

internal sealed class DraftAttachmentPicker
{
    private readonly State<bool> _busy = new(false);
    public bool Busy => _busy.Value;

    public async void Open(UIHost? host, ConversationWorkspace model, ConversationSession target, Func<bool> mounted)
    {
        if (_busy.Peek() || !model.CanEditTarget || model.DraftTarget != target ||
            host?.Root.Platform.Files is not { IsSupported: true } storage || host.Dispatcher is not { } dispatcher) return;
        _busy.Value = true;
        string[] paths = [];
        string? error = null;
        try
        {
            var files = await storage.OpenFilesAsync(new() { Title = "添加附件", AllowMultiple = true });
            paths = files.Select(file => file.Path).ToArray();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { error = ex.Message; }
        dispatcher.Post(() =>
        {
            if (!mounted()) return;
            _busy.Value = false;
            if (model.DraftTarget != target) return;
            if (error != null) model.AttachmentPickerFailed(target, error);
            else if (paths.Length > 0) model.ImportAttachments(target, paths);
        });
    }
}
