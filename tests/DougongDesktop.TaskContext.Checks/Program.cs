using System.Runtime.CompilerServices;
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
using Microsoft.Extensions.AI;
using TKCode.Arc;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;
using ArcButton = TKCode.Arc.Button;

var failed = 0;
void Check(string name, bool pass) { Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {name}"); if (!pass) failed++; }
var root = Path.Combine(Path.GetTempPath(), "dg-context-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var workspace = Path.Combine(root, "workspace"); Directory.CreateDirectory(workspace);
var memoryPath = Path.Combine(root, "memory.jsonl"); var handoffPath = Path.Combine(root, "handoff.jsonl");
TaskContextBundle full;
try
{
    var connectorPath = Path.Combine(root, "mcp-servers.json");
    var legacyConnectors = """
        [
          {"id":"local","name":"filesystem","transport":"stdio","commandOrUrl":"npx filesystem","args":["--read-only"],"enabled":true},
          {"id":"retired","name":"remote memory","transport":"http","commandOrUrl":"https://example.invalid/mcp","enabled":true,"integration":"powercontext","scopeId":"old-scope","workspace":"/old-project","tokenEnvironmentVariable":"OLD_TOKEN"},
          {"id":"remote","name":"ordinary MCP","transport":"sse","commandOrUrl":"https://example.invalid/sse","enabled":false},
          {"id":"retired-disabled","name":"old integration","transport":"http","commandOrUrl":"https://example.invalid/mcp","enabled":false,"integration":"PowerContext"}
        ]
        """;
    await File.WriteAllTextAsync(connectorPath, legacyConnectors);
    var genericConnectors = McpServerConfigStore.Load(connectorPath);
    Check("removed-integration-not-reinterpreted-as-generic-mcp", genericConnectors.Count == 2 && genericConnectors.All(c => !c.Id.StartsWith("retired")));
    Check("ordinary-mcp-settings-survive-legacy-filter", genericConnectors[0] is { Transport: "stdio", Enabled: true, Args: ["--read-only"] }
        && genericConnectors[1] is { Transport: "sse", Enabled: false });
    Check("legacy-config-read-does-not-rewrite-user-file", await File.ReadAllTextAsync(connectorPath) == legacyConnectors);
    McpServerConfigStore.Save(genericConnectors, connectorPath);
    Check("saving-mcp-config-removes-retired-fields", !File.ReadAllText(connectorPath).Contains("scopeId")
        && !File.ReadAllText(connectorPath).Contains("powercontext", StringComparison.OrdinalIgnoreCase)
        && McpServerConfigStore.Load(connectorPath).Count == 2);
    await using (var memories = await ProjectDecisionMemoryStore.OpenAsync(memoryPath))
    await using (var handoffs = await TaskHandoffStore.OpenAsync(handoffPath))
    {
        var evidence = new DecisionMemorySource("session:original@17", "采用 stdio \\\"中文😀\\n 真实来源");
        await memories.SaveAsync(workspace, "transport", 0, "stdio 通信", "采用 stdio", "本地进程通信", evidence, "user");
        await memories.SaveAsync(workspace, "transport", 1, "候选 http", "改用 http", "待审", evidence);
        await memories.SaveAsync(workspace, "other", 0, "无关存储", "数据库", "持久化", evidence, "user");
        await memories.SaveAsync(workspace + "-foreign", "foreign", 0, "stdio 外部", "stdio", "不同项目", evidence, "user");
        var assembler = new TaskContextAssembler(memories, handoffs);
        full = await assembler.AssembleAsync(new(workspace, "stdio"));
        Check("active-exact-revision-and-source-not-candidate-or-foreign", full.Items is [{ Id: "transport", Revision: 1 }] && full.Items[0].Sources[0].Excerpt == evidence.Excerpt);
        Check("no-hit-no-fabrication", (await assembler.AssembleAsync(new(workspace, "zz_no_match"))).UserContext == "");
        Check("empty-query-does-not-dump-memory", (await assembler.AssembleAsync(new(workspace, "  "))).Items.Count == 0);
        Check("deterministic-repeat", full.UserContext == (await assembler.AssembleAsync(new(workspace, "stdio"))).UserContext);
        var excluded = await assembler.AssembleAsync(new(workspace, "stdio", ExcludedKeys: ["decision:transport@1"]));
        Check("exclusion-reported", excluded.Items.Count == 0 && excluded.Omissions.Single().Reason == "excluded");
        var escaped = await memories.SaveAsync(workspace, "escaped", 0, "stdio escapes", string.Concat(Enumerable.Repeat("\"\\\n中文😀", 1000)), "stdio", evidence, "user");
        var strict = true;
        foreach (var budget in new[] { 0, 1, 64, 256, 511, 1024, 2000, 8000, 64000 })
        {
            var b = await assembler.AssembleAsync(new(workspace, "stdio", MaxChars: budget));
            strict &= b.UsedChars == b.UserContext.Length && b.UsedChars <= budget;
            strict &= b.Items.All(i => i.Sources.All(s => evidence.Excerpt.StartsWith(s.Excerpt, StringComparison.Ordinal)));
        }
        Check("strict-final-wrapper-json-budget-escape-unicode", strict);
        var clipped = await assembler.AssembleAsync(new(workspace, "stdio", MaxChars: 2000));
        Check("bounded-clipping-reported", clipped.Items.Any(i => i.Truncated) && clipped.Omissions.Any(o => o.Reason.Contains("clipped")));
        await memories.SetStateAsync(workspace, "escaped", escaped.Revision, MemoryArtifactState.Revoked, "user");
        await memories.SetStateAsync(workspace, "transport", 2, MemoryArtifactState.Revoked, "user");
        Check("revocation-exits-recall", (await assembler.AssembleAsync(new(workspace, "stdio"))).Items.Count == 0);
        await memories.SaveAsync(workspace, "transport", 3, "stdio 通信", "采用 stdio", "本地通信", evidence, "user");
        await File.WriteAllTextAsync(Path.Combine(workspace, "state.txt"), "before");
        var content = new TaskHandoffContent("source", "stdio task", ["done"], "progress", [], ["next"], [], "read state", [], [evidence], ["state.txt"]);
        var snapshot = await TaskHandoffWorkspace.CaptureAsync(workspace, ["state.txt"]);
        await handoffs.SaveDraftAsync(workspace, "draft", 0, content, snapshot);
        await handoffs.SaveDraftAsync(workspace, "linked", 0, content, snapshot);
        await handoffs.CommitAsync(workspace, "linked", 1, content, snapshot, "user");
        Check("no-automatic-history-handoff", !(await assembler.AssembleAsync(new(workspace, "stdio"))).Items.Any(x => x.Kind == "handoff"));
        Check("draft-not-injected", (await assembler.AssembleAsync(new(workspace, "", [new("draft", 1)]))).Omissions.Single().Reason == "unavailable-or-unconfirmed");
        var first = await assembler.AssembleAsync(new(workspace, "", [new("linked", 2), new("linked", 2)], MaxChars: 16000));
        await File.WriteAllTextAsync(Path.Combine(workspace, "state.txt"), "after");
        var second = await assembler.AssembleAsync(new(workspace, "", [new("linked", 2)], MaxChars: 16000));
        Check("exact-explicit-link-deduplicated-and-reinspected", first.Items.Count == 1 && second.Items.Count == 1 && first.Items[0].Review != second.Items[0].Review);
        var priority = await assembler.AssembleAsync(new(workspace, "stdio", [new("linked", 2)], MaxChars: 16000, MaxItems: 1));
        Check("explicit-handoff-prioritized-over-auto-decisions", priority.Items is [{ Kind: "handoff", Truncated: false }]);
        var atomic = await assembler.AssembleAsync(new(workspace, "", [new("linked", 2)], MaxChars: second.UsedChars - 1));
        Check("handoff-review-is-atomic-under-budget-pressure", atomic.Items.Count == 0
            && atomic.Omissions.Single() is { Key: "handoff:linked@2", Reason: "character-budget" });
        var largeContent = content with { Progress = new string('x', 7800) };
        await handoffs.SaveDraftAsync(workspace, "large-required", 0, largeContent, snapshot);
        await handoffs.CommitAsync(workspace, "large-required", 1, largeContent, snapshot, "user");
        Check("handoff-workspace-isolation", (await assembler.AssembleAsync(new(workspace + "-foreign", "", [new("linked", 2)]))).Items.Count == 0);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        var cancelled = false;
        try { await assembler.AssembleAsync(new(workspace, "stdio"), cancellationToken: cancel.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        Check("assembler-cancellation-propagates", cancelled);
    }
    await using var decisions = new ProjectDecisionService(memoryPath);
    await using var service = new TaskHandoffService(decisions, root, handoffPath);
    var state = new TaskContextSession(workspace, decisions, service);
    var preview = await state.ConfigureAsync(new TaskContextCommand { RequestId = "p", SessionId = "s", Workspace = workspace, Query = "stdio" }, default);
    Check("framework-preview-uses-sdk", preview.Items is [{ Id: "transport", Revision: 4 }] && preview.ConfigurationApplied == true);
    var requiredState = new TaskContextSession(workspace, decisions, service);
    var requiredCommand = new TaskContextCommand { RequestId = "required", SessionId = "required", Workspace = workspace,
        Handoffs = [new("linked", 2)] };
    await requiredState.ConfigureHandoffAsync(requiredCommand, default);
    Check("resume-requires-complete-handoff-policy", requiredState.Policy.RequireHandoffs);
    var requiredBefore = JsonSerializer.Serialize(requiredState.Policy);
    var largeDenied = false;
    try { await requiredState.ConfigureHandoffAsync(requiredCommand with { Handoffs = [new("large-required", 2)] }, default); }
    catch (InvalidOperationException ex) { largeDenied = ex.Message.Contains("预算"); }
    Check("oversize-required-preview-rejected-without-policy-change", largeDenied && JsonSerializer.Serialize(requiredState.Policy) == requiredBefore);
    SessionIndexStore.SaveMetadata(root, new("required", "resume", workspace, DateTimeOffset.Now, 0)
        { ContextPolicy = new TaskContextPolicyInfo([new("large-required", 2)], [], 8000) { RequireHandoffs = true } });
    var restoredRequired = new TaskContextSession(workspace, decisions, service, SessionIndexStore.ReadMetadata(root, "required")!.ContextPolicy);
    var requiredClient = new CaptureClient { UseTools = false };
    var requiredLoop = new LoopAgentRuntime(requiredClient, new ToolDispatcher(workspace: workspace)) { UserContext = restoredRequired.BuildForRunAsync };
    await using (var requiredSession = new SessionRuntime("required", "resume", workspace, requiredLoop, "fake", () => 1) { TaskContext = restoredRequired })
    {
        await requiredSession.RunTurnAsync("请接续已关联任务", _ => Task.CompletedTask, default);
        Check("restored-required-handoff-never-starts-model-without-material", requiredClient.Calls.Count == 0
            && restoredRequired.Latest is { State: "failed", Items.Count: 0 } && restoredRequired.Policy.RequireHandoffs);
    }
    var client = new CaptureClient();
    await using var journal = await JsonlAgentStore.OpenAsync(Path.Combine(root, "session.jsonl"), "s");
    var approval = new Approver();
    var dispatcher = new ToolDispatcher(approver: approval, workspace: workspace, store: journal);
    dispatcher.Register(new ShellTool(workspace));
    var loop = new LoopAgentRuntime(client, dispatcher, new FixedStoreAccessor(journal)) { UserContext = state.BuildForRunAsync, SystemPrompt = "system-only" };
    long sequence = 0;
    await using var session = new SessionRuntime("s", "task", workspace, loop, "fake", () => ++sequence, store: journal) { TaskContext = state };
    var events = new List<ServerEvent>();
    Task Emit(ServerEvent e) { events.Add(e); return Task.CompletedTask; }
    await session.RunTurnAsync("stdio original user input", Emit, default);
    Check("real-loop-injects-user-context-before-original-input", client.Calls[0].Last().Text == "stdio original user input"
        && client.Calls[0].Any(m => m.Role == ChatRole.User && m.Text?.Contains("decision:transport@4") == true)
        && !client.Calls[0].Any(m => m.Role == ChatRole.System && m.Text?.Contains("transport") == true));
    Check("normal-tool-and-approval-flow-preserved", approval.Count == 1 && client.Calls.Count == 2
        && client.Calls[1].Any(m => m.Role == ChatRole.Tool));
    Check("usage-counts-temporary-context", events.OfType<UsageReportedEvent>().Any(e => e.MessageTokens > TokenBudget.Estimate("stdio original user input")));
    var records = new List<StoreRecord>(); await foreach (var r in journal.ReadCommittedAsync()) records.Add(r);
    Check("original-user-record-and-no-persisted-bundle", records.First(r => r.Kind == StoreRecordKind.UserInput).Payload.GetString() == "stdio original user input"
        && !records.Any(r => r.Payload.GetRawText().Contains("decision:transport")));
    var used = events.OfType<TaskContextEvent>().Single(e => e.State == "used");
    var wire = JsonSerializer.Serialize<ServerEvent>(used, DesktopProtocol.Json);
    Check("ipc-material-source-budget-roundtrip", JsonSerializer.Deserialize<ServerEvent>(wire, DesktopProtocol.Json) is TaskContextEvent received
        && received.UsedChars == used.UsedChars && received.Items[0].Sources[0].Excerpt == used.Items[0].Sources[0].Excerpt);
    await session.RunTurnAsync("zz_no_match", Emit, default);
    Check("next-turn-reassembles-without-old-preview-or-bundle", !client.Calls.Last().Any(m => m.Text?.Contains("decision:transport") == true)
        && events.OfType<TaskContextEvent>().Last(e => e.State == "used").Items.Count == 0);
    await state.ConfigureAsync(new TaskContextCommand { RequestId = "exclude", SessionId = "s", Workspace = workspace,
        Query = "stdio", ExcludedKeys = ["decision:transport@4"] }, default);
    await session.RunTurnAsync("stdio excluded", Emit, default);
    Check("configured-exclusion-affects-real-next-model-request", !client.Calls.Last().Any(m => m.Text?.Contains("decision:transport@4") == true)
        && events.OfType<TaskContextEvent>().Last(e => e.State == "used").Omissions.Any(o => o.Reason == "excluded"));
    await state.ConfigureAsync(new TaskContextCommand { RequestId = "link", SessionId = "s", Workspace = workspace,
        Handoffs = [new("linked", 2)] }, default);
    await session.RunTurnAsync("zz_no_match", Emit, default);
    Check("explicit-handoff-and-current-source-review-reach-real-model", client.Calls.Last().Any(m => m.Role == ChatRole.User && m.Text?.Contains("handoff:linked@2") == true)
        && events.OfType<TaskContextEvent>().Last(e => e.State == "used").Items.Single().Review?.Contains("Warnings") == true);
    Check("one-bundle-per-run-across-tool-rounds", events.OfType<TaskContextEvent>().Count(e => e.State == "used") == 4);
    using var cancelledContext = new CancellationTokenSource();
    state.BeginTurn("cancelled-context", "stdio", e => { if (e.State == "assembling") cancelledContext.Cancel(); events.Add(e); return Task.CompletedTask; });
    var cancelledClient = new CaptureClient();
    var cancelledLoop = new LoopAgentRuntime(cancelledClient, dispatcher) { UserContext = state.BuildForRunAsync };
    var cancelledRun = false;
    try { await foreach (var _ in cancelledLoop.RunAsync(new("s", "cancelled-context", [], "stdio"), cancelledContext.Token)) { } }
    catch (OperationCanceledException) { cancelledRun = true; }
    state.EndTurn();
    Check("hook-cancellation-clears-old-context-and-stops-model", cancelledRun && cancelledClient.Calls.Count == 0 && state.Latest is { State: "cancelled", Items.Count: 0 });
    var noReuse = false;
    try { await state.BuildForRunAsync(new("s", "other-turn", [], "stdio"), default); }
    catch (InvalidOperationException) { noReuse = true; }
    Check("ended-turn-cannot-reuse-context", noReuse);
    var cancellationPolicy = state.Policy;
    Check("cancelled-run-retains-effective-policy", state.Latest?.Handoffs.SequenceEqual(cancellationPolicy.Handoffs) == true
        && state.Latest.ExcludedKeys.SequenceEqual(cancellationPolicy.ExcludedKeys) && state.Latest.MaxChars == cancellationPolicy.MaxChars);
    var staleRunRejected = false;
    state.BeginTurn("superseded-run", "stdio", e =>
    {
        if (e.State == "assembling") { state.EndTurn(); state.BeginTurn("replacement-run", "other", _ => Task.CompletedTask); }
        return Task.CompletedTask;
    });
    try { await state.BuildForRunAsync(new("s", "superseded-run", [], "stdio"), default); }
    catch (InvalidOperationException) { staleRunRejected = true; }
    Check("superseded-run-cannot-return-or-publish-old-bundle", staleRunRejected && state.Latest is null);
    state.EndTurn();
    var badWorkspace = false;
    try { await state.ConfigureAsync(new TaskContextCommand { RequestId = "f", SessionId = "s", Workspace = workspace + "-foreign" }, default); }
    catch (InvalidOperationException) { badWorkspace = true; }
    Check("framework-rejects-foreign-workspace", badWorkspace);
    state.BeginTurn("busy", "stdio", _ => Task.CompletedTask);
    var busy = false;
    try { await state.ConfigureAsync(new TaskContextCommand { RequestId = "b", SessionId = "s", Workspace = workspace }, default); }
    catch (InvalidOperationException) { busy = true; }
    state.EndTurn();
    Check("policy-cannot-change-during-run", busy);
    SessionIndexStore.SaveMetadata(root, new("policy", "task", workspace, DateTimeOffset.Now, 0) { ContextPolicy = state.Policy });
    SessionIndexStore.Rename(root, "policy", "renamed", workspace);
    var metadata = SessionIndexStore.ReadMetadata(root, "policy")!;
    var restoredState = new TaskContextSession(workspace, decisions, service, metadata.ContextPolicy);
    restoredState.BeginTurn("restored", "zz_no_match", _ => Task.CompletedTask);
    var restoredPrompt = await restoredState.BuildForRunAsync(new("policy", "restored", [], "zz_no_match"), default);
    restoredState.EndTurn();
    Check("metadata-restores-only-explicit-policy-and-reassembles", metadata.ContextPolicy?.Handoffs is [{ HandoffId: "linked", Revision: 2 }]
        && restoredPrompt?.Contains("handoff:linked@2") == true
        && !File.ReadAllText(SessionIndexStore.MetaPath(root, "policy")).Contains("session:original@17"));
    var policyBeforeCancel = JsonSerializer.Serialize(state.Policy);
    using (var cancelledPreview = new CancellationTokenSource())
    {
        cancelledPreview.Cancel(); var previewCancelled = false;
        try { await state.ConfigureAsync(new TaskContextCommand { RequestId = "cancel-preview", SessionId = "s", Workspace = workspace,
            Query = "stdio", ExcludedKeys = ["new-exclusion"], MaxChars = 400 }, cancelledPreview.Token); }
        catch (OperationCanceledException) { previewCancelled = true; }
        Check("cancelled-preview-does-not-commit-policy", previewCancelled && JsonSerializer.Serialize(state.Policy) == policyBeforeCancel);
    }
    await using (var unavailableDecisions = new ProjectDecisionService(Path.Combine(root, "unavailable.jsonl")))
    {
        var retainedPolicy = new TaskContextPolicyInfo([new("linked", 2)], ["decision:transport@4"], 4321);
        var unavailableState = new TaskContextSession(workspace, unavailableDecisions, service, retainedPolicy);
        await unavailableDecisions.DisposeAsync();
        var failedPreview = false;
        try { await unavailableState.ConfigureAsync(new TaskContextCommand { RequestId = "failed-preview", SessionId = "s", Workspace = workspace, Query = "stdio" }, default); }
        catch (ObjectDisposedException) { failedPreview = true; }
        Check("failed-preview-does-not-commit-policy", failedPreview && JsonSerializer.Serialize(unavailableState.Policy) == JsonSerializer.Serialize(retainedPolicy));
        unavailableState.BeginTurn("failed-policy", "stdio", _ => Task.CompletedTask);
        try { await unavailableState.BuildForRunAsync(new("s", "failed-policy", [], "stdio"), default); }
        catch (ObjectDisposedException) { }
        unavailableState.EndTurn();
        Check("run-failure-retains-policy-with-no-material", unavailableState.Latest is { State: "failed", Items.Count: 0, UsedChars: 0, MaxChars: 4321 }
            && unavailableState.Latest.Handoffs.SequenceEqual(retainedPolicy.Handoffs) && unavailableState.Latest.ExcludedKeys.SequenceEqual(retainedPolicy.ExcludedKeys));
    }
    var rejectClient = new CaptureClient();
    var rejecting = new LoopAgentRuntime(rejectClient, dispatcher) { UserContext = (_, _) => throw new IOException("source unavailable") };
    var rejected = new List<AgentEvent>();
    await foreach (var e in rejecting.RunAsync(new("s", "failure", [], "input"))) rejected.Add(e);
    Check("hook-failure-stops-model-with-explicit-outcome", rejectClient.Calls.Count == 0 && rejected.OfType<AgentEvent.RunFinished>().Single().Outcome == AgentRunOutcome.Failed);
    var compactor = new RecordingCompactor(); var summaryText = "";
    var compressionClient = new CaptureClient { UseTools = false };
    var compressionLoop = new LoopAgentRuntime(compressionClient, dispatcher, limits: new ContextLimits(12000, 1000),
        compactor: compactor, summarize: (text, _) => { summaryText = text; return ValueTask.FromResult("summary"); })
        { UserContext = (_, _) => ValueTask.FromResult<string?>("EPHEMERAL_SOURCE_7 " + new string('x', 4000)) };
    var history = Enumerable.Range(0, 12).Select(i => new AgentMessage(i % 2 == 0 ? AgentRole.User : AgentRole.Assistant, new string('z', 10000))).ToArray();
    await foreach (var _ in compressionLoop.RunAsync(new("s", "compress", history, "exact current"))) { }
    Check("compaction-reserves-context-but-never-summarizes-it", compactor.Last is { EstimateErrorTokens: > 512 }
        && !summaryText.Contains("EPHEMERAL_SOURCE_7") && !summaryText.Contains("exact current")
        && compressionClient.Calls.Last().Count(m => m.Text?.Contains("EPHEMERAL_SOURCE_7") == true) == 1
        && compressionClient.Calls.Last().Last().Text == "exact current");

    AppBuilder.Configure<DougongDesktop.App.App>().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).UseSkia()
        .UseArc(arc => arc.UseArcControls().UseArcSpecialAi().UseArcBlocksApp().UseArcBlocksAi().UseArcDock().UseArcMarkdown().UseArcHighlighting().UseArcCodeEditor()).SetupWithoutStarting();
    var connectorView = new PluginsView();
    connectorView.SetMcpServers(genericConnectors);
    McpServerConfig? addedConnector = null;
    connectorView.McpServerSaveRequested += config => addedConnector = config;
    var connectorFields = connectorView.GetLogicalDescendants().OfType<Input>().ToArray();
    connectorFields.Single(i => i.Label == "服务名称").Text = "new generic service";
    connectorFields.Single(i => i.Label == "命令或 URL").Text = "npx generic-service";
    connectorView.GetLogicalDescendants().OfType<ArcButton>().Single(b => b.Content?.ToString() == "添加连接器")
        .RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    Check("generic-mcp-form-still-saves-without-specialized-panel", addedConnector is { Name: "new generic service", Transport: "stdio", Enabled: true }
        && typeof(PluginsView).Assembly.GetType("DougongDesktop.App.Shell.PowerContextConnectorPanel") is null);
    var panel = new TaskContextPanel(); panel.SetSession("s", workspace); panel.SetRunning(true, used.TurnId!); panel.Apply(used); panel.SetRunning(false, used.TurnId!);
    TaskContextCommand? command = null; panel.Requested += c => command = c;
    var window = new Window { Width = 500, Height = 1000, Content = new ScrollViewer { Content = panel } }; window.Show();
    var texts = panel.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
    Check("ui-shows-precise-source-revision-budget", texts.Any(t => t.Contains("transport@4")) && texts.Any(t => t.Contains("session:original@17")) && texts.Any(t => t.Contains($"{used.UsedChars}/{used.MaxChars}")));
    panel.GetLogicalDescendants().OfType<ArcButton>().Single(b => b.Content?.ToString() == "下轮排除此项").RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    Check("ui-exclusion-produces-real-ipc-command", command?.ExcludedKeys.Contains("decision:transport@4") == true);
    panel.Apply(state.ConfigureAsync(command!, default).GetAwaiter().GetResult());
    panel.LinkHandoff(new("linked", 2));
    Check("ui-explicit-handoff-association-preserves-exclusions", command?.Handoffs is [{ HandoffId: "linked", Revision: 2 }]
        && command.ExcludedKeys.Contains("decision:transport@4"));
    // Hold a real configure response in transport, then run the real SessionRuntime/Loop and deliver its events.
    var delayedPreview = state.ConfigureAsync(command!, default).GetAwaiter().GetResult();
    var interleavingEvents = new List<ServerEvent>();
    Task.Run(() => session.RunTurnAsync("zz_no_match", e => { interleavingEvents.Add(e); return Task.CompletedTask; }, default)).GetAwaiter().GetResult();
    var currentTurnId = interleavingEvents.OfType<TurnStartedEvent>().Single().TurnId;
    panel.SetRunning(true, currentTurnId);
    panel.Apply(delayedPreview);
    bool HasText(string value) => panel.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(value) == true);
    Check("late-preview-rejected-before-assembling-event", HasText("正在准备本轮资料") && !HasText("stdio task"));
    foreach (var contextEvent in interleavingEvents.OfType<TaskContextEvent>()) panel.Apply(contextEvent);
    var currentUsed = interleavingEvents.OfType<TaskContextEvent>().Single(e => e.State == "used");
    panel.Apply(delayedPreview);
    Check("late-preview-cannot-overwrite-used-turn", HasText(currentTurnId) && HasText("handoff · linked@2"));
    panel.Apply(used with { TurnId = "old-turn", Sequence = currentUsed.Sequence + 1 });
    Check("old-turn-event-rejected", HasText(currentTurnId) && !HasText("old-turn"));
    panel.SetRunning(false, currentTurnId);
    panel.SetSession("s", workspace); panel.Apply(delayedPreview); panel.Apply(currentUsed);
    Check("same-session-reset-rejects-unassociated-old-events", !HasText("transport@4") && !HasText("stdio task"));
    panel.SetSession("other", workspace + "-foreign"); panel.Apply(used);
    Check("ui-switch-rejects-late-old-bundle", !panel.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("transport@4") == true));
    panel.SetSession("s", workspace); panel.SetRunning(true, used.TurnId!); panel.Apply(used); panel.SetRunning(false, used.TurnId!);
    panel.SetRunning(true, "ui-failed");
    panel.Apply(new TaskContextEvent { Sequence = currentUsed.Sequence + 10, SessionId = "s", Workspace = workspace,
        TurnId = "ui-failed", State = "failed", Error = "来源不可用", Handoffs = [new("linked", 2)], ExcludedKeys = ["decision:transport@4"], MaxChars = 4321 });
    panel.SetRunning(false, "ui-failed");
    Check("ui-failure-keeps-effective-policy-and-marks-no-context", panel.GetLogicalDescendants().OfType<Input>().Single(x => x.Label?.StartsWith("显式关联") == true).Text == "linked@2"
        && HasText("本轮无上下文") && HasText("配置保留"));
    panel.SetRunning(true, used.TurnId!); panel.Apply(used); panel.SetRunning(false, used.TurnId!);
    window.Measure(new Size(500, 1000)); window.Arrange(new Rect(0, 0, 500, 1000)); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(500, 1000), new Vector(96, 96));
    var previewDir = Path.GetTempPath();
    bitmap.Render(window); bitmap.Save(Path.Combine(previewDir, "dougong-task-context-preview.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    ArcTokens.Bind(window, Window.BackgroundProperty, TKCode.Arc.DesignTokens.ArcDesignTokenKind.Background);
    var accents = Enum.GetValues<ArcAccentPreset>().Take(2).ToArray();
    for (var i = 0; i < accents.Length; i++)
    {
        ArcTheme.Apply(t => t.Appearance(i == 0 ? ArcAppearance.Light : ArcAppearance.Dark).Accent(accents[i]));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        bitmap.Render(window);
        bitmap.Save(Path.Combine(previewDir, $"dougong-task-context-theme-{i}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
    window.Close();
}
finally { Directory.Delete(root, true); }
Console.WriteLine(failed == 0 ? "TASK-CONTEXT: ALL PASS" : $"TASK-CONTEXT: {failed} FAILURE(S)");
return failed == 0 ? 0 : 1;

sealed class Approver : IToolApprover
{
    public int Count;
    public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken cancellationToken = default)
    { Count++; return ValueTask.FromResult(ToolApprovalDecision.Allow()); }
}
sealed class CaptureClient : IChatClient
{
    public List<List<ChatMessage>> Calls { get; } = [];
    public bool UseTools { get; init; } = true;
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Calls.Add(messages.ToList()); await Task.CompletedTask;
        if (UseTools && Calls.Count == 1)
            yield return new(ChatRole.Assistant, [new FunctionCallContent("safe-check", "shell", new Dictionary<string, object?> { ["command"] = "printf context-check" })]);
        else yield return new(ChatRole.Assistant, "ok");
    }
    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
sealed class RecordingCompactor : IContextCompactor
{
    public CompactionInput? Last;
    public CompactionPlan? Plan(CompactionInput input, bool force = false) { Last = input; return new SlidingWindowCompactor(preservedHead: 1, preservedTail: 1).Plan(input, force); }
}
