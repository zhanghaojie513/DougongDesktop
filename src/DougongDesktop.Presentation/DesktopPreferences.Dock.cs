using System.Text.Json.Nodes;

namespace DougongDesktop.Presentation;

public sealed partial class DesktopPreferences
{
    private JsonObject _dockLayouts = new();
    private JsonObject _dockSplits = new();
    private JsonObject _terminalFolders = new();
    public bool SidebarVisible { get; private set; } = true;
    public bool DockVisible { get; private set; } = true;
    public bool DockMaximized { get; private set; }

    private void LoadDock(JsonObject doc)
    {
        bool Flag(string key, bool fallback) =>
            doc[key] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : fallback;
        SidebarVisible = Flag("sidebarVisible", true);
        DockVisible = Flag("dockVisible", true);
        DockMaximized = DockVisible && Flag("dockMaximized", false);
        _dockLayouts = doc["arcDockLayouts"] as JsonObject ?? new();
        _dockSplits = doc["arcDockSplits"] as JsonObject ?? new();
        _terminalFolders = doc["terminalFolders"] as JsonObject ?? new();
    }

    public void SaveVisibility(bool sidebar, bool dock, bool maximized)
    {
        if (sidebar == SidebarVisible && dock == DockVisible && maximized == DockMaximized) return;
        Update(doc =>
        {
            doc["sidebarVisible"] = sidebar;
            doc["dockVisible"] = dock;
            doc["dockMaximized"] = dock && maximized;
        });
        SidebarVisible = sidebar;
        DockVisible = dock;
        DockMaximized = dock && maximized;
    }

    public string? DockSplitLayout(string key) => (_dockSplits[key] as JsonObject)?.ToJsonString();
    public string? DockLayout(string key) => (_dockLayouts[key] as JsonObject)?.ToJsonString();

    // The first relative path denotes the selected terminal. No process state or input is stored.
    public IEnumerable<string> TerminalFolders(string workspace) =>
        _terminalFolders[workspace] is JsonArray folders
            ? folders.Take(32).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var path) ? path : null).OfType<string>()
            : [];

    public void SaveDock(IReadOnlyDictionary<string, string?> layouts, IReadOnlyDictionary<string, string[]> folders,
        IReadOnlyDictionary<string, string?>? splits = null)
    {
        static void Replace(JsonObject entries, string key, JsonNode? value)
        {
            entries.Remove(key);
            if (value != null) entries[key] = value;
            while (entries.Count > 64) entries.Remove(entries.First().Key);
        }

        var nextLayouts = (JsonObject)_dockLayouts.DeepClone();
        var nextSplits = (JsonObject)_dockSplits.DeepClone();
        var nextFolders = (JsonObject)_terminalFolders.DeepClone();
        foreach (var (key, json) in layouts)
            Replace(nextLayouts, key, json == null ? null : JsonNode.Parse(json));
        if (splits != null)
            foreach (var (key, json) in splits)
                Replace(nextSplits, key, json == null ? null : JsonNode.Parse(json));
        foreach (var key in nextSplits.Select(pair => pair.Key).Where(key => !nextLayouts.ContainsKey(key)).ToArray())
            nextSplits.Remove(key);
        foreach (var (key, paths) in folders)
            Replace(nextFolders, key, Strings(paths.Take(32)));
        Update(doc =>
        {
            doc["arcDockLayouts"] = nextLayouts;
            doc["arcDockSplits"] = nextSplits;
            doc["terminalFolders"] = nextFolders;
        });
        _dockLayouts = nextLayouts;
        _dockSplits = nextSplits;
        _terminalFolders = nextFolders;
    }
}
