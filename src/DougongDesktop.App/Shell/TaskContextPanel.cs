using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using DougongDesktop.Presentation;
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
    private readonly TaskContextViewModel _viewModel = new();
    public event Action<TaskContextCommand>? Requested;

    public TaskContextPanel()
    {
        _query.TextChanged += (_, _) => _viewModel.Query = _query.Text ?? "";
        _handoff.TextChanged += (_, _) => _viewModel.Handoff = _handoff.Text ?? "";
        _viewModel.Requested += command => Requested?.Invoke(command);
        _viewModel.PropertyChanged += (_, change) =>
        {
            switch (change.PropertyName)
            {
                case nameof(TaskContextViewModel.Query):
                    _query.Text = _viewModel.Query; break;
                case nameof(TaskContextViewModel.Handoff):
                    _handoff.Text = _viewModel.Handoff; break;
                case nameof(TaskContextViewModel.HandoffError):
                    _handoff.ErrorMessage = _viewModel.HandoffError; break;
                case nameof(TaskContextViewModel.Status):
                    _status.Text = _viewModel.Status; break;
                case nameof(TaskContextViewModel.Current):
                case nameof(TaskContextViewModel.CanPreview):
                    RenderCurrent(); break;
            }
        };
        ArcTokens.Bind(_body, StackPanel.SpacingProperty, ArcDesignTokenKind.Space3);
        // Spacing tokens are doubles; convert the live bound value to Thickness instead of binding incompatible types.
        ArcTokens.Bind(this, GutterProperty, ArcDesignTokenKind.Space3);
        _preview.Click += (_, _) => _viewModel.Preview();
        _body.Children.Add(Text("本轮参考资料"));
        _body.Children.Add(_status); _body.Children.Add(_query); _body.Children.Add(_handoff); _body.Children.Add(_preview);
        Content = _body;
        RenderCurrent();
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GutterProperty) _body.Margin = new Thickness(GetValue(GutterProperty));
    }
    public void SetSession(string? session, string workspace) => _viewModel.SetSession(session, workspace);
    public void Apply(TaskContextEvent? result) => _viewModel.Apply(result);
    public void SetRunning(bool running, string turnId) => _viewModel.SetRunning(running, turnId);
    public void LinkHandoff(ContextHandoffReference reference) => _viewModel.LinkHandoff(reference);
    public void ShowTransportError(string requestId) => _viewModel.ShowTransportError(requestId);

    private void RenderCurrent()
    {
        var result = _viewModel.Current;
        while (_body.Children.Count > 5) _body.Children.RemoveAt(5);
        _preview.IsEnabled = _viewModel.CanPreview;
        if (result is null)
        {
            _body.Children.Add(new EmptyState { Title = "尚无本轮资料", Description = "每轮按当前任务重新检索，空查询不召回决策。", Size = ControlSize.Small });
            return;
        }
        foreach (var item in result.Items)
        {
            _body.Children.Add(Text($"{item.Title}\n{item.Kind} · {item.Id}@{item.Revision}" + (item.Truncated ? " · 已裁剪" : "")));
            _body.Children.Add(Text(item.Text));
            foreach (var source in item.Sources) _body.Children.Add(Text($"来源：{source.Reference}\n摘录：{source.Excerpt}"));
            if (item.Review is not null) _body.Children.Add(Text("本轮复核：" + item.Review));
            var exclude = Button("下轮排除此项", () => _viewModel.Exclude(item.Key));
            exclude.IsEnabled = _viewModel.CanPreview;
            _body.Children.Add(exclude);
        }
        if (result.Items.Count == 0 && result.State != "assembling")
            _body.Children.Add(new EmptyState { Title = "没有可用资料", Description = "请使用具体任务检索，或检查关联交接是否已确认。", Size = ControlSize.Small });
        foreach (var omission in result.Omissions) _body.Children.Add(Text($"省略 {omission.Key}：{TaskContextViewModel.OmissionReason(omission.Reason)}"));
        if (result.ExcludedKeys.Count > 0) _body.Children.Add(Button("清除排除项", _viewModel.ClearExclusions));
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
}
