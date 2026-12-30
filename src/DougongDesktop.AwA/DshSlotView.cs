using AwA.Arc;
using AwAUI.UI;
using AwAUI.WebView;
using DougongDesktop.AwAFrontend.Extensions;
using DougongDesktop.Presentation;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public sealed class DshSlotView : Component
{
    public string? HostUrl { get; set; }
    public string Bundle { get; set; } = "";
    public string Slot { get; set; } = "";
    public string SlotId { get; set; } = "";
    public string? SessionId { get; set; }
    public string? CurrentUrl { get; private set; }
    private WebViewController? _controller;
    private bool _loaded;
    private bool _failed;
    private readonly State<string?> _error = new((string?)null);
    private readonly State<int> _retryCount = new(0);

    internal static IEnumerable<ArcExtensionHost.Panel> Project(IReadOnlyList<DshBundleInfo> bundles, string? host, ConversationWorkspace model)
    {
        foreach (var bundle in bundles.Where(b => b.Enabled))
        {
            var insight = bundle.Name.Equals("dsh-context", StringComparison.OrdinalIgnoreCase);
            var slots = bundle.HasClientBundle ? bundle.ClientSlots ?? [] : [];
            if (insight && !slots.Any(x => x.SlotName == "sidebar.panellist"))
            {
                const string id = "dsh:sidebar.panellist:dsh-context:native";
                yield return new(id, new ExtensionPanel(id, "上下文洞察", ReservedSlots.Main,
                    _ => new DshContextView { Model = model, Bundle = bundle, Overview = true }));
            }
            if (insight && !slots.Any(x => x.SlotName == "conversation.view"))
            {
                const string id = "dsh:conversation.view:dsh-context:native";
                yield return new(id, new ExtensionPanel(id, "上下文", ReservedSlots.Main,
                    _ => new DshContextView { Model = model, Bundle = bundle }));
            }
            foreach (var slot in slots)
            {
                var dock = slot.SlotName == "sidebar.right.pane.tab";
                var sidebar = slot.SlotName == "sidebar.panellist";
                if (!dock && !sidebar && slot.SlotName != "conversation.view") continue;
                if (sidebar && slots.Any(x => x.SlotName == "conversation.view") && !insight) continue;
                var key = $"dsh:{slot.SlotName}:{bundle.Name}:{slot.Id}";
                yield return new(key, new ExtensionPanel(key, slot.Label ?? bundle.Title ?? bundle.Name,
                    dock ? ReservedSlots.RightDockTabs : ReservedSlots.Main,
                    context =>
                    {
                        var view = new DshSlotView
                        {
                            HostUrl = host, Bundle = bundle.Name, Slot = sidebar ? "main" : slot.SlotName,
                            SlotId = sidebar ? bundle.Name : slot.Id, SessionId = context.SessionId
                        };
                        return insight && !dock
                            ? new DshContextView { Model = model, Bundle = bundle, Overview = sidebar, Client = view }
                            : view;
                    }, slot.Order));
            }
        }
    }

    protected override bool PropsEqual(Component other) =>
        other is DshSlotView next
        && HostUrl == next.HostUrl
        && Bundle == next.Bundle
        && Slot == next.Slot
        && SlotId == next.SlotId
        && SessionId == next.SessionId;

    protected override void AdoptProps(Component other)
    {
        var next = (DshSlotView)other;
        if (HostUrl != next.HostUrl || Bundle != next.Bundle || Slot != next.Slot || SlotId != next.SlotId)
        {
            _loaded = false;
            _failed = false;
        }
        HostUrl = next.HostUrl;
        Bundle = next.Bundle;
        Slot = next.Slot;
        SlotId = next.SlotId;
        SessionId = next.SessionId;
    }

    private static bool IsValidHostUrl(string? hostUrl) =>
        Uri.TryCreate(hostUrl, UriKind.Absolute, out var origin) &&
        origin.IsLoopback &&
        origin.Scheme is "http" or "https";

    private void Retry()
    {
        _failed = false;
        _error.Value = null;
        CurrentUrl = null;
        _retryCount.Value = _retryCount.Peek() + 1;
    }

    protected override Node Build()
    {
        _ = _retryCount.Value;
        if (!IsValidHostUrl(HostUrl))
        {
            if (_controller is { } stale)
            {
                _controller = null;
                _loaded = false;
                CurrentUrl = null;
                Root?.RequestAfterLayout(stale.Dispose);
            }
            return new EmptyState { Title = "插件本地 Web 宿主尚未就绪", Description = "请等待本地插件服务启动完成后重试。" };
        }
        var url = DshSlotUrl.BuildTargetUrl(HostUrl!, Bundle, Slot, SlotId, SessionId ?? "",
            ArcTheme.Current.Appearance == ArcAppearance.Dark);
        if (_failed)
        {
            CurrentUrl = url;
            var reason = _error.Value ?? "插件 WebView 不可用";
            return new Div
            {
                Class = "dg-client-slot",
                Children =
                [
                    new Alert
                    {
                        Tone = AlertTone.Danger,
                        Title = "插件视图已停止",
                        Description = reason
                    },
                    new AwA.Arc.Button
                    {
                        Class = "dsh-slot-retry",
                        Variant = ButtonVariant.Secondary,
                        OnClick = _ => Retry(),
                        Children = [new Text("重新加载")]
                    }
                ]
            };
        }
        if (_controller is null)
        {
            var controller = WorkspaceWebView.Create(Root?.Host);
            bool Live() => IsMounted && ReferenceEquals(_controller, controller);
            bool SameOrigin(Uri? target) => CurrentUrl is not null && target is { IsAbsoluteUri: true } &&
                target.GetLeftPart(UriPartial.Authority) == new Uri(CurrentUrl).GetLeftPart(UriPartial.Authority);

            void FailAndDetach(string message)
            {
                if (!Live()) return;
                _controller = null;
                _loaded = false;
                _failed = true;
                Root?.RequestAfterLayout(controller.Dispose);
                _error.Value = message;
            }

            controller.NavigationStarting += e =>
            {
                e.Cancel = !Live() || !SameOrigin(e.Uri);
            };
            controller.NewWindowRequested += e =>
            {
                e.Handled = true;
                if (Live() && SameOrigin(e.Uri)) controller.Navigate(e.Uri);
            };
            controller.PermissionRequested += e => e.Decision = WebPermissionDecision.Deny;
            controller.InitializationFailed += _ => FailAndDetach("当前平台无法启动插件 WebView");
            controller.ProcessTerminated += _ => FailAndDetach("插件 WebView 进程已退出，请点击重新加载。");
            controller.NavigationCompleted += e =>
            {
                if (!Live()) return;
                if (!SameOrigin(e.Uri) && _loaded) return;
                // WKWebView can complete successfully without reporting an HTTP status.
                var ok = e.IsSuccess && (e.HttpStatusCode is null or < 400) && SameOrigin(e.Uri);
                _loaded = ok;
                _error.Value = ok ? null : (e.HttpStatusCode >= 400 ? $"插件加载失败 · HTTP {e.HttpStatusCode}" : "插件加载失败");
            };
            _controller = controller;
        }
        if (url != CurrentUrl)
        {
            CurrentUrl = url;
            if (_loaded) _ = UpdateHostAsync(_controller, url);
            else _controller.Navigate(new Uri(url));
        }
        var children = new List<Node>(2);
        if (_error.Value is { Length: > 0 } err)
            children.Add(new Alert { Tone = AlertTone.Danger, Description = err });
        children.Add(new WebView { Controller = _controller, AutoFreezeOnOverlay = true, Class = "dg-client-web" });
        return new Div { Class = "dg-client-slot", Children = [..children] };
    }

    // Keep the loaded bundle alive across theme and session changes.
    private async Task UpdateHostAsync(WebViewController controller, string url)
    {
        var dispatcher = Root?.Host?.Dispatcher;
        var theme = ArcTheme.Current.Appearance == ArcAppearance.Dark ? "dark" : "light";
        var session = System.Text.Json.JsonEncodedText.Encode(SessionId ?? "");
        try
        {
            var result = await controller.EvaluateScriptAsync($$"""
                (() => {
                    if (typeof window.__DSH_HOST_UPDATE__ !== 'function') return false
                    window.__DSH_HOST_UPDATE__({ theme: '{{theme}}', sessionId: "{{session}}" })
                    return true
                })()
                """).WaitAsync(TimeSpan.FromSeconds(3));
            if (result.Succeeded && result.JsonResult == "true") return;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }

        dispatcher?.Post(() =>
        {
            if (_controller != controller || CurrentUrl != url) return;
            _loaded = false;
            controller.Navigate(new Uri(url));
        });
    }

    private void ReleaseController()
    {
        _controller?.Dispose();
        _controller = null;
        _loaded = false;
        CurrentUrl = null;
    }

    protected override void OnUnmount() => ReleaseController();
}
