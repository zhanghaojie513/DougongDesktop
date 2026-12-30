using AwAUI.UI;
using DougongDesktop.Presentation;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public partial class ConversationTranscript
{
    private readonly Dictionary<string, bool> _expandedTurns = new();
    private readonly State<int> _workRevision = new(0);
    public ChatPresentationPolicy Policy
    {
        get;
        set
        {
            if (field != value) _expandedTurns.Clear();
            field = value;
        }
    } = ChatPresentation.Resolve(ChatPresentation.DefaultMode);

    private sealed record Entry(ConversationRow Row, bool Visible = true, string? Header = null, string? Preview = null);

    private void ToggleWork(Entry entry)
    {
        _expandedTurns[entry.Row.TurnId] = !entry.Visible;
        _workRevision.Value = _workRevision.Peek() + 1;
    }

    private static bool IsStep(ConversationItem item) => item switch
    {
        ReasoningItem => true,
        ToolCallItem tool => tool.Status is not (ToolCallStatus.AwaitingApproval or ToolCallStatus.Unknown or ToolCallStatus.Failed or ToolCallStatus.Rejected)
            && !tool.MayHaveIrreversibleEffects && !SkillProjection.IsSkillToolCall(tool)
            && !tool.ToolName.Equals("present_files", StringComparison.OrdinalIgnoreCase)
            && !tool.ToolName.Equals("exit_plan_mode", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    private IEnumerable<Entry> VisibleRows()
    {
        _ = _workRevision.Value;
        var items = Session.Items;
        if (Session.RevealItem is { } id)
        {
            Session.RevealItem = null;
            var index = Session.IndexOf(id);
            if (index >= 0) _expandedTurns[items[index].TurnId] = true;
        }
        for (int start = FirstItem, end; start < items.Count; start = end)
        {
            var turn = items[start].TurnId;
            end = start + 1;
            while (end < items.Count && items[end].TurnId == turn) end++;
            var status = Session.StatusFor(turn);
            bool completed = status == TurnStatus.Completed;
            bool live = status == TurnStatus.Running;
            if (!Policy.FoldCompletedTurns || !(completed || live) ||
                !ProcessFold.ShowGroupHeader(Policy, completed))
            {
                for (int i = start; i < end; i++) yield return new(items[i]);
                continue;
            }

            int lastReply = -1;
            int firstStep = -1;
            int count = 0;
            string? preview = null;
            bool inputAfterStep = false;
            for (int i = start; i < end; i++)
            {
                var item = items[i].Item;
                if (item is AssistantMessageItem) lastReply = i;
                if (item is UserMessageItem && firstStep >= 0) inputAfterStep = true;
                if (!IsStep(item)) continue;
                if (firstStep < 0) firstStep = i;
                count++;
                if (live && Policy.LiveProcessDetail)
                    preview = item is ToolCallItem tool ? tool.ToolName : ReasoningPreview.FirstLine(((ReasoningItem)item).Text);
            }
            bool collapse = completed
                ? ProcessFold.WholeTurnCollapsible(Policy, status, inputAfterStep) &&
                  (ProcessFold.WholeTurnHiddenByDefault(Policy, status, inputAfterStep) || end < items.Count || Session.Running)
                : !ProcessFold.GroupBodyOpenByDefault(Policy, false);
            bool open = _expandedTurns.GetValueOrDefault(turn, !collapse);
            bool header = false;
            for (int i = start; i < end; i++)
            {
                var row = items[i];
                bool intermediate = completed && Policy.FoldedReplies == FoldedReplies.Final && i < lastReply &&
                    row.Item is AssistantMessageItem { IsStreaming: false };
                if (!IsStep(row.Item) && !intermediate) yield return new(row);
                else if (!header)
                {
                    header = true;
                    var label = count == 0 ? "中间回复" : $"工作过程 · {count} 个步骤";
                    yield return new(row, open, (open ? "收起" : "展开") + label, open ? null : preview);
                }
                else if (open) yield return new(row);
            }
        }
    }
}
