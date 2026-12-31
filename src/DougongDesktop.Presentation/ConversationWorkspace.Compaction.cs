namespace DougongDesktop.Presentation;

public sealed record SessionCompaction(string? Instruction, string? RequestId, string Status, bool Failed = false)
{
    public bool Pending => RequestId != null;
}

public sealed partial class ConversationWorkspace
{
    public bool Compact(string? instruction)
    {
        if (!CanCompose || Current is not { } session) return false;
        var command = new CompactSessionCommand
        {
            RequestId = Id(), SessionId = session.Id,
            Instruction = string.IsNullOrWhiteSpace(instruction) ? null : instruction.Trim()
        };
        session.Compaction = new(command.Instruction, command.RequestId, "正在发送压缩请求…");
        Send(command);
        Notify();
        return true;
    }

    public void DismissCompaction()
    {
        if (Current is not { Compaction.Pending: false } session) return;
        session.Compaction = null;
        Notify();
    }

    private void CompleteCompaction(CompactSessionCommand command, SessionCompactedEvent result)
    {
        var session = Get(command.SessionId);
        if (session.Compaction?.RequestId != command.RequestId) return;
        if (result.SessionId != command.SessionId || !string.IsNullOrWhiteSpace(result.Error))
        {
            Reject(command, result.SessionId == command.SessionId ? result.Error! : "返回的会话与压缩请求不匹配。");
            return;
        }

        var status = result.Diagnostic ?? "当前上下文无需压缩。";
        if (result.Applied)
        {
            status = $"已压缩上下文，合并 {result.RemovedMessages} 条历史消息";
            if (result.EstimatedTokensAfter > 0)
            {
                var after = result.EstimatedTokensAfter;
                status += $" · 估算用量 {result.EstimatedTokensBefore:N0} → {after:N0} tokens";
                var usage = session.Usage ?? new UsageReportedEvent { Sequence = result.Sequence, SessionId = session.Id };
                session.Usage = usage with
                {
                    EstimatedContextTokens = after, MessageTokens = after,
                    WindowRatio = usage.ContextWindowTokens is > 0 ? Math.Clamp((double)after / usage.ContextWindowTokens.Value, 0, 1) : null
                };
            }
        }
        session.Compaction = new(command.Instruction, null, status);
    }
}
