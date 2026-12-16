using AwA.Arc;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;
using AwAUI.WebView;
using DougongDesktop.AwAFrontend;

if (args.Length != 1 || !Uri.TryCreate(args[0], UriKind.Absolute, out var origin) || !origin.IsLoopback)
    return 2;
var app = new ProbeApp(args[0]);
using var builder = AwAppBuilder.Create()
    .UsePlatformDetect()
    .UsePlatformWebView()
    .UseGpuRenderer(true)
    .UseDefaultTextEngine()
    .ConfigureHost((host, _) => app.Start(host));
var exit = builder.RunApplication(app, []);
return app.Passed ? exit : 1;

sealed class ProbeApp(string hostUrl) : Application
{
    private readonly ProbePanel _panel = new() { HostUrl = hostUrl };
    public bool Passed { get; private set; }

    public override void Initialize()
    {
        ArcControls.Register();
        ArcTheme.Register();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        ((DesktopApplicationLifetime)Lifetime!).MainWindow = new Window(new WindowOptions
        {
            Title = "Dougong DSH WebView check", Size = new Size(760, 540)
        }) { Content = _panel };
    }

    public void Start(UIHost host)
    {
        ArcTheme.Attach(host.Root);
        ArcTheme.SetDark(host.Root, false);
        var dispatcher = host.Dispatcher!;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var step = 0;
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
                    Passed = true;
                    Console.WriteLine("AwAUI WEBVIEW: DSH rendering, theme, session, slots and unmount passed");
                    ((DesktopApplicationLifetime)Lifetime!).Shutdown(0);
                    return;
                }
                if (controller != null && step < expected.Length)
                {
                    detail = $"{controller.Source} {controller.State} {controller.FailureMessage}";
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
                    if (result.Succeeded && System.Text.Json.JsonSerializer.Deserialize<string>(result.JsonResult ?? "null") == expected[step])
                    {
                        Console.WriteLine("PASS " + expected[step]);
                        dispatcher.Post(() =>
                        {
                            timer.Restart();
                            step++;
                            if (step == 1) ArcTheme.SetDark(host.Root, true);
                            _panel.Step.Value = step;
                            Poll();
                        });
                        return;
                    }
                }
            }
            catch (Exception ex) { detail += ex.Message; }
            if (timer.Elapsed.TotalSeconds < 8) { Poll(); return; }
            Console.Error.WriteLine($"WebView step {step} failed: {detail}");
            dispatcher.Post(() => ((DesktopApplicationLifetime)Lifetime!).Shutdown(1));
        }
        Poll();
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

sealed class ProbePanel : Component
{
    public required string HostUrl { get; init; }
    public State<int> Step { get; } = new(0);
    protected override Node Build()
    {
        var step = Step.Value;
        if (step == 7) return new Text("已卸载");
        return new DshSlotView
        {
            HostUrl = HostUrl, Bundle = "webview-check", SlotId = "sample",
            Slot = step switch { 3 => "sidebar.right.pane.tab", 4 => "plugins.bundle.config", 5 or 6 => "main", _ => "conversation.view" },
            SessionId = step switch { 2 or 3 => "乙 & 2", 4 => null, 6 => "fallback", _ => "alpha" }
        };
    }
}
