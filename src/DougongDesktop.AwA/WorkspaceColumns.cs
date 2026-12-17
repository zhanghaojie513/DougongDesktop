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
    private CancellationTokenSource? _pending;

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
        _viewport.Value = Root!.ViewportSize.Width;
        Root.Host!.FrameCompleted += Measure;
    }

    private void Measure(UIHost host)
    {
        var width = host.Root.ViewportSize.Width;
        if (width > 0 && width != _viewport.Peek()) _viewport.Value = width;
    }

    protected override void OnUnmount()
    {
        Root!.Host!.FrameCompleted -= Measure;
        if (_pending != null) Save();
    }

    private async void Resize(bool left, double width)
    {
        width = Math.Round(width);
        if (left) _sidebar = width;
        else _dock = width;
        _revision.Value = _revision.Peek() + 1;
        _pending?.Cancel();
        _pending?.Dispose();
        var delay = _pending = new CancellationTokenSource();
        var dispatcher = Root!.Host!.Dispatcher!;
        try
        {
            await Task.Delay(200, delay.Token).ConfigureAwait(false);
            dispatcher.Post(() => { if (_pending == delay) Save(); });
        }
        catch (OperationCanceledException) { }
    }

    private void Save()
    {
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
        try { Preferences.SaveColumns(_sidebar, _dock); }
        catch (Exception ex) { Console.Error.WriteLine($"保存分栏宽度失败：{ex.Message}"); }
    }

    protected override Node Build()
    {
        _ = _revision.Value;
        var width = _viewport.Value > 0 ? _viewport.Value : Preferences.WindowWidth;
        const double handle = 1;
        var preferred = Maximized ? width * Columns.RightbarMaxRatio : _dock ?? Columns.RightbarDefault(width);
        var layout = Columns.Compute(width - (ShowSidebar ? handle : 0) - handle,
            ShowSidebar ? _sidebar ?? Columns.SidebarDefault : 0, ShowDock ? preferred : 0, collapsedWidth: 0);
        var inner = Math.Max(1, width - layout.Sidebar - (ShowSidebar ? handle : 0));
        var dock = layout.Rightbar;
        var center = inner - dock - handle;
        var maxDock = Math.Min(inner - Columns.CenterMin - handle, width * Columns.RightbarMaxRatio);
        return new ResizablePanels
        {
            Class = ShowSidebar ? "dg-split" : "dg-split dg-left-hidden",
            First = Children[0],
            InitialRatio = Columns.SidebarDefault / width,
            Ratio = layout.Sidebar / width,
            MinRatio = Columns.SidebarMin / width,
            MaxRatio = Columns.SidebarMax / width,
            RatioChanged = ratio => { if (ShowSidebar) Resize(true, ratio * width); },
            Second = new ResizablePanels
            {
                Class = dock == 0 ? "dg-split dg-right-hidden" : Maximized ? "dg-split dg-maximized" : "dg-split",
                First = Children[1], Second = Children[2],
                InitialRatio = (inner - Columns.RightbarDefault(width) - handle) / inner,
                Ratio = center / inner,
                MinRatio = (inner - maxDock - handle) / inner,
                MaxRatio = (inner - Columns.RightbarMin - handle) / inner,
                RatioChanged = ratio =>
                {
                    if (dock > 0 && !Maximized) Resize(false, inner * (1 - ratio) - handle);
                }
            }
        };
    }
}
