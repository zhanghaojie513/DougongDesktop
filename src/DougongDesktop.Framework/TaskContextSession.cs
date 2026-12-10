using Dougong.Agent;
using DougongDesktop.Ipc;

namespace DougongDesktop.Framework;

/// <summary>Owns policy per session; each run assembles anew and holds no reusable prompt after it ends.</summary>
public sealed class TaskContextSession(string workspace, ProjectDecisionService decisions, TaskHandoffService handoffs, TaskContextPolicyInfo? policy = null)
{
    private readonly object _sync = new();
    private ContextHandoffReference[] _links = policy?.Handoffs.ToArray() ?? [];
    private string[] _excluded = policy?.ExcludedKeys.ToArray() ?? [];
    private int _maxChars = policy?.MaxChars ?? 8000;
    private bool _requireHandoffs = policy?.RequireHandoffs ?? false;
    private long _generation;
    private string? _turnId;
    private string? _query;
    private Func<TaskContextEvent, Task>? _emit;
    public TaskContextEvent? Latest { get; private set; }
    public TaskContextPolicyInfo Policy { get { lock (_sync) return new(_links.ToArray(), _excluded.ToArray(), _maxChars) { RequireHandoffs = _requireHandoffs }; } }

    public void BeginTurn(string turnId, string query, Func<TaskContextEvent, Task> emit)
    {
        lock (_sync)
        {
            if (_turnId is not null) throw new InvalidOperationException("上下文仍在供上一回合使用。");
            _generation++;
            _turnId = turnId; _query = query; _emit = emit; Latest = null;
        }
    }
    public void EndTurn() { lock (_sync) { _generation++; _turnId = null; _query = null; _emit = null; } }

    public Task<TaskContextEvent> ConfigureAsync(TaskContextCommand command, CancellationToken ct) =>
        ConfigureCoreAsync(command, false, ct);

    /// <summary>Preflights required resume material and enforces its presence again on every actual run.</summary>
    public Task<TaskContextEvent> ConfigureHandoffAsync(TaskContextCommand command, CancellationToken ct) =>
        ConfigureCoreAsync(command, true, ct);

    private async Task<TaskContextEvent> ConfigureCoreAsync(TaskContextCommand command, bool required, CancellationToken ct)
    {
        if (!SameWorkspace(command.Workspace, workspace)) throw new InvalidOperationException("上下文命令不属于当前工作区。");
        if (command.MaxChars is < 0 or > 64000 || command.Query.Length > 2000
            || command.Handoffs.Count > 20 || command.ExcludedKeys.Count > 200)
            throw new ArgumentOutOfRangeException(nameof(command));
        var proposed = new TaskContextPolicyInfo(command.Handoffs.ToArray(),
            command.ExcludedKeys.Distinct(StringComparer.Ordinal).ToArray(), command.MaxChars) { RequireHandoffs = required };
        long generation;
        lock (_sync)
        {
            if (_turnId is not null) throw new InvalidOperationException("请等待当前回合结束后再调整资料；已发送的资料不能撤回。");
            generation = ++_generation;
        }
        // Build against an immutable proposed policy. Failed/cancelled/stale previews never commit it.
        var bundle = await AssembleAsync(command.Query, proposed, ct).ConfigureAwait(false);
        lock (_sync)
        {
            ct.ThrowIfCancellationRequested();
            if (_turnId is not null || generation != _generation)
                throw new InvalidOperationException("预览已被新回合或更新的配置取代；配置未应用，请重新预览。");
            _links = proposed.Handoffs.ToArray(); _excluded = proposed.ExcludedKeys.ToArray(); _maxChars = proposed.MaxChars; _requireHandoffs = proposed.RequireHandoffs;
        }
        return Project(command.SessionId, null, "preview", bundle, proposed) with
        { RequestId = command.RequestId, ConfigurationApplied = true };
    }

