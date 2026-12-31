using System.Text.Json;
using AwA.Arc;
using AwAUI.Svg;
using AwAUI.UI;
using DougongDesktop.Presentation;
using Button = AwA.Arc.Button;

namespace DougongDesktop.AwAFrontend;

/// <summary>Native snapshot summary alongside the plugin's optional client view.</summary>
public sealed partial class DshContextView : Component
{
    private const string Route = "/api/dsh-context/snapshot";
    public required ConversationWorkspace Model { get; init; }
    public required DshBundleInfo Bundle { get; init; }
    public bool Overview { get; init; }
    public DshSlotView? Client { get; set; }
    private readonly State<int> _revision = new(0);
    private ConversationSession? _session;
    private UsageReportedEvent? _usage;
    private string? _workspace;
    private bool _running, _connected, _queued;
    private string? _pending;
    private string? _error;
    private string? _previewId;
    private readonly Dictionary<string, Stat> _stats = new(StringComparer.Ordinal);
    private sealed record Stat(long? Turns, long? Steps, long? Tokens)
    {
        public override string ToString() =>
            $"{Turns?.ToString() ?? "—"} 轮 · {Steps?.ToString() ?? "—"} 步 · {Tokens?.ToString() ?? "—"} tokens";
    }

    protected override void OnMount()
    {
        _previewId = PreviewId;
        Model.ManagementReply += Receive;
        Model.Changed += Changed;
        Changed();
    }

    protected override void OnUnmount()
    {
        Model.ManagementReply -= Receive;
        Model.Changed -= Changed;
        _pending = null;
    }

    protected override bool PropsEqual(Component other) => other is DshContextView view &&
        ReferenceEquals(view.Model, Model) && view.Bundle == Bundle && view.Overview == Overview &&
        view.Client?.SessionId == Client?.SessionId && view.PreviewId == PreviewId && view.Locate == Locate;

    protected override void AdoptProps(Component other)
    {
        var next = (DshContextView)other;
        Client = next.Client;
        if (PreviewId != next.PreviewId) _previewId = next.PreviewId;
        PreviewId = next.PreviewId;
        Locate = next.Locate;
    }

    private void Refresh() => _revision.Value = _revision.Peek() + 1;

    private void Changed()
    {
        var active = Model.Current;
        var switched = active != _session || _workspace != Model.Workspace || _connected != Model.Connected;
        var updated = !ReferenceEquals(_usage, active?.Usage) || (_running && active?.Running == false);
        if (switched)
        {
            _pending = null;
            _queued = false;
            _error = null;
            if (_workspace != Model.Workspace) _stats.Clear();
            if (_session != null) _previewId = null;
            _limit = PageSize;
        }
        _session = active;
        _workspace = Model.Workspace;
        _connected = Model.Connected;
        _running = active?.Running == true;
        _usage = active?.Usage;
        if (switched || updated)
        {
            if (_pending == null) Fetch();
            else _queued = true;
        }
        Refresh();
    }

    private void Fetch()
    {
        if (_pending != null || !Model.Connected) return;
        _error = null;
        _pending = Guid.NewGuid().ToString("N");
        Refresh();
        Model.RequestManagement(new InvokeDshRouteCommand
        {
            RequestId = _pending, RoutePath = Route, HttpMethod = "POST", BodyJson = "{}"
        });
    }

