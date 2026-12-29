using AwA.Arc;
using AwAUI.Controls.Primitives;
using AwAUI.UI;
using DougongDesktop.Presentation;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

/// <summary>Overlay the message viewport without changing line wrapping when a turn starts.</summary>
public sealed class ConversationTurnRail : Component
{
    public ConversationSession Session { get; set; } = null!;
    public Ref<Element> History { get; set; } = null!;
    public Action<string> Jump { get; set; } = null!;
    public int First { get; set; }
    public int Revision { get; set; }

    private readonly State<bool> _wide = new(false);
    private readonly State<string> _active = new("");
    private readonly List<(string Turn, int First, string? Prompt)> _marks = [];
    private int _scanned;
    private UIHost? _host;

    protected override bool PropsEqual(Component other) => other is ConversationTurnRail next &&
        Session == next.Session && Revision == next.Revision && First == next.First;

    protected override void AdoptProps(Component other)
    {
        var next = (ConversationTurnRail)other;
        if (Session != next.Session || Revision != next.Revision) _scanned = 0;
        Session = next.Session;
        History = next.History;
        Jump = next.Jump;
        First = next.First;
        Revision = next.Revision;
    }

    protected override void OnMount()
    {
        _host = Root?.Host;
        if (_host is not null) _host.FrameCompleted += Measure;
    }

    protected override void OnUnmount()
    {
        if (_host is not null)
        {
            _host.FrameCompleted -= Measure;
            _host = null;
        }
    }

    private void Measure(UIHost host)
    {
        if (History.Current is not { } history) return;
        var wide = history.GetBoundingClientRect().Width > TurnRail.HideBelowWidth;
        if (_wide.Peek() != wide) _wide.Value = wide;
        if (!wide || Session.Items.Count == 0) return;
        int index = Session.Reading is { } pos ? Session.IndexOf(pos.ItemId) : -1;
        var active = Session.Items[index >= 0 ? index : Session.Items.Count - 1].TurnId;
        if (_active.Peek() != active) _active.Value = active;
    }

    protected override Node Build()
    {
        if (!_wide.Value) return new Fragment();
        var rows = Session.Items;
        if (_scanned == 0) _marks.Clear();
        for (; _scanned < rows.Count; _scanned++)
        {
            var row = rows[_scanned];
            if (_marks.Count == 0 || _marks[^1].Turn != row.TurnId)
                _marks.Add((row.TurnId, _scanned, null));
            if (_marks[^1].Prompt == null && row.Item is UserMessageItem user)
            {
                var text = user.Text.Trim().ReplaceLineEndings(" ");
                _marks[^1] = (row.TurnId, _marks[^1].First, text.Length > 110 ? text[..110] + "…" : text);
            }
        }
        if (_marks.Count < 2) return new Fragment();
        var railWidth = Math.Max(20, TurnRail.RailWidth);
        var markHeight = Math.Max(14, TurnRail.TurnSpacing);
        var rail = new Div
        {
            Id = "turn-rail", Class = "dg-turn-rail", Role = Role.Navigation, AriaLabel = "轮次导航",
            Style = FormattableString.Invariant($"width:{railWidth}px;")
        };
        var list = new Div { Class = "dg-turn-rail-list" };
        rail.Children.Add(list);
        for (int i = 0; i < _marks.Count; i++)
        {
            var (turn, first, prompt) = _marks[i];
            var id = rows[first].Item.Id;
            var state = turn == _active.Value ? TurnMarkState.Active :
                first < First ? TurnMarkState.Unloaded : TurnMarkState.Resting;
            string label = $"第 {i + 1} 轮 · " + (state switch
            {
                TurnMarkState.Active => "当前所在",
                TurnMarkState.Unloaded => "加载并跳转",
                _ => "跳转"
            });
            if (!string.IsNullOrWhiteSpace(prompt)) label += " · " + prompt;
            var mark = new AwAUI.UI.Button
            {
                Key = turn, Class = "dg-turn-mark", AriaLabel = label,
                Style = FormattableString.Invariant($"width:{railWidth}px;height:{markHeight}px;"),
                OnClick = _ => Jump(id),
                Children = [new Div
                {
                    Class = "dg-turn-mark-bar",
                    Style = FormattableString.Invariant($"width:{TurnRail.MarkWidth * TurnRail.ScaleFor(state)}px;height:{TurnRail.MarkHeight}px;")
                }]
            };
            mark.Attributes["data-turn-id"] = turn;
            mark.Attributes["data-mark"] = state.ToString();
            list.Children.Add(new Tooltip { Key = turn, Content = label, Side = Side.Left, Children = [mark] });
        }
        return rail;
    }
}
