using DougongDesktop.Ui.Core;

namespace DougongDesktop.Presentation;

public sealed class SessionTasks
{
    public BackgroundJobStore Jobs { get; } = new();
    public Dictionary<string, SubagentInfo> Agents { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, SubagentOutcome> Results { get; } = new(StringComparer.Ordinal);
    public string? JobError { get; internal set; }
    public string? AgentError { get; internal set; }
    public string? JobRequest { get; internal set; }
    public string? AgentRequest { get; internal set; }
    internal Dictionary<string, string> Reads { get; } = new(StringComparer.Ordinal);
    public bool Reading(string id) => Reads.ContainsKey(id);
}

public sealed partial class ConversationWorkspace
{
    public void Resume(TaskHandoffCommand command)
    {
        if (!CanStartSession || Configuring || command.Workspace != Workspace || command.Operation != "resume" ||
            string.IsNullOrWhiteSpace(command.ReviewToken) || command.Revision < 1)
        {
            TransportFailed(command, "暂时无法接续，请确认当前工作区、文件保存状态与检查结果。");
            return;
        }
        _opening = command.RequestId;
        Status = "正在接续任务…";
        Send(command);
        Notify();
    }

    public void PollJobs(ConversationSession session)
    {
        if (Current != session || !Connected || Opening || session.Tasks.JobError != null) return;
        var jobs = session.Tasks.Jobs;
        if (jobs.RunningCount > 0 || session.Running) ListJobs();
        foreach (var entry in jobs.Entries)
            if (entry.IsExpanded && (entry.Info.State == BackgroundJobState.Running || entry.Cursor < entry.Info.NextCursor))
                ReadOutput(entry.Info.Id);
    }

    public void ListJobs() => JobAction(null);
    public void StopJob(string id) => JobAction(id);
    private void JobAction(string? stop)
    {
        if (!Connected || Opening || Current is not { } session || session.Tasks.JobRequest != null) return;
        if (stop != null && session.Tasks.Jobs.Find(stop)?.Info.State != BackgroundJobState.Running) return;
        var request = Id();
        session.Tasks.JobRequest = request;
        session.Tasks.JobError = null;
        Send(stop == null ? new ListJobsCommand { SessionId = session.Id, RequestId = request }
            : new StopJobCommand { SessionId = session.Id, RequestId = request, JobId = stop });
        Notify();
    }

    public void ReadOutput(string id)
    {
        if (!Connected || Opening || Current is not { } session || session.Tasks.Jobs.Find(id) is not { } entry ||
            session.Tasks.Reading(id)) return;
        var request = Id();
        session.Tasks.JobError = null;
        session.Tasks.Reads[id] = request;
        Send(new ReadJobOutputCommand { SessionId = session.Id, RequestId = request, JobId = id, Cursor = entry.Cursor });
        Notify();
    }

    public void ListAgents() => AgentAction(null, false);
    public void CancelAgent(string id) => AgentAction(id, false);
    public void TakeResult(string id) => AgentAction(id, true);
    private void AgentAction(string? id, bool take)
    {
        if (!Connected || Opening || Current is not { } session || session.Tasks.AgentRequest != null) return;
        var tasks = session.Tasks;
        if (id != null && (!tasks.Agents.TryGetValue(id, out var agent) ||
            take == (agent.State == SubagentRunState.Running) || tasks.Results.ContainsKey(id))) return;
        var request = Id();
        tasks.AgentRequest = request;
        tasks.AgentError = null;
        Send(id == null ? new ListSubagentsCommand { SessionId = session.Id, RequestId = request }
            : take ? new TakeSubagentResultCommand { SessionId = session.Id, RequestId = request, SubagentId = id }
            : new CancelSubagentCommand { SessionId = session.Id, RequestId = request, SubagentId = id });
        Notify();
    }

