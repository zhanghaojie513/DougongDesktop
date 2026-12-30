using AwAUI.UI;
using AwAUI.WebView;

namespace DougongDesktop.AwAFrontend;

internal static class WorkspaceWebView
{
    public static WebViewController Create(UIHost? host)
    {
        var controller = new WebViewController();
        // X11 sizes the embedded GTK window in device pixels. WebKit already
        // applies GTK's integer scale, but not AwAUI's fractional scale.
        if (OperatingSystem.IsLinux() && host?.Window.TryGetPlatformHandle() is { HandleDescriptor: "XID" })
        {
            var gtkScale = int.TryParse(Environment.GetEnvironmentVariable("GDK_SCALE"), out var scale)
                && scale > 0 ? scale : 1;
            controller.ZoomFactor = host.Window.RenderScale / gtkScale;
        }
        return controller;
    }
}
