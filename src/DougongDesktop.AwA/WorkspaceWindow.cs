using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using DougongDesktop.Presentation;

namespace DougongDesktop.AwAFrontend;

public static class WorkspaceWindow
{
    public static WindowOptions Options(DesktopPreferences settings)
    {
        var options = new WindowOptions
        {
            Size = new Size((float)settings.WindowWidth, (float)settings.WindowHeight),
            MinWidth = 640, MinHeight = 480
        };
        if (settings.WindowX is int x && settings.WindowY is int y)
        {
            options.StartupLocation = WindowStartupLocation.Manual;
            options.Position = new Point(x, y);
        }
        return options;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowRect(nint hwnd, out NativeRect rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetClientRect(nint hwnd, out NativeRect rect);

    // Win32 positions the outer frame but sizes the client area. Measure both
    // at the current DPI so the caption and borders also fit above the taskbar.
    private static Size FrameSize(WindowImpl window)
    {
        if (!OperatingSystem.IsWindows() ||
            window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } handle ||
            GetWindowRect(handle.Handle, out var outer) == 0 || GetClientRect(handle.Handle, out var inner) == 0)
            return default;

        float Logical(int pixels) => (float)Math.Ceiling(Math.Max(0, pixels) / window.RenderScale);
        return new Size(Logical(outer.Right - outer.Left - (inner.Right - inner.Left)),
            Logical(outer.Bottom - outer.Top - (inner.Bottom - inner.Top)));
    }

    // Start in normal state so the restore bounds can be corrected before maximizing.
    public static void Track(UIHost host, DesktopPreferences settings)
    {
        var window = host.Window;
        var movable = (window.Capabilities & WindowCapabilities.ClientPositioning) != 0;
        var position = window.Position;
        var size = window.ClientSize;
        if (window.Screens is { } screens)
        {
            var area = (screens.FromPoint(position) ?? screens.Primary).WorkingArea;
            if (area.Width >= 640 && area.Height >= 480)
            {
                var frame = FrameSize(window);
                var availableWidth = area.Width - frame.Width;
                var availableHeight = area.Height - frame.Height;
                var fit = new Size(Math.Clamp(size.Width, 640, Math.Max(640, availableWidth)),
                    Math.Clamp(size.Height, 480, Math.Max(480, availableHeight)));
                if (fit != size) window.SetClientSize(fit);
                size = fit;
                if (movable)
                {
                    var clamped = new Point(Math.Clamp(position.X, area.X, area.X + Math.Max(0, availableWidth - fit.Width)),
                        Math.Clamp(position.Y, area.Y, area.Y + Math.Max(0, availableHeight - fit.Height)));
                    if (clamped != position) window.SetPosition(clamped);
                    position = clamped;
                }
            }
        }
        // AppKit reports intermediate normal frames during zoom. Only promote settled bounds
        // to the restore snapshot. A normal close still takes the latest size immediately.
        var maximized = settings.WindowMaximized;
        var candidate = (position, size);
        var last = maximized ? WindowState.Maximized : WindowState.Normal;
        var changedAt = Environment.TickCount64;
        void Observe(WindowState state, bool fromStateEvent)
        {
            var now = Environment.TickCount64;
            if (last == WindowState.Normal && now - changedAt >= 250)
                (position, size) = candidate;
            if (fromStateEvent || state == WindowState.Maximized)
            {
                last = state;
                if (state is WindowState.Normal or WindowState.Maximized)
                    maximized = state == WindowState.Maximized;
            }
            if (state != WindowState.Normal || last != WindowState.Normal) return;
            var current = (window.Position, window.ClientSize);
            if (current.ClientSize is not { Width: >= 640, Height: >= 480 } || current == candidate) return;
            candidate = current;
            changedAt = now;
        }

        Action<WindowState> onStateChanged = state => Observe(state, fromStateEvent: true);
        Action<Point> onPositionChanged = _ => Observe(window.WindowState, fromStateEvent: false);
        Action<UIHost> onFrameCompleted = _ =>
        {
            if (window.WindowState == WindowState.Normal) Observe(WindowState.Normal, fromStateEvent: false);
        };

        host.WindowStateChanged += onStateChanged;
        host.WindowPositionChanged += onPositionChanged;
        host.FrameCompleted += onFrameCompleted;
        host.Closed += _ =>
        {
            host.WindowStateChanged -= onStateChanged;
            host.WindowPositionChanged -= onPositionChanged;
            host.FrameCompleted -= onFrameCompleted;
            if (last == WindowState.Normal) (position, size) = candidate;
            try
            {
                settings.SaveWindow(size.Width, size.Height, movable ? (int)Math.Round(position.X) : settings.WindowX,
                    movable ? (int)Math.Round(position.Y) : settings.WindowY, maximized);
            }
            catch (Exception ex) { Console.Error.WriteLine($"保存窗口布局失败：{ex.Message}"); }
        };
        if (maximized) window.SetWindowState(WindowState.Maximized);
    }
}
