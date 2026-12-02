using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcButton = TKCode.Arc.Button;
using ArcSearchField = TKCode.Arc.SearchField;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 消息输入区：文本 + 发送 / 停止 + 待决锁 + 1:1 对齐 DSH 源码的访问权限选择器与两级模型/推理等级选择器。
/// </summary>
/// <remarks>
/// <b>保留 <see cref="AiComposer"/> 做核心输入内核</b>（多行自增文本、/ 斜杠命令、@ 引用、附件拖拽、发送/停止切换），
/// 并在其底部工具栏模板槽位（<c>PART_Plus</c> 右侧与 <c>PART_ModelPill</c> 位置）原生注入与 DSH 源码一致的：
/// <list type="number">
/// <item><b>访问权限选择器</b>（对齐 <c>ui-permission-presets/PermissionSelect.tsx</c>）：透明 28px 图标+文字+下拉箭头，弹出带图标与勾选标记的菜单，切高风险档位弹出风险确认；</item>
/// <item><b>两级模型与推理等级选择器</b>（对齐 <c>ui-model-selection/ModelSelect.tsx</c>）：触发器显示 <c>模型名 推理等级 ⌄</c>，一级菜单为「模型 › / 推理等级 ›」，二级钻入按提供商分组的可搜索模型列表或推理等级列表。</item>
/// </list>
/// </remarks>
public sealed class Composer : UserControl
{
    private readonly AiComposer _composer;
    private readonly Grid _lockHintRow;
    private readonly LucideIcon _lockIcon;
    private readonly TextBlock _lockHint;

    // ── DSH PermissionSelect（输入框左下角 + 右侧） ─────────────
    private readonly ArcButton _permissionTrigger;
    private readonly LucideIcon _permissionIcon;
    private readonly TextBlock _permissionLabel;
    private PermissionPresetState? _permissionState;

    // ── DSH ModelSelect（输入框右下角 ↑ 发送键左侧） ───────────
    private readonly ArcButton _modelTrigger;
    private readonly TextBlock _modelNameLabel;
    private readonly TextBlock _modelEffortLabel;
    private readonly LucideIcon _modelChevron;
    private readonly List<AiModel> _models = [];
    private readonly List<AiModelProvider> _providers = [];
    private AiModel? _selectedModel;
    private ModelEffort? _selectedEffort;
    private bool _needsModelConfiguration;
    private bool _agentTeamEnabled;

    /// <summary>当前是否有未答复的审批。</summary>
    private bool _approvalPending;
    private string? _approvalToolName;

    /// <summary>当前是否有未答复的提问卡片（P8d D2）。</summary>
    private bool _questionPending;
    private string? _questionHeader;

    /// <summary>用户发出消息。参数是正文。</summary>
    public event Action<string>? Submitted;

    /// <summary>用户发出消息并附带附件与 @ 引用路径列表。</summary>
    public event Action<string, IReadOnlyList<string>>? SubmittedWithAttachments;

    /// <summary>用户请求停止当前回合。</summary>
    public event Action? StopRequested;

    /// <summary>尚未配置任何模型提供商或用户点击「管理模型提供商…」时触发。</summary>
    public event Action? ConfigureModelsRequested;

    /// <summary>用户在输入区左下角权限下拉中选择新的审批档位时触发。</summary>
    public event Action<string>? PermissionPresetRequested;

    /// <summary>用户选了某个模型。</summary>
    public event Action<string>? ModelChanged;

    /// <summary>用户选了某个模型（附带 ProviderId，用于跨提供商热切换）。</summary>
    public event Action<string, string?>? ModelChangedWithProvider;

    /// <summary>用户切换推理等级（Low / Medium / High）。</summary>
    public event Action<ModelEffort?>? EffortChanged;

    /// <summary>用户在模型菜单中切换「启用智能体团队协作」开关时触发。</summary>
    public event Action<bool>? AgentTeamModeChanged;

    /// <summary>当前是否启用了智能体团队协作。</summary>
    public bool AgentTeamEnabled => _agentTeamEnabled;

    /// <summary>同步「启用智能体团队协作」开关状态。</summary>
    public void SetAgentTeamMode(bool enabled) => _agentTeamEnabled = enabled;

    /// <summary>用户从 "/" 列表选中并发送了一条命令。</summary>
    public event Action<string>? CommandInvoked;

    /// <summary>用户从 "/" 列表选中命令并附带补充文本（供 `/skill-name ...` 引用使用，P8d D7）。</summary>
    public event Action<string, string?>? CommandWithTextInvoked;

    /// <summary>用户在目标条带上点击暂停/继续/完成/清除动作。</summary>
    public event Action<GoalCommandAction>? GoalActionRequested;

    /// <summary>用户在目标条带上点击编辑动作。</summary>
    public event Action<SessionGoalSnapshot?>? GoalEditRequested;

