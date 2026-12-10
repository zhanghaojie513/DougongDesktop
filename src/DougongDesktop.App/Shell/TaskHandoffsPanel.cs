using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>Review a draft, confirm an exact handoff, inspect live differences, then continue in a new session.</summary>
public sealed class TaskHandoffsPanel : UserControl
{
    private readonly TextBlock _source = Text("");
    private readonly TextBlock _status = Text("");
    private readonly StackPanel _list = new();
    private readonly StackPanel _form = new() { IsVisible = false };
    private readonly StackPanel _checks = new();
    private readonly StackPanel _inspectionView = new() { IsVisible = false };
    private readonly Textarea _goal = Field("任务目标");
    private readonly Textarea _criteria = Field("完成条件（每行一项）");
    private readonly Textarea _progress = Field("当前进度");
    private readonly Textarea _remaining = Field("遗留事项（每行一项）");
    private readonly Textarea _blockers = Field("阻塞原因（每行一项，可留空）");
    private readonly Textarea _next = Field("下一步");
    private readonly Textarea _notRun = Field("尚未执行的检查命令（每行一项）");
    private readonly Textarea _files = Field("需核对的文件路径（相对工作区，每行一项）");
    private readonly Textarea _decisions = Field("关联决策（每行 决策ID@修订号，可留空）");
    private readonly TKCode.Arc.Switch _accept = new();
    private readonly StackPanel _acceptRow;
    private readonly ArcButton _commit = new() { Content = "确认保存交接", Variant = ButtonVariant.Primary };
    private readonly ArcButton _save = new() { Content = "保存草稿", Variant = ButtonVariant.Secondary };
    private readonly ArcButton _continue = new() { Content = "新建会话并接续", Variant = ButtonVariant.Primary };
    private string _workspace = "";
    private string? _sourceSession;
    private string? _pending;
    private HandoffEntryInfo? _selected;
    private HandoffInspectionInfo? _inspection;
    public event Action<TaskHandoffCommand>? Requested;
    public event Action<ContextHandoffReference>? ContextLinkRequested;

    public TaskHandoffsPanel()
    {
        _acceptRow = Row(_accept, Text("我已查看差异与待核实事项"));
        var create = Button("生成交接草稿", () => Send("prepare"));
        var refresh = Button("刷新交接列表", () => Send("list"));
        _save.Click += (_, _) => Save("save-draft");
        _commit.Click += (_, _) => Save("commit");
        _continue.Click += (_, _) =>
        {
            if (_selected is null || _inspection is null) return;
            if ((_inspection.Differences.Count > 0 || _inspection.Warnings.Count > 0) && _accept.IsChecked != true)
            { _status.Text = "请先查看并确认差异与待核实事项。"; return; }
            Send("resume", _selected.HandoffId, _selected.Revision, token: _inspection.ReviewToken);
        };
        foreach (var field in Fields()) _form.Children.Add(field);
        _form.Children.Add(_checks);
        _form.Children.Add(Row(_save, _commit));
        var body = new StackPanel
        {
            Children = { _source, Text("从当前会话生成草稿，审阅后确认保存。接续会重新核对 Git、文件和关联决策。"),
                Row(create, refresh), _status, _list, _form, _inspectionView },
        };
        foreach (var stack in new[] { body, _list, _form, _checks, _inspectionView })
            ArcTokens.Bind(stack, StackPanel.SpacingProperty, ArcDesignTokenKind.Space3);
        Content = body;
    }

    public void SetContext(string workspace, string? sessionId)
    {
        _sourceSession = sessionId;
        _source.Text = "原会话  " + (sessionId ?? "请先打开要交接的会话") + "\n工作区  " + workspace;
        if (_workspace == workspace) return;
        _workspace = workspace;
        _selected = null;
        _inspection = null;
        _pending = null;
        _list.Children.Clear();
        _form.IsVisible = false;
        _inspectionView.IsVisible = false;
        _status.Text = "点击刷新查看此工作区的交接。";
    }

