using AwAUI.Desktop;
using AwAUI.WebView.Desktop;

namespace DougongDesktop.AwAFrontend;

public static class PlatformWebView
{
    // The Desktop 0.2.16 NuGet assembly selects its default backend at package build time.
    public static AwAppBuilder UsePlatformWebView(this AwAppBuilder builder)
    {
        if (OperatingSystem.IsMacOS())
            DesktopWebView.Register("macOS", () => new AwAUI.WebView.MacOS.MacWebViewBackend());
        else if (OperatingSystem.IsWindows())
            DesktopWebView.Register("Windows", () => new AwAUI.WebView.Win32.Win32WebViewBackend());
        else if (OperatingSystem.IsLinux())
            DesktopWebView.Register("Linux", () => new AwAUI.WebView.Linux.LinuxWebViewBackend());
        else
            throw new PlatformNotSupportedException("Unsupported desktop WebView platform");

        return builder.UseWebView(options => options.PreferGtkHostOnWayland = OperatingSystem.IsLinux());
    }
}