    public Composer()
    {
        _composer = new AiComposer
        {
            Placeholder = "描述你想要构建的内容, / 调用指令, @ 文件或对话",
            Labels = new AiComposerLabels
            {
                Placeholder = "描述你想要构建的内容, / 调用指令, @ 文件或对话",
                Message = "消息输入框",
                Send = "发送消息",
                Stop = "停止生成",
                SendEmpty = "输入消息后发送",
                Attach = "添加附件或引用",
                UploadFile = "上传文件",
                MentionEntry = "引用文件或对话 (@)",
                PickerTitle = "选择要附加的文件",
                DropTitle = "松开鼠标添加文件",
                CommandList = "斜杠指令列表",
                MentionList = "引用列表",
                FilesGroup = "工作区文件",
                DocsGroup = "文档",
            },
            MinLines = 1,
            MaxLines = 8,
            IsAttachmentEnabled = true,
            UploadHandler = null,
            IsGenerating = false,
        };

        // ── 1. 构建 DSH PermissionSelect 触发器（PermissionSelect.module.css: 28px 高、透明底、13/20 medium、16px 图标 + 12px 箭头）
        _permissionIcon = new LucideIcon
        {
            Kind = LucideIconKind.ShieldCheck,
            Size = 15,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(_permissionIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

        _permissionLabel = new TextBlock
        {
            Text = "工作区内修改",
            FontSize = 13,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 180,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        DshTheme.Bind(_permissionLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var permChevron = new LucideIcon
        {
            Kind = LucideIconKind.ChevronDown,
            Size = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(permChevron, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

        _permissionTrigger = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(8, 0, 6, 0),
            CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _permissionIcon, _permissionLabel, permChevron },
            },
        };
        AutomationProperties.SetAutomationId(_permissionTrigger, "DshComposerPermissionTrigger");
        AutomationProperties.SetName(_permissionTrigger, "访问权限模式");
        _permissionTrigger.Click += (_, _) => ShowPermissionPresetMenu(_permissionTrigger);

        // ── 2. 构建 DSH ModelSelect 触发器（ModelSelect.module.css: 28px 高、透明底、13/20 regular 模型名 + muted 推理等级 + 12px 箭头）
        _modelNameLabel = new TextBlock
        {
            Text = "配置模型",
            FontSize = 13,
            FontWeight = FontWeight.Regular,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 240,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        DshTheme.Bind(_modelNameLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        _modelEffortLabel = new TextBlock
        {
            Text = string.Empty,
            FontSize = 13,
            FontWeight = FontWeight.Regular,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };
        DshTheme.Bind(_modelEffortLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

        _modelChevron = new LucideIcon
        {
            Kind = LucideIconKind.ChevronDown,
            Size = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(_modelChevron, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

        _modelTrigger = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(8, 0, 5, 0),
            CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _modelNameLabel, _modelEffortLabel, _modelChevron },
            },
        };
        AutomationProperties.SetAutomationId(_modelTrigger, "DshComposerModelTrigger");
        AutomationProperties.SetName(_modelTrigger, "模型与推理等级");
        _modelTrigger.Click += (_, _) =>
        {
            if (_models.Count == 0 || _needsModelConfiguration)
            {
                ConfigureModelsRequested?.Invoke();
                return;
            }
            ShowModelSelectMenu(_modelTrigger);
        };

        // 模板挂载完成后将 DSH 权限选择器与两级模型选择器原生嵌入 AiComposer 底部工具栏
        _composer.TemplateApplied += OnComposerTemplateApplied;

        _composer.Sent += (_, e) =>
        {
            if (_approvalPending || _questionPending || _composer.IsGenerating) return;

            if (TryRunCommand(e.Message))
            {
                _composer.Clear();
                ClearAttachments();
                return;
            }

            var attachments = CollectTurnAttachments(e.Message);
            var text = e.Message?.Text?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                if (attachments.Count == 0) return;
                text = "请查看附加的文件。";
            }

            _composer.Clear();
            ClearAttachments();
            Submitted?.Invoke(text);
            SubmittedWithAttachments?.Invoke(text, attachments);
        };

        _composer.StopRequested += (_, _) => StopRequested?.Invoke();

        // 待决提示：压在输入框上方一行（带图标，不靠纯色表达）
        _lockIcon = new LucideIcon
        {
            Kind = LucideIconKind.TriangleAlert,
            Size = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 5, 0),
        };
        _lockHint = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _lockHintRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            IsVisible = false,
            Margin = new Thickness(4, 0, 4, 6),
        };
        Grid.SetColumn(_lockIcon, 0);
        Grid.SetColumn(_lockHint, 1);
        _lockHintRow.Children.Add(_lockIcon);
        _lockHintRow.Children.Add(_lockHint);
        DshTheme.Bind(_lockHintRow, UpdateLockHint);

        GoalStrip.ActionRequested += action => GoalActionRequested?.Invoke(action);
        GoalStrip.EditRequested += goal => GoalEditRequested?.Invoke(goal);

        Content = new StackPanel
        {
            Spacing = 0,
            Children = { GoalStrip, _lockHintRow, _composer },
        };
    }

    private void OnComposerTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        // 1) 左侧：紧跟 PART_Plus 右侧挂载 DSH PermissionSelect（不受 Arc RebuildTools 影响）
        var plusBtn = e.NameScope.Find<Control>("PART_Plus");
        var toolsPanel = e.NameScope.Find<Panel>("PART_Tools");
        DetachFromParent(_permissionTrigger);
        if (plusBtn?.Parent is Panel plusParent)
        {
            var idx = plusParent.Children.IndexOf(plusBtn);
            if (plusParent is DockPanel)
                DockPanel.SetDock(_permissionTrigger, Dock.Left);
            else if (plusParent is Grid)
            {
                Grid.SetRow(_permissionTrigger, Grid.GetRow(plusBtn));
                Grid.SetColumn(_permissionTrigger, Grid.GetColumn(plusBtn) + 1);
            }
            if (idx >= 0 && idx < plusParent.Children.Count)
                plusParent.Children.Insert(idx + 1, _permissionTrigger);
            else
                plusParent.Children.Add(_permissionTrigger);
        }
        else if (toolsPanel is not null)
        {
            toolsPanel.IsVisible = true;
            toolsPanel.Children.Insert(0, _permissionTrigger);
        }

        // 2) 右侧：隐藏 Arc 原生英文 ModelPill，在其原位（PART_Send 左侧）挂载 DSH 两级 ModelSelect 触发器
        var modelPill = e.NameScope.Find<Control>("PART_ModelPill");
        var sendBtn = e.NameScope.Find<Control>("PART_Send");
        if (modelPill is not null)
            modelPill.IsVisible = false;

        DetachFromParent(_modelTrigger);
        var rightTarget = modelPill ?? sendBtn;
        if (rightTarget?.Parent is Panel rightParent)
        {
            var idx = rightParent.Children.IndexOf(rightTarget);
            if (rightParent is DockPanel)
                DockPanel.SetDock(_modelTrigger, Dock.Right);
            else if (rightParent is Grid)
            {
                Grid.SetRow(_modelTrigger, Grid.GetRow(rightTarget));
                Grid.SetColumn(_modelTrigger, Grid.GetColumn(rightTarget));
                _modelTrigger.HorizontalAlignment = HorizontalAlignment.Right;
            }
            if (idx >= 0)
                rightParent.Children.Insert(idx, _modelTrigger);
            else
                rightParent.Children.Add(_modelTrigger);
        }
    }

    private static void DetachFromParent(Control control)
    {
        if (control.Parent is Panel panel)
            panel.Children.Remove(control);
        else if (control.Parent is Decorator decorator && ReferenceEquals(decorator.Child, control))
            decorator.Child = null;
        else if (control.Parent is ContentControl contentControl && ReferenceEquals(contentControl.Content, control))
            contentControl.Content = null;
    }

    /// <summary>输入区顶部的目标上下文条带（P8d D6，无目标时不占位）。</summary>
    public GoalStripBar GoalStrip { get; } = new();

    /// <summary>底层控件，供诊断确认尺寸。</summary>
    public AiComposer Inner => _composer;

    /// <summary>DSH 访问权限选择器触发按钮（供无头测试与可访问性检查）。</summary>
    public ArcButton PermissionTrigger => _permissionTrigger;

    /// <summary>DSH 模型与推理等级选择器触发按钮（供无头测试与可访问性检查）。</summary>
    public ArcButton ModelTrigger => _modelTrigger;

    /// <summary>当前选中的模型。</summary>
    public AiModel? SelectedModel => _selectedModel;

    /// <summary>当前选中的推理等级。</summary>
    public ModelEffort? SelectedEffort => _selectedEffort;

    /// <summary>当前已加载的可选模型清单。</summary>
    public IReadOnlyList<AiModel> AvailableModels => _models;

    /// <summary>当前已加载的提供商分组清单。</summary>
    public IReadOnlyList<AiModelProvider> AvailableProviders => _providers;

    /// <summary>刷新输入区目标条带。</summary>
    public void SetGoal(SessionGoalSnapshot? goal) => GoalStrip.Apply(goal);

    /// <summary>同步 Hero 空态 / 对话贴底态的输入区最小高度（对齐 DSH InputBar.module.css:257-259：Hero 2 行 52px，贴底 1 行 36px）。</summary>
    public void SetHeroMode(bool isHero) => _composer.MinLines = isHero ? 2 : 1;

    private bool TryRunCommand(AiComposerMessage? message)
    {
        if (message?.Tokens is not { Count: > 0 }) return false;

        foreach (var token in message.Tokens)
        {
            if (token.Kind != AiComposerTokenKind.Command) continue;
            if (token.Id is not { Length: > 0 } id) continue;

            var extra = message.Text?.Trim();
            var tokenText = !string.IsNullOrEmpty(token.Text) ? token.Text : token.Label;
            if (!string.IsNullOrEmpty(extra) && !string.IsNullOrEmpty(tokenText))
            {
                var tokenPrefix = tokenText.StartsWith('/') ? tokenText : "/" + tokenText;
                if (extra.StartsWith(tokenPrefix, StringComparison.OrdinalIgnoreCase))
                    extra = extra[tokenPrefix.Length..].Trim();
            }

            CommandInvoked?.Invoke(id);
            CommandWithTextInvoked?.Invoke(id, extra);
            return true;
        }

        return false;
    }

    public IReadOnlyList<AiPromptToken> ExtractMentions(AiComposerMessage? message) =>
        message?.Tokens is { Count: > 0 } tokens
            ? [.. tokens.Where(t => t.Kind == AiComposerTokenKind.Mention)]
            : [];

    public void SetCommands(IReadOnlyList<AiCommand> commands)
    {
        _composer.Commands.Clear();
        foreach (var c in commands) _composer.Commands.Add(c);
    }

    /// <summary>装上已配置提供商的模型清单与分组（由 DSH 两级 ModelSelect 承载，保持 Arc 原生 ModelPill 隐藏）。</summary>
    public void SetModels(IReadOnlyList<AiModel> models, IReadOnlyList<AiModelProvider> providers)
    {
        _models.Clear();
        _models.AddRange(models);

        _providers.Clear();
        _providers.AddRange(providers);

        // 保持 Arc 内置 ModelPill 隐藏，避免出现英文「More models / Featured」菜单
        if (_composer.Models.Count > 0)
            _composer.Models.Clear();
        if (_composer.Providers.Count > 0)
            _composer.Providers.Clear();
        _composer.SelectedModel = null;

        if (_models.Count == 0)
        {
            _selectedModel = null;
            _selectedEffort = null;
        }
        else if (_selectedModel is not null)
        {
            var refreshed = _models.FirstOrDefault(m =>
                string.Equals(m.Id, _selectedModel.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(m.ProviderId, _selectedModel.ProviderId, StringComparison.OrdinalIgnoreCase))
                ?? _models.FirstOrDefault(m => string.Equals(m.Id, _selectedModel.Id, StringComparison.OrdinalIgnoreCase));
            _selectedModel = refreshed ?? _models[0];
            _selectedEffort = ResolveEffortForModel(_selectedModel, _selectedEffort);
        }

        UpdateModelTriggerVisual();
    }

    /// <summary>同步引擎返回的权限预设清单与当前档位到输入区左下角 DSH PermissionSelect。</summary>
    public void SetPermissionPresets(PermissionPresetState state)
    {
        _permissionState = state;
        var label = !string.IsNullOrWhiteSpace(state.CurrentName)
            ? state.CurrentName
            : FormatPermissionFallbackLabel(state.CurrentKey);
        _permissionLabel.Text = label;
        _permissionIcon.Kind = IconForPermissionKey(state.CurrentKey);
    }

    /// <summary>控制零配置状态（无可用模型时右侧触发器显示「配置模型 ⌄」，点击直达「设置 → 模型」）。</summary>
    public void SetNeedsModelConfiguration(bool needsConfiguration)
    {
        _needsModelConfiguration = needsConfiguration;
        UpdateModelTriggerVisual();
    }

    /// <summary>选中某个模型（按 Id）。</summary>
    public void SelectModel(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            _selectedModel = _models.Count > 0 ? _models[0] : null;
        }
        else
        {
            _selectedModel = _models.FirstOrDefault(m =>
                string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase))
                ?? (_models.Count > 0 ? _models[0] : null);
        }

        _selectedEffort = ResolveEffortForModel(_selectedModel, _selectedEffort);
        UpdateModelTriggerVisual();
    }

