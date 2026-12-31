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
    private enum PreviewKind { User, Assistant, Reasoning, Tool }
    private sealed record Preview(string Id, PreviewKind Kind, string Label, long Tokens, string? Body);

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
                    rows.Add(new(u.Id, PreviewKind.User, "用户", Estimate(u.Text), u.Text));
                    user += rows[^1].Tokens;
                    break;
                case AssistantMessageItem a:
                    rows.Add(new(a.Id, PreviewKind.Assistant, "助手", Estimate(a.Text), a.Text));
                    assistant += rows[^1].Tokens;
                    replies++;
                    break;
                case ReasoningItem r:
                    rows.Add(new(r.Id, PreviewKind.Reasoning, "推理", Estimate(r.Text), r.Text));
                    reasoning += rows[^1].Tokens;
                    thoughts++;
                    break;
                case DougongDesktop.Ipc.ToolCallItem t:
                    rows.Add(new(t.Id, PreviewKind.Tool, t.ToolName, Estimate(t.ArgumentsJson) + Estimate(t.ResultText),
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

        var hasRatio = ratio is { } ratioValue && double.IsFinite(ratioValue);
        var clampedRatio = hasRatio ? Math.Clamp(ratio!.Value, 0, 1) : 0;
        var windowTone = clampedRatio >= 0.85
            ? ProgressTone.Danger
            : clampedRatio >= 0.65
                ? ProgressTone.Warning
                : ProgressTone.Accent;

        var turns = Math.Max(session.Trajectory.TurnCount, usage?.TurnCount ?? 0);
        var steps = usage?.StepCount ?? replies + calls;
        var kpis = new List<Node>
        {
            KpiTile(
                "窗口与估算",
                $"上下文占用约 {used} tok" + (capacity is > 0 ? $" · 窗口 {capacity} tok" : ""),
                capacity is > 0 ? null : "基于会话内容估算",
                DesktopIcons.Gauge),
            KpiTile(
                "轮次与步数",
                $"{turns} 轮 · {steps} 步",
                $"工具 {calls} 次 · 推理 {thoughts} 段",
                DesktopIcons.Activity)
        };

        if (usage != null)
        {
            var input = usage.CumulativeInputTokens;
            var cache = input > 0 ? $"{(double)usage.CumulativeCacheReadTokens / input:P0}" : "—";
            var cumulative = (long)input + usage.CumulativeOutputTokens;
            if (cumulative > 0)
            {
                var perfParts = new List<string>();
                if (usage.OutputTokensPerSecond is > 0 and var rate) perfParts.Add($"{rate:0.#} tok/s");
                if (usage.LastTtftMs is > 0 and var ttft) perfParts.Add($"首字 {ttft} ms");
                kpis.Add(KpiTile(
                    "会话用量",
                    $"累计用量 {cumulative} tok · 缓存命中 {cache}",
                    perfParts.Count > 0 ? string.Join(" · ", perfParts) : null,
                    DesktopIcons.ChartLine));
            }
            else if (usage.TotalTokens is { } turn)
            {
                kpis.Add(KpiTile("本轮用量", $"本轮用量 {turn} tok", $"缓存命中 {cache}", DesktopIcons.ChartLine));
            }
        }

        var remainder = Math.Max(0, used - messages - system);
        var total = Math.Max(1, messages + system + remainder);
        var parts = new (string Name, long Count, string ColorVar)[]
        {
            ("系统与工具定义", system, "var(--arc-border-strong)"),
            ("用户", user, "var(--dg-selected)"),
            ("助手", assistant, "var(--arc-success)"),
            ("推理", reasoning, "var(--arc-warning)"),
            ("工具调用", tools, "var(--arc-series-4)"),
            ("其他未归类", remainder, "var(--dg-muted)")
        };

        var barSegments = new List<Node>();
        var legendItems = new List<Node>();
        foreach (var (name, count, colorVar) in parts)
        {
            if (count == 0 && name == "其他未归类") continue;
            if (count > 0)
            {
                barSegments.Add(new Div
                {
                    Style = FormattableString.Invariant($"flex:{count} 1 0%;min-width:3px;height:100%;background-color:{colorVar};")
                });
            }
            legendItems.Add(new Div
            {
                Style = "display:inline-flex;align-items:center;gap:var(--dg-space-1);font-size:var(--arc-type-xs);font-family:var(--dg-font-mono);color:var(--dg-foreground);",
                Children =
                [
                    new Div
                    {
                        Style = $"width:8px;height:8px;border-radius:var(--arc-radius-pill);background-color:{colorVar};flex-shrink:0;"
                    },
                    new Text($"{name} · {count} tok · {(double)count / total:P0}")
                ]
            });
        }

        var telemetryBody = new List<Node> { KpiGrid([.. kpis]) };
        if (hasRatio)
        {
            telemetryBody.Add(new Progress
            {
                Value = clampedRatio,
                Max = 1,
                Tone = windowTone,
                Size = ControlSize.Small,
                Label = $"窗口占用 {ratio!.Value:P1}"
            });
        }
        telemetryBody.Add(new Div { Style = "height:1px;width:100%;background-color:var(--dg-border);" });
        telemetryBody.Add(new Div
        {
            Class = "dg-plugin-row",
            Children =
            [
                new Icon { Document = DesktopIcons.Layers, Size = DesktopIcons.HintSize },
                new Div
                {
                    Style = "font-size:var(--arc-type-xs);color:var(--dg-muted);overflow-wrap:anywhere;min-width:0;",
                    Children = [new Text("构成估算 · 消息按文本长度估算，未归类部分为上下文占用与已知项的差额")]
                }
            ]
        });
        telemetryBody.Add(new Div
        {
            Role = Role.Image,
            AriaLabel = "上下文分类构成分布条",
            Style = "display:flex;width:100%;height:8px;overflow:hidden;border-radius:var(--arc-radius-pill);background-color:var(--dg-subtle);gap:1px;",
            Children = [.. barSegments]
        });
        telemetryBody.Add(new Div
        {
            Style = "display:flex;flex-wrap:wrap;gap:var(--dg-space-1) var(--dg-space-3);min-width:0;",
            Children = [.. legendItems]
        });
        nodes.Add(CtxSection([.. telemetryBody]));

        Node Entry(Preview row, bool selected)
        {
            var (roleVariant, roleIcon) = row.Kind switch
            {
                PreviewKind.User => (BadgeVariant.Accent, DesktopIcons.User),
                PreviewKind.Assistant => (BadgeVariant.Success, DesktopIcons.Sparkles),
                PreviewKind.Reasoning => (BadgeVariant.Warning, DesktopIcons.Brain),
                _ => (BadgeVariant.Secondary, DesktopIcons.Terminal)
            };
            var metaChildren = new List<Node>
            {
                new Icon { Document = roleIcon, Size = DesktopIcons.HintSize },
                CtxBadge(row.Label, roleVariant),
                MonoValue($"约 {row.Tokens} tok", secondary: true)
            };
            if (selected) metaChildren.Add(CtxBadge("当前定位", BadgeVariant.Accent));

            var btnRest = new AttributeDictionary { ["aria-label"] = $"定位原消息：{row.Label}，约 {row.Tokens} tok" };
            if (selected) btnRest["aria-current"] = "true";

            var locateBtn = new Button
            {
                Class = selected ? "preview-selected" : "preview-locate",
                Variant = selected ? ButtonVariant.Secondary : ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Rest = btnRest,
                Disabled = Locate == null,
                OnClick = _ => Locate?.Invoke(row.Id),
                Children =
                [
                    new Text("定位原消息"),
                    new Icon { Document = DesktopIcons.ChevronRight, Size = DesktopIcons.HintSize }
                ]
            };

            return new Div
            {
                Key = row.Id,
                Style = selected
                    ? "display:flex;flex-direction:column;gap:var(--dg-space-1);padding:var(--dg-space-2) var(--dg-space-3);border:1px solid var(--dg-selected);border-radius:var(--dg-radius-control);background-color:var(--dg-bubble);min-width:0;"
                    : "display:flex;flex-direction:column;gap:var(--dg-space-1);padding:var(--dg-space-2) var(--dg-space-3);border:1px solid var(--dg-border);border-radius:var(--dg-radius-control);background-color:var(--dg-background);min-width:0;",
                Children =
                [
                    new Div
                    {
                        Class = "dg-plugin-split",
                        Children =
                        [
                            new Div { Class = "dg-plugin-row", Style = "min-width:0;", Children = [.. metaChildren] },
                            locateBtn
                        ]
                    },
                    new Div
                    {
                        Style = "font-size:var(--arc-type-xs);color:var(--dg-foreground);overflow-wrap:anywhere;line-height:1.4;",
                        Children = [new Text(Clip(row.Body))]
                    }
                ]
            };
        }

        var target = rows.Find(r => r.Id == _previewId);
        var previewHeader = new List<Node>
        {
            new Icon { Document = DesktopIcons.MessageSquare, Size = DesktopIcons.HintSize },
            new Div
            {
                Style = "font-size:var(--arc-type-sm);font-weight:600;color:var(--dg-foreground);",
                Role = Role.Heading,
                Children = [new Text($"消息预览 · {rows.Count} 条")]
            }
        };
        if (target != null) previewHeader.Add(CtxBadge("已定位消息", BadgeVariant.Accent, showDot: true));

        var previewBody = new List<Node>
        {
            new Div { Class = "dg-plugin-row", Style = "min-width:0;", Children = [.. previewHeader] }
        };
        if (rows.Count == 0)
        {
            previewBody.Add(new EmptyState
            {
                Icon = DesktopIcons.MessageSquare,
                Title = "暂无可预览的消息",
                Description = "发送一条消息后，这里会按最新顺序展示各条消息的估算占用并支持定位回跳。"
            });
        }
        else
        {
            if (target != null) previewBody.Add(Entry(target, true));
            var list = rows.AsEnumerable().Reverse().Where(r => r != target).Take(_limit).Select(r => Entry(r, false)).ToList();
            if (list.Count > 0)
            {
                previewBody.Add(new ScrollArea
                {
                    Class = "dg-snapshot-list",
                    MaxHeight = "260px",
                    ShowFadeMask = true,
                    FadeSizePx = 20,
                    Children = [new Div { Class = "dg-snapshot-list-inner", Children = [.. list] }]
                });
            }
            var shown = list.Count + (target == null ? 0 : 1);
            if (rows.Count > shown)
            {
                previewBody.Add(new Div
                {
                    Class = "dg-plugin-split",
                    Children =
                    [
                        SectionNote($"已显示 {shown} / {rows.Count} 条"),
                        new Button
                        {
                            Class = "preview-more",
                            Variant = ButtonVariant.Secondary,
                            Size = ControlSize.Small,
                            OnClick = _ => { _limit += PageSize; Refresh(); },
                            Children =
                            [
                                new Icon { Document = DesktopIcons.ChevronDown, Size = DesktopIcons.HintSize },
                                new Text("更早的消息")
                            ]
                        }
                    ]
                });
            }
        }

        nodes.Add(CtxSection([.. previewBody]));
    }
}
