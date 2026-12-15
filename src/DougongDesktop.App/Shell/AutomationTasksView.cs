using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcButton = TKCode.Arc.Button;
using ArcInput = TKCode.Arc.Input;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 自动化任务管理页（侧栏「自动化任务」入口）：
/// 精简单栏卡片列表 + 按需展开的新建抽屉，支持启停、立即运行、查看最近会话与删除。
/// </summary>
public sealed class AutomationTasksView : UserControl
{
    private readonly ArcInput _nameInput;
    private readonly ArcInput _promptInput;
    private readonly NumberField _intervalInput;
    private readonly DateTimePicker _firstRunPicker;
    private readonly TextBlock _feedbackText;
    private readonly TextBlock _summaryPillText;
    private readonly Border _summaryPill;
    private readonly Border _createDrawer;
    private readonly ArcButton _toggleCreateBtn;
    private readonly StackPanel _taskList = new() { Spacing = 10 };
    private string _activeWorkspace = Environment.CurrentDirectory;

    public event Action<ScheduledTaskInfo>? SaveTaskRequested;
    public event Action<string>? DeleteTaskRequested;
    public event Action<string>? RunTaskRequested;
    public event Action<string>? OpenSessionRequested;
    public event Action? OpenBackgroundJobsRequested;
    public event Action? BackToConversationRequested;

    /// <summary>新建任务抽屉当前是否展开（供无头检查断言）。</summary>
    public bool IsCreateDrawerOpen => _createDrawer.IsVisible;

