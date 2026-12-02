using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
/// 创建、启停、手动触发与删除定时提示词任务，并跳转查看每次自动执行生成的会话。
/// </summary>
public sealed class AutomationTasksView : UserControl
{
    private readonly ArcInput _nameInput;
    private readonly ArcInput _promptInput;
    private readonly ArcInput _intervalInput;
    private readonly TextBlock _feedbackText;
    private readonly StackPanel _taskList = new() { Spacing = 10 };
    private string _activeWorkspace = Environment.CurrentDirectory;

    public event Action<ScheduledTaskInfo>? SaveTaskRequested;
    public event Action<string>? DeleteTaskRequested;
    public event Action<string>? RunTaskRequested;
    public event Action<string>? OpenSessionRequested;
    public event Action? OpenBackgroundJobsRequested;
    public event Action? BackToConversationRequested;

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

        _intervalInput = new ArcInput
        {
            Label = "间隔（分钟）",
            IsLabelVisible = false,
            PlaceholderText = "60",
            Text = "60",
            Size = ControlSize.Small,
            Width = 100,
        };
        AutomationProperties.SetName(_intervalInput, "执行间隔分钟数");

        _feedbackText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(_feedbackText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var addBtn = new ArcButton
        {
            Content = "添加定时任务",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
        };
        addBtn.Click += (_, _) => SubmitNewTask();

        var jobsBtn = new ArcButton
        {
            Content = "查看当前会话后台作业",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
        };
        jobsBtn.Click += (_, _) => OpenBackgroundJobsRequested?.Invoke();

        var backBtn = new ArcButton
        {
            Content = "返回对话",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
        };
        backBtn.Click += (_, _) => BackToConversationRequested?.Invoke();

        var titleBlock = new TextBlock
        {
            Text = "自动化任务",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
        };
        DshTheme.Bind(titleBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var subtitleBlock = new TextBlock
        {
            Text = "按固定间隔在本地引擎后台自动创建会话并执行提示词；配置持久化于 ~/.dougong-desktop/scheduled-tasks.json。",
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(subtitleBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var headerRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
        };
        headerRow.Children.Add(new StackPanel { Spacing = 4, Children = { titleBlock, subtitleBlock } });
        var headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { jobsBtn, backBtn },
        };
        Grid.SetColumn(headerActions, 1);
        headerRow.Children.Add(headerActions);

        var intervalLabel = new TextBlock
        {
            Text = "每（分钟）：",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(intervalLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var formRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        formRow.Children.Add(_nameInput);
        Grid.SetColumn(intervalLabel, 1);
        formRow.Children.Add(intervalLabel);
        Grid.SetColumn(_intervalInput, 2);
        formRow.Children.Add(_intervalInput);
        Grid.SetColumn(addBtn, 3);
        formRow.Children.Add(addBtn);

        var formCard = new Border
        {
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(Columns.RadiusMd),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 8,
                Children = { formRow, _promptInput, _feedbackText },
            },
        };
        DshTheme.Bind(formCard, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(formCard, Border.BorderBrushProperty, () => DshTheme.BorderL3);

        var body = new StackPanel
        {
            Spacing = 16,
            Margin = new Thickness(24, 20),
            MaxWidth = 860,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { headerRow, formCard, _taskList },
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

    public void SetTasks(IReadOnlyList<ScheduledTaskInfo> tasks, string? error = null)
    {
        if (!string.IsNullOrWhiteSpace(error))
        {
            _feedbackText.Text = $"操作失败：{error}";
            DshTheme.Bind(_feedbackText, TextBlock.ForegroundProperty, () => DshTheme.Danger);
        }

        _taskList.Children.Clear();
        if (tasks.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "还没有配置定时自动化任务。可在上方填写名称、提示词与执行间隔后点击「添加定时任务」。",
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(empty, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            _taskList.Children.Add(empty);
            return;
        }

        foreach (var task in tasks)
        {
            _taskList.Children.Add(BuildTaskCard(task));
        }
    }

    private void SubmitNewTask()
    {
        var name = _nameInput.Text?.Trim();
        var prompt = _promptInput.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(prompt))
        {
            _feedbackText.Text = "请填写任务名称与执行提示词。";
            DshTheme.Bind(_feedbackText, TextBlock.ForegroundProperty, () => DshTheme.WarningText);
            return;
        }

        var interval = int.TryParse(_intervalInput.Text?.Trim(), out var mins) && mins > 0
            ? Math.Clamp(mins, 1, 10080)
            : 60;

        _nameInput.Text = string.Empty;
        _promptInput.Text = string.Empty;
        _feedbackText.Text = $"已提交定时任务「{name}」（每 {interval} 分钟）";
        DshTheme.Bind(_feedbackText, TextBlock.ForegroundProperty, () => DshTheme.Success);

        SaveTaskRequested?.Invoke(new ScheduledTaskInfo(
            Id: string.Empty,
            Name: name,
            Prompt: prompt,
            Workspace: _activeWorkspace,
            IntervalMinutes: interval,
            Enabled: true));
    }

    private Control BuildTaskCard(ScheduledTaskInfo task)
    {
        var nameBlock = new TextBlock
        {
            Text = task.Name,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
        };
        DshTheme.Bind(nameBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var statusParts = new List<string>
        {
            task.Enabled ? "已启用" : "已暂停",
            $"每 {task.IntervalMinutes} 分钟",
        };
        if (task.LastRunAt is { } last)
            statusParts.Add($"上次运行：{last.ToLocalTime():MM-dd HH:mm}");
        if (!string.IsNullOrWhiteSpace(task.LastStatus))
            statusParts.Add(task.LastStatus);

        var metaBlock = new TextBlock
        {
            Text = string.Join(" · ", statusParts),
            FontSize = 11.5,
        };
        DshTheme.Bind(metaBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var promptBlock = new TextBlock
        {
            Text = task.Prompt,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        DshTheme.Bind(promptBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var runBtn = new ArcButton
        {
            Content = "立即运行",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
        };
        runBtn.Click += (_, _) => RunTaskRequested?.Invoke(task.Id);

        var toggleBtn = new ArcButton
        {
            Content = task.Enabled ? "暂停" : "启用",
            Variant = ButtonVariant.Secondary,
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
            ColumnSpacing = 8,
        };
        topRow.Children.Add(new StackPanel { Spacing = 2, Children = { nameBlock, metaBlock } });
        Grid.SetColumn(actions, 1);
        topRow.Children.Add(actions);

        var card = new Border
        {
            Padding = new Thickness(14, 12),
            CornerRadius = new CornerRadius(Columns.RadiusMd),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 6,
                Children = { topRow, promptBlock },
            },
        };
        DshTheme.Bind(card, Border.BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(card, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return card;
    }
}