    public void Apply(TaskHandoffsEvent result)
    {
        if (result.Workspace != _workspace || _pending is not null && result.RequestId != _pending) return;
        _pending = null;
        SetBusy(false);
        _status.Text = result.Error ?? (result.Selected?.State == "draft" ? "草稿已保存。请补齐完成条件与下一步，审阅后确认。" : "交接记录已加载。");
        if (result.Error is not null) { ClearInspection(); return; }
        _list.Children.Clear();
        foreach (var item in result.Items)
        {
            var row = new StackPanel();
            ArcTokens.Bind(row, StackPanel.SpacingProperty, ArcDesignTokenKind.Space2);
            row.Children.Add(Text($"{item.Content.Goal[..Math.Min(item.Content.Goal.Length, 80)]} · v{item.Revision} · {(item.State == "draft" ? "草稿" : "已确认")}"));
            row.Children.Add(Text($"交接引用  {item.HandoffId}@{item.Revision}"));
            var actions = Row(Button("查看交接", () => Send("load", item.HandoffId, item.Revision)));
            if (item.State == "committed")
            {
                actions.Children.Add(Button("检查后接续", () => Send("inspect", item.HandoffId, item.Revision)));
                actions.Children.Add(Button("关联到当前任务", () => ContextLinkRequested?.Invoke(new(item.HandoffId, item.Revision))));
            }
            row.Children.Add(actions);
            _list.Children.Add(row);
        }
        if (result.Items.Count == 0) _list.Children.Add(Text("尚无已保存的交接。"));
        _inspection = null;
        _inspectionView.IsVisible = false;
        if (result.Selected is { } selected)
        {
            _selected = selected;
            Fill(selected);
        }
        if (result.Inspection is { } inspection)
        {
            _inspection = inspection;
            _inspectionView.Children.Clear();
            _inspectionView.Children.Add(Text("接续前检查"));
            foreach (var diff in inspection.Differences) _inspectionView.Children.Add(Text("变化  " + diff));
            foreach (var warning in inspection.Warnings) _inspectionView.Children.Add(Text("待核实  " + warning));
            if (inspection.Differences.Count == 0 && inspection.Warnings.Count == 0)
                _inspectionView.Children.Add(Text("已记录的文件和 Git 状态与交接时一致。历史命令尚未在新会话重跑。"));
            _accept.IsChecked = false;
            Avalonia.Automation.AutomationProperties.SetName(_accept, "我已查看差异与待核实事项");
            _inspectionView.Children.Add(_acceptRow);
            _inspectionView.Children.Add(_continue);
            _inspectionView.IsVisible = true;
        }
    }

    public void CompleteResume(string requestId)
    {
        if (_pending != requestId) return;
        _pending = null;
        SetBusy(false);
        _status.Text = "已打开接续会话。";
    }
    public void ShowTransportError(string requestId, string? error = null)
    {
        if (_pending != requestId) return;
        _pending = null;
        SetBusy(false);
        ClearInspection();
        _status.Text = error ?? "引擎连接不可用，请重试。";
    }

    private void Fill(HandoffEntryInfo entry)
    {
        var c = entry.Content;
        _goal.Text = c.Goal; _criteria.Text = string.Join('\n', c.CompletionCriteria);
        _progress.Text = c.Progress; _remaining.Text = string.Join('\n', c.RemainingWork);
        _blockers.Text = string.Join('\n', c.Blockers); _next.Text = c.NextStep;
        _files.Text = string.Join('\n', c.ReferencedFiles);
        _notRun.Text = string.Join('\n', c.Checks.Where(x => x.Status == "notrun").Select(x => x.Command));
        _decisions.Text = string.Join('\n', c.Decisions.Select(x => $"{x.DecisionId}@{x.Revision}"));
        _checks.Children.Clear();
        _checks.Children.Add(Text($"Git 快照  {entry.Branch ?? "未知分支"} · {entry.HeadCommit ?? "无 Git 提交"}\n采集于 {entry.CapturedAt:yyyy-MM-dd HH:mm:ss}"));
        if (entry.Files.Count > 0) _checks.Children.Add(Text("记录的文件\n" + string.Join('\n', entry.Files)));
        _checks.Children.Add(Text("原会话的检查记录（接续前不会自动重跑）"));
        foreach (var check in c.Checks.Where(x => x.Status != "notrun"))
            _checks.Children.Add(Text($"{CheckLabel(check.Status)}  {check.Command}\n{check.Evidence?.Reference ?? "无来源证据"}\n{check.Evidence?.Excerpt}"));
        foreach (var source in c.Sources) _checks.Children.Add(Text("来源  " + source.Reference + "\n" + source.Excerpt));
        foreach (var field in Fields()) { field.IsReadOnly = entry.State != "draft"; field.ErrorMessage = null; }
        _commit.IsVisible = _save.IsVisible = entry.State == "draft";
        _form.IsVisible = true;
    }

