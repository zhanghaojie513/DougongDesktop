using AwA.Arc;
using AwA.Arc.Special.Ai;
using AwAUI.UI;
using DougongDesktop.Presentation;
using DougongDesktop.Ui.Core;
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
    private readonly Ref<Element> _activityDetail = new();

    private void ShowActivity((string Turn, string Event)? key)
    {
        _activity = key;
        RefreshContent();
        if (key != null) Root?.RequestAfterLayout(() =>
        {
            if (IsMounted && _activity == key && _activityDetail.Current is { } detail)
                _ = detail.GetScrollContainer()?.ScrollIntoView(detail);
        });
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
        var leadState = !Model.Connected ? "离线" : session.Running ? "运行中" : "空闲";
        content.Add(Block($"主控 · {session.Title}",
            Note($"{leadState} · {session.Model ?? Model.ModelName ?? "默认模型"} · {session.AgentPreset ?? "默认预设"}"),
            Note(LeadUsage(session)),
            Note($"子智能体 {members.Length} 个 · 运行中 {running} · 已领取 {members.Count(m => tasks.Results.ContainsKey(m.Info.Id))}")));
        if (tasks.AgentError != null) content.Add(new Alert { Tone = AlertTone.Danger, Description = tasks.AgentError });
        if (tasks.AgentRequest != null) content.Add(Box("dg-admin-progress-wrap",
            new Progress { Indeterminate = true, Class = "dg-admin-progress", Label = "正在同步编队…" },
            Note("正在同步编队…")));
        if (!Model.Connected) content.Add(new Alert { Tone = AlertTone.Warning, Description = "当前显示上次同步的编队记录，重新连接后可刷新。" });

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
        content.Add(new Input
        {
            Id = "fleet-query", Placeholder = "按成员名称或 ID 搜索", Value = _memberQuery,
            Rest = new AttributeDictionary { ["aria-label"] = "搜索编队成员" },
            ValueChanged = value => Filter(value, _memberFilter)
        });
        content.Add(Row(FilterButton("", "全部状态"), FilterButton("running", "运行中"),
            FilterButton("done", "已完成"), FilterButton("failed", "失败或取消"),
            Btn("清除筛选", () => Filter("", ""), "fleet-clear")));
        void Pick(string? id) { SelectMember(effectiveMemberId == id ? null : id); RefreshContent(); }
        var buttons = new List<Node>
        {
            SelectedBtn("全部成员", () => Pick(null), "fleet-all", effectiveMemberId == null),
            SelectedBtn("主控", () => Pick(Lead), "fleet-lead", effectiveMemberId == Lead)
        };
        foreach (var record in visible)
        {
            var agent = record.Info;
            var state = agent.State == SubagentRunState.Running && !Registered(agent) ? "状态待核实" : AgentState(agent.State);
            var button = SelectedBtn($"{MemberName(agent)} · {state}", () => Pick(agent.Id), "fleet-member", effectiveMemberId == agent.Id);
            button.Key = agent.Id;
            buttons.Add(button);
        }
        content.Add(Row([..buttons]));
        if (effectiveMemberId == Lead) content.Add(Note("已选择主控 · 显示各轮输入、推理、工具调用与回复"));
        if (members.Length == 0 && tasks.AgentRequest == null)
            content.Add(new EmptyState { Title = "当前会话尚无可关联的委派记录", Description = "当主控向子智能体委派任务时，编队成员与跨轮活动会显示在此。" });
        else if (visible.Length == 0 && members.Length > 0)
            content.Add(new EmptyState { Title = "没有匹配的成员", Description = "请调整搜索关键词或清除状态筛选条件。", ActionLabel = "清除筛选", OnAction = () => Filter("", "") });
        if (selected is { Info: var member })
        {
            var lines = new List<Node>
            {
                Note($"{member.Id} · 来源回合 {member.ParentTurnId} · 工具轮次 {member.ToolRounds?.ToString() ?? "未知"}"),
                Note($"委派于 {member.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}")
            };
            if (tasks.Results.TryGetValue(member.Id, out var result))
            {
                lines.Add(Note($"已领取 · {AgentState(result.State)}"));
                if (!string.IsNullOrEmpty(result.Diagnostic)) lines.Add(Note(result.Diagnostic));
                if (!string.IsNullOrEmpty(result.Text)) lines.Add(ExpandableTextBlock("fleet-res:" + member.Id, result.Text, "260px"));
            }
            else if (Registered(member))
            {
                bool active = member.State == SubagentRunState.Running;
                lines.Add(Confirm((active ? "cancel-" : "take-") + member.Id, active ? "取消运行" : "领取结果",
                    () => { if (active) Model.CancelAgent(member.Id); else Model.TakeResult(member.Id); },
                    !Model.Connected || Model.Opening || tasks.AgentRequest != null, "fleet-action", danger: active));
            }
            else lines.Add(Note("当前注册表中已无此任务，仅展示历史记录。"));
            content.Add(Block(MemberName(member), [..lines]));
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
        content.Add(Heading($"跨轮活动 · {events.Length} 条"));
        if (events.Length == 0) { content.Add(Note("暂无匹配的活动")); return; }
        var current = events.FirstOrDefault(e => _activity == (e.Turn.TurnId, e.Row.Id));
        var turn = current.Turn ?? events[0].Turn;
        if (!ReferenceEquals(_plotted, turn))
        {
            _plotted = turn;
            _run = Timeline(turn);
        }
        if (current.Row is { } detail)
        {
            var nodes = new List<Node> { Note($"{detail.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {detail.RoleLabel} · {detail.ModelName}") };
            if (detail.Kind == TrajectoryEventKind.Subtool)
            {
                var member = byEvent[detail.Id];
                nodes.Add(Note($"主控 → {MemberName(member)} · 委派 · {AgentState(member.State)}"));
                if (member.State != SubagentRunState.Running) nodes.Add(Note($"{MemberName(member)} → 主控 · 回报"));
            }
            else
            {
                void Add(string name, string? value)
                {
                    if (!string.IsNullOrEmpty(value)) nodes.Add(ExpandableTextBlock($"fleet:{turn.TurnNumber}:{detail.Id}:{name}", name + "\n" + value, "260px"));
                }
                Add("内容", detail.FullContent);
                Add("参数", detail.ArgumentsJson);
                Add("结果", detail.ResultText);
            }
            if (detail.Diagnostic is { } diagnostic) nodes.Add(Note(diagnostic));
            nodes.Add(Row(Btn("关闭详情", () => { _activity = null; RefreshContent(); }, "fleet-close"),
                Btn("查看本轮轨迹", () => { Open(Section.Trajectory); _traceTurn = turn.TurnId; _traceEvent = detail.Id; Refresh(); }, "fleet-trace")));
            var card = Box("dg-admin-stack", Block($"第 {turn.TurnNumber} 轮 · {detail.Title}", [..nodes]));
            card.Ref = _activityDetail;
            content.Add(card);
        }
        content.Add(Note($"第 {turn.TurnNumber} 轮 · 全队时间线"));
        content.Add(new AgentTimeline
        {
            Key = turn.TurnId, Run = _run, Labels = TraceLabels, AutoPlay = false, IsLive = turn.Status == TurnStatus.Running,
            OnSpanSelected = span =>
            {
                if (span == null) _activity = null;
                else
                {
                    if (!events.Any(e => e.Turn.TurnId == turn.TurnId && e.Row.Id == span.Id)) ResetFleet();
                    _activity = (turn.TurnId, span.Id);
                }
                RefreshContent();
            }
        });
        foreach (var (source, row) in events.Take(_activityLimit))
        {
            var key = (source.TurnId, row.Id);
            var role = row.Kind == TrajectoryEventKind.Subtool ? "委派" : row.RoleLabel;
            var state = row.Kind == TrajectoryEventKind.Subtool ? AgentState(byEvent[row.Id].State)
                : row.IsRunning ? "运行中" : row.Status == TrajectorySpanStatus.Failed ? "失败" : "已结束";
            var entry = Row(SelectedBtn($"第 {source.TurnNumber} 轮 · {role} · {row.Title}",
                () => ShowActivity(_activity == key ? null : key), "fleet-event", _activity == key),
                Note($"{row.StartedAt.ToLocalTime():HH:mm:ss} · {state}"));
            entry.Key = key;
            content.Add(entry);
        }
        if (events.Length > _activityLimit) content.Add(Btn("更早的活动", () => { _activityLimit += FleetPageSize; RefreshContent(); }, "fleet-more"));
    }
}
