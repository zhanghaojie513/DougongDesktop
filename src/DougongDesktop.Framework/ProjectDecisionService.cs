using Dougong.Agent;
using DougongDesktop.Ipc;

namespace DougongDesktop.Framework;

/// <summary>Desktop ownership and IPC projection of the SDK project decision journal.</summary>
public sealed class ProjectDecisionService(string? path = null) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ProjectDecisionMemoryStore? _store;
    private bool _disposed;

    private async Task<ProjectDecisionMemoryStore> StoreAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _store ??= await ProjectDecisionMemoryStore.OpenAsync(path ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dougong-desktop", "project-decisions.jsonl"), ct)
                .ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    internal Task<ProjectDecisionMemoryStore> GetStoreAsync(CancellationToken ct) => StoreAsync(ct);

    public async Task RegisterToolsAsync(IToolDispatcher dispatcher, string workspace, CancellationToken ct)
    {
        var store = await StoreAsync(ct).ConfigureAwait(false);
        dispatcher.Register(new ProjectDecisionMemoryTool(store, workspace, "search"));
        dispatcher.Register(new ProjectDecisionMemoryTool(store, workspace, "read"));
        dispatcher.Register(new ProjectDecisionMemoryTool(store, workspace, "propose"));
    }

    public async Task<ProjectMemoriesEvent> ExecuteAsync(ProjectMemoryCommand command, CancellationToken ct = default)
    {
        ProjectDecisionMemoryStore? store = null;
        string? error = null;
        IReadOnlyList<ProjectDecisionInfo>? history = null;
        try
        {
            if (!Path.IsPathFullyQualified(command.Workspace)) throw new ArgumentException("工作区须为绝对路径。");
            store = await StoreAsync(ct).ConfigureAwait(false);
            switch (command.Operation)
            {
                case "list": break;
                case "history":
                    ArgumentException.ThrowIfNullOrWhiteSpace(command.DecisionId);
                    history = (await store.GetHistoryAsync(command.Workspace, command.DecisionId, ct).ConfigureAwait(false))
                        .Select(Project).ToArray();
                    break;
                case "save":
                    ArgumentException.ThrowIfNullOrWhiteSpace(command.DecisionId);
                    var draft = command.Draft ?? throw new ArgumentException("决策内容不能为空。");
                    await store.SaveAsync(command.Workspace, command.DecisionId, command.ExpectedRevision,
                        draft.Title, draft.Decision, draft.Rationale,
                        new DecisionMemorySource(draft.SourceReference, draft.SourceExcerpt), "desktop-user", ct).ConfigureAwait(false);
                    break;
                case "approve":
                case "revoke":
                    ArgumentException.ThrowIfNullOrWhiteSpace(command.DecisionId);
                    await store.SetStateAsync(command.Workspace, command.DecisionId, command.ExpectedRevision,
                        command.Operation == "approve" ? MemoryArtifactState.Enabled : MemoryArtifactState.Revoked,
                        "desktop-user", ct).ConfigureAwait(false);
                    break;
                default: throw new ArgumentException("未知的项目记忆操作。");
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { error = ex.Message; }
        IReadOnlyList<ProjectDecisionInfo> items = [];
        try
        {
            if (store is not null)
                items = (await store.ListAsync(command.Workspace, ct).ConfigureAwait(false)).Select(Project).ToArray();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { error ??= ex.Message; }
        return new ProjectMemoriesEvent
        {
            Sequence = 0, RequestId = command.RequestId, Workspace = command.Workspace,
            Items = items, History = history, SelectedDecisionId = command.DecisionId, Error = error,
        };
    }

    private static ProjectDecisionInfo Project(ProjectDecisionMemory item) => new(
        item.DecisionId, item.Revision, item.Workspace,
        new ProjectDecisionDraft(item.Title, item.Decision, item.Rationale, item.Source.Reference, item.Source.Excerpt),
        item.State.ToString().ToLowerInvariant(), item.CreatedAt, item.ApprovedBy, item.Source.VerifiedAt);

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            if (_store is not null) await _store.DisposeAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
