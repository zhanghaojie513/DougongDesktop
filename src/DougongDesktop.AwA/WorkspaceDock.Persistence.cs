using AwA.Arc.Dock;
using AwAUI.UI;
using DougongDesktop.Presentation;

namespace DougongDesktop.AwAFrontend;

public sealed partial class WorkspaceDock
{
    public DesktopPreferences Preferences { get; set; } = null!;
    private readonly HashSet<string> _dirtyLayouts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirtyFolders = new(DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer);
    private IDisposable? _saveDelay;
    private readonly Dictionary<string, string?> _savedSplits = new(StringComparer.Ordinal);

    private DockWorkspace RestoreLayout(string key, DockPane[] panes)
    {
        if (Preferences.DockLayout(key) is { } json)
        {
            try
            {
                var restored = new DockWorkspace();
                var available = panes.ToDictionary(p => p.Id, StringComparer.Ordinal);
                if (DockLayoutSerializer.TryDeserialize(json, out var snapshot, out _) && snapshot != null &&
                    DockLayoutLoader.Restore(restored, snapshot, existingPanes: available) &&
                    restored.Root != null && restored.AllGroups().FirstOrDefault() is { } first)
                {
                    var group = restored.FindGroupContaining("files") ?? first;
                    foreach (var pane in panes)
                        if (restored.FindPane(pane.Id) == null) group.AddPane(pane, activate: false);
                    if (snapshot.ActivePaneId == null || !available.ContainsKey(snapshot.ActivePaneId))
                        restored.ActivatePane("files");
                    return restored;
                }
            }
            catch (Exception ex) { Console.Error.WriteLine($"忽略无效 Dock 布局：{ex.Message}"); }
        }

        var layout = new DockWorkspace { Root = new DockGroup(panes) };
        layout.ActivatePane("files");
        return layout;
    }

    private void ForgetLayout(string id)
    {
        var key = "session:" + id;
        if (_layouts.Remove(key, out var removed) && _layoutChangedHandlers.Remove(key, out var handler))
            removed.Changed -= handler;
        _savedSplits[key] = null;
        MarkLayout(key);
    }

    private void MarkLayout(string key)
    {
        _dirtyLayouts.Add(key);
        ScheduleSave();
    }

    private void MarkFolders(string workspace)
    {
        _dirtyFolders.Add(workspace);
        ScheduleSave();
    }

    private void ScheduleSave()
    {
        _saveDelay?.Dispose();
        _saveDelay = Root?.Clock?.Schedule(TimeSpan.FromMilliseconds(250), Flush);
        if (_saveDelay is null) Flush();
    }

    private void Closed(UIHost host) => Flush();

    private void Flush()
    {
        _saveDelay?.Dispose();
        _saveDelay = null;
        if (_dirtyLayouts.Count == 0 && _dirtyFolders.Count == 0) return;
        try
        {
            Preferences.SaveDock(
                _dirtyLayouts.ToDictionary(key => key, key => _layouts.TryGetValue(key, out var layout)
                    ? DockLayoutSerializer.Serialize(layout) : null),
                _dirtyFolders.ToDictionary(key => key, key => _terminals[key].Snapshot()), _savedSplits);
            _savedSplits.Clear();
            _dirtyLayouts.Clear();
            _dirtyFolders.Clear();
        }
        catch (Exception ex) { Console.Error.WriteLine($"保存 Dock 布局失败：{ex.Message}"); }
    }
}
