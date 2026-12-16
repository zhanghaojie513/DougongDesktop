using AwA.Arc;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using DougongDesktop.AwAFrontend;
using DougongDesktop.Presentation;

var platform = new HeadlessPlatform();
var options = new WindowOptions { Size = new Size(1320, 900) };
var window = (HeadlessWindow)platform.CreateWindow(options);
using var host = new UIHost(window, new SoftwareRenderBackend(), new TestTextEngine(),
    platform.Dispatcher, platform.HeadlessSettings, options);
var retries = 0;
using var sandbox = new PackageSandbox();
var app = new AwAApplication { Preferences = new DesktopPreferences(sandbox.Settings), Reconnect = () => retries++ };
app.Initialize();
app.ConfigureHost(host, platform.AppearancePreference);
var errors = new List<string>();
host.Root.UnhandledError += error => errors.Add(error.ToString());
var model = app.Probe;
host.Mount(new ArcProbePage { ViewModel = model });
window.Show();
Frame();

foreach (var id in new[] { "arc-probe", "probe-input", "probe-switch", "probe-markdown", "probe-table",
    "probe-agent-status", "probe-tool-call", "probe-agent-plan", "probe-context-window" })
{
    var rect = Find(element => element.Id == id).GetBoundingClientRect();
    Check(rect.Width > 0 && rect.Height > 0, $"{id} has no layout");
}
Check(HasText("dougong.tools"), "Arc table did not render its typed rows");
var markdown = Elements(Find(element => element.Id == "probe-markdown"))
    .SelectMany(Owners).OfType<Markdown>().First();
Check(markdown.IsDocumentReady && markdown.GetOutline().Count == 1, "Initial Markdown was not rendered");

model.Enabled = false;
model.Input = "model update";
Frame();
var input = Find(element => element.Id == "probe-input");
var toggle = Find(element => element.Id == "probe-switch");
Check(toggle.GetAttribute("aria-checked") == "false", $"Switch did not observe the model: {toggle.GetAttribute("aria-checked")} {toggle.GetAttribute("data-state")} {toggle} {string.Join(";", errors)}");
Click(toggle);
Check(model.Enabled, "Switch click did not update the model");