    public async ValueTask<string?> BuildForRunAsync(AgentRunRequest request, CancellationToken ct)
    {
        Func<TaskContextEvent, Task> emit;
        string query;
        TaskContextPolicyInfo snapshot;
        long generation;
        lock (_sync)
        {
            if (_turnId != request.TurnId || _emit is null || _query is null)
                throw new InvalidOperationException("本轮上下文生命周期未初始化，请重试当前任务。");
            query = _query; emit = _emit;
            snapshot = new(_links.ToArray(), _excluded.ToArray(), _maxChars) { RequireHandoffs = _requireHandoffs };
            generation = _generation;
        }
        try
        {
            await emit(new TaskContextEvent { Sequence = 0, SessionId = request.SessionId, Workspace = workspace,
                TurnId = request.TurnId, State = "assembling", Handoffs = snapshot.Handoffs, ExcludedKeys = snapshot.ExcludedKeys, MaxChars = snapshot.MaxChars }).ConfigureAwait(false);
            var bundle = await AssembleAsync(query, snapshot, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var used = Project(request.SessionId, request.TurnId, "used", bundle, snapshot);
            lock (_sync)
            {
                if (_turnId != request.TurnId || generation != _generation)
                    throw new InvalidOperationException("本轮上下文已失效，不能用于其他回合。");
                Latest = used;
            }
            await emit(used).ConfigureAwait(false);
            return bundle.UserContext.Length == 0 ? null : bundle.UserContext;
        }
        catch (Exception ex)
        {
            var failure = new TaskContextEvent { Sequence = 0, SessionId = request.SessionId, Workspace = workspace,
                TurnId = request.TurnId, State = ct.IsCancellationRequested ? "cancelled" : "failed",
                Handoffs = snapshot.Handoffs, ExcludedKeys = snapshot.ExcludedKeys, MaxChars = snapshot.MaxChars,
                Error = ct.IsCancellationRequested ? "本轮上下文组装已取消。" : "上下文组装失败，请重试：" + ex.Message };
            lock (_sync) if (_turnId == request.TurnId && generation == _generation) Latest = failure;
            await emit(failure).ConfigureAwait(false);
            throw;
        }
    }
    private async Task<TaskContextBundle> AssembleAsync(string query, TaskContextPolicyInfo policy, CancellationToken ct)
    {
        var request = new TaskContextRequest(workspace, query[..Math.Min(2000, query.Length)],
            policy.Handoffs.Select(x => new TaskContextHandoffReference(x.HandoffId, x.Revision)).ToArray(), policy.ExcludedKeys, policy.MaxChars);
        var bundle = await new TaskContextAssembler(await decisions.GetStoreAsync(ct).ConfigureAwait(false),
            await handoffs.GetStoreAsync(ct).ConfigureAwait(false))
            .AssembleAsync(request, handoffs.InspectAsync, ct).ConfigureAwait(false);
        if (policy.RequireHandoffs)
        {
            if (policy.Handoffs.Count == 0) throw new InvalidOperationException("接续会话缺少必需的任务交接，请重新选择并检查后接续。");
            foreach (var reference in policy.Handoffs)
                if (!bundle.Items.Any(item => item.Kind == "handoff" && item.Id == reference.HandoffId && item.Revision == reference.Revision))
                    throw new InvalidOperationException($"交接 {reference.HandoffId}@{reference.Revision} 未能完整纳入上下文（预算 {policy.MaxChars} 字符）。请精简交接或重新选择可用修订后接续。");
        }
        return bundle;
    }
    private TaskContextEvent Project(string sessionId, string? turnId, string state, TaskContextBundle bundle, TaskContextPolicyInfo policy) => new()
    {
        Sequence = 0, SessionId = sessionId, Workspace = workspace, TurnId = turnId, State = state,
        Items = bundle.Items.Select(x => new ContextMaterialInfo(x.Key, x.Kind, x.Id, x.Revision, x.Title, x.Text,
            x.Sources.Select(s => new ContextSourceInfo(s.Reference, s.Excerpt)).ToArray(), x.Review, x.Truncated)).ToArray(),
        Omissions = bundle.Omissions.Select(x => new ContextOmissionInfo(x.Key, x.Reason)).ToArray(),
        Handoffs = policy.Handoffs, ExcludedKeys = policy.ExcludedKeys, UsedChars = bundle.UsedChars, MaxChars = bundle.MaxChars,
    };
    private static bool SameWorkspace(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