    private static string? TaskSession(ClientCommand? request) => request switch
    {
        ListJobsCommand c => c.SessionId, StopJobCommand c => c.SessionId, ReadJobOutputCommand c => c.SessionId,
        ListSubagentsCommand c => c.SessionId, CancelSubagentCommand c => c.SessionId, TakeSubagentResultCommand c => c.SessionId,
        _ => null
    };

    private void TaskFailed(ClientCommand request, string error)
    {
        var tasks = Get(TaskSession(request)!).Tasks;
        if (request is ReadJobOutputCommand read)
        {
            tasks.Reads.Remove(read.JobId);
            tasks.JobError = error;
        }
        else if (request.RequestId == tasks.JobRequest)
        {
            tasks.JobRequest = null;
            tasks.JobError = error;
        }
        else if (request.RequestId == tasks.AgentRequest)
        {
            tasks.AgentRequest = null;
            tasks.AgentError = error;
        }
    }

    private void ApplyTasks(ServerEvent message, ClientCommand? request)
    {
        var expected = TaskSession(request);
        if (message.RequestId != null && expected == null) return;
        switch (message)
        {
            case JobsListedEvent jobs when request == null ||
                request is ListJobsCommand or StopJobCommand && expected == jobs.SessionId:
                var jobsState = Get(jobs.SessionId).Tasks;
                if (request != null) jobsState.JobRequest = null;
                jobsState.JobError = jobs.Error;
                if (jobs.Error == null) jobsState.Jobs.ApplyList(jobs.Jobs);
                return;
            case JobOutputEvent output when request is ReadJobOutputCommand read &&
                expected == output.SessionId && output.Job.Id == read.JobId:
                var state = Get(output.SessionId).Tasks;
                state.Reads.Remove(read.JobId);
                if (output.Error != null) { state.JobError = output.Error; return; }
                if (state.Jobs.Find(read.JobId) is { } entry && entry.Cursor == read.Cursor)
                {
                    var latest = entry.Info;
                    entry.AppendOutput(output.Job, output.OutputDelta);
                    if (latest.NextCursor > output.Job.NextCursor ||
                        latest.State != BackgroundJobState.Running && output.Job.State == BackgroundJobState.Running)
                        entry.UpdateInfo(latest);
                }
                return;
            case SubagentsListedEvent list when request == null ||
                request is ListSubagentsCommand or CancelSubagentCommand or TakeSubagentResultCommand && expected == list.SessionId:
                var session = Get(list.SessionId);
                var fleet = session.Tasks;
                if (request != null) fleet.AgentRequest = null;
                fleet.AgentError = list.Error;
                if (list.Error != null) return;
                var observed = DateTimeOffset.UtcNow;
                foreach (var agent in list.Agents)
                    if (!fleet.Results.ContainsKey(agent.Id) && agent.ParentTurnId is { } parent && session.StatusFor(parent) != null)
                        session.Trajectory.OnSubagentUpdated(agent, observed);
                if (list.Outcome is { } result && request is TakeSubagentResultCommand take && take.SubagentId == result.Id)
                {
                    fleet.Results[result.Id] = result;
                    if (fleet.Agents.TryGetValue(result.Id, out var prior) && prior.ParentTurnId is { } parentId &&
                        session.StatusFor(parentId) != null)
                        session.Trajectory.OnSubagentUpdated(prior with { State = result.State, ToolRounds = result.ToolRounds }, observed);
                }
                // The host takes its snapshot before unregistering the consumed result.
                fleet.Agents.Clear();
                foreach (var agent in list.Agents)
                    if (!fleet.Results.ContainsKey(agent.Id)) fleet.Agents[agent.Id] = agent;
                return;
            case SubagentUpdatedEvent update when message.RequestId == null:
                var owner = Get(update.SessionId);
                var target = owner.Tasks;
                if (target.Results.ContainsKey(update.Agent.Id)) return;
                owner.Trajectory.OnSubagentUpdated(update.Agent, DateTimeOffset.UtcNow);
                target.Agents[update.Agent.Id] = update.Agent;
                return;
        }
        if (request != null) TaskFailed(request, "返回的任务与请求不匹配，请刷新。");
    }
}
