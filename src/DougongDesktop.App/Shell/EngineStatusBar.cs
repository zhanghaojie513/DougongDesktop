using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.App.Services;
using DougongDesktop.Ipc;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 引擎状态条：一个色点 + 状态词 + 模型名。
/// </summary>
/// <remarks>
/// <b>与状态胶囊的分工</b>：胶囊回答"这一轮进行到哪了"（计时、步骤、是否在等我），
/// 状态条回答"引擎本身活着吗、用的是哪个模型"。两者都在底部，但一个是回合级、
/// 一个是进程级，混在一起会让"引擎挂了"和"模型想得久"看起来一样。
/// <para>
/// <b>为什么模型名必须显示</b>：多提供商场景下，同一句话发给不同模型的结果差异很大。
/// 用户排查"回答怎么变差了"时，第一件要确认的事就是"现在到底连的哪个模型"。
/// 让用户去翻配置文件才能看到，等于没有这个信息。
/// </para>
/// </remarks>
public sealed class EngineStatusBar : UserControl
{
    private enum Tone { Success, Warning, Danger, Neutral }

    private readonly Ellipse _dot;
    private readonly TextBlock _text;
    private Tone _tone = Tone.Neutral;

    public EngineStatusBar()
    {
        _dot = new Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };

        _text = new TextBlock
        {
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Text = "未连接",
        };
        DshTheme.Bind(_text, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        DshTheme.Bind(_dot, Shape.FillProperty, () => ResolveColor(_tone));

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_dot, 0);
        Grid.SetColumn(_text, 1);
        row.Children.Add(_dot);
        row.Children.Add(_text);

        Content = row;
        SetConnection(EngineConnectionState.Disconnected, null);
    }

    /// <summary>收起态下隐藏文字只保留状态色点与悬停提示，避免在 56/64px 轨道内硬裁切。</summary>
    public void SetCompact(bool compact) => _text.IsVisible = !compact;

    /// <summary>连接状态变化（还没收到引擎自报状态时用这个）。</summary>
    public void SetConnection(EngineConnectionState state, string? detail)
    {
        if (state is EngineConnectionState.Disconnected
            or EngineConnectionState.Starting
            or EngineConnectionState.Connecting)
        {
            _modelName = null;
        }

        var (text, tone) = state switch
        {
            EngineConnectionState.Connected => ("已连接", Tone.Success),
            EngineConnectionState.Connecting => ("连接中…", Tone.Neutral),
            EngineConnectionState.Starting => ("启动引擎…", Tone.Neutral),
            EngineConnectionState.Failed => (string.IsNullOrWhiteSpace(detail) ? "连接失败" : detail, Tone.Danger),
            _ => (string.IsNullOrWhiteSpace(detail) ? "未连接" : detail, Tone.Neutral),
        };

        Apply(text, tone);
    }

    /// <summary>
    /// 引擎自报状态（<see cref="EngineStatusEvent"/>）。
    /// </summary>
    /// <remarks>
    /// <b>模型名为空时保留上一次的值</b>：引擎在 Failed 时可能不上报模型名，
    /// 那时把已显示的模型名抹掉，会让用户失去"失败前用的是哪个模型"这个关键线索。
    /// </remarks>
    public void SetEngineState(EngineState state, string? modelName, string? detail)
    {
        if (modelName is { Length: > 0 }) _modelName = modelName;

        var (word, tone) = state switch
        {
            EngineState.Ready => ("就绪", Tone.Success),
            EngineState.Busy => ("工作中", Tone.Warning),
            EngineState.Failed => ("失败", Tone.Danger),
            _ => ("启动中", Tone.Neutral),
        };

        // 失败时优先显示具体原因，否则用户只知道"坏了"不知道为什么
        var text = state == EngineState.Failed && !string.IsNullOrWhiteSpace(detail)
            ? $"{word}：{detail}"
            : word;

        Apply(text, tone);
    }

    /// <summary>最近一次已知的模型名。</summary>
    private string? _modelName;

    private void Apply(string text, Tone tone)
    {
        _tone = tone;
        _dot.Fill = DshTheme.Brush(ResolveColor(tone));
        var full = _modelName is { Length: > 0 } ? $"{text} · {_modelName}" : text;
        _text.Text = full;
        ToolTip.SetTip(this, full);
        AutomationProperties.SetName(this, $"引擎状态：{full}");
    }

    private static Color ResolveColor(Tone tone) => tone switch
    {
        Tone.Success => DshTheme.Success,
        Tone.Warning => DshTheme.WarningText,
        Tone.Danger => DshTheme.Danger,
        _ => DshTheme.LabelTertiary,
    };
}
