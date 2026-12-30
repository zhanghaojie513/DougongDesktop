using AwAUI.Desktop;
using AwAUI.WebView.Desktop;

namespace DougongDesktop.AwAFrontend;

public static class PlatformWebView
{
    // On X11 without a render device, initializing WebKitGTK can displace the
    // Mesa software EGL context used by the desktop renderer.
    public static bool PreferGpu(string[] args)
    {
        if (args.Contains("--software")) return false;
        if (!OperatingSystem.IsLinux() || args.Contains("--gpu")) return true;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) &&
            !string.Equals(Environment.GetEnvironmentVariable("AWAUI_LINUX_BACKEND"), "x11",
                StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            return Directory.EnumerateFiles("/dev/dri", "renderD*").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Select the WebView backend for the current runtime platform.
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
