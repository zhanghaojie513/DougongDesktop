using DougongDesktop.Ipc;

namespace DougongDesktop.Ui.Core;

/// <summary>输入区目标条带的视图模型（纯数据，P8d D6）。</summary>
public sealed record GoalStripView(
    bool IsVisible,
    GoalPhaseKind Phase,
    string PhaseLabel,
    string Objective,
    string RoundSummary,
    string? BlockedDetail,
    bool CanPause,
    bool CanResume,
    bool CanComplete,
    bool CanClear);

/// <summary>
/// 把 <see cref="SessionGoalSnapshot"/> 投影成输入区目标条带的展示文案与动作可用性（P8d D6）。
/// </summary>
public static class GoalStripProjection
{
    public static GoalStripView Hidden { get; } = new(
        IsVisible: false,
        Phase: GoalPhaseKind.Active,
        PhaseLabel: string.Empty,
        Objective: string.Empty,
        RoundSummary: string.Empty,
        BlockedDetail: null,
        CanPause: false,
        CanResume: false,
        CanComplete: false,
        CanClear: false);

    public static GoalStripView Project(SessionGoalSnapshot? goal)
    {
        if (goal is null || string.IsNullOrWhiteSpace(goal.Objective))
            return Hidden;

        var phaseLabel = goal.Phase switch
        {
            GoalPhaseKind.Active => "进行中",
            GoalPhaseKind.Paused => "已暂停",
            GoalPhaseKind.Blocked => "已阻塞",
            GoalPhaseKind.Complete => "已完成",
            _ => goal.Phase.ToString(),
        };

        var roundSummary = goal.MaxGoalRounds > 0
            ? (goal.RoundsStarted >= goal.MaxGoalRounds
                ? $"第 {goal.RoundsStarted}/{goal.MaxGoalRounds} 轮 · 已达上限"
                : $"第 {goal.RoundsStarted}/{goal.MaxGoalRounds} 轮")
            : $"第 {goal.RoundsStarted} 轮";

        string? blockedDetail = null;
        if (goal.Phase == GoalPhaseKind.Blocked)
        {
            if (!string.IsNullOrWhiteSpace(goal.BlockedCode) && !string.IsNullOrWhiteSpace(goal.BlockedMessage))
                blockedDetail = $"阻塞原因（{goal.BlockedCode}）：{goal.BlockedMessage}";
            else if (!string.IsNullOrWhiteSpace(goal.BlockedMessage))
                blockedDetail = $"阻塞原因：{goal.BlockedMessage}";
            else if (!string.IsNullOrWhiteSpace(goal.BlockedCode))
                blockedDetail = $"阻塞原因：{goal.BlockedCode}";
        }

        return new GoalStripView(
            IsVisible: true,
            Phase: goal.Phase,
            PhaseLabel: phaseLabel,
            Objective: goal.Objective.Trim(),
            RoundSummary: roundSummary,
            BlockedDetail: blockedDetail,
            CanPause: goal.Phase == GoalPhaseKind.Active,
            CanResume: goal.Phase is GoalPhaseKind.Paused or GoalPhaseKind.Blocked,
            CanComplete: goal.Phase is GoalPhaseKind.Active or GoalPhaseKind.Paused,
            CanClear: true);
    }
}
