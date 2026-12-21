using AwA.Arc;
using AwAUI.UI;
using DougongDesktop.Presentation;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public sealed class WorkspaceColumns : Component
{
    public DesktopPreferences Preferences { get; set; } = null!;
    public bool ShowSidebar { get; set; }
    public bool ShowDock { get; set; }
    public bool Maximized { get; set; }
    public NodeList Children { get; set; } = [];

    private readonly State<double> _viewport = new(0);
    private readonly State<int> _revision = new(0);
    private double? _sidebar, _dock;
    private IDisposable? _pending;
    private UIHost? _host;

    // This C# component receives fresh markup children from the workspace on each render.
    protected override bool PropsEqual(Component other) => false;
    protected override void AdoptProps(Component other)
    {
        var next = (WorkspaceColumns)other;
        Preferences = next.Preferences;
        Children = next.Children;
        ShowSidebar = next.ShowSidebar;
        ShowDock = next.ShowDock;
        Maximized = next.Maximized;
    }

    protected override void OnMount()
    {
        _sidebar = Preferences.SidebarWidth;
        _dock = Preferences.RightbarWidth;
        _viewport.Value = Root?.ViewportSize.Width ?? 0;
        _host = Root?.Host;
        if (_host is not null) _host.FrameCompleted += Measure;
    }

    private void Measure(UIHost host)
    {
        var width = host.Root.ViewportSize.Width;
        if (width > 0 && width != _viewport.Peek()) _viewport.Value = width;
    }

    protected override void OnUnmount()
    {
        if (_host is not null)
        {
            _host.FrameCompleted -= Measure;
            _host = null;
        }
        if (_pending != null) Save();
    }

    private void Resize(bool left, double width)
    {
        width = Math.Round(width);
        if (left) _sidebar = width;
        else _dock = width;
        _revision.Value = _revision.Peek() + 1;
        _pending?.Dispose();
        _pending = Root?.Clock?.Schedule(TimeSpan.FromMilliseconds(200), Save);
        if (_pending is null) Save();
    }

    private void Save()
    {
        _pending?.Dispose();
        _pending = null;
        try { Preferences.SaveColumns(_sidebar, _dock); }
        catch (Exception ex) { Console.Error.WriteLine($"保存分栏宽度失败：{ex.Message}"); }
    }

    private static (double Min, double Max, double Value) ClampRange(double min, double max, double value)
    {
        var lo = Math.Clamp(min, 0.05, 0.95);
        var hi = Math.Clamp(max, lo, 0.98);
        return (lo, hi, Math.Clamp(value, lo, hi));
    }

    protected override Node Build()
    {
        _ = _revision.Value;
        var width = Math.Max(1, _viewport.Value > 0 ? _viewport.Value : Preferences.WindowWidth);
        const double handle = 1;
        var rightHandle = ShowDock ? handle : 0;
        var preferred = Maximized ? width * Columns.RightbarMaxRatio : _dock ?? Columns.RightbarDefault(width);
        var layout = Columns.Compute(width - (ShowSidebar ? handle : 0) - rightHandle,
            ShowSidebar ? _sidebar ?? Columns.SidebarDefault : 0, ShowDock ? preferred : 0, collapsedWidth: 0);
        var inner = Math.Max(1, width - layout.Sidebar - (ShowSidebar ? handle : 0));
        var dock = layout.Rightbar;
        var activeRightHandle = dock > 0 ? handle : 0;
        var center = Math.Max(0, inner - dock - activeRightHandle);
        var maxDock = Math.Max(0, Math.Min(inner - Columns.CenterMin - activeRightHandle, width * Columns.RightbarMaxRatio));

        var leftBounds = ShowSidebar
            ? ClampRange(Columns.SidebarMin / width, Columns.SidebarMax / width, layout.Sidebar / width)
            : (Min: 0.0, Max: 0.95, Value: 0.0);

        var rightBounds = dock == 0
            ? (Min: 0.05, Max: 1.0, Value: 1.0)
            : ClampRange(
                (inner - maxDock - activeRightHandle) / inner,
                (inner - Math.Min(Columns.RightbarMin, maxDock) - activeRightHandle) / inner,
                center / inner);

        return new ResizablePanels
        {
            Class = ShowSidebar ? "dg-split" : "dg-split dg-left-hidden",
            First = Children[0],
            InitialRatio = Math.Clamp(Columns.SidebarDefault / width, leftBounds.Min, leftBounds.Max),
            Ratio = leftBounds.Value,
            MinRatio = leftBounds.Min,
            MaxRatio = leftBounds.Max,
            RatioChanged = ratio => { if (ShowSidebar) Resize(true, ratio * width); },
            Second = new ResizablePanels
            {
                Class = dock == 0 ? "dg-split dg-right-hidden" : Maximized ? "dg-split dg-maximized" : "dg-split",
                First = Children[1], Second = Children[2],
                InitialRatio = Math.Clamp((inner - Columns.RightbarDefault(width) - activeRightHandle) / inner, rightBounds.Min, rightBounds.Max),
                Ratio = rightBounds.Value,
                MinRatio = rightBounds.Min,
                MaxRatio = rightBounds.Max,
                RatioChanged = ratio =>
                {
                    if (dock > 0 && !Maximized) Resize(false, inner * (1 - ratio) - activeRightHandle);
                }
            }
        };
    }
}
