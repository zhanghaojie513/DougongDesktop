using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AwA.Arc;
using AwA.Arc.Special.Ai;
using AwAUI.Svg;
using AwAUI.UI;
using DougongDesktop.Presentation;
using DougongDesktop.Ui.Core;
using Button = AwA.Arc.Button;
using Input = AwA.Arc.Input;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private string? _traceTurn;
    private string? _traceEvent;
    private string _traceSearch = "";
    private readonly Ref<Element> _traceResults = new();
    private string _traceFilter = "";
    private int _traceLimit;
    private string _traceDetailTab = "all";
    private string? _traceDetailEvent;
    private readonly Ref<Element> _traceDetailHeader = new();
    private IReadOnlyList<TrajectoryTurnView>? _turns;

    private void SelectTraceEvent(string turnId, string? eventId)
    {
        _traceTurn = turnId;
        _traceEvent = eventId;
        if (eventId is null)
        {
            _traceDetailTab = "all";
            _traceDetailEvent = null;
        }
        RefreshContent();
        if (eventId is not null) RevealResult(_traceDetailHeader);
    }
    private TrajectoryTurnView? _plotted;
    private AgentTimelineRun? _run;

    private void ResetTrajectory()
    {
        _traceTurn = _traceEvent = null;
        _traceSearch = _traceFilter = "";
        _traceLimit = 40;
        _traceDetailTab = "all";
        _traceDetailEvent = null;
        _range = null;
        _drag = null;
        _lastClick = null;
        _foldedTurns.Clear();
        _foldedCalls.Clear();
        _foldedChildren.Clear();
        _turns = null;
        _plotted = null;
        _run = null;
    }

    private static readonly AgentTimelineLabels TraceLabels = CreateTraceLabels();

    private static AgentTimelineLabels CreateTraceLabels()
    {
        var labels = AgentTimelineLabels.FromLocalization(AwAApplication.EnsureChineseLocalization());
        labels.Spans = "执行时间线";
        return labels;
    }

    private static AgentTimelineRun Timeline(TrajectoryTurnView turn)
    {
        var run = new AgentTimelineRun { Title = turn.Title, StartedAt = turn.StartedAt, Duration = turn.DurationSeconds };
        foreach (var agent in turn.Agents)
            run.Agents.Add(new(agent.Id, agent.Name, agent.ModelName ?? "") { Role = agent.Role });
        foreach (var span in turn.Spans)
        {
            var kind = span.Kind switch
            {
                TrajectorySpanKind.Tool => AgentTimelineSpanKind.Tool,
                TrajectorySpanKind.Waiting => AgentTimelineSpanKind.Waiting,
                _ => AgentTimelineSpanKind.Thinking
            };
            run.Spans.Add(new(span.Id, span.AgentId, span.Label, kind, span.StartSeconds, span.EndSeconds ?? double.NaN,
                Status: span.Status == TrajectorySpanStatus.Failed ? AgentTimelineSpanStatus.Failed : AgentTimelineSpanStatus.Ok,
                Detail: span.Detail) { Tool = span.ToolName });
        }
        foreach (var handoff in turn.Handoffs)
            run.Handoffs.Add(new(handoff.FromAgentId, handoff.ToAgentId, handoff.AtSeconds, handoff.Label));
        return run;
    }

    private static SvgDocument TraceKindIcon(TrajectoryEventKind kind) => kind switch
    {
        TrajectoryEventKind.User => DesktopIcons.User,
        TrajectoryEventKind.Reasoning => DesktopIcons.Brain,
        TrajectoryEventKind.Assistant => DesktopIcons.Sparkles,
        TrajectoryEventKind.Waiting => DesktopIcons.Activity,
        TrajectoryEventKind.Subtool => DesktopIcons.Users,
        _ => DesktopIcons.Code
    };

    private static string TraceKindColorToken(TrajectoryEventKind kind, TrajectorySpanStatus status)
    {
        if (status == TrajectorySpanStatus.Failed) return "var(--arc-danger)";
        return kind switch
        {
            TrajectoryEventKind.User => "var(--arc-success)",
            TrajectoryEventKind.Reasoning or TrajectoryEventKind.Assistant => "var(--dg-selected)",
            _ => "var(--arc-warning)"
        };
    }

    private static BadgeVariant TraceKindBadgeVariant(TrajectoryEventRow row)
    {
        if (row.Status == TrajectorySpanStatus.Failed) return BadgeVariant.Danger;
        return row.Kind switch
        {
            TrajectoryEventKind.User => BadgeVariant.Success,
            TrajectoryEventKind.Tool or TrajectoryEventKind.Waiting or TrajectoryEventKind.Subtool => BadgeVariant.Warning,
            _ => BadgeVariant.Secondary
        };
    }

    private static string TraceClip(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var clean = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return clean.Length <= maxLength ? clean : clean[..maxLength] + "…";
    }

    private static Badge TraceTurnStatusBadge(TurnStatus status) => status switch
    {
        TurnStatus.Running => TraceBadge("运行中", BadgeVariant.Success, showDot: true),
        TurnStatus.Failed => TraceBadge("失败", BadgeVariant.Danger, showDot: true),
        TurnStatus.Cancelled => TraceBadge("已取消", BadgeVariant.Warning),
        _ => TraceBadge("已完成", BadgeVariant.Secondary)
    };

    private static string TraceTurnTitle(TrajectoryTurnView turn, int maxLength)
    {
        var prefix = $"第 {turn.TurnNumber} 轮";
        var raw = (turn.Title ?? "").Trim();
        if (raw.Length == 0) return prefix;
        var full = raw.StartsWith(prefix, StringComparison.Ordinal) ? raw : $"{prefix} · {raw}";
        return TraceClip(full, maxLength);
    }

    private static string TraceFormatJson(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
            {
                Indented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }))
            {
                doc.WriteTo(writer);
            }
            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch
        {
            return raw;
        }
    }

    private static Div TraceKvItem(string label, string value, bool mono = false, string? valueColor = null) =>
        new()
        {
            Style = "display:flex;flex-direction:column;gap:2px;min-width:112px;flex:1 1 132px;"
                + "padding:var(--dg-space-2) var(--dg-space-3);border-radius:var(--dg-radius-control);"
                + "background-color:var(--dg-subtle);border:1px solid var(--dg-border);",
            Children =
            [
                new Div
                {
                    Style = "font-size:var(--arc-type-xs);color:var(--dg-muted);",
                    Children = [new Text(label)]
                },
                new Div
                {
                    Style = (mono ? "font-family:var(--dg-font-mono);" : "")
                        + $"font-size:var(--arc-type-sm);font-weight:600;color:{valueColor ?? "var(--dg-foreground)"};overflow-wrap:anywhere;",
                    Children = [new Text(value)]
                }
            ]
        };

    private Node TraceDetailSection(string key, string label, string content, bool mono) =>
        new Div
        {
            Style = "display:flex;flex-direction:column;gap:var(--dg-space-1);padding:var(--dg-space-2) var(--dg-space-3);"
                + "border:1px solid var(--dg-border);border-radius:var(--dg-radius-control);background-color:var(--dg-background);",
            Children =
            [
                new Div
                {
                    Style = "display:flex;align-items:center;justify-content:space-between;gap:var(--dg-space-2);",
                    Children =
                    [
                        new Div
                        {
                            Style = "font-size:var(--arc-type-xs);font-weight:600;color:var(--dg-muted);",
                            Children = [new Text(label)]
                        },
                        CopyIconBtn(content, $"复制{label}")
                    ]
                },
                ExpandableTextBlock(key, content, "260px", mono: mono)
            ]
        };

    private Node BuildTraceInspector(
        ConversationSession session,
        TrajectoryTurnView turn,
        TrajectoryEventRow selected,
        Action<string?> select)
    {
        var eventKey = $"{turn.TurnId}:{selected.Id}";
        if (!string.Equals(_traceDetailEvent, eventKey, StringComparison.Ordinal))
        {
            _traceDetailEvent = eventKey;
            _traceDetailTab = "all";
        }

        var hasContent = !string.IsNullOrEmpty(selected.FullContent);
        var hasArgs = !string.IsNullOrEmpty(selected.ArgumentsJson);
        var hasResult = !string.IsNullOrEmpty(selected.ResultText) || !string.IsNullOrEmpty(selected.Diagnostic);
        var tabs = new List<(string Id, string Label)> { ("all", "全部") };
        if (hasArgs) tabs.Add(("payload", "参数"));
        else if (hasContent) tabs.Add(("raw", "原始内容"));
        if (hasResult) tabs.Add(("result", "结果"));
        tabs.Add(("timing", "计时"));

        if (!tabs.Any(t => t.Id == _traceDetailTab))
            _traceDetailTab = "all";

        var durSeconds = selected.EndSeconds is { } end ? Math.Max(0, end - selected.StartSeconds) : (double?)null;
        var durLabel = selected.IsRunning ? "运行中" : durSeconds is { } d ? TraceFormatSeconds(d) : "—";
        var statusBadge = selected.Status == TrajectorySpanStatus.Failed
            ? TraceBadge("失败", BadgeVariant.Danger, showDot: true)
            : selected.IsRunning
                ? TraceBadge("运行中", BadgeVariant.Success, showDot: true)
                : TraceBadge("已完成", BadgeVariant.Secondary);

        var body = new List<Node>
        {
            new Div
            {
                Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-1);",
                Children =
                [
                    .. tabs.Select(tab => (Node)SelectedBtn(
                        tab.Label,
                        () => { _traceDetailTab = tab.Id; RefreshContent(); },
                        "trace-detail-tab",
                        _traceDetailTab == tab.Id))
                ]
            }
        };

        var showAll = _traceDetailTab == "all";

        if (showAll || _traceDetailTab == "timing")
        {
            var kvItems = new List<Node>
            {
                TraceKvItem("轮次 / 步骤", $"第 {selected.TurnNumber} 轮 · 第 {Math.Max(1, selected.StepNumber)} 步", mono: true),
                TraceKvItem("开始时间", selected.StartedAt.ToLocalTime().ToString(
                    _traceDetailTab == "timing" ? "yyyy-MM-dd HH:mm:ss.fff" : "HH:mm:ss.fff",
                    CultureInfo.InvariantCulture), mono: true),
                TraceKvItem("轮内偏移", "+" + TraceFormatSeconds(selected.StartSeconds), mono: true),
                TraceKvItem("耗时", durLabel, mono: true,
                    valueColor: selected.Status == TrajectorySpanStatus.Failed ? "var(--arc-danger)" : null)
            };
            if (!string.IsNullOrWhiteSpace(selected.ToolName))
                kvItems.Add(TraceKvItem("工具", selected.ToolName, mono: true));
            if (!string.IsNullOrWhiteSpace(selected.ModelName))
                kvItems.Add(TraceKvItem("模型", selected.ModelName, mono: true));
            if (_traceDetailTab == "timing")
            {
                kvItems.Add(TraceKvItem("Unix 时间戳", $"{selected.StartedAt.ToUnixTimeMilliseconds()} ms", mono: true));
                kvItems.Add(TraceKvItem("计时来源", selected.IsRunning ? "会话时间戳（运行中）" : "会话时间戳"));
            }

            body.Add(new Div
            {
                Style = "display:flex;flex-wrap:wrap;gap:var(--dg-space-2);",
                Children = [.. kvItems]
            });

            if (_traceDetailTab == "timing" && durSeconds is { } measured)
            {
                var ratio = turn.DurationSeconds > 0 ? Math.Clamp(measured / turn.DurationSeconds, 0.02, 1.0) : 0;
                var pct = Math.Round(ratio * 100);
                body.Add(new Div
                {
                    Style = "display:flex;flex-direction:column;gap:var(--dg-space-1);padding:var(--dg-space-2) var(--dg-space-3);"
                        + "border:1px solid var(--dg-border);border-radius:var(--dg-radius-control);background-color:var(--dg-background);",
                    Children =
                    [
                        new Div
                        {
                            Style = "display:flex;align-items:center;justify-content:space-between;gap:var(--dg-space-2);font-size:var(--arc-type-xs);color:var(--dg-muted);",
                            Children =
                            [
                                new Text("占本轮耗时比例"),
                                new Div
                                {
                                    Style = "font-family:var(--dg-font-mono);color:var(--dg-foreground);",
                                    Children = [new Text($"{pct:0}% · {TraceFormatSeconds(measured)} / {TraceFormatSeconds(turn.DurationSeconds)}")]
                                }
                            ]
                        },
                        new Div
                        {
                            Style = "width:100%;height:6px;border-radius:var(--arc-radius-pill);background-color:var(--dg-subtle);overflow:hidden;",
                            Children =
                            [
                                new Div
                                {
                                    Style = FormattableString.Invariant(
                                        $"width:{ratio * 100:0.##}%;height:100%;background-color:{TraceKindColorToken(selected.Kind, selected.Status)};border-radius:var(--arc-radius-pill);")
                                }
                            ]
                        }
                    ]
                });
            }
        }

        if (showAll && selected.Kind == TrajectoryEventKind.Subtool &&
            turn.Spans.FirstOrDefault(s => s.Id == selected.Id) is { } span)
        {
            if (session.Tasks.Agents.TryGetValue(span.AgentId, out var child))
            {
                body.Add(TraceDetailSection(
                    $"trace:{turn.TurnId}:{selected.Id}:智能体",
                    "智能体",
                    $"{child.Label} · {AgentState(child.State)} · 工具轮次 {child.ToolRounds?.ToString() ?? "未知"}",
                    mono: false));
            }
            if (session.Tasks.Results.TryGetValue(span.AgentId, out var outcome) &&
                (outcome.Text ?? outcome.Diagnostic) is { Length: > 0 } outcomeText)
            {
                body.Add(TraceDetailSection(
                    $"trace:{turn.TurnId}:{selected.Id}:已领取的结果",
                    "已领取的结果",
                    outcomeText,
                    mono: false));
            }
            var links = turn.Handoffs.Where(h => h.FromAgentId == span.AgentId || h.ToAgentId == span.AgentId).ToArray();
            if (links.Length > 0)
            {
                string Name(string id) => turn.Agents.FirstOrDefault(a => a.Id == id)?.Name ?? id;
                var handoffRows = new List<Node>();
                var linkIdx = 0;
                foreach (var link in links)
                {
                    var lKey = linkIdx++;
                    handoffRows.Add(new Div
                    {
                        Key = $"handoff:{lKey}",
                        Style = "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);"
                            + "padding:var(--dg-space-1) var(--dg-space-2);border-radius:var(--dg-space-1);background-color:var(--dg-subtle);",
                        Children =
                        [
                            new Div
                            {
                                Style = "display:flex;align-items:center;gap:var(--dg-space-1);font-size:var(--arc-type-sm);color:var(--dg-foreground);",
                                Children =
                                [
                                    new Icon { Key = $"handoff-icon:{lKey}", Document = DesktopIcons.GitBranch, Size = DesktopIcons.HintSize },
                                    new Text($"{Name(link.FromAgentId)} → {Name(link.ToAgentId)}")
                                ]
                            },
                            TraceMetaPill("+" + TraceFormatSeconds(link.AtSeconds), mono: true)
                        ]
                    });
                }
                body.Add(new Div
                {
                    Style = "display:flex;flex-direction:column;gap:var(--dg-space-1);padding:var(--dg-space-2) var(--dg-space-3);"
                        + "border:1px solid var(--dg-border);border-radius:var(--dg-radius-control);background-color:var(--dg-background);",
                    Children =
                    [
                        new Div
                        {
                            Style = "font-size:var(--arc-type-xs);font-weight:600;color:var(--dg-muted);",
                            Children = [new Text($"智能体交接（{links.Length}）")]
                        },
                        .. handoffRows
                    ]
                });
            }
        }

        if ((showAll || _traceDetailTab == "result") && !string.IsNullOrEmpty(selected.Diagnostic))
        {
            if (selected.Diagnostic.Length <= 240)
            {
                body.Add(new Alert
                {
                    Tone = AlertTone.Danger,
                    Title = "错误诊断",
                    Description = selected.Diagnostic
                });
            }
            else
            {
                body.Add(TraceDetailSection(
                    $"trace:{turn.TurnId}:{selected.Id}:诊断",
                    "错误诊断",
                    selected.Diagnostic,
                    mono: true));
            }
        }

        if ((showAll || _traceDetailTab == "raw") && !string.IsNullOrEmpty(selected.FullContent))
        {
            body.Add(TraceDetailSection(
                $"trace:{turn.TurnId}:{selected.Id}:内容",
                "内容",
                selected.FullContent,
                mono: false));
        }

        if ((showAll || _traceDetailTab == "payload") && !string.IsNullOrEmpty(selected.ArgumentsJson))
        {
            body.Add(TraceDetailSection(
                $"trace:{turn.TurnId}:{selected.Id}:参数",
                "参数",
                TraceFormatJson(selected.ArgumentsJson),
                mono: true));
        }

        if ((showAll || _traceDetailTab == "result") && !string.IsNullOrEmpty(selected.ResultText))
        {
            body.Add(TraceDetailSection(
                $"trace:{turn.TurnId}:{selected.Id}:结果",
                "结果",
                selected.ResultText,
                mono: true));
        }

        var inspectorHeader = new Div
        {
            Ref = _traceDetailHeader,
            Style = "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
            Children =
            [
                new Div
                {
                    Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                    Children =
                    [
                        new Icon { Document = TraceKindIcon(selected.Kind), Size = DesktopIcons.ActionSize },
                        TraceBadge(selected.RoleLabel, TraceKindBadgeVariant(selected)),
                        statusBadge,
                        new Div
                        {
                            Style = "font-weight:600;color:var(--dg-foreground);overflow-wrap:anywhere;",
                            Children = [new Text(selected.Title)]
                        }
                    ]
                },
                TraceIconBtn(DesktopIcons.X, "关闭详情", () => select(null), "trace-close", ghost: true)
            ]
        };
        var inspectorNodes = new List<Node>
        {
            inspectorHeader,
            Note($"{selected.RoleLabel} · {(string.IsNullOrWhiteSpace(selected.ModelName) ? "默认模型" : selected.ModelName)} · {selected.StartedAt.ToLocalTime():HH:mm:ss.fff} · 耗时 {durLabel}")
        };
        inspectorNodes.AddRange(body);
        return Box("dg-admin-item", [.. inspectorNodes]);
    }

    private void Trajectory(List<Node> content, ConversationSession session)
    {
        var turns = _turns ??= session.Trajectory.BuildViews();
        if (turns.Count == 0)
        {
            content.Add(new EmptyState
            {
                Icon = DesktopIcons.ChartLine,
                Title = "还没有运行轨迹",
                Description = "发送消息后，这里会按「输入 / 模型 / 工具」泳道与轮次账本记录每次思考、工具调用与子智能体执行。"
            });
            return;
        }

        var query = _traceSearch.Trim();
        bool MatchesQuery(TrajectoryEventRow row)
        {
            bool Contains(string? value) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
            return query.Length == 0 || Contains(row.Title) || Contains(row.FullContent) || Contains(row.Preview) ||
                Contains(row.ToolName) || Contains(row.ArgumentsJson) || Contains(row.ResultText) ||
                Contains(row.Diagnostic) || Contains(row.ModelName) || Contains(row.Id);
        }
        bool Match(TrajectoryEventRow row)
        {
            if (_traceFilter == "tools" && row.Kind is not (TrajectoryEventKind.Tool or TrajectoryEventKind.Waiting)) return false;
            if (_traceFilter == "agents" && row.Kind != TrajectoryEventKind.Subtool) return false;
            if (_traceFilter == "failed" && row.Status != TrajectorySpanStatus.Failed) return false;
            return MatchesQuery(row);
        }
        void Filter(string text, string filter)
        {
            _traceSearch = text;
            _traceFilter = filter;
            _traceTurn = _traceEvent = null;
            _traceDetailTab = "all";
            _traceDetailEvent = null;
            _traceLimit = 40;
            RefreshContent();
        }

        var bands = Bands(turns);
        var scopedRows = bands.Where(b => InRange(b) && MatchesQuery(b.Row)).Select(b => b.Row).ToArray();
        var allCount = scopedRows.Length;
        var toolsCount = scopedRows.Count(r => r.Kind is TrajectoryEventKind.Tool or TrajectoryEventKind.Waiting);
        var agentsCount = scopedRows.Count(r => r.Kind == TrajectoryEventKind.Subtool);
        var failedCount = scopedRows.Count(r => r.Status == TrajectorySpanStatus.Failed);

        Node Choice(string text, int count, string filter) => SelectedBtn(
            $"{text} · {count}",
            () =>
            {
                Filter(_traceSearch, filter);
                if (filter.Length != 0 && count > 0) RevealResult(_traceResults);
            },
            "trace-" + (filter.Length == 0 ? "all" : filter),
            _traceFilter == filter);

        var searchInput = new Input
        {
            Id = "trace-search",
            Leading = new Icon { Document = DesktopIcons.Search, Size = DesktopIcons.HintSize },
            Placeholder = "搜索全部轮次的消息、工具、参数或结果",
            Rest = new AttributeDictionary { ["aria-label"] = "搜索轨迹事件" },
            Value = _traceSearch,
            ValueChanged = text => Filter(text, _traceFilter)
        };

        var searchRow = new Div
        {
            Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
            Children =
            [
                new Div { Style = "flex:1 1 200px;min-width:0;", Children = [searchInput] },
                TraceIconBtn(DesktopIcons.X, "清除筛选", () => Filter("", ""), "trace-clear", ghost: true),
                TraceIconBtn(DesktopIcons.Brain, "管理子智能体", () => Open(Section.Agents), "trace-manage", ghost: true)
            ]
        };
        var filterRow = new Div
        {
            Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-1);min-width:0;",
            Children =
            [
                Choice("全部", allCount, ""),
                Choice("工具与审批", toolsCount, "tools"),
                Choice("子智能体", agentsCount, "agents"),
                Choice("失败", failedCount, "failed")
            ]
        };

        if (session.Tasks.AgentError is { } error)
            content.Add(new Alert { Tone = AlertTone.Danger, Title = "子智能体同步异常", Description = error });

        Overview(content, bands, Match, searchRow, filterRow);

        var events = bands.Where(b => InRange(b) && Match(b.Row)).ToLookup(b => b.Turn.TurnId, b => b.Row);
        var matches = turns.Where(t => events.Contains(t.TurnId) ||
            (query.Length == 0 && _traceFilter.Length == 0 && _range == null)).ToArray();
        if (matches.Length == 0)
        {
            content.Add(new EmptyState
            {
                Icon = DesktopIcons.Search,
                Title = "没有匹配的事件",
                Description = _range != null
                    ? "当前时间范围与筛选条件下没有事件，可调整关键词或恢复全部范围。"
                    : "当前筛选条件下没有匹配的轨迹事件，可尝试清空关键词或切换分类。",
                ActionLabel = "重置筛选",
                OnAction = () => { _range = null; _drag = null; Filter("", ""); }
            });
            return;
        }

        var index = Array.FindIndex(matches, t => t.TurnId == _traceTurn);
        if (index < 0) index = matches.Length - 1;
        var turn = matches[index];
        void Move(int next)
        {
            _traceTurn = matches[next].TurnId;
            _traceEvent = null;
            _traceDetailTab = "all";
            _traceDetailEvent = null;
            _traceLimit = 40;
            RefreshContent();
        }
        var rows = events[turn.TurnId].ToArray();
        if (!ReferenceEquals(turn, _plotted))
        {
            _plotted = turn;
            _run = Timeline(turn);
        }
        void Select(string? id) => SelectTraceEvent(turn.TurnId, id);

        var turnHasFailedSpan = turn.Spans.Any(s => s.Status == TrajectorySpanStatus.Failed);
        var turnHeaderLeft = new List<Node> { TraceTurnStatusBadge(turn.Status) };
        if (turn.Status == TurnStatus.Completed && turnHasFailedSpan)
            turnHeaderLeft.Add(TraceBadge("含失败项", BadgeVariant.Danger, showDot: true));
        turnHeaderLeft.Add(new Div
        {
            Style = "font-weight:600;color:var(--dg-foreground);overflow-wrap:anywhere;",
            Children = [new Text(TraceTurnTitle(turn, 48))]
        });
        var turnSummaryText = $"{turn.StartedAt.ToLocalTime():MM-dd HH:mm:ss} · 耗时 {TraceFormatSeconds(turn.DurationSeconds)} · {rows.Length} 个事件 · {turn.Handoffs.Count} 次交接"
            + (turn.Agents.Count > 1 ? $" · {turn.Agents.Count - 1} 个子智能体" : "");
        turnHeaderLeft.Add(Note(turnSummaryText));

        content.Add(Box("dg-admin-item",
            new Div
            {
                Style = "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                Children =
                [
                    new Div
                    {
                        Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                        Children = [.. turnHeaderLeft]
                    },
                    new Div
                    {
                        Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-1);flex-shrink:0;",
                        Children =
                        [
                            TraceIconBtn(DesktopIcons.ArrowLeft, "上一轮", () => Move(index - 1), "trace-prev", disabled: index == 0, ghost: true),
                            TraceMetaPill($"{index + 1} / {matches.Length}", mono: true),
                            TraceIconBtn(DesktopIcons.ChevronRight, "下一轮", () => Move(index + 1), "trace-next", disabled: index == matches.Length - 1, ghost: true)
                        ]
                    }
                ]
            },
            new AgentTimeline
            {
                Key = turn.TurnId,
                Run = _run,
                Labels = TraceLabels,
                AutoPlay = false,
                IsLive = turn.Status == TurnStatus.Running,
                OnSpanSelected = span => Select(span?.Id)
            }));

        if (turn.Events?.FirstOrDefault(e => e.Id == _traceEvent) is { } selected)
            content.Add(BuildTraceInspector(session, turn, selected, Select));

        int remaining = _traceLimit;
        bool hasMore = false;
        // Always include the selected turn, even when it predates the current page.
        foreach (var group in matches.Reverse().Where(t => t != turn).Prepend(turn))
        {
            if (remaining <= 0) { hasMore = true; break; }
            var id = group.TurnId;
            var groupEvents = events[id].ToArray();
            var folded = _foldedTurns.Contains(id);
            var groupNodes = new List<Node>();

            var groupFailedCount = groupEvents.Count(e => e.Status == TrajectorySpanStatus.Failed);
            var groupToolCount = groupEvents.Count(e => e.Kind is TrajectoryEventKind.Tool or TrajectoryEventKind.Subtool);
            var groupHeaderBtn = new Button
            {
                Key = id,
                Class = "trace-group",
                Variant = ButtonVariant.Ghost,
                Rest = new AttributeDictionary { ["aria-expanded"] = folded ? "false" : "true" },
                Children =
                [
                    new Icon { Key = $"group-icon:{id}", Document = folded ? DesktopIcons.ChevronRight : DesktopIcons.ChevronDown, Size = DesktopIcons.HintSize },
                    new Text($"{(folded ? "展开" : "折叠")}第 {group.TurnNumber} 轮 · {groupEvents.Length} 个事件")
                ],
                OnClick = _ => { Toggle(_foldedTurns, id); RefreshContent(); }
            };

            var groupRightMeta = new List<Node>();
            if (id == turn.TurnId && matches.Length > 1)
                groupRightMeta.Add(TraceBadge("当前轮次"));
            if (groupToolCount > 0)
                groupRightMeta.Add(TraceMetaPill($"{groupToolCount} 工具", mono: true));
            if (group.Status == TurnStatus.Cancelled)
                groupRightMeta.Add(TraceBadge("已取消", BadgeVariant.Warning));
            else if (groupFailedCount > 0)
                groupRightMeta.Add(TraceBadge($"失败 {groupFailedCount}", BadgeVariant.Danger, showDot: true));
            else if (group.Status == TurnStatus.Failed)
                groupRightMeta.Add(TraceBadge("失败", BadgeVariant.Danger, showDot: true));
            groupRightMeta.Add(TraceMetaPill(
                group.Status == TurnStatus.Running ? "运行中" : TraceFormatSeconds(group.DurationSeconds),
                mono: true,
                toneColor: group.Status == TurnStatus.Running ? "var(--dg-selected)" : null));

            groupNodes.Add(new Div
            {
                Ref = id == turn.TurnId ? _traceResults : null,
                Style = "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);"
                    + "padding:var(--dg-space-1) var(--dg-space-3);background-color:var(--dg-subtle);"
                    + "border-radius:var(--dg-radius-control) var(--dg-radius-control) 0 0;min-width:0;",
                Children =
                [
                    new Div
                    {
                        Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                        Children = [groupHeaderBtn]
                    },
                    new Div
                    {
                        Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-1);flex-shrink:0;",
                        Children = [.. groupRightMeta]
                    }
                ]
            });

            if (!folded)
            {
                var allTurnEvents = group.Events ?? [];
                var parents = allTurnEvents.ToDictionary(e => e.Id, e => e.ParentId);
                var callChildCounts = allTurnEvents
                    .Where(e => e.Kind is TrajectoryEventKind.Tool or TrajectoryEventKind.Waiting && e.ParentId != null)
                    .GroupBy(e => e.ParentId!, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
                var subChildCounts = allTurnEvents
                    .Where(e => e.Kind == TrajectoryEventKind.Subtool && e.ParentId != null)
                    .GroupBy(e => e.ParentId!, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

                bool Hidden(TrajectoryEventRow row)
                {
                    if (row.ParentId is not { } parent) return false;
                    if (_foldedCalls.Contains((id, parent))) return true;
                    return row.Kind == TrajectoryEventKind.Subtool && (_foldedChildren.Contains((id, parent)) ||
                        parents.GetValueOrDefault(parent) is { } grand && _foldedCalls.Contains((id, grand)));
                }

                var visible = groupEvents.Where(row => !Hidden(row)).ToArray();
                if (visible.Length > remaining) hasMore = true;
                var maxRowDur = Math.Max(
                    0.05,
                    Math.Max(group.DurationSeconds,
                        visible.Select(r => r.EndSeconds is { } e ? Math.Max(0, e - r.StartSeconds) : 0).DefaultIfEmpty(0).Max()));
                var lastStep = -1;

                foreach (var row in visible.Take(remaining))
                {
                    if (row.StepNumber > 0 && row.StepNumber != lastStep &&
                        row.Kind is TrajectoryEventKind.Reasoning or TrajectoryEventKind.Assistant)
                    {
                        lastStep = row.StepNumber;
                        groupNodes.Add(new Div
                        {
                            Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);"
                                + "padding:var(--dg-space-1) var(--dg-space-3);border-top:1px solid var(--dg-border);"
                                + "background-color:var(--dg-surface);font-family:var(--dg-font-mono);font-size:var(--arc-type-xs);color:var(--dg-muted);",
                            Children =
                            [
                                TraceDot("var(--dg-muted)"),
                                new Text($"步骤 #{row.StepNumber}" + (string.IsNullOrWhiteSpace(row.ModelName) ? "" : $" · {row.ModelName}"))
                            ]
                        });
                    }

                    var isSelected = id == turn.TurnId && _traceEvent == row.Id;
                    var durSeconds = row.EndSeconds is { } end ? Math.Max(0, end - row.StartSeconds) : (double?)null;
                    var timingText = row.IsRunning ? "运行中" : durSeconds is { } d ? TraceFormatSeconds(d) : "—";
                    var colorToken = TraceKindColorToken(row.Kind, row.Status);
                    var indentStyle = row.Kind switch
                    {
                        TrajectoryEventKind.Tool or TrajectoryEventKind.Waiting =>
                            "margin-left:var(--dg-space-3);padding-left:var(--dg-space-3);border-left:2px solid var(--dg-border);",
                        TrajectoryEventKind.Subtool =>
                            "margin-left:var(--dg-space-5);padding-left:var(--dg-space-3);border-left:2px solid var(--dg-selected);",
                        _ => "padding-left:var(--dg-space-3);"
                    };

                    var rowLeft = new List<Node>();
                    var hasCalls = row.Kind is TrajectoryEventKind.Reasoning or TrajectoryEventKind.Assistant &&
                        callChildCounts.TryGetValue(row.Id, out var cCount) && cCount > 0;
                    var hasSubs = row.Kind == TrajectoryEventKind.Tool &&
                        subChildCounts.TryGetValue(row.Id, out var sCount) && sCount > 0;
                    var childTotal = hasCalls ? callChildCounts[row.Id] : hasSubs ? subChildCounts[row.Id] : 0;
                    if (childTotal > 0)
                    {
                        var foldSet = hasCalls ? _foldedCalls : _foldedChildren;
                        var rowFolded = foldSet.Contains((id, row.Id));
                        var capturedRowId = row.Id;
                        rowLeft.Add(new Button
                        {
                            Key = $"fold:{id}:{capturedRowId}",
                            Class = "trace-row-fold",
                            Variant = ButtonVariant.Ghost,
                            Rest = new AttributeDictionary
                            {
                                ["aria-label"] = rowFolded ? "展开子项" : "折叠子项",
                                ["aria-expanded"] = rowFolded ? "false" : "true"
                            },
                            Children = [new Icon { Key = $"fold-icon:{id}:{capturedRowId}", Document = rowFolded ? DesktopIcons.ChevronRight : DesktopIcons.ChevronDown, Size = DesktopIcons.HintSize }],
                            OnClick = _ => { Toggle(foldSet, (id, capturedRowId)); RefreshContent(); }
                        });
                    }

                    var eventBtn = SelectedBtn(
                        $"{row.StepNumber} · {row.RoleLabel} · {TraceClip(row.Title, 44)}",
                        () => SelectTraceEvent(id, row.Id),
                        "trace-event",
                        isSelected);
                    eventBtn.Children =
                    [
                        TraceDot(colorToken),
                        new Icon { Key = $"row-icon:{id}:{row.Id}", Document = TraceKindIcon(row.Kind), Size = DesktopIcons.HintSize },
                        new Text($"{row.StepNumber} · {row.RoleLabel} · {TraceClip(row.Title, 44)}")
                    ];
                    rowLeft.Add(eventBtn);

                    if (childTotal > 0)
                    {
                        var foldSet = hasCalls ? _foldedCalls : _foldedChildren;
                        if (foldSet.Contains((id, row.Id)))
                            rowLeft.Add(TraceBadge($"已折叠 {childTotal} 项"));
                    }
                    if (!string.IsNullOrWhiteSpace(row.ToolName))
                        rowLeft.Add(TraceMetaPill(row.ToolName, mono: true));

                    var rowRight = new List<Node>();
                    if (row.Status == TrajectorySpanStatus.Failed)
                        rowRight.Add(TraceBadge("失败", BadgeVariant.Danger, showDot: true));
                    else if (row.IsRunning)
                        rowRight.Add(TraceBadge("运行中", BadgeVariant.Success, showDot: true));

                    rowRight.Add(new Div
                    {
                        Style = $"font-family:var(--dg-font-mono);font-size:var(--arc-type-xs);color:{(row.Status == TrajectorySpanStatus.Failed ? "var(--arc-danger)" : "var(--dg-muted)")};white-space:nowrap;",
                        Children = [new Text($"+{TraceFormatSeconds(row.StartSeconds)} · {timingText}")]
                    });

                    var barRatio = durSeconds is { } measured ? Math.Clamp(measured / maxRowDur, 0.08, 1.0) : (row.IsRunning ? 0.45 : 0.08);
                    rowRight.Add(new Div
                    {
                        Style = "width:40px;height:4px;border-radius:var(--arc-radius-pill);background-color:var(--dg-subtle);overflow:hidden;flex-shrink:0;",
                        Children =
                        [
                            new Div
                            {
                                Style = FormattableString.Invariant(
                                    $"width:{barRatio * 100:0.#}%;height:100%;background-color:{colorToken};border-radius:var(--arc-radius-pill);")
                            }
                        ]
                    });

                    var rowLines = new List<Node>
                    {
                        new Div
                        {
                            Style = "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                            Children =
                            [
                                new Div
                                {
                                    Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-1);min-width:0;",
                                    Children = [.. rowLeft]
                                },
                                new Div
                                {
                                    Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);flex-shrink:0;",
                                    Children = [.. rowRight]
                                }
                            ]
                        }
                    };

                    var preview = TraceClip(row.Preview, 120);
                    if (preview.Length > 0 && !string.Equals(preview, row.Title, StringComparison.Ordinal))
                    {
                        rowLines.Add(new Div
                        {
                            Style = "font-size:var(--arc-type-xs);color:var(--dg-muted);padding-left:var(--dg-space-2);overflow-wrap:anywhere;",
                            Children = [new Text(preview)]
                        });
                    }

                    var entry = new Div
                    {
                        Key = (id, row.Id),
                        Style = "display:flex;flex-direction:column;gap:2px;"
                            + $"padding-top:var(--dg-space-1);padding-bottom:var(--dg-space-1);padding-right:var(--dg-space-3);{indentStyle}"
                            + "border-top:1px solid var(--dg-border);min-width:0;"
                            + (isSelected ? "background-color:var(--dg-bubble);" : ""),
                        Children = [.. rowLines]
                    };
                    groupNodes.Add(entry);
                }

                remaining -= visible.Length;
            }

            content.Add(new Div
            {
                Key = "turn-group:" + id,
                Style = "display:flex;flex-direction:column;border:1px solid var(--dg-border);"
                    + "border-radius:var(--dg-radius-control);background-color:var(--dg-background);min-width:0;",
                Children = [.. groupNodes]
            });
        }

        if (hasMore)
        {
            content.Add(TraceIconBtn(
                DesktopIcons.ChevronDown,
                "更多事件",
                () => { _traceLimit += 40; RefreshContent(); },
                "trace-more"));
        }
    }
}
