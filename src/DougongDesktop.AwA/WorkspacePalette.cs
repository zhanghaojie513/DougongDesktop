using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;
using Button = AwA.Arc.Button;
using Input = AwA.Arc.Input;

namespace DougongDesktop.AwAFrontend;

public sealed record PaletteEntry(string Label, string Group, string Keywords, Action Run, string? Hint = null);

public sealed partial class WorkspacePalette : Component
{
    public IEnumerable<PaletteEntry> Entries { get; set; } = [];
    public Action Close { get; set; } = null!;
    public Action RestoreFocus { get; set; } = null!;
    private readonly State<string> _query = new("");
    private readonly State<int> _index = new(0);
    private readonly Ref<Element> _input = new();
    private readonly Ref<Element> _selected = new();
    private const int PageSize = 7;
    private bool _closed;

    protected override void OnMount() => Root!.Input.PreviewKeyDown += Navigate;
    protected override void OnUnmount()
    {
        Root!.Input.PreviewKeyDown -= Navigate;
        RestoreFocus();
    }

    private PaletteEntry[] Matches()
    {
        var words = _query.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Entries.Where(entry => words.All(word =>
            $"{entry.Label} {entry.Group} {entry.Keywords}".Contains(word, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    private void Select(int index)
    {
        _index.Value = index;
        Root?.RequestAfterLayout(() =>
        {
            if (IsMounted && _selected.Current is { } row)
                _ = row.GetScrollContainer()?.ScrollIntoView(row);
        });
    }

    private void Search(string text) { _query.Value = text; Select(0); }

    private static AwAUI.UI.Icon Symbol(AwAUI.Svg.SvgDocument icon) =>
        new() { Document = icon, Size = DesktopIcons.ActionSize };

    private static NodeList Option(PaletteEntry entry)
    {
        var icon = entry.Group switch
        {
            "会话" or "切换会话" => DesktopIcons.MessageSquare,
            "工作区" => DesktopIcons.Folder,
            "设置" => DesktopIcons.Settings,
            "视图" => DesktopIcons.PanelLeft,
            "外观" => DesktopIcons.Palette,
            _ => DesktopIcons.ChevronRight
        };
        var nodes = new NodeList
        {
            Symbol(icon),
            new Div { Class = "palette-label", Children = [new Text(entry.Label)] },
            new Div { Class = "palette-category", Children = [new Text(entry.Group)] }
        };
        if (!string.IsNullOrEmpty(entry.Hint))
            nodes.Add(new Div { Class = "palette-key", Children = [new Text(entry.Hint)] });
        return nodes;
    }
    private void Finish(PaletteEntry? entry = null)
    {
        if (_closed) return;
        _closed = true;
        Close();
        entry?.Run();
    }

    private void Navigate(KeyEvent e)
    {
        if (_closed || e.DefaultPrevented || e.Modifiers != KeyModifiers.None) return;
        if (Root?.FocusManager.FocusedElement is InputElement { IsComposing: true }) return;
        if (e.PhysicalKey is not (PhysicalKey.ArrowUp or PhysicalKey.ArrowDown or PhysicalKey.PageUp or PhysicalKey.PageDown)) return;
        var count = Matches().Length;
        if (count > 0)
        {
            var current = Math.Min(_index.Peek(), count - 1);
            var first = current / PageSize * PageSize;
            var next = e.PhysicalKey switch
            {
                PhysicalKey.PageUp => first > 0 ? first - PageSize : current,
                PhysicalKey.PageDown => first + PageSize < count ? first + PageSize : current,
                PhysicalKey.ArrowUp => (current + count - 1) % count,
                _ => (current + 1) % count
            };
            if (next != current) Select(next);
        }
        _input.Current?.Focus();
        e.PreventDefault();
        e.StopPropagation();
    }

    protected override Node Build()
    {
        var matches = Matches();
        var active = Math.Min(_index.Value, matches.Length - 1);
        var first = Math.Max(0, active) / PageSize * PageSize;
        var rows = new NodeList();
        if (matches.Length == 0) rows.Add(new Text("没有匹配的命令，请尝试会话标题或设置"));
        for (int i = first; i < Math.Min(first + PageSize, matches.Length); i++)
        {
            var entry = matches[i];
            rows.Add(new Button
            {
                Ref = i == active ? _selected : null,
                Key = $"{entry.Group}:{entry.Label}:{i}",
                Class = i == active ? "palette-row palette-current" : "palette-row",
                Variant = ButtonVariant.Ghost,
                OnClick = _ => Finish(entry),
                Rest = new AttributeDictionary
                {
                    ["id"] = $"palette-option-{i}",
                    ["role"] = "option",
                    ["title"] = entry.Label,
                    ["aria-selected"] = i == active ? "true" : "false"
                },
                Children = Option(entry)
            });
        }
        var queryRest = new AttributeDictionary
        {
            ["aria-label"] = "搜索命令、工作区或会话",
            ["aria-controls"] = "palette-results"
        };
        if (active >= 0) queryRest["aria-activedescendant"] = $"palette-option-{active}";
        return new Dialog
        {
            Open = true, OpenChanged = open => { if (!open) Finish(); },
            Children = [new DialogContent
            {
                CloseLabel = "关闭命令面板", Class = "dg-dialog workspace-palette",
                OnEscapeKeyDown = e =>
                {
                    if (_query.Peek().Length == 0) return;
                    e.PreventDefault();
                    Search("");
                    _input.Current?.Focus();
                },
                Children =
                [
                    new DialogTitle { Children = [new Text("命令面板")] },
                    new Input
                    {
                        Id = "palette-query", Ref = _input, Leading = Symbol(DesktopIcons.Search),
                        Rest = queryRest,
                        Value = _query.Value, ValueChanged = Search,
                        Placeholder = "搜索命令、工作区或会话",
                        OnSubmit = _ => { if (active >= 0) Finish(matches[active]); }
                    },
                    new Div { Id = "palette-results", Class = "palette-results", Role = Role.ListBox, AriaLabel = "匹配结果", Children = rows },
                    new Div { Class = "palette-footer", Children =
                    [
                        new Text($"↑ ↓ 选择   ↵ 执行   Esc 返回   {active + 1}/{matches.Length}"),
                        new Button { Disabled = first == 0, Variant = ButtonVariant.Ghost,
                            OnClick = _ => Select(first - PageSize), Children = [new Text("上一页")] },
                        new Button { Disabled = first + PageSize >= matches.Length, Variant = ButtonVariant.Ghost,
                            OnClick = _ => Select(first + PageSize), Children = [new Text("下一页")] }
                    ] }
                ]
            }]
        };
    }
}
