using System.Text.Json.Nodes;

namespace DougongDesktop.Presentation;

public sealed partial class DesktopPreferences
{
    public double? SidebarWidth { get; private set; }
    public double? RightbarWidth { get; private set; }
    public double WindowWidth { get; private set; } = 1380;
    public double WindowHeight { get; private set; } = 860;
    public int? WindowX { get; private set; }
    public int? WindowY { get; private set; }
    public bool WindowMaximized { get; private set; }

    private void LoadLayout(JsonObject doc)
    {
        double? Number(string key, double min, double max = 10000) =>
            doc[key] is JsonValue value && value.TryGetValue<double>(out var n) && n >= min && n <= max ? n : null;
        SidebarWidth = Number("sidebarWidth", 1);
        RightbarWidth = Number("rightbarWidth", 1);
        WindowWidth = Number("windowWidth", 640) ?? WindowWidth;
        WindowHeight = Number("windowHeight", 480) ?? WindowHeight;
        WindowX = (int?)Number("windowX", -4000, 16000);
        WindowY = (int?)Number("windowY", -4000, 16000);
        WindowMaximized = doc["windowMaximized"] is JsonValue flag && flag.TryGetValue<bool>(out var max) && max;
    }

    public void SaveColumns(double? sidebar, double? rightbar)
    {
        Update(doc =>
        {
            doc["sidebarWidth"] = sidebar;
            doc["rightbarWidth"] = rightbar;
        });
        SidebarWidth = sidebar;
        RightbarWidth = rightbar;
    }

    public void SaveWindow(double width, double height, int? x, int? y, bool maximized)
    {
        Update(doc =>
        {
            doc["windowWidth"] = width;
            doc["windowHeight"] = height;
            doc["windowX"] = x;
            doc["windowY"] = y;
            doc["windowMaximized"] = maximized;
        });
        WindowWidth = width;
        WindowHeight = height;
        WindowX = x;
        WindowY = y;
        WindowMaximized = maximized;
    }
}
