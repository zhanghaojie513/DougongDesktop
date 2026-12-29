using AwAUI.UI;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private string _workspace = "";
    private string? _sessionId;
    private ClientCommand? _taskRequest;
    private CancellationTokenSource? _poll;

    private void OpenTaskSection()
    {
        if (_section is Section.Trajectory or Section.Fleet)
        {
            if (Model.Connected) Model.ListAgents();
            Refresh();
            return;
        }
        if (!Model.Connected) { Status("连接引擎后可刷新任务中心"); return; }
        switch (_section)
        {
            case Section.Sessions:
                _fields["import-dir"] = _workspace;
                break;
            case Section.Automation: RequestProject(new ListScheduledTasksCommand { RequestId = Id() }); break;
            case Section.Handoffs: Handoff("list"); break;
            case Section.Decisions: Decision("list"); break;
            case Section.Jobs:
                Model.ListJobs();
                if (_sessionId != null) StartPolling();
                break;
            case Section.Agents: Model.ListAgents(); break;
        }
        Refresh();
    }

    private void TaskContent(List<Node> content)
    {
        content.Add(Note(_workspace + " · " + (Model.Current?.Title ?? "未打开会话")));
        if (_section == Section.Handoffs) Handoffs(content);
        else if (_section == Section.Decisions) Decisions(content);
        else if (_section == Section.Sessions) SessionData(content);
        else if (_section == Section.Automation) Automation(content);
        else if (Model.Current == null) content.Add(Note("请先打开会话。"));
        else if (_section == Section.Fleet) Fleet(content, Model.Current);
        else if (_section == Section.Trajectory) Trajectory(content, Model.Current);
        else if (_section == Section.Jobs) Jobs(content);
        else Agents(content);
    }

    private void ReceiveProject(ServerEvent reply)
    {
        if (!WorkspaceCatalog.PathComparer.Equals(Model.Workspace, _workspace) || Model.Current?.Id != _sessionId)
        {
            _taskRequest = null;
            _pending = null;
            return;
        }
        switch (reply)
        {
            case ScheduledTasksListedEvent listing when _section == Section.Automation:
                ApplyAutomation(listing);
                break;
            case CommandFailedEvent failed:
                _review = null;
                Status(failed.Message);
                break;
            case SessionOpenedEvent when _taskRequest is TaskHandoffCommand { Operation: "resume" }:
                Close?.Invoke();
                break;
            case TaskHandoffsEvent result when WorkspaceCatalog.PathComparer.Equals(result.Workspace, _workspace) && _taskRequest is TaskHandoffCommand handoff:
                ApplyHandoff(result, handoff);
                break;
            case ProjectMemoriesEvent result when WorkspaceCatalog.PathComparer.Equals(result.Workspace, _workspace) && _taskRequest is ProjectMemoryCommand memory:
                ApplyDecision(result, memory);
                break;
            default:
                _taskRequest = null;
                _pending = null;
                Status("收到未预期的引擎响应，请刷新重试");
                return;
        }
        _taskRequest = null;
        _pending = null;
        Refresh();
    }

    private void RequestProject(ClientCommand command)
    {
        if (Busy || Model.Opening || !WorkspaceCatalog.PathComparer.Equals(_workspace, Model.Workspace) || Model.Current?.Id != _sessionId) return;
        _taskRequest = command;
        if (command is TaskHandoffCommand { Operation: "resume" } resume)
        {
            _pending = resume.RequestId;
            _confirmDialog = null;
            Progress("正在重新核验交接…");
            Model.Resume(resume);
        }
        else Send(command);
    }

    private void StopPolling()
    {
        _poll?.Cancel();
        _poll?.Dispose();
        _poll = null;
    }

    private void StartPolling()
    {
        if (Root?.Host?.Dispatcher is not { } dispatcher) return;
        _poll = new();
        var token = _poll.Token;
        _ = PollAsync();
        async Task PollAsync()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                    dispatcher.Post(() =>
                    {
                        if (token.IsCancellationRequested || Model.Current is not { } session ||
                            session.Id != _sessionId || !Model.Connected || Model.Opening) return;
                        Model.PollJobs(session);
                    });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }

    private void Jobs(List<Node> content)
    {
        var tasks = Model.Current!.Tasks;
        if (tasks.JobError != null) content.Add(Note(tasks.JobError));
        if (tasks.Jobs.TotalCount == 0)
            content.Add(Note(tasks.JobRequest == null ? "本会话暂无后台任务" : "正在读取后台任务…"));
        foreach (var entry in tasks.Jobs.Entries)
        {
            var job = entry.Info;
            var actions = new List<Node>
            {
                Btn(entry.IsExpanded ? "收起输出" : "查看输出", () =>
                {
                    if (tasks.Jobs.ToggleExpanded(job.Id)) Model.ReadOutput(job.Id);
                    RefreshContent();
                }, "job-expand")
            };
            if (entry.IsExpanded) actions.Add(Btn("读取最新输出", () => Model.ReadOutput(job.Id), "job-read",
                disabled: !Model.Connected || tasks.Reading(job.Id)));
            if (job.State == BackgroundJobState.Running)
                actions.Add(Confirm("stop-" + job.Id, "停止任务", () => Model.StopJob(job.Id),
                    !Model.Connected || tasks.JobRequest != null, danger: true));
            var rows = new List<Node>
            {
                Note($"{job.Id} · {job.Owner} · {job.StartedAt:MM-dd HH:mm} · {BackgroundJobStore.FormatBytes(job.TotalBytes)}"),
                Row([..actions])
            };
            if (job.Diagnostic != null) rows.Add(Note(job.Diagnostic));
            if (entry.IsExpanded)
            {
                if (job.OmittedBytes > 0) rows.Add(Note($"已省略 {BackgroundJobStore.FormatBytes(job.OmittedBytes)}"));
                rows.Add(ExpandableTextBlock("job-out:" + job.Id, entry.Output.Length > 0 ? entry.Output : "暂无输出", "320px", mono: true));
            }
            var card = Block($"{BackgroundJobStore.FormatState(job)} · {job.Command}", [..rows]);
            card.Key = job.Id;
            content.Add(card);
        }
    }

    private void Agents(List<Node> content)
    {
        var tasks = Model.Current!.Tasks;
        content.Add(Note("列表来自引擎的共享注册表。领取结果后引擎会移除该条目，结果保留在本次打开的会话中。"));
        if (tasks.AgentError != null) content.Add(Note(tasks.AgentError));
        if (tasks.Agents.Count == 0 && tasks.Results.Count == 0)
            content.Add(Note(tasks.AgentRequest == null ? "暂无子智能体" : "正在读取子智能体…"));
        foreach (var result in tasks.Results.Values)
        {
            var card = Block($"已领取 · {result.Id} · {AgentState(result.State)}",
                Note($"工具轮次 {result.ToolRounds}"), Note(result.Diagnostic ?? ""), new Text(result.Text ?? ""));
            card.Key = "result:" + result.Id;
            content.Add(card);
        }
        foreach (var agent in tasks.Agents.Values.OrderByDescending(a => a.StartedAt))
        {
            var running = agent.State == SubagentRunState.Running;
            var card = Block($"{agent.Label} · {AgentState(agent.State)}",
                Note($"{agent.Id} · {agent.StartedAt:MM-dd HH:mm} · 来源回合 {agent.ParentTurnId ?? "未知"} · 工具轮次 {agent.ToolRounds?.ToString() ?? "未知"}"),
                Confirm((running ? "cancel-" : "take-") + agent.Id, running ? "取消运行" : "领取结果",
                    () => { if (running) Model.CancelAgent(agent.Id); else Model.TakeResult(agent.Id); },
                    !Model.Connected || tasks.AgentRequest != null, danger: running));
            card.Key = "agent:" + agent.Id;
            content.Add(card);
        }
    }

    private static string AgentState(SubagentRunState state) => state switch
    {
        SubagentRunState.Running => "运行中", SubagentRunState.Completed => "已完成",
        SubagentRunState.Cancelled => "已取消", _ => "失败"
    };
}
