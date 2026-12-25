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
using ArcInput = TKCode.Arc.Input;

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

var root = Path.Combine(Path.GetTempPath(), "dg-project-memory-ui-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var workspace = Path.Combine(root, "workspace");
var path = Path.Combine(root, "decisions.jsonl");
var service = new ProjectDecisionService(path);
try
{
    var panel = new ProjectDecisionsPanel();
    panel.SetWorkspace(workspace);
    ProjectMemoryCommand? lastCommand = null;
    ProjectMemoriesEvent? lastResult = null;
    panel.Requested += command =>
    {
        // Use the production IPC serializer, including discriminators and new DTOs.
        var wire = JsonSerializer.Serialize<ClientCommand>(command, DesktopProtocol.Json);
        var request = (ProjectMemoryCommand)JsonSerializer.Deserialize<ClientCommand>(wire, DesktopProtocol.Json)!;
        lastCommand = request;
        var result = service.ExecuteAsync(request).GetAwaiter().GetResult();
        lastResult = (ProjectMemoriesEvent)JsonSerializer.Deserialize<ServerEvent>(
            JsonSerializer.Serialize<ServerEvent>(result, DesktopProtocol.Json), DesktopProtocol.Json)!;
        panel.Apply(lastResult);
    };
    void Click(string label) => panel.GetLogicalDescendants().OfType<ArcButton>()
        .First(b => b.Content?.ToString() == label).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    TextBox Field(string label) => panel.GetLogicalDescendants().OfType<TextBox>()
        .Single(f => f is ArcInput input && input.Label == label || f is Textarea textarea && textarea.Label == label);
    Click("新增决策");
    Click("保存并启用");
    Check("form-requires-source-evidence", lastCommand is null && !string.IsNullOrEmpty(((Textarea)Field("来源原文摘录")).ErrorMessage));
    Field("决策标题").Text = "桌面端通信";
    Field("决策内容").Text = "采用 stdio";
    Field("原因与适用范围").Text = "桌面端进程内外边界";
    Field("来源位置").Text = "session:desktop@42";
    Field("来源原文摘录").Text = "用户确认桌面端采用 stdio。";
    Click("保存并启用");
    Check("ui-save-roundtrips-into-sdk", lastResult is { Error: null, Items.Count: 1 }
        && lastResult.Items[0].State == "enabled" && lastResult.Items[0].Revision == 1);
    var id = lastResult!.Items.Single().DecisionId;
    Click("修订与来源");
    Check("ui-shows-exact-source-and-history", lastResult.History?.Count == 1
        && panel.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("原文摘录\n用户确认") == true));
    Field("决策内容").Text = "改用 HTTP";
    Field("来源位置").Text = "document:design.md:23";
    Field("来源原文摘录").Text = "远程部署使用 HTTP。";
    Click("保存并启用");
    Check("ui-revision-uses-latest-version", lastCommand!.ExpectedRevision == 1
        && lastResult.Items.Single().Revision == 2);
    Click("修订与来源");
    Check("revision-preserves-original-evidence", lastResult.History is { Count: 2 } history
        && history.Last().Content.SourceReference == "session:desktop@42"
        && history.First().Content.SourceReference == "document:design.md:23");

    if (args.Contains("--render"))
    {
        var window = new Window
        {
            Width = 840, Height = 1000,
            Content = new ScrollViewer { Content = panel }, Padding = new Thickness(24),
        };
        window.Show();
        window.Measure(new Size(840, 1000)); window.Arrange(new Rect(0, 0, 840, 1000));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(840, 1000), new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(Path.Combine(Path.GetTempPath(), "dougong-project-memory-preview.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        window.Close();
    }
    Click("停用决策");
    Check("ui-revokes-with-version-precondition", lastResult.Items.Single().State == "revoked"
        && lastCommand!.ExpectedRevision == 2);
    panel.SetWorkspace(workspace + "-other");
    Click("刷新");
    Check("workspace-switch-clears-history-and-list", lastResult.Items.Count == 0
        && !panel.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("原文摘录\n用户确认") == true));

    SynchronizationContext.SetSynchronizationContext(null);
    var commandId = 0;
    ProjectMemoryCommand Cmd(string op, int revision = 0) => new()
    {
        RequestId = (++commandId).ToString(), Workspace = workspace, Operation = op,
        DecisionId = "approved-decision", ExpectedRevision = revision,
        Draft = new ProjectDecisionDraft("部署方案", "项目采用 stdio", "本地工具", "session:verified@3", "采用 stdio"),
    };
    await service.ExecuteAsync(Cmd("save"));
    var stale = await service.ExecuteAsync(Cmd("save", args.Contains("--break=revision") ? 1 : 0) with
    {
        Draft = new ProjectDecisionDraft("错误覆盖", "不应覆盖", "过期版本", "session:old@1", "过期来源"),
    });
    Check("stale-ipc-update-does-not-overwrite", stale.Error is not null
        && stale.Items.Single(m => m.DecisionId == "approved-decision").Content.Decision == "项目采用 stdio");
    var dispatcher = new ToolDispatcher(approver: new Allow(), workspace: workspace);
    await service.RegisterToolsAsync(dispatcher, workspace, CancellationToken.None);
    var proposed = await dispatcher.DispatchAsync(new ToolInvocation("proposal", "project_memory_propose",
        JsonSerializer.SerializeToElement(new
        {
            decision_id = "candidate", title = "工具提议", decision = "采用候选方案",
            rationale = "待审核", source_reference = "session:proposal@5", source_excerpt = "建议采用此方案",
        })));
    var items = await service.ExecuteAsync(Cmd("list"));
    Check("model-proposals-await-desktop-review", proposed.Outcome == ToolCallOutcome.Succeeded
        && items.Items.Single(m => m.DecisionId == "candidate").State == "candidate");
    var approved = await service.ExecuteAsync(Cmd("approve", 1) with { DecisionId = "candidate" });
    Check("review-enables-exact-candidate", approved.Error is null
        && approved.Items.Single(m => m.DecisionId == "candidate") is { State: "enabled", Revision: 2 });
    var searched = await dispatcher.DispatchAsync(new ToolInvocation("recall", "project_memory_search",
        JsonSerializer.SerializeToElement(new { query = "候选方案" })));
    Check("approved-memory-reaches-agent-search", searched.Result!.Content.GetProperty("Items").EnumerateArray().Any(item =>
        item.GetProperty("DecisionId").GetString() == "candidate" && item.GetProperty("Revision").GetInt32() == 2));
    var foreign = await service.ExecuteAsync(Cmd("history") with { Workspace = workspace + "-other", DecisionId = "candidate" });
    Check("ipc-history-is-project-confined", foreign.History?.Count == 0);
    await service.DisposeAsync();
    await using var reopened = new ProjectDecisionService(path);
    var recovered = await reopened.ExecuteAsync(Cmd("history") with { DecisionId = "candidate" });
    Check("desktop-restart-preserves-review-and-sources", recovered.History?.Count == 2
        && recovered.History[0].State == "enabled" && recovered.History[1].Content.SourceReference == "session:proposal@5");
}
finally
{
    service.DisposeAsync().AsTask().GetAwaiter().GetResult();
    Directory.Delete(root, recursive: true);
}
Console.WriteLine(failed == 0 ? "PROJECT-MEMORY-DESKTOP: ALL PASS" : $"PROJECT-MEMORY-DESKTOP: {failed} FAILURE(S)");
return failed == 0 ? 0 : 1;

sealed class Allow : IToolApprover
{
    public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(ToolApprovalDecision.Allow());
}
