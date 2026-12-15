using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcButton = TKCode.Arc.Button;
using IpcFeedbackRating = DougongDesktop.Ipc.FeedbackRating;
using ArcFeedbackRating = TKCode.Arc.FeedbackRating;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 助手消息尾部的动作与反馈行（1:1 对齐 DSH <c>TurnTailNodeView</c> + <c>MessageIconActions</c> +
/// <c>MessageFeedbackActions</c> + <c>dsh-context</c> <c>context-jump</c> + <c>TurnUsagePanel</c>）：
/// 复制 + 赞/踩（含原因 chips 与可选备注）+ 上下文跳转（≡）+ 在新对话中分支（⑂）+ 本轮用量胶囊（用量 X tok）+ 日期感知时间戳（12月7日 15:31）。
/// </summary>
public sealed class FeedbackBar : UserControl
{
    private readonly string _itemId;
    private readonly string? _turnId;
    private readonly bool _isTurnTail;
    private readonly FeedbackActions _actions;
    private readonly ArcButton? _readAloudBtn;
    private readonly Avalonia.Controls.Button _contextJumpBtn;
    private readonly Avalonia.Controls.Button _branchBtn;
    private readonly LucideIcon _branchIcon;
    private readonly Avalonia.Controls.Button _turnUsageBtn;
    private readonly TextBlock _turnUsageLabel;
    private readonly TextBlock? _timestampText;

    private TurnUsageInfo? _turnUsage;
    private bool _branchAvailable;
    private bool _branchHovered;
    private bool _usageHovered;
    private bool _usageOpen;

    /// <summary>用户提交了评分或反馈细节。</summary>
    public event Action<string, IpcFeedbackRating, string?>? Submitted;

    /// <summary>用户点击「朗读回复」（实验性插件 <c>read-aloud</c> 开启时可见）。</summary>
    public event Action<string>? ReadAloudRequested;

    /// <summary>用户点击「在上下文中查看」（对齐 DSH <c>dsh-context</c> 的 <c>context-jump</c>）。</summary>
    public event Action<string>? ContextJumpRequested;

    /// <summary>用户点击「在新对话中分支」（对齐 DSH <c>MessageIconActions</c> 的 <c>onBranch</c>）。</summary>
    public event Action<string?, string>? BranchRequested;

    /// <summary>踩的理由。用短词，方便后续统计，也保证窄屏最多折两行。</summary>
    private static readonly string[] DownReasons = ["不准确", "没帮上忙", "太啰嗦", "跑题了"];

    private static readonly ResponseFeedbackLabels ChineseLabels = new()
    {
        GoodResponse = "有帮助",
        BadResponse = "没帮助",
        NegativeTitle = "这条回复有什么问题？",
        PositiveTitle = "哪些方面有帮助？",
        Other = "其他",
        OtherPlaceholder = "告诉我们具体哪里不对…",
        Submit = "提交",
        Send = "发送",
        Skip = "跳过",
        Cancel = "取消",
        Close = "关闭",
        TryAgain = "重试",
        Note = "补充说明",
        Thanks = "感谢反馈",
        ThanksMessage = "已记录你的反馈。",
        SendFailed = "反馈提交失败",
        RatingFailed = "评分保存失败",
        Sending = "正在提交…",
        RatedUp = "已标记为有帮助",
        RatedDown = "已标记为没帮助",
        RatingCleared = "已取消评分",
        CopyReply = "复制回复",
    };

