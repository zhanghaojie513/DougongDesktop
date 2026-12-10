using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using ArcButton = TKCode.Arc.Button;
using ArcInput = TKCode.Arc.Input;

namespace DougongDesktop.App.Shell;

/// <summary>Reviewable project decisions with explicit provenance and revision history.</summary>
public sealed class ProjectDecisionsPanel : UserControl
{
    private readonly StackPanel _list = new();
    private readonly ArcInput _query = new() { Label = "筛选决策", PlaceholderText = "标题、内容或来源" };
    private IReadOnlyList<ProjectDecisionInfo> _items = [];
    private readonly StackPanel _history = new();
    private readonly StackPanel _form = new() { IsVisible = false };
    private readonly TextBlock _status = Text("");
    private readonly TextBlock _workspaceLabel = Text("");
    private readonly ArcInput _title = new() { Label = "决策标题" };
    private readonly Textarea _decision = MultiLine("决策内容");
    private readonly Textarea _rationale = MultiLine("原因与适用范围");
    private readonly ArcInput _reference = new()
    {
        Label = "来源位置", Description = "例如 session:会话ID@记录序号，或 document:docs/design.md:23。",
    };
    private readonly Textarea _excerpt = MultiLine("来源原文摘录");
    private readonly ArcButton _save = new() { Content = "保存并启用", Variant = ButtonVariant.Primary };
    private string _workspace = "";
    private string? _editingId;
    private int _revision;
    private string? _pending;
    private string? _pendingOperation;

    public event Action<ProjectMemoryCommand>? Requested;

    public ProjectDecisionsPanel()
    {
        var refresh = Button("刷新", () => Send("list"));
        var add = Button("新增决策", () =>
        {
            if (_pending is not null) return;
            _editingId = "decision-" + Guid.NewGuid().ToString("N");
            _revision = 0;
            foreach (var field in Fields()) { field.Text = ""; SetFieldError(field, null); }
            _history.Children.Clear();
            _form.IsVisible = true;
            _status.Text = "填写来源与依据后保存。";
        });
        _save.Click += (_, _) =>
        {
            var valid = true;
            foreach (var field in Fields())
            {
                var missing = string.IsNullOrWhiteSpace(field.Text);
                SetFieldError(field, missing ? "请填写此项。" : null);
                valid &= !missing;
            }
            if (!valid || _pending is not null) return;
            Send("save", _editingId, _revision,
                new ProjectDecisionDraft(_title.Text!.Trim(), _decision.Text!.Trim(), _rationale.Text!.Trim(),
                    _reference.Text!.Trim(), _excerpt.Text!.Trim()));
        };
        var cancel = Button("关闭编辑", () => _form.IsVisible = false);
        foreach (var field in Fields()) _form.Children.Add(field);
        _form.Children.Add(Row(_save, cancel));
        var body = new StackPanel
        {
            Children =
            {
                _workspaceLabel,
                Text("保存项目决策及其来源。Agent 提议须审核启用，修订前可查看历史原文。"),
                Row(add, refresh), _query, _status, _list, _form, _history,
            },
        };
        foreach (var panel in new[] { body, _list, _form, _history })
            ArcTokens.Bind(panel, StackPanel.SpacingProperty, ArcDesignTokenKind.Space3);
        _query.TextChanged += (_, _) => RenderItems();
        Content = body;
    }

    public void SetWorkspace(string workspace)
    {
        if (_workspace == workspace) return;
        _workspace = workspace;
        _workspaceLabel.Text = "工作区  " + workspace;
        _items = [];
        _query.Text = "";
        _list.Children.Clear();
        _history.Children.Clear();
        _form.IsVisible = false;
        _pending = null;
        _pendingOperation = null;
        _save.IsEnabled = true;
        _status.Text = "点击刷新查看项目决策。";
    }

