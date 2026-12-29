using AwA.Arc;
using AwAUI.UI;
using DougongDesktop.Presentation;
using Button = AwA.Arc.Button;

namespace DougongDesktop.AwAFrontend;

public sealed partial class DshContextView
{
    public string? PreviewId { get; set; }
    public Action<string>? Locate { get; set; }
    private const int PageSize = 40;
    private int _limit = PageSize;
    private sealed record Preview(string Id, string Label, long Tokens, string? Body);

    private static long Estimate(string? value) => (long)Math.Ceiling((value?.Length ?? 0) / 2.8);

    private static string Clip(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "（空）";
        var end = Math.Min(value.Length, 120);
        if (char.IsHighSurrogate(value[end - 1])) end--;
        return value[..end].Replace('\n', ' ').Replace('\r', ' ').Trim() + (end < value.Length ? "…" : "");
    }

    private void Details(List<Node> nodes, ConversationSession session)
    {
        var rows = new List<Preview>();
        long user = 0, assistant = 0, reasoning = 0, tools = 0;
        int replies = 0, calls = 0, thoughts = 0;
        foreach (var row in session.Items)
        {
            switch (row.Item)
            {
                case UserMessageItem u:
                    rows.Add(new(u.Id, "用户", Estimate(u.Text), u.Text));
                    user += rows[^1].Tokens;
                    break;
                case AssistantMessageItem a:
                    rows.Add(new(a.Id, "助手", Estimate(a.Text), a.Text));
                    assistant += rows[^1].Tokens;
                    replies++;
                    break;
                case ReasoningItem r:
                    rows.Add(new(r.Id, "推理", Estimate(r.Text), r.Text));
                    reasoning += rows[^1].Tokens;
                    thoughts++;
                    break;
                case DougongDesktop.Ipc.ToolCallItem t:
                    rows.Add(new(t.Id, t.ToolName, Estimate(t.ArgumentsJson) + Estimate(t.ResultText),
                        t.Diagnostic ?? t.ResultText ?? t.ArgumentsJson));
                    tools += rows[^1].Tokens;
                    calls++;
                    break;
            }
        }

        var usage = session.Usage;
        long messages = user + assistant + reasoning + tools;
        long system = (long)(usage?.SystemPromptTokens ?? 0) + (usage?.ToolDefinitionTokens ?? 0);
        long used = usage?.EstimatedContextTokens ?? usage?.VerifiedInputTokens ?? usage?.InputTokens ?? (messages + system);
        var capacity = usage?.ContextWindowTokens;
        var ratio = usage?.WindowRatio;
        if (ratio is null or <= 0 && capacity is > 0) ratio = (double)used / capacity.Value;
        nodes.Add(new Text($"上下文占用约 {used} tok" + (capacity is > 0 ? $" · 窗口 {capacity} tok" : "")));
        if (ratio is { } value && double.IsFinite(value))
            nodes.Add(new Progress { Value = Math.Clamp(value, 0, 1), Max = 1, Label = $"窗口占用 {value:P1}" });
        nodes.Add(new Text($"{Math.Max(session.Trajectory.TurnCount, usage?.TurnCount ?? 0)} 轮 · {usage?.StepCount ?? replies + calls} 步 · 工具 {calls} 次 · 推理 {thoughts} 段"));
        if (usage != null)
        {
            var input = usage.CumulativeInputTokens;
            var cache = input > 0 ? $"{(double)usage.CumulativeCacheReadTokens / input:P0}" : "—";
            var cumulative = (long)input + usage.CumulativeOutputTokens;
            if (cumulative > 0) nodes.Add(new Text($"累计用量 {cumulative} tok · 缓存命中 {cache}"));
            else if (usage.TotalTokens is { } turn) nodes.Add(new Text($"本轮用量 {turn} tok"));
        }
        nodes.Add(new Text("构成估算 · 按会话文本长度统计，可能与模型用量不同"));
        var remainder = system > 0 ? system : Math.Max(0, used - messages);
        var total = Math.Max(1, messages + remainder);
        var parts = new (string Name, long Count)[] {
            (system > 0 ? "系统与工具定义" : "其他未归类", remainder), ("用户", user),
            ("助手", assistant), ("推理", reasoning), ("工具调用", tools) };
        foreach (var (name, count) in parts)
            nodes.Add(new Progress { Value = count, Max = total, Label = $"{name} · {count} tok · {(double)count / total:P0}" });

        nodes.Add(new Text($"消息预览 · {rows.Count} 条"));
        if (rows.Count == 0) nodes.Add(new EmptyState { Title = "暂无可预览的消息" });
        Node Entry(Preview row, bool selected) => new Div
        {
            Key = row.Id, Class = "dg-admin-stack", Children = [
                new Button { Class = selected ? "preview-selected" : "preview-locate",
                    Variant = selected ? ButtonVariant.Secondary : ButtonVariant.Ghost,
                    Rest = selected ? new AttributeDictionary { ["aria-current"] = "true" } : null,
                    Disabled = Locate == null, OnClick = _ => Locate?.Invoke(row.Id),
                    Children = [new Text($"{row.Label} · 约 {row.Tokens} tok · 定位原消息")] },
                new Text(Clip(row.Body))]
        };
        var target = rows.Find(r => r.Id == PreviewId);
        if (target != null) nodes.Add(Entry(target, true));
        var list = rows.AsEnumerable().Reverse().Where(r => r != target).Take(_limit).Select(r => Entry(r, false));
        nodes.Add(new ScrollArea { Class = "dg-snapshot-list", MaxHeight = "260px", ShowFadeMask = true, FadeSizePx = 20,
            Children = [new Div { Class = "dg-snapshot-list-inner", Children = [..list] }] });
        if (rows.Count > _limit + (target == null ? 0 : 1))
            nodes.Add(new Button { Class = "preview-more", Children = [new Text("更早的消息")],
                OnClick = _ => { _limit += PageSize; Refresh(); } });
    }
}