    public FeedbackBar(
        string itemId,
        string? copyText = null,
        DateTimeOffset? timestamp = null,
        IpcFeedbackRating initialRating = IpcFeedbackRating.None,
        bool readAloudEnabled = false,
        string? turnId = null,
        bool isTurnTail = true,
        bool branchAvailable = true,
        TurnUsageInfo? turnUsage = null,
        bool showContextJump = true)
    {
        _itemId = itemId;
        _turnId = turnId;
        _isTurnTail = isTurnTail;
        _branchAvailable = branchAvailable;
        _turnUsage = turnUsage;

        _actions = new FeedbackActions
        {
            MessageId = itemId,
            Rating = MapToArcRating(initialRating),
            NegativeReasons = DownReasons,
            PositiveReasons = [],
            AllowComment = true,
            CommentPlaceholder = "补充细节（可选）",
            PrivacyNote = null,
            ThanksMessage = "已记录你的反馈。",
            Labels = ChineseLabels,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(-4, 6, 0, 0),
        };

        if (!string.IsNullOrEmpty(copyText))
        {
            var copyBtn = new CopyButton
            {
                Value = copyText,
                IsIconOnly = true,
                Variant = CopyButtonVariant.Plain,
                Label = "复制回复",
                CopiedLabel = "已复制",
                FailedLabel = "复制失败",
                ResetAfter = TimeSpan.FromMilliseconds(ConversationMetrics.CopyFeedbackMs),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(copyBtn, "复制");
            AutomationProperties.SetAutomationId(copyBtn, "FeedbackCopyButton");
            AutomationProperties.SetName(copyBtn, "复制回复");

            var speakIcon = new LucideIcon { Kind = LucideIconKind.Volume2, Size = 15 };
            DshTheme.Bind(speakIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);
            _readAloudBtn = new ArcButton
            {
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Width = 28,
                Height = 28,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Center,
                Content = speakIcon,
                IsVisible = readAloudEnabled,
            };
            ToolTip.SetTip(_readAloudBtn, "朗读回复");
            AutomationProperties.SetAutomationId(_readAloudBtn, "FeedbackReadAloudButton");
            AutomationProperties.SetName(_readAloudBtn, "朗读回复");
            var capturedText = copyText;
            _readAloudBtn.Click += (_, _) => ReadAloudRequested?.Invoke(capturedText);

            _actions.Leading = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { copyBtn, _readAloudBtn },
            };
        }

        // ── Trailing（对齐 DSH MessageIconActions + dsh-context context-jump + TurnUsagePanel + formatMessageClock）──
        // 1) 上下文跳转按钮（≡，精确复刻 dsh-context/lib/client.js 的三横杠 16×16 几何）
        var jumpBars = BuildContextJumpIcon(out var jumpRects);
        var jumpHovered = false;
        _contextJumpBtn = CreateIconActionButton("FeedbackContextJumpButton", "在上下文中查看", jumpBars);
        _contextJumpBtn.IsVisible = showContextJump;
        void RefreshJumpChrome()
        {
            _contextJumpBtn.Background = jumpHovered
                ? DshTheme.Brush(DshTheme.InteractiveHover)
                : Brushes.Transparent;
            var fg = DshTheme.Brush(jumpHovered ? DshTheme.LabelSecondary : DshTheme.LabelTertiary);
            foreach (var r in jumpRects) r.Fill = fg;
        }
        DshTheme.Bind(_contextJumpBtn, RefreshJumpChrome);
        _contextJumpBtn.PointerEntered += (_, _) => { jumpHovered = true; RefreshJumpChrome(); };
        _contextJumpBtn.PointerExited += (_, _) => { jumpHovered = false; RefreshJumpChrome(); };
        _contextJumpBtn.Click += (_, _) => ContextJumpRequested?.Invoke(_itemId);

        // 2) 在新对话中分支按钮（对齐 DSH IconBranchOutlineRegular）
        _branchIcon = new LucideIcon { Kind = LucideIconKind.GitBranch, Size = 15, VerticalAlignment = VerticalAlignment.Center };
        _branchBtn = CreateIconActionButton("FeedbackBranchButton", "在新对话中分支", _branchIcon);
        DshTheme.Bind(_branchBtn, RefreshBranchChrome);
        _branchBtn.PointerEntered += (_, _) => { _branchHovered = true; RefreshBranchChrome(); };
        _branchBtn.PointerExited += (_, _) => { _branchHovered = false; RefreshBranchChrome(); };
        _branchBtn.Click += (_, _) =>
        {
            if (_branchAvailable)
                BranchRequested?.Invoke(_turnId, _itemId);
        };
        RefreshBranchChrome();

        // 3) 本轮用量胶囊（对齐 DSH TurnUsagePanel.module.css: 28px 高, padding 6px 8px, 15px Database + "用量 X tok"）
        var dbIcon = new LucideIcon { Kind = LucideIconKind.Database, Size = 14, VerticalAlignment = VerticalAlignment.Center };
        _turnUsageLabel = new TextBlock
        {
            FontSize = 12,
            FontFeatures = new FontFeatureCollection { new FontFeature { Tag = "tnum", Value = 1 } },
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(dbIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);
        DshTheme.Bind(_turnUsageLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

        _turnUsageBtn = new Avalonia.Controls.Button
        {
            Theme = DshPopupSurface.MenuItemTheme,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            IsVisible = false,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { dbIcon, _turnUsageLabel },
            },
        };
        AutomationProperties.SetAutomationId(_turnUsageBtn, "FeedbackTurnUsageButton");
        AutomationProperties.SetName(_turnUsageBtn, "本轮用量");
        ToolTip.SetTip(_turnUsageBtn, "本轮用量");
        DshTheme.Bind(_turnUsageBtn, RefreshUsageChrome);
        _turnUsageBtn.PointerEntered += (_, _) => { _usageHovered = true; RefreshUsageChrome(); };
        _turnUsageBtn.PointerExited += (_, _) => { _usageHovered = false; RefreshUsageChrome(); };
        _turnUsageBtn.Click += (_, _) => ShowTurnUsageDialog();

        // 4) endInfo 组（margin-left: 8px, gap: 8px，承载 TurnUsagePanel + 日期感知时间戳）
        var endInfo = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _turnUsageBtn },
        };

