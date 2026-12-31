namespace DougongDesktop.Presentation;

public sealed record QueuedMessage(string Id, string Text, string Prompt, string? Skill, IReadOnlyList<string> Attachments);

public sealed partial class ConversationWorkspace
{
    // Only allow follow-ups once the engine has acknowledged the current turn.
    public bool CanWriteDraft => CanCompose || Connected && !Opening && !Configuring &&
        Current is { Running: true, Decision: null, ActiveTurn: not null };

    private bool Enqueue(ConversationSession session, string text, bool interrupt)
    {
        if (string.IsNullOrWhiteSpace(text) && session.DraftAttachments.Count == 0) return false;
        if (text.TrimStart().Split((char[]?)null, 2)[0].Equals("/compact", StringComparison.OrdinalIgnoreCase))
        {
            session.AttachmentNotice = "请在队列清空且本轮结束后再压缩会话。";
            Notify();
            return false;
        }
        if (interrupt && (!session.Running || session.Stopping)) return false;
        var (prompt, skill) = ExpandSkill(text);
        var item = new QueuedMessage(Id(), text, prompt, skill, session.DraftAttachments);
        session.Queue.Insert(interrupt ? 0 : session.Queue.Count, item);
        session.Draft = "";
        session.DraftAttachments = [];
        session.AttachmentNotice = null;
        if (interrupt)
        {
            session.PriorityId = item.Id;
            Stop();
        }
        else Notify();
        return true;
    }

    public void CancelQueued(ConversationSession session, string id)
    {
        if (Current != session || session.Queue.RemoveAll(item => item.Id == id) == 0) return;
        if (session.PriorityId == id) session.PriorityId = null;
        session.QueueError = null;
        Notify();
    }

    public void ResumeQueue(ConversationSession session)
    {
        if (session != Current || !CanCompose) return;
        DispatchNext(session);
        Notify();
    }

    private void DispatchNext(ConversationSession session)
    {
        if (!Connected || session.Running || session.Decision != null || session.Queue.Count == 0 || Configuring ||
            session.Compaction is { Pending: true }) return;
        var item = session.Queue[0];
        if (item.Attachments.Any(path => !System.IO.File.Exists(path) && !System.IO.Directory.Exists(path)))
        {
            session.QueueError = "队首附件已移动或删除，请恢复文件后继续，或取消该消息。";
            return;
        }
        session.Queue.RemoveAt(0);
        session.QueueError = null;
        session.Dispatching = item;
        session.Running = true;
        session.Diagnostic = null;
        Send(new StartTurnCommand
        {
            RequestId = Id(), SessionId = session.Id, Input = item.Prompt, UserSkill = item.Skill,
            Attachments = item.Attachments.Count == 0 ? null : item.Attachments
        });
    }

    private void FinishTurn(TurnCompletedEvent completed)
    {
        var session = Get(completed.SessionId);
        if (session.ActiveTurn != completed.TurnId) return;
        var advance = session.Stopping
            ? session.PriorityId != null && completed.Status is TurnStatus.Completed or TurnStatus.Cancelled
            : completed.Status == TurnStatus.Completed;
        session.Complete(completed, DecisionClock.GetUtcNow());
        session.Stopping = false;
        session.PriorityId = null;
        if (advance) DispatchNext(session);
    }
}
