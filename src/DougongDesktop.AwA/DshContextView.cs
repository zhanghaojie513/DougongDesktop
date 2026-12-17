using System.Text.Json;
using AwA.Arc;
using AwAUI.UI;
using DougongDesktop.Presentation;
using Button = AwA.Arc.Button;

namespace DougongDesktop.AwAFrontend;

/// <summary>Native snapshot summary alongside the plugin's optional client view.</summary>
public sealed class DshContextView : Component
{
    private const string Route = "/api/dsh-context/snapshot";
    public required ConversationWorkspace Model { get; init; }
    public required DshBundleInfo Bundle { get; init; }
    public bool Overview { get; init; }
    public DshSlotView? Client { get; set; }
    private readonly State<int> _revision = new(0);
    private string? _pending;
    private string? _error;
    private readonly Dictionary<string, Stat> _stats = new(StringComparer.Ordinal);
    private sealed record Stat(long? Turns, long? Steps, long? Tokens)
    {
        public override string ToString() =>
            $"{Turns?.ToString() ?? "—"} 轮 · {Steps?.ToString() ?? "—"} 步 · {Tokens?.ToString() ?? "—"} tokens";
    }

    protected override void OnMount()
    {
        Model.ManagementReply += Receive;
        Model.Changed += Refresh;
        Fetch();
    }

    protected override void OnUnmount()
    {
        Model.ManagementReply -= Receive;
        Model.Changed -= Refresh;
        _pending = null;
    }

    protected override bool PropsEqual(Component other) => other is DshContextView view &&
        view.Bundle == Bundle && view.Overview == Overview && view.Client?.SessionId == Client?.SessionId;

    protected override void AdoptProps(Component other) => Client = ((DshContextView)other).Client;

    private void Refresh() => _revision.Value = _revision.Peek() + 1;

    private void Fetch()
    {
        if (_pending != null || !Model.Connected) return;
        _error = null;
        _stats.Clear();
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
                    catch (JsonException) { _stats.Clear(); _error = "上下文快照格式无效。"; }
                }
                break;
            default: return;
        }
        _pending = null;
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
        foreach (var session in sessions.EnumerateObject())
        {
            var timeline = Property(session.Value, "contextTimeline");
            if (timeline.ValueKind != JsonValueKind.Object) continue;
            var counts = Property(timeline, "counts");
            _stats[session.Name] = new(Number(Property(counts, "turns")), Number(Property(counts, "steps")),
                Number(Property(Property(timeline, "current"), "total")));
        }
    }

    protected override Node Build()
    {
        _ = _revision.Value;
        var refresh = new Button
        {
            Class = "context-refresh", Variant = ButtonVariant.Secondary, IsLoading = _pending != null,
            Disabled = _pending != null || !Model.Connected, OnClick = _ => Fetch(),
            Children = [new Text(_error == null ? "刷新快照" : "重试快照")]
        };
        var nodes = new List<Node>
        {
            new Div { Class = "dg-admin-row", Children = [new Text($"上下文洞察 · {Bundle.Name} {Bundle.Version}"), refresh] },
            new Text($"{Bundle.ProjectionCount} 个投影 · {Bundle.RouteCount} 个接口")
        };
        if (_pending != null) nodes.Add(new Text("正在读取上下文快照…"));
        else if (_error != null) nodes.Add(new Text("快照读取失败 · " + _error));
        else
        {
            if (Model.Current is { } active)
                nodes.Add(new Text($"当前会话 · {active.Title} · {_stats.GetValueOrDefault(active.Id)?.ToString() ?? "暂无快照"}"));
            if (Overview)
            {
                var totals = _stats.Values;
                nodes.Add(new Text($"覆盖 {_stats.Count} 个会话 · 累计 {totals.Sum(s => (decimal)(s.Turns ?? 0))} 轮 · {totals.Sum(s => (decimal)(s.Tokens ?? 0))} tokens"));
                var rows = new List<Node>();
                foreach (var session in Model.Sessions)
                    rows.Add(new Div { Class = "dg-admin-row", Children = [
                        new Button { Class = "snapshot-open", Variant = ButtonVariant.Ghost, Children = [new Text(session.Title)],
                            Disabled = !Model.CanStartSession || Model.Current?.Id == session.Id, OnClick = _ => Model.Open(session.Id) },
                        new Text(_stats.GetValueOrDefault(session.Id)?.ToString() ?? "暂无快照")] });
                nodes.Add(new Div { Class = "dg-snapshot-list", Children = [..rows] });
            }
        }
        var summary = new Div { Class = "dg-admin-stack", Children = [..nodes] };
        // Keep the WebView at the same child index while the summary changes.
        return Client == null ? summary : new Div { Class = "dg-context", Children = [summary, Client] };
    }
}
