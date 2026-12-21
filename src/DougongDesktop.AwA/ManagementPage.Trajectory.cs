using AwA.Arc.Special.Ai;
using AwAUI.UI;
using DougongDesktop.Presentation;
using DougongDesktop.Ui.Core;
using Input = AwA.Arc.Input;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private string? _traceTurn;
    private string? _traceEvent;
    private string _traceSearch = "";
    private string _traceFilter = "";
    private int _traceLimit;
    private IReadOnlyList<TrajectoryTurnView>? _turns;
    private TrajectoryTurnView? _plotted;
    private AgentTimelineRun? _run;

    private void ResetTrajectory()
    {
        _traceTurn = _traceEvent = null;
        _traceSearch = _traceFilter = "";
        _traceLimit = 40;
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

    private static readonly AgentTimelineLabels TraceLabels = new()
    {
        Running = "运行中", Paused = "已暂停", Ready = "就绪", Live = "实时", Thinking = "思考",
        ToolCall = "工具调用", Waiting = "等待", Handoff = "交接", Failed = "失败", FinishedPrefix = "已结束",
        Play = "播放", Pause = "暂停", Replay = "回放", Restart = "重新开始", PlaybackSpeed = "播放速度",
        Legend = "图例", RunTime = "运行时间", Spans = "执行时间线", Agents = n => $"{n} 个智能体",
        AgentsWorking = n => $"，{n} 个工作中", HandoffsDuring = n => $"期间交接 {n} 次"
    };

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

    private void Trajectory(List<Node> content, ConversationSession session)
    {
        var turns = _turns ??= session.Trajectory.BuildViews();
        if (turns.Count == 0) { content.Add(Note("还没有运行轨迹，发送消息后可在这里查看。")); return; }
        var query = _traceSearch.Trim();
        bool Match(TrajectoryEventRow row)
        {
            if (_traceFilter == "tools" && row.Kind is not (TrajectoryEventKind.Tool or TrajectoryEventKind.Waiting)) return false;
            if (_traceFilter == "agents" && row.Kind != TrajectoryEventKind.Subtool) return false;
            if (_traceFilter == "failed" && row.Status != TrajectorySpanStatus.Failed) return false;
            bool Contains(string? value) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
            return query.Length == 0 || Contains(row.Title) || Contains(row.FullContent) || Contains(row.Preview) ||
                Contains(row.ToolName) || Contains(row.ArgumentsJson) || Contains(row.ResultText) ||
                Contains(row.Diagnostic) || Contains(row.ModelName) || Contains(row.Id);
        }
        void Filter(string text, string filter)
        {
            _traceSearch = text;
            _traceFilter = filter;
            _traceTurn = _traceEvent = null;
            _traceLimit = 40;
            Refresh();
        }
        Node Choice(string text, string filter) => Btn(text, () => Filter(_traceSearch, filter),
            "trace-" + (filter.Length == 0 ? "all" : filter), _traceFilter == filter);
        content.Add(new Input
        {
            Id = "trace-search", Placeholder = "搜索全部轮次的消息、工具、参数或结果",
            Rest = new AttributeDictionary { ["aria-label"] = "搜索轨迹事件" },
            Value = _traceSearch, ValueChanged = text => Filter(text, _traceFilter)
        });
        content.Add(Row(Choice("全部", ""), Choice("工具与审批", "tools"), Choice("子智能体", "agents"),
            Choice("失败", "failed"), Btn("清除筛选", () => Filter("", ""), "trace-clear"),
            Btn("管理子智能体", () => Open(Section.Agents), "trace-manage")));
        if (session.Tasks.AgentError is { } error) content.Add(Note(error));

        var bands = Bands(turns);
        Overview(content, bands, Match);
        var events = bands.Where(b => InRange(b) && Match(b.Row)).ToLookup(b => b.Turn.TurnId, b => b.Row);
        var matches = turns.Where(t => events.Contains(t.TurnId) ||
            (query.Length == 0 && _traceFilter.Length == 0 && _range == null)).ToArray();
        if (matches.Length == 0) { content.Add(Note("没有匹配的事件")); return; }
        var index = Array.FindIndex(matches, t => t.TurnId == _traceTurn);
        if (index < 0) index = matches.Length - 1;
        var turn = matches[index];
        void Move(int next)
        {
            _traceTurn = matches[next].TurnId;
            _traceEvent = null;
            _traceLimit = 40;
            Refresh();
        }
        var rows = events[turn.TurnId].ToArray();
        content.Add(Row(Btn("上一轮", () => Move(index - 1), "trace-prev", disabled: index == 0),
            Note($"第 {turn.TurnNumber} 轮 · {turn.StartedAt.ToLocalTime():MM-dd HH:mm:ss} · {rows.Length} 个事件 · {turn.Handoffs.Count} 次交接"),
            Btn("下一轮", () => Move(index + 1), "trace-next", disabled: index == matches.Length - 1)));
        if (!ReferenceEquals(turn, _plotted))
        {
            _plotted = turn;
            _run = Timeline(turn);
        }
        void Select(string? id)
        {
            _traceEvent = id;
            _traceTurn = turn.TurnId;
            Refresh();
        }
        content.Add(new AgentTimeline
        {
            Key = turn.TurnId, Run = _run, Labels = TraceLabels, AutoPlay = false, IsLive = turn.Status == TurnStatus.Running,
            OnSpanSelected = span => Select(span?.Id)
        });

        if (turn.Events?.FirstOrDefault(e => e.Id == _traceEvent) is { } selected)
        {
            var detail = new List<Node> { Row(Btn("关闭详情", () => Select(null), "trace-close"),
                Note($"{selected.RoleLabel} · {selected.ModelName} · {selected.StartedAt.ToLocalTime():HH:mm:ss.fff}")) };
            void Add(string label, string? value)
            {
                if (!string.IsNullOrEmpty(value)) detail.Add(Box("dg-trace-text", new Text(label + "\n" + value)));
            }
            if (selected.Kind == TrajectoryEventKind.Subtool && turn.Spans.FirstOrDefault(s => s.Id == selected.Id) is { } span)
            {
                if (session.Tasks.Agents.TryGetValue(span.AgentId, out var child))
                    Add("智能体", $"{child.Label} · {AgentState(child.State)} · 工具轮次 {child.ToolRounds?.ToString() ?? "未知"}");
                if (session.Tasks.Results.TryGetValue(span.AgentId, out var outcome))
                    Add("已领取的结果", outcome.Text ?? outcome.Diagnostic);
                foreach (var link in turn.Handoffs.Where(h => h.FromAgentId == span.AgentId || h.ToAgentId == span.AgentId))
                {
                    string Name(string id) => turn.Agents.FirstOrDefault(a => a.Id == id)?.Name ?? id;
                    detail.Add(Note($"{Name(link.FromAgentId)} → {Name(link.ToAgentId)} · +{link.AtSeconds:0.###} 秒"));
                }
            }
            Add("内容", selected.FullContent);
            Add("参数", selected.ArgumentsJson);
            Add("结果", selected.ResultText);
            Add("诊断", selected.Diagnostic);
            content.Add(Block(selected.Title, [..detail]));
        }
        int remaining = _traceLimit;
        bool hasMore = false;
        // Always include the selected turn, even when it predates the current page.
        foreach (var group in matches.Reverse().Where(t => t != turn).Prepend(turn))
        {
            if (remaining <= 0) { hasMore = true; break; }
            var id = group.TurnId;
            var folded = _foldedTurns.Contains(id);
            var header = Btn($"{(folded ? "展开" : "折叠")}第 {group.TurnNumber} 轮 · {events[id].Count()} 个事件",
                () => { Toggle(_foldedTurns, id); Refresh(); }, "trace-group");
            header.Key = id;
            content.Add(header);
            if (folded) continue;
            var parents = (group.Events ?? []).ToDictionary(e => e.Id, e => e.ParentId);
            bool Hidden(TrajectoryEventRow row)
            {
                if (row.ParentId is not { } parent) return false;
                if (_foldedCalls.Contains((id, parent))) return true;
                return row.Kind == TrajectoryEventKind.Subtool && (_foldedChildren.Contains((id, parent)) ||
                    parents.GetValueOrDefault(parent) is { } grand && _foldedCalls.Contains((id, grand)));
            }
            var visible = events[id].Where(row => !Hidden(row)).ToArray();
            if (visible.Length > remaining) hasMore = true;
            foreach (var row in visible.Take(remaining))
            {
                var timing = row.IsRunning ? "运行中" : row.EndSeconds is { } end ? $"{Math.Max(0, end - row.StartSeconds):0.###} 秒" : "";
                var state = row.Status == TrajectorySpanStatus.Failed ? "失败 · " : "";
                var entry = Row(Btn($"{row.StepNumber} · {row.RoleLabel} · {row.Title}", () =>
                {
                    _traceTurn = id;
                    _traceEvent = row.Id;
                    Refresh();
                }, "trace-event", id == turn.TurnId && _traceEvent == row.Id), Note($"{state}+{row.StartSeconds:0.###} 秒 · {timing}"));
                entry.Key = (id, row.Id);
                content.Add(entry);
            }
            remaining -= visible.Length;
        }
        if (hasMore)
            content.Add(Btn("更多事件", () => { _traceLimit += 40; Refresh(); }, "trace-more"));
    }
}
