using AwAUI.WebView;
using AwA.Arc;
using AwA.Arc.Dock;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Localization;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using DougongDesktop.AwAFrontend;
using DougongDesktop.App.Services;
using DougongDesktop.Presentation;
using StreamMark.AwAUI.Extensions;
using StreamMark.Core.Parsing;
using StreamMark.Core.Model;
using StreamMark.Mermaid;

VoiceCaptureChecks.Run();
if (args.Contains("--voice-capture-only")) return;

var platform = new HeadlessPlatform();
var options = new WindowOptions { Size = new Size(1320, 900) };
var window = (HeadlessWindow)platform.CreateWindow(options);
using var host = new UIHost(window, new SoftwareRenderBackend(), new TestTextEngine(),
    platform.Dispatcher, platform.HeadlessSettings, options);
var retries = 0;
using var sandbox = new PackageSandbox();
TestVoiceRecorder? microphone = null;
var launches = new List<System.Diagnostics.ProcessStartInfo>();
var terminals = new List<PtyStartOptions>();
var processes = new List<IPtySession>();
var utterances = new List<(string Text, CancellationToken Token)>();
bool failSpeech = false;
bool failLaunch = false;
var openedFolders = new List<(string App, string Path)>();
var monitorProfile = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(sandbox.Settings)!, "monitor-profile")).FullName;
var monitorFolder = Directory.CreateDirectory(Path.Combine(monitorProfile, "auto-harness")).FullName;
var heartbeat = Path.Combine(monitorFolder, "status.json");
File.WriteAllText(Path.Combine(monitorProfile, "endpoint.json"), """{"pid":42}""");
void Heartbeat(int pid, int age, bool enabled) => File.WriteAllText(heartbeat,
    System.Text.Json.JsonSerializer.Serialize(new { state = "monitoring", at = DateTimeOffset.UtcNow.AddSeconds(-age),
        process = pid, daily = new { enabled, verdicts = new { verified = 7, mismatch = 2, unknown = 1 } } }));
Heartbeat(42, 0, true);
var desktop = new WorkspaceDesktop
{
    MonitorSummary = () => DesktopMonitorStatus.Summary(monitorProfile, null),
    Applications = () => [new("app", "测试应用")],
    OpenWorkspace = (appId, path) => { openedFolders.Add((appId, path)); return (true, null); },
    Speak = (text, token) =>
    {
        utterances.Add((text, token));
        return failSpeech ? Task.FromException(new IOException()) : Task.Delay(Timeout.Infinite, token);
    },
    Editors = () => [new("fixture", "测试编辑器", Path.GetFullPath("fixture editor"))],
    Launch = info => { launches.Add(info); return failLaunch ? Task.FromException(new IOException()) : Task.CompletedTask; },
    StartTerminal = options =>
    {
        terminals.Add(options);
        var process = OperatingSystem.IsWindows()
            ? PtySessionFactory.Start(options with { Shell = "cmd.exe", Arguments = ["/d", "/k", "cd > .terminal-cwd"] })
            : PtySessionFactory.Start(options with { Shell = "/bin/sh", Arguments = ["-c", "pwd -P > .terminal-cwd; read value; exit 7"] });
        processes.Add(process);
        return process;
    }
};
var app = new AwAApplication { Desktop = desktop, CreateRecorder = () => microphone = new TestVoiceRecorder(), Preferences = new DesktopPreferences(sandbox.Settings), Reconnect = () => retries++ };
app.Initialize();
void CheckWindowRestore()
{
    var path = Path.Combine(Path.GetDirectoryName(sandbox.Settings)!, "layout.json");
    File.WriteAllText(path, """{"windowWidth":550,"windowHeight":"bad","windowX":15999,"windowY":15000,"sidebarWidth":-1,"rightbarWidth":370,"other":42}""");
    var settings = new DesktopPreferences(path);
    Check(settings.WindowWidth == 1380 && settings.WindowHeight == 860 && settings.SidebarWidth == null &&
        settings.RightbarWidth == 370, "Invalid layout fields affected valid settings");
    for (var pass = 0; pass < 3; pass++)
    {
        var opts = WorkspaceWindow.Options(settings);
        var native = (HeadlessWindow)platform.CreateWindow(opts);
        using var layoutHost = new UIHost(native, new SoftwareRenderBackend(), new TestTextEngine(),
            platform.Dispatcher, platform.HeadlessSettings, opts);
        native.Show();
        WorkspaceWindow.Track(layoutHost, settings);
        var area = native.Screens.Primary.WorkingArea;
        Check(area.Contains(native.Position) && native.ClientSize.Width <= area.Width, "Offscreen position not corrected");
        if (pass == 0)
        {
            native.SendPositionChanged(new Point(42, 55));
            native.Resize(new Size(850, 550), 1);
            Frame();
            Thread.Sleep(270);
            // AppKit zoom sends intermediate frames while still reporting Normal.
            native.Resize(new Size(1100, 700), 1);
            native.SendPositionChanged(new Point(18, 30));
            Frame();
            native.SendStateChanged(WindowState.Maximized);
            native.Resize(new Size(1800, 1100), 1);
            native.SendPositionChanged(new Point(0, 0));
            Frame();
        }
        else
        {
            Check(opts.Size == new Size(850, 550) && opts.Position == new Point(42, 55) &&
                native.WindowState == WindowState.Maximized, "Maximized window lost its normal placement");
            if (pass == 1) native.SendStateChanged(WindowState.Minimized);
            else native.SendStateChanged(WindowState.Normal);
        }
        native.Close();
        settings = new DesktopPreferences(path);
        Check(settings.WindowMaximized == (pass != 2) && settings.RightbarWidth == 370 &&
            File.ReadAllText(path).Contains("other"), "Closing overwrote unrelated settings or persisted minimized state");
    }
}
CheckWindowRestore();
var appMenu = platform.AppMenuBar;
app.ConfigureHost(host, platform.AppearancePreference);
var highlighter = MarkdownCodeHighlighter.Shared;
Check(ArcHighlighting.IsEnabled && highlighter.SupportsLanguage("csharp") &&
    !highlighter.SupportsLanguage("dougong-unknown"), "Monarch language registration failed");
using (var plain = highlighter.CreateSession("dougong-unknown", StreamMark.Core.Highlighting.HighlightThemeKind.Light))
    Check(plain.Update("unknown").Single().IsEmpty, "Unknown language did not fall back to plain text");
using (var syntax = highlighter.CreateSession("csharp", StreamMark.Core.Highlighting.HighlightThemeKind.Dark))
{
    var firstLine = syntax.Update("int count = 1;")[0];
    var appended = syntax.Update("int count = 1;\nreturn count;");
    Check(!firstLine.IsEmpty && appended.Count == 2 && firstLine.SequenceEqual(appended[0]) &&
        !appended[1].IsEmpty, "Incremental syntax highlighting lost prior tokens");
}
// AwA.Arc 0.3.5+ native pure-managed Mermaid engine & 0.3.6 StreamMark adjacent footnotes fix.
{
    var mermaidRenderer = AwAApplication.MarkdownServices.Registry.Diagrams.OfType<MermaidDiagramRenderer>().FirstOrDefault();
    Check(mermaidRenderer != null && mermaidRenderer.CanRender("mermaid"), "Native Mermaid plugin was not registered on MarkdownServices");
    var lightDiagram = mermaidRenderer!.Render("flowchart LR\nA[Start] --> B[Done]",
        new DiagramRenderContext(false, Color.FromRgb(20, 20, 20), Color.FromRgb(255, 255, 255), Color.FromRgb(124, 58, 237), null, 14));
    var darkDiagram = mermaidRenderer.Render("sequenceDiagram\nUser->>Agent: Hello\nAgent-->>User: Done",
        new DiagramRenderContext(true, Color.FromRgb(240, 240, 240), Color.FromRgb(20, 20, 20), Color.FromRgb(124, 58, 237), null, 14));
    Check(lightDiagram != null && lightDiagram.Size.Width > 0 && lightDiagram.Size.Height > 0 &&
        darkDiagram != null && darkDiagram.Size.Width > 0 && darkDiagram.Size.Height > 0,
        "Native Mermaid engine did not produce sized SVG output in light/dark themes");
    var footnotes = MarkdownParser.Parse("Body[^1].\n\n[^1]: First\n[^2]: Second\n")
        .OfType<FootnotesBlock>().Single().Footnotes;
    Check(footnotes.Length == 2, "StreamMark 0.3.6 adjacent footnotes merged unexpectedly");
}
var errors = new List<string>();
host.Root.UnhandledError += error => errors.Add(error.ToString());
var aw1005Diagnostics = new List<string>();
host.Root.Diagnostic += d =>
{
    if (string.Equals(d.Code, "AW1005", StringComparison.OrdinalIgnoreCase) &&
        (d.Component is null || d.Component.GetType().Assembly == typeof(AwAApplication).Assembly))
        aw1005Diagnostics.Add($"{d.Code} ({d.Component?.GetType().Name ?? "unknown"}): {d.Message}");
};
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
Check(window.Theme == WindowTheme.Dark, "Native frame did not switch to dark");
Check(ProbeBackground() == Color.Parse("#141414"), $"Dark CSS token did not resolve: {ProbeBackground()} {Theme()} {model.Appearance}");
Check(model.Appearance == ProbeAppearance.Dark && Theme() == "dark", $"Dark theme button failed: {model.Appearance} {Theme()} {Find(e => e.HasClass("probe-dark")).GetBoundingClientRect()}");
Click(Find(element => element.HasClass("probe-light")));
Check(window.Theme == WindowTheme.Light, "Native frame did not switch to light");
Check(ProbeBackground() == Color.Parse("#ffffff"), "Light CSS token did not resolve");
Check(model.Appearance == ProbeAppearance.Light && Theme() == "light", "Light theme button failed");
platform.AppearancePreference.PrefersDark = true;
Check(Theme() == "light", "Explicit light theme was overridden by the OS");
Click(Find(element => element.HasClass("probe-system")));
Check(window.Theme == WindowTheme.System, "Native frame did not release the appearance override");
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
window.Resize(new Size(320, 660), 1);
Frame();
CheckActionBounds(320, 660, "context-preview");
var exclusion = Find(e => e.HasClass("context-exclude")).GetBoundingClientRect();
Check(exclusion.Width >= 20 && exclusion.Left >= 0 && exclusion.Right <= 320,
    $"Evidence action overflowed narrow panel: {exclusion}");
Click(Find(element => element.HasClass("context-exclude")));
Check(command is { ExcludedKeys: ["decision:transport@4"], Handoffs: [{ HandoffId: "review", Revision: 2 }] },
    "Excluding evidence did not preserve the association and exact revision");
window.Resize(options.Size, 1);
Frame();
context.SetRunning(true, "turn-2");
context.Apply(preview with { RequestId = command!.RequestId });
Frame();
Check(!HasText("传输选择") && HasText("正在准备本轮资料"), "Late preview overwrote the active turn");
context.Apply(preview with { TurnId = "turn-2", Sequence = 2, State = "used" });
Frame();
Check(HasText("传输选择") && HasText("turn-2"), "Current-turn evidence did not render");
Check(errors.Count == 0, string.Join(Environment.NewLine, errors));
host.Root.Unmount();
void CheckHome()
{
    var model = new ConversationWorkspace(monitorProfile);
    var sent = new List<ClientCommand>();
    model.Requested += sent.Add;
    host.Mount(app.CreateWorkspaceView(model));
    model.ConfigureConnection(true, "已连接");
    Frame();
    Check(!sent.OfType<CreateSessionCommand>().Any() && HasText("探索未至之境") &&
        RightWidth() < 2 && ToggleLabel("显示右栏"), "Fresh launch must land on the composer without opening the Dock");
    foreach (var (width, scale) in new (int, double)[]
    {
        (1440, 1), (1380, 1), (1280, 1), (1024, 1), (1024, 1.25), (1024, 1.5),
        (1023, 1), (768, 1), (767, 1), (640, 2), (640, 1)
    })
    {
        window.Resize(new Size(width, 480), scale);
        Frame();
        Frame();
        var expected = width < 768 ? 0 : width < 1024 ? 56 : 280;
        if (width >= 1024)
        {
            foreach (var (css, title) in new[] { ("workspace-new", "新会话"), ("open-settings", "设置") })
            {
                var button = Find(e => e.HasClass(css));
                var label = Elements(button).First(e => e.TextContent == title);
                var rect = label.GetBoundingClientRect();
                Check(rect.Width >= title.Length * 11 && rect.Right <= LeftWidth() + 1,
                    $"Sidebar label {title} truncated at {width} ×{scale}: {rect}");
            }
        }
        var bar = Find(e => e.HasClass("toolbar")).GetBoundingClientRect();
        var draft = Find(e => e.HasClass("home-composer")).GetBoundingClientRect();
        Check(Math.Abs(LeftWidth() - expected) < 2 && RightWidth() < 2 && bar.Height == 52 &&
            draft.Width > 300 && draft.Right <= width && draft.Bottom < 480, $"Home {width} ×{scale}: {Widths()}, {bar}, {draft}");
        if (width is 1024 or 768)
        {
            Press("workspace-toggle-dock");
            Frame();
            var browser = Find(e => e.Role == Role.Tab && e.GetAttribute("data-pane-id") == "browser").GetBoundingClientRect();
            var controls = Find(e => e.GetAttribute("data-slot") == "arc-dock-group-actions").GetBoundingClientRect();
            Check(RightWidth() >= 299 && CenterWidth() >= 399 && browser.Width > 30 && browser.Right <= controls.X + 1,
                $"Dock clipped browser at {width} ×{scale}: {browser}, {controls}, {Widths()}");
            Tab("browser");
            Check(Find(e => e.Id == "dock-browser").IsAttached, "Browser tab unreachable");
            Tab("files");
            Press("workspace-toggle-dock");
        }
    }
    Press("workspace-toggle-sidebar");
    Frame();
    Check(Math.Abs(LeftWidth() - 280) < 2 && CenterWidth() > 635 &&
        Find(e => e.HasClass("open-settings")).GetBoundingClientRect().Bottom <= 480, "Drawer failed " + Widths());
    Press("toggle-query");
    CheckActionBounds(640, 480, "open-settings", "session-filter", "drawer-close");
    Press("toggle-query");
    Press("drawer-close");
    Press("workspace-toggle-dock");
    Frame();
    Check(RightWidth() > 635 && CenterWidth() < 2 && !app.Preferences.DockVisible, "Mobile Dock failed " + Widths());
    Press("mobile-back");
    Frame();
    Check(RightWidth() < 2 && CenterWidth() > 635, "Mobile return failed " + Widths());
    window.Resize(options.Size, 1);
    Frame();
    Frame();
    var input = Elements(host.Root.RootElement).SelectMany(Owners).OfType<ChatComposer>().First();
    input.SetText("首页草稿");
    Frame();
    input.FocusInput();
    window.HeadlessTextInput.Compose("shou");
    Frame();
    Check(host.Root.FocusManager.FocusedElement is InputElement { IsComposing: true }, "Home IME missing");
    window.TypeKey(PhysicalKey.NumpadEnter, KeyModifiers.None);
    Frame();
    Check(!model.Opening && !sent.OfType<CreateSessionCommand>().Any(), "IME started a session on numpad Enter");
    window.HeadlessTextInput.CancelComposition();
    Frame();
    var home = model.DraftTarget;
    Check(home.Draft == "首页草稿" && model.ImportAttachments(home, [heartbeat]), "Home typing or attachment failed");
    model.ChooseWorkspace(monitorFolder);
    Frame();
    Check(model.DraftTarget.Draft == "" && !model.ImportAttachments(home, [heartbeat]), "Draft crossed workspaces");
    model.ChooseWorkspace(monitorProfile);
    Frame();
    input = Elements(host.Root.RootElement).SelectMany(Owners).OfType<ChatComposer>().First();
    input.Send();
    Frame();
    var first = sent.OfType<CreateSessionCommand>().Single();
    Check(!model.StartFromHome(home, "重复") && model.Opening, "Duplicate first submission");
    model.TransportFailed(first, "创建失败");
    Frame();
    Check(input.Text == "首页草稿" && HasText("创建失败"), "Create failure lost input");
    input.Send();
    Frame();
    var retry = sent.OfType<CreateSessionCommand>().Last();
    Check(first != retry && model.Opening, "Home retry did not create a session");
    var opened = new SessionOpenedEvent { Sequence = 2, RequestId = retry.RequestId,
        Snapshot = new("home", "首页", monitorProfile, 2, [], false, "Test") };
    model.Apply(opened with { RequestId = first.RequestId, Sequence = 1 });
    Check(model.Current == null, "Late creation stole the home draft");
    model.Apply(opened);
    Frame();
    var start = sent.OfType<StartTurnCommand>().Single();
    Check(start.SessionId == "home" && start.Input == "首页草稿" && start.Attachments?.Single() == heartbeat,
        "Home draft or attachments did not reach the created session");
    model.TransportFailed(start, "发送失败");
    Frame();
    Check(model.Current?.Draft == "首页草稿" && model.Current.DraftAttachments.Single() == heartbeat, "Send failure lost draft");
    model.Open("visual");
    const string reply = "摘要 **Markdown**";
    var time = DateTimeOffset.UtcNow;
    var visual = OpenReply(sent.OfType<OpenSessionCommand>().Last(), "阅读项目说明", monitorProfile, 3);
    model.Apply(visual with { Snapshot = visual.Snapshot with { Turns =
        [new TurnSnapshot("visual-turn", time, TurnStatus.Completed,
            [new UserMessageItem { Id = "user-body", At = time, Text = "阅读 README" },
             new AssistantMessageItem { Id = "assistant-body", At = time, Text = reply }])] } });
    Frame();
    Frame();
    var row = Find(e => e.GetAttribute("data-message") == "assistant-body");
    var copy = Elements(row).Single(e => e.HasClass("message-copy"));
    Check(copy.GetAttribute("aria-label") == "复制消息" && HasLabel("branch-assistant", "从此消息分叉") &&
        HasLabel("attachment-pick", "添加附件") && HasLabel("conversation-latest", "跳到最新"),
        "Icon buttons lost their accessible names");
    foreach (var width in new[] { 1280, 1800, 1024, 640 })
    {
        window.Resize(new Size(width, 680), 1);
        Frame();
        Frame();
        if (width == 1024) Press("workspace-toggle-dock");
        var inputBox = Find(e => e.HasClass("input-box")).GetBoundingClientRect();
        var messageBox = Elements(row).First(e => e.HasClass("assistant")).GetBoundingClientRect();
        var center = Find(e => e.Id == "workspace-center").GetBoundingClientRect();
        double expected = Math.Min(center.Width - 32, DougongDesktop.Ui.Core.ConversationMetrics.ContentWidth(center.Width));
        Check(Math.Abs(inputBox.Width - expected) < 2 && Math.Abs(inputBox.X - messageBox.X) < 2 &&
            Math.Abs(messageBox.Width - inputBox.Width) < 2, $"Misaligned reading column {width}: {messageBox}, {inputBox}, {expected}");
        var buttons = Elements(Find(e => e.HasClass("composer-bar"))).Where(e => e.GetAttribute("data-slot") == "arc-button").ToArray();
        Check(buttons.Length >= 9 && buttons.All(e =>
        {
            var box = e.GetBoundingClientRect();
            return box.Width >= 27 && box.Height >= 27 && box.X >= inputBox.X && box.Right <= inputBox.Right + 1 &&
                box.Y >= inputBox.Y && box.Bottom <= Math.Min(680, inputBox.Bottom) + 1;
        }), $"Clipped composer actions at {width}: {inputBox}");
        if (width == 1024) Press("workspace-toggle-dock");
    }
    window.Resize(new Size(1024, 480), 1);
    Frame();
    Frame();
    model.Apply(new SessionListedEvent { Sequence = 4, Sessions =
        [new("visual", "阅读项目说明", monitorProfile, time, 1, false),
         new("recent", "另一会话", monitorProfile, time.AddMinutes(2), 1, false)] });
    Frame();
    Press("toggle-query");
    Frame();
    var selectedRow = Find(e => e.HasClass("session-button") && e.GetAttribute("aria-current") == "page").GetBoundingClientRect();
    var listBounds = Find(e => e.HasClass("session-list")).GetBoundingClientRect();
    Check(selectedRow.Top >= listBounds.Top - 1 && selectedRow.Bottom <= listBounds.Bottom + 1,
        $"Search clipped active row {selectedRow} in {listBounds}");
    Press("workspace-toggle-dock");
    Press("dock-split");
    Frame();
    var surface = Find(e => e.HasClass("terminal-surface")).GetBoundingClientRect();
    foreach (var part in new[] { "terminal-idle-heading", "terminal-idle-path", "terminal-idle-hint" })
    {
        var bounds = Find(e => e.HasClass(part)).GetBoundingClientRect();
        Check(bounds.Top >= surface.Top - 1 && bounds.Bottom <= surface.Bottom + 1,
            $"Split terminal clipped {part} {bounds} in {surface}");
    }
    Press("composer-compact");
    CheckHistorySpace();
    CheckActionBounds(1024, 480, "compact-start", "tools-close", "composer-model", "conversation-latest", "dock-start-terminal");
    Press("session-rename");
    CheckActionBounds(1024, 480, "session-save");
    window.TypeKey(PhysicalKey.Escape, KeyModifiers.None);
    Frame();
    Check(!Elements(host.Root.RootElement).Any(e => e.Id == "session-title") &&
        Find(e => e.Id == "compact-instruction").IsAttached, "Escape dismissed the underlying composer menu");
    Press("tools-close");
    Press("dock-split");
    Press("workspace-toggle-dock");
    Press("toggle-query");
    window.Resize(options.Size, 1);
    Frame();
    Frame();
    Click(copy);
    Check(host.Root.Input.Clipboard?.GetTextAsync().GetAwaiter().GetResult() == reply, "Copy must preserve raw Markdown");
    Press("message-copy");
    Check(host.Root.Input.Clipboard?.GetTextAsync().GetAwaiter().GetResult() == "阅读 README", "Wrong user message copied");
    host.Root.Unmount();
}
CheckHome();
void CheckHistorySpace()
{
    var transcript = Find(e => e.HasClass("transcript")).GetBoundingClientRect();
    var history = Find(e => e.HasClass("history-frame")).GetBoundingClientRect();
    var composer = Find(e => e.HasClass("composer")).GetBoundingClientRect();
    Check(history.Height >= transcript.Height * .28 - 1 && history.Bottom <= composer.Top + 1 &&
        composer.Bottom <= transcript.Bottom + 1, $"Cards displaced history {history} or composer {composer} in {transcript}");
}

void CheckDecisionCards()
{
    var clock = new ManualUIClock();
    var original = host.Root.Clock;
    host.Root.Clock = clock;
    var time = new DecisionTestTime(clock);
    var start = time.GetUtcNow();
    var model = new ConversationWorkspace("/workspace") { DecisionClock = time };
    var sent = new List<ClientCommand>();
    model.Requested += sent.Add;
    host.Mount(app.CreateWorkspaceView(model));
    model.ConfigureConnection(true, "已连接");
    void Open(string id)
    {
        model.Open(id);
        var reply = OpenReply(sent.OfType<OpenSessionCommand>().Last(), id, "/workspace", 1);
        model.Apply(reply with { Snapshot = reply.Snapshot with { IsRunning = true,
            Turns = [new TurnSnapshot("run", start, TurnStatus.Running, [])] } });
        Frame();
    }
    void Key(PhysicalKey key, KeyModifiers mods = KeyModifiers.None)
    {
        window.TypeKey(key, mods);
        Frame();
    }
    Open("decisions");
    Press("workspace-toggle-dock");
    Check(HasText("深度求索中，用时 1 秒"), "Missing running snapshot timer");
    var session = model.Current!;
    session.Draft = "保留草稿";
    var approval = new ApprovalRequestedEvent { Sequence = 2, Request = new("a", session.Id, "run", "call",
        "write", "写入文件", "{}", "once", start.AddSeconds(2), true) };
    model.Apply(approval);
    model.Apply(approval);
    var question = new UserQuestionRequestedEvent { Sequence = 3, Request = new("q", session.Id, "run", "ask",
        [new("target", "目标", "选择目标", [new("本机", "仅保存在本机"), new("远程")], AllowCustom: false),
         new("format", "格式", "选择格式", [new("文本"), new("表格")], MultiSelect: true)], start.AddMinutes(1)) };
    model.Apply(question);
    model.Apply(question with { Request = question.Request with { RequestId = "q2", InvocationId = "ask2" } });
    Frame();
    Check(HasText("此操作可能无法撤销") && HasText("待处理 3 项") && !HasText("选择目标") &&
        !model.CanWriteDraft && !model.SubmitDraft(session, "不要排队") && model.CanStop, "Approval lock or queue missing");
    clock.Advance(TimeSpan.FromSeconds(1));
    Frame();
    Check(HasText("1 秒后过期"), "Request countdown did not update");
    clock.Advance(TimeSpan.FromSeconds(1));
    Frame();
    Check(HasText("深度求索中，用时 2 秒"), "Waiting time excluded from turn");
    model.Approve("a", ApprovalDecision.AllowOnce);
    Check(!sent.OfType<RespondApprovalCommand>().Any() && HasText("请求已过期") && HasText("仅保存在本机") &&
        session.DecisionCount == 2, "Expired request was accepted or blocked the question");
    void Pick(string css, string text) => Click(Find(e => e.HasClass(css) && e.TextContent?.Contains(text) == true));
    window.Resize(new Size(640, 480), 1);
    Frame();
    var withChanges = new WorkspaceChangedEvent { Sequence = 4, SessionId = session.Id, HasChanges = true,
        Diff = "修改", Files = [new("README.md", WorkspaceFileChangeKind.Modified, 1, 2, UnifiedDiff: "+hello")] };
    model.Apply(withChanges);
    Frame();
    CheckHistorySpace();
    CheckActionBounds(640, 480, "delivery-dismiss", "question-send", "question-cancel", "conversation-stop");
    Press("delivery-dismiss");
    CheckHistorySpace();
    CheckActionBounds(640, 480, "question-option", "question-send", "question-cancel");
    Pick("question-option", "远程");
    Pick("question-option", "本机");
    var selectedOption = Find(e => e.HasClass("question-option") && e.GetAttribute("aria-pressed") == "true");
    Check(selectedOption.TextContent?.Contains("本机") == true && !selectedOption.TextContent.Contains('✓'),
        "Selected option must expose its state independently of the label");
    Pick("question-tab", "格式");
    Pick("question-option", "文本");
    Pick("question-option", "表格");
    Check(Elements(host.Root.RootElement).Count(e => e.HasClass("question-option") &&
        e.GetAttribute("aria-pressed") == "true") == 2, "Multi-select lost an answer in the short window");
    CheckActionBounds(640, 480, "question-send", "question-cancel");
    window.Resize(options.Size, 1);
    Frame();
    Fill("question-custom", "  补充  ");
    Open("other");
    clock.Advance(TimeSpan.FromSeconds(3));
    Frame();
    Check(model.CanWriteDraft && !HasText("选择格式"), "Another session inherited a pending question");
    Open("decisions");
    model.Apply(question);
    Frame();
    Check(HasText("选择格式") && HasText("已答 2 / 2") && session.DecisionCount == 2, "Question replay lost draft or tab");
    Check(HasText("深度求索中，用时 5 秒"), "Switching sessions reset the run clock");
    Click(Find(e => e.Id == "question-custom"));
    window.HeadlessTextInput.Compose("候选");
    Frame();
    Check(host.Root.FocusManager.FocusedElement is InputElement { IsComposing: true }, "IME composition did not begin");
    Key(PhysicalKey.Enter);
    window.HeadlessTextInput.Compose("拼音");
    Key(PhysicalKey.Escape);
    window.HeadlessTextInput.CancelComposition();
    Key(PhysicalKey.Enter, KeyModifiers.Shift);
    window.SendKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, true, 0, clock.Now, "Enter"));
    Frame();
    Check(!sent.OfType<RespondUserQuestionCommand>().Any(), "Composition or modified Enter answered a question");
    Fill("question-custom", "  补充  ");
    Key(PhysicalKey.Enter);
    Key(PhysicalKey.NumpadEnter);
    var answer = sent.OfType<RespondUserQuestionCommand>().Single();
    Check(answer.Response.Answers is [var one, var two] && one.SelectedOptions.SequenceEqual(["本机"]) &&
        two.SelectedOptions.SequenceEqual(["文本", "表格"]) && two.CustomText == "补充", "Structured answers changed");
    model.Answer(answer.Response);
    Check(!model.CanRespond && sent.OfType<RespondUserQuestionCommand>().Count() == 1, "Duplicate answer dispatched");
    model.TransportFailed(answer, "离线");
    Frame();
    Check(HasText("答复发送失败") && model.CanRespond, "Question cannot retry");
    Click(Find(e => e.Id == "question-custom"));
    Key(PhysicalKey.NumpadEnter);
    Check(sent.OfType<RespondUserQuestionCommand>().Count() == 2, "Keypad Enter did not retry");
    model.TransportFailed(sent.Last(), "重试");
    Frame();
    Press("question-send");
    Check(sent.OfType<RespondUserQuestionCommand>().Count() == 3, "Button retry stopped working after keyboard submission");
    model.Delivered(sent.Last());
    model.Apply(question);
    Frame();
    Check(session.Decision?.Id == "q2" && HasText("已答 0 / 2"), "Answer replayed or leaked into another request");
    Pick("question-tab", "格式");
    Fill("question-custom", "还缺一题");
    Key(PhysicalKey.Enter);
    Check(sent.OfType<RespondUserQuestionCommand>().Count() == 3, "Incomplete multi-question draft submitted");
    Key(PhysicalKey.Escape);
    Check(sent.Last() is RespondUserQuestionCommand { Response.Cancelled: true }, "Cancellation lost");
    model.TransportFailed(sent.Last(), "重试");
    Frame();
    Press("question-cancel");
    Check(sent.OfType<RespondUserQuestionCommand>().Count() == 5 && sent.Last() is RespondUserQuestionCommand { Response.Cancelled: true },
        "Button cancellation stopped working after keyboard cancellation");
    model.Delivered(sent.Last());
    model.Apply(approval with { Request = approval.Request with { RequestId = "deny", ExpiresAt = start.AddMinutes(1) } });
    Frame();
    Press("toggle-query");
    Click(Find(e => e.Id == "session-query"));
    Key(PhysicalKey.Escape);
    var allow = Find(e => e.HasClass("allow-once"));
    Check(allow.Focus(), "Could not focus approval");
    Key(PhysicalKey.KeyK, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
    Check(PaletteVisible(), "Palette failed to open above pending approval");
    Key(PhysicalKey.Escape);
    Check(!PaletteVisible(), "Escape did not close the topmost palette");
    Check(!sent.OfType<RespondApprovalCommand>().Any(), "Escape in sidebar or palette rejected a pending request");
    Find(e => e.HasClass("allow-once")).Focus();
    Key(PhysicalKey.Escape);
    Check(sent.Last() is RespondApprovalCommand { Response.Decision: ApprovalDecision.Deny },
        "Escape on approval did not deny just this invocation");
    model.Delivered(sent.Last());
    model.Apply(withChanges with { Sequence = 5 });
    var longArgs = "{" + string.Concat(Enumerable.Repeat("\n  ", 36)) + "\"path\":\"review.md\"}";
    model.Apply(approval with { Request = approval.Request with
        { RequestId = "review", ArgumentsJson = longArgs, ExpiresAt = start.AddMinutes(1) } });
    Frame();
    Press("approval-expand-args");
    window.Resize(new Size(640, 480), 1);
    Frame();
    CheckHistorySpace();
    CheckActionBounds(640, 480, "approval-expand-args", "allow-once", "allow-session", "deny-once", "deny-stop");
    var argsText = Find(e => e.HasClass("arguments-text"));
    var argsScroll = argsText.GetScrollContainer()!;
    Check(argsScroll.MaxOffset.Y > 0, "Long arguments did not scroll");
    _ = argsScroll.ScrollTo(0, argsScroll.MaxOffset.Y, ScrollAnimation.Instant);
    Frame();
    Check(argsText.GetBoundingClientRect().Bottom <= Find(e => e.HasClass("arguments")).GetBoundingClientRect().Bottom + 1,
        "Last argument not reachable");
    CheckActionBounds(640, 480, "allow-once", "deny-stop");
    window.Resize(options.Size, 1);
    Frame();
    Check(HasText("review.md") && HasText("收起参数"), "Approval lost the end of the original arguments");
    Press("approval-expand-args");
    var first = Find(e => e.HasClass("allow-once")).GetBoundingClientRect();
    var last = Find(e => e.HasClass("deny-stop")).GetBoundingClientRect();
    Check(first.Height >= 28 && Math.Abs(first.Top - last.Top) < 1 && last.Right <=
        Find(e => e.HasClass("approval-card")).GetBoundingClientRect().Right, "Approval actions overflowed");
    Press("allow-once");
    var attempt = sent.Last();
    model.Approve("review", ApprovalDecision.AllowForSession);
    Check(!model.CanRespond && sent.Last() == attempt &&
        attempt is RespondApprovalCommand { Response.Decision: ApprovalDecision.AllowOnce }, "Approval replayed or changed scope");
    model.TransportFailed(attempt, "网络中断");
    Frame();
    Check(HasText("答复发送失败") && model.CanRespond, "Approval failure blocked retry");
    Press("allow-session");
    Check(sent.Last() is RespondApprovalCommand { Response.Decision: ApprovalDecision.AllowForSession }, "Approval retry ignored selected scope");
    model.Delivered(sent.Last());
    model.Apply(approval with { Request = approval.Request with { RequestId = "stop", ExpiresAt = start.AddMinutes(1) } });
    Frame();
    Press("deny-stop");
    Check(sent.Last() is RespondApprovalCommand { Response.Decision: ApprovalDecision.DenyAndStop }, "Wrong approval decision");
    model.Delivered(sent.Last());
    Frame();
    Check(session.Draft == "保留草稿" && model.CanWriteDraft && session.DecisionCount == 0, "Draft not restored after response");
    model.Apply(question with { Request = question.Request with { RequestId = "detached",
        Questions = Enumerable.Range(1, 12).Select(i => new UserQuestionPrompt($"q{i}", $"目标 {i}", $"选择目标 {i}",
            [new("本机"), new("远程")], AllowCustom: true)).ToArray() } });
    window.Resize(new Size(640, 480), 1);
    Frame();
    CheckHistorySpace();
    CheckActionBounds(640, 480, "delivery-dismiss", "question-send", "question-cancel", "conversation-stop");
    var tabs = Find(e => e.HasClass("question-tabs")).ScrollController!;
    Check(tabs.MaxOffset.Y > 0, "Expected multiple question rows in the compact window");
    _ = tabs.ScrollTo(0, tabs.MaxOffset.Y, ScrollAnimation.Instant);
    Frame();
    Pick("question-tab", "目标 12");
    Check(HasText("选择目标 12"), "Last question not reachable");
    window.Resize(options.Size, 1);
    model.ConfigureConnection(false, "连接已断开");
    Frame();
    Check(!HasText("深度求索中，用时") && session.DecisionCount == 0 && !HasText("选择目标"), "Disconnected request survived engine cancellation");
    model.ConfigureConnection(true, "已重连");
    Open("stream");
    model.Apply(new ItemAddedEvent { Sequence = 7, SessionId = "stream", TurnId = "run",
        Item = new ReasoningItem { Id = "reason", At = start, Text = "分析", IsStreaming = true } });
    model.Apply(new ItemAddedEvent { Sequence = 8, SessionId = "stream", TurnId = "run",
        Item = new AssistantMessageItem { Id = "final", At = start, Text = "已完成", IsStreaming = true } });
    Frame();
    Check(!Elements(host.Root.RootElement).Any(e => e.HasClass("feedback-up")), "Partial reply exposed final actions");
    model.Apply(new TurnCompletedEvent { Sequence = 9, SessionId = "stream", TurnId = "run", Status = TurnStatus.Completed });
    Frame();
    Check(model.Current!.Items[0].Item is ReasoningItem { IsStreaming: false } &&
        Find(e => e.HasClass("feedback-up")).IsAttached && Find(e => e.HasClass("branch-assistant")).IsAttached,
        "Turn end failed to finalize reasoning and reply");
    Check(!HasText("深度求索中，用时"), "Timer survived completion");
    var started = new TurnStartedEvent { Sequence = 10, SessionId = "stream", TurnId = "clock" };
    model.Apply(started);
    Frame();
    clock.Advance(TimeSpan.FromMilliseconds(61090));
    model.Apply(started);
    Frame();
    Check(HasText("深度求索中，用时 1 分 1 秒"), "Repeated turn start reset the clock or rounded duration");
    clock.Advance(TimeSpan.FromSeconds(3600));
    Frame();
    Check(HasText("深度求索中，用时 1 小时 1 分 1 秒"), "Hour duration missing");
    model.Apply(new TurnCompletedEvent { Sequence = 11, SessionId = "stream", TurnId = "clock", Status = TurnStatus.Failed });
    Frame();
    Check(!HasText("深度求索中，用时"), "Timer survived failure");
    model.Apply(started with { TurnId = "cancel", Sequence = 12 });
    Frame();
    Check(HasText("深度求索中，用时 1 秒"), "Next run inherited the previous elapsed time");
    model.Apply(new TurnCompletedEvent { Sequence = 13, SessionId = "stream", TurnId = "cancel", Status = TurnStatus.Cancelled });
    Frame();
    Check(!HasText("深度求索中，用时"), "Timer survived cancellation");
    var turns = Enumerable.Range(1, 60).Select(i => new TurnSnapshot("turn" + i, start, TurnStatus.Completed,
        [new UserMessageItem { Id = "prompt" + i, At = start, Text = "首条问题 " + i }])).ToArray();
    model.Open("many");
    var history = OpenReply(sent.OfType<OpenSessionCommand>().Last(), "长会话", "/workspace", 10);
    model.Apply(history with { Snapshot = history.Snapshot with { Turns = turns } });
    Frame();
    Check(!Elements(host.Root.RootElement).Any(e => e.Id == "turn-rail"), "Rail covered the narrow viewport");
    Press("workspace-toggle-sidebar");
    Press("workspace-toggle-dock");
    Frame();
    Element MarkFor(int n) => Find(e => e.GetAttribute("data-turn-id") == "turn" + n);
    Check(Elements(Find(e => e.Id == "turn-rail")).Count(e => e.GetAttribute("data-turn-id") != null) == 60 &&
        MarkFor(1).GetAttribute("data-mark") == "Unloaded" && MarkFor(60).GetAttribute("data-mark") == "Active" &&
        MarkFor(1).GetAttribute("aria-label")?.Contains("首条问题 1") == true, "Turn rail preview or pagination missing");
    Click(MarkFor(1));
    Frame();
    float DistanceFromTop(string id) => Find(e => e.GetAttribute("data-message") == id).GetBoundingClientRect().Y
        - Find(e => e.Id == "conversation-history").GetBoundingClientRect().Y;
    Check(model.Current?.Reading?.ItemId == "prompt1" && MarkFor(1).GetAttribute("data-mark") == "Active" &&
        Math.Abs(DistanceFromTop("prompt1")) < 2, "Earlier turn did not load and align");
    MarkFor(9).Focus();
    window.TypeKey(PhysicalKey.Enter, KeyModifiers.None);
    Frame();
    Frame();
    Check(model.Current?.Reading?.ItemId == "prompt9" && Math.Abs(DistanceFromTop("prompt9")) < 2, "Keyboard did not jump to the selected turn");
    Press("conversation-latest");
    Press("workspace-toggle-sidebar");
    Press("workspace-toggle-dock");
    Frame();
    Check(model.Current?.Reading == null && !Elements(host.Root.RootElement).Any(e => e.Id == "turn-rail"),
        "Rail did not collapse or restore bottom following");
    var job = new BackgroundJobInfo("background", "runner", "build", BackgroundJobState.Running, start, NextCursor: 3);
    var listing = new JobsListedEvent { Sequence = 11, SessionId = "many", Jobs = [job] };
    model.Apply(listing);
    Frame();
    Press("tray-toggle");
    Press("tray-output");
    Check(sent.Last() is ReadJobOutputCommand { SessionId: "many", Cursor: 0 }, "Missing tray output request");
    model.Apply(new JobOutputEvent { Sequence = 12, RequestId = sent.Last().RequestId, SessionId = "many", Job = job, OutputDelta = "abc" });
    Frame();
    clock.Advance(TimeSpan.FromSeconds(2));
    Check(sent.Last() is ReadJobOutputCommand { Cursor: 3 }, "Tray polling lost the job cursor");
    model.Apply(new JobOutputEvent { Sequence = 13, RequestId = sent.Last().RequestId, SessionId = "many",
        Job = job with { NextCursor = 6 }, OutputDelta = "def" });
    model.Apply(listing with { Sequence = 14, RequestId = sent.OfType<ListJobsCommand>().Last().RequestId,
        Jobs = [job with { NextCursor = 6 }] });
    Frame();
    Check(HasText("abcdef"), "Live tray failed to append output");
    Press("tray-stop");
    Press("tray-cancel");
    Check(!sent.OfType<StopJobCommand>().Any(), "Cancelled stop reached the engine");
    Press("tray-stop");
    Press("tray-confirm");
    Check(sent.Last() is StopJobCommand { SessionId: "many", JobId: "background" }, "Wrong tray stop target");
    Press("tray-toggle");
    var before = sent.Count;
    clock.Advance(TimeSpan.FromSeconds(3));
    Check(sent.Count == before, "Collapsed task tray kept polling");
    host.Root.Unmount();
    host.Root.Clock = original;
}
CheckDecisionCards();
var workspace = new ConversationWorkspace("/workspace");
var commands = new List<ClientCommand>();
workspace.Requested += commands.Add;
host.Mount(app.CreateWorkspaceView(workspace));
Frame();
bool ToggleLabel(string value) => Elements(host.Root.RootElement).Any(e =>
    (e.HasClass("workspace-toggle-dock") || e.HasClass("workspace-toggle-sidebar")) && e.GetAttribute("aria-label") == value);

app.AttachMenuBar(platform.GetService<NativeMenuBar>()!);
Check(appMenu.FindItem("视图/命令面板")?.Gesture == "Meta+K" &&
    appMenu.FindItem("文件/打开工作区…")?.Gesture == "Meta+O" && !appMenu.InvokeItem("文件/新会话"),
    "Missing application menu or new session enabled while disconnected");
void InvokeMenu(string path)
{
    Check(appMenu.InvokeItem(path), "Unavailable menu command " + path);
    Frame();
}
var previousClock = host.Root.Clock;
var monitorClock = new ManualUIClock();
host.Root.Clock = monitorClock;
workspace.ConfigureConnection(true, "已连接");
Frame();
AwaitText("监控中 · 已核实 7 · 不匹配 2 · 未判定 1");
Heartbeat(42, 100, true);
monitorClock.Advance(TimeSpan.FromSeconds(30));
AwaitText("监控心跳失效");
Heartbeat(42, 0, false);
monitorClock.Advance(TimeSpan.FromSeconds(30));
AwaitText("日常评价未启用");
Heartbeat(99, 0, true);
monitorClock.Advance(TimeSpan.FromSeconds(30));
AwaitText("监控心跳失效");
File.WriteAllText(heartbeat, "{");
monitorClock.Advance(TimeSpan.FromSeconds(30));
AwaitText("监控状态未知");
Heartbeat(42, 0, true);
host.Root.Clock = previousClock;
monitorClock.Advance(TimeSpan.FromSeconds(30));
AwaitText("监控中 · 已核实 7");
workspace.Apply(new SessionListedEvent
{
    Sequence = 10, RequestId = commands.OfType<ListSessionsCommand>().Last().RequestId,
    Sessions = [new("first", "第一会话", "/workspace", DateTimeOffset.Now.AddMinutes(1), 0, false),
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
var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
void Shortcut(PhysicalKey key, KeyModifiers modifiers)
{
    window.TypeKey(key, modifiers);
    Frame();
}
bool FileFindOpen() => Elements(host.Root.RootElement).Any(e => e.GetAttribute("data-slot") == "arc-code-editor-find");
CodeEditor FileEditor() => Elements(Find(e => e.HasClass("dock-file-editor"))).SelectMany(Owners).OfType<CodeEditor>().First();
Press("dock-source");
Check(FileEditor().IsReadOnly, "Markdown source should start read-only");
var wideEditor = FileEditor();
Check(PaneWidth("dock-files") >= 520 && wideEditor.ShowMinimap && wideEditor.StickyScroll &&
    wideEditor.StickyScrollMaxLineCount == 4, $"Wide editor options missing at {PaneWidth("dock-files")}");
window.Resize(new Size(1100, 900), 1);
Frame();
Frame();
Check(PaneWidth("dock-files") < 520 && !FileEditor().ShowMinimap && FileEditor().StickyScroll,
    $"Narrow editor still shows minimap at {PaneWidth("dock-files")}");
window.Resize(options.Size, 1);
Frame();
Frame();
Check(ReferenceEquals(wideEditor, FileEditor()) && FileEditor().ShowMinimap, "Resize replaced editor or lost minimap");
Press("dock-wrap");
CheckCompactDock("dock-files", "dock-file-editor", "dock-close-file", "dock-find", "dock-wrap", "dock-save-as");
Check(FileEditor() is { WordWrap: true, IsReadOnly: true }, "Split lost wrap or read-only source mode");
Press("dock-wrap");
Check(!FileEditor().WordWrap, "Word wrap stayed on");
Press("dock-find");
Check(FileFindOpen(), "Arc find overlay did not open");
window.TypeText("测试");
Frame();
Check(Elements(Find(e => e.GetAttribute("data-slot") == "arc-code-editor-find"))
    .Any(e => e.TextContent == "1 of 1"), "Find did not match Markdown source");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
Check(!FileFindOpen() && workspace.File != null, "Escape closed file instead of find");
Press("dock-source");
Check(!Elements(host.Root.RootElement).Any(e => e.HasClass("dock-file-editor")), "Source did not return to Markdown");
workspace.Current!.Draft = "请查看";
Press("dock-mention-file");
Check(workspace.Current.Draft == "请查看 @README.md ", "File reference replaced existing text");
window.TypeText("内容");
Frame();
Check(workspace.Current.Draft.Contains("内容"), "File reference did not focus input");
Elements(host.Root.RootElement).SelectMany(Owners).OfType<ChatComposer>().First().SetText("");
Frame();
Press("dock-edit-file");
workspace.FileDraft = "未保存";
Frame();
Press("dock-edit-file");
Check(FileEditor().IsReadOnly && workspace.CanSave, "Read-only lost dirty draft");
FileEditor().FocusEditor();
window.TypeText("X");
Frame();
Check(workspace.FileDraft == "未保存", "Read-only accepted edits");
Press("dock-source");
Check(Elements(Find(e => e.Id == "dock-files")).SelectMany(Owners).OfType<Markdown>().Any(m => m.Text == "未保存") && workspace.CanSave, "Markdown preview ignored dirty draft");
Press("dock-copy-all");
Check(host.Root.Input.Clipboard?.GetTextAsync().GetAwaiter().GetResult() == "未保存", "Copy ignored draft");
var picker = platform.HeadlessStorageProvider;
var writesBefore = commands.OfType<WriteFileCommand>().Count();
picker.EnqueueSaveFile(null);
Press("dock-save-as");
Check(picker.SaveFileRequests.Last().SuggestedFileName == "README.md" && workspace.CanSave, "Save As cancellation lost draft");
var savedCopy = picker.CreateFile("copy.md", "longer previous content");
picker.EnqueueSaveFile(savedCopy);
Press("dock-save-as");
Check(System.Text.Encoding.UTF8.GetString(savedCopy.ReadAllBytes()) == "未保存" && workspace.CanSave &&
    commands.OfType<WriteFileCommand>().Count() == writesBefore, "Save As changed original or wrote stale content");
Press("dock-edit-file");
Check(!FileEditor().IsReadOnly, "Could not resume editing after preview");
Press("dock-close-file");
Check(workspace.FileDraft == "未保存" && HasText("此操作无法撤销"), "Dirty file closed without confirmation");
Press("dock-keep-editing");
Check(workspace.FileDraft == "未保存" && !HasText("此操作无法撤销"), "Cancel discard lost draft");
Check(!appMenu.InvokeItem("文件/新会话") && !appMenu.InvokeItem("文件/打开工作区…"), "Menu bypassed dirty file guard");
PaletteSearch("new chat");
Check(HasText("没有匹配的命令"), "Palette offered new session with dirty file");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
Check(workspace.FileDraft == "未保存" && workspace.File != null, "Palette Escape leaked to file editor");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
Shortcut(PhysicalKey.KeyP, primary);
Shortcut(PhysicalKey.KeyN, primary);
Check(workspace.FileDraft == "未保存" && !workspace.Opening, "Shortcut discarded file edits");
workspace.FileDraft = "# 测试文档";
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
Check(workspace.File is null, "Escape did not close file preview");
workspace.Apply(new FileReadEvent { Sequence = 14, RequestId = read.RequestId, Path = read.Path, TextContent = "旧响应" });
Check(workspace.File is null, "A closed preview accepted a late response");

var dropFolder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(sandbox.Settings)!, "附件")).FullName;
var dropFile = Path.Combine(dropFolder, "测试 文件.md");
var pickedFile = Path.Combine(dropFolder, "pick.txt");
File.WriteAllText(dropFile, "# input");
File.WriteAllText(pickedFile, "picked");
var sourceFile = HeadlessStorageFile.FromTempPath(dropFile);
var transfer = new DataTransfer { Files = [sourceFile, sourceFile, HeadlessStorageFile.FromTempPath(dropFile + ".missing")] };
var sidebarPoint = new Point(80, 55);
var dockPoint = new Point(1150, 240);
var middle = new Point(480, 350);
Check(window.SendDragEnter(new DataTransfer { Text = dropFile }, sidebarPoint) == DragDropEffects.None,
    "Plain text was accepted as a path");
window.SendDragLeave();
Check(window.SendDragEnter(transfer, sidebarPoint, DragDropEffects.Move) == DragDropEffects.None, "Accepted destructive move");
window.SendDragLeave();
Check(window.SendDragEnter(transfer, sidebarPoint) == DragDropEffects.Copy, "Sidebar did not accept file drag");
Frame();
Check(HasText("松开即可") && window.SendDragOver(transfer, dockPoint) == DragDropEffects.Copy, "Missing cross-column drag feedback");
Frame();
Check(HasText("松开即可"), "Dock lost drag prompt");
window.SendDragLeave();
Frame();
Check(!HasText("松开即可") && workspace.Current!.DraftAttachments.Count == 0, "Cancelled drag changed draft");
var uriOnly = new DataTransfer();
uriOnly.Custom["text/uri-list"] = System.Text.Encoding.UTF8.GetBytes(
    $"# comment\r\nhttps://example.test/a\r\nfile:///\r\n{new Uri(dropFile).AbsoluteUri}\r\n");
Check(window.SendDragEnter(uriOnly, middle) == DragDropEffects.Copy &&
    window.SendDrop(uriOnly, middle) == DragDropEffects.Copy, "URI-list only drop rejected");
Frame();
Check(workspace.Current!.DraftAttachments.SequenceEqual([dropFile]), "URI-list path or filtering failed");
Press("attachment-remove");
var x11Offer = new DataTransfer();
x11Offer.Custom["text/uri-list"] = [];
Check(window.SendDragEnter(x11Offer, middle) == DragDropEffects.Copy, "X11 format-only offer refused");
Frame();
var promptBounds = Find(e => e.HasClass("attachment-overlay")).GetBoundingClientRect();
Check(promptBounds.Width >= options.Size.Width - 24 && promptBounds.Height >= options.Size.Height - 24,
    $"Attachment overlay did not cover the window: {promptBounds}");
Check(window.SendDrop(transfer, dockPoint) == DragDropEffects.Copy, "Dock drop rejected");
Frame();
Check(!HasText("松开即可") && HasText("跳过 1 个重复项") && HasText("1 个项目没有可用") &&
    workspace.Current!.DraftAttachments.SequenceEqual([dropFile]), "Dropped paths not validated or deduplicated");
window.TypeText("草稿");
Frame();
Check(workspace.Current!.Draft == "草稿", "Drop did not focus the composer");
platform.HeadlessStorageProvider.EnqueueOpenFiles();
Press("attachment-pick");
Frame();
Check(workspace.Current.Draft == "草稿" && workspace.Current.DraftAttachments.SequenceEqual([dropFile]),
    "Cancelling the file picker changed the draft");
platform.HeadlessStorageProvider.EnqueueOpenFiles(HeadlessStorageFile.FromTempPath(pickedFile), sourceFile,
    new HeadlessStorageFile("memory.txt", "no path"));
Press("attachment-pick");
Frame();
Check(HasText("1 个项目没有可用") && workspace.Current.DraftAttachments.SequenceEqual([dropFile, pickedFile]), "Multi-file picker lost or duplicated paths");
Check(host.Root.FocusManager.FocusedElement is InputElement pickerInput &&
    Owners(pickerInput).OfType<ChatComposer>().Any(), "Picker did not restore composer focus");
window.HeadlessTextInput.Compose("pin");
Frame();
Check(host.Root.FocusManager.FocusedElement is InputElement { IsComposing: true }, "Composer IME missing");
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
Frame();
Check(!commands.OfType<StartTurnCommand>().Any(), "IME Enter sent an incomplete message");
window.HeadlessTextInput.CancelComposition();
Frame();
Press("attachment-remove");
Check(workspace.Current.DraftAttachments.SequenceEqual([pickedFile]), "Wrong attachment removed");
var folderTransfer = new DataTransfer { Uris = [new Uri(dropFolder), new Uri("https://example.org")] };
var waylandOffer = new DataTransfer { Uris = [new Uri("file:///")] };
Check(window.SendDragEnter(waylandOffer, dockPoint) == DragDropEffects.Copy &&
    window.SendDrop(waylandOffer, dockPoint) == DragDropEffects.None, "Wayland placeholder imported as root");
Check(window.SendDragEnter(waylandOffer, dockPoint) == DragDropEffects.Copy, "Wayland format offer refused");
Check(window.SendDrop(folderTransfer, middle) == DragDropEffects.Copy, "Local directory URI rejected");
Frame();
var composer = Elements(host.Root.RootElement).SelectMany(Owners).OfType<ChatComposer>().First();
File.Delete(pickedFile);
composer.SetText("保留草稿");
Frame();
composer.Send();
Frame();
Check(HasText("附件已移动") && workspace.Current.Draft == "保留草稿", "Missing attachment discarded draft");
File.WriteAllText(pickedFile, "restored");
composer.SetText("/compact");
Frame();
composer.Send();
Frame();
Check(workspace.Current.Draft == "/compact" && workspace.Current.DraftAttachments.Count == 2 &&
    !commands.OfType<StartTurnCommand>().Any(), "Compact consumed attachments");
Press("compact-dismiss");
composer.SetText("检查计划和工作区");
Frame();
var composerRoot = Find(e => e.GetAttribute("data-slot") == "arc-chat-composer");
Click(Elements(composerRoot).First(e => e.Tag == "button" && e.GetAttribute("aria-label") == "发送"));
var start = commands.OfType<StartTurnCommand>().Single();
Check(start.Input == "检查计划和工作区" && start.SessionId == "first", "Composer did not send the correct turn command");
Check(start.Attachments?.SequenceEqual([pickedFile, dropFolder]) == true && workspace.Current.DraftAttachments.Count == 0,
    "Composer did not send and clear attachments");
Check(window.SendDragEnter(transfer, middle) == DragDropEffects.None, "Running turn accepted a file");
Frame();
Check(HasText("暂时无法添加附件") && window.SendDrop(transfer, middle) == DragDropEffects.None, "Running drag feedback missing");
Frame();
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
Reply(new UsageReportedEvent { Sequence = 18, SessionId = "first", TurnId = "turn-1", InputTokens = 23,
    OutputTokens = 10, CacheReadTokens = 5, EstimatedContextTokens = 80, ContextWindowTokens = 200,
    WindowRatio = 0.4, CumulativeInputTokens = 150, CumulativeOutputTokens = 35 });
Check(HasText("用量 33 tok"), "Turn usage fallback missing");
Press("turn-usage");
Check(HasText("缓存读取 5") && HasText("输入 23"), "Turn token breakdown missing");
Press("turn-usage");
Press("session-usage");
Check(HasText("累计输入 150") && HasText("估算上下文 80"), "Context estimate confused with measured usage");
Press("usage-close");
Check(!HasText("累计输入 150") && Find(e => e.HasClass("session-usage")).GetAttribute("aria-expanded") == "false",
    "Usage details remained open after dismissal");
Check(answerMarkdown.IsDocumentReady, "Assistant Markdown did not render the latest streaming payload");
Check(!appMenu.InvokeItem("编辑/清空当前消息流"), "Menu allowed clearing while running");
Check(!workspace.Compact(null), "Running turn allowed compaction");
void QueueText(string value)
{
    composer.SetText(value);
    Frame();
    Click(Find(e => e.Tag == "button" && e.GetAttribute("aria-label") == "加入队列"));
}
void BeginQueued(string turn) => Reply(new TurnStartedEvent { Sequence = 19, SessionId = "first", TurnId = turn });
void FinishQueued(string turn, TurnStatus status = TurnStatus.Completed) =>
    Reply(new TurnCompletedEvent { Sequence = 19, SessionId = "first", TurnId = turn, Status = status });
composer.FocusInput();
window.TypeText("撤掉这条");
Frame();
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
Check(HasText("撤掉这条") && workspace.Current!.Queued.Count == 1, "Enter did not enqueue a follow-up");
window.SendDragEnter(transfer, middle);
Check(window.SendDrop(transfer, middle) == DragDropEffects.Copy, "Running composer refused attachment");
Frame();
QueueText("/settings");
Check(workspace.Current!.Queued.Count == 1 && workspace.Current.Draft == "/settings" &&
    HasText("队列清空后再执行"), "Local command was queued or discarded");
QueueText("第一条追加");
QueueText("第二条追加");
Press("queue-cancel");
Check(workspace.Current!.Queued.Select(q => q.Text).SequenceEqual(["第一条追加", "第二条追加"]) &&
    !HasText("撤掉这条") && commands.OfType<StartTurnCommand>().Count() == 1 &&
    !commands.OfType<CancelTurnCommand>().Any(), "Queue cancelled the wrong item or interrupted a turn");
Click(Find(e => e.HasClass("conversation-stop")));
Check(commands.OfType<CancelTurnCommand>().Single().SessionId == "first", "Stop targeted the wrong session");
workspace.Apply(new TurnCompletedEvent { Sequence = 19, SessionId = "first", TurnId = "turn-1", Status = TurnStatus.Cancelled });
Frame();
Check(HasText("队列已暂停") && commands.OfType<StartTurnCommand>().Count() == 1, "Stop auto-ran the next item");
Press("queue-resume");
Check(commands.Last() is StartTurnCommand { Input: "第一条追加", Attachments: [var queuedPath] } &&
    queuedPath == dropFile, "Queue lost attachment snapshot");
BeginQueued("queue-a");
QueueText("第三条追加");
composer.SetText("尚未发送的编辑");
Frame();
FinishQueued("turn-1");
Check(workspace.Current.Running && workspace.Current.Queued.Count == 2, "Stale completion drained the queue");
FinishQueued("queue-a");
var secondQueued = commands.OfType<StartTurnCommand>().Last();
Check(secondQueued.Input == "第二条追加" && secondQueued.Attachments == null && workspace.Current.Queued.Count == 1,
    "FIFO dispatch failed");
workspace.TransportFailed(secondQueued, "队列发送失败");
Frame();
Check(HasText("队列发送失败") && workspace.Current.Queued.Count == 2 && workspace.Current.Draft == "尚未发送的编辑",
    "Failed dispatch overwrote another draft");
Press("queue-resume");
Check(commands.Last() is StartTurnCommand { Input: "第二条追加" }, "Retry skipped rejected message");
BeginQueued("queue-b");
Press("queue-interrupt");
Check(commands.Last() is CancelTurnCommand { SessionId: "first" } && workspace.Current.Queued.Count == 2,
    "Interrupt sent before cancellation was acknowledged");
FinishQueued("queue-b", TurnStatus.Cancelled);
Check(commands.OfType<StartTurnCommand>().Last().Input == "尚未发送的编辑", "Interrupt did not take priority");
BeginQueued("queue-c");
FinishQueued("queue-c");
Check(commands.OfType<StartTurnCommand>().Last().Input == "第三条追加", "Remaining queue order changed");
BeginQueued("queue-d");
QueueText("失败暂停检查");
FinishQueued("queue-d", TurnStatus.Failed);
Check(HasText("队列已暂停") && !workspace.Current.Running, "Failed turn auto-ran pending work");
Press("queue-cancel");
Check(workspace.Current.Queued.Count == 0 && !HasText("队列已暂停"), "Last cancellation left queue UI behind");
Tab("plan");
Check(HasText("检查方案") && HasText("已完成 0 / 1"), "Plan progress did not match the current session");
window.Resize(new Size(1024, 480), 1);
Frame();
var planPanel = Find(e => e.Id == "dock-plan").GetBoundingClientRect();
var stepText = Find(e => e.TextContent == "检查方案").GetBoundingClientRect();
Check(stepText.Width > 0 && stepText.Left >= planPanel.Left && stepText.Right <= planPanel.Right + 1,
    $"Plan text escaped narrow Dock: {stepText} in {planPanel}");
window.Resize(options.Size, 1);
Frame();
var delivery = new WorkspaceChangedEvent
{
    Sequence = 20, SessionId = "first", Diff = "改动摘要", HasChanges = true,
    Files = [new("changes.txt", WorkspaceFileChangeKind.Modified, 1, 2, UnifiedDiff: "+hello"),
        new("logic.cs", WorkspaceFileChangeKind.Modified, 50, 55, 2, 2,
            UnifiedDiff: "@@ -1 +1 @@\n-old\n+new", BeforeText: "old\r\n" + string.Concat(Enumerable.Repeat("same\r\n", 18)) + "y",
            AfterText: "new\n" + string.Concat(Enumerable.Repeat("same\n", 18)) + "z"),
        new("archive.bin", WorkspaceFileChangeKind.Deleted, 456, null, IsBinary: true),
        new("huge.txt", WorkspaceFileChangeKind.Modified, 45, 98, UnifiedDiff: "+partial", Truncated: "只显示部分改动")],
};
workspace.Apply(delivery);
Frame();
Element DeliveryItem(string path) => Find(e => e.GetAttribute("data-delivery") == path);
void DeliveryAction(string path, string action) =>
    Click(Elements(DeliveryItem(path)).First(e => e.HasClass("delivery-" + action)));
bool HasDelivery() => Elements(host.Root.RootElement).Any(e => e.HasClass("delivery-dismiss"));
bool DeliveryExpanded(string path) => Elements(DeliveryItem(path)).Any(e => e.HasClass("delivery-patch"));
Check(HasText("本回合交付 4 个文件（+2 / -2）") && HasText("只显示部分改动") &&
    !Elements(DeliveryItem("archive.bin")).Any(e => e.HasClass("delivery-preview") || e.HasClass("delivery-toggle") ||
        e.HasClass("delivery-compare")), "Delivery summary, truncation or deleted binary actions incorrect");
window.Resize(new Size(640, 480), 1);
Frame();
CheckActionBounds(640, 480, "delivery-dismiss", "delivery-toggle");
DeliveryAction("changes.txt", "toggle");
Frame();
CheckHistorySpace();
var patchBounds = Find(e => e.HasClass("delivery-patch")).GetBoundingClientRect();
var extrasBounds = Find(e => e.HasClass("session-extras")).GetBoundingClientRect();
Check(patchBounds.Top >= extrasBounds.Top - 1 && patchBounds.Bottom <= extrasBounds.Bottom + 1,
    $"Expanded patch {patchBounds} hidden in {extrasBounds}");
window.Resize(options.Size, 1);
Frame();
DeliveryAction("changes.txt", "toggle");
DeliveryAction("logic.cs", "toggle");
Check(HasText("-old") && HasText("+new") && HasText("@@ -1 +1 @@") && workspace.Current!.Diff == null,
    "Inline delivery patch missing or opened Dock");
DeliveryAction("changes.txt", "toggle");
Check(DeliveryExpanded("logic.cs") && DeliveryExpanded("changes.txt"), "Expanding a file closed its sibling");
DeliveryAction("changes.txt", "toggle");
Check(!DeliveryExpanded("changes.txt") && DeliveryExpanded("logic.cs"), "Collapse changed another patch");
DeliveryAction("logic.cs", "compare");
Check(workspace.Current!.Diff?.Path == "logic.cs" && Find(e => e.HasClass("dock-diff-editor")).IsAttached,
    "Compare did not open Dock diff");
Press("delivery-dismiss");
Check(!HasDelivery() && workspace.Current.Diff?.Path == "logic.cs" && workspace.Current.Changes == delivery,
    "Dismissing the card cleared the Dock");
workspace.Apply(delivery with { SessionId = "second", Sequence = 21 });
Frame();
Check(!HasDelivery(), "Another session revived dismissed card");
workspace.Apply(delivery with { Sequence = 22 });
Frame();
Check(HasDelivery() && !DeliveryExpanded("logic.cs"), "Next delivery kept dismissed or expanded state");
DeliveryAction("changes.txt", "preview");
Check(commands.Last() is ReadFileCommand { Path: "changes.txt" }, "Delivery preview path incorrect");
Reply(new FileReadEvent { Sequence = 22, RequestId = commands.Last().RequestId, Path = "changes.txt", TextContent = "hello" });
Press("dock-edit-file");
workspace.FileDraft = "卡片预览不可覆盖草稿";
Frame();
var beforeDeliveryPreview = commands.Count;
DeliveryAction("logic.cs", "preview");
Check(commands.Count == beforeDeliveryPreview && workspace.FileDraft == "卡片预览不可覆盖草稿",
    "Delivery preview bypassed dirty file guard");
Press("dock-close-file");
Press("dock-discard-file");
Press("delivery-dismiss");
Press("session-deliverables");
void OpenChange(string name) => Click(Find(e => e.HasClass("dock-diff-file") && e.TextContent?.Contains(name) == true));
OpenChange("logic.cs");
DiffEditor MountedDiff() => Owners(Find(e => e.HasClass("dock-diff-editor"))).OfType<DiffEditor>().First();
Check(MountedDiff() is { IsReadOnly: true, RenderSideBySide: false, HideUnchangedRegions: true, LanguageId: "csharp" } &&
    MountedDiff().OriginalText.StartsWith("old") && MountedDiff().ModifiedText.StartsWith("new") &&
    Find(e => e.HasClass("dock-diff-editor")).GetBoundingClientRect().Height > 180, "Read-only inline diff missing");
CheckCompactDock("dock-changes", "dock-diff-editor", "diff-back", "diff-layout", "diff-next", "diff-patch");
Press("diff-layout");
Press("diff-collapse");
Check(MountedDiff() is { RenderSideBySide: true, HideUnchangedRegions: false }, "Side-by-side or folding failed");
CodeEditor ModifiedEditor() => Elements(Find(e => e.HasClass("dock-diff-editor")))
    .SelectMany(Owners).OfType<CodeEditor>().First(e => e.Text.StartsWith("new", StringComparison.Ordinal));
Press("diff-next");
Check(ModifiedEditor().GetPosition()?.LineNumber == 20, "Next did not reveal the second hunk");
Press("diff-previous");
Check(ModifiedEditor().GetPosition()?.LineNumber == 1, "Previous did not reveal the first hunk");
Press("diff-copy");
Check(host.Root.Input.Clipboard?.GetTextAsync().GetAwaiter().GetResult() == "@@ -1 +1 @@\n-old\n+new",
    "Copy patch changed the unified diff");
Press("diff-patch");
Press("dock-split");
Check(HasText("-old") && HasText("+new") && Find(e => e.HasClass("patch-header")).IsAttached, "Patch view lost hunks");
Press("dock-split");
Press("diff-patch");
Check(MountedDiff() is { RenderSideBySide: true, HideUnchangedRegions: false }, "Split lost Diff layout or folding");
Press("diff-back");
OpenChange("archive.bin");
Check(HasText("二进制文件") && !Elements(host.Root.RootElement).Any(e => e.HasClass("preview-diff") ||
    e.HasClass("diff-editor-open") || e.HasClass("dock-diff-editor")), "Deleted binary offered file actions");
Press("diff-back");
OpenChange("huge.txt");
Check(HasText("只显示部分改动") && HasText("+partial"), "Partial patch hid truncation");
Press("diff-back");
Click(Find(e => e.HasClass("dock-diff-file")));
Check(HasText("+hello"), "The native Dock changes pane did not open the file diff");
Press("preview-diff");
Check(commands.Last() is ReadFileCommand { Path: "changes.txt", Workspace: "/workspace" }, $"Preview path mismatch {commands.Last()}");
Reply(new FileReadEvent { Sequence = 20, RequestId = commands.Last().RequestId, Path = "changes.txt", TextContent = "hello" });
Press("dock-edit-file");
workspace.FileDraft = "保留草稿";
Frame();
var readCount = commands.OfType<ReadFileCommand>().Count();
workspace.PreviewChange(workspace.Current!.Changes!.Files!.First());
Check(commands.OfType<ReadFileCommand>().Count() == readCount && workspace.FileDraft == "保留草稿", "Jump overwrote dirty file");
Press("dock-close-file");
Press("dock-discard-file");
Check(workspace.File == null && workspace.FileDraft == "", "Confirmed discard left stale text");
Tab("plan");
window.SendDragEnter(transfer, sidebarPoint);
window.SendDrop(transfer, sidebarPoint);
Frame();
Press("attachment-send");
Check(commands.Last() is StartTurnCommand { Input: "", Attachments: [var only] } && only == dropFile,
    "Attachment-only turn was not submitted");
workspace.TransportFailed(commands.Last(), "文件发送失败");
Frame();
Check(workspace.Current.DraftAttachments.SequenceEqual([dropFile]), "Rejected turn lost attachments");
BeginQueued("queue-isolation");
QueueText("仅第一会话排队");
FinishQueued("queue-isolation", TurnStatus.Cancelled);
window.SendDragEnter(transfer, middle);
window.SendDrop(transfer, middle);
Frame();
var beforeClear = commands.Count;
InvokeMenu("编辑/清空当前消息流");
Check(workspace.Current!.Items.Count == 0 && commands.Count == beforeClear && !appMenu.InvokeItem("编辑/清空当前消息流"),
    "Clear must only reset visible items");
Check(workspace.Compact("仅限第一会话"), "Could not compact idle session");
var backgroundCompact = (CompactSessionCommand)commands.Last();
var opensBeforePalette = commands.OfType<OpenSessionCommand>().Count();
PaletteSearch("第二会话");
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
Check(commands.OfType<OpenSessionCommand>().Count() == opensBeforePalette + 1 &&
    commands.OfType<OpenSessionCommand>().Last().SessionId == "second", "Palette selected wrong session or executed twice");
var secondOpen = commands.OfType<OpenSessionCommand>().Last();
workspace.Apply(OpenReply(secondOpen, "第二会话", "/second", 21));
Frame();
Check(HasDelivery(), "Dismissal leaked into the second session");
DeliveryAction("changes.txt", "toggle");
workspace.Apply(delivery with { Sequence = 23, SessionId = "second", Files = [delivery.Files![1]] });
Frame();
Check(HasText("本回合交付 1 个文件") && !DeliveryExpanded("logic.cs"), "New delivery inherited stale files or expansion");
workspace.Apply(delivery with { Sequence = 24, SessionId = "second", HasChanges = false, Diff = "", Files = null });
Frame();
Check(!HasDelivery(), "Empty change set retained a stale card");
Check(workspace.Current!.Queued.Count == 0 && !HasText("仅第一会话排队"), "Queue leaked across sessions");
Check(workspace.Current!.DraftAttachments.Count == 0 && !HasText(Path.GetFileName(dropFile)), "Attachments leaked between sessions");
Check(!HasText("会话用量") && !HasText("用量 33 tok"), "Usage leaked across sessions");
Check(!HasText("检查方案") && workspace.Current?.Id == "second", "The second session inherited the first plan");
Reply(new SessionCompactedEvent { Sequence = 21, RequestId = backgroundCompact.RequestId, SessionId = "first",
    Diagnostic = "第一会话无需压缩" });
Check(workspace.CanCompose && !HasText("第一会话无需压缩"), "Inactive compact leaked into the current session");
Tab("context");
SelectSession("第一会话");
var reopen = commands.OfType<OpenSessionCommand>().Last();
workspace.Apply(OpenReply(reopen, "第一会话", "/workspace", 22) with
{
    LatestUsage = new UsageReportedEvent { Sequence = 22, SessionId = "first", TurnId = "turn-1", OutputTokens = 3 },
    TurnUsages = [new("turn-1", "test", 20, 9, TotalTokens: 35)],
    Snapshot = new("first", "第一会话", "/workspace", 22,
        [new("turn-1", now, TurnStatus.Cancelled, [new AssistantMessageItem { Id = "restored", At = now, Text = "回复" }, new PlanItem
        {
            Id = "plan", At = now, Steps = [new("检查方案", "in_progress", "high")],
        }])], false, "Test"),
});
Frame();
Check(!HasDelivery() && workspace.Current!.DeliverablesDismissed, "Reopen revived dismissed card");
Check(HasText("用量 35 tok"), "Reopen failed to restore exact provider total");
Check(Find(e => e.Id == "dock-plan").IsAttached && HasText("检查方案"), "Dock selection was lost on returning to the first session");
Check(HasText("仅第一会话排队") && workspace.Current!.Queued.Count == 1, "Paused queue lost on return");
File.Delete(dropFile);
Press("queue-resume");
Check(HasText("队首附件已移动") && !workspace.Current!.Running, "Missing queued file did not pause dispatch");
File.WriteAllText(dropFile, "# restored");
Press("queue-cancel");
Check(workspace.Current!.DraftAttachments.SequenceEqual([dropFile]) && HasText(Path.GetFileName(dropFile)), "Attachments lost on session switch");
Press("attachment-remove");
Check(HasText("第一会话无需压缩"), "Inactive compact result did not return with its session");
Press("compact-dismiss");
Tab("terminal");
CheckCompactDock("dock-terminal", "terminal-surface", "dock-start-terminal");
Check(Find(e => e.Id == "dock-terminal").IsAttached && HasText("启动终端"), "Terminal tab did not mount");
Click(Find(e => e.HasClass("workspace-toggle-dock")));
Check(ToggleLabel("显示右栏"), "Dock did not collapse");
Click(Find(e => e.HasClass("workspace-toggle-dock")));
Check(ToggleLabel("隐藏右栏") && HasText("启动终端"), "Dock did not restore the terminal tab");
Tab("browser");
CheckCompactDock("dock-browser", null, "browser-back", "browser-forward", "browser-reload", "dock-browser-go");
Click(Find(e => e.Id == "dock-browser-address"));
window.TypeText("file:///private");
Frame();
Click(Find(e => e.HasClass("dock-browser-go")));
Check(HasText("请输入完整的 HTTP 或 HTTPS 地址"), "Browser accepted a URL outside its supported schemes");
Check(errors.Count == 0, string.Join(Environment.NewLine, errors));
void Press(string css) => Click(Find(e => e.HasClass(css)));
void Fill(string id, string value)
{
    var input = Find(e => e.Id == id);
    // Dialog focus restoration can reveal its trigger after the initial scroll.
    // Re-resolve the live input and viewport before dispatching a single click.
    var timer = System.Diagnostics.Stopwatch.StartNew();
    while (input.GetScrollContainer() is { Element: { } owner } scroll)
    {
        var rect = input.GetBoundingClientRect();
        var viewport = owner.GetBoundingClientRect();
        var center = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        if (rect.Top >= viewport.Top && rect.Bottom <= viewport.Bottom &&
            host.Root.Input.HitTester?.HitTest(center) == input) break;
        Check(timer.Elapsed < TimeSpan.FromSeconds(2),
            $"Input #{id} not reachable at {rect} in {viewport}, offset={scroll.OffsetY}");
        _ = scroll.ScrollTo(0, scroll.OffsetY + center.Y - viewport.Y - viewport.Height / 2, ScrollAnimation.Instant);
        Thread.Sleep(5);
        Frame();
        input = Find(e => e.Id == id);
    }
    Click(input);
    Check(host.Root.FocusManager.FocusedElement == input, $"Input #{id} did not receive focus");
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
Check(Elements(Find(e => e.HasClass("dg-admin-header"))).Any(e => e.HasClass("admin-open-config")) &&
    Find(e => e.HasClass("admin-Providers")).GetAttribute("aria-current") == "page", "Missing provider header or navigation state");
Check(HasText("测试服务") && HasText("密钥来源 · 本地配置") && HasText("上下文 128000 · 最大输出 8192"),
    "Saved provider, credential source or token limits missing");
Fill("provider-model", "model-next");
Press("provider-save");
var save = commands.OfType<UpdateProviderConfigCommand>().Single();
Check(save.Model == "model-next" && save.ProviderId == "test" && save.ApiKey is null && !save.ClearApiKey,
    "Editing a provider changed the stored key or lost the model");
Reply(new ProviderConfigEvent { Sequence = 24, RequestId = save.RequestId, Config = config, Error = "地址不可用" });
Check(HasText("地址不可用"), "Provider error missing");
Element Notice() => Find(e => e.GetAttribute("data-slot") == "arc-toast");
Click(Elements(Notice()).Single(e => e.IsFocusable));
Check(!Elements(host.Root.RootElement).Any(e => e.GetAttribute("data-slot") == "arc-toast"), "Dismissed toast still visible");
Press("provider-save");
var retrySave = commands.OfType<UpdateProviderConfigCommand>().Last();
Check(retrySave.Model == "model-next", "Failed save lost edits");
var originalClock = host.Root.Clock;
var noticeClock = new ManualUIClock();
host.Root.Clock = noticeClock;
Reply(new ProviderConfigEvent { Sequence = 25, RequestId = retrySave.RequestId, Saved = true, Config = config });
Check(Notice().TextContent?.Contains("已保存") == true, "Provider update was not acknowledged");
Check(Find(e => e.GetAttribute("data-slot") == "arc-toast-stack").GetAttribute("data-paused") == "false",
    "New notification inherited hover from the dismissed card");
noticeClock.Advance(TimeSpan.FromSeconds(5));
Frame();
host.Root.Clock = originalClock;
Check(!Elements(host.Root.RootElement).Any(e => e.GetAttribute("data-slot") == "arc-toast"), "Completed status did not expire");
CheckProviderEditor();
void CheckProviderEditor()
{
    Press("provider-new");
    Fill("provider-name", "自定义测试");
    Fill("provider-url", "https://models.example.test/v1");
    Fill("provider-key", "test-secret");
    Press("retry-always");
    Check(HasText("包括认证失败"), "Missing retry cost warning");
    Press("provider-fetch");
    var fetch = commands.OfType<FetchProviderModelsCommand>().Last();
    Check(fetch.BaseUrl == "https://models.example.test/v1" && fetch.ApiKey == "test-secret", "Fetch lost endpoint or draft credential");
    var levels = new Dictionary<string, string> { ["high"] = "strong" };
    Reply(new ProviderModelsFetchedEvent { RequestId = fetch.RequestId, Sequence = 25,
        Models = [new("alpha", ReasoningEfforts: levels), new("ALPHA"), new("beta")] });
    Check(HasText("获取到的模型（2）"), "Fetch did not deduplicate model IDs");
    Press("candidate-0");
    Press("candidate-1");
    window.Resize(new Size(640, 480), 1);
    Frame();
    Press("model-edit-0");
    CheckResultVisible("model-form", headerOnly: true);
    window.Resize(options.Size, 1);
    Frame();
    Fill("model-id", "BETA");
    Press("model-apply");
    Check(HasText("模型 ID 已存在"), "Duplicate model allowed");
    Fill("model-id", "alpha-plus");
    Fill("model-name", "推理测试");
    Fill("model-context", "1.5M");
    Fill("model-output", "2M");
    Press("model-apply");
    Check(HasText("最大输出不能超过"), "Invalid token range accepted");
    Fill("model-output", "32K");
    Click(Find(e => e.Id == "model-image"));
    Click(Find(e => e.Id == "model-text"));
    Click(Find(e => e.Id == "model-reasoning"));
    Press("model-apply");
    Press("model-down-0");
    Press("model-add");
    Fill("model-id", "gamma");
    Press("model-apply");
    Press("model-remove-0");
    Check(HasText("从列表移除「beta」") && HasText("保存并应用」后生效"), "Removal omitted model ID or save step");
    Press("admin-confirm-ok");
    Press("model-default-1");
    Press("provider-save");
    var update = commands.OfType<UpdateProviderConfigCommand>().Last();
    Check(update is { IsCustom: true, Model: "gamma", RetryPolicy: "always", ApiKey: "test-secret",
        CustomModels: [{ Id: "alpha-plus", DisplayName: "推理测试", ContextWindow: 1500000, MaxOutputTokens: 32000,
            SupportsTextInput: false, SupportsImageInput: true, SupportsReasoning: true }, { Id: "gamma" }] }
        && update.CustomModels[0].ReasoningEfforts?["high"] == "strong", "Model editor saved incorrect metadata, default or order");
    Reply(new ProviderConfigEvent { RequestId = update.RequestId, Sequence = 25, Config = config, Error = "测试保存失败" });
    Press("provider-save");
    var again = commands.OfType<UpdateProviderConfigCommand>().Last();
    Check(again.RequestId != update.RequestId && again.CustomModels!.SequenceEqual(update.CustomModels!) &&
        again.RetryPolicy == update.RetryPolicy, "Failed save discarded model list");
    var custom = new SavedProviderProfile(update.ProviderId!, update.BaseUrl!, "openai", "gamma", true, "本地配置（~/.dougong-desktop/provider-config.json）", null,
        update.DisplayName, true, update.RetryPolicy, update.CustomModels);
    var snapshot = config with { ActiveProviderId = custom.ProviderId, Model = "gamma", BaseUrl = custom.BaseUrl,
        Profiles = [custom, config.Profiles![0] with { RetryPolicy = "normal", CustomModels = [new("override")] }],
        BuiltInProviders = [new("test", config.BaseUrl, "openai", null, false, "test-model", [new("test-model")])] };
    Reply(new ProviderConfigEvent { RequestId = again.RequestId, Sequence = 25, Config = snapshot, Saved = true });
    Check(HasText("密钥来源 · 本地配置") && HasText("推理测试") && HasText("包括认证失败") && workspace.Models.Any(m => m.Id == "alpha-plus" &&
        m.SupportsImageInput && m.SupportsReasoning), "Saved model not reloaded into settings and composer");
    Press("model-edit-0");
    Click(Find(e => e.Id == "model-reasoning"));
    Press("model-apply");
    Press("provider-save");
    var disabled = commands.OfType<UpdateProviderConfigCommand>().Last();
    Check(disabled is { ApiKey: null, ClearApiKey: false, CustomModels: [{ SupportsReasoning: false }, _] },
        "Disabling reasoning modified saved credential or failed to update model");
    snapshot = snapshot with { Profiles = [custom with { CustomModels = disabled.CustomModels }, snapshot.Profiles![1]] };
    Reply(new ProviderConfigEvent { RequestId = disabled.RequestId, Sequence = 25, Config = snapshot, Saved = true });
    var projected = ComposerCatalog.Configured(snapshot, [new(custom.ProviderId, "alpha-plus", 2048, 1024, true, ReasoningEfforts: levels)])
        .Single(m => m.Id == "alpha-plus");
    Check(!projected.SupportsReasoning && ComposerCatalog.Efforts(projected).Count == 0,
        "Cached catalog overrode explicit reasoning opt-out");
    Press("provider-profile-1");
    Check(!HasText("包括认证失败") && HasText("override") && !HasText("推理测试"), "Profile switch leaked custom state");
    Press("model-restore");
    Press("admin-confirm-ok");
    Press("provider-save");
    var restore = commands.OfType<UpdateProviderConfigCommand>().Last();
    Check(restore is { ProviderId: "test", Model: "test-model", ResetCustomModels: true, CustomModels: null,
        RetryPolicy: "normal", ApiKey: null, ClearApiKey: false }, "Restore did not preserve built-in profile credentials and retry policy");
    Reply(new ProviderConfigEvent { RequestId = restore.RequestId, Sequence = 25, Config = config, Saved = true });
}
Press("admin-Appearance");
Press("theme-Dark");
Check(Theme() == "dark", "Management theme did not apply");
Click(Find(e => e.Id == "reduce-motion"));
Check(new DesktopPreferences(sandbox.Settings).Reduced && ArcThemeManager.Peek().MotionLevel == ArcMotionLevel.Reduced,
    "Motion setting was not applied or persisted");
var notifications = platform.HeadlessNotifications;
notifications.Permission = NotificationPermission.NotDetermined;
Press("admin-Notifications");
CheckNarrowActions("notifications", "notification-test", "notification-request");
Check(HasText("尚未申请通知权限"), "Opening settings prompted for permission");
notifications.RequestedPermissionResult = NotificationPermission.Denied;
Press("notification-request");
Check(HasText("系统已拒绝通知"), "Permission denial missing");
notifications.Permission = NotificationPermission.Granted;
Press("admin-refresh");
var initialCount = notifications.History.Count;
Press("notification-test");
Check(notifications.History.Count == initialCount + 1 && HasText("已发送测试通知"), "Test notification failed");
Click(Find(e => e.Id == "notifications-enabled"));
Check(HasText("启用系统通知后可发送测试通知") && new DesktopPreferences(sandbox.Settings) is { NotificationsEnabled: false, Reduced: true }, "Notification preference lost");
window.SendActivated(false);
var approvalNotice = new ApprovalRequestedEvent { Sequence = 25,
    Request = new("approve", "notice", "turn", "invoke", "tool", "private details", "{}", "once", DateTimeOffset.UtcNow.AddMinutes(1), false) };
Reply(approvalNotice);
Check(notifications.History.Count == initialCount + 1, "Disabled notification delivered");
window.SendActivated(true);
Click(Find(e => e.Id == "notifications-enabled"));
Check(new DesktopPreferences(sandbox.Settings).NotificationsEnabled, "Notification switch did not persist");
var questionNotice = new UserQuestionRequestedEvent { Sequence = 25,
    Request = new("question", "notice", "turn", "invoke", [], DateTimeOffset.UtcNow.AddMinutes(1)) };
Reply(questionNotice);
window.SendActivated(false);
Reply(questionNotice);
Reply(approvalNotice);
Check(notifications.History.Count == initialCount + 1, "Foreground or replayed event notified");
Reply(approvalNotice with { Request = approvalNotice.Request with { RequestId = "fresh" } });
Reply(questionNotice with { Request = questionNotice.Request with { RequestId = "fresh" } });
var endNotice = new TurnCompletedEvent { Sequence = 25, SessionId = "notice", TurnId = "turn", Status = TurnStatus.Failed };
Reply(endNotice);
Reply(endNotice);
Check(notifications.History.Count == initialCount + 4 &&
    notifications.History.TakeLast(3).Select(n => n.Body).SequenceEqual(["有操作等待审批", "智能体正在等待你的回答", "本轮执行失败"]),
    "Unexpected background notification delivery or private text exposed");
notifications.Permission = NotificationPermission.Denied;
Reply(endNotice with { TurnId = "denied" });
Check(notifications.History.Count == initialCount + 4, "Permission denial ignored");
notifications.Permission = NotificationPermission.Granted;
window.SendActivated(true);
Press("admin-Permissions");
Reply(new PermissionPresetListedEvent { Sequence = 26, RequestId = commands.Last().RequestId,
    State = new("default", "默认", [new("default", "默认", null, true), new("blocked", "禁用", null, false), new("readonly", "只读", null, true)]) });
Check(HasText("当前策略") && HasText("不可选") && Elements(host.Root.RootElement).Count(e => e.HasClass("admin-confirm")) == 1,
    "Current and unavailable permission policies must not offer switching");
Press("admin-confirm");
Check(HasText("从「默认」切换到「只读」"), "Permission confirmation omitted the transition");
Check(commands.Last() is ListPermissionPresetsCommand, "Permission change skipped confirmation");
Press("admin-confirm-ok");
Check(commands.Last() is SwitchPermissionPresetCommand { Key: "readonly" }, "Wrong permission target");
var permissionId = commands.Last().RequestId;
Press("admin-Presets");
var longPreset = "写作助手" + new string('A', 340);
Reply(new AgentPresetsListedEvent { Sequence = 27, RequestId = commands.Last().RequestId,
    Presets = [new("writer", longPreset, "整理说明", "Write")] });
window.Resize(new Size(640, 480), 1);
Frame();
var presetLink = Find(e => e.HasClass("admin-Presets"));
Check(presetLink.Focus(), "Preset navigation not focusable");
var navCommandCount = commands.Count;
Shortcut(PhysicalKey.End, KeyModifiers.None);
CheckAdminNavigation("Automation");
Check(host.Root.FocusManager.FocusedElement?.HasClass("admin-Automation") == true, "End did not focus last section");
Shortcut(PhysicalKey.ArrowUp, KeyModifiers.None);
Check(host.Root.FocusManager.FocusedElement?.HasClass("admin-Agents") == true, "Up missed agents");
Shortcut(PhysicalKey.Home, KeyModifiers.None);
Shortcut(PhysicalKey.ArrowDown, KeyModifiers.None);
CheckAdminNavigation("Appearance");
Check(host.Root.FocusManager.FocusedElement?.HasClass("admin-Appearance") == true && commands.Count == navCommandCount,
    "Keyboard navigation should move focus without loading a new section");
var longTitle = Find(e => e.GetAttribute("data-slot") == "arc-card-title" && e.TextContent == longPreset);
Check(longTitle.GetBoundingClientRect().Height <= 80, "Long card heading consumed the page");
void CancelTarget(string target)
{
    var count = commands.Count;
    var trigger = Find(e => e.HasClass("admin-confirm"));
    Click(trigger);
    Check(HasText(target), $"Confirmation missing {target}");
    CheckDialogLayout(target);
    if (target.StartsWith("写作助手", StringComparison.Ordinal))
    {
        CheckActionBounds(640, 480, "admin-confirm-cancel", "admin-confirm-ok");
        var description = Find(e => e.HasClass("dg-confirm-body"));
        Check(description.ScrollController is { } sc && sc.MaxOffset.Y > 0 && sc.MaxOffset.X <= 1, $"Long confirmation must wrap and scroll {description.ScrollController?.MaxOffset}");
        var bodyScroll = description.ScrollController!;
        var background = Find(e => e.HasClass("dg-admin-scroll")).ScrollController!;
        var before = background.OffsetY;
        Shortcut(PhysicalKey.PageDown, KeyModifiers.None);
        Check(bodyScroll.OffsetY > 0 && background.OffsetY == before, "Confirmation paging scrolled the wrong surface");
        Shortcut(PhysicalKey.End, KeyModifiers.None);
        Check(Math.Abs(bodyScroll.OffsetY - bodyScroll.MaxOffset.Y) < 1, "Cannot reach the confirmation suffix");
        Shortcut(PhysicalKey.Home, KeyModifiers.None);
        Check(bodyScroll.OffsetY == 0, "Cannot return to confirmation start");
        Shortcut(PhysicalKey.Escape, KeyModifiers.None);
    }
    else Press("admin-confirm-cancel");
    Check(host.Root.FocusManager.FocusedElement == trigger, $"Confirmation did not restore {target} focus");
    Check(commands.Count == count, $"Cancelling {target} sent a command");
}
CancelTarget(longPreset + " · writer");
Fill("preset-name", "Reviewer");
void CheckDraft(string id, string expected) =>
    Check(Find(e => e.Id == id) is InputElement field && field.Value == expected, $"Unexpected draft in #{id}");
Press("admin-confirm");
Press("admin-confirm-ok");
Check(commands.Last() is DeleteAgentPresetCommand { Id: "writer" }, "Wrong preset deleted");
Reply(new AgentPresetsListedEvent { Sequence = 27, RequestId = commands.Last().RequestId, Presets = [] });
CheckDraft("preset-name", "Reviewer");
Fill("preset-description", "审查代码");
Press("save-preset");
Check(commands.Last() is SaveAgentPresetCommand { Preset: { Name: "Reviewer", Description: "审查代码", SystemPrompt: "" } },
    "Optional preset prompt or description lost");
Reply(new AgentPresetsListedEvent { Sequence = 27, RequestId = commands.Last().RequestId, Presets = [], Error = "模拟写入失败" });
CheckDraft("preset-description", "审查代码");
Fill("preset-prompt", "Review changes");
Press("save-preset");
Check(commands.Last() is SaveAgentPresetCommand { Preset: { Name: "Reviewer", SystemPrompt: "Review changes" } }, "Preset form failed");
Reply(new AgentPresetsListedEvent { Sequence = 27, RequestId = commands.Last().RequestId, Presets = [] });
CheckDraft("preset-name", "");
CheckDraft("preset-description", "");
Press("admin-Memories");
Reply(new MemoriesListedEvent { Sequence = 28, RequestId = commands.Last().RequestId,
    Items = [new("format", "回答风格", new string('文', 500), "workspace", "/workspace", "active", true, null, DateTimeOffset.UtcNow)] });
CancelTarget("回答风格 · 工作区");
window.Resize(options.Size, 1);
Frame();
Fill("memory-key", "style");
Fill("memory-value", "concise");
Press("admin-confirm");
Press("admin-confirm-ok");
Check(commands.Last() is DeleteMemoryCommand { ArtifactId: "format" }, "Wrong memory disabled");
Reply(new MemoriesListedEvent { Sequence = 28, RequestId = commands.Last().RequestId,
    Items = [new("other", "测试格式", "markdown", "workspace", "/another-project", "enabled", false, "工作区不匹配", DateTimeOffset.UtcNow)] });
Check(HasText("工作区不匹配") && HasText("/another-project"), "Inactive memory diagnostics missing");
Press("admin-confirm");
Check(Elements(Find(e => e.HasClass("dg-confirm-body"))).Any(e => e.TextContent?.Contains("/another-project") == true),
    "Memory confirmation must identify the other workspace");
Press("admin-confirm-cancel");
CheckDraft("memory-key", "style");
Press("save-memory");
Check(commands.Last() is SaveMemoryCommand { Scope: "user", Key: "style", Value: "concise" }, "Memory form failed");
Press("admin-back");
Check(workspace.Current?.Id == "first" && Find(e => e.Id == "dock-browser-address").IsAttached, "Settings lost workspace");
window.Resize(new Size(640, 480), 1);
Frame();
PaletteSearch("打开插件管理");
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
Reply(new PermissionPresetListedEvent { Sequence = 26, RequestId = permissionId, State = new("test", "旧权限", []) });
Check(!Elements(host.Root.RootElement).Any(e => !e.IsInert && e.TextContent == "旧权限") && Find(e => e.Id == "workspace-center").IsInert, "Late settings reply replaced plugins");
var listBundles = commands.OfType<ListDshBundlesCommand>().Last();
var environment = new DshEnvironmentStatus(true, "v22", true, "9", true, "/profile", "running", ClientHostUrl: "http://127.0.0.1:45678");
var bundle = new DshBundleInfo("sample", "1.0", "测试组合包", null, null, null, true, true, "running", null, 1, 2, 0, [],
    HasClientBundle: true, HasBundleConfig: true, ClientSlots: [
        new("conversation.view", "gallery", "会话画廊"), new("sidebar.panellist", "gallery", "重复入口"),
        new("sidebar.right.pane.tab", "tools", "工具面板")]);
Reply(new DshBundlesListedEvent { Sequence = 27, RequestId = listBundles.RequestId, Environment = environment, Bundles = [bundle] });
Check(HasText("测试组合包") && HasText("插件运行环境") &&
    Find(e => e.HasClass("admin-Installed")).GetAttribute("aria-current") == "page", "DSH list or selected plugin route missing");
void CheckAdminNavigation(string route)
{
    var nav = Find(e => e.HasClass("dg-admin-links"));
    var clip = nav.GetBoundingClientRect();
    var active = Find(e => e.HasClass("admin-" + route)).GetBoundingClientRect();
    Check(active.Top >= clip.Top - 1 && active.Bottom <= clip.Bottom + 1 &&
        active.Left >= clip.Left - 1 && active.Right <= clip.Right + 1 && nav.ScrollController?.MaxOffset.X <= 1,
        $"Navigation clipped {route}: {active} in {clip} max={nav.ScrollController?.MaxOffset} content={nav.ScrollController?.ContentSize} view={nav.ScrollController?.ViewportSize}");
}
CheckAdminNavigation("Installed");
var installedLink = Find(e => e.HasClass("admin-Installed")).GetBoundingClientRect();
Check(installedLink.Top >= Find(e => e.HasClass("admin-back")).GetBoundingClientRect().Bottom &&
    installedLink.Bottom <= 480 && Find(e => e.HasClass("add-bundle")).GetBoundingClientRect().Bottom <= 480,
    $"Narrow plugin navigation or installation action clipped: {installedLink}");
window.Resize(options.Size, 1);
Frame();
bool HasSlot(string slot, string? session = null) => Elements(host.Root.RootElement).SelectMany(Owners).OfType<DshSlotView>()
    .Any(view => view.CurrentUrl?.Contains($"bundle=sample&slot={slot}&theme=dark") == true &&
        (session is null || view.CurrentUrl.Contains("sessionId=" + session)));
Press("admin-confirm");
window.Resize(new Size(640, 480), 1);
Frame();
Frame();
CheckDialogLayout("Uninstall plugin");
CheckActionBounds(640, 480, "admin-confirm-cancel", "admin-confirm-ok");
Check(HasText("测试组合包（sample）"), "Uninstall confirmation lost its target");
Press("admin-confirm-cancel");
window.Resize(options.Size, 1);
Frame();
Check(!commands.OfType<RemoveDshBundleCommand>().Any() && HasText("插件运行环境"), "Cancel uninstalled plugin");
Press("client-config");
Check(HasSlot("plugins.bundle.config"), "Missing plugin configuration");
Press("admin-back");
Check(!HasText("重复入口"), "Duplicated DSH conversation launcher");
void ViewAction(string label, bool dock = false)
{
    Press(dock ? "dock-more" : "views-more");
    var menu = Find(e => e.Role == Role.Menu && e.GetAttribute("data-state") == "open");
    Check(!Elements(menu).Any(e => e.TextContent?.Contains("从标签栏收起「会话」") == true), "Conversation home can be folded");
    Click(Elements(menu).Single(e => e.Role == Role.MenuItem && e.TextContent?.StartsWith(label) == true));
    var timer = System.Diagnostics.Stopwatch.StartNew();
    while (menu.IsAttached && timer.Elapsed < TimeSpan.FromSeconds(2)) { Thread.Sleep(10); Frame(); }
    Check(!menu.IsAttached, "Views menu did not close");
}
bool VisibleClass(string css) => Elements(host.Root.RootElement).Any(e => e.HasClass(css));
ViewAction("从标签栏收起「会话画廊」");
Check(!VisibleClass("client-tab") && new DesktopPreferences(sandbox.Settings).FoldedViews.Contains("dsh:conversation.view:sample:gallery"),
    "Folded plugin view was not persisted");
ViewAction("会话画廊");
Check(HasSlot("conversation.view", "first") && !VisibleClass("client-tab"), "Opening a folded view repinned it");
ViewAction("固定「会话画廊」");
Check(HasSlot("conversation.view", "first") && VisibleClass("client-tab"), "Pinning closed the active view");
Press("conversation-home");
ViewAction("从标签栏收起「轨迹」");
ViewAction("从标签栏收起「编队」");
Check(!VisibleClass("session-trajectory") && !VisibleClass("session-fleet") && VisibleClass("conversation-home"), "Pinned view set incorrect");
ViewAction("固定「轨迹」");
ViewAction("固定「编队」");
foreach (bool dock in new[] { false, true })
{
    ViewAction("浏览更多插件", dock);
    Check(commands.Last() is ListDshMarketIndexesCommand, "Direct market entry opened installed bundles");
    Reply(new DshMarketIndexesListedEvent { Sequence = 27, RequestId = commands.Last().RequestId, Indexes = [] });
    Check(HasText("DSH 插件市场"), "Marketplace failed to load");
    Press("admin-back");
}
Press("client-tab");
Check(HasSlot("conversation.view", "first"), "Missing DSH conversation panel");
Press("conversation-home");
var insightBundle = bundle with { Name = "dsh-context", Title = "上下文洞察", ProjectionCount = 3, RouteCount = 15,
    ClientSlots = [new("conversation.view", "context", "上下文标签"), new("sidebar.panellist", "overview", "上下文总览")] };
var insightUpdate = new DshBundleChangedEvent { Sequence = 28, Stage = "toggle", Target = "dsh-context",
    Application = "applied", Changed = true, Environment = environment, Bundles = [insightBundle] };
Reply(insightUpdate);
Press("client-tab");
Check(commands.Last() is InvokeDshRouteCommand { RoutePath: "/api/dsh-context/snapshot", HttpMethod: "POST", BodyJson: "{}" }
    && HasText("正在读取上下文快照"), "Context tab did not request the DSH snapshot");
var routeReply = new DshRouteResponseEvent { Sequence = 28, RequestId = commands.Last().RequestId,
    RoutePath = "/api/dsh-context/snapshot", Ok = true, Status = 200, BodyJson = """
    {"value":{"first":{"contextTimeline":{"counts":{"turns":3,"steps":7},"current":{"total":90}}},
              "second":{"contextTimeline":{"counts":{"turns":4,"steps":8},"current":{"total":70}}}}}
    """ };
Reply(routeReply);
Check(HasText("3 轮 · 7 步 · 90 tokens") && !HasText("4 轮 · 8 步 · 70 tokens") &&
    Elements(host.Root.RootElement).SelectMany(Owners).OfType<DshSlotView>().Any(v => v.Bundle == "dsh-context"),
    "DSH context did not isolate the current session or lost the client view");
Press("context-refresh");
var reloadRoute = commands.Last().RequestId;
Reply(routeReply with { Ok = false, Status = 500 });
Check(HasText("正在读取上下文快照"), "Stale route response replaced a newer request");
Reply(routeReply with { RequestId = reloadRoute, Ok = false, Status = 503 });
Check(HasText("HTTP 503"), "Snapshot HTTP error missing");
Press("context-refresh");
Reply(routeReply with { RequestId = commands.Last().RequestId, BodyJson = "{bad" });
Check(HasText("快照格式无效"), "Malformed snapshot was accepted");
Press("context-refresh");
Reply(routeReply with { RequestId = commands.Last().RequestId });
Check(HasText("3 轮 · 7 步 · 90 tokens"), "Snapshot retry failed");
Press("conversation-home");
Press("extension-launch");
Check(commands.Last() is InvokeDshRouteCommand && HasText("正在读取上下文快照"), "Overview request missing");
Reply(routeReply with { RequestId = commands.Last().RequestId });
Check(HasText("覆盖 2 个会话 · 累计 7 轮 · 160 tokens") && HasText("4 轮 · 8 步 · 70 tokens"), "Snapshot overview missing");
Press("context-refresh");
var removedRoute = commands.Last().RequestId;
Reply(insightUpdate with { Bundles = [bundle] });
Reply(routeReply with { RequestId = removedRoute });
Check(!HasText("上下文洞察") && !Elements(host.Root.RootElement).Any(e => e.HasClass("context-refresh")),
    "Disabled DSH route resurfaced on a late response");
Reply(insightUpdate with { Bundles = [insightBundle with { HasClientBundle = false, ClientSlots = [] }] });
Press("extension-launch");
Reply(routeReply with { RequestId = commands.Last().RequestId, RoutePath = "/different" });
Check(HasText("不同的路由") && !HasText("覆盖 2 个会话"), "A different route supplied the context snapshot");
Press("context-refresh");
workspace.TransportFailed(commands.Last(), "快照连接中断");
Frame();
Check(HasText("快照连接中断"), "Route transport failure was not surfaced");
Press("context-refresh");
Reply(routeReply with { RequestId = commands.Last().RequestId });
Check(HasText("覆盖 2 个会话") && !Elements(host.Root.RootElement).SelectMany(Owners).OfType<DshSlotView>()
    .Any(v => v.Bundle == "dsh-context"), "Native-only context view tried to load a client bundle");
Click(Elements(host.Root.RootElement).Last(e => e.HasClass("snapshot-open")));
Check(commands.Last() is OpenSessionCommand { SessionId: "second" }, "Snapshot row opened the wrong session");
Reply(OpenReply((OpenSessionCommand)commands.Last(), "第二会话", "/second", 28));
Check(HasText("正在读取上下文快照") && !HasText("当前会话 · 第一会话"), "Session switch retained old projection");
Reply(routeReply with { RequestId = commands.OfType<InvokeDshRouteCommand>().Last().RequestId });
Check(HasText("当前会话 · 第二会话 · 4 轮"), "Snapshot did not follow the selected session");
Press("snapshot-open");
var contextOpen = OpenReply((OpenSessionCommand)commands.Last(), "第一会话", "/workspace", 28);
var sameReply = new AssistantMessageItem { Id = "preview-1", At = now, Text = "重复的消息" };
Reply(contextOpen with { Snapshot = contextOpen.Snapshot with { Turns = [
    new("preview-turn", now, TurnStatus.Completed, [
        new UserMessageItem { Id = "preview-input", At = now, Text = "你好" },
        new ReasoningItem { Id = "preview-think", At = now, Text = "检查" },
        new ToolCallItem { Id = "preview-tool", At = now, ToolName = "read", InvocationId = "read-1",
            Status = ToolCallStatus.Succeeded, ArgumentsJson = "{}", ResultText = "ok" }, sameReply ]),
    new("preview-last", now, TurnStatus.Completed, [sameReply with { Id = "preview-2" }]) ] } });
Press("conversation-home");
Press("client-tab");
Reply(routeReply with { RequestId = commands.Last().RequestId });
Check(HasText("当前会话 · 第一会话 · 3 轮"), "Native context tab lost the current session");
Check(HasText("消息预览 · 5 条") && HasText("工具 1 次 · 推理 1 段") && HasText("工具调用 · 2 tok"), "Context composition missing");
CheckNarrowActions("context", "context-refresh");
var liveUsage = new UsageReportedEvent { Sequence = 29, SessionId = "first", EstimatedContextTokens = 120,
    ContextWindowTokens = 400, SystemPromptTokens = 8, ToolDefinitionTokens = 4,
    CumulativeInputTokens = 80, CumulativeOutputTokens = 20, CumulativeCacheReadTokens = 40 };
int SnapshotCount() => commands.OfType<InvokeDshRouteCommand>().Count();
int beforeUsage = SnapshotCount();
Reply(liveUsage with { SessionId = "second" });
Check(SnapshotCount() == beforeUsage, "Inactive usage triggered a snapshot");
Reply(liveUsage);
var liveRequest = commands.Last().RequestId;
Reply(liveUsage with { EstimatedContextTokens = 130 });
Check(SnapshotCount() == beforeUsage + 1 && HasText("上下文占用约 130 tok") && HasText("累计用量 100 tok") && HasText("系统与工具定义 · 12 tok") &&
    HasText("其他未归类") && HasText($"{12d / 130:P0}") &&
    HasText("3 轮 · 7 步 · 90 tokens"), "Live context or snapshot coalescing failed");
Reply(routeReply with { RequestId = liveRequest });
Check(SnapshotCount() == beforeUsage + 2, "Latest usage did not request a trailing snapshot");
Reply(routeReply with { RequestId = commands.Last().RequestId, BodyJson = routeReply.BodyJson!.Replace("90", "130") });
Check(HasText("3 轮 · 7 步 · 130 tokens"), "Stale context projection");
Press("conversation-home");
Press("context-inspect");
Check(Elements(host.Root.RootElement).SelectMany(Owners).OfType<DshContextView>().Any(v => v.PreviewId == "preview-1"),
    "Duplicate preview text selected the wrong message");
for (int i = 0; i < 50; i++)
    workspace.Apply(new ItemAddedEvent { Sequence = 30 + i, SessionId = "first", TurnId = "preview-last",
        Item = new UserMessageItem { Id = $"ctx-{i}", At = now, Text = $"后续内容 {i}" } });
Frame();
Check(HasText("消息预览 · 55 条") && Elements(host.Root.RootElement).Count(e => e.HasClass("preview-locate")) == 40,
    "Streaming context did not update or lost pagination");
Press("preview-selected");
Check(!Elements(host.Root.RootElement).Any(e => e.HasClass("context-refresh")), "Preview did not return to transcript");
var located = Find(e => e.GetAttribute("data-message") == "preview-1").GetBoundingClientRect();
var transcriptBounds = Find(e => e.Id == "conversation-history").GetBoundingClientRect();
Check(located.Height > 0 && Math.Abs(located.Y - transcriptBounds.Y) < 2, $"Preview anchor mismatch {located} / {transcriptBounds}");
workspace.Open("first");
Reply(OpenReply(commands.OfType<OpenSessionCommand>().Last(), "第一会话", "/workspace", 30));
Reply(insightUpdate with { Bundles = [bundle] });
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
const string marketIndex = "https://example.test/index.json";
Reply(new DshMarketIndexesListedEvent { Sequence = 30, RequestId = commands.Last().RequestId,
    Indexes = [new(marketIndex, "示例索引", null, null, null, 1)] });
Fill("index-url", marketIndex);
Press("admin-confirm");
Press("admin-confirm-ok");
Check(commands.Last() is SetDshMarketIndexesCommand { Urls.Count: 0 }, "Index removal missing");
Reply(new DshMarketIndexesListedEvent { Sequence = 30, RequestId = commands.Last().RequestId, Indexes = [] });
CheckDraft("index-url", marketIndex);
Press("add-index");
Check(commands.Last() is SetDshMarketIndexesCommand update && update.Urls.SequenceEqual([marketIndex]), "Index draft was lost");
Reply(new DshMarketIndexesListedEvent { Sequence = 30, RequestId = commands.Last().RequestId,
    Indexes = [new(marketIndex, "示例索引", null, null, null, 1)] });
CheckDraft("index-url", "");
Fill("market-query", "review");
window.Resize(new Size(640, 480), 1);
Frame();
Press("search-index");
Check(commands.Last() is SearchDshMarketCommand { IndexUrl: marketIndex, Text: "review" }, "Wrong market query");
var reviewVersion = new DshMarketVersionInfo("1.1.0", 1790000000, new("npm"), ">=0.2.0", true, null,
    new("dsh-plugin-review@1.1.0", "https://registry.example.test"));
var reviewPlugin = new DshMarketPluginInfo("dsh-plugin-review", "代码评审", "评审说明", null, "示例作者", null,
    null, "dev", [], [], null, "1.1.0", "available", null, [reviewVersion,
        reviewVersion with { Version = "2.0.0", Compatible = false, CompatibilityReason = "需要新版宿主" }]);
Reply(new DshMarketSearchResultEvent { Sequence = 30, RequestId = commands.Last().RequestId, IndexUrl = marketIndex,
    Total = 1, Plugins = [reviewPlugin] });
CheckResultVisible("market-detail");
Press("market-detail");
CheckResultVisible("market-back");
CheckResultVisible("market-inspect");
Check(commands.Last() is ReadDshMarketDetailCommand { Name: "dsh-plugin-review", Version: "1.1.0",
    IndexUrl: marketIndex, Language: "zh", Refresh: false }, "Wrong market detail identity");
var readme = new DshMarketDetailEvent { Sequence = 30, RequestId = commands.Last().RequestId,
    Name = reviewPlugin.Name, Version = "1.1.0", Status = "ok", Origin = "repository", Markdown = "# 评审插件说明" };
Press("market-back");
CheckResultVisible("market-detail");
window.Resize(options.Size, 1);
Frame();
Reply(readme);
Check(HasText("找到 1 个插件") && !HasText("仓库 README"), "Late detail replaced search results");
Press("market-detail");
Reply(readme with { RequestId = commands.Last().RequestId, Version = "9.9.9" });
Check(HasText("版本与请求不符"), "Wrong version accepted");
Press("market-reload");
Check(commands.Last() is ReadDshMarketDetailCommand { Refresh: true }, "Reload did not bypass cache");
Reply(readme with { RequestId = commands.Last().RequestId, Error = "读取超时", Status = "error" });
Check(HasText("读取超时"), "Detail failure missing");
Press("market-reload");
Reply(readme with { RequestId = commands.Last().RequestId });
Check(HasText("仓库 README") && Elements(host.Root.RootElement).SelectMany(Owners).OfType<Markdown>()
    .Any(m => m.Text == readme.Markdown && m.IsDocumentReady), "Market Markdown was not rendered");
Click(Elements(host.Root.RootElement).Last(e => e.HasClass("market-version")));
Check(commands.Last() is ReadDshMarketDetailCommand { Version: "2.0.0" }, "Version switch ignored");
Reply(readme with { RequestId = commands.Last().RequestId, Version = "2.0.0", Status = "none", Markdown = null });
Press("market-inspect");
Check(HasText("未提供说明文档") && HasText("需要新版宿主") && commands.Last() is ReadDshMarketDetailCommand,
    "Incompatible version allowed installation or showed stale docs");
Press("market-version");
Reply(readme with { RequestId = commands.Last().RequestId });
Press("market-inspect");
Check(commands.Last() is InspectDshBundleCommand { Spec: "dsh-plugin-review@1.1.0", Registry: "https://registry.example.test" },
    "Market details did not use the exact installation target");
Reply(new CommandFailedEvent { Sequence = 30, RequestId = commands.Last().RequestId,
    Reason = CommandFailureReason.Failed, Message = "模拟检查失败" });
Fill("bundle-spec", "test-package");
var beforeBadRegistry = commands.Count;
Fill("bundle-registry", "invalid");
Press("inspect-bundle");
Check(HasText("npm 安装源地址") && commands.Count == beforeBadRegistry, "Invalid registry submitted");
foreach (var (preset, expected) in new[] { ("registry-npm", "https://registry.npmjs.org/"),
    ("registry-mirror", "https://registry.npmmirror.com/"), ("registry-default", (string?)null) })
{
    Press(preset);
    Press("inspect-bundle");
    Check(commands.Last() is InspectDshBundleCommand inspected && inspected.Registry == expected, "Wrong registry preset");
    Reply(new DshBundleInspectedEvent { Sequence = 31, RequestId = commands.Last().RequestId,
        Inspection = new("test-package", "npm", "test-package", "2.0.0", null, true, expected, true, null, null, null) });
}
Fill("bundle-registry", "https://example.test/npm/");
Check(!Elements(host.Root.RootElement).Any(e => e.HasClass("install-bundle")), "Registry edit retained old inspection");
Press("inspect-bundle");
Check(commands.Last() is InspectDshBundleCommand { Spec: "test-package", Registry: "https://example.test/npm/" }, "Expected inspection before install");
Reply(new DshBundleInspectedEvent { Sequence = 31, RequestId = commands.Last().RequestId,
    Inspection = new("test-package", "npm", "test-package", "2.0.0", null, true, "https://example.test/npm/", true, null, null, null) });
Press("install-bundle");
Check(commands.Last() is InstallDshBundleCommand { Registry: "https://example.test/npm/", ExpectedName: "test-package", ExpectedVersion: "2.0.0" },
    "Install lost the inspected identity");
Reply(new CommandFailedEvent { Sequence = 32, RequestId = commands.Last().RequestId, Reason = CommandFailureReason.Failed, Message = "安装失败" });
Check(HasText("安装失败"), "Plugin install failure missing");
var mcpRounds = args.Contains("--stress-mcp") ? 64 : 2;
void CheckTransportDraft(string transport, string expected)
{
    Check(Find(e => e.HasClass("mcp-transport-" + transport)).GetAttribute("aria-pressed") == "true",
        $"MCP transport did not switch to {transport}");
    Check(Find(e => e.Id == "mcp-target") is InputElement field && field.Value == expected,
        $"MCP {transport} draft was lost or replaced");
}
for (var round = 0; round < mcpRounds; round++)
{
    Press(round == 0 ? "admin-Mcp" : "admin-refresh");
    var list = new McpServersListedEvent { Sequence = 33, RequestId = commands.Last().RequestId,
        Servers = [new("m", "测试连接器", "stdio", "example")] };
    Reply(list);
    window.Resize(new Size(640, 480), 1);
    Frame();
    CheckResultVisible("mcp-add");
    CancelTarget("测试连接器 · m");
    const string remote = "https://example.test";
    Fill("mcp-name", "文档");
    Check(Find(e => e.Id == "mcp-name") is InputElement { Value: "文档" }, "MCP name missing after dialog cancellation");
    Fill("mcp-target", "example");
    Press("mcp-transport-stdio");
    CheckTransportDraft("stdio", "example");
    Press("mcp-transport-sse");
    CheckTransportDraft("sse", "");
    Fill("mcp-target", remote);
    Press("mcp-transport-stdio");
    CheckTransportDraft("stdio", "example");
    if (round == 0)
    {
        Press("mcp-toggle");
        Check(commands.Last() is SaveMcpServerCommand { Server.Id: "m" }, "Missing toggle with a pending draft");
        Reply(list with { RequestId = commands.Last().RequestId });
        CheckDraft("mcp-name", "文档");
        CheckTransportDraft("stdio", "example");
    }
    var saveRemote = round % 2 != 0;
    if (saveRemote)
    {
        Press("mcp-transport-sse");
        CheckTransportDraft("sse", remote);
    }
    var beforeSave = commands.Count;
    Press("mcp-add");
    var saves = commands.Skip(beforeSave).OfType<SaveMcpServerCommand>().ToArray();
    Check(saves.Length == 1 && saves[0].Server is { Id: "", Name: "文档" } server &&
        server.Transport == (saveRemote ? "sse" : "stdio") && server.CommandOrUrl == (saveRemote ? remote : "example"),
        $"MCP round {round + 1}: expected one matching save, got {saves.Length}");
    Reply(list with { Sequence = 34, RequestId = saves[0].RequestId });
    CheckDraft("mcp-name", "");
    CheckDraft("mcp-target", "");
    if (round < 2)
    {
        Press(saveRemote ? "mcp-transport-stdio" : "mcp-transport-sse");
        CheckTransportDraft(saveRemote ? "stdio" : "sse", saveRemote ? "example" : remote);
        Press(saveRemote ? "mcp-transport-sse" : "mcp-transport-stdio");
        CheckDraft("mcp-target", "");
    }
}
Console.WriteLine($"MCP draft save PASS · {mcpRounds} rounds");
window.Resize(options.Size, 1);
Frame();
Press("mcp-toggle");
Check(commands.Last() is SaveMcpServerCommand { Server: { Id: "m", Enabled: false } }, "Connector toggle failed");
Press("admin-BuiltIns");
Reply(new BuiltInPluginsConfigEvent { Sequence = 34, RequestId = commands.Last().RequestId, Config = new(new(), new(), new(), new()) });
Check(HasText("子智能体") && HasText("终端执行器"), "Built-in plugin settings missing");
Fill("depth", "0");
Press("builtin-save");
Check(commands.Last() is UpdateBuiltInPluginsConfigCommand { Subagent.MaxDepth: 0, WebSearch.SearchApiKey: null },
    "Built-in update lost zero depth or replaced a stored key");
Reply(new BuiltInPluginsConfigEvent { Sequence = 35, RequestId = commands.Last().RequestId, Saved = true, Config = new(new(), new(), new(), new()) });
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
var localFeed = Path.GetDirectoryName(sandbox.Settings)!;
var alternate = Directory.CreateDirectory(Path.Combine(localFeed, "other plugins")).FullName;
var overridden = new DesktopPreferences(sandbox.Settings, alternate, "https://feed.example.test/index.json");
Check(overridden.DirectoryOverridden && overridden.FeedOverridden && overridden.PluginDirectory == alternate &&
    overridden.PluginFeed == "https://feed.example.test/index.json", "Environment overrides lost precedence");
Fill("native-feed", "bad source");
Press("feed-save");
Check(HasText("索引文件绝对路径") && new DesktopPreferences(sandbox.Settings).PluginFeed == localFeed, "Invalid feed persisted");
Fill("native-feed", "https://feed.example.test/index.json");
Press("feed-save");
Check(new DesktopPreferences(sandbox.Settings).PluginFeed == "https://feed.example.test/index.json", "Feed not persisted");
Press("feed-reset");
Check(new DesktopPreferences(sandbox.Settings).PluginFeed == null && HasText("https://api.nuget.org"), "Default feed not restored");
Fill("native-feed", localFeed);
Press("feed-save");
Check(new DesktopPreferences(sandbox.Settings).PluginFeed == localFeed, "Local source not saved");
Press("admin-refresh");
AwaitText("已安装原生包 · 0");
Fill("native-query", "Workspace.Sample");
Press("native-search");
AwaitText("找到 1 个原生包");
Fill("native-feed", alternate);
Check(!Elements(host.Root.RootElement).Any(e => e.HasClass("admin-confirm")), "Stale package remained installable");
Fill("native-feed", localFeed);
Press("native-search");
AwaitText("找到 1 个原生包");
Press("admin-confirm");
Check(!Directory.EnumerateFileSystemEntries(sandbox.Plugins).Any() && app.Extensions.Loaded.Count == 0, "Install ran before confirmation");
Press("admin-confirm-ok");
AwaitText("已安装原生包 · 1");
Check(Directory.EnumerateFiles(sandbox.Plugins, "SKILL.md", SearchOption.AllDirectories).Any(), "Local package was not installed");
Check(app.Extensions.Loaded.Count == 1 && HasText("目标查看器"), "Installed UI extension did not activate");
Press("directory-edit");
Fill("native-directory", "missing-directory");
Press("directory-save");
Press("admin-confirm-ok");
Check(HasText("无法更改插件目录") && app.Extensions.Loaded.Count == 1, "Invalid directory replaced active extensions");
Fill("native-directory", alternate);
Press("directory-save");
Check(app.Extensions.Loaded.Count == 1 && HasText("确认切换目录"), "Directory changed without confirmation");
Press("admin-confirm-ok");
AwaitText("已切换插件目录");
Check(new DesktopPreferences(sandbox.Settings).PluginDirectory == alternate && app.Extensions.Loaded.Count == 0 &&
    HasText("已安装原生包 · 0") && Directory.Exists(sandbox.Plugins), "Custom directory did not isolate installed packages");
Press("native-search");
AwaitText("找到 1 个原生包");
Press("admin-confirm");
Press("admin-confirm-ok");
AwaitText("已安装原生包 · 1");
Check(Directory.EnumerateFiles(alternate, "SKILL.md", SearchOption.AllDirectories).Any() &&
    app.Extensions.Loaded.Count == 1, "Installation did not target the custom directory");
Press("admin-confirm");
Press("admin-confirm-ok");
AwaitText("已安装原生包 · 0");
Check(!Directory.EnumerateFiles(alternate, "SKILL.md", SearchOption.AllDirectories).Any() &&
    Directory.EnumerateFiles(sandbox.Plugins, "SKILL.md", SearchOption.AllDirectories).Any(),
    "Uninstall crossed plugin directories");
Press("directory-reset");
Press("admin-confirm-ok");
AwaitText("已恢复默认目录");
Check(new DesktopPreferences(sandbox.Settings).PluginDirectory == sandbox.Plugins && app.Extensions.Loaded.Count == 1 &&
    HasText("已安装原生包 · 1"), "Returning to default did not restore the extension");
Press("extension-unload");
Check(app.Extensions.Loaded.Count == 0 && !HasText("目标查看器") &&
    DougongDesktop.Ui.Core.NuGetPluginInstaller.ListInstalled(sandbox.Plugins).Count == 1,
    "Unloading an extension removed its package or left its panels mounted");
var skillsBeforeWatch = commands.OfType<ListSkillsCommand>().Count();
File.WriteAllText(Path.Combine(alternate, "SKILL.md"), "old directory");
File.WriteAllText(Path.Combine(sandbox.Plugins, "ignored.txt"), "ignore");
void PumpFor(int ms)
{
    var elapsed = System.Diagnostics.Stopwatch.StartNew();
    while (elapsed.ElapsedMilliseconds < ms) { Thread.Sleep(20); Frame(); }
}
PumpFor(700);
Check(app.Extensions.Loaded.Count == 0 && commands.OfType<ListSkillsCommand>().Count() == skillsBeforeWatch,
    "Inactive plugin directory or unrelated file triggered a reload");
var skillFile = Directory.EnumerateFiles(sandbox.Plugins, "SKILL.md", SearchOption.AllDirectories).Single();
File.AppendAllText(skillFile, "\n");
File.AppendAllText(skillFile, "\n");
AwaitText("插件目录已更新");
Check(app.Extensions.Loaded.Count == 1 && commands.OfType<ListSkillsCommand>().Count() == skillsBeforeWatch + 1 &&
    HasText("目标查看器"), "Directory change did not restore panels and refresh skills once");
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
window.Resize(new Size(1024, 480), 1);
Frame();
Press("toggle-query");
Frame();
var extensionSidebarBounds = Find(e => e.Id == "workspace-sidebar").GetBoundingClientRect();
var addonBounds = Find(e => e.HasClass("sidebar-addons")).GetBoundingClientRect();
foreach (var item in Elements(host.Root.RootElement).Where(e => e.HasClass("extension-launch") ||
    e.HasClass("sidebar-nav-item") || e.HasClass("open-settings")))
{
    var bounds = item.GetBoundingClientRect();
    Check(bounds.Height >= 24 && bounds.Width >= 40 && bounds.Left >= extensionSidebarBounds.Left &&
        bounds.Right <= extensionSidebarBounds.Right + 1 && bounds.Bottom <= 480 &&
        (!item.HasClass("extension-launch") || bounds.Bottom <= addonBounds.Bottom + 1),
        $"Sidebar action clipped with search and extensions: {bounds} in {extensionSidebarBounds} / {addonBounds}");
}
Click(Find(e => e.HasClass("extension-launch") && e.TextContent?.Contains("查看浮层") == true));
Check(Find(e => e.HasClass("extension-overlay")).IsAttached, "Overlay not mounted");
Click(Find(e => e.GetAttribute("data-slot") == "arc-dialog-close"));
Check(!Elements(host.Root.RootElement).Any(e => e.HasClass("extension-overlay")), "Overlay did not close");
Press("toggle-query");
window.Resize(options.Size, 1);
Frame();
Press("extension-launch");
Check(HasText("目标查看器"), "Missing main panel");
Press("extension-close");
Tab("sample.inspector/inspect");
Check(HasText("目标查看器"), "Missing plugin dock panel");
void ChooseContext(Element target, string label)
{
    Click(target, PointerButtons.Right);
    var menu = Find(e => e.Role == Role.Menu && e.GetAttribute("data-state") == "open");
    Click(Elements(menu).Single(e => e.Role == Role.MenuItem && e.TextContent?.Contains(label) == true));
    var timer = System.Diagnostics.Stopwatch.StartNew();
    while (menu.IsAttached && timer.Elapsed < TimeSpan.FromSeconds(2))
    {
        Thread.Sleep(10);
        Frame();
    }
    Check(!menu.IsAttached, "Context menu did not finish closing");
}
void Mark(Element target, string expected)
{
    ChooseContext(target, "在查看器中标记");
    Check(Find(e => e.HasClass("extension-bottom")).TextContent == "已选择 " + expected, "Incorrect context menu dispatch for " + expected + " actual " + Find(e => e.HasClass("extension-bottom")).TextContent);
}
void MenuKey(PhysicalKey key) => Shortcut(key, KeyModifiers.None);
void FocusedRow(string text) => Check(host.Root.FocusManager.FocusedElement is { Role: Role.MenuItem } row &&
    row.TextContent?.Contains(text) == true, $"Expected focus on {text}, found {host.Root.FocusManager.FocusedElement?.TextContent}");
Click(Find(e => e.HasClass("workspace-path")), PointerButtons.Right);
Check(!HasText("来源信息"), "Submenu was flattened");
MenuKey(PhysicalKey.End);
FocusedRow("查看目标字段");
MenuKey(PhysicalKey.ArrowRight);
FocusedRow("显示名称");
MenuKey(PhysicalKey.ArrowDown);
FocusedRow("来源信息");
MenuKey(PhysicalKey.Enter);
FocusedRow("菜单位置");
MenuKey(PhysicalKey.ArrowLeft);
FocusedRow("来源信息");
MenuKey(PhysicalKey.ArrowRight);
MenuKey(PhysicalKey.End);
FocusedRow("目标标识");
MenuKey(PhysicalKey.Enter);
Check(HasText("标识 · /workspace"), "Nested action lost its target");
Frame();
Element WorkspaceMenuRow(string label) => Find(e => e.Role == Role.MenuItem && e.TextContent?.Contains(label) == true);
Click(Find(e => e.HasClass("workspace-path")), PointerButtons.Right);
Click(WorkspaceMenuRow("查看目标字段"));
Click(WorkspaceMenuRow("返回 · 查看目标字段"));
FocusedRow("查看目标字段");
MenuKey(PhysicalKey.ArrowRight);
MenuKey(PhysicalKey.Home);
FocusedRow("返回");
MenuKey(PhysicalKey.ArrowUp);
FocusedRow("来源信息");
MenuKey(PhysicalKey.Escape);
Check(!Elements(host.Root.Overlay.Element).Any(e => e.Role == Role.Menu && e.GetAttribute("data-state") == "open") &&
    HasText("标识 · /workspace"), "Escape did not cancel the submenu");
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
Press("admin-confirm-ok");
AwaitText("已安装原生包 · 0");
Check(!Directory.EnumerateFiles(sandbox.Plugins, "SKILL.md", SearchOption.AllDirectories).Any(), "Package was not removed");
Check(new DesktopPreferences(sandbox.Settings).Appearance == ProbeAppearance.Dark &&
    File.ReadAllText(sandbox.Settings).Contains("unrelatedSetting"), "Theme save lost existing settings");
Press("admin-back");
Check(app.Extensions.Loaded.Count == 0 && !HasText("目标查看器") &&
    !Elements(host.Root.RootElement).Any(e => e.HasClass("extension-launch") ||
        e.GetAttribute("data-pane-id") == "sample.inspector/inspect"),
    "Unloaded extension left UI or menu contributions");
Element SecondRow() => Find(e => e.HasClass("session-button") && e.TextContent?.Contains("第二会话") == true);
ChooseContext(SecondRow(), "置顶会话");
Check(new DesktopPreferences(sandbox.Settings).Pinned.Contains("second") && HasText("已置顶") &&
    Elements(host.Root.RootElement).First(e => e.HasClass("session-button")).TextContent!.Contains("第二会话"),
    "Pinned session not persisted or sorted first");
ChooseContext(SecondRow(), "取消置顶");
Check(!new DesktopPreferences(sandbox.Settings).Pinned.Contains("second") && workspace.Current!.Id == "first",
    "Unpin switched sessions or failed to persist");
ChooseContext(SecondRow(), "上移会话");
Check(Find(e => e.HasClass("session-button")) == SecondRow() &&
    new DesktopPreferences(sandbox.Settings).ManualOrder.SequenceEqual(["second", "first"]), "Manual move failed");
Press("toggle-query");
Press("session-order");
Check(Find(e => e.HasClass("session-button")) != SecondRow(), "Updated order was not restored");
Press("session-order");
Check(Find(e => e.HasClass("session-button")) == SecondRow(), "Manual rank lost when switching order");
ChooseContext(SecondRow(), "下移会话");
Press("session-order");
Tab("files");
ChooseContext(Find(e => e.HasClass("dock-file-entry")), "复制相对路径");
Check(host.Root.Input.Clipboard?.GetTextAsync().GetAwaiter().GetResult() == "docs/guide.md", "Wrong copied path");
ChooseContext(Find(e => e.HasClass("dock-file-entry")), "引用到输入框");
Check(workspace.Current!.Draft.EndsWith("@docs/guide.md "), "Missing file reference");
ChooseContext(Find(e => e.HasClass("assistant")), "引用到输入框");
Check(workspace.Current.Draft.Contains("@docs/guide.md ") && workspace.Current.Draft.EndsWith("> 插件消息已更新\n\n"),
    "Quote did not append to existing draft");
Elements(host.Root.RootElement).SelectMany(Owners).OfType<ChatComposer>().First().SetText("");
Frame();
Click(Find(e => e.HasClass("assistant")), PointerButtons.Right);
var copyMenu = Find(e => e.Role == Role.Menu && e.GetAttribute("data-state") == "open");
Check(!Elements(copyMenu).Any(e => e.TextContent?.Contains("在查看器中标记") == true),
    "Unloaded extension left menu items");
Click(Elements(copyMenu).Single(e => e.Role == Role.MenuItem && e.TextContent?.Contains("复制消息") == true));
Check(host.Root.Input.Clipboard?.GetTextAsync().GetAwaiter().GetResult() == "插件消息已更新",
    "Built-in copy was lost after removing the extension");
var closeTimer = System.Diagnostics.Stopwatch.StartNew();
while (copyMenu.IsAttached && closeTimer.Elapsed < TimeSpan.FromSeconds(2)) { Thread.Sleep(10); Frame(); }
bool PaletteVisible() => Elements(host.Root.RootElement).Any(e => e.Id == "palette-query");
void PaletteSearch(string query)
{
    Shortcut(PhysicalKey.KeyK, primary);
    Check(PaletteVisible(), "Command palette did not open");
    window.TypeText(query);
    Frame();
}
Click(Find(e => e.Id == "session-query"));
InvokeMenu("视图/切换右栏");
Check(ToggleLabel("显示右栏"), "Menu failed to hide Dock");
InvokeMenu("视图/切换右栏");
InvokeMenu("视图/设置…");
Check(HasText("模型提供商"), "Settings menu did not navigate");
Check(host.Root.FocusManager.FocusedElement?.HasClass("admin-back") == true &&
    !Find(e => e.Id == "session-query").Focus(), "Focus leaked into hidden workspace");
Shortcut(PhysicalKey.Tab, KeyModifiers.None);
Check(host.Root.FocusManager.FocusedElement is { IsInert: false } && host.Root.FocusManager.FocusedElement.Id != "session-query",
    "Tab escaped management");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
Check(host.Root.FocusManager.FocusedElement?.Id == "session-query", "Escape did not restore settings origin");
PaletteSearch("系统通知");
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
Press("admin-back");
Check(host.Root.FocusManager.FocusedElement?.Id == "session-query", "Management restored a detached palette field");
InvokeMenu("视图/命令面板");
Check(PaletteVisible(), "Menu did not open palette");
void CheckDialogLayout(string name)
{
    var dialog = Find(e => e.HasClass("dg-dialog"));
    var rect = dialog.GetBoundingClientRect();
    Check(rect.Left >= 0 && rect.Top >= 0 && rect.Right <= window.ClientSize.Width + 1 &&
        rect.Bottom <= window.ClientSize.Height + 1, $"{name} outside the window: {rect}");
    var scroll = dialog.GetScrollContainer();
    Check(scroll?.Element != dialog || scroll.MaxOffset.X <= 1,
        $"{name} scrolls horizontally: {scroll?.ContentSize} in {scroll?.ViewportSize}");
}
foreach (var scale in new[] { 1, 1.25, 1.5, 2 })
{
    window.Resize(new Size(640, 480), scale);
    Frame();
    CheckDialogLayout("Command palette");
    var pageStart = Find(e => e.HasClass("palette-row")).TextContent;
    Shortcut(PhysicalKey.PageDown, KeyModifiers.None);
    Check(Find(e => e.HasClass("palette-current")).TextContent != pageStart, "PageDown stayed on the first page");
    Shortcut(PhysicalKey.PageUp, KeyModifiers.None);
    Check(Find(e => e.HasClass("palette-current")).TextContent == pageStart, "PageUp did not return to the first command");
    for (int n = 0; n < 2; n++)
    {
        var selected = Find(e => e.HasClass("palette-current"));
        var rect = selected.GetBoundingClientRect();
        var body = Find(e => e.Id == "palette-results").GetBoundingClientRect();
        Check(selected.GetAttribute("aria-selected") == "true" && rect.Top >= body.Top - 1 && rect.Bottom <= body.Bottom + 1 &&
            body.Bottom <= 480 && rect.Height >= 28, "Palette selection clipped on a short display");
        Shortcut(PhysicalKey.ArrowDown, KeyModifiers.None);
    }
}
window.Resize(options.Size, 1);
Frame();
InvokeMenu("视图/切换侧边栏");
Check(!ToggleLabel("显示侧栏"), "Menu leaked through modal");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
PaletteSearch("no-such-command");
Check(HasText("没有匹配的命令"), "Palette search was not focused");
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
Shortcut(PhysicalKey.KeyN, primary);
Check(!workspace.Opening && PaletteVisible(), "Empty palette leaked commands");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
Check(PaletteVisible() && !HasText("没有匹配的命令"), "First Escape did not clear palette query");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
Check(!PaletteVisible(), "Second Escape did not close palette");
window.TypeText("focus-check");
Frame();
Check(workspace.Query == "focus-check", "Palette did not restore prior focus");
Press("session-clear");
Shortcut(PhysicalKey.KeyK, primary);
Click(Find(e => e.HasClass("workspace-new")));
Check(!PaletteVisible() && !workspace.Opening, "Outside click failed to dismiss or activated underlying action");
PaletteSearch("theme");
Shortcut(PhysicalKey.ArrowUp, KeyModifiers.None);
Check(HasText("3/3"), "Up did not wrap to last result");
Shortcut(PhysicalKey.ArrowDown, KeyModifiers.None);
Shortcut(PhysicalKey.ArrowDown, KeyModifiers.None);
Check(HasText("2/3"), "Palette did not move selection");
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
Check(!PaletteVisible() && app.Preferences.Appearance == ProbeAppearance.Dark, "Keyboard command not executed");
PaletteSearch("系统通知");
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
Check(!PaletteVisible() && HasText("已获通知权限"), "Palette did not open notification settings");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
PaletteSearch("markdown");
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
Check(host.Root.Input.Clipboard?.GetTextAsync().GetAwaiter().GetResult()?.Contains("插件消息已更新") == true,
    "Copy session command failed");
Press("open-palette");
Fill("palette-query", "自动化");
Press("palette-current");
Check(commands.Last() is ListScheduledTasksCommand && !PaletteVisible(), "Palette did not open automation");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
PaletteSearch("导出");
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
Check(HasText("导出 ZIP"), "Export command did not open session export");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
Shortcut(PhysicalKey.KeyB, primary);
Check(ToggleLabel("显示侧栏"), "Sidebar shortcut did not collapse");
Press("workspace-toggle-sidebar");
Shortcut(PhysicalKey.Backslash, primary);
Check(ToggleLabel("显示右栏"), "Dock shortcut did not collapse");
Shortcut(PhysicalKey.KeyT, primary);
Check(ToggleLabel("隐藏右栏") && Find(e => e.Id == "dock-browser").IsAttached, "Browser shortcut failed");
Shortcut(PhysicalKey.Backquote, KeyModifiers.Control);
Check(Find(e => e.Id == "dock-terminal").IsAttached, "Terminal shortcut failed");
Shortcut(PhysicalKey.KeyP, primary);
Check(Find(e => e.Id == "dock-files").IsAttached && commands.Last() is ListDirectoryCommand, "Files shortcut failed");
Shortcut(PhysicalKey.Comma, primary);
Check(Find(e => e.HasClass("admin-back")).IsAttached, "Settings shortcut failed");
Shortcut(PhysicalKey.KeyN, primary);
Shortcut(PhysicalKey.KeyK, primary);
Check(!PaletteVisible() && !workspace.Opening, "Management page leaked a shortcut to the conversation");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
Fill("session-query", "first-query");
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
var stale = commands.OfType<SearchSessionsCommand>().Last();
Fill("session-query", "new-query");
Press("session-search");
var fresh = commands.OfType<SearchSessionsCommand>().Last();
Reply(new SessionsSearchedEvent { Sequence = 43, RequestId = stale.RequestId, Query = stale.Query, Hits = [new("second", "过期片段")] });
Check(workspace.Searching && !HasText("过期片段"), "Stale search result replaced active query");
Reply(new SessionsSearchedEvent { Sequence = 44, RequestId = fresh.RequestId, Query = fresh.Query, Hits = [new("first", "当前片段")] });
Check(HasText("当前片段") && !HasText("第二会话"), "Body search did not filter session list");
window.Resize(new Size(1024, 480), 1);
Frame();
Frame();
var hitBounds = Find(e => e.HasClass("session-snippet")).GetBoundingClientRect();
var listBounds = Find(e => e.HasClass("session-list")).GetBoundingClientRect();
Check(listBounds.Height >= 68 && hitBounds.Top >= listBounds.Top && hitBounds.Bottom <= listBounds.Bottom + 1 &&
    Find(e => e.HasClass("open-settings")).GetBoundingClientRect().Bottom <= 480 &&
    Find(e => e.HasClass("session-clear")).GetBoundingClientRect().Left >= Find(e => e.Id == "session-query").GetBoundingClientRect().Right - 1,
    $"Search snippet, clear button or footer clipped: {hitBounds} in {listBounds}");
window.Resize(options.Size, 1);
Frame();
Click(Find(e => e.Id == "session-query"));
Shortcut(PhysicalKey.ArrowDown, KeyModifiers.None);
Check(host.Root.FocusManager.FocusedElement?.HasClass("session-button") == true, "Search did not focus a matching session");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
Check(workspace.Query == "" && HasText("第二会话"), "Clear search did not restore sessions");
Click(Find(e => e.Id == "session-query"));
Shortcut(PhysicalKey.ArrowUp, KeyModifiers.None);
Check(host.Root.FocusManager.FocusedElement == SecondRow(), "Up did not move to final session");
Shortcut(PhysicalKey.ArrowDown, KeyModifiers.None);
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
Check(commands.Last() is OpenSessionCommand { SessionId: "first" }, "Enter did not open focused result");
Reply(OpenReply((OpenSessionCommand)commands.Last(), "第一会话", "/workspace", 44));
Shortcut(PhysicalKey.KeyG, primary | KeyModifiers.Alt);
CheckDialogLayout("Rename");
var nameField = Find(e => e.Id == "session-title").GetBoundingClientRect();
Check(HasText("重命名会话") && nameField.Width >= 280 && nameField.Left > 0 && nameField.Right < options.Size.Width,
    "Current session rename must use a full-width modal input");
Fill("session-title", "不应提交");
Shortcut(PhysicalKey.Escape, KeyModifiers.None);
Check(!commands.OfType<RenameSessionCommand>().Any(), "Escape submitted a rename");
Press("session-rename");
Fill("session-title", "  改名成功  ");
Press("session-save");
var rename = commands.OfType<RenameSessionCommand>().Single();
Check(rename.SessionId == "first" && rename.Title == "改名成功" && workspace.Current!.Title != rename.Title, "Rename was premature");
Reply(new SessionListedEvent { Sequence = 45, RequestId = rename.RequestId,
    Sessions = workspace.Sessions.Select(s => s.Id == "first" ? s with { Title = rename.Title } : s).ToArray() });
Check(workspace.Current?.Title == "改名成功" && HasText("改名成功"), "Rename acknowledgement missed the toolbar");
var activeBeforeMenu = workspace.Current!;
var opensBeforeMenu = commands.OfType<OpenSessionCommand>().Count();
activeBeforeMenu.Draft = "保留当前会话草稿";
ChooseContext(SecondRow(), "重命名");
Fill("session-title", "取消修改");
Press("session-cancel");
Check(commands.OfType<RenameSessionCommand>().Count() == 1, "Cancel renamed another session");
ChooseContext(SecondRow(), "重命名");
Fill("session-title", "  第二会话新名称  ");
Press("session-save");
var otherRename = commands.OfType<RenameSessionCommand>().Last();
Check(otherRename is { SessionId: "second", Title: "第二会话新名称" } &&
    workspace.CanRename && !workspace.CanRenameSession("second") && !HasText(otherRename.Title),
    "Pending rename leaked to the active session or bypassed acknowledgement");
Reply(new SessionListedEvent { Sequence = 45, RequestId = otherRename.RequestId,
    Sessions = workspace.Sessions.Select(s => s.Id == "second" ? s with { Title = otherRename.Title } : s).ToArray() });
Check(HasText(otherRename.Title) && workspace.CanRenameSession("second") && activeBeforeMenu.Title == "改名成功",
    "Inactive session rename acknowledgement changed the toolbar");
ChooseContext(SecondRow(), "归档会话");
Check(!HasText(otherRename.Title) && new DesktopPreferences(sandbox.Settings).Archived.SetEquals(["second"]) &&
    workspace.Current == activeBeforeMenu && activeBeforeMenu.Draft == "保留当前会话草稿" &&
    commands.OfType<OpenSessionCommand>().Count() == opensBeforeMenu, "Background action switched or archived the active session");
Click(Elements(Notice()).Single(e => e.IsFocusable && e.TextContent == "撤销"));
Check(HasText(otherRename.Title) && !new DesktopPreferences(sandbox.Settings).Archived.Contains("second") &&
    workspace.Current == activeBeforeMenu, "Undo did not restore only the inactive row");
activeBeforeMenu.Draft = "";
Shortcut(PhysicalKey.KeyA, primary | KeyModifiers.Shift);
Check(workspace.Current is null && new DesktopPreferences(sandbox.Settings).Archived.Contains("first"), "Archive was not persisted");
ChooseContext(SecondRow(), "重命名");
Fill("session-title", "过期目标");
var beforeRemoval = workspace.Sessions;
Reply(new SessionListedEvent { Sequence = 45, Sessions = beforeRemoval.Where(s => s.Id != "second").ToArray() });
Check(!Elements(host.Root.RootElement).Any(e => e.Id == "session-title") && workspace.Current == null &&
    commands.OfType<RenameSessionCommand>().Count() == 2, "Removed target left a live rename dialog");
Reply(new SessionListedEvent { Sequence = 45, Sessions = beforeRemoval });
Press("session-undo");
Check(!new DesktopPreferences(sandbox.Settings).Archived.Contains("first"), "Undo did not restore session");
SelectSession("改名成功");
Reply(OpenReply(commands.OfType<OpenSessionCommand>().Last(), "改名成功", "/workspace", 46));
Press("session-archive");
Press("session-filter");
Check(HasText("仅已归档") && HasText("改名成功"), "Archive filter did not select archived sessions");
window.Resize(new Size(1024, 480), 1);
Frame();
Frame();
Check(Find(e => e.HasClass("session-restore")).GetBoundingClientRect().Bottom <=
    Find(e => e.HasClass("session-list")).GetBoundingClientRect().Bottom + 1 &&
    Find(e => e.HasClass("open-settings")).GetBoundingClientRect().Bottom <= 480,
    "Archive recovery or settings clipped while undo is available");
window.Resize(options.Size, 1);
Frame();
ChooseContext(Find(e => e.HasClass("archived-title")), "取消归档");
Press("session-filter");
Press("session-filter");
Check(!new DesktopPreferences(sandbox.Settings).Archived.Contains("first"), "Restore did not persist");
SelectSession("改名成功");
Reply(OpenReply(commands.OfType<OpenSessionCommand>().Last(), "改名成功", "/workspace", 46));
Press("session-branch");
workspace.TransportFailed(commands.OfType<BranchSessionCommand>().Single(), "分叉失败");
Frame();
Check(!workspace.Opening && workspace.Current?.Id == "first" && HasText("分叉失败"), "Branch failure lost active session");
var openCountBeforeFork = commands.OfType<OpenSessionCommand>().Count();
ChooseContext(SecondRow(), "分叉会话");
var otherFork = commands.OfType<BranchSessionCommand>().Last();
Check(otherFork.SessionId == "second" && workspace.Opening && workspace.Current?.Id == "first" &&
    commands.OfType<OpenSessionCommand>().Count() == openCountBeforeFork, "Inactive branch opened or copied the wrong source");
Reply(new SessionOpenedEvent { Sequence = 46, RequestId = "unrelated-open",
    Snapshot = new("wrong", "迟到响应", "/wrong", 46, [], false, "Test") });
Check(workspace.Opening && workspace.Current?.Id == "first", "Stale open replaced pending branch");
Reply(new SessionOpenedEvent { Sequence = 46, RequestId = otherFork.RequestId,
    Snapshot = new("other-fork", "其他分支", "/second", 46, [], false, "Test") });
Check(workspace.Current?.Id == "other-fork" && workspace.Workspace == "/second", "Inactive branch opened wrong workspace");
SelectSession("改名成功");
Reply(OpenReply(commands.OfType<OpenSessionCommand>().Last(), "改名成功", "/workspace", 46));
Shortcut(PhysicalKey.KeyF, primary | KeyModifiers.Alt);
var branch = commands.OfType<BranchSessionCommand>().Last();
Check(branch.SessionId == "first" && workspace.Opening, "Branch targeted wrong session");
Reply(new SessionOpenedEvent { Sequence = 47, RequestId = branch.RequestId,
    Snapshot = new("branched", "分叉结果", "/workspace", 47, [], false, "Test") });
Check(workspace.Current?.Id == "branched", "Did not open branched session");
// Exercise the composer through the rendered controls with a second provider sharing a model ID.
workspace.RefreshComposer();
var catalogQuery = commands.OfType<ListModelsCommand>().Last();
var providerQuery = commands.OfType<GetProviderConfigCommand>().Last();
var pluginQuery = commands.OfType<GetBuiltInPluginsConfigCommand>().Last();
var presetQuery = commands.OfType<ListPermissionPresetsCommand>().Last();
var skillQuery = commands.OfType<ListSkillsCommand>().Last();
Reply(new ModelsListedEvent
{
    Sequence = 48, RequestId = catalogQuery.RequestId, Providers = ["test", "missing"],
    Models = [new("missing", "reasoner", 12000, 1024, false),
        new("test", "reasoner", 32000, 4096, true, "推理模型",
            ReasoningEfforts: new Dictionary<string, string> { ["low"] = "low", ["xhigh"] = "xhigh" })]
});
Reply(new ProviderConfigEvent { Sequence = 49, RequestId = providerQuery.RequestId, Config = config });
var builtIns = new BuiltInPluginsConfigSnapshot(new(), new(), new(), new(),
    new Dictionary<string, bool> { ["cot-translation"] = true });
Reply(new BuiltInPluginsConfigEvent { Sequence = 50, RequestId = pluginQuery.RequestId, Config = builtIns });
var permissionState = new PermissionPresetState("default", "默认", [new("readonly", "只读", null, true), new("blocked", "不可选", null, false)]);
Reply(new PermissionPresetListedEvent { Sequence = 51, RequestId = presetQuery.RequestId, State = permissionState });
var agentQuery = commands.OfType<ListAgentPresetsCommand>().Last();
var agentList = new AgentPresetsListedEvent { Sequence = 51, RequestId = agentQuery.RequestId,
    Presets = [new("writer", "写作", "整理说明", "Write")] };
Reply(agentList);
Press("composer-agent");
Check(HasText("整理说明"), "Missing agent description");
Press("choose-agent");
Check(commands.Last() is ActivateAgentPresetCommand { Id: "writer" } && !workspace.CanCompose && workspace.ActivePresetId == null,
    "Preset applied before confirmation");
Reply(agentList with { RequestId = commands.Last().RequestId, ActivePresetId = "writer" });
Reply(agentList);
Check(workspace.ActivePresetId == "writer" && HasLabel("composer-agent", "默认预设 · 写作"), "Stale preset list changed selection");
Press("composer-agent");
Press("agent-default");
Check(commands.Last() is ActivateAgentPresetCommand { Id: null }, "Reset preset failed");
workspace.TransportFailed(commands.Last(), "预设失败");
Frame();
Check(workspace.ActivePresetId == "writer" && HasText("预设失败"), "Rejected preset replaced selection");
Click(Find(e => e.Id == "composer-team"));
Check(commands.Last() is UpdateBuiltInPluginsConfigCommand { AgentTeamEnabled: true, ReasoningEffort: null, ExperimentalFlags: null } &&
    !workspace.TeamEnabled, "Team toggle changed unrelated configuration");
Reply(new BuiltInPluginsConfigEvent { Sequence = 51, RequestId = commands.Last().RequestId, Saved = true,
    Config = builtIns with { AgentTeamEnabled = true } });
Reply(new BuiltInPluginsConfigEvent { Sequence = 51, RequestId = pluginQuery.RequestId, Config = builtIns with { AgentTeamEnabled = false } });
Check(workspace.TeamEnabled && Find(e => e.Id == "composer-team").GetAttribute("aria-checked") == "true", "Team state lost");
Click(Find(e => e.Id == "composer-team"));
Check(commands.Last() is UpdateBuiltInPluginsConfigCommand { AgentTeamEnabled: false }, "Team toggle did not request disable");
workspace.TransportFailed(commands.Last(), "团队切换失败");
Frame();
Check(workspace.TeamEnabled && Find(e => e.Id == "composer-team").GetAttribute("aria-checked") == "true", "Team rejection changed switch");
SendSlash("/model");
Check(HasText("切换全局模型"), "Slash model picker missing");
Press("tools-close");
Press("composer-model");
Check(!HasText("missing ·") && HasText("推理模型") && HasText("上下文 32000 · 最大输出 4096 tokens · 推理"), "Unconfigured provider leaked into model picker");
Fill("composer-model-query", "reasoner");
Press("choose-model");
var modelChange = commands.OfType<UpdateProviderConfigCommand>().Last();
Check(modelChange is { ProviderId: "test", Model: "reasoner", ApiKey: null, ClearApiKey: false } &&
    workspace.ModelName == "test-model" && !workspace.CanCompose, "Model switch lost provider or became optimistic");
Reply(new ProviderConfigEvent { Sequence = 52, RequestId = modelChange.RequestId, Saved = true, Config = config with { Model = "reasoner" } });
Reply(new ProviderConfigEvent { Sequence = 53, RequestId = providerQuery.RequestId, Config = config });
Check(workspace.ModelName == "reasoner" && workspace.CanCompose, "Stale provider reply undid selection");
Press("composer-effort");
Check(!Elements(host.Root.RootElement).Any(e => e.HasClass("effort-medium")), "Unsupported effort offered");
Press("effort-xhigh");
var effortChange = commands.OfType<UpdateBuiltInPluginsConfigCommand>().Last();
Check(effortChange is { ReasoningEffort: "xhigh", ExperimentalFlags: null, Subagent: null }, "Effort changed unrelated settings");
Reply(new BuiltInPluginsConfigEvent { Sequence = 54, RequestId = effortChange.RequestId, Saved = true, Config = builtIns with { ReasoningEffort = "xhigh" } });
Check(HasLabel("composer-effort", "推理 · 极高"), "Effort receipt not rendered");
SendSlash("/permission readonly");
Check(HasText("确认切换到只读"), "Permission command skipped confirmation");
Press("tools-close");
Press("composer-permissions");
var beforePreset = commands.Count;
workspace.SwitchPermission("blocked");
Press("choose-permission");
Check(commands.Count == beforePreset && HasText("确认切换到只读"), "Permission switch skipped eligibility or confirmation");
Press("choose-permission");
var presetChange = commands.OfType<SwitchPermissionPresetCommand>().Last();
Check(presetChange is { SessionId: null, Key: "readonly" }, "Permission switch had wrong scope");
Reply(new PermissionPresetListedEvent { Sequence = 55, RequestId = presetChange.RequestId, State = permissionState with { CurrentKey = "readonly", CurrentName = "只读" } });
Check(workspace.Permissions?.CurrentKey == "readonly", "Permission reply not applied");

InvokeMenu("编辑/设置会话目标…");
Fill("composer-objective", "完成回归");
Press("goal-save");
var createGoal = commands.OfType<UpdateGoalCommand>().Last();
Check(createGoal is { SessionId: "branched", Action: GoalCommandAction.Create, Objective: "完成回归" }, "Incorrect goal creation");
var goalSnapshot = new SessionGoalSnapshot("g", 1, "完成回归", GoalPhaseKind.Active, 1, 8);
void GoalReply(SessionGoalSnapshot? goal, string? error = null) => Reply(new GoalUpdatedEvent
{
    Sequence = 56, RequestId = commands.OfType<UpdateGoalCommand>().Last().RequestId,
    SessionId = "branched", Goal = goal, Error = error
});
GoalReply(goalSnapshot);
Check(HasText("完成回归") && HasText("第 1/8 轮"), "Goal strip missing");
Press("composer-goal");
Fill("composer-objective", "回归并复查");
Press("goal-save");
Check(commands.Last() is UpdateGoalCommand { Action: GoalCommandAction.Edit, Objective: "回归并复查" }, "Goal edit missing");
goalSnapshot = goalSnapshot with { Objective = "回归并复查", Revision = 2 };
GoalReply(goalSnapshot);
void ChangePhase(string css, GoalCommandAction action, GoalPhaseKind phase)
{
    Press("composer-goal");
    Press(css);
    Check(commands.Last() is UpdateGoalCommand cmd && cmd.Action == action, "Incorrect goal action " + action);
    goalSnapshot = goalSnapshot with { Phase = phase, Revision = goalSnapshot.Revision + 1 };
    GoalReply(goalSnapshot);
}
ChangePhase("goal-pause", GoalCommandAction.Pause, GoalPhaseKind.Paused);
ChangePhase("goal-resume", GoalCommandAction.Resume, GoalPhaseKind.Active);
ChangePhase("goal-complete", GoalCommandAction.Complete, GoalPhaseKind.Complete);
Press("composer-goal");
Press("goal-clear");
Check(!workspace.GoalPending("branched"), "Clear skipped confirmation");
Press("goal-clear");
Check(commands.Last() is UpdateGoalCommand { Action: GoalCommandAction.Clear }, "Clear was not sent");
GoalReply(null);
Check(!HasText("回归并复查"), "Goal remained after clear");

Reply(new SkillsListedEvent { Sequence = 57, RequestId = skillQuery.RequestId,
    Skills = [new("review", "检查变更", null, "local", true, true),
              new("REVIEW", "重复项", null, "local", true, true),
              new("private", "内部技能", null, "local", false, true)] });
Press("composer-skills");
Check(workspace.Skills.Count == 1 && HasText("检查变更") && !HasText("内部技能"), "Wrong skill list");
Press("choose-skill");
Check(workspace.Current!.Draft == "/review ", "Skill selection did not insert slash command");
var skillComposer = Elements(host.Root.RootElement).SelectMany(Owners).OfType<ChatComposer>().First();
skillComposer.SetText("/rev");
Frame();
Press("skill-suggestion");
skillComposer.SetText("/review 检查本轮");
Frame();
Click(Elements(Find(e => e.GetAttribute("data-slot") == "arc-chat-composer"))
    .First(e => e.Tag == "button" && e.GetAttribute("aria-label") == "发送"));
Check(commands.Last() is StartTurnCommand { SessionId: "branched", Input: "请调用 skill「review」并按其说明处理：检查本轮" }, "Skill prompt lost its arguments");
Reply(new TurnStartedEvent { Sequence = 58, SessionId = "branched", TurnId = "run" });
Reply(new ItemAddedEvent { Sequence = 59, SessionId = "branched", TurnId = "run",
    Item = new ToolCallItem { Id = "skill-result", At = now, ToolName = "skill", InvocationId = "invocation",
        Status = ToolCallStatus.Succeeded, ArgumentsJson = """{"name":"review","arguments":"检查本轮"}""",
        ResultText = "第一行摘要\n技能详情正文" } });
Check(HasText("已加载") && HasText("第一行摘要") && !HasText("技能详情正文"), "Skill summary missing");
Press("skill-details");
Check(HasText("技能详情正文") && HasText("检查本轮"), "Skill card lost its output");
Reply(new ItemAddedEvent { Sequence = 59, SessionId = "branched", TurnId = "run",
    Item = new AssistantMessageItem { Id = "reply", At = now, Text = "结果" } });
Press("feedback-up");
var vote = commands.OfType<SubmitFeedbackCommand>().Single();
Check(vote is { Rating: FeedbackRating.Up, SessionId: "branched", ItemId: "reply" }, "Wrong feedback target");
workspace.Delivered(vote);
Frame();
Check(HasLabel("feedback-up", "撤销有用"), "Feedback delivery not reflected");
Press("feedback-down");
Fill("feedback-reply", "缺少依据");
Press("feedback-submit");
var negative = commands.OfType<SubmitFeedbackCommand>().Last();
Check(negative is { Rating: FeedbackRating.Down, Reason: "缺少依据" }, "Negative feedback omitted reason");
workspace.Delivered(negative);
Frame();
Press("feedback-down");
Check(commands.Last() is SubmitFeedbackCommand { Rating: FeedbackRating.None }, "Feedback withdrawal failed");
workspace.Delivered(commands.Last());
Reply(new ItemAddedEvent { Sequence = 60, SessionId = "branched", TurnId = "run",
    Item = new ReasoningItem { Id = "think", At = now, Text = "Inspect the output" } });
Press("work-toggle");
Press("reasoning-toggle");
Press("reasoning-translate");
var translation = commands.OfType<TranslateTextCommand>().Single();
Check(translation is { SessionId: "branched", ItemId: "think", Text: "Inspect the output", TargetLanguage: "zh-Hans", Provider: "auto" }, "Wrong translation command");
Reply(new TextTranslatedEvent { Sequence = 61, RequestId = translation.RequestId, ItemId = "think", SessionId = "branched", Error = "稍后重试" });
Check(HasText("稍后重试"), "Translation failure not rendered");
Press("reasoning-translate");
var translated = new TextTranslatedEvent { Sequence = 62, RequestId = commands.Last().RequestId,
    ItemId = "think", SessionId = "branched", TranslatedText = "核对输出" };
Reply(translated);
Check(HasText("核对输出"), "Missing translated text");
Reply(new TurnCompletedEvent { Sequence = 63, SessionId = "branched", TurnId = "run", Status = TurnStatus.Completed });
// Request IDs, item IDs and the original reasoning text must all agree.
Press("reasoning-translate");
var originalTranslation = commands.Last().RequestId;
Reply(new ItemUpdatedEvent { Sequence = 64, SessionId = "branched",
    Item = new ReasoningItem { Id = "think", At = now, Text = "Different reasoning" } });
Reply(translated with { RequestId = originalTranslation, Sequence = 65, TranslatedText = "旧文本翻译" });
Check(!HasText("旧文本翻译") && !HasText("核对输出"), "A stale translation survived a source edit");
Press("reasoning-translate");
var pendingTranslation = commands.Last().RequestId;
workspace.RefreshSkills();
var previousSkills = commands.OfType<ListSkillsCommand>().Last();
workspace.Open("second");
Reply(OpenReply(commands.OfType<OpenSessionCommand>().Last(), "第二会话", "/second", 66));
var nextSkills = commands.OfType<ListSkillsCommand>().Last();
Check(nextSkills.Workspace == "/second", "Skills were not scoped to the new workspace");
Reply(new ItemAddedEvent { Sequence = 67, SessionId = "second", TurnId = "run2",
    Item = new ReasoningItem { Id = "think", At = now, Text = "Different reasoning" } });
Reply(translated with { RequestId = pendingTranslation, Sequence = 68, TranslatedText = "其他会话翻译" });
Press("reasoning-toggle");
Check(!HasText("其他会话翻译") && workspace.Current!.Translations.Count == 0, "Late translation crossed sessions");
Reply(new SkillsListedEvent { Sequence = 69, RequestId = previousSkills.RequestId,
    Skills = [new("old-skill", "旧技能", null, "local", true, true)] });
Check(workspace.Skills.Count == 0, "Late skill result leaked into new workspace");
Reply(new SkillsListedEvent { Sequence = 70, RequestId = nextSkills.RequestId,
    Skills = [new("manual", "用户触发", null, "local", true, false)] });
Check(workspace.Submit("/manual execute", ["guide.md"]) && commands.Last() is StartTurnCommand
    { UserSkill: "manual", Input: "/manual execute", Attachments: ["guide.md"] }, "Manual skill was incorrectly expanded");
workspace.TransportFailed(commands.Last(), "模拟失败");
Frame();
Check(workspace.Current?.Draft == "/manual execute" && workspace.CanCompose, "Skill retry lost the original draft");
workspace.SwitchEffort("");
Check(commands.Last() is UpdateBuiltInPluginsConfigCommand { ReasoningEffort: "" }, "Default effort reset missing");
workspace.TransportFailed(commands.Last(), "强度更新失败");
Frame();
Check(workspace.Effort == "xhigh" && workspace.CanCompose && HasText("强度更新失败"), "Rejected setting changed the effective effort");
workspace.ChangeGoal(GoalCommandAction.Create, "失败演练");
Reply(new GoalUpdatedEvent { Sequence = 71, SessionId = "second",
    RequestId = commands.Last().RequestId, Error = "目标更新失败" });
Check(workspace.Current?.Goal == null && HasText("目标更新失败") && !workspace.GoalPending("second"), "Failed goal remained pending");
// Toolbar compaction must not consume the chat draft or become a normal turn.
Reply(new UsageReportedEvent { Sequence = 71, SessionId = "second", EstimatedContextTokens = 800,
    ContextWindowTokens = 1000, CumulativeInputTokens = 3000 });
var turnsBeforeCompact = commands.OfType<StartTurnCommand>().Count();
Press("composer-compact");
Fill("compact-instruction", "  保留接口契约  ");
Press("compact-start");
Check(commands.Last() is CompactSessionCommand { SessionId: "second", Instruction: "保留接口契约" }
    && HasText("正在发送压缩请求") && !workspace.CanCompose && workspace.Current?.Draft == "/manual execute",
    "Toolbar compaction lost its instruction or overwrote the chat draft");
var firstCompact = (CompactSessionCommand)commands.Last();
Press("composer-compact");
Check(!workspace.Compact(null) && !workspace.Submit("duplicate", null) && commands.Last() == firstCompact,
    "Duplicate compact or concurrent turn allowed");
workspace.Delivered(firstCompact);
Frame();
Check(HasText("正在等待压缩结果") && Find(e => e.HasClass("composer-compact")).GetAttribute("aria-busy") == "true",
    "Missing in-flight compact status");
var compactReply = new SessionCompactedEvent { Sequence = 71, RequestId = firstCompact.RequestId,
    SessionId = "second", Applied = true, RemovedMessages = 5, EstimatedTokensBefore = 800, EstimatedTokensAfter = 200 };
Reply(compactReply with { Applied = false, Error = "摘要生成失败" });
Check(HasText("摘要生成失败") && workspace.CanCompose && workspace.Current?.Usage?.EstimatedContextTokens == 800,
    "Failure changed usage or left composer locked");
Press("compact-retry");
var retryCompact = (CompactSessionCommand)commands.Last();
Check(retryCompact.RequestId != firstCompact.RequestId && retryCompact.Instruction == firstCompact.Instruction,
    "Retry lost focus or reused the old request ID");
Reply(compactReply);
Check(!workspace.CanCompose && workspace.Current?.Usage?.EstimatedContextTokens == 800, "Old reply completed a retry");
Reply(compactReply with { RequestId = retryCompact.RequestId });
workspace.Delivered(retryCompact);
Frame();
Check(workspace.CanCompose && HasText("合并 5 条") && HasText("800 → 200") &&
    workspace.Current?.Usage is { EstimatedContextTokens: 200, MessageTokens: 200, WindowRatio: 0.2, CumulativeInputTokens: 3000 }
    && workspace.Current.Draft == "/manual execute", "Compaction did not preserve usage and chat draft");
Press("compact-dismiss");
void SendSlash(string text)
{
    Elements(host.Root.RootElement).SelectMany(Owners).OfType<ChatComposer>().First().SetText(text);
    Frame();
    Click(Elements(Find(e => e.GetAttribute("data-slot") == "arc-chat-composer"))
        .First(e => e.Tag == "button" && e.GetAttribute("aria-label") == "发送"));
}
Elements(host.Root.RootElement).SelectMany(Owners).OfType<ChatComposer>().First().SetText("/comp");
Frame();
Press("compact-suggestion");
Check(workspace.Current?.Draft == "/compact ", "Compact autocomplete failed");
SendSlash("/compact  保留未完成事项");
Check(commands.Last() is CompactSessionCommand { Instruction: "保留未完成事项" }, "Slash focus missing");
workspace.TransportFailed(commands.Last(), "连接中断");
Frame();
Check(HasText("连接中断") && workspace.CanCompose, "Transport failure left compact pending");
Press("compact-retry");
Check(commands.Last() is CompactSessionCommand { Instruction: "保留未完成事项" }, "Transport retry lost instruction");
Reply(compactReply with { RequestId = commands.Last().RequestId, Applied = false, Diagnostic = "历史太短，无需压缩" });
Check(HasText("历史太短") && !Elements(host.Root.RootElement).Any(e => e.HasClass("compact-retry"))
    && workspace.Current?.Usage?.EstimatedContextTokens == 200, "No-op was reported as failure or changed usage");
SendSlash("/compact");
Check(commands.Last() is CompactSessionCommand { Instruction: null } && workspace.Current?.Draft == ""
    && commands.OfType<StartTurnCommand>().Count() == turnsBeforeCompact, "Default compact became a chat message");
Reply(new CommandFailedEvent { Sequence = 71, RequestId = commands.Last().RequestId, Reason = CommandFailureReason.Failed,
    Message = "压缩不可用" });
Check(HasText("压缩不可用") && workspace.CanCompose, "Command failure did not release compact");
Press("compact-dismiss");
Press("open-plugins");
Press("admin-Voice");
Check(commands.Last() is GetVoiceStatusCommand, "Voice settings did not request status");
var voiceState = new VoiceStatusEvent { Sequence = 100, RequestId = commands.Last().RequestId, Language = "auto",
    Provider = "apple-speech", ModelOrigin = "auto", MicPermission = "authorized", SpeechPermission = "not-determined",
    HasCloudApiKey = true, CloudModel = "whisper-1", CloudEndpoint = "https://example.test/audio/transcriptions" };
Reply(voiceState);
Check(HasText("麦克风 已授权") && HasText("系统语音 尚未请求"), "Missing voice permissions");
Press("voice-toggle");
Check(commands.Last() is UpdateBuiltInPluginsConfigCommand flags && flags.ExperimentalFlags?["voice-input"] == true,
    "Voice toggle did not target the voice experiment");
var voiceEnabled = builtIns with { ExperimentalFlags = new Dictionary<string,bool> { ["voice-input"] = true, ["cot-translation"] = true } };
Reply(new BuiltInPluginsConfigEvent { Sequence = 101, RequestId = commands.Last().RequestId, Saved = true, Config = voiceEnabled });
Press("voice-provider-cloud-whisper");
CheckNarrowActions("voice", "voice-save", "voice-clear-key", "voice-provider-cloud-whisper");
Press("voice-clear-key");
Check(HasText("云端 Whisper 的 API 密钥"), "Voice credential confirmation did not identify service");
Press("admin-confirm-cancel");
Press("voice-language-zh");
Press("voice-save");
Check(commands.Last() is UpdateVoiceConfigCommand { Provider: "cloud-whisper", Language: "zh", CloudModel: "whisper-1",
    CloudApiKey: null, CloudEndpoint: "https://example.test/audio/transcriptions" }, "Cloud save lost settings or replaced secret");
voiceState = voiceState with { Sequence = 102, Provider = "cloud-whisper", Language = "zh", Ready = true };
Reply(voiceState with { RequestId = commands.Last().RequestId });
Press("voice-provider-sensevoice-local");
Press("voice-origin-mirror");
Press("voice-save");
Check(commands.Last() is UpdateVoiceConfigCommand { Provider: "sensevoice-local", ModelOrigin: "https://hf-mirror.com",
    CloudApiKey: null, CloudEndpoint: null }, "Local save modified cloud settings");
voiceState = voiceState with { Sequence = 103, Provider = "sensevoice-local", ModelOrigin = "https://hf-mirror.com", Ready = false };
Reply(voiceState with { RequestId = commands.Last().RequestId });
window.Resize(new Size(640, 480), 1);
Frame();
CheckResultVisible("voice-prepare");
Press("voice-prepare");
Check(commands.Last() is PrepareVoiceModelCommand { ModelOrigin: "https://hf-mirror.com" }, "Preparation lost model origin");
var progress = voiceState with { Sequence = 104, RequestId = commands.Last().RequestId, Preparing = true,
    PrepareProgress = .15, PrepareMessage = "正在下载模型" };
Reply(progress);
Reply(progress with { Sequence = 105, PrepareProgress = .45 });
Reply(progress);
Check(HasText("正在下载模型") && Find(e => e.GetAttribute("aria-label") == "模型准备进度").GetAttribute("aria-valuenow") == "0.45",
    "Voice progress regressed or did not update");
CheckResultVisible("voice-cancel-prepare");
Press("voice-cancel-prepare");
window.Resize(options.Size, 1);
Frame();
Check(commands.Last() is CancelVoicePrepareCommand && workspace.CancellingVoice, "Cancel command missing");
Reply(progress with { Sequence = 106, RequestId = commands.Last().RequestId });
Check(workspace.PreparingVoice && workspace.CancellingVoice, "Cancel acknowledgement ended preparation early");
Reply(voiceState with { Sequence = 107, RequestId = progress.RequestId, PrepareMessage = "已取消模型下载" });
Reply(progress with { Sequence = 108 });
Check(!workspace.PreparingVoice && HasText("已取消模型下载"), "Late progress resumed a cancelled preparation");
Press("voice-prepare");
Reply(voiceState with { Sequence = 109, RequestId = commands.Last().RequestId, Error = "校验失败" });
Check(HasText("校验失败") && !workspace.PreparingVoice, "Model failure blocked retry");
Press("voice-prepare");
var preparingId = commands.Last().RequestId;
Press("admin-back");
Reply(voiceState with { Sequence = 110, RequestId = preparingId, SenseVoiceModelsCached = true, Ready = true });
Check(workspace.Voice?.Ready == true && workspace.VoiceEnabled, "Leaving settings lost model readiness");
var turnsBeforeVoice = commands.OfType<StartTurnCommand>().Count();
Press("voice-record");
AwaitText("录音中");
Check(Find(e => e.GetAttribute("aria-label") == "麦克风电平").GetAttribute("aria-valuenow") == "0.4", "Mic level absent");
Press("voice-cancel");
Check(microphone is { Cancelled: true, Disposed: true } && !commands.OfType<TranscribeVoiceCommand>().Any(),
    "Cancelled audio was submitted");
Press("voice-record");
var draining = microphone!;
var lateAudio = draining.StopAndReadWavAsync().Result;
draining.PendingStop = new();
Press("voice-stop");
Check(HasText("正在读取音频"), "Stop did not enter the pending state");
Press("voice-cancel");
Press("voice-record");
draining.PendingStop.SetResult(lateAudio);
draining.Deny();
Frame();
Check(draining is { Cancelled: true, Disposed: true } && microphone is { Disposed: false } &&
    HasText("录音中") && !commands.OfType<TranscribeVoiceCommand>().Any(), "Cancelled audio or error reached a new recording");
microphone!.Deny();
AwaitText("麦克风权限被拒绝");
Check(microphone.Disposed, "Recorder not released on error");
Elements(host.Root.RootElement).SelectMany(Owners).OfType<ChatComposer>().First().SetText("已有草稿");
Frame();
TranscribeVoiceCommand RecordVoice()
{
    Press("voice-record");
    Press("voice-stop");
    AwaitText("正在转写语音");
    return (TranscribeVoiceCommand)commands.Last();
}
var speech = RecordVoice();
Check(speech is { SessionId: "second", Provider: "sensevoice-local", Language: "zh" } &&
    Convert.FromBase64String(speech.AudioBase64).Length == 364, "Wrong voice transport");
var transcript = new VoiceTranscribedEvent { Sequence = 111, RequestId = speech.RequestId, SessionId = "second", Text = "语音内容" };
Reply(transcript with { Error = "转写异常" });
Check(HasText("转写异常") && workspace.Current?.Draft == "已有草稿", "Failed transcription changed draft");
var retrySpeech = RecordVoice();
Reply(transcript);
Check(workspace.Transcribing("second"), "Stale speech result consumed retry");
Reply(transcript with { RequestId = retrySpeech.RequestId });
Check(workspace.Current?.Draft == "已有草稿 语音内容" && commands.OfType<StartTurnCommand>().Count() == turnsBeforeVoice,
    "Voice did not append to draft or auto-submitted it");
Check(Elements(host.Root.RootElement).SelectMany(Owners).OfType<ChatComposer>().First().Text == "已有草稿 语音内容",
    "Transcript did not reach the displayed composer");
var foreignSpeech = RecordVoice();
Reply(transcript with { RequestId = foreignSpeech.RequestId, SessionId = "other" });
Check(HasText("转写结果与会话不匹配") && workspace.Current?.Draft == "已有草稿 语音内容", "Wrong voice session accepted");
var awaySpeech = RecordVoice();
workspace.Open("first");
Reply(OpenReply(commands.OfType<OpenSessionCommand>().Last(), "第一会话", "/workspace", 111));
Reply(transcript with { RequestId = awaySpeech.RequestId, Text = "后台转写" });
Check(!workspace.Current!.Draft.Contains("后台转写"), "Speech leaked into a different session");
workspace.Open("second");
Reply(OpenReply(commands.OfType<OpenSessionCommand>().Last(), "第二会话", "/second", 111));
Check(workspace.Current?.Draft == "已有草稿 语音内容 后台转写", "Inactive session lost speech");
var wrongRate = Convert.FromBase64String(speech.AudioBase64);
System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(wrongRate.AsSpan(24), 44100);
Check(!workspace.Transcribe("second", new byte[64]) && !workspace.Transcribe("second", wrongRate), "Invalid WAV was sent");
Frame();
Check(HasText("16 kHz PCM WAV"), "Missing WAV validation notice");
Press("voice-record");
Press("open-plugins");
Check(microphone!.Disposed, "Leaving the composer kept the microphone open");
Press("admin-Voice");
Reply(voiceState with { Sequence = 112, RequestId = commands.Last().RequestId, Ready = true });
Press("voice-toggle");
Reply(new BuiltInPluginsConfigEvent { Sequence = 113, RequestId = commands.Last().RequestId, Saved = true, Config = builtIns });
Press("admin-back");
Check(!workspace.VoiceEnabled && !Elements(host.Root.RootElement).Any(e => e.HasClass("voice-record")), "Disabled microphone remained visible");
Press("open-plugins");
Press("admin-BuiltIns");
Reply(new BuiltInPluginsConfigEvent { Sequence = 114, RequestId = commands.Last().RequestId, Config = builtIns });
Press("cua-settings");
Check(commands.Last() is GetCuaStatusCommand { IncludeRunningApps: false }, "CUA opened without a private status query");
var cua = new CuaStatusEvent { Sequence = 115, RequestId = commands.Last().RequestId, Platform = "macos",
    Supported = true, HelperReady = true, AccessibilityGranted = true, HelperBundlePath = "/test/DougongComputerUse.app" };
Reply(cua);
Check(HasText("辅助功能 · 已允许") && HasText("屏幕录制 · 未允许") && HasText("/test/DougongComputerUse.app"), "Missing permission detail");
Press("cua-accessibility");
Check(commands.Last() is OpenCuaPrivacySettingsCommand { Pane: "accessibility" }, "Wrong accessibility pane");
Reply(new CommandFailedEvent { Sequence = 116, RequestId = commands.Last().RequestId, Message = "无法打开面板", Reason = CommandFailureReason.Failed });
Check(HasText("无法打开面板"), "CUA open error was hidden");
Press("cua-screen_recording");
Check(commands.Last() is OpenCuaPrivacySettingsCommand { Pane: "screen_recording" }, "Wrong recording pane");
Reply(cua with { RequestId = commands.Last().RequestId });
Check(HasText("屏幕录制 · 未允许"), "Opening settings implicitly granted permission");
Press("admin-refresh");
Reply(cua with { RequestId = commands.Last().RequestId, ScreenRecordingGranted = true });
Check(HasText("屏幕录制 · 已允许"), "CUA refresh failed");
var beforeInvalid = commands.Count;
Fill("cua-id", "bad id");
Press("cua-grant");
Check(!Elements(host.Root.RootElement).Any(e => e.HasClass("admin-confirm-ok")), "Invalid app prompted for a grant");
Check(commands.Count == beforeInvalid && HasText("请输入有效的 Bundle ID"), "Invalid bundle identifier submitted");
window.Resize(new Size(640, 480), 1);
Frame();
Press("cua-list");
Check(commands.Last() is GetCuaStatusCommand { IncludeRunningApps: true }, "Missing explicit running app query");
Reply(cua with { RequestId = commands.Last().RequestId, RunningApps = [new("com.example.notes", "Notes")] });
CheckResultVisible("cua-select");
Press("cua-select");
CheckResultVisible("cua-grant");
window.Resize(options.Size, 1);
Frame();
var beforeGrant = commands.Count;
Press("cua-grant");
Check(host.Root.Overlay.Layers.Any(l => Elements(l).Any(n => n.Role == Role.Dialog && n.TextContent?.Contains("确认长期授权") == true)), "CUA grant did not open confirmation Dialog");
Press("admin-confirm-cancel");
Fill("cua-name", "Notebook");
Press("cua-grant");
Check(commands.Count == beforeGrant && HasText("确认长期授权") && HasText("Notebook · com.example.notes") && HasText("所有会话生效"), "App edit reused an earlier confirmation");
Press("admin-confirm-ok");
Check(commands.Last() is SetCuaAppAuthorizationCommand { Authorized: true, BundleId: "com.example.notes", AppName: "Notebook" }
    && HasText("暂无已授权应用"), "Invalid or optimistic grant");
Reply(cua with { RequestId = commands.Last().RequestId });
Check(HasText("授权状态未按预期更新"), "Unacknowledged grant reported success");
Press("cua-grant");
Press("admin-confirm-ok");
var cuaGranted = cua with { RequestId = commands.Last().RequestId, AuthorizedApps = [new("com.example.notes", "Notebook", "always", now)] };
Reply(cuaGranted);
Check(HasText("Notebook · com.example.notes · 长期"), "Grant missing");
Press("cua-revoke");
Check(commands.Last() is SetCuaAppAuthorizationCommand { Authorized: true } && HasText("将对「Notebook · com.example.notes」"), "Revoke confirmation omitted target");
Press("admin-confirm-ok");
Check(commands.Last() is SetCuaAppAuthorizationCommand { Authorized: false, BundleId: "com.example.notes" }, "Wrong revoke target");
Reply(cua with { RequestId = commands.Last().RequestId });
Check(HasText("已撤销 com.example.notes") && HasText("暂无已授权应用"), "Grant still present");
Press("admin-refresh");
var lateCua = commands.Last().RequestId;
Press("admin-Appearance");
Press("admin-ComputerUse");
Reply(cuaGranted with { RequestId = lateCua });
Check(!HasText("Notebook"), "Stale CUA reply applied");
Reply(cua with { RequestId = commands.Last().RequestId, Supported = false, HelperReady = false, Platform = "Linux", Error = "仅支持 macOS",
    AuthorizedApps = [new("com.example.notes", "Notebook", "session", now)] });
Check(HasText("仅支持 macOS") && HasText("Notebook · com.example.notes · 会话") &&
    !Elements(host.Root.RootElement).Any(e => e.HasClass("cua-grant") || e.HasClass("cua-accessibility")), "Unsupported CUA controls");
Press("cua-revoke");
Press("admin-confirm-ok");
Check(commands.Last() is SetCuaAppAuthorizationCommand { Authorized: false, BundleId: "com.example.notes" },
    "Existing authorizations cannot be cleared on an unsupported host");
Reply(new CommandFailedEvent { Sequence = 117, RequestId = commands.Last().RequestId, Message = "无法写入授权文件", Reason = CommandFailureReason.Failed });
Check(HasText("无法写入授权文件") && HasText("Notebook · com.example.notes · 会话"), "Failed revoke removed authorization");
Press("admin-back");
var dataDir = Path.GetDirectoryName(sandbox.Settings)!;
var importPath = Path.Combine(dataDir, "conversations.zip");
using (var archive = System.IO.Compression.ZipFile.Open(importPath, System.IO.Compression.ZipArchiveMode.Create))
using (var writer = new StreamWriter(archive.CreateEntry("conversations.json").Open()))
    writer.Write("""[{"title":"Example","messages":[{"role":"user","content":"hello"}]}]""");
Press("open-session-data");
Press("export-zip");
Check(HasText("有效的保存目录"), "Export accepted a missing directory");
Fill("export-dir", dataDir);
Press("export-zip");
Check(commands.Last() is ExportSessionLogCommand { SessionId: "second", Format: "zip" }
    && HasText("正在读取会话日志"), "Wrong ZIP export scope");
var exported = new SessionLogExportedEvent { Sequence = 71, RequestId = commands.Last().RequestId, SessionId = "second",
    FileName = "../untrusted.zip", ZipBase64 = Convert.ToBase64String(File.ReadAllBytes(importPath)), ArchiveEntryCount = 1 };
Reply(exported);
AwaitText("日志已保存到");
var zipPath = Path.Combine(dataDir, "session-second.zip");
Check(File.ReadAllBytes(zipPath).SequenceEqual(File.ReadAllBytes(importPath)), "ZIP content changed");
Press("export-zip");
Check(HasText("同名文件已存在") && !workspace.ManagingSession, "Export would overwrite existing log");
Press("export-jsonl");
Check(commands.Last() is ExportSessionLogCommand { Format: "jsonl" }, "Missing raw JSONL export");
Reply(exported with { RequestId = commands.Last().RequestId, Error = "日志不可用" });
Check(HasText("日志不可用") && !workspace.ManagingSession, "Export error left session management blocked");
Press("export-jsonl");
const string rawLog = "{\"text\":\"日志\"}\n";
Reply(exported with { RequestId = commands.Last().RequestId, Content = rawLog, ZipBase64 = null });
AwaitText("second.jsonl");
Check(File.ReadAllText(Path.Combine(dataDir, "second.jsonl")) == rawLog, "Export altered JSONL");
Fill("import-file", importPath);
Fill("import-dir", dataDir);
Press("import-start");
Check(commands.Last() is ImportSessionsCommand importing && importing.ZipPath == importPath && importing.Workspace == dataDir,
    "Import target or ZIP missing");
Reply(new SessionsImportedEvent { Sequence = 71, RequestId = commands.Last().RequestId,
    ImportedCount = 1, SessionIds = ["imp-1"], Error = "后续条目损坏" });
Check(HasText("已导入 1 个会话") && HasText("后续条目损坏") && commands.Last() is ListSessionsCommand,
    "Partial import hid errors or did not refresh");
var refreshed = new SessionListedEvent { Sequence = 71, RequestId = commands.Last().RequestId,
    Sessions = [new("second", "第二会话", "/second", now, 1, false), new("imp-1", "Example", dataDir, now, 1, false)] };
Reply(refreshed);
Press("session-delete");
Check(HasText("确认永久删除") && commands.Last() is ListSessionsCommand, "Session deleted without confirmation");
Press("admin-confirm-cancel");
Press("session-delete");
Press("admin-confirm-ok");
Check(commands.Last() is DeleteSessionCommand { SessionId: "second" } && !workspace.CanCompose, "Delete target or lock incorrect");
Reply(new CommandFailedEvent { Sequence = 71, RequestId = commands.Last().RequestId, Reason = CommandFailureReason.Failed,
    Message = "删除失败" });
Check(HasText("删除失败") && workspace.Current?.Id == "second" && workspace.CanCompose, "Delete failure discarded conversation");
Press("admin-Automation");
Check(commands.Last() is ListScheduledTasksCommand, "Missing scheduled task list");
var schedules = new ScheduledTasksListedEvent { Sequence = 71, RequestId = commands.Last().RequestId, Tasks = [] };
Reply(schedules);
Press("schedule-new");
Fill("schedule-name", "Daily review");
Fill("schedule-prompt", "Check new changes");
Fill("schedule-dir", dataDir);
Fill("schedule-interval", "0");
Press("schedule-save");
Check(HasText("10080"), "Invalid interval accepted");
Fill("schedule-interval", "30");
Fill("schedule-first", "2031-12-01 10:30");
Press("schedule-enabled");
Press("schedule-save");
Check(commands.Last() is SaveScheduledTaskCommand { Task: { Id: "", Name: "Daily review", Enabled: true,
    Prompt: "Check new changes", IntervalMinutes: 30, FirstRunAt.Hour: 10 } }, "Incomplete schedule creation");
var scheduled = ((SaveScheduledTaskCommand)commands.Last()).Task with { Id = "daily" };
Reply(schedules with { RequestId = commands.Last().RequestId, Tasks = [scheduled] });
Press("schedule-toggle");
Check(commands.Last() is SaveScheduledTaskCommand { Task: { Id: "daily", Enabled: false } }, "Pause failed");
scheduled = scheduled with { Enabled = false };
Reply(schedules with { RequestId = commands.Last().RequestId, Tasks =
    [scheduled with { Id = "first-task" }, scheduled with { Id = "another-task" }, scheduled] });
window.Resize(new Size(640, 480), 1);
Frame();
Click(Elements(host.Root.RootElement).Last(e => e.HasClass("schedule-edit")));
CheckResultVisible("schedule-save");
CheckResultVisible("schedule-close");
window.Resize(options.Size, 1);
Frame();
Fill("schedule-name", "Updated");
scheduled = scheduled with { LastStatus = "已完成", LastRunAt = now, LastRunSessionId = "imp-1" };
Reply(schedules with { RequestId = null, Tasks = [scheduled] });
Press("schedule-save");
Check(commands.Last() is SaveScheduledTaskCommand { Task: { Name: "Updated", LastRunSessionId: "imp-1", Enabled: false } },
    "A push clobbered schedule edits or save lost execution metadata");
Reply(schedules with { RequestId = commands.Last().RequestId, Error = "保存失败" });
Check(HasText("保存失败"), "Schedule save error missing");
Press("schedule-save");
scheduled = ((SaveScheduledTaskCommand)commands.Last()).Task;
Reply(schedules with { RequestId = commands.Last().RequestId, Tasks = [scheduled] });
Press("admin-confirm");
Press("admin-confirm-ok");
Check(commands.Last() is RunScheduledTaskCommand { Id: "daily" }, "Missing task run");
Reply(schedules with { RequestId = commands.Last().RequestId, Tasks = [scheduled] });
Check(HasText("已提交执行请求"), "Task submission incorrectly presented as completion");
Reply(schedules with { RequestId = null, Tasks = [scheduled with { LastStatus = "失败 · 模拟执行失败" }] });
Check(HasText("模拟执行失败"), "Execution push missing");
Press("schedule-open");
Check(commands.Last() is OpenSessionCommand { SessionId: "imp-1" }, "Execution session not opened");
Reply(OpenReply((OpenSessionCommand)commands.Last(), "Example", dataDir, 71));
Press("open-session-data");
Press("session-delete");
Press("admin-confirm-ok");
var deleteRequest = commands.Last().RequestId;
Reply(refreshed with { RequestId = null, Sessions = [refreshed.Sessions[0]] });
Check(workspace.Current?.Id == "imp-1" && workspace.ManagingSession, "Unrelated list acknowledged deletion");
Reply(refreshed with { RequestId = deleteRequest, Sessions = [refreshed.Sessions[0]] });
Check(workspace.Current == null && !workspace.ManagingSession && workspace.Sessions.Count == 1, "Delete did not clear selection");
SelectSession("第二会话");
Reply(OpenReply(commands.OfType<OpenSessionCommand>().Last(), "第二会话", "/second", 71));
Press("open-session-data");
Press("admin-Automation");
Reply(schedules with { RequestId = commands.Last().RequestId, Tasks = [scheduled] });
void DeleteSchedule() => Click(Elements(host.Root.RootElement).Where(e => e.HasClass("admin-confirm")).Last());
DeleteSchedule();
Press("admin-confirm-ok");
Check(commands.Last() is DeleteScheduledTaskCommand { Id: "daily" }, "Missing scheduled task delete");
Reply(schedules with { RequestId = commands.Last().RequestId });
Check(HasText("暂无自动化任务"), "Deleted task still present");
Press("admin-back");
Press("open-tasks");
Check(commands.Last() is TaskHandoffCommand { Operation: "list", Workspace: "/second" }, "Unexpected handoff scope");
var handoffs = new TaskHandoffsEvent { Sequence = 72, RequestId = commands.Last().RequestId, Workspace = "/second", Items = [] };
Reply(handoffs);
window.Resize(new Size(1280, 820), 1);
Frame();
foreach (var scale in new[] { 1, 1.5, 2 })
{
    window.Resize(new Size(640, 480), scale);
    Frame();
    Frame();
    CheckAdminNavigation("Handoffs");
}
window.Resize(options.Size, 1);
Frame();
CheckNarrowActions("handoff", "handoff-prepare");
Press("handoff-prepare");
Check(commands.Last() is TaskHandoffCommand { Operation: "prepare", SourceSessionId: "second" }, "Wrong handoff source");
var evidence = new HandoffSourceInfo("turn-1", "checks passed", now);
var prepared = new HandoffEntryInfo("handoff-1", 1, "/second", "draft",
    new("second", "goal", ["criteria"], "progress", [new("check", "passed", evidence)], [], [], "next",
        [new("d1", 2)], [evidence], ["test.cs"]), "abcd", "main", now, [], now);
window.Resize(new Size(640, 480), 1);
Frame();
Reply(handoffs with { RequestId = commands.Last().RequestId, Selected = prepared, Items = [prepared] });
CheckResultVisible("handoff-save");
Press("handoff-close");
Press("handoff-load");
Check(commands.Last() is TaskHandoffCommand { Operation: "load", HandoffId: "handoff-1", Revision: 1 },
    "Reopening a draft must request its exact revision");
Reply(handoffs with { RequestId = commands.Last().RequestId, Selected = prepared, Items = [prepared] });
CheckResultVisible("handoff-save");
Check(!HasText("草稿已生成"), "Loading an existing handoff announced a newly generated draft");
window.Resize(options.Size, 1);
Frame();
Fill("handoff-goal", "updated");
Press("handoff-save");
Check(commands.Last() is TaskHandoffCommand { Operation: "save-draft", Revision: 1,
    Content: { Goal: "updated", Checks: [{ Evidence.Excerpt: "checks passed" }], Decisions: [{ Revision: 2 }] } },
    "Draft lost evidence, links or edits");
var updatedDraft = prepared with { Revision = 2, Content = ((TaskHandoffCommand)commands.Last()).Content! };
Reply(handoffs with { RequestId = commands.Last().RequestId, Selected = updatedDraft, Items = [updatedDraft] });
Press("admin-confirm");
CheckDialogLayout("Commit handoff");
Check(HasText("handoff-1@2") && commands.Last() is TaskHandoffCommand { Operation: "save-draft" },
    "Commit prompt missing revision or committed before confirmation");
Press("admin-confirm-ok");
Check(commands.Last() is TaskHandoffCommand { Operation: "commit", Revision: 2 }, "Commit ignored draft revision");
var committed = updatedDraft with { Revision = 3, State = "committed" };
handoffs = handoffs with { RequestId = commands.Last().RequestId, Items = [committed] };
Reply(handoffs with { Selected = committed });
Press("admin-Decisions");
Check(commands.Last() is ProjectMemoryCommand { Operation: "list", Workspace: "/second" }, "Decision list scope");
var memoryList = new ProjectMemoriesEvent { Sequence = 73, Workspace = "/second", RequestId = commands.Last().RequestId, Items = [] };
Reply(memoryList);
Press("decision-new");
Press("decision-save");
Check(HasText("请填写完整"), "Missing decision evidence accepted");
Fill("decision-title", "Title");
Fill("decision-text", "Choice");
Fill("decision-reason", "Reason");
Fill("decision-source", "source.md");
Fill("decision-excerpt", "Excerpt");
Press("decision-save");
Check(commands.Last() is ProjectMemoryCommand { Operation: "save", ExpectedRevision: 0, Draft.SourceExcerpt: "Excerpt" },
    "Candidate save missing source");
var candidateCommand = (ProjectMemoryCommand)commands.Last();
var candidate = new ProjectDecisionInfo(candidateCommand.DecisionId!, 1, "/second", candidateCommand.Draft!, "candidate", now, null, null);
Reply(memoryList with { RequestId = candidateCommand.RequestId, Items = [candidate] });
window.Resize(new Size(640, 480), 1);
Frame();
Press("decision-history");
Check(commands.Last() is ProjectMemoryCommand { Operation: "history" }, "Decision history missing");
Reply(memoryList with { RequestId = commands.Last().RequestId, History = [candidate], Items = [candidate] });
CheckResultVisible("decision-save");
window.Resize(options.Size, 1);
Frame();
Press("decision-save");
Check(commands.Last() is ProjectMemoryCommand { Operation: "save", ExpectedRevision: 1 }, "Revision not checked");
Reply(memoryList with { RequestId = commands.Last().RequestId, Error = "修订冲突" });
Check(HasText("修订冲突"), "Revision conflict not surfaced");
Press("decision-close");
Press("admin-confirm");
Check(HasText($"Title · {candidate.DecisionId}@1"), "Decision confirmation omitted the revision");
Press("admin-confirm-ok");
Check(commands.Last() is ProjectMemoryCommand { Operation: "approve", ExpectedRevision: 1 }, "Approval revision missing");
Reply(memoryList with { RequestId = commands.Last().RequestId, Items = [candidate with { State = "enabled", Revision = 2 }] });
Press("admin-confirm");
Press("admin-confirm-ok");
Check(commands.Last() is ProjectMemoryCommand { Operation: "revoke", ExpectedRevision: 2 }, "Revoke revision missing");
Reply(memoryList with { RequestId = commands.Last().RequestId });
Press("admin-Jobs");
Check(commands.Last() is ListJobsCommand { SessionId: "second" }, "Wrong jobs scope");
var jobInfo = new BackgroundJobInfo("job", "owner", "build", BackgroundJobState.Running, now, NextCursor: 3);
var jobsReply = new JobsListedEvent { Sequence = 74, RequestId = commands.Last().RequestId, SessionId = "second", Jobs = [jobInfo] };
Reply(jobsReply);
window.Resize(new Size(640, 480), 1);
Frame();
Press("job-expand");
CheckResultVisible("job-read");
CheckResultVisible("dg-task-output-body");
window.Resize(options.Size, 1);
Frame();
Check(commands.Last() is ReadJobOutputCommand { JobId: "job", Cursor: 0 }, "First output cursor missing");
Reply(new CommandFailedEvent { Sequence = 75, RequestId = commands.Last().RequestId,
    Reason = CommandFailureReason.Invalid, Message = "会话不存在" });
Check(HasText("会话不存在") && !workspace.Current!.Tasks.Reading("job"), "Failed read remained pending");
Press("job-read");
Check(commands.Last() is ReadJobOutputCommand { Cursor: 0 } && !HasText("会话不存在"), "Read retry lost its cursor");
var outputReply = new JobOutputEvent { Sequence = 75, RequestId = commands.Last().RequestId, SessionId = "second",
    Job = jobInfo, OutputDelta = "abc" };
Reply(outputReply);
Press("job-read");
Check(commands.Last() is ReadJobOutputCommand { Cursor: 3 }, "Output did not advance");
Reply(outputReply with { RequestId = commands.Last().RequestId, Job = jobInfo with { NextCursor = 6 }, OutputDelta = "def" });
Reply(outputReply);
Check(HasText("abcdef") && workspace.Current!.Tasks.Jobs.Find("job")?.Output == "abcdef", "Duplicated job output");
Press("admin-confirm");
Check(commands.Last() is ReadJobOutputCommand && HasText("后台任务 job"), "Stop confirmation missing or ambiguous");
Press("admin-confirm-ok");
Check(commands.Last() is StopJobCommand { SessionId: "second", JobId: "job" }, "Stop job missing");
Reply(jobsReply with { RequestId = commands.Last().RequestId, Jobs = [jobInfo with { State = BackgroundJobState.Finished, NextCursor = 6 }] });
Check(workspace.Current!.Tasks.Jobs.RunningCount == 0, "Stopped job still running");
Press("admin-Agents");
Check(commands.Last() is ListSubagentsCommand { SessionId: "second" }, "Wrong agent list scope");
var childAgent = new SubagentInfo("child", "reviewer", SubagentRunState.Running, now, "turn", 1);
var fleet = new SubagentsListedEvent { Sequence = 76, RequestId = commands.Last().RequestId, SessionId = "second", Agents = [childAgent] };
Reply(fleet with { SessionId = "other" });
Check(workspace.Current.Tasks.Agents.Count == 0 && workspace.Current.Tasks.AgentRequest == null, "Foreign result entered this session");
Press("admin-refresh");
Reply(fleet with { RequestId = commands.Last().RequestId });
Press("admin-confirm");
Press("admin-confirm-ok");
Check(commands.Last() is CancelSubagentCommand { SubagentId: "child" }, "Missing agent cancellation");
Reply(fleet with { RequestId = commands.Last().RequestId });
var finishedAgent = new SubagentUpdatedEvent { Sequence = 77, SessionId = "second", Agent = childAgent with { State = SubagentRunState.Completed } };
Reply(finishedAgent);
Press("admin-confirm");
Check(commands.Last() is CancelSubagentCommand, "Result taken without confirmation");
Press("admin-confirm-ok");
Check(commands.Last() is TakeSubagentResultCommand { SubagentId: "child" }, "Missing result request");
Reply(fleet with { RequestId = commands.Last().RequestId, Agents = [finishedAgent.Agent],
    Outcome = new("child", SubagentRunState.Completed, "已领取内容", null, 2) });
Reply(finishedAgent);
Check(HasText("已领取内容") && workspace.Current.Tasks.Agents.Count == 0, "Taken agent reappeared");
Press("admin-Handoffs");
Reply(handoffs with { RequestId = commands.Last().RequestId });
Press("handoff-link");
var linked = commands.OfType<TaskContextCommand>().Last();
Check(linked is { SessionId: "second", Handoffs: [{ HandoffId: "handoff-1", Revision: 3 }] }, "Wrong context link");
Reply(preview with { RequestId = linked.RequestId, SessionId = "second", Workspace = "/second", Handoffs = linked.Handoffs });
Press("open-tasks");
for (var attempt = 0; attempt < 2; attempt++)
{
    Reply(handoffs with { RequestId = commands.Last().RequestId });
    Press("handoff-inspect");
    Check(commands.Last() is TaskHandoffCommand { Operation: "inspect", Revision: 3 }, "Inspection revision missing");
    Reply(handoffs with { RequestId = commands.Last().RequestId, Selected = committed,
        Inspection = new(["文件发生变化"], ["待核实检查"], "token-" + attempt) });
    Press("handoff-resume");
    Check(!workspace.Opening && HasText("待核实检查"), "Unconfirmed resume allowed");
    Press("handoff-accept");
    Press("handoff-resume");
    Check(workspace.Opening && commands.Last() is TaskHandoffCommand { Operation: "resume", Revision: 3, AcceptDifferences: true } resume
        && resume.ReviewToken == "token-" + attempt, "Wrong review token");
    if (attempt == 0)
    {
        Reply(handoffs with { RequestId = commands.Last().RequestId, Error = "请重新检查" });
        Check(!workspace.Opening && HasText("请重新检查") && !Elements(host.Root.RootElement).Any(e => e.HasClass("handoff-resume")),
            "Old review survived rejection");
        Press("admin-refresh");
    }
}
var resumed = new SessionOpenedEvent { Sequence = 78, RequestId = commands.Last().RequestId,
    Snapshot = new("continued", "继续任务", "/second", 78, [], false, "Test"), HandoffInput = "从交接继续" };
Reply(resumed);
Reply(preview with { RequestId = resumed.RequestId, SessionId = "continued", Workspace = "/second", Handoffs = linked.Handoffs });
Check(workspace.Current?.Id == "continued" && workspace.Current.Tasks.Results.Count == 0 && workspace.Current.Tasks.Jobs.TotalCount == 0
    && workspace.Current.Context.Current?.Handoffs.Single().Revision == 3, "Resume lost context or inherited another session's tasks");
var resumedTurn = commands.OfType<StartTurnCommand>().Single(c => c.SessionId == "continued");
Check(resumedTurn.Input == "从交接继续", "Missing resume prompt");
workspace.TransportFailed(resumedTurn, "模拟失败");
Frame();
var beforeSlash = commands.OfType<StartTurnCommand>().Count();
SendSlash("/feedback 需要改进");
Press("feedback-category");
Press("send-session-feedback");
Check(commands.Last() is SubmitFeedbackCommand { ItemId: "session:continued", Reason: "[task-result] 需要改进" }, "Wrong feedback target");
workspace.Delivered(commands.Last());
Frame();
Check(HasText("反馈已提交"), "Missing feedback receipt");
Press("tools-close");
SendSlash("/goal 测试目标");
Check(commands.Last() is UpdateGoalCommand { Objective: "测试目标" }, "Goal arguments lost");
workspace.TransportFailed(commands.Last(), "测试失败");
Frame();
SendSlash("/browser file:///private");
Frame();
Check(HasText("请输入完整的 HTTP"), "Browser slash bypassed URL validation");
foreach (var route in new[] { "export", "plugins", "settings" })
{
    SendSlash("/" + route);
    Check(Find(e => e.HasClass("admin-back")).IsAttached, "Failed slash route " + route);
    Press("admin-back");
}
SendSlash("/settings wrong");
Check(HasText("可用设置分区") && workspace.Current!.Draft == "/settings wrong", "Invalid section lost draft");
SendSlash("/settings notifications");
Check(HasText("已获通知权限"), "Direct notification settings failed");
Press("admin-back");
SendSlash("/settings subagents");
Check(commands.Last() is GetBuiltInPluginsConfigCommand, "Wrong subagent settings route");
var limits = new BuiltInPluginsConfigEvent { Sequence = 84, RequestId = commands.Last().RequestId,
    Config = builtIns with { Subagent = new(MaxDepth: 3, MaxActive: 6, DefaultModel: "test/old") } };
Reply(limits);
Fill("active", "0");
Press("subagent-save");
Check(HasText("最大并发数必须是正整数"), "Invalid concurrency was accepted");
Press("reset-depth");
Press("reset-active");
Press("inherit-model");
Click(Find(e => e.Id == "choose-model"));
Press("subagent-save");
Check(HasText("请至少指定一个可选模型"), "Empty model selection was accepted");
Fill("allowed", " test/reasoner,TEST/reasoner ");
Check(HasText("移出可选模型"), "Manual model selection did not update the list");
Press("subagent-allow");
Press("subagent-save");
Check(HasText("请至少指定一个可选模型") && commands.Last() is GetBuiltInPluginsConfigCommand,
    "Removing a model retained a duplicate");
Press("subagent-allow");
Press("subagent-save");
Check(commands.Last() is UpdateBuiltInPluginsConfigCommand { WebSearch: null, AgentLoop: null, Shell: null,
    Subagent: { ResetMaxDepth: true, ResetMaxActive: true, ClearDefaultModel: true,
        AllowModelSelection: true, AllowedModels: ["test/reasoner"] } }, "Subagent reset or scope wrong");
Reply(limits with { RequestId = commands.Last().RequestId, Error = "参数保存失败" });
Check(HasText("参数保存失败"), "Missing subagent error");
Press("subagent-model");
Fill("depth", "0");
Fill("active", "2");
Press("subagent-save");
Check(commands.Last() is UpdateBuiltInPluginsConfigCommand { Subagent: { MaxDepth: 0, MaxActive: 2,
    DefaultModel: not null, ClearDefaultModel: false, AllowedModels: ["test/reasoner"] } }, "Failed save lost edits");
Reply(limits with { Saved = true });
Check(!HasText("已保存"), "Stale settings reply accepted");
Reply(limits with { RequestId = commands.Last().RequestId, Saved = true });
Check(HasText("已保存"), "Subagent save missing acknowledgement");
Press("admin-back");
SendSlash("/clear");
Check(workspace.Current!.Items.Count == 0 && commands.OfType<StartTurnCommand>().Count() == beforeSlash, "Local commands reached engine chat");
SendSlash("/plan 设计测试");
Check(commands.Last() is StartTurnCommand planTurn && planTurn.Input.Contains("enter_plan_mode") &&
    planTurn.Input.Contains("设计测试"), "Plan prompt lost task");
workspace.TransportFailed(commands.Last(), "计划失败");
Frame();
void AddReviewItem(ConversationItem item) => Reply(new ItemAddedEvent
{
    Sequence = 80, SessionId = "continued", TurnId = "review-turn", Item = item
});
AddReviewItem(new UserMessageItem { At = now, Id = "question", Text = "先做计划" });
AddReviewItem(new AssistantMessageItem { At = now, Id = "proposal", Text = "已制定方案" });
Press("branch-user");
Check(commands.Last() is BranchMessageCommand { SessionId: "continued", TurnId: "review-turn", ItemId: "question" },
    "User branch lost item boundary");
workspace.TransportFailed(commands.Last(), "分叉失败");
Frame();
Press("branch-assistant");
var atMessage = (BranchMessageCommand)commands.Last();
Check(atMessage.ItemId == "proposal" && workspace.Opening, "Assistant branch lost boundary");
Reply(OpenReply(new OpenSessionCommand { SessionId = "stale", RequestId = "late" }, "迟到", "/second", 80));
Check(workspace.Current!.Id == "continued" && workspace.Opening, "Late open replaced branch");
Reply(new SessionOpenedEvent { Sequence = 81, RequestId = atMessage.RequestId,
    Snapshot = new("fork-message", "消息分支", "/second", 81, [], false, "test") });
Check(workspace.Current!.Id == "fork-message" && workspace.Current.Draft == "", "Branch did not isolate drafts");
workspace.Open("continued");
Reply(OpenReply(commands.OfType<OpenSessionCommand>().Last(), "继续任务", "/second", 82));
workspace.Current!.Draft = "我的草稿";
var draftPlan = new PlanItem { Id = "steps", At = now, Steps = [new("核对需求", "pending", "high"), .. Enumerable.Range(2, 19).Select(i => new PlanStep($"步骤 {i}", "pending", "high"))] };
AddReviewItem(draftPlan);
var nativePlan = Elements(host.Root.RootElement).SelectMany(Owners).OfType<AwA.Arc.Special.Ai.AgentPlan>().First();
window.Resize(new Size(640, 480), 1);
Frame();
var stepList = Find(e => e.GetAttribute("data-slot") == "arc-agent-plan-list");
Check(stepList.GetBoundingClientRect().Height <= 102 && stepList.ScrollController?.MaxOffset.Y > 0 &&
    Find(e => e.HasClass("review-agent-plan")).GetBoundingClientRect().Height < 260, "Long draft filled the history");
window.Resize(options.Size, 1);
Frame();
nativePlan.RenameStep(nativePlan.CurrentSteps.First().Id, "核对接口");
Frame();
var approveElement = Find(e => e.GetAttribute("data-slot") == "arc-agent-plan-approve");
Check(approveElement.GetBoundingClientRect().Right <= Find(e => e.Id == "workspace-center").GetBoundingClientRect().Right,
    "Approval action overlaps the Dock");
Click(approveElement);
Check(commands.Last() is StartTurnCommand steps && steps.Input.Contains("核对接口") && !steps.Input.Contains("核对需求"),
    "Approval lost edited steps");
workspace.TransportFailed(commands.Last(), "提交计划失败");
Frame();
Check(workspace.Current.Draft == "我的草稿" && HasText("提交计划失败"), "Review failure replaced draft");
Check(Elements(host.Root.RootElement).SelectMany(Owners).OfType<AwA.Arc.Special.Ai.AgentPlan>().First()
    .CurrentSteps.First().Title == "核对接口", "Failed approval lost edits");
var planTool = new ToolCallItem { Id = "markdown-plan", At = now, ToolName = "exit_plan_mode", InvocationId = "exit",
    Status = ToolCallStatus.Succeeded, ArgumentsJson = """{"plan":"过期输入"}""", ResultText = """{"ok":true,"plan":"# 正式方案"}""" };
AddReviewItem(planTool);
Check(!workspace.CanReview(workspace.Current, draftPlan) && ConversationWorkspace.ReviewText(planTool with
    { ResultText = """{"ok":false}""" }) == null, "Old or failed plan remained approvable");
Press("review-revise");
Check(workspace.Current.Draft.StartsWith("我的草稿") && workspace.Current.Draft.Contains("请调整") && HasText("待修改"),
    "Revision request lost existing draft");
var revisionDraft = workspace.Current.Draft;
Press("review-approve");
Check(commands.Last() is StartTurnCommand approvalTurn && approvalTurn.Input.EndsWith("# 正式方案") &&
    approvalTurn.SessionId == "continued" && approvalTurn.Attachments == null && workspace.Current.Draft == revisionDraft,
    "Review sent wrong plan, draft or attachments");
Reply(new TurnStartedEvent { Sequence = 84, SessionId = "continued", TurnId = "execution" });
Reply(new TurnCompletedEvent { Sequence = 85, SessionId = "continued", TurnId = "execution", Status = TurnStatus.Completed });
Check(HasText("已批准") && !workspace.CanReview(workspace.Current, planTool), "Plan was approved twice");
SendSlash("/new");
Check(commands.Last() is CreateSessionCommand, "New session command failed");
workspace.TransportFailed(commands.Last(), "新建失败");
Frame();
Check(workspace.Compact("断线后保留"), "Compact before disconnect failed");
Shortcut(PhysicalKey.KeyN, primary);
Check(workspace.Opening && commands.Last() is CreateSessionCommand, "New session shortcut failed");
workspace.ConfigureConnection(false, "连接已断开");
Frame();
Check(!HasText("监控中 · 已核实"), "Disconnected workspace retained a live monitor");
Check(workspace.Current?.Compaction is { Failed: true, Pending: false, Instruction: "断线后保留" }, "Disconnect lost compact retry state");
Click(Find(e => e.HasClass("workspace-reconnect")));
Check(retries == 1 && !workspace.CanCompose && !workspace.Opening && workspace.Current?.Id == "continued", "Disconnected conversation could not reconnect");
app.Preferences.RememberWorkspace(alternate);
app.Preferences.RememberWorkspace(localFeed);
PaletteSearch("dougong-headless-");
Shortcut(PhysicalKey.Enter, KeyModifiers.None);
Check(workspace.Current == null && workspace.Workspace == localFeed &&
    new DesktopPreferences(sandbox.Settings).RecentWorkspaces.First() == localFeed, "Recent workspace command failed");
Press("recent-workspaces");
Press("recent-folder");
Check(workspace.Workspace == alternate && new DesktopPreferences(sandbox.Settings).RecentWorkspaces.First() == alternate,
    "Recent sidebar selection did not update workspace and order");
Reply(new SessionListedEvent { Sequence = 201, Sessions = [
    new("parent", "父目录会话", localFeed, DateTimeOffset.Now, 0, true),
    new("child", "子目录会话", alternate, DateTimeOffset.Now, 0, false)] });
Element GroupNamed(string title) => Find(e => e.HasClass("workspace-group") && e.TextContent?.Contains(title) == true);
Check(HasText("待答复"), "Sidebar omitted pending approval indicator");
Click(Find(e => e.HasClass("session-button") && e.TextContent?.Contains("父目录会话") == true), PointerButtons.Right);
Click(WorkspaceMenuRow("在应用中打开"));
Click(WorkspaceMenuRow("测试应用"));
Check(openedFolders.Single() == ("app", localFeed) && workspace.Workspace == alternate && workspace.Current == null,
    "Session application submenu opened the active directory or switched sessions");
// Exercise a name wider than the sidebar regardless of the platform's temporary directory format.
const string parentName = "dougong-headless-long-workspace-name-0123456789";
app.Preferences.EditWorkspace(localFeed, parentName, workspace.Workspace, workspace.Sessions);
Press("session-mode");
var parentGroup = GroupNamed(parentName);
var groupBounds = parentGroup.GetBoundingClientRect();
var sidebarBounds = Find(e => e.Id == "workspace-sidebar").GetBoundingClientRect();
Check(groupBounds.Width > 0 && groupBounds.X >= sidebarBounds.X && groupBounds.Right <= sidebarBounds.Right,
    $"Workspace group escaped sidebar: group={groupBounds}, sidebar={sidebarBounds}");
Check(parentGroup.GetAttribute("aria-expanded") == "true" &&
    parentGroup.TextContent?.IndexOfAny(['▾', '▸']) < 0, "Workspace disclosure should use a vector icon");
Click(parentGroup);
Check(!HasText("父目录会话") && HasText("子目录会话"),
    $"Grouped collapse failed: parent={HasText("父目录会话")}, child={HasText("子目录会话")}, mode={app.Preferences.ListMode}, " +
    $"group={groupBounds}, sidebar={sidebarBounds}, labels=" +
    string.Join(" / ", Elements(host.Root.RootElement).Where(e => e.HasClass("workspace-group")).Select(e => e.TextContent)));
Check(GroupNamed(parentName).GetAttribute("aria-expanded") == "false", "Collapsed group still reports expanded");
Press("session-mode");
Check(!HasText("子目录会话"), "Tree collapse failed to hide descendant");
Click(GroupNamed(parentName));
Check(GroupNamed("other plugins").GetBoundingClientRect().X > GroupNamed(parentName).GetBoundingClientRect().X,
    "Nested workspace indentation missing");
ChooseContext(GroupNamed(parentName), "重命名工作区");
Fill("workspace-title", "other plugins");
Press("folder-confirm");
Check(HasText("已有同名工作区"), "Duplicate workspace title accepted");
Fill("workspace-title", "  测试别名  ");
Press("folder-confirm");
var sidebarPrefs = new DesktopPreferences(sandbox.Settings);
Check(sidebarPrefs.WorkspaceTitles[localFeed] == "测试别名" &&
    sidebarPrefs.ListMode == DougongDesktop.Ui.Core.SessionListMode.WorkspaceTree, "Workspace alias or tree mode lost");
Click(GroupNamed("测试别名"));
Fill("session-query", "测试别名");
Check(HasText("父目录会话") && !HasText("子目录会话"), "Alias search failed inside collapsed tree");
Press("session-clear");
Click(GroupNamed("测试别名"));
ChooseContext(GroupNamed("测试别名"), "从侧栏移除");
Press("folder-cancel");
Check(HasText("测试别名") && !app.Preferences.DeletedWorkspaces.Contains(localFeed), "Cancel removed workspace");
ChooseContext(GroupNamed("测试别名"), "从侧栏移除");
Press("folder-confirm");
sidebarPrefs = new DesktopPreferences(sandbox.Settings);
Check(sidebarPrefs.DeletedWorkspaces.Contains(localFeed) && !sidebarPrefs.WorkspaceTitles.ContainsKey(localFeed) &&
    !sidebarPrefs.RecentWorkspaces.Contains(localFeed) && HasText("未分组") && HasText("父目录会话") &&
    HasText("子目录会话") && Directory.Exists(alternate) && File.ReadAllText(sandbox.Settings).Contains("unrelatedSetting"),
    "Workspace removal lost sessions, descendants, files or preferences");
app.Preferences.RememberWorkspace(localFeed);
Press("session-mode");
Check(!new DesktopPreferences(sandbox.Settings).DeletedWorkspaces.Contains(localFeed), "Reopening did not restore workspace");
double PaneWidth(string id) => Find(e => e.Id == id).GetBoundingClientRect().Width;
double LeftWidth() => PaneWidth("workspace-sidebar");
double RightWidth() => PaneWidth("workspace-right-dock");
double CenterWidth() => PaneWidth("workspace-center");
Element Grip(int i) => Elements(host.Root.RootElement).Where(e => e.GetAttribute("data-slot") == "arc-resizable-handle").ElementAt(i);
void DragGrip(int index, float delta)
{
    var rect = Grip(index).GetBoundingClientRect();
    void Pointer(RawPointerEventType type, float move, int ms) =>
        window.SendPointer(new RawPointerEvent(type, PointerType.Mouse, 1,
            new Point(rect.X + rect.Width / 2 + move, rect.Y + rect.Height / 2),
            type == RawPointerEventType.Move ? PointerButtons.None : PointerButtons.Left,
            type == RawPointerEventType.Up ? PointerButtons.None : PointerButtons.Left,
            KeyModifiers.None, TimeSpan.FromMilliseconds(ms)));
    Pointer(RawPointerEventType.Down, 0, 1000);
    Pointer(RawPointerEventType.Move, delta, 1030);
    Frame();
    Pointer(RawPointerEventType.Up, delta, 1060);
    Frame();
}
string Widths() => $"left={LeftWidth()} center={CenterWidth()} dock={RightWidth()}";
Check(Math.Abs(LeftWidth() - 280) < 2 && RightWidth() >= 300, Widths());
var initialDock = RightWidth();
Grip(0).Focus();
Shortcut(PhysicalKey.ArrowRight, KeyModifiers.None);
Check(LeftWidth() > 300, "Keyboard resize failed " + Widths());
Shortcut(PhysicalKey.ArrowLeft, KeyModifiers.None);
DragGrip(0, 32);
Check(Math.Abs(LeftWidth() - 312) < 2, "Sidebar resize failed " + Widths());
DragGrip(1, 90);
Check(Math.Abs(RightWidth() - initialDock + 90) < 2, "Dock resize failed " + Widths());
var savedRight = RightWidth();
Press("dock-maximize");
Check(RightWidth() > savedRight + 50 && CenterWidth() >= 399 && HasText("还原右栏"), "Maximize failed " + Widths());
Press("dock-maximize");
Check(Math.Abs(RightWidth() - savedRight) < 2, "Restore failed " + Widths());
Press("dock-maximize");
Press("workspace-toggle-dock");
Check(CenterWidth() > 990, "Hidden dock still takes space " + Widths());
Press("workspace-toggle-dock");
Check(Math.Abs(RightWidth() - savedRight) < 2 && HasText("最大化右栏"), "Hide lost prior size " + Widths());
window.Resize(new Size(900, 720), 1);
Frame();
Check(Math.Abs(LeftWidth() - 56) < 2 && CenterWidth() >= 399 && RightWidth() >= 300, "Narrow layout failed " + Widths());
window.Resize(options.Size, 1);
Frame();
Check(Math.Abs(RightWidth() - savedRight) < 2, "Window resize overwrote preferred width " + Widths());
host.Mount(new ArcProbePage { ViewModel = model });
Frame();
var storedLayout = new DesktopPreferences(sandbox.Settings);
Check(storedLayout.SidebarWidth == 312 && Math.Abs(storedLayout.RightbarWidth.GetValueOrDefault() - savedRight) < 2,
    "Layout not flushed on unmount");
Check(appMenu.Menu == null, "Workspace menu survived unmount");
host.Mount(app.CreateWorkspaceView(workspace));
Frame();
Check(Math.Abs(LeftWidth() - 312) < 2 && Math.Abs(RightWidth() - savedRight) < 2, "Remount failed " + Widths());
Check(appMenu.FindItem("视图/命令面板") != null, "Preconfigured menu bar failed on remount");
workspace.ConfigureConnection(true, "已连接");
Frame();
Tab("files");
var childName = "目录 ' A";
var subdir = Directory.CreateDirectory(Path.Combine(alternate, childName)).FullName;
var diskName = "a b;test.cs";
var diskFile = Path.Combine(alternate, diskName);
File.WriteAllText(diskFile, "original");
Reply(new DirectoryListedEvent { Sequence = 210, RequestId = commands.OfType<ListDirectoryCommand>().Last().RequestId,
    Path = "", Entries = [new(childName, true, 0), new(diskName, false, 8), new("../outside", true, 0)] });
Element DiskRow(string name) => Find(e => e.HasClass("dock-file-entry") && e.TextContent?.Contains(name) == true);
Fill("directory-filter", "TEST.CS");
Check(Elements(Find(e => e.Id == "dock-files")).Count(e => e.HasClass("dock-file-entry")) == 1 &&
    DiskRow(diskName).GetBoundingClientRect().Height is >= 28 and <= 32 && HasText("8 B"), "File filter, density or size missing");
Fill("directory-filter", "unmatched");
Check(HasText("没有匹配项"), "No-match state missing");
Click(Find(e => e.Id == "directory-filter"));
window.TypeKey(PhysicalKey.KeyA, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
window.TypeKey(PhysicalKey.Backspace);
Frame();
Check(Elements(Find(e => e.Id == "dock-files")).Count(e => e.HasClass("dock-file-entry")) == 3,
    "Clearing the filter did not restore files and directories");
ChooseContext(DiskRow(diskName), "在编辑器中打开");
Press("editor-cancel");
Check(launches.Count == 0, "Cancel launched an editor");
ChooseContext(DiskRow(diskName), "在编辑器中打开");
Press("editor-choice");
Frame();
Check(launches.Single().ArgumentList.Last() == diskFile && !launches.Single().UseShellExecute &&
    new DesktopPreferences(sandbox.Settings).PreferredEditor == "fixture", "Editor argument or remembered selection failed");
ChooseContext(DiskRow(diskName), "在文件管理器中显示");
Check(launches.Count == 2 && (OperatingSystem.IsLinux()
    ? launches.Last().ArgumentList.Contains("array:string:" + new Uri(diskFile).AbsoluteUri)
    : launches.Last().ArgumentList.Last() == diskFile), "Reveal did not select the exact file");
ChooseContext(DiskRow("../outside"), "在此目录打开终端");
Check(terminals.Count == 0 && HasText("路径必须位于工作区内"), "Directory traversal started a shell");
ChooseContext(DiskRow(childName), "在此目录打开终端");
Check(Find(e => e.Id == "dock-terminal").IsAttached && terminals.Single().WorkingDirectory == subdir &&
    HasText(childName), "Folder terminal used wrong directory");
if (!OperatingSystem.IsWindows())
{
    var cwd = Path.Combine(subdir, ".terminal-cwd");
    Check(SpinWait.SpinUntil(() => File.Exists(cwd) && File.ReadAllText(cwd).TrimEnd().EndsWith(childName), 4000),
        "Real PTY did not start in the selected directory");
    var link = Path.Combine(alternate, "escape");
    Directory.CreateSymbolicLink(link, localFeed);
    try { WorkspaceDesktop.Resolve(alternate, "escape", true); throw new InvalidOperationException("Link escape accepted"); }
    catch (IOException) { }
    finally { Directory.Delete(link); }
}
Tab("files");
ChooseContext(DiskRow(childName), "在此目录打开终端");
Check(terminals.Count == 1, "Directory terminal was restarted");
Tab("files");
Press("directory-terminal");
Check(terminals.Count == 2 && terminals.Last().WorkingDirectory == alternate, "Root terminal replaced the child session");
Click(Find(e => e.HasClass("terminal-directory") && e.TextContent?.Contains(childName) == true));
Check(Owners(Find(e => e.HasClass("terminal"))).OfType<WorkspaceTerminalSurface>().First().Terminal.DirectoryPath == subdir &&
    terminals.Count == 2, "Terminal selector did not restore child PTY");
WorkspaceTerminal ActiveTerminal() => Owners(Find(e => e.HasClass("terminal"))).OfType<WorkspaceTerminalSurface>().First().Terminal;
var childTerminal = ActiveTerminal();
childTerminal.Backend.Feed("\u001b]2;workspace-build\a");
Frame();
Check(childTerminal.Title == "workspace-build" && HasText("workspace-build"), "Terminal did not reflect OSC title");
var launchCount = launches.Count;
childTerminal.OpenLink("file:///private");
Check(launches.Count == launchCount, "Terminal accepted a local file link");
childTerminal.Backend.Feed("clear-test");
childTerminal.Backend.Search("clear-test");
Check(childTerminal.Backend.CaptureFrame().Search?.TotalMatches == 1, "Missing terminal test output");
Press("terminal-clear");
childTerminal.Backend.Search(null);
childTerminal.Backend.Search("clear-test");
Check(childTerminal.Backend.CaptureFrame().Search?.TotalMatches is null or 0 &&
    childTerminal.Running && childTerminal.Generation == 1, "Clear must erase output without restarting the PTY");
childTerminal.Backend.Search(null);
Press("terminal-stop");
Press("terminal-cancel");
Check(childTerminal.Running && terminals.Count == 2, "Cancelled exit killed the terminal");
Press("terminal-restart");
Press("terminal-confirm");
Frame();
Check(childTerminal.Running && childTerminal.Generation == 2 && !processes[0].IsRunning && processes[1].IsRunning &&
    processes[2].IsRunning && terminals[2].WorkingDirectory == subdir, "Restart leaked a PTY or stopped its sibling");
childTerminal.End(1, platform.Dispatcher, false);
Check(childTerminal.Running, "Stale stop closed a replacement PTY");
Press("terminal-stop");
Press("terminal-confirm");
Frame();
Check(!childTerminal.Running && HasText("终端已停止") && processes[1].IsRunning, "Stop affected another terminal");
var cmdReady = Path.Combine(subdir, ".terminal-cwd");
if (OperatingSystem.IsWindows()) File.Delete(cmdReady);
Press("dock-start-terminal");
Check(childTerminal.Running && terminals.Count == 4, "Restart from stopped state failed");
if (OperatingSystem.IsWindows())
    Check(SpinWait.SpinUntil(() => File.Exists(cmdReady), 4000), "cmd.exe failed to start in the selected directory");
childTerminal.Write(System.Text.Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? "exit 7\r" : "done\r"));
var exitWait = System.Diagnostics.Stopwatch.StartNew();
while (!HasText("终端已退出（7）") && exitWait.ElapsedMilliseconds < 5000) { Thread.Sleep(10); Frame(); }
Check(!childTerminal.Running && HasText("终端已退出（7）"), "Missing natural exit code: " + childTerminal.Status);
Press("dock-start-terminal");
Check(childTerminal.Running && terminals.Count == 5 && !processes[3].IsRunning, "Restart after natural exit failed");
Tab("files");
Press("directory-editor");
Check(HasText("上次使用"), "Saved editor preference missing");
Press("editor-choice");
Check(launches.Last().ArgumentList.Last() == alternate, "Editor did not open the workspace root");
void CheckExternalTargets()
{
    string Target() => OperatingSystem.IsWindows() ? launches.Last().FileName : launches.Last().ArgumentList.Single();
    ChooseContext(DiskRow(diskName), "用默认应用打开");
    Check(Target() == diskFile, "Default file launch escaped the workspace or split the argument");
    Tab("browser");
    var count = launches.Count;
    foreach (var denied in new[] { "file:///private", "javascript:alert(1)", "data:text/plain,test", "about:blank",
        "https://user:password@example.com", "http://example.com/a b" })
    {
        Fill("dock-browser-address", denied);
        Press("browser-external");
        Check(launches.Count == count && HasText("请输入完整的 HTTP"), "Unsafe launch " + denied);
    }
    Fill("dock-browser-address", "https://example.com/a?x=1&y=2#ok");
    Press("browser-external");
    Check(launches.Count == count + 1 && Target() == "https://example.com/a?x=1&y=2#ok", "External link changed");
    Check(Elements(host.Root.RootElement).Count(e => e.HasClass("browser-preset")) == 3, "Missing browser presets");
    var backend = new HeadlessWebViewBackend
    {
        SimulatedFailure = WebViewFailureReason.RuntimeNotFound,
        ScriptEvaluator = _ => WebScriptResult.Ok("null")
    };
    WebViewRegistry.RegisterDefault(backend);
    Press("browser-preset");
    Check(HasText("当前平台无法启动内置浏览器"), "WebView initialization failure not recoverable");
    backend.SimulatedFailure = WebViewFailureReason.None;
    backend.DeferInitialization = true;
    Press("browser-reload");
    Check(HasText("加载中…") && backend.PendingInitializationCount == 1, "Retry did not recreate WebView");
    Press("browser-reload");
    Check(HasText("已停止加载"), "Deferred initialization could not be stopped");
    backend.DeferInitialization = false;
    Press("browser-reload");
    void CheckBrowserViewport()
    {
        var viewport = Find(e => e.HasClass("browser-viewport"));
        var area = viewport.GetBoundingClientRect();
        var web = Elements(viewport).OfType<NativeViewHostElement>().Single().GetBoundingClientRect();
        Check(area.Width > 1 && area.Height > 1 && Math.Abs(web.Width - area.Width) <= 1 &&
            Math.Abs(web.Height - area.Height) <= 1 && Math.Abs(web.Left - area.Left) <= 1 &&
            Math.Abs(web.Top - area.Top) <= 1, $"WebView does not fill the browser viewport: {web} in {area}");
    }
    var originalScale = window.RenderScale;
    foreach (var scale in new[] { 1.25, 1.5, 2, originalScale })
    {
        window.Resize(window.ClientSize, scale);
        Frame();
        CheckBrowserViewport();
    }
    var instance = backend.Instances.Last();
    Check(instance.NavigatedUris.Single().AbsoluteUri == "http://localhost:3000/", "Lost pending URL after stop");
    Fill("dock-browser-address", "https://second.example.test/");
    Press("dock-browser-go");
    Press("browser-back");
    Press("browser-external");
    Check(Target() == "http://localhost:3000/", "Back did not synchronize address");
    Press("browser-forward");
    Press("browser-external");
    Check(Target() == "https://second.example.test/", "Forward did not synchronize address");
    var events = (IWebViewEvents)Elements(Find(e => e.Id == "dock-browser")).SelectMany(Owners)
        .OfType<AwAUI.WebView.WebView>().First().EffectiveController;
    Press("browser-reload");
    Check(instance.ReloadCount == 1 && HasText("加载中…"), "Reload did not start");
    Press("browser-reload");
    var second = new Uri("https://second.example.test/");
    events.OnNavigationCompleted(new(second, false));
    Frame();
    Check(instance.StopCount == 1 && HasText("已停止加载") && !HasText("页面加载失败"), "Late failure overwrote stop");
    Press("browser-reload");
    Check(instance.NavigatedUris.Last() == second, "Stopped page lost retry target");
    events.OnNavigationStarting(new(second));
    events.OnNavigationCompleted(new(new Uri("about:blank"), false));
    Frame();
    Check(HasText("页面加载失败"), "Missing navigation failure");
    Press("browser-reload");
    Check(instance.NavigatedUris.Last() == second && !HasText("页面加载失败"), "Retry used the old document instead of failed URL");
    events.OnNavigationStarting(new(second));
    var final = new Uri("https://final.example.test/new");
    events.OnNavigationStarting(new(final, isRedirect: true));
    instance.SimulateTitleChanged("跳转目标页");
    events.OnNavigationCompleted(new(final, true));
    Frame();
    CheckBrowserViewport();
    Press("browser-external");
    Check(Target() == final.AbsoluteUri && HasText("跳转目标页"), "Redirect/title did not update the Dock");
    events.OnNavigationStarting(new(final));
    Fill("dock-browser-address", "https://draft.example.test/");
    events.OnHistoryStateChanged(false, false);
    events.OnNavigationCompleted(new(second, true));
    Frame();
    Press("browser-external");
    Check(Target() == "https://draft.example.test/" && !HasText("加载中…"), "Completion overwrote draft or left loading stuck");
    events.OnNavigationStarting(new(second));
    events.OnNavigationCompleted(new(second, true, httpStatusCode: 503));
    Frame();
    Check(HasText("页面加载失败 · HTTP 503"), "HTTP error was treated as success");
    Press("browser-reload");
    Check(instance.NavigatedUris.Last() == second && !HasText("页面加载失败"), "HTTP error recovery failed");
    var unsafeLink = new WebNavigationStartingEventArgs(new Uri("file:///private"));
    events.OnNavigationStarting(unsafeLink);
    Frame();
    Check(unsafeLink.Cancel && HasText("已阻止不安全"), "Unsafe native redirect was not cancelled");
    instance.SimulateProcessTerminated(WebProcessTerminationKind.Crashed);
    Frame();
    Check(HasText("浏览器进程已退出"), "Missing crash recovery");
    Press("browser-reload");
    Check(instance.IsDisposed && backend.Instances.Last().NavigatedUris.Single() == second, "Crash retry reused a dead controller");
    Press("browser-presets-toggle");
    Check(Elements(host.Root.RootElement).Count(e => e.HasClass("browser-preset")) == 3,
        "Presets inaccessible after crash recovery");
    Press("browser-preset");
    Check(!Elements(host.Root.RootElement).Any(e => e.HasClass("browser-preset")),
        "Preset tray still covers the page after navigation");
    Press("browser-external");
    Check(Target() == "http://localhost:3000/", "Preset did not update the browser target");
    failLaunch = true;
    Press("browser-external");
    failLaunch = false;
    Frame();
    Check(HasText("外部打开失败"), "External launch failure missing");
    Tab("files");
    WebViewRegistry.Reset();
}
CheckExternalTargets();
void CheckFileTargets()
{
    CodeEditor Editor() => Elements(Find(e => e.HasClass("dock-file-editor"))).SelectMany(Owners).OfType<CodeEditor>().First();
    void Go(string target)
    {
        if (!Elements(host.Root.RootElement).Any(e => e.Id == "file-target")) Press("file-location-toggle");
        Fill("file-target", target);
        Press("file-locate");
    }
    int Reads() => commands.OfType<ReadFileCommand>().Count();
    int before = Reads();
    Go("../outside.cs:2");
    Check(Reads() == before && HasText("请输入工作区相对路径"), "Traversal accepted");
    Go("old.md#L2");
    var stale = commands.OfType<ReadFileCommand>().Last();
    Go(diskName + ":3:4");
    var current = commands.OfType<ReadFileCommand>().Last();
    Check(stale.Path == "old.md" && current.Path == diskName, "Location suffix leaked into IPC");
    Reply(new FileReadEvent { Sequence = 211, RequestId = stale.RequestId, Path = stale.Path, TextContent = "stale" });
    Check(workspace.File == null, "Late file displaced pending location");
    Reply(new FileReadEvent { Sequence = 212, RequestId = current.RequestId, Path = diskName, TextContent = "one\r\ntwo\r\nthree" });
    Check(Editor().IsReadOnly && Editor().GetPosition() is { LineNumber: 3, Column: 4 }, $"Pending target lost {Editor().GetPosition()}");
    Check(!Elements(host.Root.RootElement).Any(e => e.Id == "file-target"), "Location bar should start folded");
    Press("file-location-toggle");
    Check(Find(e => e.Id == "file-target").IsAttached, "Location bar did not open");
    Press("file-location-toggle");
    Check(!Elements(host.Root.RootElement).Any(e => e.Id == "file-target"), "Location bar did not close");
    Press("file-default");
    Check((OperatingSystem.IsWindows() ? launches.Last().FileName : launches.Last().ArgumentList.Single()) == diskFile,
        "Preview did not open on disk");
    Go(diskName + "#L2");
    Check(Editor().GetPosition() is { LineNumber: 2, Column: 1 }, "Hash line not applied");
    Press("dock-edit-file");
    Go("2:2");
    window.TypeText("X");
    Frame();
    Check(workspace.CanSave && workspace.FileDraft.Contains("tXwo"), "Caret did not update draft " + workspace.FileDraft);
    var draft = workspace.FileDraft;
    int requested = Reads();
    int started = launches.Count;
    Go("other.cs:1");
    Press("file-default");
    Check(Reads() == requested && launches.Count == started && workspace.FileDraft == draft &&
        HasText("请先保存或放弃修改"), "Dirty draft bypassed");
    Go("1:2");
    Check(Editor().GetPosition() is { LineNumber: 1, Column: 2 } && workspace.FileDraft == draft, "In-place jump lost draft");
    Press("dock-close-file");
    Press("dock-discard-file");
}
CheckFileTargets();
Click(DiskRow(diskName));
Reply(new FileReadEvent { Sequence = 211, RequestId = commands.OfType<ReadFileCommand>().Last().RequestId,
    Path = diskName, TextContent = "original" });
Press("dock-edit-file");
workspace.FileDraft = "draft";
Frame();
Press("file-editor");
Press("editor-choice");
Check(launches.Last().ArgumentList.Last() == diskFile && workspace.FileDraft == "draft" &&
    File.ReadAllText(diskFile) == "original", "External editor changed unsaved content");
DockWorkspace LiveLayout() => Owners(Find(e => e.HasClass("dg-dock-layout"))).OfType<DockLayout>().First().Workspace!;
var beforeReload = LiveLayout();
Press("dock-split");
Check(beforeReload.Root is DockSplit && beforeReload.ActivePaneId == "files" &&
    beforeReload.FindGroupContaining("terminal") != beforeReload.FindGroupContaining("files") &&
    HasText("切回单栏") && workspace.FileDraft == "draft" && FileEditor().Text == "draft",
    "Default split did not preserve the file draft or show the terminal");
Press("dock-split");
Check(beforeReload.Root is DockGroup && beforeReload.AllPanes().Count() == 6 &&
    HasText("分栏显示") && workspace.FileDraft == "draft", "Single tab mode lost draft or panes");
var mainGroup = beforeReload.FindGroupContaining("files")!;
Check(beforeReload.ReorderTab(mainGroup, 1, 0), "Could not reorder Dock");
Check(beforeReload.SplitGroup(mainGroup, beforeReload.FindPane("terminal")!, DockDropZone.Bottom, 0.33),
    "Could not split terminal");
beforeReload.ActivatePane("terminal");
Frame();
var priorWeight = ((DockSplit)beforeReload.Root!).Weights[0];
Check(HasText("切回单栏"), "Manual split did not update the toolbar");
Press("dock-split");
Check(beforeReload.Root is DockGroup && beforeReload.ActivePaneId == "terminal", "Merge changed active terminal");
Press("dock-split");
Check(beforeReload.Root is DockSplit custom && Math.Abs(custom.Weights[0] - priorWeight) < .001 &&
    beforeReload.ActivePaneId == "terminal" && workspace.FileDraft == "draft", "Custom split was not restored");
Press("workspace-toggle-sidebar");
Press("dock-maximize");
host.Mount(new ArcProbePage { ViewModel = model });
Frame();
var restoredPreferences = new DesktopPreferences(sandbox.Settings);
Check(!restoredPreferences.SidebarVisible && restoredPreferences.DockMaximized && restoredPreferences.DockVisible &&
    restoredPreferences.TerminalFolders(alternate).First() == childName && processes.All(p => !p.IsRunning),
    "Unmount lost layout preferences or leaked PTY");
var reopenedWorkspace = new ConversationWorkspace(alternate);
void RemountDesktop(DesktopPreferences preferences)
{
    host.Mount(new ConversationWorkspacePage { Model = reopenedWorkspace, Preferences = preferences, Desktop = desktop, Extensions = app.Extensions });
    Frame();
}
RemountDesktop(restoredPreferences);
var afterReload = LiveLayout();
Check(afterReload.Root is DockSplit split && Math.Abs(split.Weights[0] - priorWeight) < .001 &&
    afterReload.FindGroupContaining("files")!.Panes[0].Id == "changes" && afterReload.ActivePaneId == "terminal" &&
    HasText("还原右栏") && LeftWidth() < 2, "Dock split, tab order, active pane or visibility not restored");
Check(ActiveTerminal().DirectoryPath == subdir && !ActiveTerminal().Running && terminals.Count == 5,
    "Restoring a terminal ran a command or lost the selected directory");
Press("dock-start-terminal");
Check(ActiveTerminal().Running && terminals.Last().WorkingDirectory == subdir, "Restored terminal started in the wrong directory");
var liveTerminal = ActiveTerminal();
Press("dock-split");
Check(LiveLayout().Root is DockGroup && ReferenceEquals(ActiveTerminal(), liveTerminal) && liveTerminal.Running &&
    HasText("还原右栏"), "Merging killed the PTY or changed maximization");
host.Mount(new ArcProbePage { ViewModel = model });
Frame();
RemountDesktop(new DesktopPreferences(sandbox.Settings));
Check(LiveLayout().Root is DockGroup && LiveLayout().ActivePaneId == "terminal", "Single mode lost at restart");
Press("dock-split");
Check(LiveLayout().Root is DockSplit remembered && Math.Abs(remembered.Weights[0] - priorWeight) < .001 &&
    LiveLayout().FindGroupContaining("files")!.Panes[0].Id == "changes" && !ActiveTerminal().Running,
    "Restoring a collapsed custom layout lost proportions or launched a PTY");
Press("workspace-toggle-dock");
host.Mount(new ArcProbePage { ViewModel = model });
Frame();
var hiddenPreferences = new DesktopPreferences(sandbox.Settings);
Check(!hiddenPreferences.DockVisible && !hiddenPreferences.DockMaximized && processes.All(p => !p.IsRunning),
    "Hidden Dock reactivated or leaked a terminal");
var obsoleteDock = new DockWorkspace
{
    Root = new DockGroup([new DockPane("retired/plugin", "旧面板", () => new Text("old")), new DockPane("plan", "计划", () => new Text("plan"))])
};
var missingPlugin = DockLayoutSerializer.Capture(obsoleteDock);
missingPlugin.ActivePaneId = "retired/plugin";
var obsoleteGroup = obsoleteDock.FindGroupContaining("plan")!;
obsoleteGroup.AddPane(new DockPane("context", "参考资料", () => new Text("context")));
Check(obsoleteDock.SplitGroup(obsoleteGroup, obsoleteDock.FindPane("plan")!, DockDropZone.Right),
    "Could not prepare previous plugin layout");
hiddenPreferences.SaveDock(new Dictionary<string, string?>
    {
        ["workspace:" + alternate] = """{"schemaVersion":999}""",
        ["session:layout-a"] = DockLayoutSerializer.SerializeSnapshot(missingPlugin)
    },
    new Dictionary<string, string[]> { [alternate] = ["../escape", "missing-directory"] },
    new Dictionary<string, string?> { ["session:layout-a"] = DockLayoutSerializer.Serialize(obsoleteDock) });
RemountDesktop(new DesktopPreferences(sandbox.Settings));
Check(RightWidth() < 2 && LiveLayout().ActivePaneId == "files", "Invalid layout did not fall back safely");
Press("workspace-toggle-dock");
Tab("terminal");
Check(ActiveTerminal().DirectoryPath == alternate && terminals.Count == 6 && File.ReadAllText(sandbox.Settings).Contains("unrelatedSetting"),
    "Invalid saved directories escaped the workspace or unrelated settings were lost");
var restoredCommands = new List<ClientCommand>();
reopenedWorkspace.Requested += restoredCommands.Add;
reopenedWorkspace.ConfigureConnection(true, "已连接");
void OpenLayoutSession(string id)
{
    reopenedWorkspace.Open(id);
    reopenedWorkspace.Apply(OpenReply(restoredCommands.OfType<OpenSessionCommand>().Last(), id, alternate, 212));
    Frame();
}
OpenLayoutSession("layout-a");
Check(LiveLayout().ActivePaneId == "files" && LiveLayout().AllPanes().Count() == 6 &&
    LiveLayout().FindPane("retired/plugin") == null && LiveLayout().FindGroupContaining("plan")!.Panes[0].Id == "plan",
    "Missing extension lost built-in panes or discarded a valid tab order");
Tab("plan");
Press("dock-split");
Check(LiveLayout().AllPanes().Count() == 6 && LiveLayout().FindPane("retired/plugin") == null &&
    LiveLayout().FindGroupContaining("plan") != LiveLayout().FindGroupContaining("context") &&
    LiveLayout().FindGroupContaining("context") == LiveLayout().FindGroupContaining("files"),
    "Restored split revived a removed plugin or dropped newly available panes");
OpenLayoutSession("layout-b");
Check(HasText("分栏显示") && LiveLayout().Root is DockGroup, "Session inherited split mode");
OpenLayoutSession("layout-a");
Check(HasText("切回单栏") && LiveLayout().ActivePaneId == "plan", "Session lost split mode");
Press("dock-split");
OpenLayoutSession("layout-b");
Check(LiveLayout().ActivePaneId == "files", "New session inherited another session's selection");
void OpenReading(params ConversationItem[] items)
{
    reopenedWorkspace.Open("reading");
    var response = OpenReply(restoredCommands.OfType<OpenSessionCommand>().Last(), "阅读", alternate, 213);
    reopenedWorkspace.Apply(response with { Snapshot = response.Snapshot with
        { Turns = [new("read", now, TurnStatus.Completed, items)] } });
    Frame();
}
var historyRows = Enumerable.Range(0, 72).Select(i => (ConversationItem)new NoticeItem
    { Id = "line-" + i, At = now, Text = $"第 {i} 条消息\n详情\n第三行" }).ToArray();
OpenReading(historyRows);
Element History() => Find(e => e.Id == "conversation-history");
var scroller = History().ScrollController!;
Check(scroller.MaxOffset.Y > 100 && Math.Abs(scroller.MaxOffset.Y - scroller.OffsetY) < 1, "History failed to start at bottom");
_ = scroller.ScrollTo(0, 0, ScrollAnimation.Instant);
Frame();
float RelativeTop(string id) => Find(e => e.GetAttribute("data-message") == id).GetBoundingClientRect().Y - History().GetBoundingClientRect().Y;
var beforePrepend = RelativeTop("line-24");
Press("conversation-earlier");
Check(Math.Abs(beforePrepend - RelativeTop("line-24")) < 2 && HasText("第 0 条消息"), "Prepend lost first visible row");
_ = scroller.ScrollTo(0, 330, ScrollAnimation.Instant);
Frame();
var position = reopenedWorkspace.Current!.Reading ?? throw new Exception("Missing reading position");
var anchorTop = RelativeTop(position.ItemId);
var added = new NoticeItem { Id = "added", At = now, Text = "新消息" };
reopenedWorkspace.Apply(new ItemAddedEvent { Sequence = 214, SessionId = "reading", TurnId = "read", Item = added });
Frame();
Check(Math.Abs(RelativeTop(position.ItemId) - anchorTop) < 2, "Appending moved the reading anchor");
OpenLayoutSession("layout-b");
OpenReading([..historyRows, added]);
Check(Math.Abs(RelativeTop(position.ItemId) - anchorTop) < 2, "Switch lost the session reading position");
Press("conversation-latest");
Check(reopenedWorkspace.Current!.Reading == null && Math.Abs(History().ScrollController!.OffsetY - History().ScrollController!.MaxOffset.Y) < 1,
    "Jump to latest failed to resume following");

var spoken = new AssistantMessageItem { Id = "spoken", At = now, Text = "**你好** [文档](https://example.test) ```secret```" };
var call = new ToolCallItem { Id = "call", At = now, ToolName = "read_file", InvocationId = "i",
    Status = ToolCallStatus.Running, ArgumentsJson = """{"path":"main.cs","size":12345678901234567890}""" };
OpenReading(spoken, spoken with { Id = "streaming", IsStreaming = true }, call);
Press("work-toggle");
void SpeechFlag(bool enabled)
{
    reopenedWorkspace.Apply(new BuiltInPluginsConfigEvent { Sequence = 215, Config = builtIns with
        { ExperimentalFlags = new Dictionary<string, bool> { ["read-aloud"] = enabled } } });
    Frame();
}
int SpeechButtons() => Elements(host.Root.RootElement).Count(e => e.HasClass("message-speak"));
SpeechFlag(false);
Check(SpeechButtons() == 0, "Speech enabled by default");
SpeechFlag(true);
Check(SpeechButtons() == 1, "Streaming message can be read aloud");
Press("message-speak");
Check(utterances.Last().Text == "你好 文档 代码片段。" && HasLabel("message-speak", "停止朗读"), "Unexpected speech content");
Press("message-speak");
Check(utterances.Last().Token.IsCancellationRequested, "Speech toggle failed");
Press("message-speak");
SpeechFlag(false);
Check(utterances.Last().Token.IsCancellationRequested && SpeechButtons() == 0, "Plugin did not stop speech");
SpeechFlag(true);
failSpeech = true;
Press("message-speak");
Check(HasText("朗读失败"), "Speech failure not reported");
failSpeech = false;
Press("message-speak");
AwA.Arc.Special.Ai.ToolCall CardControl() => Elements(host.Root.RootElement).SelectMany(Owners)
    .OfType<AwA.Arc.Special.Ai.ToolCall>().First(c => c.DisplayedItem.Id == call.InvocationId);
Check(CardControl().DisplayedItem.Input.Last().Value == "12345678901234567890", "Tool argument lost precision");
void UpdateCall(ToolCallItem item)
{
    reopenedWorkspace.Apply(new ItemUpdatedEvent { Sequence = 216, SessionId = "reading", Item = item });
    Frame();
}
UpdateCall(call with { Status = ToolCallStatus.Succeeded, ResultText = """{"total":42}""",
    ApprovalElapsed = TimeSpan.FromMilliseconds(75), ExecutionElapsed = TimeSpan.FromMilliseconds(180) });
Check(CardControl().DisplayedItem is { EffectiveOutput: AwA.Arc.Special.Ai.ToolCallJsonOutput, Duration.TotalMilliseconds: 255 },
    "Structured tool output or timing missing");
var toolHead = Find(e => e.GetAttribute("data-slot") == "arc-tool-call-header");
Check(!CardControl().EffectiveExpanded, "Historical tool cards should start collapsed");
Click(toolHead);
Check(CardControl().EffectiveExpanded && HasText("main.cs"), "Arc tool details did not expand");
UpdateCall(call with { Status = ToolCallStatus.Failed, ArgumentsJson = "{broken", Diagnostic = "读取失败", ResultText = "partial" });
Check(Find(e => e.HasClass("tool-failure")).TextContent == "读取失败", "Missing tool failure summary");
Check(CardControl().DisplayedItem.Input.Single().Value == "{broken" && HasText("读取失败") && HasText("partial"),
    "Malformed input or failure output lost");
Check(Find(e => e.GetAttribute("data-slot") == "arc-tool-call-actions").GetBoundingClientRect().Width == 0,
    "Transcript exposed simulated retry");
UpdateCall(call with { Status = ToolCallStatus.Unknown, MayHaveIrreversibleEffects = true });
Check(HasText("请人工核实，不要重试") && HasText("不可逆影响"), "Unknown outcome lost the safety warning");
UpdateCall(call with { Status = ToolCallStatus.AwaitingApproval });
Check(Find(e => e.GetAttribute("data-slot") == "arc-tool-call-actions").GetBoundingClientRect().Width == 0,
    "History exposed simulated approval actions");
UpdateCall(call with { Status = ToolCallStatus.Succeeded, ResultText = "123" });
Check(CardControl().DisplayedItem.EffectiveOutput is AwA.Arc.Special.Ai.ToolCallTextOutput,
    "A numeric text result became a JSON viewer");
OpenLayoutSession("layout-b");
Check(utterances.Last().Token.IsCancellationRequested, "Speech continued in another session");
CheckWorkSettings();
void CheckWorkSettings()
{
    var intermediateAnswer = new AssistantMessageItem { Id = "intermediate", At = now, Text = "阶段答复" };
    var lastAnswer = intermediateAnswer with { Id = "final", Text = "最终结论" };
    var thought = new ReasoningItem { Id = "thought", At = now, Text = "推理摘要示例\n第二行" };
    bool HasReply(string text) => Elements(History()).SelectMany(Owners).OfType<Markdown>().Any(m => m.Text == text);
    OpenReading(thought, intermediateAnswer, lastAnswer);
    Check(HasReply("阶段答复") && HasReply("最终结论") && !HasText("推理摘要示例"), "Standard completion did not fold steps");
    Shortcut(PhysicalKey.Comma, primary);
    var configPath = Path.Combine(Path.GetDirectoryName(sandbox.Settings)!, "provider-config.json");
    Press("admin-open-config");
    Check(File.ReadAllText(configPath).Trim() == "{}" &&
        (OperatingSystem.IsWindows() ? launches.Last().FileName : launches.Last().ArgumentList.Single()) == configPath,
        "Wrong provider file or application");
    Check(sandbox.ProviderFileIsPrivate(), "Provider file permissions too open");
    File.WriteAllText(configPath, """{"existing":"test-only"}""");
    failLaunch = true;
    Press("admin-open-config");
    Check(HasText("无法打开 provider-config.json") && !HasText("test-only"), "Launch failure leaked file content or was ignored");
    failLaunch = false;
    Press("admin-open-config");
    Check(File.ReadAllText(configPath) == """{"existing":"test-only"}""", "Opening replaced provider settings");
    Press("admin-Appearance");
    Press("work-compact");
    Press("work-final");
    Press("admin-back");
    Check(!HasReply("阶段答复") && HasReply("最终结论"), "Intermediate answer was not folded");
    Press("work-toggle");
    Check(HasReply("阶段答复") && !HasText("推理摘要示例"), "Compact mode exposed reasoning preview");
    void SetDisplay(params string[] choices)
    {
        Shortcut(PhysicalKey.Comma, primary);
        Press("admin-Appearance");
        foreach (var choice in choices) Press("work-" + choice);
        Press("admin-back");
    }
    SetDisplay("detailed", "next");
    var restoredPolicy = new DesktopPreferences(sandbox.Settings).WorkDetail;
    Check(restoredPolicy is { Mode: DougongDesktop.Ui.Core.TranscriptViewMode.Detailed,
        CollapseTiming: DougongDesktop.Ui.Core.CollapseTiming.NextInput, FoldedReplies: DougongDesktop.Ui.Core.FoldedReplies.Final }
        && File.ReadAllText(sandbox.Settings).Contains("unrelatedSetting"), "Work policy did not round trip");
    Check(HasReply("阶段答复") && HasText("推理摘要示例"), "Next input mode folded too early");
    reopenedWorkspace.Apply(new TurnStartedEvent { Sequence = 217, SessionId = "reading", TurnId = "next" });
    reopenedWorkspace.Apply(new ItemAddedEvent { Sequence = 218, SessionId = "reading", TurnId = "next",
        Item = new UserMessageItem { Id = "next-input", At = now, Text = "继续检查" } });
    Frame();
    Check(!HasReply("阶段答复") && HasReply("最终结论") && HasText("继续检查"), "Next turn did not fold completed work");
    SetDisplay("verbose");
    Check(HasReply("阶段答复") && HasText("推理摘要示例") &&
        !Elements(History()).Any(e => e.HasClass("work-toggle")), "Verbose mode still folded work");
    SetDisplay("standard", "all", "completion");
    Check(HasReply("阶段答复") && !HasText("推理摘要示例"), "Standard mode did not restore all replies");
}
void CheckTrajectory()
{
    var tool = call with { Status = ToolCallStatus.Failed, Diagnostic = "访问失败", ResultText = "trace-needle",
        ExecutionElapsed = TimeSpan.FromMilliseconds(50), At = now.AddSeconds(1) };
    OpenReading(new UserMessageItem { Id = "trace-input", At = now, Text = "输入样例" }, spoken, tool);
    Press("session-more");
    var quickActions = Find(e => e.Role == Role.Menu && e.GetAttribute("data-state") == "open");
    Check(HasText("在工作区打开终端") && HasText("导出会话日志"), "Missing workspace shortcuts");
    Click(Elements(quickActions).Single(e => e.Role == Role.MenuItem && e.TextContent?.Contains("复制会话为 Markdown") == true));
    var deadline = System.Diagnostics.Stopwatch.StartNew();
    while (quickActions.IsAttached && deadline.Elapsed < TimeSpan.FromSeconds(2)) { Thread.Sleep(10); Frame(); }
    Check(host.Root.Input.Clipboard?.GetTextAsync().GetAwaiter().GetResult()?.Contains("你好") == true,
        "Session quick action copied the wrong transcript");
    Press("session-more");
    quickActions = Find(e => e.Role == Role.Menu && e.GetAttribute("data-state") == "open");
    Click(Elements(quickActions).Single(e => e.Role == Role.MenuItem && e.TextContent?.Contains("会话反馈") == true));
    Frame();
    Press("category-task-result");
    window.Resize(new Size(640, 480), 1);
    Frame();
    CheckActionBounds(640, 480, "category-task-result", "session-feedback-close", "session-feedback-submit");
    var category = Find(e => e.HasClass("category-task-result"));
    Check(category.GetAttribute("aria-pressed") == "true" && category.TextContent?.Contains('✓') == false,
        "Feedback category lost its selected state or changed its name");
    window.Resize(options.Size, 1);
    Frame();
    Fill("session-comment", "会话级诊断");
    Press("session-feedback-submit");
    Check(restoredCommands.Last() is SubmitFeedbackCommand { ItemId: "session:reading", SessionId: "reading",
        Reason: "[task-result] 会话级诊断", Rating: FeedbackRating.Down }, "Session feedback routed to wrong target");
    reopenedWorkspace.TransportFailed(restoredCommands.Last(), "本地写入失败");
    Frame();
    Check(HasText("本地写入失败"), "Feedback transport failure hidden");
    Press("session-feedback-submit");
    Check(restoredCommands.Last() is SubmitFeedbackCommand { Reason: "[task-result] 会话级诊断" }, "Feedback retry lost draft");
    reopenedWorkspace.Delivered(restoredCommands.Last());
    Frame();
    Check(HasText("反馈已发送至本地引擎"), "Feedback receipt missing");
    Press("session-feedback-close");
    Press("session-trajectory");
    Check(restoredCommands.Last() is ListSubagentsCommand { SessionId: "reading" }, "Trace did not refresh agents");
    var agent = childAgent with { Id = "trace-agent", Label = "轨迹审查", ParentTurnId = "read", StartedAt = now.AddSeconds(1) };
    reopenedWorkspace.Apply(new SubagentsListedEvent { Sequence = 220, RequestId = restoredCommands.Last().RequestId,
        SessionId = "reading", Agents = [agent] });
    Frame();
    AwA.Arc.Special.Ai.AgentTimeline TimelineControl() => Elements(host.Root.RootElement)
        .SelectMany(Owners).OfType<AwA.Arc.Special.Ai.AgentTimeline>().First();
    Check(TimelineControl().Run is { Agents.Count: 2, Handoffs.Count: > 0 } run &&
        run.Spans.Any(s => s.Id == tool.Id && s.Status == AwA.Arc.Special.Ai.AgentTimelineSpanStatus.Failed) &&
        Find(e => e.GetAttribute("data-slot") == "arc-agent-timeline-plot").GetBoundingClientRect().Width > 0,
        "Trace did not render the real tool failure and agent handoff");
    Element Track() => Find(e => e.HasClass("dg-trace-track"));
    int CountTrace(string css) => Elements(host.Root.RootElement).Count(e => e.HasClass(css));
    CheckNarrowActions("trajectory", "trace-scale", "dg-trace-track");
    var chart = Track().GetBoundingClientRect();
    Check(chart.Width > 100 && CountTrace("trace-lane-0") == 1 && CountTrace("trace-lane-1") == 1 &&
        CountTrace("trace-lane-2") == 2 && CountTrace("trace-event") == 4, $"Incorrect overview {chart} / {CountTrace("trace-band")}");
    var colors = Elements(Track()).Where(e => e.HasClass("trace-band")).Select(e => e.ComputedStyle!)
        .Select(style => style.ResolveColor(style.BackgroundColor)).Distinct().ToArray();
    Check(colors.Length == 4 && !colors.Contains(default), "Trace colors missing " + string.Join(", ", colors));
    var firstBand = Find(e => e.HasClass("trace-lane-0")).GetBoundingClientRect();
    Check(Math.Abs(firstBand.Width - chart.Width / 4) < 2, $"Incorrect sequence scale {firstBand} / {chart}");
    void Brush(float from, float to, int time)
    {
        var rect = Track().GetBoundingClientRect();
        if (Track().GetScrollContainer() is { Element: { } owner } scroll && rect.Top < owner.GetBoundingClientRect().Top)
        {
            _ = scroll.ScrollTo(0, 0, ScrollAnimation.Instant);
            Frame();
            rect = Track().GetBoundingClientRect();
        }
        void PointAt(RawPointerEventType type, float x, int ms) =>
            window.SendPointer(new RawPointerEvent(type, PointerType.Mouse, 1,
                new Point(rect.X + rect.Width * x, rect.Y + rect.Height / 6),
                type == RawPointerEventType.Move ? PointerButtons.None : PointerButtons.Left,
                type == RawPointerEventType.Up ? PointerButtons.None : PointerButtons.Left,
                KeyModifiers.None, TimeSpan.FromMilliseconds(ms)));
        PointAt(RawPointerEventType.Down, from, time);
        PointAt(RawPointerEventType.Move, to, time + 20);
        Frame();
        PointAt(RawPointerEventType.Up, to, time + 40);
        Frame();
    }
    Brush(.1f, .1f, 3000);
    Check(HasText("输入样例") && CountTrace("trace-picked") == 1, "Click missed input lane");
    Brush(.45f, .05f, 4000);
    Check(CountTrace("trace-event") == 2 && CountTrace("trace-selection") == 1 && HasText("选中范围"),
        $"Reverse brush failed {CountTrace("trace-event")} / {CountTrace("trace-selection")}");
    Shortcut(PhysicalKey.Escape, KeyModifiers.None);
    Check(CountTrace("trace-event") == 4 && CountTrace("trace-selection") == 0, "Escape closed trajectory instead of clearing range");
    Press("trace-scale");
    Check(HasText("切换为等宽序列") && Math.Abs(Find(e => e.HasClass("trace-lane-0")).GetBoundingClientRect().Width - firstBand.Width) > 2,
        "Actual timing did not change band geometry");
    Brush(.1f, .8f, 5000);
    Press("trace-reset");
    Brush(.1f, .8f, 6000);
    Brush(.2f, .2f, 7000);
    Brush(.2f, .2f, 7130);
    Check(CountTrace("trace-selection") == 0, "Double click failed to reset timing range");
    Press("trace-scale");
    Press("trace-fold-children");
    Check(CountTrace("trace-event") == 3, "Child collapse hid parent tool");
    Press("trace-fold-children");
    Press("trace-fold-calls");
    Check(CountTrace("trace-event") == 2, "Parent collapse left nested subagent");
    Press("trace-fold-calls");
    window.Resize(new Size(640, 480), 1);
    Frame();
    Press("trace-failed");
    CheckResultVisible("trace-event");
    Press("trace-event");
    var closeDetail = Find(e => e.HasClass("trace-close")).GetBoundingClientRect();
    var traceViewport = Find(e => e.HasClass("dg-admin-scroll")).GetBoundingClientRect();
    Check(closeDetail.Top >= traceViewport.Top - 1 && closeDetail.Bottom <= traceViewport.Bottom + 1,
        $"Selected event details not brought into view: {closeDetail} in {traceViewport}");
    Check(HasText("trace-needle") && HasText("访问失败") && HasText("main.cs"), "Trace inspector omitted arguments, output or diagnostic");
    window.Resize(options.Size, 1);
    Frame();
    Press("trace-close");
    Press("trace-agents");
    Check(HasText("轨迹审查"), "Subagent filter missed handoff");
    Press("trace-event");
    Check(HasText("主智能体 → 轨迹审查"), "Agent handoff details missing");
    Press("trace-clear");
    Fill("trace-search", "no-match");
    Check(HasText("没有匹配的事件"), "Search did not filter the ledger");
    Fill("trace-search", "TRACE-NEEDLE");
    Check(HasText("1 个事件"), "Search missed a result payload");
    Press("trace-clear");
    reopenedWorkspace.Apply(new TurnStartedEvent { Sequence = 221, SessionId = "reading", TurnId = "live" });
    var live = spoken with { Id = "live-answer", Text = "流式轨迹", At = DateTimeOffset.UtcNow, IsStreaming = true };
    reopenedWorkspace.Apply(new ItemAddedEvent { Sequence = 222, SessionId = "reading", TurnId = "live", Item = live });
    Frame();
    Check(TimelineControl().IsLive && HasText("第 2 轮"), "Running timeline did not follow new turns");
    reopenedWorkspace.Apply(new ItemUpdatedEvent { Sequence = 223, SessionId = "reading",
        Item = live with { Text = "本轮已更新", IsStreaming = false } });
    reopenedWorkspace.Apply(new TurnCompletedEvent { Sequence = 224, SessionId = "reading", TurnId = "live", Status = TurnStatus.Completed });
    Frame();
    Check(!TimelineControl().IsLive, "Finished trace remained live");
    Press("trace-fold-turns");
    Check(CountTrace("trace-group") == 2 && CountTrace("trace-event") == 0, "Batch collapse left rows");
    Press("trace-group");
    Check(CountTrace("trace-event") == 1, "Individual turn toggle changed another group");
    Press("trace-fold-turns");
    Press("trace-fold-turns");
    Check(CountTrace("trace-event") == 5, "Batch expansion lost events");
    Press("trace-prev");
    Check(HasText("第 1 轮"), "Trace previous turn missing");
    Press("trace-next");
    Press("trace-event");
    Check(HasText("本轮已更新"), "Trace retained the streaming body");
    Press("trace-close");
    long sequence = 225;
    foreach (var (status, caption) in new[] { (TurnStatus.Cancelled, "已取消"), (TurnStatus.Failed, "失败") })
    {
        var id = "trace-" + status;
        reopenedWorkspace.Apply(new TurnStartedEvent { Sequence = sequence++, SessionId = "reading", TurnId = id });
        reopenedWorkspace.Apply(new ItemAddedEvent { Sequence = sequence++, SessionId = "reading", TurnId = id,
            Item = spoken with { Id = id + "-answer", Text = "未完成的回合", At = DateTimeOffset.UtcNow } });
        Frame();
        reopenedWorkspace.Apply(new TurnCompletedEvent { Sequence = sequence++, SessionId = "reading", TurnId = id, Status = status });
        Frame();
        Check(!TimelineControl().IsLive && Elements(Find(e => e.HasClass("dg-admin-scroll")))
            .Any(e => e.TextContent == caption), $"Trace mislabeled {status} without a failed tool span");
    }
    Press("admin-back");
    OpenLayoutSession("layout-b");
    PaletteSearch("trajectory");
    Shortcut(PhysicalKey.Enter, KeyModifiers.None);
    Check(HasText("还没有运行轨迹") && !HasText("本轮已更新"), "Trajectory leaked across sessions");
    Shortcut(PhysicalKey.Escape, KeyModifiers.None);
}
CheckTrajectory();
void CheckFleet()
{
    var firstTurn = new TurnSnapshot("fleet-a", now, TurnStatus.Completed,
        [spoken with { Id = "reply-a", Text = "首轮主控答复" }]);
    var secondTurn = new TurnSnapshot("fleet-b", now.AddSeconds(5), TurnStatus.Running,
        [spoken with { Id = "reply-b", Text = "次轮主控答复", At = now.AddSeconds(6) }]);
    void OpenFleetSession()
    {
        reopenedWorkspace.Open("fleet-session");
        var opened = OpenReply(restoredCommands.OfType<OpenSessionCommand>().Last(), "编队自检", alternate, 230);
        reopenedWorkspace.Apply(opened with { Snapshot = opened.Snapshot with { Turns = [firstTurn, secondTurn], IsRunning = true },
            LatestUsage = new UsageReportedEvent { Sequence = 230, SessionId = "fleet-session", StepCount = 4,
                CumulativeInputTokens = 140, CumulativeOutputTokens = 55, EstimatedContextTokens = 100, ContextWindowTokens = 400 } });
        Frame();
    }
    OpenFleetSession();
    Press("session-fleet");
    Check(restoredCommands.Last() is ListSubagentsCommand { SessionId: "fleet-session" }, "Fleet used wrong session");
    var worker = new SubagentInfo("worker-a", "校验成员", SubagentRunState.Completed, now.AddSeconds(1), "fleet-a", 3);
    var builder = new SubagentInfo("worker-b", "构建成员", SubagentRunState.Running, now.AddSeconds(7), "fleet-b", 2);
    var other = worker with { Id = "foreign", Label = "其他会话成员", ParentTurnId = "other" };
    var unknown = worker with { Id = "unknown", Label = "未关联成员", ParentTurnId = null };
    void ListFleet(SubagentInfo[] agents, string? error = null, SubagentOutcome? outcome = null)
    {
        var current = reopenedWorkspace.Current!;
        var pending = current.Tasks.AgentRequest ?? throw new InvalidOperationException("No fleet request for " + current.Id);
        reopenedWorkspace.Apply(new SubagentsListedEvent { Sequence = 231, RequestId = pending,
            SessionId = current.Id, Agents = agents, Error = error, Outcome = outcome });
        Frame();
    }
    ListFleet([worker, builder, other, unknown]);
    Check(HasText("主控 · 编队自检") && HasText("运行中 · Test") && HasText("2 轮 · 4 步") &&
        HasText("累计 195 tok") && HasText("上下文约 25") && HasText("子智能体 2 个") &&
        !HasText("其他会话成员") && !HasText("未关联成员"), "Fleet included shared registry entries or lost lead metrics");
    CheckNarrowActions("fleet", "fleet-lead", "fleet-member", "fleet-clear");
    bool HasMember(string name) => Elements(host.Root.RootElement).Any(e =>
        e.HasClass("fleet-member") && e.TextContent?.Contains(name) == true);
    void Member(string name) => Click(Find(e => e.HasClass("fleet-member") && e.TextContent?.Contains(name) == true));
    void Activity(string name)
    {
        var target = Find(e => e.HasClass("fleet-event") && e.TextContent?.Contains(name) == true);
        _ = target.GetScrollContainer()?.ScrollIntoView(target, ScrollAlignment.Center);
        Frame();
        Click(target);
    }
    Press("fleet-lead");
    Check(HasText("跨轮活动 · 2 条"), "Lead activity did not include both turns");
    Activity("第 1 轮");
    Check(HasText("首轮主控答复") && HasText("第 1 轮 · 全队时间线"), "Selecting earlier event did not move timeline");
    Activity("第 2 轮");
    Check(HasText("次轮主控答复") && HasText("第 2 轮 · 全队时间线"), "Later event retained earlier detail");
    Press("fleet-close");
    Fill("fleet-query", "WORKER-B");
    Check(!HasMember("校验成员") && HasMember("构建成员"), "Member id filter failed");
    window.Resize(new Size(640, 480), 1);
    Frame();
    Member("构建成员");
    CheckResultVisible("fleet-action");
    window.Resize(options.Size, 1);
    Frame();
    Check(HasText("来源回合 fleet-b") && HasText("跨轮活动 · 1 条"), "Member detail was not scoped");
    Press("fleet-action");
    Check(restoredCommands.Last() is ListSubagentsCommand && HasText("构建成员 · worker-b"),
        "Cancel skipped confirmation or omitted the selected member");
    Press("admin-confirm-ok");
    Check(restoredCommands.Last() is CancelSubagentCommand { SessionId: "fleet-session", SubagentId: "worker-b" },
        "Wrong fleet cancellation");
    builder = builder with { State = SubagentRunState.Cancelled };
    ListFleet([worker, builder]);
    Press("fleet-clear");
    Press("fleet-filter-failed");
    Check(HasMember("构建成员") && !HasMember("校验成员"), "Cancelled member filter failed");
    Press("fleet-filter-done");
    Member("校验成员");
    Activity("第 1 轮");
    Check(HasText("主控 → 校验成员") && HasText("校验成员 → 主控"), "Delegation and report not linked");
    Press("admin-refresh");
    ListFleet([], "编队刷新失败");
    Check(HasText("编队刷新失败") && HasText("来源回合 fleet-a"), "Failed refresh removed valid selection");
    Press("fleet-action");
    Press("admin-confirm-ok");
    Check(restoredCommands.Last() is TakeSubagentResultCommand { SubagentId: "worker-a" }, "Wrong fleet result target");
    ListFleet([builder], outcome: new(worker.Id, worker.State, "校验完整结果", null, 3));
    Check(HasText("校验完整结果") && !Elements(host.Root.RootElement).Any(e => e.HasClass("fleet-action")),
        "Claimed task disappeared or could be claimed twice");
    reopenedWorkspace.Apply(new SubagentUpdatedEvent { Sequence = 232, SessionId = "fleet-session",
        Agent = worker with { State = SubagentRunState.Running } });
    Frame();
    Check(HasText("校验完整结果") && !reopenedWorkspace.Current!.Tasks.Agents.ContainsKey(worker.Id),
        "A late running event resurrected the consumed member");
    Press("fleet-trace");
    Check(HasText("第 1 轮") && HasText("校验完整结果"), "Fleet did not deep-link the matching trajectory");
    Press("admin-back");
    OpenLayoutSession("layout-b");
    PaletteSearch("fleet");
    Shortcut(PhysicalKey.Enter, KeyModifiers.None);
    Check(reopenedWorkspace.Current?.Id == "layout-b" && HasText("正在同步编队"), "Palette missed pending fleet request");
    ListFleet([worker, other]);
    Check(HasText("当前会话尚无可关联") && !HasText("校验完整结果"), "Fleet crossed sessions");
    Press("admin-back");
    OpenFleetSession();
    Press("session-trajectory");
    Press("admin-Fleet");
    ListFleet([builder]);
    Member("校验成员");
    Check(HasText("校验完整结果"), "Reopening the session orphaned the claimed result");
    Press("fleet-lead");
    for (var n = 0; n < 25; n++)
        reopenedWorkspace.Apply(new ItemAddedEvent { Sequence = 240 + n, SessionId = "fleet-session", TurnId = "fleet-b",
            Item = new AssistantMessageItem { Id = $"batch-{n}", At = now.AddSeconds(10 + n), Text = $"批次 {n}" } });
    Frame();
    int ActivityCount() => Elements(host.Root.RootElement).Count(e => e.HasClass("fleet-event"));
    Check(ActivityCount() == 24, "Long fleet activity list not paged");
    Press("fleet-more");
    Check(ActivityCount() == 27, "Paging lost activity rows");
    Activity("第 1 轮");
    Check(HasText("首轮主控答复"), "Paged activity opened a different turn");
    Press("admin-back");
    OpenLayoutSession("layout-b");
}
CheckFleet();
void CheckPluginGuide()
{
    var origin = reopenedWorkspace.Current!;
    var prior = restoredCommands.Count;
    ViewAction("创建你的插件");
    Check(HasText("conversation.view") && HasText("创造模式"), "Missing view creation guide");
    Press("plugin-guide-cancel");
    Check(restoredCommands.Count == prior, "Cancel changed the default preset");
    var composer = Elements(host.Root.RootElement).SelectMany(Owners).OfType<ChatComposer>().First();
    reopenedWorkspace.ImportAttachments(origin, [diskFile]);
    composer.SetText("已有内容");
    Frame();
    ViewAction("创建你的插件");
    Press("plugin-guide-start");
    var first = restoredCommands.Last();
    Check(first is ActivateAgentPresetCommand { Id: "builtin-creator" } && origin.Draft == "已有内容", "Draft changed before activation");
    reopenedWorkspace.TransportFailed(first, "创造模式不可用");
    Frame();
    Check(origin.Draft == "已有内容" && HasText("创造模式不可用"), "Preset failure damaged draft");
    ViewAction("创建你的插件");
    Press("plugin-guide-start");
    var activate = restoredCommands.Last();
    var success = new AgentPresetsListedEvent { Sequence = 300, RequestId = activate.RequestId,
        ActivePresetId = "builtin-creator", Presets = [new("builtin-creator", "创造模式", "创作插件", "Create")] };
    reopenedWorkspace.Apply(success with { RequestId = first.RequestId });
    Check(origin.Draft == "已有内容", "Stale creator response changed the draft");
    reopenedWorkspace.Apply(success);
    Frame();
    Check(origin.Draft == "已有内容\n\n创建一个 DSH 会话视图插件。" && composer.Text == origin.Draft,
        "Creation prompt did not append to composer");
    window.TypeText("展现报告");
    Frame();
    Check(origin.Draft.Contains("展现报告") && origin.DraftAttachments.Contains(diskFile), "Creator lost input focus or attachments");
    OpenReading(spoken);
    ViewAction("创建你的插件", true);
    Check(HasText("sidebar.right.pane.tab") && HasText("新建创造会话"), "Dock did not guide user to a new session");
    Press("plugin-guide-start");
    var create = (CreateSessionCommand)restoredCommands.Last();
    reopenedWorkspace.Apply(new SessionOpenedEvent { Sequence = 301, RequestId = create.RequestId,
        Snapshot = new("creation", "创造", alternate, 301, [], false, "Test") });
    Frame();
    Check(reopenedWorkspace.Current?.Draft == "创建一个 DSH 右侧栏工具插件。" &&
        !restoredCommands.Skip(prior).OfType<StartTurnCommand>().Any(), "Dock prompt missing or sent automatically");
    window.TypeText("筛选");
    Frame();
    Check(reopenedWorkspace.Current!.Draft.Contains("筛选"), "New session did not focus the creation prompt");
    OpenLayoutSession("layout-b");
    Check(reopenedWorkspace.Current == origin && origin.Draft.Contains("展现报告"), "Plugin guide replaced the originating session");
}
CheckPluginGuide();
void CheckAuditRegressions()
{
    var livePage = Owners(Find(e => e.Id == "conversation-workspace")).OfType<ConversationWorkspacePage>().First();
    var livePrefs = livePage.Preferences;

    // 1. Secondary host close must not dispose app-wide Extensions, and OS reduced-motion preference must sync.
    var prevReduced = app.Preferences.Reduced;
    if (prevReduced) app.Preferences.Save(app.Preferences.Appearance, false);
    var osReduced = new TestReducedMotionPreference();
    var secondaryOpts = new WindowOptions { Size = new Size(800, 600) };
    var secondaryWin = (HeadlessWindow)platform.CreateWindow(secondaryOpts);
    using (var secondaryHost = new UIHost(secondaryWin, new SoftwareRenderBackend(), new TestTextEngine(),
        platform.Dispatcher, platform.HeadlessSettings, secondaryOpts))
    {
        app.ConfigureHost(secondaryHost, platform.AppearancePreference, osReduced);
        osReduced.Set(true);
        Frame();
        Check(ArcThemeManager.Peek().MotionLevel == ArcMotionLevel.Reduced, "OS reduced-motion preference did not update ArcTheme");
        osReduced.Set(false);
        Frame();
        Check(ArcThemeManager.Peek().MotionLevel == ArcMotionLevel.Full, "OS reduced-motion reset did not restore full motion");
        secondaryWin.Close();
    }
    Check(!app.Extensions.IsDisposed, "Closing a secondary host disposed shared Extensions");
    if (prevReduced) app.Preferences.Save(app.Preferences.Appearance, true);

    // 2. WorkspaceTerminals.Snapshot must not duplicate the active folder path.
    using (var terms = new WorkspaceTerminals(alternate, desktop, [Path.GetRelativePath(alternate, subdir)]))
    {
        var snap = terms.Snapshot();
        Check(snap.Length == snap.Distinct(StringComparer.OrdinalIgnoreCase).Count() &&
            snap[0] == Path.GetRelativePath(alternate, subdir), "WorkspaceTerminals.Snapshot duplicated active directory");
    }

    // 3. WorkspaceFiles: invalid Base64 image does not throw; CodeEditor flexes with viewport instead of 320px.
    // Switch sessions first to also verify instance-guarded BindComposer/BindComposerTools survive unmount ordering.
    OpenLayoutSession("layout-a");
    OpenLayoutSession("layout-b");
    Tab("files");
    reopenedWorkspace.SelectFile(new("broken.png", false, 8));
    var brokenReq = restoredCommands.OfType<ReadFileCommand>().Last();
    reopenedWorkspace.Apply(new FileReadEvent
    {
        Sequence = 305, RequestId = brokenReq.RequestId, Path = brokenReq.Path,
        Base64Content = "!!!not-valid-base64!!!"
    });
    Frame();
    Check(errors.Count == 0 && HasText("图片解码失败"), "Invalid Base64 image crashed or hid decode error");
    reopenedWorkspace.SelectFile(new("image.png", false, 68));
    var imageReq = restoredCommands.OfType<ReadFileCommand>().Last();
    const string pngData = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=";
    reopenedWorkspace.Apply(new FileReadEvent { Sequence = 306, RequestId = imageReq.RequestId, Path = imageReq.Path,
        Base64Content = pngData, IsBinary = true });
    Frame();
    var pngCopy = picker.CreateFile("copy.png", Array.Empty<byte>());
    picker.EnqueueSaveFile(pngCopy);
    Press("dock-save-as");
    Check(pngCopy.ReadAllBytes().SequenceEqual(Convert.FromBase64String(pngData)), "Image bytes changed on export");
    reopenedWorkspace.SelectFile(new("demo.cs", false, 13));
    var demoReq = restoredCommands.OfType<ReadFileCommand>().Last();
    reopenedWorkspace.Apply(new FileReadEvent
    {
        Sequence = 307, RequestId = demoReq.RequestId, Path = demoReq.Path,
        TextContent = "namespace Example;\npublic class Demo\n{\n    public void Run()\n    {\n" +
            string.Concat(Enumerable.Repeat("        DoWork();\n", 100)) + "    }\n}"
    });
    Frame();
    var fileEditor = Find(e => e.HasClass("dock-file-editor"));
    FileEditor().RevealLineInCenter(70);
    var stickyWait = System.Diagnostics.Stopwatch.StartNew();
    int StickyRows() => Elements(fileEditor).Count(e => e.GetAttribute("data-slot") == "arc-sticky-scroll-row");
    while (StickyRows() < 2 && stickyWait.Elapsed < TimeSpan.FromSeconds(2)) { Thread.Sleep(10); Frame(); }
    Check(StickyRows() is >= 2 and <= 4, $"Missing sticky C# scopes on scroll: {StickyRows()}");
    var editorHeightAt900 = fileEditor.GetBoundingClientRect().Height;
    window.Resize(new Size(1320, 680), 1);
    Frame();
    var editorHeightAt680 = Find(e => e.HasClass("dock-file-editor")).GetBoundingClientRect().Height;
    window.Resize(options.Size, 1);
    Frame();
    Check(editorHeightAt900 > 320 && editorHeightAt680 > 0 && Math.Abs(editorHeightAt900 - editorHeightAt680) > 80,
        $"CodeEditor height did not flex with pane: {editorHeightAt900} -> {editorHeightAt680}");

    // 4. Escape dismisses an open ComposerTools menu before closing the right-dock file (after session switch).
    Press("composer-model");
    Check(Find(e => e.Id == "composer-model-query").IsAttached, "ComposerTools model menu did not open");
    Shortcut(PhysicalKey.Escape, KeyModifiers.None);
    Check(!Elements(host.Root.RootElement).Any(e => e.Id == "composer-model-query") && reopenedWorkspace.File != null,
        "First Escape closed dock file instead of dismissing ComposerTools menu");
    Shortcut(PhysicalKey.Escape, KeyModifiers.None);
    Check(reopenedWorkspace.File == null, "Second Escape did not close right-dock file");

    // 5. Sidebar session ExtensionMenu stays open across streaming refreshes (no AW1005, structural target equality).
    reopenedWorkspace.Apply(new SessionListedEvent
    {
        Sequence = 307,
        Sessions = [new("layout-b", "layout-b", alternate, now, 1, false)]
    });
    Press("workspace-toggle-sidebar");
    Frame();
    var layoutBRow = Find(e => e.HasClass("session-button") && e.TextContent?.Contains("layout-b") == true);
    Click(layoutBRow, PointerButtons.Right);
    var streamMenu = Find(e => e.Role == Role.Menu && e.GetAttribute("data-state") == "open");
    reopenedWorkspace.Apply(new ItemAddedEvent
    {
        Sequence = 308, SessionId = "layout-b", TurnId = "stream-audit",
        Item = new AssistantMessageItem { Id = "stream-audit-msg", At = now, Text = "streaming chunk", IsStreaming = true }
    });
    Frame();
    Check(streamMenu.IsAttached && streamMenu.GetAttribute("data-state") == "open" && errors.Count == 0,
        "Sidebar context menu dismissed or errored during streaming update");
    Shortcut(PhysicalKey.Escape, KeyModifiers.None);
    var menuCloseTimer = System.Diagnostics.Stopwatch.StartNew();
    while (streamMenu.IsAttached && menuCloseTimer.Elapsed < TimeSpan.FromSeconds(2)) { Thread.Sleep(10); Frame(); }
    Check(!streamMenu.IsAttached, "Context menu did not close after Escape");
    Press("workspace-toggle-sidebar");
    Frame();

    // 6. WorkspacePalette ignores navigation keys during IME composition.
    Shortcut(PhysicalKey.KeyK, primary);
    Check(PaletteVisible(), "Command palette did not open");
    var beforeIme = Find(e => e.HasClass("palette-current")).TextContent;
    Click(Find(e => e.Id == "palette-query"));
    window.HeadlessTextInput.Compose("shezhi");
    Frame();
    Shortcut(PhysicalKey.ArrowDown, KeyModifiers.None);
    Shortcut(PhysicalKey.PageDown, KeyModifiers.None);
    Check(Find(e => e.HasClass("palette-current")).TextContent == beforeIme,
        "WorkspacePalette moved selection while IME was composing");
    window.HeadlessTextInput.CancelComposition();
    Frame();
    Shortcut(PhysicalKey.Escape, KeyModifiers.None);
    Check(!PaletteVisible(), "Command palette did not close on Escape");

    // 7. Passive TurnRail Tooltip overlay must actually mount and must not block global shortcuts.
    reopenedWorkspace.Apply(new ItemAddedEvent
    {
        Sequence = 309, SessionId = "layout-b", TurnId = "stream-audit-2",
        Item = new UserMessageItem { Id = "stream-audit-u2", At = now, Text = "第二轮提问" }
    });
    Press("workspace-toggle-dock");
    Frame();
    var railMark = Find(e => e.GetAttribute("data-turn-id") != null);
    var railRect = railMark.GetBoundingClientRect();
    var savedClock = host.Root.Clock;
    var tipClock = new ManualUIClock();
    host.Root.Clock = tipClock;
    try
    {
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1,
            new Point(railRect.X + railRect.Width / 2, railRect.Y + railRect.Height / 2),
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, TimeSpan.Zero));
        railMark.Focus();
        Frame();
        tipClock.Advance(TimeSpan.FromMilliseconds(350));
        Frame();
        Check(host.Root.Overlay.Layers.Any(l => Elements(l).Any(n =>
            n.Role == Role.Tooltip || n.GetAttribute("data-slot")?.StartsWith("arc-tooltip", StringComparison.Ordinal) == true)),
            "TurnRail Tooltip overlay did not mount before testing shortcut passthrough");
        Shortcut(PhysicalKey.KeyK, primary);
        Check(PaletteVisible(), "Mounted TurnRail Tooltip overlay blocked global shortcut");
        Shortcut(PhysicalKey.Escape, KeyModifiers.None);
        Check(!PaletteVisible(), "Palette did not close after TurnRail Tooltip shortcut test");
    }
    finally
    {
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1,
            new Point(0, 0), PointerButtons.None, PointerButtons.None, KeyModifiers.None, TimeSpan.FromMilliseconds(400)));
        host.Root.Clock = savedClock;
        Frame();
    }
    Press("workspace-toggle-dock");
    Frame();

    // 8. Archived session toolbar disables rename/branch and exposes 取消归档.
    livePrefs.SaveArchive("layout-b", livePrefs.ArchiveFilter);
    Frame();
    Check(Find(e => e.HasClass("session-rename")).IsDisabled &&
        Find(e => e.HasClass("session-branch")).IsDisabled &&
        Elements(host.Root.RootElement).Any(e => e.HasClass("session-restore") && e.TextContent?.Contains("取消归档") == true),
        "Archived session toolbar did not disable rename/branch or offer restore");
    livePrefs.SaveArchive("layout-b", livePrefs.ArchiveFilter);
    Frame();

    // 9. ManagementPage dirty-form guard prompts before discarding unsaved edits on Esc and section switch.
    Shortcut(PhysicalKey.Comma, primary);
    var providerReq = restoredCommands.OfType<GetProviderConfigCommand>().Last();
    reopenedWorkspace.Apply(new ProviderConfigEvent
    {
        Sequence = 310, RequestId = providerReq.RequestId, Config = config
    });
    Frame();
    Fill("provider-url", "https://dirty.example.test/v1");
    Press("provider-save");
    var failedSaveReq = restoredCommands.OfType<UpdateProviderConfigCommand>().Last();
    reopenedWorkspace.Apply(new ProviderConfigEvent
    {
        Sequence = 311, RequestId = failedSaveReq.RequestId, Config = config, Error = "保存失败"
    });
    Frame();
    Shortcut(PhysicalKey.Escape, KeyModifiers.None);
    Check(Find(e => e.HasClass("admin-back")).IsAttached && HasText("未保存的修改"),
        "Dirty ManagementPage lost dirty guard after a failed save");
    CheckDialogLayout("Unsaved configuration");
    Press("admin-keep-editing");
    Check(!HasText("未保存的修改") && Find(e => e.Id == "provider-url").IsAttached,
        "Keep editing did not dismiss discard prompt");
    Press("admin-Appearance");
    Check(HasText("未保存的修改"), "Dirty ManagementPage switched sections without prompting");
    Press("admin-discard-changes");
    Check(HasText("减少动态效果"), "Confirming discard did not navigate to target section");

    // 10. Task-center dirty form must stay open (preserving draft) if engine disconnects and clears session.
    Press("admin-Decisions");
    var decReq = restoredCommands.OfType<ProjectMemoryCommand>().Last();
    reopenedWorkspace.Apply(new ProjectMemoriesEvent { Sequence = 312, RequestId = decReq.RequestId, Workspace = alternate, Items = [] });
    Frame();
    Press("decision-new");
    Fill("decision-title", "断线保留草稿");
    reopenedWorkspace.ConfigureConnection(false, "连接中断");
    reopenedWorkspace.Deselect();
    Frame();
    Check(Find(e => e.Id == "decision-title").IsAttached && HasText("未保存草稿已保留"),
        "Disconnect closed ManagementPage and discarded unsaved decision draft");
    reopenedWorkspace.ConfigureConnection(true, "已连接");
    OpenLayoutSession("layout-b");
    Frame();
    Press("admin-back");
    Check(HasText("未保存的修改"), "Dirty decision did not prompt before leaving ManagementPage");
    Press("admin-discard-changes");
    Check(!Elements(host.Root.RootElement).Any(e => e.HasClass("admin-back")), "ManagementPage did not return to workspace");

    // 11. Arc 0.3.4 zh-Hans localization is active with zero English leak in AgentTimelineLabels.
    Check(LocalizationManager.Default.CurrentCulture.Peek().Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase),
        $"ArcLocalization did not activate zh-Hans: {LocalizationManager.Default.CurrentCulture.Peek().Name}");
    var zhTimeline = AwA.Arc.Special.Ai.AgentTimelineLabels.FromLocalization(LocalizationManager.Default);
    Check(zhTimeline.Speedup(2.5).Contains("并行加速", StringComparison.Ordinal) &&
        !zhTimeline.HandoffFrom("A", "B").StartsWith("From ", StringComparison.Ordinal),
        $"AgentTimelineLabels leaked English strings: {zhTimeline.Speedup(2.5)} / {zhTimeline.HandoffFrom("A", "B")}");

    // 12. ManagementPage unsaved-changes guard renders in a Dialog and catches BuiltIns Choices & Voice edits.
    Shortcut(PhysicalKey.Comma, primary);
    Press("admin-BuiltIns");
    var builtInReq = restoredCommands.OfType<GetBuiltInPluginsConfigCommand>().Last();
    reopenedWorkspace.Apply(new BuiltInPluginsConfigEvent
    {
        Sequence = 313, RequestId = builtInReq.RequestId, Config = new(new(), new(), new(), new())
    });
    Frame();
    Press("search-tavily");
    Press("admin-Appearance");
    Check(host.Root.Overlay.Layers.Any(l => Elements(l).Any(n => n.Role == Role.Dialog && n.TextContent?.Contains("未保存的修改") == true)),
        "BuiltIns Choice edit did not open unsaved-changes Dialog");
    Press("admin-discard-changes");
    Check(HasText("减少动态效果"), "Discard Dialog did not navigate to Appearance");

    Press("admin-Voice");
    var voiceReq = restoredCommands.OfType<GetVoiceStatusCommand>().Last();
    reopenedWorkspace.Apply(new VoiceStatusEvent
    {
        Sequence = 314, RequestId = voiceReq.RequestId, Language = "auto", Provider = "apple-speech",
        ModelOrigin = "auto", MicPermission = "authorized", SpeechPermission = "authorized"
    });
    Frame();
    Press("voice-provider-cloud-whisper");
    Press("admin-Appearance");
    Check(host.Root.Overlay.Layers.Any(l => Elements(l).Any(n => n.Role == Role.Dialog && n.TextContent?.Contains("未保存的修改") == true)),
        "Voice provider edit did not open unsaved-changes Dialog");
    Press("admin-discard-changes");

    // 13. ComputerUse section shows loading hint (never blank) when _data is null.
    Press("admin-ComputerUse");
    Check(HasText("正在加载…"), "ComputerUse rendered blank while waiting for status");

    // 14. _cancellingInstall resets after failed DshBundleChangedEvent so next install can be cancelled.
    Press("admin-Market");
    var marketReq = restoredCommands.OfType<ListDshMarketIndexesCommand>().Last();
    reopenedWorkspace.Apply(new DshMarketIndexesListedEvent
    {
        Sequence = 315, RequestId = marketReq.RequestId, Indexes = []
    });
    Frame();
    Fill("bundle-spec", "demo-cancel-pkg");
    Press("inspect-bundle");
    var inspectReq = restoredCommands.OfType<InspectDshBundleCommand>().Last();
    reopenedWorkspace.Apply(new DshBundleInspectedEvent
    {
        Sequence = 316, RequestId = inspectReq.RequestId,
        Inspection = new("demo-cancel-pkg", "npm", "demo-cancel-pkg", "1.0.0", null, true, null, true, null, null, null)
    });
    Frame();
    Press("install-bundle");
    var installReq1 = restoredCommands.OfType<InstallDshBundleCommand>().Last();
    Press("admin-cancel-install");
    Check(Find(e => e.HasClass("admin-cancel-install")).IsDisabled, "Cancel install button did not disable while cancelling");
    reopenedWorkspace.Apply(insightUpdate with
    {
        Sequence = 317, RequestId = installReq1.RequestId, Stage = "install", Target = "demo-cancel-pkg",
        Error = "安装已取消", Bundles = [], Environment = environment
    });
    Frame();
    Press("install-bundle");
    var installReq2 = restoredCommands.OfType<InstallDshBundleCommand>().Last();
    Check(!Find(e => e.HasClass("admin-cancel-install")).IsDisabled && HasText("取消安装"),
        "_cancellingInstall remained stuck true after failed DshBundleChangedEvent");
    reopenedWorkspace.Apply(insightUpdate with
    {
        Sequence = 318, RequestId = installReq2.RequestId, Stage = "install", Target = "demo-cancel-pkg",
        Error = "已中止", Bundles = [], Environment = environment
    });
    Frame();

    // 15. DshSlotView shows retry Alert (no crash loop) on WebView init failure and rejects non-loopback HostUrl.
    Press("admin-Installed");
    var installedReq = restoredCommands.OfType<ListDshBundlesCommand>().Last();
    var validSlotEnv = new DshEnvironmentStatus(true, "v22", true, "9", true, "/profile", "running", ClientHostUrl: "http://127.0.0.1:45679");
    var configBundle = new DshBundleInfo("cfg-sample", "1.0", "配置样例", null, null, null, true, true, "running", null, 0, 0, 0, [],
        HasClientBundle: true, HasBundleConfig: true, ClientSlots: []);
    reopenedWorkspace.Apply(new DshBundlesListedEvent
    {
        Sequence = 319, RequestId = installedReq.RequestId, Environment = validSlotEnv, Bundles = [configBundle]
    });
    Frame();
    Press("client-config");
    Check(Find(e => e.HasClass("dsh-slot-retry")).IsAttached && HasText("插件视图已停止"),
        "DshSlotView did not show retry Alert on headless WebView InitializationFailed");
    Press("dsh-slot-retry");
    Check(Find(e => e.HasClass("dsh-slot-retry")).IsAttached && errors.Count == 0,
        "DshSlotView retry errored or failed to stabilize");
    Press("admin-refresh");
    var invalidHostReq = restoredCommands.OfType<ListDshBundlesCommand>().Last();
    var invalidSlotEnv = new DshEnvironmentStatus(true, "v22", true, "9", true, "/profile", "running", ClientHostUrl: "https://remote.example.com");
    reopenedWorkspace.Apply(new DshBundlesListedEvent
    {
        Sequence = 320, RequestId = invalidHostReq.RequestId, Environment = invalidSlotEnv, Bundles = [configBundle]
    });
    Frame();
    var slotView = Elements(host.Root.RootElement).SelectMany(Owners).OfType<DshSlotView>().First();
    Check(slotView.CurrentUrl == null && HasText("插件本地 Web 宿主尚未就绪"),
        "DshSlotView did not reject non-loopback HostUrl or clear CurrentUrl");
    Press("admin-back");

    // 16. DecisionCountdown must not flash red '0 秒后过期' on frame 1 when deadline is in the future.
    var futureExpires = reopenedWorkspace.DecisionClock.GetUtcNow().AddSeconds(90);
    reopenedWorkspace.Apply(new ApprovalRequestedEvent
    {
        Sequence = 321,
        Request = new("approval-frame1", "layout-b", "turn-countdown", "call-1", "shell", "echo hi", "{}", "once", futureExpires, false)
    });
    platform.RunFrame();
    Check(!HasText("0 秒后过期") && HasText("后过期"),
        "DecisionCountdown flashed 0 秒后过期 on first frame");
    Press("deny-once");
    var denyCmd = restoredCommands.OfType<RespondApprovalCommand>().Last();
    reopenedWorkspace.Delivered(denyCmd);
    Frame();

    // 17. WorkspaceDock.Browser clears cleanly on tab switch even after DockLayout rebuild.
    var dock = Elements(host.Root.RootElement).SelectMany(Owners).OfType<WorkspaceDock>().First();
    Tab("browser");
    Check(dock.Browser != null, "WorkspaceDock.Browser did not bind when browser tab opened");
    app.Extensions.Reload(livePrefs.PluginDirectory);
    Frame();
    Tab("plan");
    Check(dock.Browser == null, "WorkspaceDock.Browser leaked stale instance after tab switch");

    // 18. Auto Harness management section: overview, staged work orders, active agent-plugin.v1, and explicit activation gate.
    Shortcut(PhysicalKey.Comma, primary);
    Press("admin-Harness");
    var harnessReq = restoredCommands.OfType<GetHarnessOverviewCommand>().Last();
    reopenedWorkspace.Apply(new HarnessOverviewEvent
    {
        Sequence = 322,
        RequestId = harnessReq.RequestId,
        Enabled = true,
        State = "monitoring",
        IntakeRuns = 2,
        IntakeSessions = 4,
        WorkItems = 3,
        Clusters = 1,
        Dispatched = 1,
        DraftTasks = 2,
        ActivationGate = "host-approval-required",
        ExtensionContract = "agent-plugin.v1",
        WorkOrders =
        [
            new("cluster-demo-1", "application", "Application", "tool-failure", 2, 2, "StagedForReview",
                "/tmp/staged/cluster-demo-1.json", ["read_file missing file [redacted]"], ["检查文件 [redacted]"])
        ],
        Bundles =
        [
            new("desktop-ext", "candidate-hash-01", 2048, false, 1, null, null, "agent-plugin.v1",
                "pkg-hash-01", true, true, "camp-01"),
            new("uninit-ext", "review-hash-02", 1024, false, 0, null, null, "agent-plugin.v1",
                "pkg-hash-02", false, false, "camp-02", CanEvaluate: true, NeedsBaselineInit: true, EvaluationStatus: "IncompleteEvaluation")
        ],
        ActivePlugins =
        [
            new("layout-b", "desktop-ext", "active-hash-00", "demo-harness-plugin", "pkg-hash-01",
                ["plugin_extra_tool"], 1, true)
        ],
        Campaigns = [],
        Message = "已加载 Auto Harness 状态。",
    });
    Frame();
    Check(HasText("cluster-demo") && HasText("tool-failure") && HasText("demo-harness-plugin") && HasText("desktop-ext") && HasText("待补评测制品"),
        "Auto Harness console did not render work order, active agent-plugin.v1, review artifact, and candidate bundle");
    Fill("harness-reason", "审阅通过，允许激活候选能力包");
    Press("harness-init-bundle");
    var initCmd = restoredCommands.OfType<ReviewHarnessCommand>().Last();
    Check(initCmd is { Action: "init-bundle", TargetId: "uninit-ext" }
        && initCmd.Reason == "审阅通过，允许激活候选能力包",
        $"Auto Harness init-bundle command mismatch: {initCmd}");
    reopenedWorkspace.Apply(new HarnessOverviewEvent
    {
        Sequence = 323,
        RequestId = initCmd.RequestId,
        Enabled = true,
        State = "monitoring",
        ActivationGate = "host-approval-required",
        ExtensionContract = "agent-plugin.v1",
        Bundles =
        [
            new("desktop-ext", "candidate-hash-01", 2048, false, 1, null, null, "agent-plugin.v1",
                "pkg-hash-01", true, true, "camp-01"),
            new("uninit-ext", "review-hash-02", 1024, false, 1, null, null, "agent-plugin.v1",
                "pkg-hash-02", false, false, "camp-02", CanEvaluate: true, NeedsBaselineInit: false, EvaluationStatus: "IncompleteEvaluation")
        ],
    });
    Frame();
    Press("harness-evaluate");
    var evalCmd = restoredCommands.OfType<ReviewHarnessCommand>().Last();
    Check(evalCmd is { Action: "evaluate-candidate", TargetId: "uninit-ext", VersionHash: "review-hash-02" }
        && evalCmd.Reason == "审阅通过，允许激活候选能力包",
        $"Auto Harness evaluate-candidate command mismatch: {evalCmd}");
    reopenedWorkspace.Apply(new HarnessOverviewEvent
    {
        Sequence = 324,
        RequestId = evalCmd.RequestId,
        Enabled = true,
        State = "monitoring",
        ActivationGate = "host-approval-required",
        ExtensionContract = "agent-plugin.v1",
        Bundles =
        [
            new("desktop-ext", "candidate-hash-01", 2048, false, 1, null, null, "agent-plugin.v1",
                "pkg-hash-01", true, true, "camp-01")
        ],
    });
    Frame();
    Press("harness-approve");
    var approveCmd = restoredCommands.OfType<ReviewHarnessCommand>().Last();
    Check(approveCmd is { Action: "approve-activate", TargetId: "desktop-ext", VersionHash: "candidate-hash-01" }
        && approveCmd.Reason == "审阅通过，允许激活候选能力包",
        $"Auto Harness approve command mismatch: {approveCmd}");

    // 19. Phase 1 UI optimization checks: Skeleton/EmptyState, collapsible nav groups, Dialog confirm + Escape, Progress + IsLoading, expandable long text.
    Check(HasText("运行监控") && HasText("协作与自动化"), "Nav did not split 任务中心 into 运行监控 and 协作与自动化");
    var collabGroup = Elements(host.Root.RootElement).First(e => e.HasClass("dg-admin-nav-group") && e.TextContent?.Contains("协作与自动化") == true);
    Check(collabGroup.GetAttribute("aria-expanded") == "true", "Collapsible nav group did not start expanded");
    Click(collabGroup);
    Check(!Elements(host.Root.RootElement).Any(e => e.HasClass("admin-Automation")), "Collapsing 协作与自动化 did not hide its children");
    Click(Elements(host.Root.RootElement).First(e => e.HasClass("dg-admin-nav-group") && e.TextContent?.Contains("协作与自动化") == true));
    Check(Elements(host.Root.RootElement).Any(e => e.HasClass("admin-Automation")), "Expanding 协作与自动化 did not restore its children");

    Press("admin-Permissions");
    Check(Find(e => e.HasClass("dg-admin-skeleton")).IsAttached && Find(e => e.HasClass("dg-admin-progress")).IsAttached,
        "Loading management section did not render Skeleton and indeterminate Progress");
    var permReq = restoredCommands.OfType<ListPermissionPresetsCommand>().Last();
    reopenedWorkspace.Apply(new PermissionPresetListedEvent
    {
        Sequence = 325,
        RequestId = permReq.RequestId,
        State = new("default", "默认", [new("readonly", "只读", "只读模式", true)])
    });
    Frame();
    var beforeConfirmDialog = restoredCommands.Count;
    Press("admin-confirm");
    Check(host.Root.Overlay.Layers.Any(l => Elements(l).Any(n => n.Role == Role.Dialog && n.TextContent?.Contains("确认切换到只读") == true)),
        "Confirm did not open Arc Dialog");
    Shortcut(PhysicalKey.Escape, KeyModifiers.None);
    Check(restoredCommands.Count == beforeConfirmDialog && !host.Root.Overlay.Layers.Any(l => Elements(l).Any(n => n.Role == Role.Dialog)),
        "Escape did not cancel confirmation Dialog cleanly");
    Press("admin-confirm");
    Press("admin-confirm-ok");
    var switchCmd = restoredCommands.OfType<SwitchPermissionPresetCommand>().Last();
    Check(switchCmd.Key == "readonly", $"Confirmation Dialog did not submit expected command: {switchCmd}");
    reopenedWorkspace.Apply(new PermissionPresetListedEvent
    {
        Sequence = 326,
        RequestId = switchCmd.RequestId,
        State = new("readonly", "只读", [new("readonly", "只读", "只读模式", true)])
    });
    Frame();

    Press("admin-Jobs");
    var jobsReq = restoredCommands.OfType<ListJobsCommand>().Last();
    var longJob = new BackgroundJobInfo("job-long", "agent", "echo long", BackgroundJobState.Finished, DateTimeOffset.UtcNow, TotalBytes: 1200, NextCursor: 1200);
    reopenedWorkspace.Apply(new JobsListedEvent { Sequence = 327, RequestId = jobsReq.RequestId, SessionId = "layout-b", Jobs = [longJob] });
    Frame();
    Press("job-expand");
    var readLongReq = restoredCommands.OfType<ReadJobOutputCommand>().Last();
    var longOutput = string.Join("\n", Enumerable.Range(1, 20).Select(i => $"line-{i:00}: " + new string('x', 30)));
    reopenedWorkspace.Apply(new JobOutputEvent { Sequence = 328, RequestId = readLongReq.RequestId, SessionId = "layout-b", Job = longJob, OutputDelta = longOutput });
    Frame();
    Check(Find(e => e.HasClass("dg-expand-text")).IsAttached && HasText("展开全部"), "Long job output did not offer 展开全部 toggle");
    Press("dg-expand-text");
    Check(HasText("收起") && Find(e => e.HasClass("dg-expand-text")).GetAttribute("aria-expanded") == "true", "Expanding long job output did not toggle to 收起");
    Press("dg-expand-text");
    Check(HasText("展开全部"), "Collapsing long job output did not restore 展开全部");

    // 20. Phase 2 performance checks: ManagementSectionHost isolates content rebuilds from nav rail; ConversationMessage skips completed rows during streaming.
    var navBeforeExpand = ManagementPage.DiagnosticNavBuildCount;
    var contentBeforeExpand = ManagementPage.DiagnosticContentBuildCount;
    Press("dg-expand-text");
    Check(ManagementPage.DiagnosticContentBuildCount > contentBeforeExpand && ManagementPage.DiagnosticNavBuildCount == navBeforeExpand,
        $"In-section toggle unexpectedly rebuilt ManagementPage nav rail (nav delta={ManagementPage.DiagnosticNavBuildCount - navBeforeExpand}, content delta={ManagementPage.DiagnosticContentBuildCount - contentBeforeExpand})");

    Press("admin-back");

    var perfTime = DateTimeOffset.UtcNow;
    for (int i = 0; i < 20; i++)
    {
        reopenedWorkspace.Apply(new ItemAddedEvent
        {
            Sequence = 340 + i,
            SessionId = "layout-b",
            TurnId = $"perf-turn-{i}",
            Item = new AssistantMessageItem { Id = $"perf-msg-{i}", At = perfTime.AddSeconds(i), Text = $"历史完成消息 #{i}", IsStreaming = false }
        });
    }
    reopenedWorkspace.Apply(new TurnStartedEvent { Sequence = 370, SessionId = "layout-b", TurnId = "perf-stream-turn" });
    reopenedWorkspace.Apply(new ItemAddedEvent
    {
        Sequence = 371,
        SessionId = "layout-b",
        TurnId = "perf-stream-turn",
        Item = new AssistantMessageItem { Id = "perf-stream-msg", At = perfTime.AddSeconds(21), Text = "流式开始", IsStreaming = true }
    });
    Frame();
    var buildsBeforeStream = ConversationMessage.DiagnosticBuildCount;
    for (int d = 1; d <= 10; d++)
    {
        reopenedWorkspace.Apply(new ItemUpdatedEvent
        {
            Sequence = 371 + d,
            SessionId = "layout-b",
            Item = new AssistantMessageItem { Id = "perf-stream-msg", At = perfTime.AddSeconds(21), Text = $"流式开始 · delta {d}", IsStreaming = true }
        });
        Frame();
    }
    var streamBuildDelta = ConversationMessage.DiagnosticBuildCount - buildsBeforeStream;
    Check(streamBuildDelta == 10,
        $"Expected exactly 10 ConversationMessage rebuilds across 10 streaming deltas with 20 historical messages (0 historical rebuilds), got {streamBuildDelta}");
    reopenedWorkspace.Apply(new ItemUpdatedEvent
    {
        Sequence = 385,
        SessionId = "layout-b",
        Item = new AssistantMessageItem { Id = "perf-stream-msg", At = perfTime.AddSeconds(21), Text = "流式结束", IsStreaming = false }
    });
    reopenedWorkspace.Apply(new TurnCompletedEvent { Sequence = 386, SessionId = "layout-b", TurnId = "perf-stream-turn", Status = TurnStatus.Completed });
    Frame();

    // 21. Phase 3 UI checks: unified PageHeader, FormField + CopyButton, Alert/EmptyState, and ArcSpringDisclosure in Full & Reduced motion.
    Shortcut(PhysicalKey.Comma, primary);
    Press("admin-Harness");
    var p3HarnessReq = restoredCommands.OfType<GetHarnessOverviewCommand>().Last();
    reopenedWorkspace.Apply(new HarnessOverviewEvent
    {
        Sequence = 387,
        RequestId = p3HarnessReq.RequestId,
        Enabled = true,
        State = "monitoring",
        ActivationGate = "host-approval-required",
        ExtensionContract = "agent-plugin.v1",
        WorkOrders = [new("cluster-copy-1", "application", "Application", "tool-failure", 2, 2, "StagedForReview", "/tmp/w.json", ["err"], ["prompt"])],
        Bundles = [],
        ActivePlugins = [],
        Campaigns = [],
    });
    Frame();
    Check(Find(e => e.HasClass("dg-admin-header")).IsAttached
        && Find(e => e.HasClass("admin-refresh")).GetAttribute("aria-label") == "刷新当前页面",
        "Unified PageHeader or refresh aria-label missing");
    Check(Find(e => e.HasClass("dg-copy-btn")).IsAttached
        && Elements(host.Root.RootElement).SelectMany(Owners).OfType<FormField>().Any(f => f.Id == "harness-reason"),
        "Phase 3 CopyButton or FormField missing on Harness page");
    Press("admin-back");

    reopenedWorkspace.Apply(new ItemAddedEvent
    {
        Sequence = 388,
        SessionId = "layout-b",
        TurnId = "p3-reasoning-turn",
        Item = new ReasoningItem { Id = "p3-reason-1", At = perfTime.AddSeconds(30), Text = "弹簧展开推理校验文本" }
    });
    Frame();
    osReduced.Set(true);
    Frame();
    var p3Toggle = Elements(host.Root.RootElement).Last(e => e.HasClass("reasoning-toggle"));
    Click(p3Toggle);
    Frame();
    var p3HasMarkdown = Elements(host.Root.RootElement).SelectMany(Owners).OfType<Markdown>()
        .Any(m => m.Text == "弹簧展开推理校验文本" && m.IsDocumentReady);
    var p3Disclosures = Elements(host.Root.RootElement).SelectMany(Owners).OfType<ArcSpringDisclosure>().Distinct().ToArray();
    var p3ExpandedAttr = Elements(host.Root.RootElement).Last(e => e.HasClass("reasoning-toggle")).GetAttribute("aria-expanded");
    Check(p3HasMarkdown && p3ExpandedAttr == "true" && p3Disclosures.Any(d => d.IsOpen),
        $"ArcSpringDisclosure did not expand reasoning in reduced motion mode (hasMd={p3HasMarkdown}, expandedAttr={p3ExpandedAttr}, disclosures={p3Disclosures.Length}, anyOpen={p3Disclosures.Any(d => d.IsOpen)})");
    Click(Elements(host.Root.RootElement).Last(e => e.HasClass("reasoning-toggle")));
    Frame();
    Check(!Elements(host.Root.RootElement).SelectMany(Owners).OfType<Markdown>().Any(m => m.Text == "弹簧展开推理校验文本")
        && Elements(host.Root.RootElement).Last(e => e.HasClass("reasoning-toggle")).GetAttribute("aria-expanded") == "false",
        "ArcSpringDisclosure did not collapse reasoning cleanly");
    osReduced.Set(false);
    Frame();
}
CheckAuditRegressions();
Tab("terminal");
Press("dock-start-terminal");
Check(processes.Last().IsRunning, "Terminal missing before window close");
Check(errors.Count == 0, string.Join(Environment.NewLine, errors));
Check(aw1005Diagnostics.Count == 0, "Unexpected AW1005 render-time state mutations: " + string.Join("; ", aw1005Diagnostics));
window.Close();
var closedPreferences = new DesktopPreferences(sandbox.Settings);
Check(processes.All(p => !p.IsRunning) &&
    DockLayoutSerializer.Deserialize(closedPreferences.DockLayout("session:layout-a")!).ActivePaneId == "plan" &&
    DockLayoutSerializer.Deserialize(closedPreferences.DockLayout("session:layout-b")!).ActivePaneId == "terminal",
    "Window close lost session selections or did not release all PTYs");
Console.WriteLine("AwAUI HEADLESS: compact questions, feedback, sidebar disclosure, context and plan layout, compact Dock tools, terminal clear and title, patch copy, narrow task, fleet, trajectory and context actions, compact management navigation, palette paging, rename dialog, approval retry and scope, directory filtering, failure summary, transcript alignment, Lucide action labels, Markdown copy, composer bounds, home composer, first-send retry, workspace draft isolation, responsive drawer and rail, Dock split toggle, inline deliverables, responsive minimap, sticky scopes, monitor heartbeat, file Save As, copy, Markdown source, read-only, find and wrap, decision shortcuts, full turn timing, browser navigation, stop and recovery, provider model editor and retry policy, turn rail, live job tray, extension unload/hot reload, approval deadlines, question queue and draft recovery, toast dismiss/expiry, nested menu navigation, pinned views, market shortcuts and plugin creation, file positions, default app, browser presets and external navigation, trace lanes, range selection, timing and folding, context composition, preview navigation and live snapshots, fleet summary, cross-turn activities and member actions, session actions and feedback, trajectory timeline, event search and agent handoffs, provider config, work detail and focus restore, reading anchors, speech, Arc tool cards, settings routes, notification permissions and background delivery, subagent settings, terminal exit/restart, persistent Dock splits and directories, rich diff, editor, reveal, directory PTY, inactive session rename/branch/archive, workspace tree, rename, removal, manual order, plan review, message branching, search navigation, recent workspaces, pins, built-in menus, file mentions, discard confirmation, deliverables, token usage, agent presets, team mode, built-in commands, follow-up queue, cancel, interrupt, retry, window drag/drop, attachment drafts, window restore, resizable columns, Dock maximize, Arc probe, application menu, command palette, plugin directories, NuGet feeds, npm registries, computer use status/privacy/grant/revoke, voice config/prepare/cancel/transcribe, session delete/export/import, automation, compaction, task context, handoffs, decisions, jobs, subagents, conversation, shortcuts, search, rename, branch, archive, model, effort, permissions, skills, goals, feedback, translation, native Dock, settings, DSH slots, market details, context routes, native UI extensions and context menus passed");
return;

void SelectSession(string title) =>
    Click(Find(e => e.HasClass("session-button") && e.TextContent?.Contains(title, StringComparison.Ordinal) == true));

void Tab(string id) => Click(Find(e => e.Role == Role.Tab && e.GetAttribute("data-pane-id") == id));

static SessionOpenedEvent OpenReply(OpenSessionCommand command, string title, string path, long sequence) =>
    new() { Sequence = sequence, RequestId = command.RequestId, Snapshot = new(command.SessionId, title, path, sequence, [], false, "Test") };

// Use real resize events so the same controls must survive a narrow window and restoration.
void CheckActionBounds(double width, double height, params string[] actions)
{
    foreach (var css in actions)
    {
        var action = Find(e => e.HasClass(css));
        var bounds = action.GetBoundingClientRect();
        var scroll = action.GetScrollContainer()?.Element?.GetBoundingClientRect();
        Check(bounds.Width >= 20 && bounds.Height >= 20 && bounds.Left >= -1 && bounds.Right <= width + 1 &&
            bounds.Top >= -1 && bounds.Bottom <= height + 1 &&
            (scroll is not { } clip || bounds.Left >= clip.Left - 1 && bounds.Right <= clip.Right + 1 &&
                bounds.Top >= clip.Top - 1 && bounds.Bottom <= clip.Bottom + 1),
            $"{css} clipped at {width}×{height}: {bounds} in {scroll}");
    }
}

void CheckCompactDock(string id, string? content, params string[] actions)
{
    window.Resize(new Size(1024, 480), 1);
    Frame();
    Frame();
    var panel = Find(e => e.Id == id).GetBoundingClientRect();
    Check(panel.Width is > 280 and < 380, $"Expected narrow {id}, got {panel}");
    foreach (var css in actions)
    {
        var rect = Find(e => e.HasClass(css)).GetBoundingClientRect();
        Check(rect.Width >= 20 && rect.Height >= 20 && rect.Left >= panel.Left - 1 && rect.Right <= panel.Right + 1 &&
            rect.Top >= panel.Top - 1 && rect.Bottom <= Math.Min(panel.Bottom, 480) + 1,
            $"{css} clipped at {rect} in {panel}");
    }
    if (id == "dock-browser")
    {
        var address = Find(e => e.Id == "dock-browser-address").GetBoundingClientRect();
        var go = Find(e => e.HasClass("dock-browser-go")).GetBoundingClientRect();
        var reload = Find(e => e.HasClass("browser-reload")).GetBoundingClientRect();
        Check(address.Width >= 110 && address.Left >= reload.Right - 1 && address.Right <= go.Left + 1 &&
            Math.Abs(go.Top - address.Top) < 8 && Math.Abs(reload.Top - address.Top) < 8,
            $"Browser navigation wrapped or clipped: {reload}, {address}, {go}");
    }
    if (content != null)
    {
        var body = Elements(Find(e => e.Id == id)).First(e => e.HasClass(content)).GetBoundingClientRect();
        Check(body.Height >= 200 && body.Bottom <= 481 && body.Width >= panel.Width - 40,
            $"{id} did not reserve enough reading space at {body} in {panel}");
    }
    if (id != "dock-terminal")
    {
        Press("dock-split");
        Frame();
        var pane = Find(e => e.Id == id);
        var split = pane.GetBoundingClientRect();
        Check(split.Height < panel.Height && split.Height > 150, $"Missing split for {id}: {split}");
        if (content != null)
        {
            var viewport = Elements(pane).First(e => e.HasClass(content)).GetBoundingClientRect();
            Check(viewport.Height >= 72 && viewport.Top >= split.Top && viewport.Bottom <= split.Bottom + 1,
                $"Split toolbar displaced {id} content: {viewport} in {split}");
        }
        else
        {
            var presets = Elements(pane).Where(e => e.HasClass("browser-preset")).ToArray();
            var status = Find(e => e.HasClass("browser-statusbar")).GetBoundingClientRect();
            Check(presets.Length == 3 && presets.All(e => e.GetBoundingClientRect().Bottom <= status.Top),
                $"Split browser presets clipped by status bar at {status}");
        }
        Press("dock-split");
        Frame();
    }
    window.Resize(options.Size, 1);
    Frame();
    Frame();
}

void CheckResultVisible(string css, bool headerOnly = false)
{
    Frame();
    var viewport = Find(e => e.HasClass("dg-admin-scroll")).GetBoundingClientRect();
    var rect = Find(e => e.HasClass(css)).GetBoundingClientRect();
    Check(rect.Height >= 20 && rect.Top >= viewport.Top - 1 &&
        (headerOnly ? rect.Top + 96 : rect.Bottom) <= viewport.Bottom + 1 &&
        rect.Left >= viewport.Left - 1 && rect.Right <= viewport.Right + 1,
        $"{css} not visible after selection: {rect} in {viewport}");
}

void CheckNarrowActions(string surface, params string[] actions)
{
    window.Resize(new Size(640, 480), 1);
    Frame();
    foreach (var css in actions)
    {
        var element = Find(e => e.HasClass(css));
        var bounds = element.GetBoundingClientRect();
        var container = element.GetScrollContainer()?.Element?.GetBoundingClientRect();
        Check(bounds.Width > 0 && bounds.Height >= 24 && bounds.Left >= -1 && bounds.Right <= 641 &&
            (container is not { } viewport || (bounds.Left >= viewport.Left - 1 && bounds.Right <= viewport.Right + 1)),
            $"{surface} clipped {css} at 640px: {bounds} in {container}");
    }
    if (surface == "trajectory")
    {
        var plot = Find(e => e.HasClass("dg-trace-track")).GetBoundingClientRect();
        Check(plot.Top >= 0 && plot.Bottom <= 480, $"Narrow timeline lanes not visible on entry: {plot}");
    }
    window.Resize(options.Size, 1);
    Frame();
}

void Frame()
{
    platform.RunFrame();
    platform.RunFrame();
}

void Click(Element element, PointerButtons button = PointerButtons.Left)
{
    var rect = element.GetBoundingClientRect();
    if (element.GetScrollContainer() is { Element: { } owner } scroll &&
        (rect.Y < 0 || rect.Bottom > options.Size.Height || rect.Y < owner.GetBoundingClientRect().Y ||
            rect.Bottom > owner.GetBoundingClientRect().Bottom))
    {
        _ = scroll.ScrollTo(0, scroll.OffsetY + rect.Y - owner.GetBoundingClientRect().Y - scroll.ViewportSize.Height / 2, ScrollAnimation.Instant);
        Frame();
        rect = element.GetBoundingClientRect();
    }
    Check(rect.Y >= 0 && rect.Bottom <= options.Size.Height, $"Click target outside viewport: {rect} (viewport {host.Root.ViewportSize})");
    var center = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
    if (element is InputElement)
        Check(host.Root.Input.HitTester?.HitTest(center) == element,
            $"Input #{element.Id} not hittable at {center} in {element.GetScrollContainer()?.Element?.GetBoundingClientRect()}, attached={element.IsAttached}, offset={element.GetScrollContainer()?.OffsetY}");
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
bool HasLabel(string css, string label) => Elements(host.Root.RootElement)
    .Any(e => e.HasClass(css) && e.GetAttribute("aria-label") == label);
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

sealed class DecisionTestTime(ManualUIClock clock) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + clock.Now;
}

sealed class TestReducedMotionPreference : IReducedMotionPreference
{
    public bool PrefersReducedMotion { get; private set; }
    public event Action<bool>? PrefersReducedMotionChanged;
    public void Set(bool reduced)
    {
        if (PrefersReducedMotion == reduced) return;
        PrefersReducedMotion = reduced;
        PrefersReducedMotionChanged?.Invoke(reduced);
    }
}