    private void Receive(ServerEvent message)
    {
        if (_pending == null || message.RequestId != _pending) return;
        switch (message)
        {
            case CommandFailedEvent failure: _error = failure.Message; break;
            case DshRouteResponseEvent reply:
                if (reply.RoutePath != Route) _error = "插件返回了不同的路由。";
                else if (!reply.Ok || reply.Status is < 200 or >= 300) _error = reply.Error ?? $"HTTP {reply.Status}";
                else
                {
                    try { Parse(reply.BodyJson); }
                    catch (JsonException) { _error = "上下文快照格式无效。"; }
                }
                break;
            default: return;
        }
        _pending = null;
        if (_queued)
        {
            _queued = false;
            Fetch();
        }
        Refresh();
    }

    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var child) ? child : default;

    private static long? Number(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n) && n >= 0 ? n : null;

    private void Parse(string? body)
    {
        using var document = JsonDocument.Parse(body ?? "");
        var sessions = Property(document.RootElement, "value");
        if (sessions.ValueKind != JsonValueKind.Object) throw new JsonException();
        _stats.Clear();
        foreach (var session in sessions.EnumerateObject())
        {
            var timeline = Property(session.Value, "contextTimeline");
            if (timeline.ValueKind != JsonValueKind.Object) continue;
            var counts = Property(timeline, "counts");
            _stats[session.Name] = new(Number(Property(counts, "turns")), Number(Property(counts, "steps")),
                Number(Property(Property(timeline, "current"), "total")));
        }
    }

    private static Badge CtxBadge(string text, BadgeVariant variant = BadgeVariant.Secondary, bool showDot = false) =>
        new() { Variant = variant, ShowDot = showDot, Children = [new Text(text)] };

    private static Div SectionNote(string text) =>
        new() { Class = "dg-admin-note", Children = [new Text(text)] };

    private static Div MonoValue(string text, bool secondary = false) =>
        new()
        {
            Style = secondary
                ? "font-family:var(--dg-font-mono);font-size:var(--arc-type-xs);color:var(--arc-text-secondary);overflow-wrap:anywhere;min-width:0;"
                : "font-family:var(--dg-font-mono);font-size:var(--arc-type-xs);color:var(--dg-foreground);overflow-wrap:anywhere;min-width:0;",
            Children = [new Text(text)]
        };

    private static Div KpiGrid(params Node[] tiles) =>
        new()
        {
            Style = "display:flex;flex-wrap:wrap;gap:var(--dg-space-2);width:100%;min-width:0;",
            Children = [.. tiles]
        };

    private static Div CtxSection(params Node[] children) =>
        new()
        {
            Style = "display:flex;flex-direction:column;gap:var(--dg-space-2);padding:var(--dg-space-3);border:1px solid var(--dg-border);border-radius:var(--dg-radius-control);background-color:var(--dg-surface);min-width:0;width:100%;",
            Children = [.. children]
        };

    private static Div KpiTile(string label, string value, string? hint = null, SvgDocument? icon = null)
    {
        var labelRow = new List<Node>();
        if (icon is not null)
            labelRow.Add(new Icon { Document = icon, Size = DesktopIcons.HintSize });
        labelRow.Add(new Div
        {
            Style = "font-size:var(--arc-type-xs);color:var(--dg-muted);overflow-wrap:anywhere;min-width:0;",
            Children = [new Text(label)]
        });

        var children = new List<Node>
        {
            new Div { Class = "dg-plugin-row", Children = [.. labelRow] },
            new Div
            {
                Style = "font-size:var(--arc-type-xs);font-weight:600;font-family:var(--dg-font-mono);color:var(--dg-foreground);overflow-wrap:anywhere;min-width:0;",
                Children = [new Text(value)]
            }
        };
        if (!string.IsNullOrWhiteSpace(hint))
        {
            children.Add(new Div
            {
                Style = "font-size:var(--arc-type-xs);color:var(--arc-text-secondary);overflow-wrap:anywhere;min-width:0;",
                Children = [new Text(hint)]
            });
        }
        return new Div
        {
            Style = "flex:1 1 148px;min-width:0;display:flex;flex-direction:column;gap:var(--dg-space-1);padding:var(--dg-space-2) var(--dg-space-3);border:1px solid var(--dg-border);border-radius:var(--dg-radius-control);background-color:var(--dg-background);",
            Children = [.. children]
        };
    }

    protected override Node Build()
    {
        _ = _revision.Value;
        var refresh = new Button
        {
            Class = "context-refresh",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            IsLoading = _pending != null,
            Disabled = _pending != null || !Model.Connected,
            Rest = new AttributeDictionary { ["aria-label"] = _error == null ? "刷新上下文快照" : "重试上下文快照" },
            OnClick = _ => Fetch(),
            Children =
            [
                new Icon { Document = DesktopIcons.RefreshCw, Size = DesktopIcons.HintSize },
                new Text(_error == null ? "刷新快照" : "重试快照")
            ]
        };

        var bundleTag = string.IsNullOrWhiteSpace(Bundle.Version) ? Bundle.Name : $"{Bundle.Name} {Bundle.Version}";
        var statusBadge = _pending != null
            ? CtxBadge("同步中", BadgeVariant.Accent, showDot: true)
            : !Model.Connected
                ? CtxBadge("离线", BadgeVariant.Warning, showDot: true)
                : _error != null
                    ? CtxBadge("异常", BadgeVariant.Danger, showDot: true)
                    : CtxBadge("实时在线", BadgeVariant.Success, showDot: true);

        var headerLeft = new Div
        {
            Class = "dg-plugin-row",
            Style = "min-width:0;",
            Children =
            [
                new Icon { Document = DesktopIcons.Activity, Size = DesktopIcons.ActionSize },
                new Div
                {
                    Style = "font-size:var(--arc-type-base);font-weight:600;color:var(--dg-foreground);",
                    Role = Role.Heading,
                    Children = [new Text("上下文洞察")]
                },
                CtxBadge(bundleTag),
                statusBadge,
                new Div
                {
                    Style = "font-size:var(--arc-type-xs);color:var(--dg-muted);overflow-wrap:anywhere;min-width:0;",
                    Children = [new Text($"{Bundle.ProjectionCount} 个投影 · {Bundle.RouteCount} 个接口")]
                }
            ]
        };

        var headerNodes = new List<Node>
        {
            new Div { Class = "dg-plugin-split", Children = [headerLeft, refresh] }
        };

        if (_pending != null)
        {
            headerNodes.Add(new StatusDot
            {
                Tone = StatusDotTone.Info,
                Pulse = true,
                ShowLabel = true,
                Label = "正在读取上下文快照…",
                Size = StatusDotSize.Sm
            });
        }
        else if (!Model.Connected)
        {
            headerNodes.Add(new Alert
            {
                Tone = AlertTone.Warning,
                Description = "引擎离线，快照暂停更新"
            });
        }
        else if (_error != null)
        {
            headerNodes.Add(new Alert
            {
                Tone = AlertTone.Danger,
                Description = "快照读取失败 · " + _error
            });
        }

        var hasSnapshotView = _stats.Count != 0 || (_pending == null && _error == null && Model.Connected);
        if (hasSnapshotView)
        {
            if (_pending != null || _error != null || !Model.Connected)
            {
                headerNodes.Add(new Div
                {
                    Class = "dg-plugin-row",
                    Children = [CtxBadge("上次成功快照", BadgeVariant.Warning), SectionNote("恢复连接或刷新后将自动更新")]
                });
            }
            if (Model.Current is { } active)
            {
                var activeStat = _stats.GetValueOrDefault(active.Id);
                headerNodes.Add(new Div
                {
                    Class = "dg-plugin-split",
                    Style = "padding:var(--dg-space-2) var(--dg-space-3);border:1px solid var(--dg-border);border-radius:var(--dg-radius-control);background-color:var(--dg-background);",
                    Children =
                    [
                        new Div
                        {
                            Class = "dg-plugin-row",
                            Style = "flex:1 1 160px;min-width:0;",
                            Children =
                            [
                                new Icon { Document = DesktopIcons.MessageSquare, Size = DesktopIcons.HintSize },
                                new Div
                                {
                                    Style = "font-size:var(--arc-type-xs);font-weight:600;color:var(--dg-foreground);overflow-wrap:anywhere;min-width:0;",
                                    Children = [new Text($"当前会话 · {active.Title} · {activeStat?.ToString() ?? "暂无快照"}")]
                                }
                            ]
                        },
                        CtxBadge(activeStat != null ? "已投影" : "待同步", activeStat != null ? BadgeVariant.Success : BadgeVariant.Secondary)
                    ]
                });
            }
        }

        var nodes = new List<Node> { CtxSection([.. headerNodes]) };

        if (Overview && hasSnapshotView)
        {
            var totals = _stats.Values;
            var totalTurns = totals.Sum(s => (decimal)(s.Turns ?? 0));
            var totalTokens = totals.Sum(s => (decimal)(s.Tokens ?? 0));
            var overviewBody = new List<Node>
            {
                new Div
                {
                    Class = "dg-plugin-split",
                    Children =
                    [
                        new Div
                        {
                            Class = "dg-plugin-row",
                            Style = "min-width:0;",
                            Children =
                            [
                                new Icon { Document = DesktopIcons.Database, Size = DesktopIcons.HintSize },
                                MonoValue($"覆盖 {_stats.Count} 个会话 · 累计 {totalTurns} 轮 · {totalTokens} tokens")
                            ]
                        },
                        CtxBadge($"共 {Model.Sessions.Count} 个会话")
                    ]
                }
            };

            if (Model.Sessions.Count == 0)
            {
                overviewBody.Add(new EmptyState
                {
                    Icon = DesktopIcons.MessageSquare,
                    Title = "当前工作区暂无会话",
                    Description = "新建一次对话后即可在此查看跨会话上下文快照。"
                });
            }
            else
            {
                var rows = new List<Node>();
                foreach (var session in Model.Sessions)
                {
                    var isCurrent = Model.Current?.Id == session.Id;
                    var stat = _stats.GetValueOrDefault(session.Id);
                    var leftChildren = new List<Node>
                    {
                        new Button
                        {
                            Key = $"open:{session.Id}",
                            Class = "snapshot-open",
                            Variant = isCurrent ? ButtonVariant.Secondary : ButtonVariant.Ghost,
                            Size = ControlSize.Small,
                            Disabled = !Model.CanStartSession || isCurrent,
                            Rest = new AttributeDictionary { ["aria-label"] = $"打开会话 {session.Title}" },
                            OnClick = _ => Model.Open(session.Id),
                            Children =
                            [
                                new Icon { Key = $"icon:{session.Id}", Document = DesktopIcons.MessageSquare, Size = DesktopIcons.HintSize },
                                new Text(session.Title)
                            ]
                        }
                    };
                    if (isCurrent) leftChildren.Add(CtxBadge("当前", BadgeVariant.Accent));

                    rows.Add(new Div
                    {
                        Key = session.Id,
                        Style = isCurrent
                            ? "padding:var(--dg-space-2) var(--dg-space-3);border:1px solid var(--dg-selected);background-color:var(--dg-bubble);border-radius:var(--dg-radius-control);min-width:0;"
                            : "padding:var(--dg-space-2) var(--dg-space-3);border:1px solid var(--dg-border);background-color:var(--dg-background);border-radius:var(--dg-radius-control);min-width:0;",
                        Children =
                        [
                            new Div
                            {
                                Class = "dg-plugin-split",
                                Children =
                                [
                                    new Div { Class = "dg-plugin-row", Style = "flex:1 1 120px;min-width:0;", Children = [.. leftChildren] },
                                    MonoValue(stat?.ToString() ?? "暂无快照", secondary: stat == null)
                                ]
                            }
                        ]
                    });
                }
                overviewBody.Add(new ScrollArea
                {
                    Class = "dg-snapshot-list",
                    MaxHeight = "260px",
                    ShowFadeMask = true,
                    FadeSizePx = 20,
                    Children = [new Div { Class = "dg-snapshot-list-inner", Children = [.. rows] }]
                });
            }
            nodes.Add(CtxSection([.. overviewBody]));
        }

        if (!Overview && Model.Current is { } current) Details(nodes, current);
        var summary = new Div
        {
            Class = "dg-admin-stack",
            Style = "width:100%;min-width:0;gap:var(--dg-space-2);",
            Children = [.. nodes]
        };
        // Keep the WebView at the same child index while the summary changes.
        return Client == null
            ? summary
            : new Div
            {
                Class = "dg-context",
                Style = "width:100%;min-width:0;gap:var(--dg-space-2);",
                Children = [summary, Client]
            };
    }
}
