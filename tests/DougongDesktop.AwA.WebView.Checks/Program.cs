using DougongDesktop.Presentation;
using DougongDesktop.Ui.Core;
using AwA.Arc;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;
using AwAUI.WebView;
using DougongDesktop.AwAFrontend;

internal static class Program
{
    // WebView2 requires the desktop event loop to run in a single-threaded apartment.
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 2 || !Uri.TryCreate(args[0], UriKind.Absolute, out var origin) || !origin.IsLoopback ||
            !Uri.TryCreate(args[1], UriKind.Absolute, out var fixture) || !fixture.IsLoopback || fixture.Scheme != "http")
            return 2;
        using var settings = new ProbeProfile();
        var app = new ProbeApp(args[0], args[1], settings.Load());
        using var builder = AwAppBuilder.Create()
            .UsePlatformWebView()
            .UseGpuRenderer(PlatformWebView.PreferGpu(args))
            .ConfigureHost((host, _) => app.Start(host));
        using var extensions = app.Extensions;
        var exit = builder.RunApplication(app, []);
        if (!app.Passed) return 1;
        var restored = WorkspaceWindow.Options(settings.Load());
        if (restored.Size != ProbeProfile.Resized)
        {
            Console.Error.WriteLine($"Native window size did not persist: {restored.Size}");
            return 1;
        }
        Console.WriteLine($"PASS native window resize and restore settings {restored.Size}");
        return exit;
    }
}

sealed class ProbeProfile : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("dougong-layout-");
    public static readonly Size Resized = new(800, 560);
    public ProbeProfile() => Load().SaveWindow(760, 540, 40, 40, false);
    public DesktopPreferences Load() => new(Path.Combine(_root.FullName, "ui.json"));
    public void Dispose() => _root.Delete(true);
}

sealed class ProbeApp(string hostUrl, string fixture, DesktopPreferences settings) : Application
{
    private readonly ProbePanel _panel = new() { HostUrl = hostUrl };
    public ArcExtensionHost Extensions => _panel.Extensions;
    public bool Passed { get; private set; }

    public override void Initialize()
    {
        var loaded = Extensions.LoadOne(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SampleAwAPlugin.dll"));
#if DOUGONG_NATIVEAOT
        if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ||
            loaded.Status != ExtensionLoadStatus.Skipped || loaded.Reason?.Contains("NativeAOT") != true)
            throw new InvalidOperationException("Expected a NativeAOT DLL compatibility notice: " + loaded);
        Console.WriteLine("PASS NativeAOT rejected dynamic UI DLL; testing linked sample");
        loaded = Extensions.RegisterCompiled(new SampleAwAPlugin.SampleExtension());
        Extensions.Reload(null);
#endif
        if (Extensions.Loaded.Count != 1) throw new InvalidOperationException(loaded.ToString());
        ArcControls.Register();
        ArcTheme.Register();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var options = WorkspaceWindow.Options(settings);
        options.Title = "Dougong DSH WebView check";
        var window = new Window(options) { Content = _panel };
        window.Opened += opened => WorkspaceWindow.Track(opened.Host!, settings);
        ((DesktopApplicationLifetime)Lifetime!).MainWindow = window;
    }

