using System.Text.Json;

namespace DougongDesktop.Presentation;

public sealed partial class ConversationWorkspace
{
    public bool CanBranchMessage => CanStartSession && CanCompose && Current?.Queued.Count == 0;

    public void BranchMessage(ConversationSession session, ConversationItem item)
    {
        if (Current != session || !CanBranchMessage ||
            item is not (UserMessageItem or AssistantMessageItem { IsStreaming: false })) return;
        var row = session.Items.FirstOrDefault(row => ReferenceEquals(row.Item, item));
        if (row == null) return;
        _opening = Id();
        Status = "正在从指定消息分叉…";
        Send(new BranchMessageCommand { RequestId = _opening, SessionId = session.Id, TurnId = row.TurnId, ItemId = item.Id });
        Notify();
    }

    public static string? ReviewText(ConversationItem item)
    {
        if (item is PlanItem { Steps.Count: > 0 } plan)
            return string.Join("\n", plan.Steps.Select((s, i) => $"{i + 1}. {s.Content}"));
        if (item is not ToolCallItem { Status: ToolCallStatus.Succeeded } tool ||
            !tool.ToolName.Equals("exit_plan_mode", StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var json in new[] { tool.ResultText, tool.ArgumentsJson })
        {
            if (string.IsNullOrWhiteSpace(json)) continue;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False) return null;
                if (root.TryGetProperty("plan", out var value) && value.ValueKind == JsonValueKind.String &&
                    value.GetString()?.Trim() is { Length: > 0 } text) return text;
            }
            catch (JsonException) { }
        }
        return null;
    }

    public bool CanReview(ConversationSession session, ConversationItem item) =>
        Current == session && CanCompose && session.Queued.Count == 0 && session.LatestPlan == item &&
        item is not PlanItem { Steps.Count: 0 } && (item is not PlanItem plan || plan.Steps.All(s => s.Status == "pending")) &&
        session.Approving == null && session.Reviews.GetValueOrDefault(item.Id) != "已批准" && ReviewText(item) != null;

    public void RevisePlan(ConversationSession session, ConversationItem item)
    {
        if (!CanReview(session, item)) return;
        session.Reviews[item.Id] = "待修改";
        const string prefix = "关于刚才的计划，请调整以下内容：";
        if (!session.Draft.EndsWith(prefix, StringComparison.Ordinal)) AppendReference(session, prefix, true);
        else { Notify(); ComposerFocusRequested?.Invoke(); }
    }

    public void ApprovePlan(ConversationSession session, ConversationItem item, string? edited = null)
    {
        if (!CanReview(session, item)) return;
        var text = item is PlanItem && edited != null ? edited : ReviewText(item);
        if (string.IsNullOrWhiteSpace(text)) return;
        var request = new StartTurnCommand
        {
            SessionId = session.Id, RequestId = Id(),
            Input = $"已批准上述实施计划，请按照以下确认后的步骤开始执行：\n\n{text}"
        };
        session.Reviews[item.Id] = "正在提交";
        session.Approving = (request.RequestId, item.Id);
        session.Running = true;
        session.Diagnostic = null;
        Send(request);
        Notify();
    }
}
