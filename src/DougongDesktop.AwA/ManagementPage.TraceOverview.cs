using AwAUI.Platform;
using AwAUI.UI;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    public Action<ManagementPage?>? BindTrace { get; set; }
    private bool _actualDuration;
    private (double Start, double End)? _range;
    private (long Pointer, double Start, double End)? _drag;
    private (TimeSpan Time, AwAUI.Point Point)? _lastClick;
    private readonly HashSet<string> _foldedTurns = [];
    private readonly HashSet<(string Turn, string Id)> _foldedCalls = [], _foldedChildren = [];

    internal bool ClearTraceRange()
    {
        if (_range == null && _drag == null) return false;
        _range = null;
        _drag = null;
        RefreshContent();
        return true;
    }

    private sealed record Band(TrajectoryTurnView Turn, TrajectoryEventRow Row, double Start, double End)
    {
        public int Lane => Row.Kind switch
        {
            TrajectoryEventKind.User => 0,
            TrajectoryEventKind.Reasoning or TrajectoryEventKind.Assistant => 1,
            _ => 2
        };
    }

    private List<Band> Bands(IReadOnlyList<TrajectoryTurnView> turns)
    {
        var bands = new List<Band>();
        double cursor = 0;
        foreach (var turn in turns)
        {
            foreach (var row in turn.Events ?? [])
            {
                var start = Math.Max(0, row.StartSeconds);
                var end = row.EndSeconds is { } finish && finish >= start ? finish : start + TrajectoryProjection.FallbackSpanSeconds;
                bands.Add(_actualDuration
                    ? new(turn, row, cursor + start, cursor + Math.Max(start + .05, end))
                    : new(turn, row, bands.Count, bands.Count + 1));
            }
            cursor += Math.Max(.25, turn.DurationSeconds) + .15;
        }
        return bands;
    }

    private static void Toggle<T>(HashSet<T> folded, T key)
    {
        if (!folded.Add(key)) folded.Remove(key);
    }

    private Node Batch<T>(string name, string css, HashSet<T> folded, IEnumerable<T> keys)
    {
        var targets = keys.Distinct().ToArray();
        var expand = targets.Length > 0 && targets.All(folded.Contains);
        return Btn((expand ? "展开全部" : "折叠全部") + name, () =>
        {
            if (expand) folded.ExceptWith(targets);
            else folded.UnionWith(targets);
            RefreshContent();
        }, css, disabled: targets.Length == 0);
    }

    private bool InRange(Band b) => _range is not { } r || (b.End > r.Start && b.Start < r.End);

    private void Overview(List<Node> content, List<Band> bands, Func<TrajectoryEventRow, bool> match)
    {
        var domain = bands.Count == 0 ? 1 : bands.Max(b => b.End);
        content.Add(Row(Btn(_actualDuration ? "切换为等宽序列" : "切换为实际时长", () =>
        {
            _actualDuration = !_actualDuration;
            _range = null;
            _drag = null;
            RefreshContent();
        }, "trace-scale", _actualDuration),
            Batch("轮次", "trace-fold-turns", _foldedTurns, bands.Select(b => b.Turn.TurnId)),
            Batch("调用", "trace-fold-calls", _foldedCalls, bands.Where(b =>
                b.Row.Kind is TrajectoryEventKind.Tool or TrajectoryEventKind.Waiting && b.Row.ParentId != null)
                .Select(b => (b.Turn.TurnId, b.Row.ParentId!))),
            Batch("子调用", "trace-fold-children", _foldedChildren, bands.Where(b =>
                b.Row.Kind == TrajectoryEventKind.Subtool && b.Row.ParentId != null)
                .Select(b => (b.Turn.TurnId, b.Row.ParentId!)))));
        if (bands.Count == 0) return;
        var track = new Div { Class = "dg-trace-track", Role = Role.Region, AriaLabel = "轨迹时间线总览" };
        static Div Strip(double start, double width, string css) => new()
        {
            Class = css, Style = FormattableString.Invariant($"left:{start * 100:0.######}%;width:{width * 100:0.######}%;")
        };
        foreach (var b in bands)
        {
            var tone = b.Row.Status == TrajectorySpanStatus.Failed ? " trace-error" : "";
            if (!match(b.Row) || !InRange(b)) tone += " trace-dim";
            if (b.Turn.TurnId == _traceTurn && b.Row.Id == _traceEvent) tone += " trace-picked";
            var bar = Strip(b.Start / domain, (b.End - b.Start) / domain, $"trace-band trace-lane-{b.Lane}{tone}");
            bar.Key = (b.Turn.TurnId, b.Row.Id);
            track.Children.Add(bar);
        }
        var range = _drag is { } drag ? (Start: Math.Min(drag.Start, drag.End), End: Math.Max(drag.Start, drag.End)) : _range;
        if (range is { } bounds)
            track.Children.Add(Strip(bounds.Start / domain, (bounds.End - bounds.Start) / domain, "trace-selection"));

        double At(PointerEvent e)
        {
            var rect = e.CurrentTarget!.GetBoundingClientRect();
            return Math.Clamp((e.Position.X - rect.X) / Math.Max(1, rect.Width), 0, 1) * domain;
        }
        track.OnPointerDown = e =>
        {
            if (e.Button != PointerButtons.Left || _drag != null) return;
            e.CurrentTarget!.SetPointerCapture(e.PointerId);
            _drag = (e.PointerId, At(e), At(e));
        };
        track.OnPointerMove = e =>
        {
            if (_drag is not { } start || start.Pointer != e.PointerId) return;
            _drag = (start.Pointer, start.Start, At(e));
            RefreshContent();
        };
        track.OnPointerCancel = e =>
        {
            if (_drag?.Pointer == e.PointerId) { _drag = null; RefreshContent(); }
        };
        track.OnPointerUp = e =>
        {
            var element = e.CurrentTarget!;
            if (element.HasPointerCapture(e.PointerId)) element.ReleasePointerCapture(e.PointerId);
            if (_drag is not { } start || start.Pointer != e.PointerId) return;
            _drag = null;
            var end = At(e);
            var rect = element.GetBoundingClientRect();
            var trackWidth = Math.Max(1, rect.Width);
            var trackHeight = Math.Max(1, rect.Height);
            if (Math.Abs(end - start.Start) * trackWidth / domain >= 4)
            {
                _range = (Math.Min(start.Start, end), Math.Max(start.Start, end));
                _traceTurn = _traceEvent = null;
                _lastClick = null;
            }
            else if (_lastClick is { } last && (e.Timestamp - last.Time).TotalMilliseconds is >= 0 and < 400 &&
                Math.Abs(e.Position.X - last.Point.X) < 4 && Math.Abs(e.Position.Y - last.Point.Y) < 4)
            {
                _range = null;
                _lastClick = null;
            }
            else
            {
                _lastClick = (e.Timestamp, e.Position);
                var lane = Math.Clamp((int)((e.Position.Y - rect.Y) * 3 / trackHeight), 0, 2);
                if (bands.LastOrDefault(b => b.Lane == lane && end >= b.Start &&
                    end <= Math.Max(b.End, b.Start + 3 * domain / trackWidth)) is { } hit)
                {
                    _traceTurn = hit.Turn.TurnId;
                    _traceEvent = hit.Row.Id;
                    if (!InRange(hit)) _range = null;
                    if (!match(hit.Row)) _traceFilter = _traceSearch = "";
                    _foldedTurns.Remove(_traceTurn);
                }
            }
            RefreshContent();
        };
        content.Add(Box("dg-trace-map", Box("dg-trace-labels", Note("输入"), Note("模型"), Note("工具")), track));
        string Label(double a, double b) => _actualDuration ? $"{a:0.###}–{b:0.###} 秒" : $"事件 {(int)a + 1}–{Math.Ceiling(b)}";
        content.Add(range is { } r
            ? Row(Note("选中范围 · " + Label(r.Start, r.End)), Btn("恢复全部范围", () => ClearTraceRange(), "trace-reset"))
            : Note(Label(0, domain) + " · 点击查看详情，拖动框选，双击复位"));
    }
}
