using System.Text.Json;
using AwA.Arc.Special.Ai;
using Status = DougongDesktop.Ipc.ToolCallStatus;
using ArcStatus = AwA.Arc.Special.Ai.ToolCallStatus;
using ArcItem = AwA.Arc.Special.Ai.ToolCallItem;

namespace DougongDesktop.AwAFrontend;

internal static class ToolCard
{
    public static ToolCallLabels Labels { get; } = CreateLabels();

    private static ToolCallLabels CreateLabels()
    {
        var l = ToolCallLabels.FromLocalization(AwAApplication.EnsureChineseLocalization());
        return new()
        {
            Input = "参数", Output = "结果", Error = "诊断", CopyInput = "复制参数", CopyOutput = "复制结果",
            CopyError = "复制诊断", Copied = "已复制", CopyFailed = "复制失败", ShowLess = "收起",
            ShowMoreLines = n => $"再显示 {n} 行", ShowMoreRows = n => $"再显示 {n} 行",
            EmptyTitle = l.EmptyTitle, Retry = l.Retry, Allow = l.Allow, Deny = l.Deny, ActionName = l.ActionName,
            RunningPlaceholder = "正在等待结果", ApprovalPlaceholder = "请在输入区确认审批请求",
            DeniedPlaceholder = "未完成调用", EmptyOutput = "无输出", RunningStatus = "执行中",
            DeniedMeta = "已中止", ApprovalStatus = "等待审批", DeniedStatus = "已中止",
            FailedStatus = message => message ?? "执行失败", DoneStatus = (summary, duration) => summary ?? duration ?? "已完成",
            Results = n => $"{n} 条结果", Rows = n => $"{n} 行", Fields = n => $"{n} 个字段", Items = n => $"{n} 项",
            Duration = l.Duration, RowName = l.RowName,
            AnnounceRunning = l.AnnounceRunning, AnnounceSuccess = l.AnnounceSuccess,
            AnnounceError = l.AnnounceError, AnnounceApproval = l.AnnounceApproval, AnnounceDenied = l.AnnounceDenied,
            SimulatedNote = l.SimulatedNote, Using = l.Using, Used = l.Used,
            WaitingForApproval = l.WaitingForApproval, Failed = l.Failed
        };
    }

    public static ArcItem Project(DougongDesktop.Ipc.ToolCallItem tool)
    {
        var (status, text) = tool.Status switch
        {
            Status.Requested => (ArcStatus.Running, "已请求"),
            Status.AwaitingApproval => (ArcStatus.Approval, "等待审批"),
            Status.Running => (ArcStatus.Running, "执行中"),
            Status.Succeeded => (ArcStatus.Success, "已完成"),
            Status.Failed => (ArcStatus.Error, "执行失败"),
            Status.Rejected => (ArcStatus.Denied, "已拒绝"),
            Status.Cancelled => (ArcStatus.Error, "已取消"),
            _ => (ArcStatus.Error, "结果未知")
        };
        var timing = new List<string>();
        if (tool.ApprovalElapsed is { } approval) timing.Add($"审批 {approval.TotalMilliseconds:0} ms");
        if (tool.ExecutionElapsed is { } execution) timing.Add($"执行 {execution.TotalMilliseconds:0} ms");
        var output = string.Join("\n", new[] { tool.Diagnostic, tool.ResultText }.Where(s => !string.IsNullOrEmpty(s)).Distinct());
        if (tool.Status == Status.Unknown) output = ("结果未知，请人工核实，不要重试。\n" + output).TrimEnd();
        var trimmed = output.TrimStart();
        return new ArcItem(tool.InvocationId, tool.ToolName, $"{tool.ToolName} · {text}", status, Arguments(tool.ArgumentsJson),
            Summary: timing.Count == 0 ? null : string.Join(" / ", timing),
            Message: status == ArcStatus.Error ? (output.Length > 0 ? output : text) : null, Output: output)
        {
            StructuredOutput = output.Length == 0 ? null :
                (trimmed.StartsWith('{') || trimmed.StartsWith('[')) && ToolCallJsonOutput.TryParse(output, out var json)
                    ? json : new ToolCallTextOutput(output),
            Duration = timing.Count == 0 ? null : tool.ApprovalElapsed.GetValueOrDefault() + tool.ExecutionElapsed.GetValueOrDefault()
        };
    }

    private static IReadOnlyList<ToolCallArgument> Arguments(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                return doc.RootElement.EnumerateObject().Select(p => new ToolCallArgument(p.Name,
                    p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText())).ToArray();
        }
        catch (JsonException) { }
        return [new("原始参数", json)];
    }
}
