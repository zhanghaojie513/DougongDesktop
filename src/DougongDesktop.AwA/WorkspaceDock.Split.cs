using AwA.Arc.Dock;

namespace DougongDesktop.AwAFrontend;

public sealed partial class WorkspaceDock
{
    public Action<bool, bool>? LayoutModeChanged { get; set; }

    private void ReportMode(DockWorkspace layout) =>
        LayoutModeChanged?.Invoke(layout.Root is DockSplit, layout.Root is DockSplit or DockGroup { Panes.Count: > 1 });

    public void ToggleSplit()
    {
        if (Current is not { Root: { } root } layout) return;
        var key = LayoutKey;
        var active = layout.ActivePaneId;
        using var batch = layout.BeginBatch();
        layout.RestoreMaximized();
        if (root is DockSplit)
        {
            var groups = root.SelfAndDescendants().OfType<DockGroup>().ToArray();
            _savedSplits[key] = DockLayoutSerializer.Serialize(layout);
            foreach (var group in groups.Skip(1))
                layout.MoveGroup(group, groups[0], DockDropZone.Center);
        }
        else if (root is DockGroup { Panes.Count: > 1 })
        {
            var json = _savedSplits.TryGetValue(key, out var pending) ? pending : Preferences.DockSplitLayout(key);
            if (json != null) RestoreSplit(layout, json);
            if (layout.Root is DockGroup { Panes.Count: > 1 } group)
            {
                var bottom = group.FindPane("terminal") ?? group.Panes[^1];
                layout.SplitGroup(group, bottom, DockDropZone.Bottom, 0.4);
            }
        }
        if (active != null) layout.ActivatePane(active);
    }

    private static void RestoreSplit(DockWorkspace layout, string json)
    {
        // Leave detached windows alone. A saved tree may refer to panes now floating.
        if (layout.Floats.Count != 0 || !DockLayoutSerializer.TryDeserialize(json, out var snapshot, out _) ||
            snapshot?.Root?.Kind != "split" || snapshot.Floats is { Count: > 0 }) return;

        var panes = layout.AllPanes().ToArray();
        DockLayoutLoader.Restore(layout, snapshot);
        // Extensions may have been installed or unloaded while the Dock was in tab mode.
        var target = layout.FindGroupContaining("files") ?? layout.AllGroups().FirstOrDefault();
        if (target == null)
        {
            layout.Root = new DockGroup(panes);
            return;
        }
        foreach (var pane in panes)
            if (layout.FindPane(pane.Id) == null) target.AddPane(pane, activate: false);
    }
}