    private void Save(string operation)
    {
        if (_selected is null || _pending is not null) return;
        try
        {
            var decisions = Lines(_decisions.Text).Select(line =>
            {
                var split = line.LastIndexOf('@');
                if (split < 1 || !int.TryParse(line[(split + 1)..], out var revision) || revision < 1)
                    throw new ArgumentException("关联决策请按 决策ID@修订号 填写。");
                return new HandoffDecisionInfo(line[..split], revision);
            }).ToArray();
            var checks = _selected.Content.Checks.Where(c => c.Status != "notrun").Concat(
                Lines(_notRun.Text).Select(cmd => new HandoffCheckInfo(cmd, "notrun"))).ToArray();
            var content = _selected.Content with
            {
                Goal = _goal.Text ?? "", CompletionCriteria = Lines(_criteria.Text), Progress = _progress.Text ?? "",
                RemainingWork = Lines(_remaining.Text), Blockers = Lines(_blockers.Text), NextStep = _next.Text ?? "",
                Checks = checks, Decisions = decisions, ReferencedFiles = Lines(_files.Text),
            };
            Send(operation, _selected.HandoffId, _selected.Revision, content);
        }
        catch (ArgumentException ex) { _status.Text = ex.Message; }
    }
    private void Send(string operation, string? id = null, int revision = 0, HandoffContentInfo? content = null, string? token = null)
    {
        if (_pending is not null || string.IsNullOrEmpty(_workspace)) return;
        if (operation == "prepare" && _sourceSession is null) { _status.Text = "请先打开要交接的原会话。"; return; }
        _pending = Guid.NewGuid().ToString("N");
        SetBusy(true);
        _status.Text = "正在处理…";
        Requested?.Invoke(new TaskHandoffCommand
        {
            RequestId = _pending, Workspace = _workspace, Operation = operation, SourceSessionId = operation == "prepare" ? _sourceSession : content?.SourceSessionId ?? _selected?.Content.SourceSessionId,
            HandoffId = id, Revision = revision, Content = content, ReviewToken = token, AcceptDifferences = _accept.IsChecked == true,
        });
    }
    private void ClearInspection()
    {
        _inspection = null;
        _inspectionView.IsVisible = false;
        _accept.IsChecked = false;
    }
    private void SetBusy(bool busy) { _save.IsEnabled = _commit.IsEnabled = _continue.IsEnabled = !busy; }
    private Textarea[] Fields() => [_goal, _criteria, _progress, _remaining, _blockers, _next, _notRun, _files, _decisions];
    private static string[] Lines(string? text) => (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    private static Textarea Field(string label) => new() { Label = label };
    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static ArcButton Button(string text, Action action)
    {
        var button = new ArcButton { Content = text, Variant = ButtonVariant.Secondary };
        button.Click += (_, _) => action();
        return button;
    }
    private static StackPanel Row(params Control[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        ArcTokens.Bind(row, StackPanel.SpacingProperty, ArcDesignTokenKind.Space2);
        foreach (var control in controls) row.Children.Add(control);
        return row;
    }
    private static string CheckLabel(string status) => status switch
    {
        "passed" => "历史通过", "failed" => "历史失败", "notrun" => "未执行", _ => "结果待核实",
    };
}
