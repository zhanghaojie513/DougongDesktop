using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 内联审批卡片：工具预览 + 四档决策 + 倒计时。
/// </summary>
/// <remarks>
/// <b>为什么在消息流里而不是弹窗</b>：弹窗会遮住用户正要判断的上下文——
/// 你要判断"这个 rm 该不该跑"，需要能看到模型刚说了什么。dsh 与 Codex
/// 都把审批做成消息流里的一行。
/// <para>
/// <b>四档决策的原因</b>：只给"允许/拒绝"会让用户在两难间被迫选"拒绝后重来"。
/// 「本会话允许」解决"同一个读文件调用问了十遍"，「拒绝并停止」解决
/// "模型方向整个错了，别再往下跑"。
/// </para>
/// <para>
/// <b>倒计时必须显示</b>：审批 5 分钟过期，不显示的话用户会以为
/// "点了没反应"，实际是已经过期了。过期后按钮变灰不可点，且写明原因——
/// 不能只把按钮禁用而不说为什么。
/// </para>
/// </remarks>
public sealed class ApprovalCard : UserControl
{
    private readonly ApprovalRequest _request;
    private readonly TextBlock _countdown;
    private readonly DispatcherTimer _timer;
    private readonly WrapPanel _buttons;
    private readonly TextBlock _resolved;

    private bool _answered;
    private bool _urgent;

    /// <summary>用户做出决策。参数是决策与理由。</summary>
    public event Action<ApprovalDecision, string?>? Decided;

    /// <summary>请求 Id。宿主用它把答复配对回引擎。</summary>
    public string RequestId => _request.RequestId;

    /// <summary>是否已答复或已过期。</summary>
    public bool IsResolved => _answered || IsExpired;

    /// <summary>是否已过期。</summary>
    public bool IsExpired => DateTimeOffset.Now >= _request.ExpiresAt;