        if (timestamp is { } at)
        {
            _timestampText = new TextBlock
            {
                Text = FormatMessageClock(at),
                FontSize = 12,
                FontFeatures = new FontFeatureCollection { new FontFeature { Tag = "tnum", Value = 1 } },
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(_timestampText, "FeedbackTimestamp");
            DshTheme.Bind(_timestampText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            endInfo.Children.Add(_timestampText);
        }

        _actions.Trailing = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _contextJumpBtn, _branchBtn, endInfo },
        };

        UpdateTurnUsage(turnUsage);

        _actions.FeedbackHandler = (submission, _) =>
        {
            var rating = MapRating(submission.Rating);
            var reason = FormatReason(submission.Reasons, submission.Comment);
            Submitted?.Invoke(_itemId, rating, reason);
            return Task.CompletedTask;
        };

        Content = _actions;
    }

    /// <summary>所属回合 Id（供实时用量更新与分支操作匹配）。</summary>
    public string? TurnId => _turnId;

    /// <summary>是否为本回合尾部最终助手消息（只有尾消息承接本轮用量胶囊与可点击分支按钮）。</summary>
    public bool IsTurnTail => _isTurnTail;

    /// <summary>当前评分，供诊断。</summary>
    public IpcFeedbackRating Rating => MapRating(_actions.Rating);

    /// <summary>本轮用量胶囊当前显示文案（空串表示暂无实测用量）。</summary>
    public string TurnUsageText => _turnUsageBtn.IsVisible ? (_turnUsageLabel.Text ?? string.Empty) : string.Empty;

    /// <summary>日期感知时间戳当前显示文案。</summary>
    public string TimestampText => _timestampText?.Text ?? string.Empty;

    /// <summary>分支按钮当前是否可点击。</summary>
    public bool IsBranchAvailable => _branchAvailable;

    /// <summary>动态切换朗读按钮显隐（对应实验性插件 <c>read-aloud</c>）。</summary>
    public void SetReadAloudVisible(bool visible)
    {
        if (_readAloudBtn is not null)
            _readAloudBtn.IsVisible = visible;
    }

    /// <summary>动态更新分支按钮可用状态（对齐 DSH <c>branchUnavailable</c>）。</summary>
    public void SetBranchAvailable(bool available)
    {
        if (_branchAvailable == available) return;
        _branchAvailable = available;
        RefreshBranchChrome();
    }

    /// <summary>实时更新本轮用量胶囊（仅当存在真实实测 Token 时显示，绝不伪造数据）。</summary>
    public void UpdateTurnUsage(TurnUsageInfo? usage)
    {
        _turnUsage = usage;
        var total = usage?.EffectiveTotalTokens ?? 0;
        if (total > 0 && _isTurnTail)
        {
            var text = $"用量 {ComposerStatsBar.FormatCompactTokens(total)} tok";
            _turnUsageLabel.Text = text;
            _turnUsageBtn.IsVisible = true;
            ToolTip.SetTip(_turnUsageBtn, $"本轮用量 · {total:N0} tok");
            AutomationProperties.SetName(_turnUsageBtn, text);
        }
        else
        {
            _turnUsageLabel.Text = string.Empty;
            _turnUsageBtn.IsVisible = false;
        }
    }

    /// <summary>朗读按钮是否可见，供无头测试断言。</summary>
    public bool IsReadAloudVisible => _readAloudBtn?.IsVisible == true;

    /// <summary>底层 Arc 控件，供诊断与无头检查。</summary>
    public FeedbackActions Inner => _actions;

    /// <summary>
    /// 对齐 DSH <c>message-chrome.ts</c> (<c>formatMessageClock</c>) 的本地日期感知时间戳：
    /// 同一自然日 → <c>HH:mm</c>；同年更早日期 → <c>M月d日 HH:mm</c>（如 <c>12月7日 15:31</c>）；
    /// 跨年 → <c>yyyy年M月d日 HH:mm</c>。
    /// </summary>
    public static string FormatMessageClock(DateTimeOffset timestamp, DateTimeOffset? now = null)
    {
        var local = timestamp.ToLocalTime();
        var refLocal = (now ?? DateTimeOffset.Now).ToLocalTime();
        var clock = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (local.Year == refLocal.Year && local.Month == refLocal.Month && local.Day == refLocal.Day)
            return clock;
        if (local.Year == refLocal.Year)
            return $"{local.Month}月{local.Day}日 {clock}";
        return $"{local.Year}年{local.Month}月{local.Day}日 {clock}";
    }

    private void RefreshBranchChrome()
    {
        _branchBtn.Opacity = _branchAvailable ? 1.0 : 0.4;
        _branchBtn.Cursor = _branchAvailable
            ? new Cursor(StandardCursorType.Hand)
            : Cursor.Default;
        var highlighted = _branchAvailable && _branchHovered;
        _branchBtn.Background = highlighted
            ? DshTheme.Brush(DshTheme.InteractiveHover)
            : Brushes.Transparent;
        _branchIcon.Foreground = DshTheme.Brush(highlighted ? DshTheme.LabelSecondary : DshTheme.LabelTertiary);
        ToolTip.SetTip(
            _branchBtn,
            _branchAvailable ? "在新对话中分支" : "仅可从已完成轮次的最后一条消息分支");
    }

    private void RefreshUsageChrome()
    {
        _turnUsageBtn.Background = _usageHovered || _usageOpen
            ? DshTheme.Brush(DshTheme.InteractiveHover)
            : Brushes.Transparent;
    }

    private void ShowTurnUsageDialog()
    {
        if (_turnUsage is null || _turnUsage.EffectiveTotalTokens <= 0) return;

        var total = _turnUsage.EffectiveTotalTokens;
        var input = Math.Max(0, _turnUsage.InputTokens);
        var output = Math.Max(0, _turnUsage.OutputTokens);
        var cacheRead = Math.Max(0, _turnUsage.CacheReadTokens ?? 0);
        var cacheWrite = Math.Max(0, _turnUsage.CacheWriteTokens ?? 0);
        var uncachedInput = Math.Max(0, input - cacheRead - cacheWrite);

        var rows = new List<(string Label, string Value)>();
        if (!string.IsNullOrWhiteSpace(_turnUsage.ModelName))
            rows.Add(("提供商/模型", _turnUsage.ModelName!));
        if (ComposerStatsBar.FormatCacheHitPercent(cacheRead, Math.Max(input, cacheRead + cacheWrite)) is { } hit)
            rows.Add(("缓存命中", $"{hit}%"));
        rows.Add(("未缓存输入", $"{uncachedInput:N0} tok"));
        if (_turnUsage.CacheReadTokens is not null)
            rows.Add(("缓存读取", $"{cacheRead:N0} tok"));
        if (cacheWrite > 0)
            rows.Add(("缓存写入", $"{cacheWrite:N0} tok"));
        rows.Add(("输出", $"{output:N0} tok"));

        var icon = new LucideIcon { Kind = LucideIconKind.Database, Size = 14, VerticalAlignment = VerticalAlignment.Center };
        var titleTb = new TextBlock { Text = "本轮用量", FontSize = 12, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center };
        var trailingTb = new TextBlock
        {
            Text = $"{total:N0} tok",
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            FontFeatures = new FontFeatureCollection { new FontFeature { Tag = "tnum", Value = 1 } },
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(titleTb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(trailingTb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var titleLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, titleTb },
        };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
        Grid.SetColumn(titleLeft, 0);
        Grid.SetColumn(trailingTb, 1);
        head.Children.Add(titleLeft);
        head.Children.Add(trailingTb);

        var sep = new Border { Height = 0.5, Margin = new Thickness(0, 8, 0, 10) };
        DshTheme.Bind(sep, Border.BackgroundProperty, () => DshTheme.BorderL2);

        var details = new StackPanel { Spacing = 6 };
        foreach (var (label, value) in rows)
        {
            var r = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 16 };
            var l = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var v = new TextBlock
            {
                Text = value,
                FontSize = 12,
                FontFeatures = new FontFeatureCollection { new FontFeature { Tag = "tnum", Value = 1 } },
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(l, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            DshTheme.Bind(v, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            Grid.SetColumn(l, 0);
            Grid.SetColumn(v, 1);
            r.Children.Add(l);
            r.Children.Add(v);
            details.Children.Add(r);
        }

        var body = new StackPanel { MinWidth = 268 };
        body.Children.Add(head);
        body.Children.Add(sep);
        body.Children.Add(details);

        var flyout = DshPopupSurface.CreateFlyout(body, PlacementMode.Top, new Thickness(16));
        flyout.Opened += (_, _) => { _usageOpen = true; RefreshUsageChrome(); };
        flyout.Closed += (_, _) => { _usageOpen = false; RefreshUsageChrome(); };
        flyout.ShowAt(_turnUsageBtn);
    }

    private static Avalonia.Controls.Button CreateIconActionButton(string automationId, string tooltip, Control icon)
    {
        var btn = new Avalonia.Controls.Button
        {
            Theme = DshPopupSurface.MenuItemTheme,
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = icon,
        };
        DshMotion.AttachHoverSurfaceTransition(btn);
        ToolTip.SetTip(btn, tooltip);
        AutomationProperties.SetAutomationId(btn, automationId);
        AutomationProperties.SetName(btn, tooltip);
        return btn;
    }

    private static Canvas BuildContextJumpIcon(out Rectangle[] bars)
    {
        // 精确复刻 dsh-context/lib/client.js 的 Oy 图标：16×16 viewBox 三根递增缩进的圆角横条
        var b1 = new Rectangle { Width = 12, Height = 1.8, RadiusX = 0.9, RadiusY = 0.9 };
        var b2 = new Rectangle { Width = 9.5, Height = 1.8, RadiusX = 0.9, RadiusY = 0.9 };
        var b3 = new Rectangle { Width = 7, Height = 1.8, RadiusX = 0.9, RadiusY = 0.9 };
        Canvas.SetLeft(b1, 2); Canvas.SetTop(b1, 3.1);
        Canvas.SetLeft(b2, 4.5); Canvas.SetTop(b2, 7.1);
        Canvas.SetLeft(b3, 7); Canvas.SetTop(b3, 11.1);
        bars = [b1, b2, b3];
        return new Canvas
        {
            Width = 16,
            Height = 16,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { b1, b2, b3 },
        };
    }

    private static IpcFeedbackRating MapRating(ArcFeedbackRating rating) => rating switch
    {
        ArcFeedbackRating.Up => IpcFeedbackRating.Up,
        ArcFeedbackRating.Down => IpcFeedbackRating.Down,
        _ => IpcFeedbackRating.None,
    };

    private static ArcFeedbackRating MapToArcRating(IpcFeedbackRating rating) => rating switch
    {
        IpcFeedbackRating.Up => ArcFeedbackRating.Up,
        IpcFeedbackRating.Down => ArcFeedbackRating.Down,
        _ => ArcFeedbackRating.None,
    };

    private static string? FormatReason(IReadOnlyList<string>? reasons, string? comment)
    {
        var parts = new List<string>();
        if (reasons is { Count: > 0 })
            parts.Add(string.Join("、", reasons.Where(r => !string.IsNullOrWhiteSpace(r))));
        if (!string.IsNullOrWhiteSpace(comment))
            parts.Add(comment.Trim());
        return parts.Count > 0 ? string.Join("：", parts) : null;
    }
}
