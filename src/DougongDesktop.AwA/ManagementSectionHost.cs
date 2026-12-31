using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

/// <summary>
/// Isolates the right-hand scrollable section content of <see cref="ManagementPage"/> so in-section
/// state updates (filters, expansions, trace scrubbing, job output) rebuild only the active section
/// instead of tearing down and rebuilding the 23-item navigation rail and header chrome.
/// </summary>
internal sealed class ManagementSectionHost : Component
{
    internal static int DiagnosticBuildCount;

    public required Func<Node> RenderContent { get; set; }
    public int ChromeRevision { get; set; }
    public Action<ManagementSectionHost?>? OnMounted { get; set; }

    private readonly State<int> _contentVersion = new(0);

    public void Refresh() => _contentVersion.Value = _contentVersion.Peek() + 1;

    protected override void OnMount() => OnMounted?.Invoke(this);
    protected override void OnUnmount() => OnMounted?.Invoke(null);

    protected override bool PropsEqual(Component other) =>
        other is ManagementSectionHost next && ChromeRevision == next.ChromeRevision;

    protected override void AdoptProps(Component other)
    {
        var next = (ManagementSectionHost)other;
        RenderContent = next.RenderContent;
        ChromeRevision = next.ChromeRevision;
        OnMounted = next.OnMounted;
    }

    protected override Node Build()
    {
        _ = _contentVersion.Value;
        DiagnosticBuildCount++;
        return RenderContent();
    }
}