    public ApprovalCard(ApprovalRequest request)
    {
        _request = request;

        _countdown = new TextBlock
        {
            FontSize = 11,
            FontFamily = DshTheme.MonoFont,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        DshTheme.Bind(_countdown, () =>
            _countdown.Foreground = DshTheme.Brush(_urgent ? DshTheme.Danger : DshTheme.LabelSecondary));

        _resolved = new TextBlock
        {
            FontSize = 12,
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(_resolved, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        _buttons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 6,
            LineSpacing = 6,
            Margin = new Thickness(0, 8, 0, 0),
        };

        BuildButtons();

        var frame = new Border
        {
            Margin = new Thickness(12, 6),
            Padding = new Thickness(12, 10),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    BuildHeader(),
                    BuildPreview(),
                    _buttons,
                    _resolved,
                },
            },
        };
        // 审批用警示色边框而不是重填充：深浅主题均走语义 token 响应式绑定
        DshTheme.Bind(frame, Border.BorderBrushProperty, () => DshTheme.Warning);
        DshTheme.Bind(frame, Border.BackgroundProperty, () => DshTheme.WithAlpha(DshTheme.Warning, DshTheme.IsDark ? (byte)22 : (byte)16));
        Content = frame;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !IsResolved)
            {
                e.Handled = true;
                Resolve(ApprovalDecision.Deny, "用户取消");
            }
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        Tick();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Tick();
        if (!IsResolved)
            _timer.Start();
    }

    private Control BuildHeader()
    {
        var titleText = $"需要批准：{_request.ToolName}";
        var title = new TextBlock
        {
            Text = titleText,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(title, titleText);

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(title, 0);
        row.Children.Add(title);
        Grid.SetColumn(_countdown, 1);
        row.Children.Add(_countdown);

        // 不可撤销的副作用单独标出来：图标 + 语义文字，不靠纯色或裸 emoji
        if (!_request.MayHaveIrreversibleEffects) return row;

        var warnIcon = new LucideIcon
        {
            Kind = LucideIconKind.TriangleAlert,
            Size = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var warnLabel = new TextBlock
        {
            Text = "这个操作可能无法撤销。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(warnIcon, LucideIcon.ForegroundProperty, () => DshTheme.Danger);
        DshTheme.Bind(warnLabel, TextBlock.ForegroundProperty, () => DshTheme.Danger);

        var warnRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 5,
        };
        Grid.SetColumn(warnIcon, 0);
        Grid.SetColumn(warnLabel, 1);
        warnRow.Children.Add(warnIcon);
        warnRow.Children.Add(warnLabel);

        return new StackPanel
        {
            Spacing = 4,
            Children = { row, warnRow },
        };
    }

    /// <summary>
    /// 工具预览：显示将要执行的命令 / 路径，不只是工具名。
    /// </summary>
    private Control BuildPreview()
    {
        var stack = new StackPanel { Spacing = 2 };

        if (_request.Summary is { Length: > 0 })
        {
            var summary = new TextBlock
            {
                Text = _request.Summary,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(summary, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            stack.Children.Add(summary);
        }

        foreach (var (key, value) in ParseArguments(_request.ArgumentsJson))
        {
            stack.Children.Add(new TextBlock
            {
                Text = $"{key}  {value}",
                FontFamily = DshTheme.MonoFont,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        // 限制预览最大高度，防止 write_file 等大参数卡片把决策按钮顶出视口
        return new ScrollArea
        {
            MaxHeight = 180,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            Content = stack,
        };
    }

    private static List<(string Key, string Value)> ParseArguments(string json)
    {
        var result = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(json)) return result;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            // 坏 JSON 也要给出来：审批时"看不到参数"比"参数格式差"更危险
            result.Add(("(无法解析的参数)", json));
            return result;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                result.Add(("(参数)", json));
                return result;
            }

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                result.Add((prop.Name, prop.Value.ValueKind == JsonValueKind.String
                    ? prop.Value.GetString() ?? ""
                    : prop.Value.GetRawText()));
            }
        }

        return result;
    }

    /// <summary>
    /// 四档决策按钮。
    /// </summary>
    /// <remarks>
    /// <b>拒绝不是主按钮</b>：审批的默认预期是"允许"，但代价必须可见。
    /// 「拒绝并停止」放在最后且用不同样式，避免误点——它的后果比"拒绝"
    /// 重得多（整个回合终止，模型无法自我纠正）。
    /// </remarks>
    private void BuildButtons()
    {
        _buttons.Children.Add(MakeButton("允许一次", ButtonVariant.Primary,
            () => Resolve(ApprovalDecision.AllowOnce, null)));

        _buttons.Children.Add(MakeButton("本会话允许", ButtonVariant.Secondary,
            () => Resolve(ApprovalDecision.AllowForSession, null)));

        _buttons.Children.Add(MakeButton("拒绝", ButtonVariant.Secondary,
            () => Resolve(ApprovalDecision.Deny, "用户拒绝")));

        _buttons.Children.Add(MakeButton("拒绝并停止", ButtonVariant.Danger,
            () => Resolve(ApprovalDecision.DenyAndStop, "用户拒绝并要求停止")));
    }

    private TKCode.Arc.Button MakeButton(string text, ButtonVariant variant, Action onClick)
    {
        // Arc Button 靠 Variant 表达主次（默认是 Primary，不能漏设）；
        // 统一使用 ControlSize.Small 与其余交互卡片对齐。
        var button = new TKCode.Arc.Button
        {
            Content = text,
            Variant = variant,
            Size = ControlSize.Small,
        };
        AutomationProperties.SetName(button, text);

        button.Click += (_, _) =>
        {
            // 连点防护第一层：已经答复过的卡片不再产生第二次授权。
            // 这是**界面侧**的保险，引擎侧另有一层（重复答复降级为拒绝）。
            if (_answered || IsExpired) return;
            onClick();
        };

        return button;
    }

    private void Resolve(ApprovalDecision decision, string? reason)
    {
        if (_answered) return;   // 重复点击只授权一次

        _answered = true;
        _timer.Stop();
        _buttons.IsVisible = false;

        _resolved.IsVisible = true;
        _resolved.Text = decision switch
        {
            ApprovalDecision.AllowOnce => "已允许本次调用。",
            ApprovalDecision.AllowForSession => "已允许本会话内的同类调用。",
            ApprovalDecision.Deny => "已拒绝。",
            _ => "已拒绝并停止回合。",
        };

        Decided?.Invoke(decision, reason);
    }

    /// <summary>每秒刷新倒计时；过期就禁用按钮并写明原因。</summary>
    private void Tick()
    {
        if (_answered)
        {
            _timer.Stop();
            return;
        }

        var left = _request.ExpiresAt - DateTimeOffset.Now;

        if (left <= TimeSpan.Zero)
        {
            _timer.Stop();

            // 过期：按钮禁用 + 说明原因。只禁用不解释，用户会以为点不动是 bug
            _buttons.IsEnabled = false;
            _resolved.IsVisible = true;
            _resolved.Text = "审批已过期，这条请求不能再答复。";
            _countdown.Text = "已过期";
            _urgent = true;
            _countdown.Foreground = DshTheme.Brush(DshTheme.Danger);

            return;
        }

        _countdown.Text = left.TotalSeconds >= 60
            ? $"{(int)left.TotalMinutes}:{left.Seconds:00} 后过期"
            : $"{left.TotalSeconds:0} 秒后过期";

        // 最后 30 秒变红：还剩多久直接影响用户要不要现在处理（保持 100% 不透明度保证对比度）
        var urgent = left.TotalSeconds <= 30;
        if (urgent != _urgent)
        {
            _urgent = urgent;
            _countdown.Foreground = DshTheme.Brush(_urgent ? DshTheme.Danger : DshTheme.LabelSecondary);
        }
    }

    /// <summary>页面卸载时停表，避免定时器持有已移除的控件。</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }
}