    public AutomationTasksView()
    {
        _nameInput = new ArcInput
        {
            Label = "任务名称",
            IsLabelVisible = false,
            PlaceholderText = "例如：每日代码健康检查",
            Size = ControlSize.Small,
        };
        AutomationProperties.SetName(_nameInput, "定时任务名称");

        _promptInput = new ArcInput
        {
            Label = "执行提示词",
            IsLabelVisible = false,
            PlaceholderText = "例如：检查最近修改的文件是否存在明显错误或遗漏测试并给出简报",
            Size = ControlSize.Small,
        };
        AutomationProperties.SetName(_promptInput, "定时任务提示词");

        _intervalInput = new NumberField
        {
            Label = "间隔（分钟）",
            IsLabelVisible = false,
            Minimum = 1,
            Maximum = 10080,
            Step = 15,
            LargeStep = 60,
            Value = 60,
            MinimumFractionDigits = 0,
            MaximumFractionDigits = 0,
            Size = ControlSize.Small,
            IncreaseText = "增加间隔",
            DecreaseText = "减小间隔",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(_intervalInput, "AutomationIntervalNumberField");
        AutomationProperties.SetName(_intervalInput, "执行间隔分钟数");

        _firstRunPicker = new DateTimePicker
        {
            Label = "首次执行时间（可选）",
            IsLabelVisible = false,
            ShowToday = true,
            ShowNow = true,
            ClearText = "清除",
            NowText = "现在",
            ConfirmText = "确定",
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(_firstRunPicker, "AutomationFirstRunDateTimePicker");
        AutomationProperties.SetName(_firstRunPicker, "首次执行时间");

        _feedbackText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };
        DshTheme.Bind(_feedbackText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var titleBlock = new TextBlock
        {
            Text = "自动化任务",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(titleBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        _summaryPillText = new TextBlock
        {
            Text = "0 个任务",
            FontSize = 12,
            FontFamily = DshTheme.MonoFont,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(_summaryPillText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        _summaryPill = new Border
        {
            Padding = new Thickness(8, 2),
            CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _summaryPillText,
        };
        DshTheme.Bind(_summaryPill, Border.BackgroundProperty, () => DshTheme.Layer2);

        var subtitleBlock = new TextBlock
        {
            Text = "按固定间隔在本地引擎后台自动创建会话并执行提示词，随时可查看历史结果或手动触发。",
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(subtitleBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        _toggleCreateBtn = new ArcButton
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new LucideIcon { Kind = LucideIconKind.Plus, Size = 14, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "新建任务", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center },
                },
            },
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
        };
        AutomationProperties.SetName(_toggleCreateBtn, "新建定时任务");

        var jobsBtn = new ArcButton
        {
            Content = "后台作业",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
        };
        ToolTip.SetTip(jobsBtn, "查看当前会话的后台运行作业");
        jobsBtn.Click += (_, _) => OpenBackgroundJobsRequested?.Invoke();

        var backBtn = new ArcButton
        {
            Content = "返回对话",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
        };
        backBtn.Click += (_, _) => BackToConversationRequested?.Invoke();

        var titleLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { titleBlock, _summaryPill },
        };

        var headerRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12,
        };
        headerRow.Children.Add(new StackPanel { Spacing = 6, Children = { titleLine, subtitleBlock } });

        var headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Top,
            Children = { _toggleCreateBtn, jobsBtn, backBtn },
        };
        Grid.SetColumn(headerActions, 1);
        headerRow.Children.Add(headerActions);

        // ── 可折叠新建任务抽屉 ────────────────────────────────────────
        var drawerTitle = new TextBlock
        {
            Text = "新建定时任务",
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
        };
        DshTheme.Bind(drawerTitle, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var nameFieldLabel = BuildFieldLabel("任务名称");
        var intervalFieldLabel = BuildFieldLabel("执行间隔（分钟）");
        var firstRunFieldLabel = BuildFieldLabel("首次执行时间（可选，留空立即生效）");
        var promptFieldLabel = BuildFieldLabel("执行提示词");

        var topFields = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,156,220"),
            ColumnSpacing = 12,
        };
        topFields.Children.Add(new StackPanel { Spacing = 5, Children = { nameFieldLabel, _nameInput } });
        var intervalCol = new StackPanel { Spacing = 5, Children = { intervalFieldLabel, _intervalInput } };
        Grid.SetColumn(intervalCol, 1);
        topFields.Children.Add(intervalCol);
        var firstRunCol = new StackPanel { Spacing = 5, Children = { firstRunFieldLabel, _firstRunPicker } };
        Grid.SetColumn(firstRunCol, 2);
        topFields.Children.Add(firstRunCol);

        var cancelBtn = new ArcButton
        {
            Content = "取消",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
        };
        cancelBtn.Click += (_, _) => SetCreateDrawerOpen(false);

        var addBtn = new ArcButton
        {
            Content = "添加定时任务",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
        };
        addBtn.Click += (_, _) => SubmitNewTask();

        var drawerFooter = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancelBtn, addBtn },
        };

        _createDrawer = new Border
        {
            Padding = new Thickness(18, 16),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            IsVisible = false,
            Opacity = 0,
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    drawerTitle,
                    topFields,
                    new StackPanel { Spacing = 5, Children = { promptFieldLabel, _promptInput } },
                    drawerFooter,
                },
            },
        };
        DshTheme.Bind(_createDrawer, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(_createDrawer, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshMotion.AttachOpacityTransition(_createDrawer, DshMotion.Standard);
        _toggleCreateBtn.Click += (_, _) => SetCreateDrawerOpen(!_createDrawer.IsVisible);

        var body = new StackPanel
        {
            Spacing = 16,
            Margin = new Thickness(28, 24),
            MaxWidth = 840,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { headerRow, _feedbackText, _createDrawer, _taskList },
        };

        Content = new ScrollArea
        {
            Content = body,
            Orientation = ScrollAreaOrientation.Vertical,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Always,
            FadeLength = 0,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };

        SetTasks([]);
    }

    public void SetWorkspace(string? workspace)
    {
        if (!string.IsNullOrWhiteSpace(workspace))
            _activeWorkspace = workspace;
    }

    public void SetCreateDrawerOpen(bool open)
    {
        if (open)
        {
            _createDrawer.IsVisible = true;
            _createDrawer.Opacity = 1;
            _nameInput.Focus();
        }
        else
        {
            _createDrawer.Opacity = 0;
            _createDrawer.IsVisible = false;
        }
    }

    public void SetTasks(IReadOnlyList<ScheduledTaskInfo> tasks, string? error = null)
    {
        if (!string.IsNullOrWhiteSpace(error))
        {
            ShowFeedback($"操作失败：{error}", () => DshTheme.Danger);
        }

        var enabledCount = tasks.Count(t => t.Enabled);
        _summaryPillText.Text = tasks.Count == 0
            ? "0 个任务"
            : $"{tasks.Count} 个任务 · {enabledCount} 运行中";

        _taskList.Children.Clear();
        if (tasks.Count == 0)
        {
            _taskList.Children.Add(BuildEmptyStateCard());
            return;
        }

        foreach (var task in tasks)
        {
            _taskList.Children.Add(BuildTaskCard(task));
        }
    }

    private void ShowFeedback(string text, Func<Color> color)
    {
        _feedbackText.Text = text;
        _feedbackText.IsVisible = !string.IsNullOrWhiteSpace(text);
        DshTheme.Bind(_feedbackText, TextBlock.ForegroundProperty, color);
    }

    private static TextBlock BuildFieldLabel(string text)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeight.Medium,
        };
        DshTheme.Bind(label, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        return label;
    }

    private Control BuildEmptyStateCard()
    {
        var icon = new LucideIcon
        {
            Kind = LucideIconKind.Clock,
            Size = 24,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

        var title = new TextBlock
        {
            Text = "还没有自动化任务",
            FontSize = 15,
            FontWeight = FontWeight.Medium,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var desc = new TextBlock
        {
            Text = "创建一个定时提示词，让本地引擎按周期自动巡检代码、汇总进展或生成日报。",
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 420,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        DshTheme.Bind(desc, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var createBtn = new ArcButton
        {
            Content = "创建第一个定时任务",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
        };
        createBtn.Click += (_, _) => SetCreateDrawerOpen(true);

        var card = new Border
        {
            Padding = new Thickness(28, 36),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { icon, title, desc, createBtn },
            },
        };
        DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return card;
    }

    private void SubmitNewTask()
    {
        var name = _nameInput.Text?.Trim();
        var prompt = _promptInput.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(prompt))
        {
            ShowFeedback("请填写任务名称与执行提示词。", () => DshTheme.WarningText);
            return;
        }

        var interval = Math.Clamp((int)Math.Round(_intervalInput.Value), 1, 10080);
        DateTimeOffset? firstRunAt = _firstRunPicker.SelectedDateTime is { } dt
            ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Local))
            : null;

        _nameInput.Text = string.Empty;
        _promptInput.Text = string.Empty;
        _firstRunPicker.SelectedDateTime = null;
        SetCreateDrawerOpen(false);
        var scheduleNote = firstRunAt is { } fr
            ? $"每 {interval} 分钟，首次 {fr.ToLocalTime():MM-dd HH:mm}"
            : $"每 {interval} 分钟";
        ShowFeedback($"已添加定时任务「{name}」（{scheduleNote}）", () => DshTheme.Success);

        SaveTaskRequested?.Invoke(new ScheduledTaskInfo(
            Id: string.Empty,
            Name: name,
            Prompt: prompt,
            Workspace: _activeWorkspace,
            IntervalMinutes: interval,
            Enabled: true,
            FirstRunAt: firstRunAt));
    }

    private Control BuildTaskCard(ScheduledTaskInfo task)
    {
        var nameBlock = new TextBlock
        {
            Text = task.Name,
            FontSize = 14.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(nameBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var statusDot = new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(statusDot, Border.BackgroundProperty, () => task.Enabled ? DshTheme.Success : DshTheme.LabelTertiary);

        var statusText = new TextBlock
        {
            Text = task.Enabled ? "运行中" : "已暂停",
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(statusText, TextBlock.ForegroundProperty, () => task.Enabled ? DshTheme.Success : DshTheme.LabelSecondary);

        var statusPill = new Border
        {
            Padding = new Thickness(7, 2),
            CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children = { statusDot, statusText },
            },
        };
        DshTheme.Bind(statusPill, Border.BackgroundProperty, () =>
            task.Enabled ? DshTheme.WithAlpha(DshTheme.Success, 20) : DshTheme.Layer2);

        var intervalText = new TextBlock
        {
            Text = task.FirstRunAt is { } firstRun && task.LastRunAt is null
                ? $"每 {task.IntervalMinutes} 分钟 · 首次 {firstRun.ToLocalTime():MM-dd HH:mm}"
                : $"每 {task.IntervalMinutes} 分钟",
            FontSize = 12,
            FontFamily = DshTheme.MonoFont,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(intervalText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var intervalPill = new Border
        {
            Padding = new Thickness(7, 2),
            CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Center,
            Child = intervalText,
        };
        DshTheme.Bind(intervalPill, Border.BackgroundProperty, () => DshTheme.Layer2);

        var headerMeta = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { nameBlock, statusPill, intervalPill },
        };

        var extraMetaParts = new List<string>();
        if (task.LastRunAt is { } last)
            extraMetaParts.Add($"上次运行 {last.ToLocalTime():MM-dd HH:mm}");
        if (!string.IsNullOrWhiteSpace(task.LastStatus))
            extraMetaParts.Add(task.LastStatus);

        var promptBlock = new TextBlock
        {
            Text = task.Prompt,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        DshTheme.Bind(promptBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var runBtn = new ArcButton
        {
            Content = "立即运行",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
        };
        runBtn.Click += (_, _) => RunTaskRequested?.Invoke(task.Id);

        var toggleBtn = new ArcButton
        {
            Content = task.Enabled ? "暂停" : "启用",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
        };
        toggleBtn.Click += (_, _) => SaveTaskRequested?.Invoke(task with { Enabled = !task.Enabled });

        var deleteBtn = new ArcButton
        {
            Content = "删除",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
        };
        deleteBtn.Click += (_, _) => DeleteTaskRequested?.Invoke(task.Id);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { runBtn, toggleBtn },
        };

        if (!string.IsNullOrWhiteSpace(task.LastRunSessionId))
        {
            var openBtn = new ArcButton
            {
                Content = "查看会话",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
            };
            var sid = task.LastRunSessionId;
            openBtn.Click += (_, _) => OpenSessionRequested?.Invoke(sid);
            actions.Children.Add(openBtn);
        }

        actions.Children.Add(deleteBtn);

        var topRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12,
        };
        topRow.Children.Add(headerMeta);
        Grid.SetColumn(actions, 1);
        topRow.Children.Add(actions);

        var cardBody = new StackPanel { Spacing = 8 };
        cardBody.Children.Add(topRow);
        cardBody.Children.Add(promptBlock);

        if (extraMetaParts.Count > 0)
        {
            var lastRunBlock = new TextBlock
            {
                Text = string.Join(" · ", extraMetaParts),
                FontSize = 12,
                FontFamily = DshTheme.MonoFont,
            };
            DshTheme.Bind(lastRunBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            cardBody.Children.Add(lastRunBlock);
        }

        var card = new Border
        {
            Padding = new Thickness(16, 14),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Child = cardBody,
        };
        DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshMotion.AttachHoverSurfaceTransition(card);
        card.PointerEntered += (_, _) => card.BorderBrush = DshTheme.Brush(DshTheme.BorderL2);
        card.PointerExited += (_, _) => card.BorderBrush = DshTheme.Brush(DshTheme.BorderL3);
        return card;
    }
}
