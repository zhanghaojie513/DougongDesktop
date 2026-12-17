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
                var fit = new Size(Math.Min(size.Width, area.Width), Math.Min(size.Height, area.Height));
                if (fit != size) window.SetClientSize(fit);
                size = fit;
                if (movable)
                {
                    var clamped = new Point(Math.Clamp(position.X, area.X, area.Right - fit.Width),
                        Math.Clamp(position.Y, area.Y, area.Bottom - fit.Height));
                    if (clamped != position) window.SetPosition(clamped);
                    position = clamped;
                }
            }
        }
        // AppKit reports intermediate normal frames during zoom. Only promote settled bounds
        // to the restore snapshot. A normal close still takes the latest size immediately.
        var maximized = settings.WindowMaximized;
        var candidate = (position, size);
        var last = WindowState.Normal;
        var changedAt = Environment.TickCount64;
        void Observe(WindowState state)
        {
            var now = Environment.TickCount64;
            if (last == WindowState.Normal && now - changedAt >= 250)
                (position, size) = candidate;
            last = state;
            if (state is WindowState.Normal or WindowState.Maximized) maximized = state == WindowState.Maximized;
            if (state != WindowState.Normal) return;
            var current = (window.Position, window.ClientSize);
            if (current.ClientSize is not { Width: >= 640, Height: >= 480 } || current == candidate) return;
            candidate = current;
            changedAt = now;
        }

        host.WindowStateChanged += Observe;
        host.WindowPositionChanged += _ => Observe(window.WindowState);
        host.FrameCompleted += _ => Observe(window.WindowState);
        host.Closed += _ =>
        {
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
