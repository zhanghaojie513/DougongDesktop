using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dougong.Agent;
using DougongDesktop.Ipc;

namespace DougongDesktop.Framework;

public sealed record HandoffResumePlan(string SessionId, string Workspace, string Title, string InitialInput)
{
    public ContextHandoffReference? ContextLink { get; init; }
}

/// <summary>Projects immutable handoffs and validates continuation against live workspace and source evidence.</summary>
public sealed class TaskHandoffService(ProjectDecisionService decisions, string sessionDirectory, string? path = null) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TaskHandoffStore? _store;
    private bool _disposed;
    internal Func<string, SessionRuntime?>? FindLiveSource { get; set; }

    internal Task<TaskHandoffStore> GetStoreAsync(CancellationToken ct) => StoreAsync(ct);

    private async Task<TaskHandoffStore> StoreAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _store ??= await TaskHandoffStore.OpenAsync(path ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dougong-desktop", "task-handoffs.jsonl"), ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<TaskHandoffsEvent> ExecuteAsync(TaskHandoffCommand command, CancellationToken ct = default)
    {
        HandoffEntryInfo? selected = null;
        HandoffInspectionInfo? inspection = null;
        string? error = null;
        IReadOnlyList<HandoffEntryInfo> items = [];
        try
        {
            if (!Path.IsPathFullyQualified(command.Workspace)) throw new ArgumentException("请先选择工作区。");
            var store = await StoreAsync(ct).ConfigureAwait(false);
            TaskHandoffRevision? result = null;
            switch (command.Operation)
            {
                case "list": break;
                case "prepare":
                    var draft = await ReadSourceAsync(command.Workspace, command.SourceSessionId, ct).ConfigureAwait(false);
                    result = await store.SaveDraftAsync(command.Workspace, "handoff-" + Guid.NewGuid().ToString("N"), 0,
                        draft, await TaskHandoffWorkspace.CaptureAsync(command.Workspace, cancellationToken: ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                    break;
                case "save-draft":
                case "commit":
                    var content = ToSdk(command.Content ?? throw new ArgumentException("请先生成交接草稿。"));
                    SourcePath(command.Workspace, content.SourceSessionId);
                    var existing = await ReadExactAsync(command, ct).ConfigureAwait(false);
                    if (existing.Content.SourceSessionId != content.SourceSessionId)
                        throw new InvalidOperationException("不能更换草稿的来源会话，请重新生成草稿。");
                    if (command.Operation == "commit") await VerifyChecksAsync(command.Workspace, content, ct).ConfigureAwait(false);
                    var snapshot = await TaskHandoffWorkspace.CaptureAsync(command.Workspace,
                        content.ReferencedFiles, ct).ConfigureAwait(false);
                    result = command.Operation == "commit"
                        ? await store.CommitAsync(command.Workspace, command.HandoffId!, command.Revision, content, snapshot, "desktop-user", ct).ConfigureAwait(false)
                        : await store.SaveDraftAsync(command.Workspace, command.HandoffId!, command.Revision, content, snapshot, ct).ConfigureAwait(false);
                    break;
                case "load": result = await ReadExactAsync(command, ct).ConfigureAwait(false); break;
                case "inspect":
                    result = await ReadExactAsync(command, ct).ConfigureAwait(false);
                    var report = await InspectAsync(result, ct).ConfigureAwait(false);
                    inspection = new HandoffInspectionInfo(report.Differences, report.Warnings, report.ReviewToken);
                    break;
                default: throw new ArgumentException("未知交接操作。");
            }
            if (result is not null) selected = Project(result);
            items = (await store.ListAsync(command.Workspace, ct).ConfigureAwait(false)).Select(Project).ToArray();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { error = ex.Message; }
        return new TaskHandoffsEvent
        {
            Sequence = 0, RequestId = command.RequestId, Workspace = command.Workspace,
            Items = items, Selected = selected, Inspection = inspection, Error = error,
        };
    }

    public async Task<HandoffResumePlan> BuildResumePlanAsync(TaskHandoffCommand command, CancellationToken ct = default)
    {
        var handoff = await ReadExactAsync(command, ct).ConfigureAwait(false);
        var report = await InspectAsync(handoff, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(command.ReviewToken) || command.ReviewToken != report.ReviewToken)
            throw new InvalidOperationException("工作区或来源在检查后发生变化，请重新检查后再接续。");
        if ((report.Differences.Count > 0 || report.Warnings.Count > 0) && !command.AcceptDifferences)
            throw new InvalidOperationException("请查看差异与待核实事项，并确认后接续。");
        // Reject an unusable handoff before creating any session or persisting a generic first input.
        await new TaskContextSession(command.Workspace, decisions, this).ConfigureHandoffAsync(new TaskContextCommand
        {
            RequestId = command.RequestId, SessionId = ResumeSessionId(command), Workspace = command.Workspace,
            Handoffs = [new(handoff.HandoffId, handoff.Revision)],
        }, ct).ConfigureAwait(false);
        return new HandoffResumePlan(ResumeSessionId(command), command.Workspace,
            "接续 · " + handoff.Content.Goal[..Math.Min(24, handoff.Content.Goal.Length)],
            "请接续已关联的任务交接，先核实下一步所依赖的当前文件与尚未执行的检查。")
        { ContextLink = new(handoff.HandoffId, handoff.Revision) };
    }

    /// <summary>Stable per confirmed request, so transport replay reopens the same session.</summary>
    public static string ResumeSessionId(TaskHandoffCommand command) => "sess-ho-" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(command.RequestId + "\0" + command.Workspace + "\0" + command.HandoffId + "@" + command.Revision)))[..20].ToLowerInvariant();

    private async Task<TaskHandoffRevision> ReadExactAsync(TaskHandoffCommand command, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command.HandoffId);
        return await (await StoreAsync(ct).ConfigureAwait(false)).ReadAsync(command.Workspace, command.HandoffId,
            command.Revision, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException("找不到所选交接修订，请刷新列表。");
    }

    private string SourcePath(string workspace, string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || !Regex.IsMatch(sessionId, @"\A[a-zA-Z0-9_-]{1,128}\z"))
            throw new ArgumentException("请先打开要交接的原会话。");
        var meta = SessionIndexStore.ReadMetadata(sessionDirectory, sessionId);
        if (meta is null || !SameWorkspace(meta.Workspace, workspace))
            throw new InvalidOperationException("原会话不属于当前工作区，或缺少元数据。请先在该工作区打开原会话。");
        var file = SessionIndexStore.JsonlPath(sessionDirectory, sessionId);
        if (!File.Exists(file)) throw new FileNotFoundException("原会话记录已不可用。");
        return file;
    }

    private async Task<TaskHandoffContent> ReadSourceAsync(string workspace, string? sessionId, CancellationToken ct)
    {
        var source = SourcePath(workspace, sessionId);
        if (FindLiveSource?.Invoke(sessionId!) is not { } live)
            return await TaskHandoffDraftBuilder.FromSessionFileAsync(sessionId!, source, ct).ConfigureAwait(false);

        // The live store holds an exclusive lease. Give the SDK parser a private, committed snapshot.
        if (live.SessionId != sessionId) throw new InvalidOperationException("交接源会话不匹配。");
        var directory = Directory.CreateTempSubdirectory("dg-handoff-");
        var snapshot = Path.Combine(directory.FullName, "source.jsonl");
        try
        {
            await using (var output = new FileStream(snapshot, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 65536, FileOptions.Asynchronous))
                await live.CopyCommittedAsync(output, ct).ConfigureAwait(false);
            return await TaskHandoffDraftBuilder.FromSessionFileAsync(live.SessionId, snapshot, ct).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(snapshot);
            directory.Delete();
        }
    }

    private async Task VerifyChecksAsync(string workspace, TaskHandoffContent content, CancellationToken ct)
    {
        var observed = await ReadSourceAsync(workspace, content.SourceSessionId, ct).ConfigureAwait(false);
        foreach (var check in content.Checks.Where(c => c.Status is HandoffCheckStatus.Passed or HandoffCheckStatus.Failed))
        {
            if (!observed.Checks.Any(c => c.Command == check.Command && c.Status == check.Status
                && c.Evidence?.Reference == check.Evidence?.Reference && c.Evidence?.Excerpt == check.Evidence?.Excerpt))
                throw new InvalidOperationException("检查结论与原会话工具终态不一致。请保留原始证据，或将该项标为待核实。");
        }
        var store = await decisions.GetStoreAsync(ct).ConfigureAwait(false);
        foreach (var reference in content.Decisions)
            if (!(await store.GetHistoryAsync(workspace, reference.DecisionId, ct).ConfigureAwait(false)).Any(m => m.Revision == reference.Revision))
                throw new InvalidOperationException($"找不到关联决策的精确修订：{reference.DecisionId}@{reference.Revision}");
    }

    internal async Task<TaskHandoffInspection> InspectAsync(TaskHandoffRevision handoff, CancellationToken ct)
    {
        var report = await TaskHandoffContinuation.InspectAsync(handoff,
            await decisions.GetStoreAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        var warnings = report.Warnings.ToList();
        try
        {
            var source = await ReadSourceAsync(handoff.Workspace, handoff.Content.SourceSessionId, ct).ConfigureAwait(false);
            foreach (var check in handoff.Content.Checks.Where(c => c.Evidence is not null))
                if (!source.Checks.Any(c => c.Command == check.Command && c.Status == check.Status && c.Evidence == check.Evidence))
                    warnings.Add("历史检查来源已不可复核：" + check.Command);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { warnings.Add("原会话来源已不可复核，请按保留的摘录人工核实。"); }
        var allWarnings = warnings.Distinct(StringComparer.Ordinal).ToArray();
        var token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(report.ReviewToken + JsonSerializer.Serialize(allWarnings))));
        return report with
        {
            Warnings = allWarnings, ReviewToken = token,
            ResumePrompt = report.ResumePrompt + "\n来源复核提示：" + JsonSerializer.Serialize(allWarnings),
        };
    }

    private static bool SameWorkspace(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    private static DecisionMemorySource ToSdk(HandoffSourceInfo s) => new(s.Reference, s.Excerpt, s.VerifiedAt);
    private static TaskHandoffContent ToSdk(HandoffContentInfo c) => new(c.SourceSessionId, c.Goal, c.CompletionCriteria,
        c.Progress, c.Checks.Select(x => new HandoffCheck(x.Command, Enum.Parse<HandoffCheckStatus>(x.Status, true),
            x.Evidence is null ? null : ToSdk(x.Evidence))).ToArray(), c.RemainingWork, c.Blockers, c.NextStep,
        c.Decisions.Select(x => new HandoffDecisionReference(x.DecisionId, x.Revision)).ToArray(),
        c.Sources.Select(ToSdk).ToArray(), c.ReferencedFiles);
    private static HandoffSourceInfo Project(DecisionMemorySource s) => new(s.Reference, s.Excerpt, s.VerifiedAt);
    private static HandoffEntryInfo Project(TaskHandoffRevision h) => new(h.HandoffId, h.Revision, h.Workspace,
        h.State.ToString().ToLowerInvariant(), new HandoffContentInfo(h.Content.SourceSessionId, h.Content.Goal,
            h.Content.CompletionCriteria, h.Content.Progress, h.Content.Checks.Select(x => new HandoffCheckInfo(x.Command,
                x.Status.ToString().ToLowerInvariant(), x.Evidence is null ? null : Project(x.Evidence))).ToArray(),
            h.Content.RemainingWork, h.Content.Blockers, h.Content.NextStep,
            h.Content.Decisions.Select(x => new HandoffDecisionInfo(x.DecisionId, x.Revision)).ToArray(),
            h.Content.Sources.Select(Project).ToArray(), h.Content.ReferencedFiles), h.Snapshot.HeadCommit,
        h.Snapshot.Branch, h.Snapshot.CapturedAt, h.Snapshot.Files.Select(x => x.Path).ToArray(), h.CreatedAt);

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