    private static ModelEffort? ResolveEffortForModel(AiModel? model, ModelEffort? current)
    {
        if (model is null || !model.SupportsEffort) return null;
        return model.SnapEffort(current ?? model.DefaultEffort ?? ModelEffort.High);
    }

    private void UpdateModelTriggerVisual()
    {
        if (_models.Count == 0 || _needsModelConfiguration)
        {
            _modelNameLabel.Text = "配置模型";
            _modelEffortLabel.Text = string.Empty;
            _modelEffortLabel.IsVisible = false;
            return;
        }

        var current = _selectedModel ?? _models[0];
        _selectedModel = current;
        _selectedEffort = ResolveEffortForModel(current, _selectedEffort);

        _modelNameLabel.Text = string.IsNullOrWhiteSpace(current.Name) ? current.Id : current.Name;
        if (current.SupportsEffort && _selectedEffort is { } eff)
        {
            _modelEffortLabel.Text = FormatEffortLabel(eff);
            _modelEffortLabel.IsVisible = true;
        }
        else
        {
            _modelEffortLabel.Text = string.Empty;
            _modelEffortLabel.IsVisible = false;
        }
    }

    private static string FormatEffortLabel(ModelEffort effort) => effort switch
    {
        ModelEffort.Low => "Low",
        ModelEffort.Medium => "Medium",
        ModelEffort.High => "High",
        ModelEffort.ExtraHigh => "Extra High",
        ModelEffort.Max => "Max",
        _ => effort.ToString(),
    };