Click(input);
window.TypeKey(PhysicalKey.KeyA, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
window.TypeText("headless typing");
Frame();
Check(model.Input == "headless typing", $"Input did not update the model: '{model.Input}'");

Click(Find(element => element.HasClass("probe-start")));
Check(model.IsStreaming && model.Markdown.StartsWith("# 流式验证"), "Start did not begin streaming");
Check(markdown.Find("流式验证") > 0, "Markdown did not observe the first chunk");
Click(Find(element => element.HasClass("probe-complete")));
Check(!model.IsStreaming && markdown.Find("列表二") > 0, "Complete did not flush and render the remaining chunks");

Click(Find(element => element.HasClass("probe-dark")));
Check(ProbeBackground() == Color.Parse("#151517"), $"Dark CSS token did not resolve: {ProbeBackground()} {Theme()} {model.Appearance}");
Check(model.Appearance == ProbeAppearance.Dark && Theme() == "dark", $"Dark theme button failed: {model.Appearance} {Theme()} {Find(e => e.HasClass("probe-dark")).GetBoundingClientRect()}");
Click(Find(element => element.HasClass("probe-light")));
Check(ProbeBackground() == Color.Parse("#ffffff"), "Light CSS token did not resolve");
Check(model.Appearance == ProbeAppearance.Light && Theme() == "light", "Light theme button failed");
platform.AppearancePreference.PrefersDark = true;
Check(Theme() == "light", "Explicit light theme was overridden by the OS");
Click(Find(element => element.HasClass("probe-system")));
Check(Theme() == "dark", "System theme did not read the OS preference");
platform.AppearancePreference.PrefersDark = false;
Frame();
Check(Theme() == "light", "System theme did not follow the OS preference change");

host.Root.Unmount();
model.Input = "after unmount";
Frame();
Check(errors.Count == 0, string.Join(Environment.NewLine, errors));
var context = new TaskContextViewModel();
context.SetSession("headless-session", "/workspace");
TaskContextCommand? command = null;
context.Requested += sent => command = sent;
host.Mount(new TaskContextPage { ViewModel = context });
Frame();
Click(Find(element => element.Id == "context-query"));
window.TypeText("定位当前任务资料");
Frame();
context.Handoff = "review@2";
Frame();
Click(Find(element => element.HasClass("context-preview")));
Check(command is { Query: "定位当前任务资料", Handoffs: [{ HandoffId: "review", Revision: 2 }] },
    "Task context form did not emit the expected IPC command");
var preview = new TaskContextEvent
{
    Sequence = 1,
    RequestId = command!.RequestId,
    SessionId = command.SessionId,
    Workspace = command.Workspace,
    Handoffs = command.Handoffs,
    Items = [new("decision:transport@4", "decision", "transport", 4, "传输选择",
        "采用现有 IPC", [new("session:original@17", "验证摘录")], "已复核", false)],
    UsedChars = 41,
    MaxChars = 8000,
};
context.Apply(preview);
Frame();
Check(HasText("传输选择") && HasText("session:original@17") && HasText("41/8000"),
    "Evidence, provenance or budget did not render");
Click(Find(element => element.HasClass("context-exclude")));
Check(command is { ExcludedKeys: ["decision:transport@4"], Handoffs: [{ HandoffId: "review", Revision: 2 }] },
    "Excluding evidence did not preserve the association and exact revision");
context.SetRunning(true, "turn-2");
context.Apply(preview with { RequestId = command!.RequestId });
Frame();
Check(!HasText("传输选择") && HasText("正在准备本轮资料"), "Late preview overwrote the active turn");
context.Apply(preview with { TurnId = "turn-2", Sequence = 2, State = "used" });
Frame();
Check(HasText("传输选择") && HasText("turn-2"), "Current-turn evidence did not render");
Check(errors.Count == 0, string.Join(Environment.NewLine, errors));
host.Root.Unmount();
var workspace = new ConversationWorkspace("/workspace");
var commands = new List<ClientCommand>();
workspace.Requested += commands.Add;
host.Mount(app.CreateWorkspaceView(workspace));
Frame();
workspace.ConfigureConnection(true, "已连接");
workspace.Apply(new SessionListedEvent
{
    Sequence = 10, RequestId = commands.OfType<ListSessionsCommand>().Last().RequestId,
    Sessions = [new("first", "第一会话", "/workspace", DateTimeOffset.Now, 0, false),
                new("second", "第二会话", "/second", DateTimeOffset.Now, 0, false)],
});
Frame();
SelectSession("第一会话");
var firstOpen = commands.OfType<OpenSessionCommand>().Last();
workspace.Apply(OpenReply(firstOpen, "第一会话", "/workspace", 11));
Frame();
Check(workspace.Current?.Id == "first", "Clicking a session did not open the correct snapshot");
var listing = commands.OfType<ListDirectoryCommand>().Last();
workspace.Apply(new DirectoryListedEvent
{
    Sequence = 12, RequestId = listing.RequestId, Path = "", Entries = [new("README.md", false, 30)],
});
Frame();
Click(Find(e => e.HasClass("dock-file-entry")));
var read = commands.OfType<ReadFileCommand>().Last();
workspace.Apply(new FileReadEvent
{
    Sequence = 13, RequestId = read.RequestId, Path = read.Path, TextContent = "# 测试文档",
});
Frame();
Check(HasText("README.md") && Find(e => e.HasClass("dock-edit-file")).IsAttached, "Markdown preview did not open");
Click(Find(e => e.HasClass("dock-close-file")));
workspace.Apply(new FileReadEvent { Sequence = 14, RequestId = read.RequestId, Path = read.Path, TextContent = "旧响应" });
Check(workspace.File is null, "A closed preview accepted a late response");

var composer = Elements(host.Root.RootElement).SelectMany(Owners).OfType<ChatComposer>().First();
composer.SetText("检查计划和工作区");
Frame();
var composerRoot = Find(e => e.GetAttribute("data-slot") == "arc-chat-composer");
Click(Elements(composerRoot).First(e => e.Tag == "button" && e.GetAttribute("aria-label") == "发送"));
var start = commands.OfType<StartTurnCommand>().Single();
Check(start.Input == "检查计划和工作区" && start.SessionId == "first", "Composer did not send the correct turn command");
var now = DateTimeOffset.Now;
workspace.Apply(new TurnStartedEvent { Sequence = 15, SessionId = "first", TurnId = "turn-1" });
workspace.Apply(new ItemAddedEvent
{
    Sequence = 16, SessionId = "first", TurnId = "turn-1",
    Item = new AssistantMessageItem { Id = "answer", At = now, Text = "第一段", IsStreaming = true },
});
workspace.Apply(new ItemUpdatedEvent
{
    Sequence = 17, SessionId = "first",
    Item = new AssistantMessageItem { Id = "answer", At = now, Text = "第一段。第二段。", IsStreaming = false },
});
workspace.Apply(new ItemAddedEvent
{
    Sequence = 18, SessionId = "first", TurnId = "turn-1",
    Item = new PlanItem { Id = "plan", At = now, Steps = [new("检查方案", "in_progress", "high")] },
});
Frame();
var answerMarkdown = Elements(host.Root.RootElement).SelectMany(Owners).OfType<Markdown>()
    .First(m => m.Text == "第一段。第二段。");
Check(answerMarkdown.IsDocumentReady, "Assistant Markdown did not render the latest streaming payload");
Click(Find(e => e.HasClass("conversation-stop")));
Check(commands.OfType<CancelTurnCommand>().Single().SessionId == "first", "Stop targeted the wrong session");
workspace.Apply(new TurnCompletedEvent { Sequence = 19, SessionId = "first", TurnId = "turn-1", Status = TurnStatus.Cancelled });
Frame();
Tab("plan");
Check(HasText("检查方案"), "The native Dock plan pane did not show the active plan");
workspace.Apply(new WorkspaceChangedEvent
{
    Sequence = 20, SessionId = "first", Diff = "改动摘要", HasChanges = true,
    Files = [new("changes.txt", WorkspaceFileChangeKind.Modified, 1, 2, UnifiedDiff: "+hello")],
});
Frame();
Tab("changes");
Click(Find(e => e.HasClass("dock-diff-file")));
Check(HasText("+hello"), "The native Dock changes pane did not open the file diff");
Tab("plan");
SelectSession("第二会话");
var secondOpen = commands.OfType<OpenSessionCommand>().Last();
workspace.Apply(OpenReply(secondOpen, "第二会话", "/second", 21));
Frame();
Check(!HasText("检查方案") && workspace.Current?.Id == "second", "The second session inherited the first plan");
Tab("context");
SelectSession("第一会话");
var reopen = commands.OfType<OpenSessionCommand>().Last();
workspace.Apply(OpenReply(reopen, "第一会话", "/workspace", 22) with
{
    Snapshot = new("first", "第一会话", "/workspace", 22,
        [new("turn-1", now, TurnStatus.Cancelled, [new PlanItem
        {
            Id = "plan", At = now, Steps = [new("检查方案", "in_progress", "high")],
        }])], false, "Test"),
});
Frame();
Check(Find(e => e.Id == "dock-plan").IsAttached && HasText("检查方案"), "Dock selection was lost on returning to the first session");
Tab("terminal");
Check(Find(e => e.Id == "dock-terminal").IsAttached && HasText("启动终端"), "Terminal tab did not mount");
Click(Find(e => e.HasClass("workspace-toggle-dock")));
Check(HasText("显示右栏"), "Dock did not collapse");
Click(Find(e => e.HasClass("workspace-toggle-dock")));
Check(HasText("隐藏右栏") && HasText("启动终端"), "Dock did not restore the terminal tab");
Tab("browser");
Click(Find(e => e.Id == "dock-browser-address"));
window.TypeText("file:///private");
Frame();
Click(Find(e => e.HasClass("dock-browser-go")));
Check(HasText("请输入完整的 HTTP 或 HTTPS 地址"), "Browser accepted a URL outside its supported schemes");
Check(errors.Count == 0, string.Join(Environment.NewLine, errors));
void Press(string css) => Click(Find(e => e.HasClass(css)));
void Fill(string id, string value)
{
    Click(Find(e => e.Id == id));
    window.TypeKey(PhysicalKey.KeyA, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
    window.TypeText(value);
    Frame();
}
void Reply(ServerEvent message) { workspace.Apply(message); Frame(); }
Press("open-settings");
var getProvider = commands.OfType<GetProviderConfigCommand>().Last();
var config = new ProviderConfigSnapshot("https://example.test", "test-model", "openai", true, true,
    "local", 8, null, null, 128000, 8192, 1, 4, "test", [new("test", "https://example.test",
        "openai", "test-model", true, "local", null, "测试服务")]);
Reply(new ProviderConfigEvent { Sequence = 23, RequestId = getProvider.RequestId, Config = config });
Check(HasText("测试服务"), "Saved providers missing");
Fill("provider-model", "model-next");
Press("provider-save");
var save = commands.OfType<UpdateProviderConfigCommand>().Single();
Check(save.Model == "model-next" && save.ProviderId == "test" && save.ApiKey is null && !save.ClearApiKey,
    "Editing a provider changed the stored key or lost the model");
Reply(new ProviderConfigEvent { Sequence = 24, RequestId = save.RequestId, Config = config, Error = "地址不可用" });
Check(HasText("地址不可用"), "Provider error missing");
Press("provider-save");
var retrySave = commands.OfType<UpdateProviderConfigCommand>().Last();
Check(retrySave.Model == "model-next", "Failed save lost edits");
Reply(new ProviderConfigEvent { Sequence = 25, RequestId = retrySave.RequestId, Saved = true, Config = config });
Check(HasText("已保存"), "Provider update was not acknowledged");
Press("admin-Appearance");
Press("theme-Dark");
Check(Theme() == "dark", "Management theme did not apply");
Click(Find(e => e.Id == "reduce-motion"));
Check(new DesktopPreferences(sandbox.Settings).Reduced && ArcThemeManager.Peek().MotionLevel == ArcMotionLevel.Reduced,
    "Motion setting was not applied or persisted");
Press("admin-Permissions");
Reply(new PermissionPresetListedEvent { Sequence = 26, RequestId = commands.Last().RequestId,
    State = new("default", "默认", [new("readonly", "只读", null, true)]) });
Press("admin-confirm");
Check(commands.Last() is ListPermissionPresetsCommand, "Permission change skipped confirmation");
Press("admin-confirm");
Check(commands.Last() is SwitchPermissionPresetCommand { Key: "readonly" }, "Wrong permission target");
var permissionId = commands.Last().RequestId;
Press("admin-Presets");
Reply(new AgentPresetsListedEvent { Sequence = 27, RequestId = commands.Last().RequestId, Presets = [] });
Fill("preset-name", "Reviewer");
Fill("preset-prompt", "Review changes");
Press("save-preset");
Check(commands.Last() is SaveAgentPresetCommand { Preset: { Name: "Reviewer", SystemPrompt: "Review changes" } }, "Preset form failed");
Press("admin-Memories");
Reply(new MemoriesListedEvent { Sequence = 28, RequestId = commands.Last().RequestId, Items = [] });
Fill("memory-key", "style");
Fill("memory-value", "concise");
Press("save-memory");
Check(commands.Last() is SaveMemoryCommand { Scope: "user", Key: "style", Value: "concise" }, "Memory form failed");
Press("admin-back");
Check(workspace.Current?.Id == "first" && Find(e => e.Id == "dock-browser-address").IsAttached, "Settings lost workspace");
Press("open-plugins");
Reply(new PermissionPresetListedEvent { Sequence = 26, RequestId = permissionId, State = new("test", "旧权限", []) });
Check(!HasText("旧权限"), "Late settings reply replaced plugins");
var listBundles = commands.OfType<ListDshBundlesCommand>().Last();
var environment = new DshEnvironmentStatus(true, "v22", true, "9", true, "/profile", "running", ClientHostUrl: "http://127.0.0.1:45678");
var bundle = new DshBundleInfo("sample", "1.0", "测试组合包", null, null, null, true, true, "running", null, 1, 2, 0, [],
    HasClientBundle: true, HasBundleConfig: true, ClientSlots: [
        new("conversation.view", "gallery", "会话画廊"), new("sidebar.panellist", "gallery", "重复入口"),
        new("sidebar.right.pane.tab", "tools", "工具面板")]);
Reply(new DshBundlesListedEvent { Sequence = 27, RequestId = listBundles.RequestId, Environment = environment, Bundles = [bundle] });
Check(HasText("测试组合包"), "DSH list did not render");
bool HasSlot(string slot, string? session = null) => Elements(host.Root.RootElement).SelectMany(Owners).OfType<DshSlotView>()
    .Any(view => view.CurrentUrl?.Contains($"bundle=sample&slot={slot}&theme=dark") == true &&
        (session is null || view.CurrentUrl.Contains("sessionId=" + session)));
Press("client-config");
Check(HasSlot("plugins.bundle.config"), "Missing plugin configuration");
Press("admin-back");
Check(!HasText("重复入口"), "Duplicated DSH conversation launcher");
Press("client-tab");
Check(HasSlot("conversation.view", "first"), "Missing DSH conversation panel");
Press("conversation-home");
Tab("dsh:sidebar.right.pane.tab:sample:tools");
Check(HasSlot("sidebar.right.pane.tab", "first"), "Missing DSH Dock panel");
Press("open-plugins");
Reply(new DshBundlesListedEvent { Sequence = 28, RequestId = commands.Last().RequestId, Environment = environment, Bundles = [bundle] });
Press("bundle-versions");
Reply(new DshBundleVersionsEvent { Sequence = 29, RequestId = commands.Last().RequestId, PackageName = "sample",
    NewerVersions = [new("2.0.0", null, false, null, true, [])] });
Check(HasText("更新到 2.0.0"), "No eligible upgrade shown");
Press("bundle-toggle");
var disable = commands.OfType<ToggleDshBundleCommand>().Single();
Check(disable.Name == "sample" && !disable.Enabled, "Wrong bundle toggle");
Reply(new DshBundleChangedEvent { Sequence = 28, RequestId = disable.RequestId, Stage = "toggle",
    Target = "sample", Application = "applied", Changed = true });
Check(commands.Last() is ListDshBundlesCommand, "No refresh after toggle");
Reply(new DshBundlesListedEvent { Sequence = 29, RequestId = commands.Last().RequestId, Environment = environment, Bundles = [] });
Check(!HasText("会话画廊") && !HasSlot("sidebar.right.pane.tab"), "Disabled DSH panel still mounted");
Press("add-bundle");
Reply(new DshMarketIndexesListedEvent { Sequence = 30, RequestId = commands.Last().RequestId, Indexes = [] });
Fill("bundle-spec", "test-package");
Press("inspect-bundle");
Check(commands.Last() is InspectDshBundleCommand { Spec: "test-package" }, "Expected inspection before install");
Reply(new DshBundleInspectedEvent { Sequence = 31, RequestId = commands.Last().RequestId,
    Inspection = new("test-package", "npm", "test-package", "2.0.0", null, true, null, true, null, null, null) });
Press("install-bundle");
Check(commands.Last() is InstallDshBundleCommand { ExpectedName: "test-package", ExpectedVersion: "2.0.0" },
    "Install lost the inspected identity");
Reply(new CommandFailedEvent { Sequence = 32, RequestId = commands.Last().RequestId, Reason = CommandFailureReason.Failed, Message = "安装失败" });
Check(HasText("安装失败"), "Plugin install failure missing");
Press("admin-Mcp");
Reply(new McpServersListedEvent { Sequence = 33, RequestId = commands.Last().RequestId, Servers = [new("m", "测试连接器", "stdio", "example")] });
Press("mcp-toggle");
Check(commands.Last() is SaveMcpServerCommand { Server: { Id: "m", Enabled: false } }, "Connector toggle failed");
Press("admin-BuiltIns");
Reply(new BuiltInPluginsConfigEvent { Sequence = 34, RequestId = commands.Last().RequestId, Config = new(new(), new(), new(), new()) });
Check(HasText("子智能体") && HasText("终端执行器"), "Built-in plugin settings missing");
Fill("depth", "0");
Press("builtin-save");
Check(commands.Last() is UpdateBuiltInPluginsConfigCommand { Subagent.MaxDepth: 0, WebSearch.SearchApiKey: null },
    "Built-in update lost zero depth or replaced a stored key");
Press("admin-Packages");
void AwaitText(string text)
{
    var timer = System.Diagnostics.Stopwatch.StartNew();
    while (!HasText(text) && timer.Elapsed < TimeSpan.FromSeconds(5))
    {
        Thread.Sleep(10);
        Frame();
    }
    Check(HasText(text), $"Missing {text} · " + string.Join(", ", Elements(host.Root.RootElement)
        .Where(e => e.TextContent?.Length > 0).Select(e => e.TextContent).TakeLast(20)));
}
AwaitText("已安装原生包 · 0");
Fill("native-query", "Workspace.Sample");
Press("native-search");
AwaitText("找到 1 个原生包");
Press("admin-confirm");
Check(!Directory.Exists(sandbox.Plugins), "Install ran before confirmation");
Press("admin-confirm");
AwaitText("已安装原生包 · 1");
Check(Directory.EnumerateFiles(sandbox.Plugins, "SKILL.md", SearchOption.AllDirectories).Any(), "Local package was not installed");
Check(app.Extensions.Loaded.Count == 1 && HasText("目标查看器"), "Installed UI extension did not activate");
Press("extensions-reload");
Check(app.Extensions.Loaded.Count == 1, "Reload duplicated the UI extension");
using (var upgrade = sandbox.UpgradeWithoutUi())
using (var installer = new DougongDesktop.Ui.Core.NuGetPluginInstaller())
{
    var failed = installer.InstallFromStream(upgrade, sandbox.Plugins, loader: app.Extensions);
    Check(!failed.Succeeded && app.Extensions.Loaded.Count == 1 &&
        DougongDesktop.Ui.Core.NuGetPluginInstaller.ListInstalled(sandbox.Plugins).Single().Version == "1.0.0",
        "Failed upgrade did not restore the UI extension");
}
Frame();
Press("admin-back");
Check(HasText("右键选择文件"), "Missing bottom panel");
Check(HasText("查看器已就绪"), "Sidebar panel missing");
Click(Find(e => e.HasClass("extension-launch") && e.TextContent?.Contains("查看浮层") == true));
Check(Find(e => e.HasClass("extension-overlay")).IsAttached, "Overlay not mounted");
Press("extension-close");
Press("extension-launch");
Check(HasText("目标查看器"), "Missing main panel");
Press("extension-close");
Tab("sample.inspector/inspect");
Check(HasText("目标查看器"), "Missing plugin dock panel");
void Mark(Element target, string expected)
{
    Click(target, PointerButtons.Right);
    var menu = Find(e => e.Role == Role.Menu && e.GetAttribute("data-state") == "open");
    Click(Elements(menu).Single(e => e.Role == Role.MenuItem && e.TextContent?.Contains("在查看器中标记") == true));
    var timer = System.Diagnostics.Stopwatch.StartNew();
    while (menu.IsAttached && timer.Elapsed < TimeSpan.FromSeconds(2))
    {
        Thread.Sleep(10);
        Frame();
    }
    Check(!menu.IsAttached, "Context menu did not finish closing");
    Check(Find(e => e.HasClass("extension-bottom")).TextContent == "已选择 " + expected, "Incorrect context menu dispatch for " + expected + " actual " + Find(e => e.HasClass("extension-bottom")).TextContent);
}
Mark(Find(e => e.HasClass("workspace-path")), "sidebar.workspace · /workspace");
Reply(new ItemAddedEvent { Sequence = 40, SessionId = "first", TurnId = "turn-1",
    Item = new AssistantMessageItem { Id = "answer-2", At = now, Text = "插件消息", IsStreaming = true } });
Reply(new ItemUpdatedEvent { Sequence = 41, SessionId = "first",
    Item = new AssistantMessageItem { Id = "answer-2", At = now, Text = "插件消息已更新", IsStreaming = false } });
Check(Elements(host.Root.RootElement).SelectMany(Owners).OfType<ExtensionMenu>()
    .Any(menu => menu.Target?.DisplayText == "插件消息已更新"), "Message menu kept the previous streaming text");
Mark(Find(e => e.HasClass("assistant")), "conversation.message · answer-2");
Tab("files");
workspace.Browse("docs");
Reply(new DirectoryListedEvent { Sequence = 42, RequestId = commands.Last().RequestId, Path = "docs", Entries = [new("guide.md", false, 123)] });
Mark(Find(e => e.HasClass("dock-file-entry")), "file-tree.item · docs/guide.md");
Tab("sample.inspector/inspect");
Mark(Find(e => e.HasClass("session-button") && e.TextContent?.Contains("第二会话") == true), "sidebar.session · second");
Check(HasText("已选择 sidebar.session · second") && workspace.Current?.Id == "first", "Wrong context menu target");
Press("open-plugins");
Press("admin-Packages");
AwaitText("已安装原生包 · 1");
Press("admin-confirm");
Press("admin-confirm");
AwaitText("已安装原生包 · 0");
Check(!Directory.EnumerateFiles(sandbox.Plugins, "SKILL.md", SearchOption.AllDirectories).Any(), "Package was not removed");
Check(new DesktopPreferences(sandbox.Settings).Appearance == ProbeAppearance.Dark &&
    File.ReadAllText(sandbox.Settings).Contains("unrelatedSetting"), "Theme save lost existing settings");
Press("admin-back");
Check(app.Extensions.Loaded.Count == 0 && !HasText("目标查看器") &&
    !Elements(host.Root.RootElement).Any(e => e.HasClass("extension-launch") ||
        e.GetAttribute("data-pane-id") == "sample.inspector/inspect" || e.GetAttribute("data-slot") == "arc-context-menu-trigger"),
    "Unloaded extension left UI or menu contributions");
workspace.ConfigureConnection(false, "连接已断开");
Frame();
Click(Find(e => e.HasClass("workspace-reconnect")));
Check(retries == 1 && !workspace.CanCompose && workspace.Current?.Id == "first", "Disconnected conversation could not reconnect");
Check(errors.Count == 0, string.Join(Environment.NewLine, errors));
window.Close();
Console.WriteLine("AwAUI HEADLESS: Arc probe, task context, conversation, native Dock, settings, DSH slots, native UI extensions and context menus passed");
return;

void SelectSession(string title) =>
    Click(Find(e => e.HasClass("session-button") && e.TextContent?.Contains(title, StringComparison.Ordinal) == true));

void Tab(string id) => Click(Find(e => e.Role == Role.Tab && e.GetAttribute("data-pane-id") == id));

static SessionOpenedEvent OpenReply(OpenSessionCommand command, string title, string path, long sequence) =>
    new() { Sequence = sequence, RequestId = command.RequestId, Snapshot = new(command.SessionId, title, path, sequence, [], false, "Test") };

void Frame()
{
    platform.RunFrame();
    platform.RunFrame();
}

void Click(Element element, PointerButtons button = PointerButtons.Left)
{
    var rect = element.GetBoundingClientRect();
    if (element.GetScrollContainer() is { } scroll && (rect.Y < 0 || rect.Bottom > options.Size.Height))
    {
        _ = scroll.ScrollTo(0, scroll.OffsetY + rect.Y - scroll.ViewportSize.Height / 2, ScrollAnimation.Instant);
        Frame();
        rect = element.GetBoundingClientRect();
    }
    Check(rect.Y >= 0 && rect.Bottom <= options.Size.Height, $"Click target outside viewport: {rect} (viewport {host.Root.ViewportSize})");
    var center = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
    window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, center,
        button, button, KeyModifiers.None, TimeSpan.Zero));
    window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, center,
        button, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(1)));
    Frame();
}

Color ProbeBackground()
{
    var style = Find(element => element.Id == "arc-probe").ComputedStyle!;
    return style.ResolveColor(style.BackgroundColor);
}

string? Theme() => host.Root.RootElement.GetAttribute("data-arc-theme");
bool HasText(string value) => Elements(host.Root.RootElement)
    .Any(element => element.TextContent?.Contains(value, StringComparison.Ordinal) == true);
Element Find(Func<Element, bool> predicate) => Elements(host.Root.RootElement).First(predicate);

static IEnumerable<Component> Owners(Element element)
{
    for (var owner = element.Owner; owner is not null; owner = owner.ParentComponent)
        yield return owner;
}

static IEnumerable<Element> Elements(Element root)
{
    yield return root;
    foreach (var child in root.Children)
    foreach (var descendant in Elements(child))
        yield return descendant;
}

static void Check(bool condition, string reason)
{
    if (!condition) throw new InvalidOperationException(reason);
}
