using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>Current run evidence and session-scoped controls; preview is always rebuilt when a turn starts.</summary>
public sealed class TaskContextPanel : UserControl
{
    private static readonly StyledProperty<double> GutterProperty = AvaloniaProperty.Register<TaskContextPanel, double>("ContextGutter");
    private readonly StackPanel _body = new();
    private readonly Input _query = new() { Label = "任务预览", Description = "发送消息时按当轮输入重新检索。" };
    private readonly Input _handoff = new() { Label = "显式关联交接（ID@修订号）", Description = "仅关联已确认的精确修订；留空移除关联。" };
    private readonly ArcButton _preview = new() { Content = "更新关联并预览", Variant = ButtonVariant.Secondary };
    private readonly TextBlock _status = Text("发送消息后显示本轮资料。也可先预览并排除无关项。");
    private readonly ContextForm _form = new();
    private TaskContextEvent? _current;
    private string? _session;
    private string _workspace = "";
    private string? _pending;
    private bool _running;
    private string? _activeTurn;
    private long _lastTurnSequence;
    public event Action<TaskContextCommand>? Requested;

    public TaskContextPanel()
    {
        _query.Bind(Input.TextProperty, new Binding(nameof(ContextForm.Query)) { Source = _form, Mode = BindingMode.TwoWay });
        _handoff.Bind(Input.TextProperty, new Binding(nameof(ContextForm.Handoff)) { Source = _form, Mode = BindingMode.TwoWay });
        ArcTokens.Bind(_body, StackPanel.SpacingProperty, ArcDesignTokenKind.Space3);
        // Spacing tokens are doubles; convert the live bound value to Thickness instead of binding incompatible types.
        ArcTokens.Bind(this, GutterProperty, ArcDesignTokenKind.Space3);
        _preview.Click += (_, _) => Send(_current?.ExcludedKeys ?? []);
        _body.Children.Add(Text("本轮参考资料"));
        _body.Children.Add(_status); _body.Children.Add(_query); _body.Children.Add(_handoff); _body.Children.Add(_preview);
        Content = _body;
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GutterProperty) _body.Margin = new Thickness(GetValue(GutterProperty));
    }
    public void SetSession(string? session, string workspace)
    {
        _session = session; _workspace = workspace; _pending = null; _current = null; _running = false; _activeTurn = null; _lastTurnSequence = 0;
        _form.Query = ""; _form.Handoff = "";
        _query.Text = ""; _handoff.Text = "";
        Apply(null);
    }
    public void Apply(TaskContextEvent? result)
    {
        if (result is not null)
        {
            if (result.SessionId != _session || result.Workspace != _workspace) return;
            if (result.TurnId is null)
            {
                // Request IDs are unique across session/view generations. Unsolicited or invalidated previews cannot render.
                if (_running || _pending is null || result.RequestId != _pending) return;
                _pending = null;
            }
            else
            {
                if (!_running || result.TurnId != _activeTurn) return;
                if (result.Sequence > 0 && result.Sequence <= _lastTurnSequence) return;
                if (_current?.State == "used" && result.State == "assembling") return;
                _lastTurnSequence = result.Sequence;
            }
        }
        _current = result;
        RenderCurrent();
    }
    private void RenderCurrent()
    {
        var result = _current;
        while (_body.Children.Count > 5) _body.Children.RemoveAt(5);
        _preview.IsEnabled = _session is not null && !_running && result?.State != "assembling";
        if (result is null)
        {
            _status.Text = "发送消息后显示本轮资料。可先预览并排除无关项。";
            _body.Children.Add(new EmptyState { Title = "尚无本轮资料", Description = "每轮按当前任务重新检索，空查询不召回决策。", Size = ControlSize.Small });
            return;
        }
        _handoff.Text = string.Join("\n", result.Handoffs.Select(x => x.HandoffId + "@" + x.Revision));
        _status.Text = result.Error is { } error
            ? error + (result.TurnId is not null ? " 本轮无上下文；关联与排除配置保留。" : " 配置未应用。")
            : (result.State switch
        {
            "assembling" => "正在重新组装本轮资料…",
            "used" => $"本轮 {result.TurnId} 使用 {result.Items.Count} 项 · {result.UsedChars}/{result.MaxChars} 字符（含包装与 JSON）。调整将在下轮生效。",
            _ => $"预览 {result.Items.Count} 项 · {result.UsedChars}/{result.MaxChars} 字符。发送时重新组装。",
        });
        foreach (var item in result.Items)
        {
            _body.Children.Add(Text($"{item.Title}\n{item.Kind} · {item.Id}@{item.Revision}" + (item.Truncated ? " · 已裁剪" : "")));
            _body.Children.Add(Text(item.Text));
            foreach (var source in item.Sources) _body.Children.Add(Text($"来源：{source.Reference}\n摘录：{source.Excerpt}"));
            if (item.Review is not null) _body.Children.Add(Text("本轮复核：" + item.Review));
            var exclude = Button("下轮排除此项", () => Send(result.ExcludedKeys.Append(item.Key).Distinct().ToArray()));
            exclude.IsEnabled = !_running && result.State != "assembling";
            _body.Children.Add(exclude);
        }
        if (result.Items.Count == 0 && result.State != "assembling")
            _body.Children.Add(new EmptyState { Title = "没有可用资料", Description = "请使用具体任务检索，或检查关联交接是否已确认。", Size = ControlSize.Small });
        foreach (var omission in result.Omissions) _body.Children.Add(Text($"省略 {omission.Key}：{Reason(omission.Reason)}"));
        if (result.ExcludedKeys.Count > 0) _body.Children.Add(Button("清除排除项", () => Send([])));
    }
    public void SetRunning(bool running, string turnId)
    {
        if (running)
        {
            _running = true; _activeTurn = turnId; _lastTurnSequence = 0;
            _pending = null; _current = null;
            RenderCurrent(); _status.Text = "正在准备本轮资料…";
        }
        else
        {
            if (_activeTurn != turnId) return;
            _running = false;
            RenderCurrent();
        }
        _preview.IsEnabled = _session is not null && !running;
    }
    public void LinkHandoff(ContextHandoffReference reference)
    {
        if (_session is null) { _status.Text = "请先打开要关联的任务会话，再关联交接。"; return; }
        if (_running) { _status.Text = "请等待当前回合结束后再关联交接。"; return; }
        _handoff.Text = reference.HandoffId + "@" + reference.Revision;
        Send(_current?.ExcludedKeys ?? []);
    }
    public void ShowTransportError(string requestId)
    {
        if (_pending != requestId || _running) return;
        _pending = null; _status.Text = "引擎连接不可用，请重新预览。"; _preview.IsEnabled = true;
    }
    private void Send(IReadOnlyList<string> exclusions)
    {
        if (_session is null || _pending is not null || _running) return;
        var links = new List<ContextHandoffReference>();
        foreach (var line in (_handoff.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var at = line.LastIndexOf('@');
            if (at < 1 || !int.TryParse(line[(at + 1)..], out var revision) || revision < 1)
            { _handoff.ErrorMessage = "请填写 ID@正整数修订号，或留空。"; return; }
            links.Add(new(line[..at], revision));
        }
        _handoff.ErrorMessage = null;
        _activeTurn = null;
        _pending = Guid.NewGuid().ToString("N");
        _preview.IsEnabled = false;
        Requested?.Invoke(new TaskContextCommand { RequestId = _pending, SessionId = _session, Workspace = _workspace,
            Query = _query.Text ?? "", Handoffs = links, ExcludedKeys = exclusions, MaxChars = _current?.MaxChars ?? 8000 });
    }
    private static TextBlock Text(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        ArcTokens.Bind(block, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
        ArcTokens.Bind(block, TextBlock.FontSizeProperty, ArcDesignTokenKind.TypeSM);
        return block;
    }
    private static ArcButton Button(string text, Action action)
    {
        var button = new ArcButton { Content = text, Variant = ButtonVariant.Ghost };
        button.Click += (_, _) => action(); return button;
    }
    private static string Reason(string value) => value switch
    {
        "excluded" => "用户排除", "item-limit" => "条目上限", "character-budget" => "字符预算不足",
        "clipped-to-character-budget" => "按字符预算裁剪", "unavailable-or-unconfirmed" => "修订不可用或尚未确认", _ => value,
    };
    private sealed class ContextForm
    {
        public string Query { get; set; } = "";
        public string Handoff { get; set; } = "";
    }
}
