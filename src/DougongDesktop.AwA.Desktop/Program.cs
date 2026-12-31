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
        var app = new AwAApplication { NotificationOverride = OperatingSystem.IsMacOS() ? new MacNotifications() : null, Preferences = preferences, TaskContext = contextModel, Workspace = workspace, Reconnect = connection is null ? null : connection.Retry };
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
                if (host.Dispatcher is { } dispatcher) connection?.Attach(dispatcher);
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
