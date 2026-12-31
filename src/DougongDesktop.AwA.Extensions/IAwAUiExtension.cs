using AwAUI.UI;

namespace DougongDesktop.AwAFrontend.Extensions;

/// <summary>One public entry per assembly. Optionally implement IContextMenuContributor and IDisposable.</summary>
public interface IAwAUiExtension
{
    string Id { get; }
    string DisplayName { get; }
    IEnumerable<ExtensionPanel> GetPanels();
}

/// <summary>Use ReservedSlots for Slot. Panel keys are unique within an extension.</summary>
public sealed record ExtensionPanel(string Key, string Title, string Slot,
    Func<PanelContext, Node> Build, int Order = 500);

public sealed record PanelContext(string Workspace, string? SessionId);
