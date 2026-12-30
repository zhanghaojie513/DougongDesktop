using AwAUI.UI;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public partial class ConversationWorkspacePage
{
    private UIHost? _layoutHost;
    private readonly State<double> _width = new(0);
    private readonly State<bool> _drawer = new(false);
    private readonly State<bool> _mobileDock = new(false);
    private bool Compact => _width.Value < Columns.SidebarAutoCollapse;
    private bool Mobile => _width.Value < Columns.SidebarDrawerBreakpoint;
    private bool SidebarExpanded => Compact ? _drawer.Value : _sidebar.Value;
    private bool Rail => Compact && !Mobile && !_drawer.Value && _sidebar.Value;
    private bool DockShown => Mobile ? _mobileDock.Value : DockVisible;
    private string SidebarClass => SidebarExpanded ? "sidebar" : Rail ? "sidebar rail" : "dock-hidden";
    private string SidebarLabel => SidebarExpanded ? "收起侧栏" : "显示侧栏";

    private void MeasureWorkspace(UIHost host)
    {
        var width = host.Root.ViewportSize.Width;
        if (width <= 0 || width == _width.Peek()) return;
        if (width >= Columns.SidebarAutoCollapse) _drawer.Value = false;
        if (width >= Columns.SidebarDrawerBreakpoint) _mobileDock.Value = false;
        _width.Value = width;
    }

    private void ToggleSidebar()
    {
        if (Compact)
        {
            _mobileDock.Value = false;
            _drawer.Value = !_drawer.Peek();
            return;
        }
        _sidebar.Value = !_sidebar.Peek();
        SaveVisibility();
    }

    private void SetDock(bool show)
    {
        _drawer.Value = false;
        if (Mobile)
        {
            _mobileDock.Value = show;
            return;
        }
        if (!show) _dockMax.Value = false;
        DockVisible = show;
        SaveVisibility();
    }
}
