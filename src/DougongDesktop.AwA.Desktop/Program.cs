using AwAUI.Desktop;
using AwAUI.DevTools;
using AwAUI.Platform;
using DougongDesktop.Presentation;
using DougongDesktop.AwAFrontend;

internal static class Program
{
    // WebView2 requires the desktop event loop to run in a single-threaded apartment.
    [STAThread]
    public static int Main(string[] args) => RunAsync(args).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(string[] args)
    {
        var contextIndex = Array.IndexOf(args, "--task-context");
        if (contextIndex >= 0 && (contextIndex + 2 >= args.Length ||
            string.IsNullOrWhiteSpace(args[contextIndex + 1]) || !Directory.Exists(args[contextIndex + 2])))
        {
            Console.Error.WriteLine("用法：--task-context <会话 ID> <工作区目录>");
            return 2;
        }

        // AppKit notifications require a real application bundle on macOS.
        if (OperatingSystem.IsMacOS() &&
            !(Environment.ProcessPath?.Contains(".app/Contents/MacOS/", StringComparison.Ordinal) ?? false))
        {
            Console.Error.WriteLine("macOS 请用 bash scripts/run-awaui-macos.sh 启动 AwAUI 应用包。");
            return 2;
        }

        var contextModel = contextIndex >= 0 ? new DougongDesktop.Presentation.TaskContextViewModel() : null;
        contextModel?.SetConnectionStatus("正在连接引擎并打开会话…");
        using var session = contextModel is null ? null : new TaskContextSession(contextModel, args[contextIndex + 1],
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[contextIndex + 2])));
        // Finder and desktop shortcuts can start us in / or a read-only install directory.
        if (contextModel is null && !args.Contains("--probe") &&
            Directory.Exists(Path.Combine(AppContext.BaseDirectory, "engine")) &&
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOUGONG_WORKSPACE")))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
                Environment.CurrentDirectory = Directory.CreateDirectory(Path.Combine(home, "Dougong")).FullName;
        }
        var workspace = contextModel is null && !args.Contains("--probe")
            ? new ConversationWorkspace(Path.GetFullPath(Environment.GetEnvironmentVariable("DOUGONG_WORKSPACE")
                is { Length: > 0 } path ? path : Environment.CurrentDirectory))
            : null;
        await using var connection = workspace is null ? null : new WorkspaceConnection(workspace);
        var preferences = new DesktopPreferences(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dougong-desktop", "ui.json"),
            Environment.GetEnvironmentVariable("DOUGONG_UI_PLUGINS"),
            Environment.GetEnvironmentVariable("DOUGONG_PLUGIN_FEED"));
        var app = new AwAApplication { Preferences = preferences, TaskContext = contextModel, Workspace = workspace, Reconnect = connection is null ? null : connection.Retry };
        var openDevTools = args.Contains("--devtools");
        var primaryConfigured = false;
        using var builder = AwAppBuilder.Create()
            .UseAppId("com.dougong.desktop.awaui")
            .UsePlatformWebView()
            .UseGpuRenderer(PlatformWebView.PreferGpu(args))
            .ConfigureHost((host, context) =>
            {
                app.ConfigureHost(
                    host,
                    context.Platform.GetService<IAppearancePreference>(),
                    context.Platform.GetService<IReducedMotionPreference>());
                if (primaryConfigured) return;
                primaryConfigured = true;
                if (OperatingSystem.IsMacOS() && context.Platform.GetService<NativeMenuBar>() is { } menuBar)
                    app.AttachMenuBar(menuBar);
                session?.Attach(host);
                if (workspace != null)
                {
var now = DateTimeOffset.Now.AddSeconds(-8);
var agents = new SubagentInfo[]{new("worker-a","文档校验",SubagentRunState.Completed,now.AddSeconds(-7),"turn-a",3),new("worker-b","构建检查",SubagentRunState.Running,now.AddSeconds(1),"turn-live",2)};
var bundle = new DshBundleInfo("dsh-context","1.0","上下文洞察",null,null,null,true,true,"active",null,1,2,0,[],HasClientBundle:false,ProjectionCount:3,RouteCount:15,ClientSlots:[new("conversation.view","context","上下文标签")]);
var usage = new UsageReportedEvent { Sequence=29, SessionId="sample", TurnCount=2, StepCount=7, EstimatedContextTokens=12800, ContextWindowTokens=32000, SystemPromptTokens=2200, ToolDefinitionTokens=840, CumulativeInputTokens=9300, CumulativeOutputTokens=2100, CumulativeCacheReadTokens=4100 };
var json = """{"value":{"sample":{"contextTimeline":{"counts":{"turns":2,"steps":7},"current":{"total":12800}}}}}""";
HandoffEntryInfo Entry(string path) => new("handoff-1", 1, path, "draft",
    new("sample", "完善项目使用说明", ["文档构建通过"], "完成目录核对", [], [], [], "更新 README.md 的安装步骤", [], [], ["README.md"]), "abcd", "main", now, [], now);
                    var turns = new TurnSnapshot[]{
                    new("turn-a",now.AddSeconds(-8), TurnStatus.Completed,[
                        new UserMessageItem {Id="qa",At=now.AddSeconds(-8),Text="核对项目文档"},
                        new AssistantMessageItem {Id="aa",At=now.AddSeconds(-2),Text="已核对项目结构，准备更新说明。"}
                    ]),new("turn-live",now, TurnStatus.Running,[
                        new UserMessageItem { Id="u", At=now, Text="检查项目文档并更新 README.md" },
                        new DougongDesktop.Ipc.ToolCallItem {Id="read",InvocationId="read",At=now.AddSeconds(1),ToolName="read_file",ArgumentsJson="{\"path\":\"README.md\"}",ResultText="项目说明",ExecutionElapsed=TimeSpan.FromMilliseconds(152),Status=DougongDesktop.Ipc.ToolCallStatus.Succeeded},
                        new DougongDesktop.Ipc.ToolCallItem {Id="lost",InvocationId="lost",At=now.AddSeconds(2),ToolName="read_file",ArgumentsJson="{\"path\":\"docs/plan.md\"}",Diagnostic="文件不存在",Status=DougongDesktop.Ipc.ToolCallStatus.Failed},
                        new DougongDesktop.Ipc.ToolCallItem {Id="write",InvocationId="inv-live",At=now.AddSeconds(3),ToolName="write_file",ArgumentsJson="{\"path\":\"README.md\"}",Status=DougongDesktop.Ipc.ToolCallStatus.AwaitingApproval}])};
                    var sent = new List<ClientCommand>();
                    workspace.Requested += sent.Add;
                    workspace.Requested += cmd => host.Dispatcher!.Post(() => {
                        if(cmd is TaskHandoffCommand h) workspace.Apply(new TaskHandoffsEvent {Sequence=25,RequestId=h.RequestId,Workspace=workspace.Workspace,Items=[Entry(workspace.Workspace)]});
                        if(cmd is ListSubagentsCommand a) workspace.Apply(new SubagentsListedEvent {Sequence=26,RequestId=a.RequestId,SessionId="sample", Agents=agents});
                        if(cmd is InvokeDshRouteCommand r) workspace.Apply(new DshRouteResponseEvent {Sequence=31,RequestId=r.RequestId,RoutePath="/api/dsh-context/snapshot", Ok=true,Status=200,BodyJson=json});
                        if(cmd is GetProviderConfigCommand g)
                            workspace.Apply(new ProviderConfigEvent { Sequence = 23, RequestId = g.RequestId, Config = new ProviderConfigSnapshot("https://example.test", "test-model", "openai", true, true,
                                "local", 8, null, null, 128000, 8192, 1, 4, "test", [new("test", "https://example.test", "openai", "test-model", true, "local", null, "测试服务")]) });
                        if(cmd is ListDshBundlesCommand l)
                            workspace.Apply(new DshBundlesListedEvent { Sequence = 27, RequestId = l.RequestId, Environment = new DshEnvironmentStatus(true, "v22", true, "9", true, "/profile", "running"), Bundles = Environment.GetEnvironmentVariable("SCENE") == "Context" ? [bundle] : Environment.GetEnvironmentVariable("SAMPLE") == "1" ? [new DshBundleInfo("sample", "1.0", "工作区文档", null, null, null, true, true, "running", null, 1, 2, 0, [], HasClientBundle: true, HasBundleConfig: true)] : [] });
                    });
                    _ = Task.Delay(800).ContinueWith(_ => host.Dispatcher!.Post(() => {
                        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                        var page = typeof(AwAApplication).GetField("_workspacePage", flags)!.GetValue(app)!;
                        var scene = Environment.GetEnvironmentVariable("SCENE")!;
                        if(scene is "StartRename" or "OpenPalette"){page.GetType().GetMethod(scene,flags)!.Invoke(page,null);return;}

var original="namespace Workshop;\n\npublic static class Project\n{\n    public static int Limit => 10;\n\n    public static string Name => \"Demo\";\n}\n";
var updated=original.Replace("10","32").Replace("Demo","Dougong");
var demoDiff=new WorkspaceFileDiff("src/Project.cs",WorkspaceFileChangeKind.Modified,original.Length,updated.Length,LinesAdded:2,LinesRemoved:2,UnifiedDiff:"@@ -5,3 +5,3 @@\n-    public static int Limit => 10;\n+    public static int Limit => 32;\n \n-    public static string Name => \"Demo\";\n+    public static string Name => \"Dougong\";",BeforeText:original,AfterText:updated);

                        page.GetType().GetMethod("SelectDock",flags)!.Invoke(page,[scene]);
                        if(scene=="browser" && Environment.GetEnvironmentVariable("LOCAL_PREVIEW") is string address)
                        {
                            void Preview(int n) {
                                var activeDock=(WorkspaceDock?)page.GetType().GetField("_dock",flags)?.GetValue(page);
                                if(activeDock?.Browser is not { } browser) {
                                    if(n>0) Task.Delay(250).ContinueWith(t=>host.Dispatcher!.Post(()=>Preview(n-1)));
                                    return;
                                }
                                browser.Open(address);
                                Task.Delay(7500).ContinueWith(t=>host.Dispatcher!.Post(async ()=>{
                                    if(typeof(WorkspaceBrowser).GetProperty("Controller",flags)?.GetValue(browser) is AwAUI.WebView.WebViewController ctl) {
                                        var res=await ctl.EvaluateScriptAsync("({title:document.title,body:document.body.innerText,width:innerWidth,height:innerHeight,visibility:document.visibilityState})");
                                        File.WriteAllText(Environment.GetEnvironmentVariable("METRICS")!,res.JsonResult);
                                        if (OperatingSystem.IsWindows()) {
                                            using var pic=await ctl.CaptureSnapshotAsync();
                                            if(pic!=null) File.WriteAllBytes(Environment.GetEnvironmentVariable("METRICS")!+$".{pic.Width}.{pic.Height}.rgba",pic.ToRgbaUnpremultiplied());
                                        }
                                    }
                                }));
                            }
                            Preview(24);
                        }
                        if(scene=="terminal"){
                            var dock=page.GetType().GetField("_dock",flags)!.GetValue(page)!;
                            var terminals=(WorkspaceTerminals)dock.GetType().GetMethod("Terminals",flags)!.Invoke(dock,null)!;
                            terminals.Current.Start(host.Dispatcher!);
                            terminals.Current.Write(System.Text.Encoding.UTF8.GetBytes("pwd\r"));
                        }
                        if(scene=="changes"){
                            workspace.Apply(new WorkspaceChangedEvent{Sequence=40,SessionId="sample",Diff="更新项目默认值",HasChanges=true,Files=[demoDiff]});
                            workspace.OpenDiff(demoDiff);
                        }
                        else if(scene=="files"){
                            workspace.SelectFile(new(demoDiff.Path,false,updated.Length));
                            var read=sent.OfType<ReadFileCommand>().Last();
                            workspace.Apply(new FileReadEvent{Sequence=38, RequestId=read.RequestId, Path=read.Path,TextContent=updated});
                        }
                        else if(scene=="Context") page.GetType().GetMethod("InspectMessage",flags)!.Invoke(page,["u"]);

                    }));
                    workspace.ConfigureConnection(true, "引擎已连接");
                    workspace.Open("sample");
                    workspace.Apply(new SessionOpenedEvent {Sequence=1, RequestId=sent.OfType<OpenSessionCommand>().Last().RequestId, Snapshot=new("sample","更新项目文档",workspace.Workspace,1,turns,true,"Test")});
                    workspace.Apply(usage);
                    if(Environment.GetEnvironmentVariable("SCENE")=="Context")
                        workspace.Apply(new DshBundleChangedEvent {Sequence=30,Stage="toggle",Target="dsh-context",Application="applied",Changed=true,Environment=new DshEnvironmentStatus(true,"v22",true,"9",true,"/profile","running"),Bundles=[bundle]});
                    if (Environment.GetEnvironmentVariable("NO_APPROVAL") != "yes")
                        workspace.Apply(new ApprovalRequestedEvent {Sequence=2,Request=new("req-live","sample","turn-live","inv-live","write_file","写入文件 README.md","{\"path\":\"README.md\"}","Write",now.AddMinutes(5),true)});
                    workspace.Apply(new PermissionPresetListedEvent {Sequence=2, State=new("default","工作区内修改", [])});
                    workspace.Apply(new DirectoryListedEvent {Sequence=3,RequestId=sent.OfType<ListDirectoryCommand>().Last().RequestId, Path="",Entries=[new("docs",true,0),new("src",true,0),new("tests",true,0),new("Directory.Packages.props",false,2048),new("README.md",false,1024),new("workspace.json",false,91)]});
                }
#if DEBUG
                var attachDevTools = true;
#else
                var attachDevTools = openDevTools;
#endif
                if (attachDevTools)
                {
                    var tools = DevToolsPanel.Attach(host, context.Platform, context.Renderer, context.TextEngine);
                    if (openDevTools) tools.Open();
                }
            });

        return builder.RunApplication(app, args);
    }
}