    private static LucideIconKind IconForPermissionKey(string? key) =>
        key?.Trim().ToLowerInvariant() switch
        {
            "read-only" or "readonly" => LucideIconKind.Eye,
            "danger-full-access" or "full-access" or "auto-allow" or "unattended" or "bypass" => LucideIconKind.ShieldAlert,
            "auto" or "auto-review" => LucideIconKind.Sparkles,
            _ => LucideIconKind.ShieldCheck,
        };

    private static string FormatPermissionFallbackLabel(string? key) =>
        key?.Trim().ToLowerInvariant() switch
        {
            "read-only" or "readonly" => "仅可查看",
            "danger-full-access" or "full-access" or "auto-allow" or "unattended" => "完全权限",
            "auto" or "auto-review" => "自动审查",
            _ => "工作区内修改",
        };

    private static bool RequiresRiskConfirmation(string presetKey)
    {
        var k = presetKey.Trim().ToLowerInvariant();
        return k is "danger-full-access" or "full-access" or "full_access" or "auto-allow" or "auto_allow" or "unattended" or "bypass" or "unrestricted" or "auto" or "auto-review";
    }

    // ── DSH PermissionSelect 菜单（带每档图标 + 勾选标记 + 高风险确认门禁） ────

    private void ShowPermissionPresetMenu(Control anchor)
    {
        Flyout? flyout = null;
        var content = BuildPermissionMenuContent(
            closeMenu: () => flyout?.Hide(),
            openRiskConfirm: (key, name) =>
            {
                flyout?.Hide();
                ShowPermissionRiskConfirmation(anchor, key, name);
            });
        flyout = DshPopupSurface.CreateFlyout(content, PlacementMode.TopEdgeAlignedLeft);
        flyout.ShowAt(anchor);
    }

