using AwAUI.Platform;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public partial class ConversationWorkspacePage
{
    public Action<ConversationWorkspacePage?>? Mounted { get; init; }
    private NativeMenuBar? _menuBar;
    private NativeMenu? _installedMenu;
    private NativeMenu? _previousMenu;
    private readonly List<(NativeMenuItem Item, Func<bool> Enabled)> _menuStates = [];

    private static bool IsNonBlockingOverlayLayer(AwAUI.UI.Element layer)
    {
        var hasPassive = false;
        var stack = new Stack<AwAUI.UI.Element>();
        foreach (var child in layer.Children) stack.Push(child);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            var slot = node.GetAttribute("data-slot");
            if (slot == "arc-toast-stack" || node.Role == AwAUI.UI.Role.Tooltip ||
                (slot != null && slot.StartsWith("arc-tooltip", StringComparison.Ordinal)))
            {
                hasPassive = true;
                continue;
            }
            if (node.Role is AwAUI.UI.Role.Dialog or AwAUI.UI.Role.AlertDialog or AwAUI.UI.Role.Menu or AwAUI.UI.Role.ListBox)
                return false;
            foreach (var child in node.Children) stack.Push(child);
        }
        return hasPassive;
    }

    private bool HasBlockingOverlay => Root?.Overlay.Layers.Any(layer => !IsNonBlockingOverlayLayer(layer)) == true;

    private bool WorkspaceActionsAvailable => Panel == 0 && _renaming == null &&
        Active?.Slot != ReservedSlots.Overlay && !_palette.Peek() && !HasBlockingOverlay;

    internal void InstallMenu(NativeMenuBar bar)
    {
        if (_menuBar == bar) return;
        RemoveMenu();
        _menuBar = bar;
        _previousMenu = bar.Menu;
        _installedMenu = new NativeMenu();

        void Group(string title, params NativeMenuItem[] items)
        {
            var group = new NativeMenu();
            foreach (var item in items) group.Items.Add(item);
            _installedMenu.Items.Add(new NativeMenuItem(title) { Submenu = group });
        }

        NativeMenuItem Command(string title, Action run, string? gesture = null, Func<bool>? enabled = null)
        {
            var item = new NativeMenuItem(title, () =>
            {
                if (IsMounted && WorkspaceActionsAvailable && (enabled?.Invoke() ?? true)) run();
            }) { Gesture = gesture };
            if (enabled != null)
            {
                item.IsEnabled = enabled();
                _menuStates.Add((item, enabled));
            }
            return item;
        }

        Group("文件",
            Command("新会话", NewSession, "Meta+N", () => Model.CanStartSession),
            Command("打开工作区…", PickWorkspace, "Meta+O", () => !Model.Opening && !Model.Saving && !Model.CanSave));
        Group("编辑",
            Command("清空当前消息流", Model.ClearTranscript, enabled: () => Model.CanCompose && Model.Current?.Items.Count > 0),
            Command("设置会话目标…", () => { ClosePanel(); Model.RequestGoalEditor(); }, enabled: () => Model.Current is { } session &&
                Model.Connected && !Model.Opening && !Model.Configuring && session.Compaction?.Pending != true && !Model.GoalPending(session.Id)));
        Group("视图",
            Command("切换侧边栏", ToggleSidebar, "Meta+B"),
            Command("切换右栏", ToggleDock, "Meta+\\"),
            NativeMenuItem.Separator(),
            Command("命令面板", OpenPalette, "Meta+K"),
            Command("设置…", Settings, "Meta+,"));
        bar.Menu = _installedMenu;
    }

    private void UpdateMenu()
    {
        var changed = false;
        foreach (var (item, enabled) in _menuStates)
        {
            var value = enabled();
            if (value == item.IsEnabled) continue;
            item.IsEnabled = value;
            changed = true;
        }
        if (changed) _installedMenu?.NotifyChanged();
    }

    private void RemoveMenu()
    {
        if (_menuBar != null && _menuBar.Menu == _installedMenu) _menuBar.Menu = _previousMenu;
        _menuStates.Clear();
        _menuBar = null;
        _installedMenu = _previousMenu = null;
    }
}
