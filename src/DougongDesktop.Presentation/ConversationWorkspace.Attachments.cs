namespace DougongDesktop.Presentation;

public sealed partial class ConversationWorkspace
{
    // Home is a local draft, never a session ID sent over IPC.
    private readonly Dictionary<string, ConversationSession> _homeDrafts = new();
    private string? _homeRequest;
    public ConversationSession DraftTarget => Current ?? (_homeDrafts.TryGetValue(Workspace, out var draft)
        ? draft : _homeDrafts[Workspace] = new ConversationSession(""));
    public bool CanStartFromHome => Current == null && CanStartSession && !Configuring;
    public bool CanEditTarget => CanWriteDraft || CanStartFromHome;

    public bool StartFromHome(ConversationSession draft, string text)
    {
        if (!CanStartFromHome || draft != DraftTarget ||
            (string.IsNullOrWhiteSpace(text) && draft.DraftAttachments.Count == 0)) return false;
        draft.Draft = text;
        Create(null, fromHome: true);
        return true;
    }

    public bool ImportAttachments(ConversationSession target, IEnumerable<string> paths)
    {
        if (!CanEditTarget || DraftTarget != target) return false;
        var known = new HashSet<string>(target.DraftAttachments,
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var added = new List<string>();
        int duplicate = 0, invalid = 0;
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw) ||
                !(System.IO.File.Exists(raw) || System.IO.Directory.Exists(raw)))
            {
                invalid++;
                continue;
            }
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            if (!known.Add(path)) duplicate++;
            else added.Add(path);
        }
        if (added.Count > 0) target.DraftAttachments = [..target.DraftAttachments, ..added];
        var notes = new List<string>();
        if (added.Count > 0) notes.Add($"已添加 {added.Count} 个附件");
        if (duplicate > 0) notes.Add($"跳过 {duplicate} 个重复项");
        if (invalid > 0) notes.Add($"{invalid} 个项目没有可用的本地路径");
        target.AttachmentNotice = string.Join("，", notes);
        Notify();
        if (added.Count > 0) ComposerFocusRequested?.Invoke();
        return added.Count > 0;
    }

    public void AttachmentPickerFailed(ConversationSession target, string error)
    {
        if (target != DraftTarget) return;
        target.AttachmentNotice = "无法选择附件：" + error;
        Notify();
    }

    public void RemoveAttachment(ConversationSession target, string path)
    {
        if (!CanEditTarget || DraftTarget != target) return;
        target.DraftAttachments = target.DraftAttachments.Where(item => item != path).ToArray();
        target.AttachmentNotice = null;
        Notify();
    }

    public bool SubmitDraft(ConversationSession session, string text, bool interrupt = false)
    {
        if (session != Current || !CanWriteDraft) return false;
        if (RunCommand(session, text) is { } handled) return handled;
        var paths = session.DraftAttachments;
        if (paths.Any(path => !System.IO.File.Exists(path) && !System.IO.Directory.Exists(path)))
        {
            session.AttachmentNotice = "附件已移动或删除，请移除后重新添加。";
            Notify();
            return false;
        }
        if (interrupt || session.Running || session.Queue.Count > 0) return Enqueue(session, text, interrupt);
        return SubmitCore(text, paths.Count == 0 ? null : paths, fromDraft: true);
    }
}