    /// <summary>构建 DSH 风格的访问权限菜单内容（供弹出层与无头检查共用）。</summary>
    public Control BuildPermissionMenuContent(Action closeMenu, Action<string, string> openRiskConfirm)
    {
        var stack = new StackPanel { Spacing = 2, MinWidth = 210 };

        if (_permissionState is { Options.Count: > 0 } state)
        {
            foreach (var opt in state.Options)
            {
                var isSelected = string.Equals(opt.Key, state.CurrentKey, StringComparison.OrdinalIgnoreCase);
                var icon = new LucideIcon
                {
                    Kind = IconForPermissionKey(opt.Key),
                    Size = 15,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

                var label = new TextBlock
                {
                    Text = opt.Name,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(label, TextBlock.ForegroundProperty, () =>
                    opt.Selectable ? DshTheme.LabelPrimary : DshTheme.LabelTertiary);

                var rowGrid = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                    ColumnSpacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(icon, 0);
                Grid.SetColumn(label, 1);
                rowGrid.Children.Add(icon);
                rowGrid.Children.Add(label);

                if (isSelected)
                {
                    var check = new LucideIcon
                    {
                        Kind = LucideIconKind.Check,
                        Size = 14,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    DshTheme.Bind(check, LucideIcon.ForegroundProperty, () => DshTheme.LabelPrimary);
                    Grid.SetColumn(check, 2);
                    rowGrid.Children.Add(check);
                }

                var btn = DshPopupSurface.CreateMenuItem(
                    content: rowGrid,
                    minHeight: 34,
                    padding: new Thickness(8, 5),
                    isEnabled: opt.Selectable);
                AutomationProperties.SetName(btn, opt.Name);

                var capturedKey = opt.Key;
                var capturedName = opt.Name;
                btn.Click += (_, _) =>
                {
                    if (isSelected)
                    {
                        closeMenu();
                        return;
                    }
                    if (RequiresRiskConfirmation(capturedKey))
                        openRiskConfirm(capturedKey, capturedName);
                    else
                    {
                        closeMenu();
                        PermissionPresetRequested?.Invoke(capturedKey);
                    }
                };
                stack.Children.Add(btn);
            }
        }
        else
        {
            var loading = new TextBlock
            {
                Text = "正在同步引擎权限档位…",
                FontSize = 12,
                Margin = new Thickness(8, 6),
            };
            DshTheme.Bind(loading, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
            stack.Children.Add(loading);
        }

        return stack;
    }

    private void ShowPermissionRiskConfirmation(Control anchor, string presetKey, string presetName)
    {
        Flyout? flyout = null;

        var title = new TextBlock
        {
            Text = $"确认启用{presetName}？",
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
        };
        DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var desc = new TextBlock
        {
            Text = "启用后，智能体将减少确认步骤，并且可以直接执行更多操作，包括敏感操作、文件修改或外部命令。仅建议在你信任当前任务时使用。",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 320,
        };
        DshTheme.Bind(desc, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var ackCheck = new TKCode.Arc.Checkbox
        {
            Content = "我已了解风险，并愿意继续",
            IsChecked = false,
            FontSize = 12,
        };

        var confirmBtn = new ArcButton
        {
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            Content = $"启用{presetName}",
            IsEnabled = false,
        };
        ackCheck.IsCheckedChanged += (_, _) => confirmBtn.IsEnabled = ackCheck.IsChecked == true;
        confirmBtn.Click += (_, _) =>
        {
            flyout?.Hide();
            PermissionPresetRequested?.Invoke(presetKey);
        };

        var cancelBtn = new ArcButton
        {
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            Content = "取消",
        };
        cancelBtn.Click += (_, _) => flyout?.Hide();

        var body = new StackPanel
        {
            Spacing = 10,
            MaxWidth = 340,
            Children =
            {
                title,
                desc,
                ackCheck,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { cancelBtn, confirmBtn },
                },
            },
        };
        flyout = DshPopupSurface.CreateFlyout(body, PlacementMode.TopEdgeAlignedLeft, padding: new Thickness(14));
        flyout.ShowAt(anchor);
    }

    // ── DSH ModelSelect 两级菜单（对齐 ui-model-selection/ModelSelect.tsx:537-700） ──

    private void ShowModelSelectMenu(Control anchor)
    {
        Flyout? flyout = null;
        var content = BuildModelMenuContent(closeMenu: () => flyout?.Hide());
        flyout = DshPopupSurface.CreateFlyout(content, PlacementMode.TopEdgeAlignedRight);
        _modelChevron.Kind = LucideIconKind.ChevronUp;
        flyout.Closed += (_, _) => _modelChevron.Kind = LucideIconKind.ChevronDown;
        flyout.ShowAt(anchor);
    }

    /// <summary>
    /// 构建 DSH 两级模型与推理等级菜单（严格对齐 <c>ui-model-selection/ModelSelect.tsx:537-714</c>
    /// 与 <c>ui-agent-team/TeamModeToggle.tsx</c>）：
    /// 一级根面板含「模型 › / 推理等级 › / 启用智能体团队协作 ⓘ [Switch]」→
    /// 二级钻入按提供商分组的可搜索模型列表或推理等级列表；按 Esc 返回根面板。
    /// </summary>
    public Control BuildModelMenuContent(Action closeMenu)
    {
        var host = new ContentControl();
        var activePane = "root";

        void ShowRootPane()
        {
            if (_selectedModel is null)
            {
                ShowModelListPane();
                return;
            }

            activePane = "root";
            var rootStack = new StackPanel { Spacing = 2, Width = 268 };

            // 行 1：模型 | 当前模型名 ›（对齐 ModelSelect.tsx:552-558）
            rootStack.Children.Add(BuildDrillCell(
                label: "模型",
                value: string.IsNullOrWhiteSpace(_selectedModel.Name) ? _selectedModel.Id : _selectedModel.Name,
                automationId: "DshModelMenuRootModelCell",
                onClick: ShowModelListPane));

            // 行 2（仅当当前模型支持推理时显示）：推理等级 | High ›（对齐 ModelSelect.tsx:559-565）
            if (_selectedModel.SupportsEffort && _selectedEffort is { } eff)
            {
                rootStack.Children.Add(BuildDrillCell(
                    label: "推理等级",
                    value: FormatEffortLabel(eff),
                    automationId: "DshModelMenuRootEffortCell",
                    onClick: ShowEffortPane));
            }

            // 行 3：启用智能体团队协作 ⓘ [Switch]（对齐 DSH ModelSelect 菜单 options 槽与 ui-agent-team）
            rootStack.Children.Add(BuildAgentTeamToggleRow());

            host.Content = rootStack;
        }

        void ShowModelListPane()
        {
            activePane = "model";
            var showSearch = _models.Count > 4;
            var query = string.Empty;
            var groupsPanel = new StackPanel { Spacing = 2 };

            void RenderGroups()
            {
                groupsPanel.Children.Clear();
                var matchedAny = false;
                var groupIndex = 0;

                var providerOrder = _providers.Count > 0
                    ? _providers
                    : _models
                        .Select(m => m.ProviderId ?? string.Empty)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Select(pid => new AiModelProvider { Id = pid, Name = string.IsNullOrWhiteSpace(pid) ? "模型" : pid })
                        .ToList();

                foreach (var provider in providerOrder)
                {
                    var providerModels = _models
                        .Where(m => string.Equals(m.ProviderId ?? string.Empty, provider.Id ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                        .Where(m => string.IsNullOrWhiteSpace(query)
                            || (m.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                            || (m.Id?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                        .ToList();

                    if (providerModels.Count == 0) continue;
                    matchedAny = true;

                    var groupHeading = new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(provider.Name) ? provider.Id : provider.Name,
                        FontSize = 11.5,
                        FontWeight = FontWeight.Medium,
                        Margin = groupIndex == 0 ? new Thickness(8, 4, 8, 2) : new Thickness(8, 10, 8, 2),
                    };
                    DshTheme.Bind(groupHeading, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                    groupsPanel.Children.Add(groupHeading);
                    groupIndex++;

                    foreach (var model in providerModels)
                    {
                        var captured = model;
                        var isSelected = _selectedModel is not null
                            && string.Equals(_selectedModel.Id, model.Id, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(_selectedModel.ProviderId, model.ProviderId, StringComparison.OrdinalIgnoreCase);

                        var nameText = new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(model.Name) ? model.Id : model.Name,
                            FontSize = 13,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        };
                        DshTheme.Bind(nameText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

                        var rowGrid = new Grid
                        {
                            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                            ColumnSpacing = 8,
                            VerticalAlignment = VerticalAlignment.Center,
                        };
                        Grid.SetColumn(nameText, 0);
                        rowGrid.Children.Add(nameText);

                        if (isSelected)
                        {
                            var check = new LucideIcon
                            {
                                Kind = LucideIconKind.Check,
                                Size = 14,
                                VerticalAlignment = VerticalAlignment.Center,
                            };
                            DshTheme.Bind(check, LucideIcon.ForegroundProperty, () => DshTheme.LabelPrimary);
                            Grid.SetColumn(check, 1);
                            rowGrid.Children.Add(check);
                        }

                        var rowBtn = DshPopupSurface.CreateMenuItem(
                            content: rowGrid,
                            minHeight: 34,
                            padding: new Thickness(8, 5));
                        AutomationProperties.SetName(rowBtn, nameText.Text ?? captured.Id);
                        rowBtn.Click += (_, _) =>
                        {
                            var changed = _selectedModel is null
                                || !string.Equals(_selectedModel.Id, captured.Id, StringComparison.OrdinalIgnoreCase)
                                || !string.Equals(_selectedModel.ProviderId, captured.ProviderId, StringComparison.OrdinalIgnoreCase);
                            _selectedModel = captured;
                            var prevEffort = _selectedEffort;
                            _selectedEffort = ResolveEffortForModel(captured, _selectedEffort);
                            UpdateModelTriggerVisual();
                            closeMenu();

                            if (changed && !string.IsNullOrWhiteSpace(captured.Id))
                            {
                                ModelChanged?.Invoke(captured.Id);
                                ModelChangedWithProvider?.Invoke(captured.Id, captured.ProviderId);
                            }
                            if (prevEffort != _selectedEffort)
                                EffortChanged?.Invoke(_selectedEffort);
                        };
                        groupsPanel.Children.Add(rowBtn);
                    }
                }

                if (!matchedAny)
                {
                    var empty = new TextBlock
                    {
                        Text = _models.Count == 0 ? "暂无可用模型" : "没有匹配的模型。",
                        FontSize = 12,
                        Margin = new Thickness(8, 8),
                    };
                    DshTheme.Bind(empty, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                    groupsPanel.Children.Add(empty);
                }
            }

            var paneStack = new StackPanel { Spacing = 2, MinWidth = 240, MaxWidth = 360 };

            if (showSearch)
            {
                // 对齐 DSH ModelSelect.module.css:175-243：无边框搜索行 + 有内容时右侧清除 ×
                var search = new TextBox
                {
                    PlaceholderText = "搜索模型…",
                    FontSize = 12,
                    MinHeight = 30,
                    Height = 30,
                    Padding = new Thickness(8, 5, 28, 5),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                DshTheme.Bind(search, TextBox.ForegroundProperty, () => DshTheme.LabelPrimary);
                AutomationProperties.SetAutomationId(search, "DshModelSearchInput");
                AutomationProperties.SetName(search, "搜索模型");

                var clearIcon = new LucideIcon { Kind = LucideIconKind.X, Size = 12 };
                DshTheme.Bind(clearIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);
                var clearBtn = new Avalonia.Controls.Button
                {
                    Content = clearIcon,
                    Width = 22,
                    Height = 22,
                    Padding = new Thickness(0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0),
                    IsVisible = false,
                };
                AutomationProperties.SetName(clearBtn, "清除搜索");
                clearBtn.Click += (_, _) => search.Text = string.Empty;

                search.PropertyChanged += (_, e) =>
                {
                    if (e.Property != TextBox.TextProperty) return;
                    query = search.Text?.Trim() ?? string.Empty;
                    clearBtn.IsVisible = query.Length > 0;
                    RenderGroups();
                };

                var searchRow = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                searchRow.Children.Add(search);
                searchRow.Children.Add(clearBtn);
                paneStack.Children.Add(searchRow);
            }

            paneStack.Children.Add(new ScrollArea
            {
                MaxHeight = 300,
                Orientation = ScrollAreaOrientation.Vertical,
                OverlayScrollbarMode = ScrollAreaScrollbarMode.Auto,
                FadeLength = 0,
                Content = groupsPanel,
            });

            RenderGroups();
            host.Content = paneStack;
        }

        void ShowEffortPane()
        {
            activePane = "effort";
            var paneStack = new StackPanel { Spacing = 2, Width = 220 };

            var levels = _selectedModel?.EffortLevels;
            if (levels is null || levels.Count == 0)
            {
                var empty = new TextBlock
                {
                    Text = "当前模型未提供推理等级。",
                    FontSize = 12,
                    Margin = new Thickness(8, 8),
                };
                DshTheme.Bind(empty, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                paneStack.Children.Add(empty);
            }
            else
            {
                foreach (var level in levels)
                {
                    var captured = level;
                    var isSelected = _selectedEffort == level;
                    var text = new TextBlock
                    {
                        Text = FormatEffortLabel(level),
                        FontSize = 13,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    DshTheme.Bind(text, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

                    var rowGrid = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                        ColumnSpacing = 8,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(text, 0);
                    rowGrid.Children.Add(text);

                    if (isSelected)
                    {
                        var check = new LucideIcon
                        {
                            Kind = LucideIconKind.Check,
                            Size = 14,
                            VerticalAlignment = VerticalAlignment.Center,
                        };
                        DshTheme.Bind(check, LucideIcon.ForegroundProperty, () => DshTheme.LabelPrimary);
                        Grid.SetColumn(check, 1);
                        rowGrid.Children.Add(check);
                    }

                    var rowBtn = DshPopupSurface.CreateMenuItem(
                        content: rowGrid,
                        minHeight: 34,
                        padding: new Thickness(8, 5));
                    AutomationProperties.SetName(rowBtn, FormatEffortLabel(level));
                    rowBtn.Click += (_, _) =>
                    {
                        var changed = _selectedEffort != captured;
                        _selectedEffort = captured;
                        UpdateModelTriggerVisual();
                        closeMenu();
                        if (changed)
                            EffortChanged?.Invoke(captured);
                    };
                    paneStack.Children.Add(rowBtn);
                }
            }

            host.Content = paneStack;
        }

        // 对齐 DSH ModelSelect.tsx:317-323：在二级面板按 Esc 先返回根面板，根面板按 Esc 关闭浮层
        host.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape && activePane != "root" && _selectedModel is not null)
            {
                e.Handled = true;
                ShowRootPane();
            }
        };

        ShowRootPane();
        return host;
    }

    private static Avalonia.Controls.Button BuildDrillCell(string label, string value, string automationId, Action onClick)
    {
        var left = new TextBlock
        {
            Text = label,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(left, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var right = new TextBlock
        {
            Text = value,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        DshTheme.Bind(right, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);

        var chevron = new LucideIcon
        {
            Kind = LucideIconKind.ChevronRight,
            Size = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(chevron, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 1);
        Grid.SetColumn(chevron, 2);
        grid.Children.Add(left);
        grid.Children.Add(right);
        grid.Children.Add(chevron);

        var btn = DshPopupSurface.CreateMenuItem(
            content: grid,
            minHeight: 36,
            padding: new Thickness(10, 5));
        AutomationProperties.SetAutomationId(btn, automationId);
        AutomationProperties.SetName(btn, $"{label}：{value}");
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private Control BuildAgentTeamToggleRow()
    {
        var label = new TextBlock
        {
            Text = "启用智能体团队协作",
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(label, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var infoIcon = new LucideIcon
        {
            Kind = LucideIconKind.Info,
            Size = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(infoIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelTertiary);

        var desc = new TextBlock
        {
            Text = "通过共享任务板协调多个智能体的分工与进度，复杂任务表现更佳，token 开销也相应更高。",
            FontSize = 11.5,
            LineHeight = 17,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(10, 2, 10, 6),
            IsVisible = false,
        };
        DshTheme.Bind(desc, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var infoBtn = new Avalonia.Controls.Button
        {
            Content = infoIcon,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2),
            MinWidth = 0,
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        AutomationProperties.SetAutomationId(infoBtn, "DshModelMenuTeamInfoBtn");
        AutomationProperties.SetName(infoBtn, "智能体团队协作说明");
        infoBtn.Click += (_, _) => desc.IsVisible = !desc.IsVisible;

        var leftStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { label, infoBtn },
        };

        var teamSwitch = new TKCode.Arc.Switch
        {
            IsChecked = _agentTeamEnabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(teamSwitch, "DshModelMenuTeamSwitch");
        AutomationProperties.SetName(teamSwitch, "启用智能体团队协作");
        teamSwitch.IsCheckedChanged += (_, _) =>
        {
            var next = teamSwitch.IsChecked == true;
            if (next == _agentTeamEnabled) return;
            _agentTeamEnabled = next;
            AgentTeamModeChanged?.Invoke(next);
        };

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12,
            MinHeight = 36,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(leftStack, 0);
        Grid.SetColumn(teamSwitch, 1);
        rowGrid.Children.Add(leftStack);
        rowGrid.Children.Add(teamSwitch);

        var rowBorder = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 2),
            Background = Brushes.Transparent,
            Child = rowGrid,
        };
        var hovered = false;
        void RefreshBg() => rowBorder.Background = hovered
            ? DshTheme.Brush(DshTheme.InteractiveHover)
            : Brushes.Transparent;
        DshTheme.Bind(rowBorder, RefreshBg);
        rowBorder.PointerEntered += (_, _) => { hovered = true; RefreshBg(); };
        rowBorder.PointerExited += (_, _) => { hovered = false; RefreshBg(); };

        return new StackPanel
        {
            Spacing = 0,
            Children = { rowBorder, desc },
        };
    }

    public void SetMentionGroups(IReadOnlyList<string> groups)
    {
        _composer.MentionGroups.Clear();
        foreach (var g in groups) _composer.MentionGroups.Add(g);
    }

    public void AddContextItem(AiContextItem item)
    {
        if (_composer.ContextItems.Any(existing => existing.Id == item.Id)) return;
        _composer.ContextItems.Add(item);
    }

    public void SetContextItems(IReadOnlyList<AiContextItem> items)
    {
        _composer.ContextItems.Clear();
        foreach (var i in items) _composer.ContextItems.Add(i);
    }

    /// <summary>收集本轮显式附件与 @ 引用条目的规范路径（去重）。</summary>
    public IReadOnlyList<string> CollectTurnAttachments(AiComposerMessage? message)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in AttachedPaths)
        {
            if (!string.IsNullOrWhiteSpace(path) && seen.Add(path.Trim()))
                result.Add(path.Trim());
        }

        foreach (var mention in ExtractMentions(message))
        {
            var candidate = !string.IsNullOrWhiteSpace(mention.Id)
                ? mention.Id
                : (!string.IsNullOrWhiteSpace(mention.Label) ? mention.Label : mention.Text);
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                var cleaned = candidate.Trim().TrimStart('@');
                if (cleaned.Length > 0 && seen.Add(cleaned))
                    result.Add(cleaned);
            }
        }

        return result;
    }

    public IReadOnlyList<string> AttachedPaths =>
        [.. _composer.Attachments.Select(a => a.File?.TryGetLocalPath() ?? a.Name)];

    public void ClearAttachments() => _composer.Attachments.Clear();

    public int AddDroppedFiles(IEnumerable<IStorageItem> items)
    {
        var added = 0;
        var existing = new HashSet<string>(AttachedPaths, StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            var localPath = item.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(localPath) || !existing.Add(localPath))
                continue;

            var name = Path.GetFileName(localPath.TrimEnd('/', '\\'));
            if (string.IsNullOrEmpty(name)) name = localPath;

            long size = 0;
            try
            {
                if (File.Exists(localPath))
                    size = new FileInfo(localPath).Length;
            }
            catch
            {
                // 忽略无法读取大小的文件
            }

            var ext = Path.GetExtension(localPath).ToLowerInvariant();
            var isImage = ext is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp";

            _composer.Attachments.Add(new AiAttachment
            {
                Id = $"drop-{Guid.NewGuid():N}"[..16],
                Name = localPath,
                File = item as IStorageFile,
                Size = size,
                Kind = isImage ? AiAttachmentKind.Image : AiAttachmentKind.File,
                Status = AiAttachmentStatus.Ready,
            });
            added++;
        }

        return added;
    }

    /// <summary>当前是否处于待决锁。</summary>
    public bool IsApprovalPending => _approvalPending;

    /// <summary>当前是否有待答复的用户提问卡片（P8d D2）。</summary>
    public bool IsQuestionPending => _questionPending;

    public void SetApprovalPending(bool pending, string? toolName = null)
    {
        _approvalPending = pending;
        _approvalToolName = pending ? toolName : null;
        UpdateLockHint();
        UpdateSendState();
    }

    public void SetQuestionPending(bool pending, string? header = null)
    {
        _questionPending = pending;
        _questionHeader = pending ? header : null;
        UpdateLockHint();
        UpdateSendState();
    }

    private void UpdateLockHint()
    {
        if (_approvalPending)
        {
            _lockHintRow.IsVisible = true;
            _lockIcon.Kind = LucideIconKind.TriangleAlert;
            var fg = DshTheme.Brush(DshTheme.WarningText);
            _lockIcon.Foreground = fg;
            _lockHint.Foreground = fg;
            _lockHint.Text = $"有审批待处理（{_approvalToolName ?? "工具调用"}），处理后才能继续发送。";
        }
        else if (_questionPending)
        {
            _lockHintRow.IsVisible = true;
            _lockIcon.Kind = LucideIconKind.CircleHelp;
            var fg = DshTheme.Brush(DshTheme.LabelSecondary);
            _lockIcon.Foreground = fg;
            _lockHint.Foreground = fg;
            _lockHint.Text = $"模型正在等待你的回复（{_questionHeader ?? "澄清提问"}），提交或跳过后继续。";
        }
        else
        {
            _lockHintRow.IsVisible = false;
            _lockHint.Text = null;
        }
    }

    /// <summary>回合开始 / 结束：切换发送键与停止键。</summary>
    public void SetGenerating(bool generating)
    {
        _composer.IsGenerating = generating;
        UpdateSendState();
    }

    /// <summary>把焦点放回输入框（切会话、审批结束后）。</summary>
    public void FocusInput() => _composer.FocusInput();

    public void SetText(string text) => _composer.SetPrompt(text);

    private void UpdateSendState()
    {
        _composer.IsEnabled = !(_approvalPending || _questionPending) || _composer.IsGenerating;
    }
}