    public void Apply(ProjectMemoriesEvent result)
    {
        if (result.Workspace != _workspace || _pending is not null && result.RequestId != _pending) return;
        var operation = _pendingOperation;
        _pending = null;
        _pendingOperation = null;
        _save.IsEnabled = true;
        _status.Text = result.Error ?? (result.Items.Count == 0 ? "尚无项目决策。" : "已加载项目决策。");
        if (result.Error is null && operation is "save" or "approve" or "revoke") _form.IsVisible = false;
        _items = result.Items;
        RenderItems();
        if (result.History is { Count: > 0 } history)
        {
            var latest = history[0];
            _editingId = latest.DecisionId;
            _revision = latest.Revision;
            _title.Text = latest.Content.Title;
            _decision.Text = latest.Content.Decision;
            _rationale.Text = latest.Content.Rationale;
            _reference.Text = latest.Content.SourceReference;
            _excerpt.Text = latest.Content.SourceExcerpt;
            _form.IsVisible = true;
            _history.Children.Clear();
            foreach (var revision in history)
            {
                _history.Children.Add(Text($"v{revision.Revision} · 当时状态 {StateLabel(revision.State)} · {revision.CreatedAt:yyyy-MM-dd HH:mm}"));
                _history.Children.Add(Text(revision.Content.Decision + "\n原因与范围  " + revision.Content.Rationale));
                _history.Children.Add(Text("来源  " + revision.Content.SourceReference));
                _history.Children.Add(Text("原文摘录\n" + revision.Content.SourceExcerpt));
                _history.Children.Add(Text("来源核验时间  " + (revision.SourceVerifiedAt?.ToString("u") ?? "未记录，请使用前核对原始资料")));
            }
        }
        else if (operation != "history" && result.Error is null) _history.Children.Clear();
    }

    private void RenderItems()
    {
        _list.Children.Clear();
        foreach (var item in _items.Where(item => string.IsNullOrWhiteSpace(_query.Text)
            || (item.Content.Title + "\n" + item.Content.Decision + "\n" + item.Content.SourceReference)
                .Contains(_query.Text.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            var row = new StackPanel();
            ArcTokens.Bind(row, StackPanel.SpacingProperty, ArcDesignTokenKind.Space2);
            row.Children.Add(Text($"{item.Content.Title} · v{item.Revision} · {StateLabel(item.State)}"));
            row.Children.Add(Text(item.Content.Decision));
            if (item.State == "candidate") row.Children.Add(Text("审核前继续使用上次启用的修订（如有）。"));
            var actions = Row(Button("修订与来源", () => Send("history", item.DecisionId)));
            if (item.State == "candidate")
                actions.Children.Add(Button("审核并启用", () => Send("approve", item.DecisionId, item.Revision)));
            if (item.State != "revoked")
                actions.Children.Add(Button("停用决策", () => Send("revoke", item.DecisionId, item.Revision)));
            row.Children.Add(actions);
            _list.Children.Add(row);
        }
    }

    public void ShowTransportError(string requestId)
    {
        if (_pending != requestId) return;
        _pending = null;
        _save.IsEnabled = true;
        _status.Text = "引擎连接不可用，请重试。";
    }

    private void Send(string operation, string? id = null, int expectedRevision = 0, ProjectDecisionDraft? draft = null)
    {
        if (_pending is not null || string.IsNullOrEmpty(_workspace)) return;
        _pending = Guid.NewGuid().ToString("N");
        _pendingOperation = operation;
        _save.IsEnabled = false;
        _status.Text = "正在处理…";
        Requested?.Invoke(new ProjectMemoryCommand
        {
            RequestId = _pending, Workspace = _workspace, Operation = operation,
            DecisionId = id, ExpectedRevision = expectedRevision, Draft = draft,
        });
    }

    private TextBox[] Fields() => [_title, _decision, _rationale, _reference, _excerpt];
    private static void SetFieldError(TextBox field, string? error)
    {
        if (field is ArcInput input) input.ErrorMessage = error;
        else if (field is Textarea textarea) textarea.ErrorMessage = error;
    }
    private static TextBlock Text(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap };
    private static Textarea MultiLine(string label)
    {
        var input = new Textarea { Label = label };
        return input;
    }
    private static ArcButton Button(string label, Action action)
    {
        var button = new ArcButton { Content = label, Variant = ButtonVariant.Secondary };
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
    private static string StateLabel(string state) => state switch
    {
        "candidate" => "待审核", "enabled" => "已启用", "revoked" => "已停用", _ => state,
    };
}
