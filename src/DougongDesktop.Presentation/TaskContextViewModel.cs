using System.ComponentModel;

namespace DougongDesktop.Presentation;

/// <summary>Session-scoped preview, association, exclusions and evidence for both desktop frontends.</summary>
public sealed class TaskContextViewModel : INotifyPropertyChanged
{
    private string? _session;
    private string _workspace = "";
    private string? _pending;
    private bool _running;
    private string? _activeTurn;
    private long _lastTurnSequence;
    private string _query = "";
    private string _handoff = "";

    public event Action<TaskContextCommand>? Requested;
    public event PropertyChangedEventHandler? PropertyChanged;

    public TaskContextEvent? Current { get; private set; }
    public string Status { get; private set; } = EmptyStatus;
    public string? HandoffError { get; private set; }
    public bool CanPreview => _session is not null && _pending is null && !_running && Current?.State != "assembling";
    private const string EmptyStatus = "发送消息后显示本轮资料。可先预览并排除无关项。";

    public string Query
    {
        get => _query;
        set
        {
            if (_query == value) return;
            _query = value;
            Notify(nameof(Query));
        }
    }

    public string Handoff
    {
        get => _handoff;
        set
        {
            if (_handoff == value) return;
            _handoff = value;
            Notify(nameof(Handoff));
        }
    }

    public void SetConnectionStatus(string message) => SetStatus(message);

    public void SetSession(string? session, string workspace)
    {
        _session = session;
        _workspace = workspace;
        _pending = null;
        _running = false;
        _activeTurn = null;
        _lastTurnSequence = 0;
        Query = "";
        Handoff = "";
        SetHandoffError(null);
        Show(null);
    }

    public void Apply(TaskContextEvent? result)
    {
        if (result is not null)
        {
            if (result.SessionId != _session || result.Workspace != _workspace) return;
            if (result.TurnId is null)
            {
                if (_running || _pending is null || result.RequestId != _pending) return;
                _pending = null;
            }
            else
            {
                if (!_running || result.TurnId != _activeTurn) return;
                if (result.Sequence > 0 && result.Sequence <= _lastTurnSequence) return;
                if (Current?.State == "used" && result.State == "assembling") return;
                _lastTurnSequence = result.Sequence;
            }
            Handoff = string.Join("\n", result.Handoffs.Select(reference => $"{reference.HandoffId}@{reference.Revision}"));
        }
        Show(result);
    }

    public void SetRunning(bool running, string turnId)
    {
        if (running)
        {
            _running = true;
            _activeTurn = turnId;
            _lastTurnSequence = 0;
            _pending = null;
            Show(null, "正在准备本轮资料…");
        }
        else if (_activeTurn == turnId)
        {
            _running = false;
            Show(Current);
        }
    }

    internal void ExpectResume(string requestId) => _pending = requestId;

    public void LinkHandoff(ContextHandoffReference reference)
    {
        if (_session is null) { SetStatus("请先打开要关联的任务会话，再关联交接。"); return; }
        if (_running) { SetStatus("请等待当前回合结束后再关联交接。"); return; }
        Handoff = $"{reference.HandoffId}@{reference.Revision}";
        Preview();
    }

    public void ShowTransportError(string requestId)
    {
        if (_pending != requestId || _running) return;
        _pending = null;
        SetStatus("引擎连接不可用，请重新预览。");
        Notify(nameof(CanPreview));
    }

    public void Preview() => Send(Current?.ExcludedKeys ?? []);
    public void ClearExclusions() => Send([]);
    public void Exclude(string key) => Send((Current?.ExcludedKeys ?? []).Append(key).Distinct().ToArray());

    public static string OmissionReason(string value) => value switch
    {
        "excluded" => "用户排除", "item-limit" => "条目上限", "character-budget" => "字符预算不足",
        "clipped-to-character-budget" => "按字符预算裁剪", "unavailable-or-unconfirmed" => "修订不可用或尚未确认", _ => value,
    };

    private void Show(TaskContextEvent? result, string? status = null)
    {
        Current = result;
        SetStatus(status ?? Describe(result));
        Notify(nameof(Current));
        Notify(nameof(CanPreview));
    }

    private static string Describe(TaskContextEvent? result)
    {
        if (result is null) return EmptyStatus;
        if (result.Error is { } error)
            return error + (result.TurnId is not null ? " 本轮无上下文；关联与排除配置保留。" : " 配置未应用。");
        return result.State switch
        {
            "assembling" => "正在重新组装本轮资料…",
            "used" => $"本轮 {result.TurnId} 使用 {result.Items.Count} 项 · {result.UsedChars}/{result.MaxChars} 字符（含包装与 JSON）。调整将在下轮生效。",
            _ => $"预览 {result.Items.Count} 项 · {result.UsedChars}/{result.MaxChars} 字符。发送时重新组装。",
        };
    }

    private void Send(IReadOnlyList<string> exclusions)
    {
        if (!CanPreview || _session is null) return;
        var links = new List<ContextHandoffReference>();
        foreach (var line in Handoff.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var at = line.LastIndexOf('@');
            if (at < 1 || !int.TryParse(line[(at + 1)..], out var revision) || revision < 1)
            {
                SetHandoffError("请填写 ID@正整数修订号，或留空。");
                return;
            }
            links.Add(new(line[..at], revision));
        }
        SetHandoffError(null);
        _activeTurn = null;
        _pending = Guid.NewGuid().ToString("N");
        Notify(nameof(CanPreview));
        Requested?.Invoke(new TaskContextCommand
        {
            RequestId = _pending, SessionId = _session, Workspace = _workspace,
            Query = Query, Handoffs = links, ExcludedKeys = exclusions, MaxChars = Current?.MaxChars ?? 8000,
        });
    }

    private void SetStatus(string value)
    {
        Status = value;
        Notify(nameof(Status));
    }

    private void SetHandoffError(string? value)
    {
        HandoffError = value;
        Notify(nameof(HandoffError));
    }

    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
