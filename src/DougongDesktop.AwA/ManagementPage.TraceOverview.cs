using System.Globalization;
using AwA.Arc;
using AwAUI.Platform;
using AwAUI.Svg;
using AwAUI.UI;
using DougongDesktop.Ui.Core;
using Button = AwA.Arc.Button;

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

    private Node TraceBatchFold<T>(string name, string css, HashSet<T> folded, IEnumerable<T> keys)
    {
        var targets = keys.Distinct().ToArray();
        var expand = targets.Length > 0 && targets.All(folded.Contains);
        var label = (expand ? "展开全部" : "折叠全部") + name;
        return TraceIconBtn(
            expand ? DesktopIcons.Maximize2 : DesktopIcons.Minimize2,
            label,
            () =>
            {
                if (expand) folded.ExceptWith(targets);
                else folded.UnionWith(targets);
                RefreshContent();
            },
            css,
            disabled: targets.Length == 0,
            ghost: true,
            ariaLabel: label);
    }

    private bool InRange(Band b) => _range is not { } r || (b.End > r.Start && b.Start < r.End);

    private static string TraceFormatSeconds(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) seconds = 0;
        if (seconds < 1.0)
            return $"{Math.Round(seconds * 1000).ToString("0", CultureInfo.InvariantCulture)} ms";
        if (seconds < 60.0)
            return $"{seconds.ToString("0.00", CultureInfo.InvariantCulture)}s";
        var mins = (int)(seconds / 60.0);
        var rem = seconds - mins * 60.0;
        return $"{mins}m {rem.ToString("00.0", CultureInfo.InvariantCulture)}s";
    }

    private static string TraceFormatRange(double start, double end, bool actualDuration) =>
        actualDuration
            ? $"{TraceFormatSeconds(start)} – {TraceFormatSeconds(end)}"
            : $"事件 {(int)Math.Floor(start) + 1}–{Math.Max(1, (int)Math.Ceiling(end))}";

    private static Badge TraceBadge(string text, BadgeVariant variant = BadgeVariant.Secondary, bool showDot = false) =>
        new() { Variant = variant, ShowDot = showDot, Children = [new Text(text)] };

    private static Button TraceIconBtn(
        SvgDocument icon,
        string text,
        Action action,
        string css = "",
        bool primary = false,
        bool disabled = false,
        bool ghost = false,
        bool? pressed = null,
        string? ariaLabel = null)
    {
        AttributeDictionary? rest = null;
        if (pressed is { } isPressed || ariaLabel is not null)
        {
            rest = new AttributeDictionary();
            if (pressed is { } p) rest["aria-pressed"] = p ? "true" : "false";
            if (ariaLabel is not null) rest["aria-label"] = ariaLabel;
        }
        return new Button
        {
            Class = css,
            Variant = primary ? ButtonVariant.Primary : ghost ? ButtonVariant.Ghost : ButtonVariant.Secondary,
            Disabled = disabled,
            Rest = rest,
            Children = [new Icon { Document = icon, Size = DesktopIcons.HintSize }, new Text(text)],
            OnClick = _ => action()
        };
    }

    private static Div TraceDot(string colorToken) =>
        new()
        {
            Style = $"width:6px;height:6px;border-radius:var(--arc-radius-pill);background-color:{colorToken};flex-shrink:0;"
        };

    private static Div TraceLaneLabel(string label, string colorToken, int count) =>
        new()
        {
            Style = "display:flex;align-items:center;justify-content:space-between;gap:var(--dg-space-1);white-space:nowrap;font-size:var(--arc-type-xs);color:var(--dg-muted);",
            Children =
            [
                new Div
                {
                    Style = "display:flex;align-items:center;gap:var(--dg-space-1);",
                    Children = [TraceDot(colorToken), new Text(label)]
                },
                new Div
                {
                    Style = "font-family:var(--dg-font-mono);color:var(--dg-muted);",
                    Children = [new Text(count.ToString(CultureInfo.InvariantCulture))]
                }
            ]
        };

    private static Div TraceMetaPill(string text, bool mono = false, string? toneColor = null) =>
        new()
        {
            Style = (mono ? "font-family:var(--dg-font-mono);" : "")
                + $"font-size:var(--arc-type-xs);color:{toneColor ?? "var(--dg-muted)"};background-color:var(--dg-subtle);"
                + "padding:2px var(--dg-space-2);border-radius:var(--dg-space-1);white-space:nowrap;max-width:100%;",
            Children = [new Text(text)]
        };

    private void Overview(List<Node> content, List<Band> bands, Func<TrajectoryEventRow, bool> match, params Node[] leadingControls)
    {
        var domain = bands.Count == 0 ? 1 : Math.Max(0.05, bands.Max(b => b.End));
        var distinctTurns = bands.Select(b => b.Turn).DistinctBy(t => t.TurnId).ToArray();
        var turnCount = distinctTurns.Length;
        var totalDuration = distinctTurns.Sum(t => Math.Max(0, t.DurationSeconds));
        var lane0Count = bands.Count(b => b.Lane == 0);
        var lane1Count = bands.Count(b => b.Lane == 1);
        var lane2Count = bands.Count(b => b.Lane == 2);
        var failedCount = bands.Count(b => b.Row.Status == TrajectorySpanStatus.Failed);
        var runningCount = bands.Count(b => b.Row.IsRunning);

        var summaryMeta = new List<Node>
        {
            TraceMetaPill($"{turnCount} 轮 · {bands.Count} 事件 · {TraceFormatSeconds(totalDuration)}", mono: true)
        };
        if (failedCount > 0)
            summaryMeta.Add(TraceBadge($"失败 {failedCount}", BadgeVariant.Danger, showDot: true));
        if (runningCount > 0)
            summaryMeta.Add(TraceBadge($"运行中 {runningCount}", BadgeVariant.Success, showDot: true));

        var scaleButton = TraceIconBtn(
            DesktopIcons.Gauge,
            _actualDuration ? "切换为等宽序列" : "切换为实际时长",
            () =>
            {
                _actualDuration = !_actualDuration;
                _range = null;
                _drag = null;
                RefreshContent();
            },
            "trace-scale",
            ghost: !_actualDuration,
            pressed: _actualDuration);

        var foldControls = new Div
        {
            Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-1);",
            Children =
            [
                TraceBatchFold("轮次", "trace-fold-turns", _foldedTurns, bands.Select(b => b.Turn.TurnId)),
                TraceBatchFold("调用", "trace-fold-calls", _foldedCalls, bands.Where(b =>
                    b.Row.Kind is TrajectoryEventKind.Tool or TrajectoryEventKind.Waiting && b.Row.ParentId != null)
                    .Select(b => (b.Turn.TurnId, b.Row.ParentId!))),
                TraceBatchFold("子调用", "trace-fold-children", _foldedChildren, bands.Where(b =>
                    b.Row.Kind == TrajectoryEventKind.Subtool && b.Row.ParentId != null)
                    .Select(b => (b.Turn.TurnId, b.Row.ParentId!)))
            ]
        };

        var toolbar = new Div
        {
            Style = "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);",
            Children =
            [
                new Div
                {
                    Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-1);min-width:0;",
                    Children = [scaleButton, foldControls]
                },
                new Div
                {
                    Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-1);flex-shrink:0;",
                    Children = [.. summaryMeta]
                }
            ]
        };

        var panelNodes = new List<Node>(leadingControls);
        if (bands.Count == 0)
        {
            panelNodes.Add(toolbar);
            content.Add(Box("dg-admin-item", [.. panelNodes]));
            return;
        }

        var track = new Div { Class = "dg-trace-track", Role = Role.Region, AriaLabel = "轨迹时间线总览" };
        // Subtle lane divider hairlines matching the 3 swimlanes (pointer-events disabled).
        track.Children.Add(new Div
        {
            Style = "position:absolute;left:0;right:0;top:33.333%;height:1px;background-color:var(--dg-border);opacity:0.55;pointer-events:none;"
        });
        track.Children.Add(new Div
        {
            Style = "position:absolute;left:0;right:0;top:66.667%;height:1px;background-color:var(--dg-border);opacity:0.55;pointer-events:none;"
        });

        // Subtle turn boundary markers inside the track.
        string? prevTurnId = null;
        foreach (var b in bands)
        {
            if (prevTurnId is not null && b.Turn.TurnId != prevTurnId)
            {
                var pos = Math.Clamp(b.Start / domain, 0, 1) * 100;
                track.Children.Add(new Div
                {
                    Style = FormattableString.Invariant(
                        $"position:absolute;top:0;bottom:0;left:{pos:0.######}%;width:1px;background-color:var(--dg-border);opacity:0.85;pointer-events:none;")
                });
            }
            prevTurnId = b.Turn.TurnId;
        }

        static Div Strip(double start, double width, string css) => new()
        {
            Class = css,
            Style = FormattableString.Invariant($"left:{start * 100:0.######}%;width:{width * 100:0.######}%;")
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

        var range = _drag is { } drag
            ? (Start: Math.Min(drag.Start, drag.End), End: Math.Max(drag.Start, drag.End))
            : _range;
        if (range is { } bounds)
        {
            var leftRatio = Math.Clamp(bounds.Start / domain, 0, 1);
            var widthRatio = Math.Clamp((bounds.End - bounds.Start) / domain, 0, 1 - leftRatio);
            var rightRatio = Math.Clamp(1 - leftRatio - widthRatio, 0, 1);
            track.Children.Add(Strip(leftRatio, widthRatio, "trace-selection"));
            track.Children.Add(new Div
            {
                Style = FormattableString.Invariant(
                    $"position:absolute;top:0;bottom:0;left:{leftRatio * 100:0.######}%;width:2px;background-color:var(--dg-selected);pointer-events:none;")
            });
            track.Children.Add(new Div
            {
                Style = FormattableString.Invariant(
                    $"position:absolute;top:0;bottom:0;right:{rightRatio * 100:0.######}%;width:2px;background-color:var(--dg-selected);pointer-events:none;")
            });
        }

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
                    if (!InRange(hit)) _range = null;
                    if (!match(hit.Row)) _traceFilter = _traceSearch = "";
                    _foldedTurns.Remove(hit.Turn.TurnId);
                    SelectTraceEvent(hit.Turn.TurnId, hit.Row.Id);
                    return;
                }
            }
            RefreshContent();
        };

        var labels = new Div
        {
            Class = "dg-trace-labels",
            Style = "width:64px;flex-shrink:0;border-right:1px solid var(--dg-border);padding-right:var(--dg-space-2);",
            Children =
            [
                TraceLaneLabel("输入", "var(--arc-success)", lane0Count),
                TraceLaneLabel("模型", "var(--dg-selected)", lane1Count),
                TraceLaneLabel("工具", "var(--arc-warning)", lane2Count)
            ]
        };

        var startTick = _actualDuration ? "0 ms" : "#1";
        var midTick = _actualDuration
            ? TraceFormatSeconds(domain / 2.0)
            : $"#{Math.Max(1, (int)Math.Ceiling(domain / 2.0))}";
        var endTick = _actualDuration
            ? TraceFormatSeconds(domain)
            : $"#{Math.Max(1, (int)Math.Ceiling(domain))}";

        var tickBar = new Div
        {
            Style = "display:flex;align-items:center;gap:var(--dg-space-3);font-family:var(--dg-font-mono);font-size:var(--arc-type-xs);color:var(--dg-muted);",
            Children =
            [
                new Div { Style = "width:64px;flex-shrink:0;" },
                new Div
                {
                    Style = "flex:1;min-width:0;display:flex;align-items:center;justify-content:space-between;gap:var(--dg-space-2);",
                    Children = [new Text(startTick), new Text(midTick), new Text(endTick)]
                }
            ]
        };

        panelNodes.Add(new Div
        {
            Style = "display:flex;flex-direction:column;gap:2px;padding:var(--dg-space-1) var(--dg-space-2);"
                + "border:1px solid var(--dg-border);border-radius:var(--dg-radius-control);background-color:var(--dg-background);",
            Children = [Box("dg-trace-map", labels, track), tickBar]
        });

        if (range is { } activeRange)
        {
            var hitCount = bands.Count(b => b.End > activeRange.Start && b.Start < activeRange.End);
            panelNodes.Add(new Div
            {
                Style = "display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:var(--dg-space-2);"
                    + "padding:var(--dg-space-1) var(--dg-space-3);border-radius:var(--dg-radius-control);"
                    + "background-color:var(--dg-bubble);border:1px solid var(--dg-border);",
                Children =
                [
                    new Div
                    {
                        Style = "display:flex;align-items:center;flex-wrap:wrap;gap:var(--dg-space-2);min-width:0;",
                        Children =
                        [
                            new Icon { Document = DesktopIcons.SlidersHorizontal, Size = DesktopIcons.HintSize },
                            new Div
                            {
                                Style = "font-size:var(--arc-type-sm);color:var(--dg-foreground);overflow-wrap:anywhere;",
                                Children = [new Text("选中范围 · " + TraceFormatRange(activeRange.Start, activeRange.End, _actualDuration))]
                            },
                            TraceBadge($"命中 {hitCount} / {bands.Count}")
                        ]
                    },
                    TraceIconBtn(DesktopIcons.X, "恢复全部范围", () => ClearTraceRange(), "trace-reset", ghost: true)
                ]
            });
        }

        panelNodes.Add(toolbar);
        content.Add(Box("dg-admin-item", [.. panelNodes]));
    }
}
