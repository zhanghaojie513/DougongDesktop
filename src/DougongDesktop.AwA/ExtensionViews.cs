using AwA.Arc;
using AwAUI.UI;
using DougongDesktop.AwAFrontend.Extensions;
using AwAUI.Platform;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public sealed class ExtensionView : Component
{
    public ArcExtensionHost.Panel Panel { get; set; } = null!;
    public string Workspace { get; set; } = "";
    public string? SessionId { get; set; }

    protected override bool PropsEqual(Component other) =>
        other is ExtensionView next
        && Panel == next.Panel
        && Workspace == next.Workspace
        && SessionId == next.SessionId;

    protected override void AdoptProps(Component other)
    {
        var next = (ExtensionView)other;
        Panel = next.Panel;
        Workspace = next.Workspace;
        SessionId = next.SessionId;
    }

    protected override Node Build()
    {
        try { return Panel.Definition.Build(new PanelContext(Workspace, SessionId)) ?? throw new InvalidOperationException("空面板"); }
        catch (Exception ex)
        {
            ArcExtensionHost.Report(Panel.Id, ex);
            return new Text($"{Panel.Title} 加载失败");
        }
    }
}

public sealed class ExtensionMenu : Component
{
    public ArcExtensionHost Extensions { get; set; } = null!;
    public ContextMenuTarget? Target { get; set; }
    private readonly State<bool> _open = new(false);
    private string _anchor = "";
    public NodeList Children { get; set; } = [];

    protected override bool PropsEqual(Component other) =>
        other is ExtensionMenu next
        && Extensions == next.Extensions
        && Target == next.Target
        && Children == next.Children;

    protected override void AdoptProps(Component other)
    {
        var next = (ExtensionMenu)other;
        Extensions = next.Extensions;
        Target = next.Target;
        Children = next.Children;
    }

    protected override Node Build()
    {
        var revision = Extensions.Revision;
        var items = new List<ArcMenuItem>();
        if (Target is { } target)
        {
            foreach (var group in Extensions.Menus.ResolveGroups(target, ArcExtensionHost.Report))
            {
                if (items.Count > 0) items.Add(ArcMenuItem.Separator());
                foreach (var resolved in group)
                    Add(resolved.Contribution, resolved.Enabled, "", 0);
            }

            void Add(ContextMenuContribution item, bool enabled, string prefix, int depth)
            {
                if (depth > 6) return;
                if (item.SubItemsProvider is { } children)
                {
                    try
                    {
                        foreach (var child in children(target).OrderBy(x => x.Order))
                            if (child.When?.Invoke(target) != false)
                                Add(child, enabled && child.IsEnabled?.Invoke(target) != false, prefix + item.Label + " › ", depth + 1);
                    }
                    catch (Exception ex) { ArcExtensionHost.Report(item.Id, ex); }
                    return;
                }
                items.Add(new ArcMenuItem(item.Id, prefix + item.Label, item.ShortcutText, Danger: item.IsDanger,
                    IsEnabled: enabled, OnClick: () =>
                    {
                        if (enabled && Extensions.Revision == revision)
                            ContextMenuRegistry.ExecuteSafely(item, target, ArcExtensionHost.Report);
                    }));
            }
        }
        if (items.Count == 0) return new Div { Children = Children };
        if (Target?.Role != "assistant")
            return new ContextMenu { Items = items, Children = Children };

        if (Target.DisplayText is { Length: > 0 } text && Root?.Input.Clipboard is { } clipboard)
        {
            items.Insert(0, ArcMenuItem.Separator());
            items.Insert(0, new ArcMenuItem("copy-message", "复制消息", OnClick: () => _ = clipboard.SetTextAsync(text)));
        }
        // StreamMark consumes secondary pointer downs. Capture before the markdown surface
        // and anchor the same Arc menu at the pointer without interfering with left selection.
        return new Div
        {
            Style = "position: relative;",
            OnPointerDownCapture = e =>
            {
                if (e.Button != PointerButtons.Right && !(e.Button == PointerButtons.Left && (e.Modifiers & KeyModifiers.Control) != 0)) return;
                if (e.CurrentTarget is not { } element) return;
                e.StopPropagation();
                e.PreventDefault();
                var rect = element.GetBoundingClientRect();
                _anchor = FormattableString.Invariant($"left:{e.Position.X - rect.X}px;top:{e.Position.Y - rect.Y}px;");
                _open.Value = true;
            },
            Children = [..Children, new DropdownMenu
            {
                Trigger = new Div { Style = "position:absolute;width:1px;height:1px;pointer-events:none;" + _anchor },
                Items = items, Open = _open.Value, OpenChanged = value => _open.Value = value, SideOffset = 2
            }]
        };
    }

    public static ContextMenuTarget? Message(ConversationItem item) => item switch
    {
        UserMessageItem user => new(ContextMenuSurfaces.ConversationMessage, item.Id, user.Text, Role: "user"),
        AssistantMessageItem assistant => new(ContextMenuSurfaces.ConversationMessage, item.Id, assistant.Text, Role: "assistant"),
        _ => null
    };
}
