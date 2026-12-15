using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 输入区顶部的会话目标条带（P8d D6：composer 上下文条带）。
/// </summary>
/// <remarks>
/// <b>无目标时不占位</b>（<c>IsVisible = false</c>），避免在普通短对话里凭空多出一条横杠；
/// 当模型调用 <c>create_goal</c> / <c>update_goal</c> 或用户设置会话目标后紧贴输入区上沿浮现，
/// 展示目标摘要、阶段徽章、轮次预算与快捷操作（暂停 / 继续 / 完成 / 清除）。
/// </remarks>
public sealed class GoalStripBar : UserControl
{
    private readonly Border _phaseBadge;
    private readonly TextBlock _phaseText;
    private readonly TextBlock _objectiveText;
    private readonly TextBlock _roundText;
    private readonly TextBlock _blockedText;
    private readonly ArcButton _editButton;
    private readonly ArcButton _pauseButton;
    private readonly ArcButton _resumeButton;
    private readonly ArcButton _completeButton;
    private readonly ArcButton _clearButton;

    /// <summary>用户点击条带上的快捷动作按钮。</summary>
    public event Action<GoalCommandAction>? ActionRequested;

    /// <summary>用户点击条带上的「编辑」按钮，请求修改目标内容。</summary>
    public event Action<SessionGoalSnapshot?>? EditRequested;

    /// <summary>当前展示的目标快照；无目标时为 null。</summary>
    public SessionGoalSnapshot? CurrentGoal { get; private set; }

    /// <summary>最近一次投影结果（供无头检查断言状态）。</summary>
    public GoalStripView CurrentView { get; private set; } = GoalStripProjection.Hidden;

    public ArcButton EditButton => _editButton;
    public ArcButton PauseButton => _pauseButton;
    public ArcButton ResumeButton => _resumeButton;
    public ArcButton CompleteButton => _completeButton;
    public ArcButton ClearButton => _clearButton;

    public GoalStripBar()
    {
        IsVisible = false;

        _phaseText = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _phaseBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _phaseText,
        };

        _objectiveText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        DshTheme.Bind(_objectiveText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        _roundText = new TextBlock
        {
            FontSize = 11,
            FontFamily = DshTheme.MonoFont,
            FontFeatures = new FontFeatureCollection { new FontFeature { Tag = "tnum", Value = 1 } },
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(_roundText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        _blockedText = new TextBlock
        {
            FontSize = 11,
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(20, 2, 0, 0),
        };
        DshTheme.Bind(_blockedText, TextBlock.ForegroundProperty, () => DshTheme.WarningText);

        _editButton = new ArcButton
        {
            Content = "编辑",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };
        _editButton.Click += (_, _) => EditRequested?.Invoke(CurrentGoal);

        _pauseButton = MakeActionButton("暂停", GoalCommandAction.Pause);
        _resumeButton = MakeActionButton("继续", GoalCommandAction.Resume);
        _completeButton = MakeActionButton("完成", GoalCommandAction.Complete);
        _clearButton = MakeActionButton("清除", GoalCommandAction.Clear);

        var leftInfo = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"),
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var icon = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.Target,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(icon, TKCode.Arc.Icons.Lucide.LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
        Grid.SetColumn(icon, 0);
        leftInfo.Children.Add(icon);

        Grid.SetColumn(_phaseBadge, 1);
        leftInfo.Children.Add(_phaseBadge);

        Grid.SetColumn(_objectiveText, 2);
        leftInfo.Children.Add(_objectiveText);

        Grid.SetColumn(_roundText, 3);
        leftInfo.Children.Add(_roundText);

        var actions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 4,
            LineSpacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _editButton, _pauseButton, _resumeButton, _completeButton, _clearButton },
        };

        var topRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
        };
        Grid.SetColumn(leftInfo, 0);
        topRow.Children.Add(leftInfo);
        Grid.SetColumn(actions, 1);
        topRow.Children.Add(actions);

        var frame = new Border
        {
            Margin = new Thickness(0, 0, 0, 6),
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 2,
                Children = { topRow, _blockedText },
            },
        };
        DshTheme.Bind(frame, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(frame, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(_phaseBadge, ApplyPhaseColors);
        Content = frame;
    }

    private void ApplyPhaseColors()
    {
        var badgeColor = CurrentView.Phase switch
        {
            GoalPhaseKind.Active => DshTheme.Accent,
            GoalPhaseKind.Blocked => DshTheme.WarningText,
            GoalPhaseKind.Complete => DshTheme.Success,
            _ => DshTheme.LabelSecondary,
        };
        _phaseBadge.Background = DshTheme.Brush(DshTheme.WithAlpha(badgeColor, 26));
        _phaseText.Foreground = DshTheme.Brush(badgeColor);
    }

    /// <summary>按会话目标快照刷新条带；传入 null 时隐藏不占位。</summary>
    public void Apply(SessionGoalSnapshot? goal)
    {
        CurrentGoal = goal;
        var view = GoalStripProjection.Project(goal);
        CurrentView = view;
        IsVisible = view.IsVisible;

        if (!view.IsVisible)
            return;

        _phaseText.Text = view.PhaseLabel;
        _objectiveText.Text = view.Objective;
        _roundText.Text = view.RoundSummary;
        ApplyPhaseColors();

        _blockedText.Text = view.BlockedDetail;
        _blockedText.IsVisible = !string.IsNullOrWhiteSpace(view.BlockedDetail);

        _editButton.IsVisible = view.IsVisible;
        _pauseButton.IsVisible = view.CanPause;
        _resumeButton.IsVisible = view.CanResume;
        _completeButton.IsVisible = view.CanComplete;
        _clearButton.IsVisible = view.CanClear;
    }

    private ArcButton MakeActionButton(string label, GoalCommandAction action)
    {
        var btn = new ArcButton
        {
            Content = label,
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };
        btn.Click += (_, _) => ActionRequested?.Invoke(action);
        return btn;
    }
}
