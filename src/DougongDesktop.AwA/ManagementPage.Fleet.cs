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
    private const int FleetPageSize = 24;
    private const string Lead = TrajectoryProjection.OrchestratorId;
    private string? _memberId;
    private string _memberQuery = "";
    private string _memberFilter = "";
    private (string Turn, string Event)? _activity;
    private int _activityLimit;
    private readonly Ref<Element> _memberDetail = new();
    private readonly Ref<Element> _activityDetail = new();

    private void ShowActivity((string Turn, string Event)? key)
    {
        _activity = key;
        RefreshContent();
        if (key != null) RevealResult(_activityDetail);
    }

    private void ResetFleet()
    {
        _memberQuery = _memberFilter = "";
        SelectMember(null);
    }

    private void SelectMember(string? id)
    {
        _memberId = id;
        _activity = null;
        _activityLimit = FleetPageSize;
        _confirmDialog = null;
    }

    private static string LeadUsage(ConversationSession session)
    {
        var usage = session.Usage;
        var turns = Math.Max(session.Trajectory.TurnCount, usage?.TurnCount ?? 0);
        var steps = session.Items.Count(r => r.Item is AssistantMessageItem);
        if (steps == 0) steps = session.Items.Count(r => r.Item is DougongDesktop.Ipc.ToolCallItem);
        var text = $"{turns} 轮 · {Math.Max(steps, usage?.StepCount ?? 0)} 步";
        if (usage == null) return text;
        var tokens = (long)usage.CumulativeInputTokens + usage.CumulativeOutputTokens;
        if (tokens > 0) text += $" · 累计 {tokens} tok";
        else if (usage.TotalTokens is { } total) text += $" · 本轮 {total} tok";
        double? ratio = usage.WindowRatio;
        if ((ratio is null or <= 0) && usage.ContextWindowTokens is > 0 &&
            (usage.EstimatedContextTokens ?? usage.VerifiedInputTokens ?? usage.InputTokens) is { } used)
            ratio = (double)used / usage.ContextWindowTokens.Value;
        if (ratio is { } value && double.IsFinite(value)) text += $" · 上下文约 {Math.Clamp(value, 0, 1):P0}";
        return text;
    }

    private static string MemberName(SubagentInfo agent) =>
        string.IsNullOrWhiteSpace(agent.Label) ? agent.Id : agent.Label;

    private void Fleet(List<Node> content, ConversationSession session)
    {
        var tasks = session.Tasks;
        var turns = _turns ??= session.Trajectory.BuildViews();
        var members = session.Trajectory.Members.OrderByDescending(a => a.Info.StartedAt).ToArray();
        bool Registered(SubagentInfo agent) => tasks.Agents.TryGetValue(agent.Id, out var live)
            && live.ParentTurnId == agent.ParentTurnId && live.State == agent.State;

        var running = members.Count(m => m.Info.State == SubagentRunState.Running && Registered(m.Info));
        var claimed = members.Count(m => tasks.Results.ContainsKey(m.Info.Id));
        var leadRunning = Model.Connected && session.Running;
        var leadState = !Model.Connected ? "离线" : session.Running ? "运行中" : "空闲";
        var leadTone = !Model.Connected ? BadgeVariant.Danger : session.Running ? BadgeVariant.Success : BadgeVariant.Secondary;
        var modelName = session.Model ?? Model.ModelName ?? "默认模型";
        var presetName = session.AgentPreset ?? "默认预设";

        content.Add(new Div
        {
            Class = "dg-admin-item",
            Children =
            [
                new Div
                {
                    Style = "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                    Children =
                    [
                        new Div
                        {
                            Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                            Children =
                            [
                                new Icon { Document = DesktopIcons.Users, Size = DesktopIcons.ActionSize },
                                FleetTitle($"主控 · {session.Title}")
                            ]
                        },
                        new Div
                        {
                            Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                            Children =
                            [
                                FleetBadge($"{leadState} · {modelName}", leadTone, showDot: leadRunning || !Model.Connected),
                                Note(presetName)
                            ]
                        }
                    ]
                },
                new Div
                {
                    Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-3);min-width:0;",
                    Children =
                    [
                        Note(LeadUsage(session)),
                        Note($"子智能体 {members.Length} 个 · 运行中 {running} · 已领取 {claimed}")
                    ]
                }
            ]
        });

        if (tasks.AgentError != null)
            content.Add(new Alert { Tone = AlertTone.Danger, Title = "编队同步异常", Description = tasks.AgentError });
        if (tasks.AgentRequest != null)
            content.Add(Box("dg-admin-progress-wrap",
                new Progress { Indeterminate = true, Class = "dg-admin-progress", Label = "正在同步编队…" },
                Note("正在同步编队…")));
        if (!Model.Connected)
            content.Add(new Alert { Tone = AlertTone.Warning, Description = "当前显示上次同步的编队记录，重新连接后可刷新。" });

        bool Matches(SubagentInfo agent)
        {
            var search = _memberQuery.Trim();
            if (!agent.Label.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                !agent.Id.Contains(search, StringComparison.OrdinalIgnoreCase)) return false;
            return _memberFilter switch
            {
                "running" => agent.State == SubagentRunState.Running && Registered(agent),
                "done" => agent.State == SubagentRunState.Completed,
                "failed" => agent.State is SubagentRunState.Failed or SubagentRunState.Cancelled,
                _ => true
            };
        }

        void Filter(string query, string filter)
        {
            _memberQuery = query;
            _memberFilter = filter;
            SelectMember(null);
            RefreshContent();
        }

        var visible = members.Where(m => Matches(m.Info)).ToArray();
        var selected = visible.FirstOrDefault(m => m.Info.Id == _memberId);
        var effectiveMemberId = _memberId is null or Lead || selected != null ? _memberId : null;

        Node FilterButton(string id, string name) => SelectedBtn(name, () => Filter(_memberQuery, id),
            "fleet-filter-" + (id.Length == 0 ? "all" : id), _memberFilter == id);

        void Pick(string? id)
        {
            SelectMember(effectiveMemberId == id ? null : id);
            RefreshContent();
            if (_memberId is not null and not Lead) RevealResult(_memberDetail);
        }

        var memberButtons = new List<Node>
        {
            FleetSelectedIconBtn(DesktopIcons.Users, "全部成员", () => Pick(null), "fleet-all", effectiveMemberId == null),
            FleetSelectedIconBtn(DesktopIcons.Cpu, "主控", () => Pick(Lead), "fleet-lead", effectiveMemberId == Lead)
        };
        foreach (var record in visible)
        {
            var agent = record.Info;
            var unverified = agent.State == SubagentRunState.Running && !Registered(agent);
            var state = unverified ? "状态待核实" : AgentState(agent.State);
            var variant = FleetStateVariant(agent.State, unverified);
            var button = FleetSelectedIconBtn(
                DesktopIcons.Brain,
                MemberName(agent),
                () => Pick(agent.Id),
                "fleet-member",
                effectiveMemberId == agent.Id,
                trailing: FleetBadge(state, variant, showDot: unverified || agent.State is SubagentRunState.Running or SubagentRunState.Failed));
            button.Key = agent.Id;
            memberButtons.Add(button);
        }

        var memberPanel = new List<Node>
        {
            new Div
            {
                Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                Children =
                [
                    new Div
                    {
                        Style = "flex:1 1 180px;min-width:0;",
                        Children =
                        [
                            new Input
                            {
                                Id = "fleet-query",
                                Placeholder = "按成员名称或 ID 搜索",
                                Value = _memberQuery,
                                Rest = new AttributeDictionary { ["aria-label"] = "搜索编队成员" },
                                ValueChanged = value => Filter(value, _memberFilter)
                            }
                        ]
                    },
                    FilterButton("", "全部状态"),
                    FilterButton("running", "运行中"),
                    FilterButton("done", "已完成"),
                    FilterButton("failed", "失败或取消"),
                    FleetIconBtn(DesktopIcons.X, "清除筛选", () => Filter("", ""), "fleet-clear", ghost: true)
                ]
            },
            Row([.. memberButtons])
        };

        if (effectiveMemberId == Lead)
            memberPanel.Add(Note("已选择主控 · 显示各轮输入、推理、工具调用与回复"));
        if (members.Length == 0 && tasks.AgentRequest == null)
        {
            memberPanel.Add(new EmptyState
            {
                Icon = DesktopIcons.Users,
                Title = "当前会话尚无可关联的委派记录",
                Description = "当主控向子智能体委派任务时，编队成员与跨轮活动会显示在此。"
            });
        }
        else if (visible.Length == 0 && members.Length > 0)
        {
            memberPanel.Add(new EmptyState
            {
                Icon = DesktopIcons.Search,
                Title = "没有匹配的成员",
                Description = "请调整搜索关键词或清除状态筛选条件。",
                ActionLabel = "清除筛选",
                OnAction = () => Filter("", "")
            });
        }

        content.Add(new Div { Class = "dg-admin-item", Children = [.. memberPanel] });

        if (selected is { Info: var member })
        {
            var isRegistered = Registered(member);
            var isUnverified = member.State == SubagentRunState.Running && !isRegistered;
            var memberStateLabel = isUnverified ? "状态待核实" : AgentState(member.State);
            var memberStateVariant = FleetStateVariant(member.State, isUnverified);
            var hasResult = tasks.Results.TryGetValue(member.Id, out var result);

            var detailBadges = new List<Node>
            {
                FleetBadge(memberStateLabel, memberStateVariant,
                    showDot: isUnverified || member.State is SubagentRunState.Running or SubagentRunState.Failed)
            };
            if (hasResult)
                detailBadges.Add(FleetBadge($"已领取 · {AgentState(result!.State)}", FleetStateVariant(result.State, false)));

            var timeText = $"委派于 {member.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
            if (selected.CompletedAt is { } completedAt)
                timeText += $" · 结束于 {completedAt.ToLocalTime():HH:mm:ss}";

            var lines = new List<Node>
            {
                Row(
                    FleetMonoNote(member.Id),
                    CopyIconBtn(member.Id, $"复制成员 ID {member.Id}"),
                    Note($"来源回合 {member.ParentTurnId ?? "未知"} · 工具轮次 {member.ToolRounds?.ToString() ?? "未知"}"),
                    Note(timeText))
            };

            if (hasResult)
            {
                if (!string.IsNullOrEmpty(result!.Diagnostic))
                {
                    lines.Add(new Alert
                    {
                        Tone = result.State == SubagentRunState.Failed ? AlertTone.Danger : AlertTone.Warning,
                        Title = "运行诊断",
                        Description = result.Diagnostic
                    });
                }
                if (!string.IsNullOrEmpty(result.Text))
                {
                    lines.Add(new Div
                    {
                        Style = "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                        Children =
                        [
                            Note("回报结果"),
                            CopyIconBtn(result.Text, "复制成员回报结果")
                        ]
                    });
                    lines.Add(ExpandableTextBlock("fleet-res:" + member.Id, result.Text, "260px"));
                }
            }
            else if (isRegistered)
            {
                bool active = member.State == SubagentRunState.Running;
                lines.Add(Row(
                    Confirm((active ? "cancel-" : "take-") + member.Id, active ? "取消运行" : "领取结果",
                        () => { if (active) Model.CancelAgent(member.Id); else Model.TakeResult(member.Id); },
                        !Model.Connected || Model.Opening || tasks.AgentRequest != null, "fleet-action", danger: active,
                        subject: string.IsNullOrWhiteSpace(member.Label) ? member.Id : $"{member.Label} · {member.Id}"),
                    Note(active ? "取消后将停止该子智能体当前执行。" : "领取结果后将从共享注册表移除条目，并在当前会话保留回报。")));
            }
            else
            {
                lines.Add(Note("当前注册表中已无此任务，仅展示历史记录。"));
            }

            var detail = Box("fleet-detail", FleetCard(
                MemberName(member),
                DesktopIcons.Brain,
                badges: detailBadges,
                accentIcon: member.State == SubagentRunState.Running && isRegistered,
                body: [.. lines]));
            detail.Ref = _memberDetail;
            content.Add(detail);
        }

        FleetActivity(content, turns, visible, effectiveMemberId);
    }

    private void FleetActivity(List<Node> content, IReadOnlyList<TrajectoryTurnView> turns,
        IReadOnlyList<TrajectorySubagentRecord> members, string? activeMemberId)
    {
        var byEvent = members.ToDictionary(m => "subagent:" + m.Info.Id, m => m.Info, StringComparer.Ordinal);
        bool Include(TrajectoryEventRow row)
        {
            if (activeMemberId == Lead) return row.Kind != TrajectoryEventKind.Subtool;
            if (activeMemberId != null) return row.Kind == TrajectoryEventKind.Subtool && row.Id == "subagent:" + activeMemberId;
            if (row.Kind == TrajectoryEventKind.Subtool) return byEvent.ContainsKey(row.Id);
            return _memberFilter == "" && string.IsNullOrWhiteSpace(_memberQuery);
        }

        var events = turns.Reverse().SelectMany(turn => (turn.Events ?? []).Reverse()
            .Where(Include).Select(row => (Turn: turn, Row: row))).ToArray();

        var scopeLabel = activeMemberId == Lead ? "范围 · 主控"
            : activeMemberId != null ? "范围 · 单成员"
            : "范围 · 全队";

        content.Add(new Div
        {
            Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
            Children =
            [
                new Icon { Document = DesktopIcons.Activity, Size = DesktopIcons.ActionSize },
                Heading($"跨轮活动 · {events.Length} 条"),
                FleetBadge(scopeLabel)
            ]
        });

        if (events.Length == 0)
        {
            content.Add(Note("暂无匹配的活动"));
            return;
        }

        var current = events.FirstOrDefault(e => _activity == (e.Turn.TurnId, e.Row.Id));
        var turn = current.Turn ?? events[0].Turn;
        if (!ReferenceEquals(_plotted, turn))
        {
            _plotted = turn;
            _run = Timeline(turn);
        }

        if (current.Row is { } detail)
        {
            var detailState = detail.Kind == TrajectoryEventKind.Subtool
                ? AgentState(byEvent[detail.Id].State)
                : detail.IsRunning ? "运行中" : detail.Status == TrajectorySpanStatus.Failed ? "失败" : "已结束";
            var detailVariant = detail.Kind == TrajectoryEventKind.Subtool
                ? FleetStateVariant(byEvent[detail.Id].State, false)
                : FleetEventVariant(detail);
            var durationText = detail.EndSeconds is { } endSec
                ? $" · 耗时 {Math.Max(0, endSec - detail.StartSeconds):0.##} 秒"
                : "";

            var nodes = new List<Node>
            {
                Note($"{detail.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {detail.RoleLabel} · {detail.ModelName ?? "默认模型"}{durationText}")
            };

            if (detail.Kind == TrajectoryEventKind.Subtool)
            {
                var member = byEvent[detail.Id];
                nodes.Add(Row(
                    FleetBadge("委派"),
                    Note($"主控 → {MemberName(member)} · 委派 · {AgentState(member.State)}")));
                if (member.State != SubagentRunState.Running)
                {
                    nodes.Add(Row(
                        FleetBadge("回报", FleetStateVariant(member.State, false)),
                        Note($"{MemberName(member)} → 主控 · 回报")));
                }
            }
            else
            {
                void Add(string name, string? value, bool mono = false)
                {
                    if (string.IsNullOrEmpty(value)) return;
                    nodes.Add(new Div
                    {
                        Style = "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                        Children =
                        [
                            Note(name),
                            CopyIconBtn(value, $"复制{name}")
                        ]
                    });
                    nodes.Add(ExpandableTextBlock($"fleet:{turn.TurnNumber}:{detail.Id}:{name}", value, "260px", mono: mono));
                }
                Add("内容", detail.FullContent);
                Add("参数", detail.ArgumentsJson, mono: true);
                Add("结果", detail.ResultText, mono: true);
            }

            if (detail.Diagnostic is { } diagnostic)
            {
                nodes.Add(new Alert
                {
                    Tone = detail.Status == TrajectorySpanStatus.Failed ? AlertTone.Danger : AlertTone.Warning,
                    Title = "诊断信息",
                    Description = diagnostic
                });
            }

            nodes.Add(Row(
                FleetIconBtn(DesktopIcons.ChartLine, "查看本轮轨迹", () =>
                {
                    Open(Section.Trajectory);
                    _traceTurn = turn.TurnId;
                    _traceEvent = detail.Id;
                    Refresh();
                }, "fleet-trace", primary: true),
                FleetIconBtn(DesktopIcons.X, "关闭详情", () => { _activity = null; RefreshContent(); }, "fleet-close", ghost: true)));

            var card = Box("dg-admin-stack", FleetCard(
                $"第 {turn.TurnNumber} 轮 · {detail.Title}",
                FleetEventIcon(detail.Kind),
                badges:
                [
                    FleetBadge(detailState, detailVariant, showDot: detail.IsRunning || detail.Status == TrajectorySpanStatus.Failed)
                ],
                accentIcon: detail.IsRunning,
                body: [.. nodes]));
            card.Ref = _activityDetail;
            content.Add(card);
        }

        var timelineMeta = $"{turn.DurationSeconds:0.##} 秒";
        if (turn.Handoffs.Count > 0)
            timelineMeta += $" · {turn.Handoffs.Count} 次交接";

        content.Add(new Div
        {
            Class = "dg-admin-item",
            Children =
            [
                new Div
                {
                    Style = "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                    Children =
                    [
                        new Div
                        {
                            Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                            Children =
                            [
                                new Icon { Document = DesktopIcons.ChartLine, Size = DesktopIcons.ActionSize },
                                FleetTitle($"第 {turn.TurnNumber} 轮 · 全队时间线")
                            ]
                        },
                        new Div
                        {
                            Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                            Children =
                            [
                                FleetTurnStatusBadge(turn.Status),
                                FleetMonoNote(timelineMeta)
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
                    OnSpanSelected = span =>
                    {
                        if (span != null && !events.Any(e => e.Turn.TurnId == turn.TurnId && e.Row.Id == span.Id))
                            ResetFleet();
                        ShowActivity(span == null ? null : (turn.TurnId, span.Id));
                    }
                }
            ]
        });

        foreach (var (source, row) in events.Take(_activityLimit))
        {
            var key = (source.TurnId, row.Id);
            var isSelected = _activity == key;
            var isSubtool = row.Kind == TrajectoryEventKind.Subtool;
            var role = isSubtool ? "委派" : row.RoleLabel;
            var state = isSubtool
                ? AgentState(byEvent[row.Id].State)
                : row.IsRunning ? "运行中" : row.Status == TrajectorySpanStatus.Failed ? "失败" : "已结束";
            var stateVariant = isSubtool
                ? FleetStateVariant(byEvent[row.Id].State, false)
                : FleetEventVariant(row);
            var showDot = isSubtool
                ? byEvent[row.Id].State is SubagentRunState.Running or SubagentRunState.Failed
                : row.IsRunning || row.Status == TrajectorySpanStatus.Failed;
            var timeStamp = row.StartedAt.ToLocalTime().ToString("HH:mm:ss");
            if (row.EndSeconds is { } end)
                timeStamp += $" · {Math.Max(0, end - row.StartSeconds):0.##}s";

            var entryButton = FleetSelectedIconBtn(
                FleetEventIcon(row.Kind),
                $"第 {source.TurnNumber} 轮 · {role} · {row.Title}",
                () => ShowActivity(isSelected ? null : key),
                "fleet-event",
                isSelected);

            var entry = new Div
            {
                Key = key,
                Style = isSelected
                    ? "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;padding:var(--dg-space-1) var(--dg-space-3);border:1px solid var(--dg-selected);border-radius:var(--dg-radius-control);background-color:var(--dg-surface);"
                    : "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;padding:var(--dg-space-1) var(--dg-space-3);border:1px solid var(--dg-border);border-radius:var(--dg-radius-control);background-color:var(--dg-background);",
                Children =
                [
                    entryButton,
                    new Div
                    {
                        Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                        Children =
                        [
                            FleetBadge(state, stateVariant, showDot: showDot),
                            FleetMonoNote(timeStamp)
                        ]
                    }
                ]
            };
            content.Add(entry);
        }

        if (events.Length > _activityLimit)
        {
            content.Add(Row(
                FleetIconBtn(DesktopIcons.ArrowDown, "更早的活动", () => { _activityLimit += FleetPageSize; RefreshContent(); }, "fleet-more"),
                Note($"已显示 {Math.Min(_activityLimit, events.Length)} / {events.Length} 条")));
        }
    }

    // ── 智能体编队本地排版辅助（独立 Fleet* 前缀避免 partial 冲突，仅使用 --dg-* / --arc-* 令牌）──

    private static Badge FleetBadge(string text, BadgeVariant variant = BadgeVariant.Secondary, bool showDot = false) =>
        new() { Variant = variant, ShowDot = showDot, Children = [new Text(text)] };

    private static Badge FleetTurnStatusBadge(TurnStatus status) => status switch
    {
        TurnStatus.Running => FleetBadge("运行中", BadgeVariant.Success, showDot: true),
        TurnStatus.Completed => FleetBadge("已完成", BadgeVariant.Secondary),
        TurnStatus.Cancelled => FleetBadge("已取消", BadgeVariant.Warning),
        TurnStatus.Failed => FleetBadge("失败", BadgeVariant.Danger, showDot: true),
        _ => FleetBadge("已完成", BadgeVariant.Secondary)
    };

    private static Button FleetIconBtn(
        SvgDocument icon,
        string text,
        Action action,
        string css = "",
        bool primary = false,
        bool disabled = false,
        bool danger = false,
        bool ghost = false,
        string? ariaLabel = null) =>
        new()
        {
            Class = css,
            Variant = danger ? ButtonVariant.Danger : primary ? ButtonVariant.Primary : ghost ? ButtonVariant.Ghost : ButtonVariant.Secondary,
            Disabled = disabled,
            Rest = ariaLabel is null ? null : new AttributeDictionary { ["aria-label"] = ariaLabel },
            Children = [new Icon { Document = icon, Size = DesktopIcons.HintSize }, new Text(text)],
            OnClick = _ => action()
        };

    private static Button FleetSelectedIconBtn(
        SvgDocument icon,
        string text,
        Action action,
        string css,
        bool selected,
        bool disabled = false,
        Node? trailing = null)
    {
        var children = new List<Node>
        {
            new Icon { Document = icon, Size = DesktopIcons.HintSize },
            new Text(text)
        };
        if (trailing is not null) children.Add(trailing);
        return new Button
        {
            Class = css,
            Variant = selected ? ButtonVariant.Secondary : ButtonVariant.Ghost,
            Disabled = disabled,
            Rest = new AttributeDictionary { ["aria-pressed"] = selected ? "true" : "false" },
            Children = [.. children],
            OnClick = _ => action()
        };
    }

    private static Div FleetIconBox(SvgDocument icon, bool accent = false) =>
        new()
        {
            Style = accent
                ? "display:inline-flex;align-items:center;justify-content:center;flex-shrink:0;width:var(--dg-action-height);height:var(--dg-action-height);border-radius:var(--dg-radius-control);background-color:var(--dg-bubble);color:var(--dg-selected);border:1px solid var(--dg-border);"
                : "display:inline-flex;align-items:center;justify-content:center;flex-shrink:0;width:var(--dg-action-height);height:var(--dg-action-height);border-radius:var(--dg-radius-control);background-color:var(--dg-subtle);color:var(--dg-muted);border:1px solid var(--dg-border);",
            Children = [new Icon { Document = icon, Size = DesktopIcons.ActionSize }]
        };

    private static Div FleetTitle(string text) =>
        new()
        {
            Style = "font-weight:600;font-size:var(--dg-body-size);color:var(--dg-foreground);overflow-wrap:anywhere;",
            Children = [new Text(text)]
        };

    private static Card FleetCard(
        string title,
        SvgDocument? icon = null,
        IReadOnlyList<Node>? badges = null,
        bool accentIcon = false,
        params Node[] body)
    {
        var titleChildren = new List<Node>();
        if (icon is not null) titleChildren.Add(FleetIconBox(icon, accent: accentIcon));
        titleChildren.Add(new CardTitle { Children = [new Text(title)] });
        if (badges is { Count: > 0 }) titleChildren.AddRange(badges);

        return new Card
        {
            Children =
            [
                new CardHeader
                {
                    Children =
                    [
                        new Div
                        {
                            Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                            Children = [.. titleChildren]
                        }
                    ]
                },
                new CardContent { Children = [Box("dg-admin-stack", body)] }
            ]
        };
    }

    private static Div FleetMonoNote(string text) =>
        new()
        {
            Style = "font-family:var(--dg-font-mono);font-size:var(--arc-type-xs);color:var(--dg-muted);overflow-wrap:anywhere;",
            Children = [new Text(text)]
        };

    private static BadgeVariant FleetStateVariant(SubagentRunState state, bool unverified) =>
        unverified
            ? BadgeVariant.Warning
            : state switch
            {
                SubagentRunState.Running => BadgeVariant.Success,
                SubagentRunState.Completed => BadgeVariant.Secondary,
                SubagentRunState.Cancelled => BadgeVariant.Warning,
                SubagentRunState.Failed => BadgeVariant.Danger,
                _ => BadgeVariant.Secondary
            };

    private static BadgeVariant FleetEventVariant(TrajectoryEventRow row) =>
        row.Status == TrajectorySpanStatus.Failed
            ? BadgeVariant.Danger
            : row.IsRunning
                ? BadgeVariant.Success
                : BadgeVariant.Secondary;

    private static SvgDocument FleetEventIcon(TrajectoryEventKind kind) => kind switch
    {
        TrajectoryEventKind.Subtool => DesktopIcons.GitBranch,
        TrajectoryEventKind.Tool => DesktopIcons.Terminal,
        TrajectoryEventKind.Reasoning => DesktopIcons.Brain,
        TrajectoryEventKind.User => DesktopIcons.User,
        TrajectoryEventKind.Waiting => DesktopIcons.ShieldCheck,
        _ => DesktopIcons.MessageSquare
    };
}