    public void Start(UIHost host)
    {
        ArcTheme.Attach(host.Root);
        ArcTheme.SetDark(host.Root, false);
        var dispatcher = host.Dispatcher!;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var step = 0;
        var menuStep = 0;
        var browserStep = 0;
        string[] expected = [
            "conversation.view|alpha|tab||light",
            "conversation.view|alpha|tab||dark",
            "conversation.view|乙 & 2|tab||dark",
            "sidebar.right.pane.tab|乙 & 2|sidebar||dark",
            "plugins.bundle.config||tab|page|dark",
            "main|alpha|tab||dark",
            "main|fallback|tab||dark"
        ];
        void Poll() => Task.Delay(100).ContinueWith(_ => dispatcher.Post(Check));
        async void Check()
        {
            host.Window.RequestFrame();
            var controller = FindWebView(host.Root.RootElement);
            var detail = controller is null ? "no WebView" : "WebView still mounted";
            try
            {
                if (step == expected.Length && controller is null)
                {
                    var elements = Descendants(host.Root.RootElement).ToArray();
                    detail = $"native extension menu phase {menuStep}";
                    if (menuStep == 0 && elements.FirstOrDefault(e => e.Id == "file-target") is { } target
                        && elements.Any(e => e.TextContent == "目标查看器"))
                    {
                        Click(host, target, PointerButtons.Right);
                        menuStep++;
                    }
                    else if (menuStep == 1 && elements.FirstOrDefault(e => e.Role == Role.MenuItem &&
                        e.TextContent?.Contains("在查看器中标记") == true) is { } item)
                    {
                        Click(host, item, PointerButtons.Left);
                        menuStep++;
                    }
                    else if (menuStep == 2 && elements.Any(e => e.TextContent?.Contains("已选择 file-tree.item · guide.md") == true))
                    {
                        Console.WriteLine("PASS native extension panel and context menu dispatch");
                        Extensions.Unload(Extensions.Loaded.Single());
                        menuStep++;
                    }
                    else if (menuStep == 3 && elements.Any(e => e.TextContent == "已卸载")
                        && !elements.Any(e => e.Role == Role.MenuItem || e.Id == "file-target"))
                    {
                        _panel.Step.Value = ++step;
                        timer.Restart();
                    }
                }
                if (step > expected.Length && _panel.Browser is { } browser)
                {
                    var nodes = Descendants(host.Root.RootElement).ToArray();
                    bool Has(string label) => nodes.Any(e => e.TextContent == label);
                    void Press(string name) => Click(host, nodes.First(e => e.HasClass(name)), PointerButtons.Left);
                    detail = $"browser {browserStep} {controller?.Source} {controller?.Title} {controller?.State}";
                    switch (browserStep)
                    {
                        case 0: browser.Open(fixture + "/slow"); break;
                        case 1 when controller?.IsLoading == true && Has("加载中…") && timer.ElapsedMilliseconds > 600:
                            Press("browser-reload"); break;
                        case 2 when Has("已停止加载") && timer.ElapsedMilliseconds > 350:
                            browser.Open(fixture + "/redirect"); break;
                        case 3 when Has("Dock Ready") && controller?.Source?.AbsolutePath == "/ready":
                            browser.Open(fixture + "/next"); break;
                        case 4 when Has("Dock Next") && controller?.CanGoBack == true:
                            Press("browser-back"); break;
                        case 5 when Has("Dock Ready") && controller?.CanGoForward == true:
                            Press("browser-forward"); break;
                        case 6 when Has("Dock Next") && controller?.Source?.AbsolutePath == "/next":
                            // A title can arrive while the native view is still hidden at 1 × 1.
                            var body = await controller.EvaluateScriptAsync("""
                                (() => {
                                  const el = document.querySelector('main')
                                  const rect = el?.getBoundingClientRect()
                                  return document.visibilityState === 'visible' && innerWidth > 1 && innerHeight > 1
                                    && el?.innerText === '正文渲染测试 ABC 123' && rect.width > 0 && rect.height > 0
                                    && rect.top >= 0 && rect.bottom <= innerHeight && rect.right <= innerWidth
                                })()
                                """).WaitAsync(TimeSpan.FromSeconds(3));
                            if (!body.Succeeded || body.JsonResult != "true")
                                throw new InvalidOperationException($" Body not visible: {body.ErrorMessage ?? body.JsonResult}");
                            if (OperatingSystem.IsMacOS())
                            {
                                // The native callbacks outlive the initiating stack frame. Exercise concurrent
                                // requests without prompting for permission or posting any notifications.
                                var service = new MacNotifications();
                                var permissions = await Task.WhenAll(Enumerable.Range(0, 12)
                                    .Select(_ => service.GetPermissionAsync())).WaitAsync(TimeSpan.FromSeconds(12));
                                if (permissions.Contains(NotificationPermission.Unsupported))
                                    throw new InvalidOperationException("Native notification query failed");
                                Console.WriteLine("PASS concurrent macOS notification permission queries");
                            }
                            dispatcher.Post(() =>
                            {
                                Console.WriteLine("PASS native Dock browser stop, redirect, title, back, forward and visible body");
                                Passed = true;
                                Console.WriteLine("AwAUI WEBVIEW: DSH rendering, theme, session, slots and unmount passed");
                                ((DesktopApplicationLifetime)Lifetime!).Shutdown(0);
                            });
                            return;
                        default:
                            if (timer.Elapsed.TotalSeconds >= 8) throw new TimeoutException();
                            Poll();
                            return;
                    }
                    browserStep++;
                    timer.Restart();
                }
                if (controller != null && step < expected.Length)
                {
                    detail = $"{controller.Source} {controller.State} {controller.FailureMessage}";
                    if (controller.State != WebViewState.Ready)
                    {
                        var initTimeout = step == 0 ? 25 : 8;
                        if (timer.Elapsed.TotalSeconds < initTimeout) { Poll(); return; }
                        throw new TimeoutException("WebView did not become Ready");
                    }
                    var result = await controller.EvaluateScriptAsync("""
                        (() => {
                          const el = document.getElementById('probe')
                          if (!el) return document.body?.innerText || 'loading'
                          const box = el.getBoundingClientRect()
                          if (!box.width || !box.height) return 'no layout'
                          if (el.textContent.startsWith('conversation.view|')) {
                            if (document.body.dataset.dsDarkTheme && !window.probed) return 'unexpected reload'
                            window.probed = true
                          }
                          // Simulate an older bundle without live updates.
                          if (el.textContent === 'main|alpha|tab|') delete window.__DSH_HOST_UPDATE__
                          delete document.body.dataset.clicked
                          el.click()
                          if (document.body.dataset.clicked !== 'yes') return 'click failed'
                          return el.textContent + '|' + (document.body.dataset.dsDarkTheme ? 'dark' : 'light')
                        })()
                        """).WaitAsync(TimeSpan.FromSeconds(3));
                    detail += " " + (result.JsonResult ?? result.ErrorMessage);
                    using var value = System.Text.Json.JsonDocument.Parse(result.Succeeded ? result.JsonResult ?? "null" : "null");
                    if (result.Succeeded && value.RootElement.GetString() == expected[step])
                    {
                        Console.WriteLine("PASS " + expected[step]);
                        dispatcher.Post(() =>
                        {
                            timer.Restart();
                            step++;
                            if (step == 1)
                            {
                                host.Window.SetClientSize(ProbeProfile.Resized);
                                ArcTheme.SetDark(host.Root, true);
                            }
                            _panel.Step.Value = step;
                            Poll();
                        });
                        return;
                    }
                }
            }
            catch (Exception ex) { detail += ex.Message; }
            var stepTimeout = step == 0 ? 25 : 8;
            if (timer.Elapsed.TotalSeconds < stepTimeout) { Poll(); return; }
            Console.Error.WriteLine($"WebView step {step} failed: {detail}");
            dispatcher.Post(() => ((DesktopApplicationLifetime)Lifetime!).Shutdown(1));
        }
        Poll();
    }

