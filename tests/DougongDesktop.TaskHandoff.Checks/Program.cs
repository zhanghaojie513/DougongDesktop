using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Dougong.Agent;
using DougongDesktop.App.Shell;
using DougongDesktop.Framework;
using DougongDesktop.Ipc;
using TKCode.Arc;
using ArcButton = TKCode.Arc.Button;

var failed = 0;
void Check(string name, bool condition)
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} {name}");
    if (!condition) failed++;
}
AppBuilder.Configure<DougongDesktop.App.App>()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).UseSkia()
    .UseArc(arc => arc.UseArcControls().UseArcSpecialAi().UseArcBlocksApp().UseArcBlocksAi().UseArcDock().UseArcMarkdown().UseArcHighlighting().UseArcCodeEditor())
    .SetupWithoutStarting();
var root = Path.Combine(Path.GetTempPath(), "dg-task-handoff-" + Guid.NewGuid().ToString("N"));
var workspace = Path.Combine(root, "workspace");
var sessions = Path.Combine(root, "sessions");
var memoryPath = Path.Combine(root, "memory.jsonl");
var handoffPath = Path.Combine(root, "handoffs.jsonl");
Directory.CreateDirectory(workspace);
Directory.CreateDirectory(sessions);
var decisions = new ProjectDecisionService(memoryPath);
var service = new TaskHandoffService(decisions, sessions, handoffPath);
TaskHandoffCommand Command(string operation, HandoffEntryInfo? entry = null) => new()
{
    RequestId = Guid.NewGuid().ToString("N"), Workspace = workspace, SourceSessionId = "original",
    Operation = operation, HandoffId = entry?.HandoffId, Revision = entry?.Revision ?? 0,
};
bool Denied(TaskHandoffCommand cmd)
{
    try { service.BuildResumePlanAsync(cmd).GetAwaiter().GetResult(); return false; }
    catch (InvalidOperationException) { return true; }
}
try
{
    // Isolated real Git workspace, no user state or provider calls.
    void Git(params string[] arguments)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = workspace, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("-c"); info.ArgumentList.Add("core.longpaths=true");
        info.ArgumentList.Add("-c"); info.ArgumentList.Add("core.autocrlf=false");
        foreach (var a in arguments) info.ArgumentList.Add(a);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd(); var error = process.StandardError.ReadToEnd();
        process.WaitForExit(); if (process.ExitCode != 0) throw new Exception(output + error);
    }
    Git("init", "-q"); Git("config", "user.name", "Handoff checks"); Git("config", "user.email", "checks@example.invalid");
    File.WriteAllText(Path.Combine(workspace, "target.txt"), "original");
    Git("add", "target.txt"); Git("commit", "-qm", "initial");
    using (var logScope = new LogScope(JsonlAgentStore.OpenAsync(SessionIndexStore.JsonlPath(sessions, "original"), "original").GetAwaiter().GetResult()))
    {
        void Write(StoreRecordKind kind, object payload) => logScope.Log.CommitAsync(new StoreRecord(0, kind, JsonSerializer.SerializeToElement(payload))).GetAwaiter().GetResult();
        Write(StoreRecordKind.UserInput, "完成解析器实现");
        Write(StoreRecordKind.ToolCallStarted, new { id = "build", tool = "shell", arguments = "{\"command\":\"dotnet build\"}" });
        Write(StoreRecordKind.ToolCallCompleted, new { id = "build", tool = "shell", outcome = "Succeeded", content = "{\"exitCode\":0}" });
        Write(StoreRecordKind.ModelResponse, new { text = "解析器实现完成，仍需运行测试。", calls = Array.Empty<object>() });
    }
    SessionIndexStore.SaveMetadata(sessions, new("original", "Parser", workspace, DateTimeOffset.UtcNow, 1));
    var panel = new TaskHandoffsPanel();
    panel.SetContext(workspace, "original");
    TaskHandoffCommand? last = null;
    TaskHandoffsEvent? result = null;
    HandoffResumePlan? plan = null;
    panel.Requested += command =>
    {
        last = (TaskHandoffCommand)JsonSerializer.Deserialize<ClientCommand>(
            JsonSerializer.Serialize<ClientCommand>(command, DesktopProtocol.Json), DesktopProtocol.Json)!;
        if (last.Operation == "resume")
        {
            plan = service.BuildResumePlanAsync(last).GetAwaiter().GetResult();
            panel.CompleteResume(last.RequestId);
        }
        else
        {
            result = (TaskHandoffsEvent)JsonSerializer.Deserialize<ServerEvent>(
                JsonSerializer.Serialize<ServerEvent>(service.ExecuteAsync(last).GetAwaiter().GetResult(), DesktopProtocol.Json), DesktopProtocol.Json)!;
            panel.Apply(result);
        }
    };
    void Click(string label) => panel.GetLogicalDescendants().OfType<ArcButton>()
        .First(b => b.Content?.ToString() == label).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    Textarea Field(string label) => panel.GetLogicalDescendants().OfType<Textarea>().Single(f => f.Label == label);
    Click("生成交接草稿");
    var draft = result!.Selected!;
    Check("prepare-uses-real-session-evidence-over-ipc", result.Error is null && draft.State == "draft"
        && draft.Content.Checks.Single() is { Status: "passed", Evidence.Reference: "session:original@3" }
        && draft.Content.Goal == "完成解析器实现");
    Check("draft-cannot-resume", Denied(Command("resume", draft)));
    Click("确认保存交接");
    Check("incomplete-draft-cannot-commit", result!.Error is not null);
    Field("完成条件（每行一项）").Text = "构建和测试通过";
    Field("下一步").Text = "读取 target.txt，执行 dotnet test。";
    Field("需核对的文件路径（相对工作区，每行一项）").Text = "target.txt";
    Field("尚未执行的检查命令（每行一项）").Text = "dotnet test";
    Click("保存草稿");
    var reviewed = result!.Selected!;
    var fake = reviewed.Content with { Checks = [new("dotnet test", "passed", new("session:original@3", "fake"))] };
    var rejected = service.ExecuteAsync(Command("commit", reviewed) with { Content = fake }).GetAwaiter().GetResult();
    Check("fabricated-success-is-rejected", rejected.Error is not null);
    var decision = decisions.ExecuteAsync(new ProjectMemoryCommand
    {
        RequestId = "decision-create", Workspace = workspace, Operation = "save", DecisionId = "transport",
        Draft = new ProjectDecisionDraft("Transport", "stdio", "local", "session:original@1", "Use stdio"),
    }).GetAwaiter().GetResult();
    Check("linked-decision-created", decision.Error is null);
    Field("关联决策（每行 决策ID@修订号，可留空）").Text = "transport@1";
    Click("确认保存交接");
    var committed = result!.Selected!;
    Check("reviewed-content-commits-exact-revision", result.Error is null && committed.State == "committed"
        && committed.Revision == reviewed.Revision + 1 && Field("任务目标").IsReadOnly);
    var other = service.ExecuteAsync(Command("prepare") with { Workspace = workspace + "-other" }).GetAwaiter().GetResult();
    Check("cross-workspace-source-is-rejected", other.Error is not null);
    Click("检查后接续");
    var inspection = result!.Inspection!;
    Check("inspection-marks-unrun-checks", inspection.Warnings.Any(w => w.Contains("dotnet test")));
    Click("新建会话并接续");
    Check("ui-requires-explicit-warning-acknowledgement", plan is null && last!.Operation == "inspect");
    var resume = Command("resume", committed) with { ReviewToken = inspection.ReviewToken };
    Check("host-requires-explicit-warning-acknowledgement", Denied(resume));
    File.WriteAllText(Path.Combine(workspace, "target.txt"), "changed after inspection");
    var changed = service.ExecuteAsync(Command("inspect", committed)).GetAwaiter().GetResult();
    var stale = resume with { AcceptDifferences = true };
    if (args.Contains("--break=review-token")) stale = stale with { ReviewToken = changed.Inspection!.ReviewToken };
    Check("changes-after-review-invalidate-token", Denied(stale));
    Check("inspection-reports-live-file-change", changed.Inspection!.Differences.Any(x => x.Contains("target.txt")));
    Click("检查后接续");
    panel.GetLogicalDescendants().OfType<TKCode.Arc.Switch>().Single().IsChecked = true;
    Click("新建会话并接续");
    Check("ui-resumes-with-only-reviewed-handoff", plan is not null && plan.SessionId != "original"
        && plan.ContextLink is { } link && link.HandoffId == last!.HandoffId && link.Revision == last.Revision
        && !plan.InitialInput.Contains("target.txt") && !plan.InitialInput.Contains("dotnet test")
        && !plan.InitialInput.Contains("NotRun") && last.AcceptDifferences);
    Check("replay-has-stable-new-session-id", plan!.SessionId == TaskHandoffService.ResumeSessionId(last!));
    SessionIndexStore.SaveMetadata(sessions, new(plan.SessionId, plan.Title, workspace, DateTimeOffset.UtcNow, 0, plan.InitialInput));
    Check("interrupted-create-preserves-first-input", SessionIndexStore.ReadMetadata(sessions, plan.SessionId)?.HandoffInput == plan.InitialInput);
    decisions.ExecuteAsync(new ProjectMemoryCommand
    {
        RequestId = "decision-revoke", Workspace = workspace, Operation = "revoke", DecisionId = "transport", ExpectedRevision = 1,
    }).GetAwaiter().GetResult();
    var revoked = service.ExecuteAsync(Command("inspect", committed)).GetAwaiter().GetResult();
    Check("revoked-decision-is-visible", revoked.Inspection!.Differences.Any(d => d.Contains("transport@1")));
    // Source loss must itself invalidate an already reviewed report.
    var beforeLoss = service.ExecuteAsync(Command("inspect", committed)).GetAwaiter().GetResult();
    File.Move(SessionIndexStore.JsonlPath(sessions, "original"), Path.Combine(sessions, "removed.log"));
    Check("source-loss-invalidates-review", Denied(Command("resume", committed) with
        { AcceptDifferences = true, ReviewToken = beforeLoss.Inspection!.ReviewToken }));
    var lost = service.ExecuteAsync(Command("inspect", committed)).GetAwaiter().GetResult();
    Check("missing-source-is-visible", lost.Inspection!.Warnings.Any(w => w.Contains("原会话")));
    // An actual transport failure must release pending state so a new request works.
    panel.SetContext(workspace, "original");
    var offline = new TaskHandoffsPanel(); offline.SetContext(workspace, "original");
    TaskHandoffCommand? offlineRequest = null;
    offline.Requested += c => offlineRequest = c;
    void OfflineClick() => offline.GetLogicalDescendants().OfType<ArcButton>().First(b => b.Content?.ToString() == "刷新交接列表")
        .RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    OfflineClick(); var firstRequest = offlineRequest!.RequestId;
    offline.ShowTransportError(firstRequest); OfflineClick();
    Check("transport-failure-allows-retry", offlineRequest!.RequestId != firstRequest);
    if (args.Contains("--render"))
    {
        var window = new Window { Width = 840, Height = 1100, Content = new ScrollViewer { Content = panel }, Padding = new Thickness(24) };
        window.Show(); window.Measure(new Size(840, 1100)); window.Arrange(new Rect(0, 0, 840, 1100));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(840, 1100), new Vector(96, 96));
        bitmap.Render(window); bitmap.Save(Path.Combine(Path.GetTempPath(), "dougong-task-handoff-preview.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        window.Close();
    }
    service.DisposeAsync().AsTask().GetAwaiter().GetResult();
    service = new TaskHandoffService(decisions, sessions, handoffPath);
    var restored = service.ExecuteAsync(Command("load", committed)).GetAwaiter().GetResult();
    Check("restart-preserves-exact-committed-content", restored.Error is null
        && restored.Selected?.State == "committed" && restored.Selected.Revision == committed.Revision
        && restored.Selected.Content.NextStep == committed.Content.NextStep);
    // A continuation is mandatory context, unlike an optional association in an ordinary task.
    var largeDraftResult = service.ExecuteAsync(Command("prepare")).GetAwaiter().GetResult();
    // The source log was deliberately removed above; restore it for the next real review/commit.
    if (largeDraftResult.Error is not null)
    {
        File.Move(Path.Combine(sessions, "removed.log"), SessionIndexStore.JsonlPath(sessions, "original"));
        largeDraftResult = service.ExecuteAsync(Command("prepare")).GetAwaiter().GetResult();
    }
    var largeDraft = largeDraftResult.Selected!;
    var largeContent = largeDraft.Content with { CompletionCriteria = ["done"], NextStep = "read target.txt", Progress = new string('x', 7800) };
    var largeCommitted = service.ExecuteAsync(Command("commit", largeDraft) with { Content = largeContent }).GetAwaiter().GetResult().Selected!;
    var largeReport = service.ExecuteAsync(Command("inspect", largeCommitted)).GetAwaiter().GetResult();
    var largeResume = Command("resume", largeCommitted) with { AcceptDifferences = true, ReviewToken = largeReport.Inspection!.ReviewToken };
    Check("oversize-resume-plan-is-rejected-before-session-creation", Denied(largeResume)
        && !SessionIndexStore.Exists(sessions, TaskHandoffService.ResumeSessionId(largeResume)));
    // DTO equality compares list instances, compare serialized content instead.
    Check("restart-content-roundtrips", JsonSerializer.Serialize(restored.Selected, DesktopProtocol.Json) == JsonSerializer.Serialize(committed, DesktopProtocol.Json));
    // Exercise the production host handler without opening a listener or touching the user's endpoint/config.
    service.DisposeAsync().AsTask().GetAwaiter().GetResult();
    decisions.DisposeAsync().AsTask().GetAwaiter().GetResult();
    var options = new EngineOptions { BaseUrl = "https://offline.invalid", Model = "offline-test", ApiKey = "offline-test", SessionDirectory = sessions, Workspace = workspace };
    using var composer = new SessionComposer(options, memoryPath, handoffPath);
    var host = new DougongDesktop.AgentHost.IpcServer(composer, options, workspace);
    var handler = typeof(DougongDesktop.AgentHost.IpcServer).GetMethod("HandleAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
    var activeSessions = (System.Collections.Concurrent.ConcurrentDictionary<string, SessionRuntime>)typeof(DougongDesktop.AgentHost.IpcServer)
        .GetField("_sessions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(host)!;
    var hostDecisions = (ProjectDecisionService)typeof(SessionComposer).GetField("_projectDecisions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(composer)!;
    var hostHandoffs = (TaskHandoffService)typeof(SessionComposer).GetField("_handoffs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(composer)!;
    ServerEvent[] Dispatch(ClientCommand command)
    {
        using var output = new MemoryStream();
        var connection = IpcConnection.FromStream(output);
        try
        {
            // The real host dispatch runs without Avalonia's UI synchronization context.
            Task.Run(() => (Task)handler.Invoke(host, [JsonSerializer.SerializeToElement(command, DesktopProtocol.Json),
                connection, CancellationToken.None])!).WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            return System.Text.Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => JsonSerializer.Deserialize<ServerEvent>(line, DesktopProtocol.Json)!).ToArray();
        }
        finally { connection.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
    TaskHandoffCommand FreshResume(HandoffEntryInfo entry, string requestId)
    {
        var report = composer.ExecuteHandoffAsync(Command("inspect", entry), default).GetAwaiter().GetResult();
        return Command("resume", entry) with { RequestId = requestId, AcceptDifferences = true, ReviewToken = report.Inspection!.ReviewToken };
    }
    try
    {
        var sourcePath = SessionIndexStore.JsonlPath(sessions, "branch-source");
        using (var log = new LogScope(JsonlAgentStore.OpenAsync(sourcePath, "branch-source").GetAwaiter().GetResult()))
        {
            void Write(StoreRecordKind kind, object payload) =>
                log.Log.CommitAsync(new StoreRecord(0, kind, JsonSerializer.SerializeToElement(payload))).GetAwaiter().GetResult();
            Write(StoreRecordKind.UserInput, "首问");
            Write(StoreRecordKind.ModelResponse, new { text = "重复回复", calls = new[] { new { id = "lookup", tool = "read" } } });
            Write(StoreRecordKind.ToolCallStarted, new { id = "lookup", tool = "read", arguments = "{}" });
            Write(StoreRecordKind.ToolCallCompleted, new { id = "lookup", tool = "read", outcome = "Succeeded", content = "内容" });
            Write(StoreRecordKind.UserInput, "次问");
            Write(StoreRecordKind.ModelResponse, new { text = "重复回复" });
            Write(StoreRecordKind.UserInput, "不应出现在分支");
            Write(StoreRecordKind.ModelResponse, new { text = "后续回答" });
        }
        var originalBytes = File.ReadAllBytes(sourcePath);
        var source = Dispatch(new OpenSessionCommand { SessionId = "branch-source", RequestId = "read-source" })
            .OfType<SessionOpenedEvent>().Single().Snapshot;
        var point = new BranchMessageCommand { SessionId = source.Id, RequestId = "at-reply",
            TurnId = source.Turns[1].Id, ItemId = source.Turns[1].Items[1].Id };
        var events = Dispatch(point);
        var fork = events.OfType<SessionOpenedEvent>().SingleOrDefault() ??
            throw new InvalidOperationException(string.Join(", ", events.Select(e => e.ToString())));
        Check("branch-at-second-identical-answer", fork.RequestId == point.RequestId && fork.Snapshot.Id != source.Id &&
            fork.Snapshot.Turns.Count == 2 && fork.Snapshot.Turns.Last().Items.Last() is AssistantMessageItem { Text: "重复回复" } &&
            !fork.Snapshot.Turns.SelectMany(t => t.Items).OfType<UserMessageItem>().Any(m => m.Text.Contains("不应出现在分支")));
        var userFork = Dispatch(point with { RequestId = "at-question", ItemId = source.Turns[1].Items[0].Id })
            .OfType<SessionOpenedEvent>().Single();
        Check("branch-at-user-excludes-answer", userFork.Snapshot.Turns.Last().Items is [UserMessageItem { Text: "次问" }]);
        var paired = Dispatch(point with { RequestId = "paired", TurnId = source.Turns[0].Id,
            ItemId = source.Turns[0].Items[1].Id }).OfType<SessionOpenedEvent>().Single();
        Check("branch-includes-paired-tool-only", paired.Snapshot.Turns.Count == 1 &&
            paired.Snapshot.Turns[0].Items.OfType<DougongDesktop.Ipc.ToolCallItem>().Single().ResultText == "内容");
        var full = Dispatch(new BranchSessionCommand { RequestId = "whole", SessionId = source.Id })
            .OfType<SessionOpenedEvent>().Single();
        Check("whole-session-branch-still-includes-final-turn", full.Snapshot.Turns.Count == 3);
        var beforeInvalid = Directory.GetFiles(sessions, "*.jsonl").Length;
        Check("invalid-branch-never-copies-full-session",
            Dispatch(point with { RequestId = "invalid", TurnId = source.Turns[0].Id }) is [CommandFailedEvent { RequestId: "invalid" }] &&
            Directory.GetFiles(sessions, "*.jsonl").Length == beforeInvalid);
        activeSessions.TryRemove(source.Id, out var released);
        released!.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Check("branch-preserves-source", File.ReadAllBytes(sourcePath).SequenceEqual(originalBytes) &&
            !Directory.EnumerateFiles(sessions, ".branch-*.tmp").Any());

        Check("missing-session-read-replies", Dispatch(new ReadJobOutputCommand
            { RequestId = "read", SessionId = "missing", JobId = "job" })
            is [CommandFailedEvent { RequestId: "read", Method: "job/read" }]);
        Check("missing-session-stop-replies", Dispatch(new StopJobCommand
            { RequestId = "stop", SessionId = "missing", JobId = "job" })
            is [CommandFailedEvent { RequestId: "stop", Method: "job/stop" }]);
        Check("shared-registry-replies-with-session", Dispatch(new ListSubagentsCommand
            { RequestId = "agents", SessionId = "original" })
            is [SubagentsListedEvent { RequestId: "agents", SessionId: "original", Agents.Count: 0 }]);
        var hostLarge = FreshResume(largeCommitted, "host-large-new");
        var deniedNew = Dispatch(hostLarge);
        Check("host-never-opens-new-resume-with-omitted-required-handoff", deniedNew is [TaskHandoffsEvent { Error: not null }]
            && !SessionIndexStore.Exists(sessions, TaskHandoffService.ResumeSessionId(hostLarge)));
        var replayLarge = FreshResume(largeCommitted, "host-large-interrupted");
        var largeId = TaskHandoffService.ResumeSessionId(replayLarge);
        using var emptyLargeLog = new LogScope(JsonlAgentStore.OpenAsync(SessionIndexStore.JsonlPath(sessions, largeId), largeId).GetAwaiter().GetResult());
        SessionIndexStore.SaveMetadata(sessions, new(largeId, "interrupted", workspace, DateTimeOffset.UtcNow, 0, "generic old input"));
        var largeState = new TaskContextSession(workspace, hostDecisions, hostHandoffs);
        var largeClient = new HostCaptureClient();
        var largeLoop = new LoopAgentRuntime(largeClient, new ToolDispatcher(workspace: workspace)) { UserContext = largeState.BuildForRunAsync };
        var emptyLarge = new SessionRuntime(largeId, "interrupted", workspace, largeLoop, "fake", () => 1) { TaskContext = largeState };
        activeSessions[largeId] = emptyLarge;
        var deniedReplay = Dispatch(replayLarge);
        Check("empty-session-replay-cannot-bypass-handoff-budget", deniedReplay is [TaskHandoffsEvent { Error: not null }]
            && largeClient.Calls.Count == 0 && emptyLarge.Snapshot().Turns.Count == 0);
        var replaySmall = FreshResume(committed, "host-small-interrupted");
        var smallId = TaskHandoffService.ResumeSessionId(replaySmall);
        using var smallLog = new LogScope(JsonlAgentStore.OpenAsync(SessionIndexStore.JsonlPath(sessions, smallId), smallId).GetAwaiter().GetResult());
        SessionIndexStore.SaveMetadata(sessions, new(smallId, "interrupted", workspace, DateTimeOffset.UtcNow, 0, "generic old input"));
        var smallState = new TaskContextSession(workspace, hostDecisions, hostHandoffs);
        var smallClient = new HostCaptureClient();
        var smallLoop = new LoopAgentRuntime(smallClient, new ToolDispatcher(workspace: workspace), new FixedStoreAccessor(smallLog.Log)) { UserContext = smallState.BuildForRunAsync };
        long hostSequence = 0;
        var emptySmall = new SessionRuntime(smallId, "resume", workspace, smallLoop, "fake", () => ++hostSequence, store: smallLog.Log) { TaskContext = smallState };
        activeSessions[smallId] = emptySmall;
        var replayEvents = Dispatch(replaySmall);
        var reopened = replayEvents.OfType<SessionOpenedEvent>().Single();
        Check("empty-session-replay-sends-linked-context-after-open", replayEvents is
            [SessionOpenedEvent, TaskContextEvent { Handoffs: [var replayLink] } linked] && linked.RequestId == replaySmall.RequestId
            && linked.SessionId == smallId && replayLink.HandoffId == committed.HandoffId && replayLink.Revision == committed.Revision);
        var savedPolicy = SessionIndexStore.ReadMetadata(sessions, smallId)!;
        Check("empty-session-replay-installs-and-persists-required-policy", reopened.HandoffInput?.StartsWith("请接续") == true
            && savedPolicy.ContextPolicy?.RequireHandoffs == true && smallState.Policy.RequireHandoffs
            && savedPolicy.HandoffInput == reopened.HandoffInput && savedPolicy.ContextPolicy.Handoffs.Single().HandoffId == committed.HandoffId);
        Task.Run(() => emptySmall.RunTurnAsync(reopened.HandoffInput!, _ => Task.CompletedTask, default)).GetAwaiter().GetResult();
        Check("replayed-first-turn-model-sees-complete-handoff-before-short-input", smallClient.Calls.Count == 1
            && smallClient.Calls[0].Any(m => m.Role == Microsoft.Extensions.AI.ChatRole.User && m.Text?.Contains("handoff:" + committed.HandoffId) == true)
            && smallClient.Calls[0].Last().Text == reopened.HandoffInput);
        var afterStarted = Dispatch(replaySmall).OfType<SessionOpenedEvent>().Single();
        Check("completed-first-turn-replay-does-not-auto-submit-again", afterStarted.HandoffInput is null && smallClient.Calls.Count == 1);
    }
    finally { host.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

}
finally
{
    service.DisposeAsync().AsTask().GetAwaiter().GetResult(); decisions.DisposeAsync().AsTask().GetAwaiter().GetResult();
    DeleteOwnedDirectory(root);
}
Console.WriteLine(failed == 0 ? "TASK-HANDOFF-DESKTOP: ALL PASS" : $"TASK-HANDOFF-DESKTOP: {failed} FAILURE(S)");
return failed == 0 ? 0 : 1;

static void DeleteOwnedDirectory(string path)
{
    var clock = Stopwatch.StartNew();
    while (Directory.Exists(path))
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }
            Directory.Delete(path, true);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            && clock.Elapsed < TimeSpan.FromSeconds(3))
        {
            Thread.Sleep(30);
        }
    }
}

sealed class LogScope(JsonlAgentStore log) : IDisposable
{
    public JsonlAgentStore Log => log;
    public void Dispose() => log.DisposeAsync().AsTask().GetAwaiter().GetResult();
}

sealed class HostCaptureClient : Microsoft.Extensions.AI.IChatClient
{
    public List<List<Microsoft.Extensions.AI.ChatMessage>> Calls { get; } = [];
    public Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, Microsoft.Extensions.AI.ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public async IAsyncEnumerable<Microsoft.Extensions.AI.ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, Microsoft.Extensions.AI.ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Calls.Add(messages.ToList()); await Task.CompletedTask;
        yield return new(Microsoft.Extensions.AI.ChatRole.Assistant, "continued");
    }
    public object? GetService(Type type, object? key = null) => null;
    public void Dispose() { }
}
