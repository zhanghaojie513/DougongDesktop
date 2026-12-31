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
    public string? PreviewId { get; set; }
    public Action<string>? Locate { get; set; }
    public string? SessionId { get; set; }

    protected override bool PropsEqual(Component other) =>
        other is ExtensionView next
        && PreviewId == next.PreviewId && Locate == next.Locate
        && Panel == next.Panel
        && Workspace == next.Workspace
        && SessionId == next.SessionId;

    protected override void AdoptProps(Component other)
    {
        var next = (ExtensionView)other;
        PreviewId = next.PreviewId;
        Locate = next.Locate;
        Panel = next.Panel;
        Workspace = next.Workspace;
        SessionId = next.SessionId;
    }

    protected override Node Build()
    {
        try
        {
            var node = Panel.Definition.Build(new PanelContext(Workspace, SessionId)) ?? throw new InvalidOperationException("空面板");
            if (node is DshContextView view)
            {
                view.PreviewId = PreviewId;
                view.Locate = Locate;
            }
            return node;
        }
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
    private readonly State<string> _anchor = new("");
    public NodeList Children { get; set; } = [];

    private static bool SameTarget(ContextMenuTarget? a, ContextMenuTarget? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.Surface != b.Surface || a.TargetId != b.TargetId || a.DisplayText != b.DisplayText ||
            a.IsDirectory != b.IsDirectory || a.Role != b.Role)
            return false;
        var ma = a.Metadata;
        var mb = b.Metadata;
        if (ReferenceEquals(ma, mb)) return true;
        var ca = ma?.Count ?? 0;
        var cb = mb?.Count ?? 0;
        if (ca != cb) return false;
        if (ca == 0) return true;
        foreach (var (k, v) in ma!)
            if (!mb!.TryGetValue(k, out var ov) || ov != v)
                return false;
        return true;
    }

    protected override bool PropsEqual(Component other) =>
        other is ExtensionMenu next
        && Extensions == next.Extensions
        && SameTarget(Target, next.Target)
        && Children == next.Children;

    protected override void AdoptProps(Component other)
    {
        var next = (ExtensionMenu)other;
        var targetChanged = !SameTarget(Target, next.Target);
        var hostChanged = !ReferenceEquals(Extensions, next.Extensions);
        if (hostChanged && IsMounted)
        {
            if (Extensions is not null) Extensions.Changed -= OnExtensionsChanged;
            if (next.Extensions is not null) next.Extensions.Changed += OnExtensionsChanged;
        }
        Extensions = next.Extensions!;
        Target = next.Target;
        Children = next.Children;
        if (targetChanged || hostChanged)
        {
            _cachedRoot = null;
            if (_level.Peek() is { } stale)
                Root?.RequestAfterLayout(() => { if (IsMounted && ReferenceEquals(_level.Peek(), stale)) ShowLevel(null); });
        }
    }

    private sealed record Level(List<ArcMenuItem> Items, Level? Parent = null, string? ParentId = null)
    {
        public HashSet<string> Branches { get; } = [];
    }
    private readonly State<Level?> _level = new((Level?)null);
    private int _cachedRevision = -1;
    private ContextMenuTarget? _cachedTarget;
    private Level? _cachedRoot;

    protected override void OnMount()
    {
        if (Extensions is not null) Extensions.Changed += OnExtensionsChanged;
    }

    protected override void OnUnmount()
    {
        if (Extensions is not null) Extensions.Changed -= OnExtensionsChanged;
        if (Root is not null) Root.Input.PreviewKeyDown -= Navigate;
    }

    private void OnExtensionsChanged()
    {
        _cachedRoot = null;
        if (_level.Peek() != null) ShowLevel(null);
    }

    private void ShowLevel(Level? level, string? focusId = null)
    {
        if (Root is not null) Root.Input.PreviewKeyDown -= Navigate;
        _level.Value = level;
        if (level == null || Root is null) return;
        Root.Input.PreviewKeyDown += Navigate;
        Root.RequestAfterLayout(() =>
        {
            if (!IsMounted || _level.Peek() != level) return;
            var rows = Rows();
            var index = Array.FindIndex(rows, row => row.Item.Id == focusId);
            if (rows.Length > 0) rows[index >= 0 ? index : 0].Button.Focus();
        });
    }

    private (Element Button, ArcMenuItem Item)[] Rows()
    {
        static IEnumerable<Element> Walk(Element node)
        {
            yield return node;
            foreach (var child in node.Children)
                foreach (var element in Walk(child)) yield return element;
        }

        if (_level.Peek() is not { } level) return [];
        var menu = Walk(Root!.Overlay.Element).FirstOrDefault(e => e.Role == Role.Menu &&
            e.HasClass("extension-context") && e.GetAttribute("data-state") == "open");
        if (menu == null) return [];
        return Walk(menu).Where(e => e.Role == Role.MenuItem)
            .Zip(level.Items.Where(item => !item.IsSeparator), (button, item) => (Button: button, Item: item))
            .Where(row => row.Item.IsEnabled).ToArray();
    }

    private void Navigate(KeyEvent e)
    {
        if (e.DefaultPrevented || e.Modifiers != KeyModifiers.None || _level.Peek() is not { } level) return;
        var key = e.PhysicalKey;
        if (key is not (PhysicalKey.ArrowUp or PhysicalKey.ArrowDown or PhysicalKey.ArrowLeft or
            PhysicalKey.ArrowRight or PhysicalKey.Home or PhysicalKey.End or PhysicalKey.Escape)) return;
        var rows = Rows();
        if (rows.Length == 0) return;
        var index = Array.FindIndex(rows, row => row.Button == Root!.FocusManager.FocusedElement);
        e.PreventDefault();
        e.StopPropagation();
        switch (key)
        {
            case PhysicalKey.Escape: ShowLevel(null); break;
            case PhysicalKey.ArrowLeft:
                if (level.Parent != null) ShowLevel(level.Parent, level.ParentId);
                break;
            case PhysicalKey.ArrowRight:
                if (index >= 0 && rows[index].Item.Id is { } id && level.Branches.Contains(id)) rows[index].Item.OnClick?.Invoke();
                break;
            case PhysicalKey.Home: rows[0].Button.Focus(); break;
            case PhysicalKey.End: rows[^1].Button.Focus(); break;
            case PhysicalKey.ArrowDown: rows[(index + 1) % rows.Length].Button.Focus(); break;
            case PhysicalKey.ArrowUp: rows[(index <= 0 ? rows.Length : index) - 1].Button.Focus(); break;
        }
    }

    private Level ResolveRoot(int revision, ContextMenuTarget? target)
    {
        if (_cachedRoot is not null && _cachedRevision == revision && SameTarget(_cachedTarget, target))
            return _cachedRoot;

        var root = new Level([]);
        if (target is not null)
        {
            foreach (var group in Extensions.Menus.ResolveGroups(target, ArcExtensionHost.Report))
            {
                if (root.Items.Count > 0) root.Items.Add(ArcMenuItem.Separator());
                foreach (var resolved in group)
                    Add(root, resolved.Contribution, resolved.Enabled, 0);
            }

            void Add(Level level, ContextMenuContribution item, bool enabled, int depth)
            {
                var provider = item.SubItemsProvider;
                if (provider != null) level.Branches.Add(item.Id);
                enabled &= provider == null || depth < 6;
                level.Items.Add(new ArcMenuItem(item.Id, item.Label, provider == null ? item.ShortcutText : "›",
                    Danger: item.IsDanger, IsEnabled: enabled, OnClick: () =>
                    {
                        if (!enabled || !IsMounted || Extensions.Revision != revision || !SameTarget(Target, target)) return;
                        if (provider == null)
                        {
                            ContextMenuRegistry.ExecuteSafely(item, target, ArcExtensionHost.Report);
                            return;
                        }
                        // Arc closes the controlled menu before invoking OnClick. Keep its anchor
                        // and replace the rows in the same frame, including a pointer route back.
                        var next = new Level([], level, item.Id);
                        next.Items.Add(new ArcMenuItem("back/" + depth, "返回 · " + item.Label, "←",
                            OnClick: () => ShowLevel(level, item.Id)));
                        next.Items.Add(ArcMenuItem.Separator());
                        try
                        {
                            foreach (var child in provider(target).OrderBy(x => x.Order))
                            {
                                try
                                {
                                    if (child.When?.Invoke(target) != false)
                                        Add(next, child, child.IsEnabled?.Invoke(target) != false, depth + 1);
                                }
                                catch (Exception ex) { ArcExtensionHost.Report(child.Id, ex); }
                            }
                        }
                        catch (Exception ex) { ArcExtensionHost.Report(item.Id, ex); }
                        if (next.Items.Count == 2)
                            next.Items.Add(new ArcMenuItem(Label: "没有可用操作", IsEnabled: false));
                        ShowLevel(next, next.Items.Skip(2).FirstOrDefault(i => i.IsEnabled)?.Id);
                    }));
            }
        }

        _cachedRevision = revision;
        _cachedTarget = target;
        _cachedRoot = root;
        return root;
    }

    protected override Node Build()
    {
        var revision = Extensions.Revision;
        var current = _level.Value;
        var anchor = _anchor.Value;
        // Re-resolve cleanly when menu opens or target/revision changes, keeping streaming renders O(1).
        var root = ResolveRoot(revision, Target);
        if (root.Items.Count == 0) return new Div { Children = Children };
        var items = (current ?? root).Items;
        void Changed(bool open)
        {
            if (open)
            {
                _cachedRoot = null;
                var fresh = ResolveRoot(Extensions.Revision, Target);
                ShowLevel(fresh.Items.Count > 0 ? fresh : null);
            }
            else
            {
                ShowLevel(null);
            }
        }
        if (Target?.Role != "assistant")
            return new ContextMenu { Class = "extension-context", Items = items, Children = Children,
                Open = current != null, OpenChanged = Changed };

        // StreamMark consumes secondary pointer downs. Capture before the markdown surface
        // and anchor the same Arc menu at the pointer without interfering with left selection.
        return new Div
        {
            Style = "position: relative;",
            OnPointerDownCapture = e =>
            {
                if (e.Button != PointerButtons.Right &&
                    !(ArcPlatformShortcuts.IsApplePlatform && e.Button == PointerButtons.Left && (e.Modifiers & KeyModifiers.Control) != 0)) return;
                if (e.CurrentTarget is not { } element) return;
                e.StopPropagation();
                e.PreventDefault();
                var rect = element.GetBoundingClientRect();
                _anchor.Value = FormattableString.Invariant($"left:{e.Position.X - rect.X}px;top:{e.Position.Y - rect.Y}px;");
                _cachedRoot = null;
                var fresh = ResolveRoot(Extensions.Revision, Target);
                if (fresh.Items.Count > 0) ShowLevel(fresh);
            },
            Children = [..Children, new DropdownMenu
            {
                Trigger = new Div { Style = "position:absolute;width:1px;height:1px;pointer-events:none;" + anchor },
                Class = "extension-context", Items = items, Open = current != null, OpenChanged = Changed, SideOffset = 2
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