    private static IEnumerable<Element> Descendants(Element root)
    {
        yield return root;
        foreach (var child in root.Children)
            foreach (var element in Descendants(child)) yield return element;
    }

    private static void Click(UIHost host, Element element, PointerButtons button)
    {
        var rect = element.GetBoundingClientRect();
        if (rect.Width <= 0 || rect.Height <= 0) throw new InvalidOperationException("No layout");
        var center = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        foreach (var type in new[] { RawPointerEventType.Down, RawPointerEventType.Up })
            host.Root.Input.DispatchPointer(new RawPointerEvent(type, PointerType.Mouse, 1, center,
                button, type == RawPointerEventType.Up ? PointerButtons.None : button,
                KeyModifiers.None, TimeSpan.FromMilliseconds(Environment.TickCount64)));
    }

    private static WebViewController? FindWebView(Element element)
    {
        for (var owner = element.Owner; owner != null; owner = owner.ParentComponent)
            if (owner is WebView view) return view.Controller;
        foreach (var child in element.Children)
            if (FindWebView(child) is { } controller) return controller;
        return null;
    }
}

sealed partial class ProbePanel : Component
{
    public required string HostUrl { get; init; }
    public ArcExtensionHost Extensions { get; } = new();
    public WorkspaceBrowser? Browser { get; private set; }
    public State<int> Step { get; } = new(0);
    protected override Node Build()
    {
        var step = Step.Value;
        if (step == 8) return new WorkspaceBrowser { Desktop = new(), Mounted = (b, mounted) => Browser = mounted ? b : ReferenceEquals(Browser, b) ? null : Browser };
        if (step == 7)
        {
            _ = Extensions.Revision;
            if (!Extensions.DockPanels.Any()) return new Text("已卸载");
            return new Div { Children = [
                new ExtensionView { Panel = Extensions.DockPanels.Single(), Workspace = "fixture" },
                new ExtensionMenu
                {
                    Extensions = Extensions,
                    Target = new(ContextMenuSurfaces.FileTreeItem, "guide.md", "guide.md"),
                    Children = [new Div { Id = "file-target", Style = "height:40px;width:200px;", Children = [new Text("guide.md")] }]
                }
            ] };
        }
        return new DshSlotView
        {
            HostUrl = HostUrl, Bundle = "webview-check", SlotId = "sample",
            Slot = step switch { 3 => "sidebar.right.pane.tab", 4 => "plugins.bundle.config", 5 or 6 => "main", _ => "conversation.view" },
            SessionId = step switch { 2 or 3 => "乙 & 2", 4 => null, 6 => "fallback", _ => "alpha" }
        };
    }
}
