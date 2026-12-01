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
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 附着式提问交互卡片（P8d D2：<c>ask_user_question</c>）。
/// </summary>
/// <remarks>
/// <b>与 <see cref="ApprovalCard"/> 同处消息流下方、输入区上方的非虚拟化附着区</b>：
/// 提问会阻塞当前回合，绝不进虚拟化列表（防滚出视口被回收），也不弹窗遮挡上下文。
/// <para>
/// 支持单题/多题分段切换（Arc <see cref="SegmentedControl"/>）、单选/多选选项按钮、
/// 自定义补充输入（自动写入 <see cref="UserQuestionDraftStore"/> 防切走丢草稿）、
/// 以及等待计时 + 超时自动锁定。
/// </para>
/// </remarks>
public sealed class AskUserQuestionCard : UserControl
{
    private readonly UserQuestionRequest _request;
    private readonly UserQuestionDraftStore _draftStore;
    private readonly UserQuestionDraft _draft;
    private readonly DateTimeOffset _createdAt;
    private readonly DispatcherTimer _timer;

    private readonly TextBlock _timerText;
    private readonly TextBlock _progressText;
    private readonly TKCode.Arc.SegmentedControl _questionTabs = new();
    private readonly ScrollArea _tabsScroller;
    private readonly StackPanel _questionBody = new() { Spacing = 8 };
    private readonly Dictionary<string, (ArcButton Button, TextBlock Label)> _activeOptionButtons = new(StringComparer.Ordinal);
    private string? _renderedQuestionId;
    private readonly StackPanel _footerBar;
    private readonly ArcButton _submitButton;
    private readonly ArcButton _cancelButton;
    private readonly TextBlock _resolvedSummary;

    private bool _updatingTabs;
    private bool _resolved;

    /// <summary>用户提交回答或跳过提问时触发。</summary>
    public event Action<UserQuestionResponse>? Responded;

    /// <summary>请求 Id。</summary>
    public string RequestId => _request.RequestId;
    public string SessionId => _request.SessionId;
    public string Header => _request.Questions.FirstOrDefault()?.Header ?? "澄清提问";
    public bool HasResponded => _resolved;

    /// <summary>是否已作答、跳过或超时。</summary>
    public bool IsResolved => _resolved || IsExpired;

    /// <summary>是否已超时。</summary>
    public bool IsExpired => DateTimeOffset.Now >= _request.ExpiresAt;

    /// <summary>当前展示的题目索引。</summary>
    public int ActiveQuestionIndex => _draft.ActiveIndex;

    /// <summary>本卡片绑定的草稿对象（持久存于 <see cref="UserQuestionDraftStore"/>）。</summary>
    public UserQuestionDraft Draft => _draft;

    /// <summary>多题切换器（供无头检查断言结构）。</summary>
    public TKCode.Arc.SegmentedControl QuestionTabs => _questionTabs;

    /// <summary>提交按钮（供无头检查验证状态与变体）。</summary>
    public ArcButton SubmitButton => _submitButton;

    /// <summary>跳过按钮（供无头检查验证状态与变体）。</summary>
    public ArcButton CancelButton => _cancelButton;

    /// <summary>当前计时显示文本。</summary>
    public string TimerText => _timerText.Text ?? string.Empty;

    public AskUserQuestionCard(
        UserQuestionRequest request,
        UserQuestionDraftStore? draftStore = null,
        DateTimeOffset? createdAt = null)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _draftStore = draftStore ?? new UserQuestionDraftStore();
        _draft = _draftStore.GetOrCreate(request.RequestId);
        _createdAt = createdAt ?? DateTimeOffset.Now;

        if (_draft.ActiveIndex < 0 || _draft.ActiveIndex >= _request.Questions.Count)
            _draft.ActiveIndex = 0;

        _timerText = new TextBlock
        {
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = DshTheme.MonoFont,
        };
        DshTheme.Bind(_timerText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        _progressText = new TextBlock
        {
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(_progressText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        _resolvedSummary = new TextBlock
        {
            FontSize = 12,
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
        };
        DshTheme.Bind(_resolvedSummary, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        AutomationProperties.SetName(_questionTabs, "问题切换");
        _tabsScroller = new ScrollArea
        {
            Orientation = ScrollAreaOrientation.Horizontal,
            OverlayScrollbarMode = ScrollAreaScrollbarMode.Auto,
            FadeLength = 0,
            Content = _questionTabs,
        };

        _cancelButton = new ArcButton
        {
            Content = "跳过",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _cancelButton.Click += (_, _) => Cancel("用户跳过了提问");

        _submitButton = new ArcButton
        {
            Content = "提交回答",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false,
        };
        _submitButton.Click += (_, _) => Submit();

        var rightButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _cancelButton, _submitButton },
        };

        var footerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_progressText, 0);
        footerGrid.Children.Add(_progressText);
        Grid.SetColumn(rightButtons, 1);
        footerGrid.Children.Add(rightButtons);

        _footerBar = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 6, 0, 0),
            Children = { footerGrid },
        };

        _questionTabs.SelectionChanged += (_, _) =>
        {
            if (_updatingTabs || _resolved) return;
            var idx = _questionTabs.SelectedIndex;
            if (idx >= 0 && idx < _request.Questions.Count)
            {
                _draft.ActiveIndex = idx;
                RenderActiveQuestion();
            }
        };

        var stack = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                BuildHeader(),
                _tabsScroller,
                _questionBody,
                _footerBar,
                _resolvedSummary,
            },
        };

        var cardBorder = new Border
        {
            Margin = new Thickness(12, 6),
            Padding = new Thickness(12, 10),
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            BorderThickness = new Thickness(1),
            Child = stack,
        };
        DshTheme.Bind(cardBorder, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        DshTheme.Bind(cardBorder, Border.BackgroundProperty, () => DshTheme.Layer2);
        Content = cardBorder;

        KeyDown += (_, e) =>
        {
            if (IsResolved) return;
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Cancel("用户跳过了提问");
            }
        };

        RebuildTabs();
        RenderActiveQuestion();
        UpdateProgressAndSubmit();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        _timerText.Text = UserQuestionTimer.Format(DateTimeOffset.Now - _createdAt, request.ExpiresAt - DateTimeOffset.Now);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_resolved) _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
    }

    /// <summary>切换到指定题目索引（保留当前草稿）。</summary>
    public void SelectQuestion(int index)
    {
        if (index < 0 || index >= _request.Questions.Count) return;
        _draft.ActiveIndex = index;
        SyncTabSelection();
        RenderActiveQuestion();
    }

    /// <summary>编程勾选或切换预设选项（同步写入草稿并原地刷新按钮状态，不破坏键盘焦点）。</summary>
    public void ToggleOption(string questionId, string optionLabel)
    {
        if (IsResolved) return;
        var prompt = _request.Questions.FirstOrDefault(q =>
            string.Equals(q.Id, questionId, StringComparison.Ordinal));
        if (prompt is null) return;

        var hadAnswer = _draft.HasAnswer(questionId);
        _draft.ToggleOption(questionId, optionLabel, prompt.MultiSelect);
        if (_draft.HasAnswer(questionId) != hadAnswer)
            RebuildTabs();

        if (string.Equals(_renderedQuestionId, questionId, StringComparison.Ordinal))
            SyncActiveOptionVisuals(prompt);
        else
            RenderActiveQuestion();

        UpdateProgressAndSubmit();
    }

    /// <summary>编程写入自定义文本草稿。</summary>
    public void SetCustomText(string questionId, string text)
    {
        if (IsResolved) return;
        var hadAnswer = _draft.HasAnswer(questionId);
        _draft.SetCustomText(questionId, text);
        if (_draft.HasAnswer(questionId) != hadAnswer)
            RebuildTabs();
        UpdateProgressAndSubmit();
    }

    /// <summary>提交全部回答；题目未全部作答时静默不提交。</summary>
    public bool Submit()
    {
        if (IsResolved) return false;
        if (!_draft.IsComplete(_request.Questions)) return false;

        var response = _draft.BuildResponse(_request.RequestId, _request.Questions);
        Complete(response);
        return true;
    }

    /// <summary>跳过/取消本次提问。</summary>
    public bool Cancel(string? reason = null)
    {
        if (IsResolved) return false;

        var response = new UserQuestionResponse(
            RequestId: _request.RequestId,
            Answers: [],
            Cancelled: true,
            CancelReason: reason ?? "用户跳过了提问");
        Complete(response);
        return true;
    }

    private Control BuildHeader()
    {
        var countLabel = _request.Questions.Count > 1
            ? $"需要你的回复（共 {_request.Questions.Count} 题）"
            : "需要你的回复";

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TKCode.Arc.Icons.Lucide.LucideIcon
                {
                    Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.CircleHelp,
                    Size = 14,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                new TextBlock
                {
                    Text = countLabel,
                    FontSize = 13,
                    FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(titleRow, 0);
        row.Children.Add(titleRow);
        Grid.SetColumn(_timerText, 1);
        row.Children.Add(_timerText);
        return row;
    }

    private void RebuildTabs()
    {
        var showTabs = !_resolved && _request.Questions.Count > 1;
        _tabsScroller.IsVisible = showTabs;
        _questionTabs.IsVisible = showTabs;
        if (_request.Questions.Count <= 1) return;

        _updatingTabs = true;
        try
        {
            _questionTabs.Items.Clear();
            for (var i = 0; i < _request.Questions.Count; i++)
            {
                var q = _request.Questions[i];
                var doneMark = _draft.HasAnswer(q.Id) ? " ✓" : string.Empty;
                var label = $"{i + 1}. {q.Header}{doneMark}";
                _questionTabs.Items.Add(new TKCode.Arc.SegmentedOption
                {
                    Value = q.Id,
                    Label = label,
                });
            }

            _questionTabs.SelectedIndex = _draft.ActiveIndex;
        }
        finally
        {
            _updatingTabs = false;
        }
    }

    private void SyncTabSelection()
    {
        if (_request.Questions.Count <= 1) return;
        _updatingTabs = true;
        try
        {
            _questionTabs.SelectedIndex = _draft.ActiveIndex;
        }
        finally
        {
            _updatingTabs = false;
        }
    }

    private void RenderActiveQuestion()
    {
        _questionBody.Children.Clear();
        _activeOptionButtons.Clear();
        _renderedQuestionId = null;
        if (_resolved || _request.Questions.Count == 0) return;

        var prompt = _request.Questions[_draft.ActiveIndex];
        _renderedQuestionId = prompt.Id;
        var modeHint = prompt.MultiSelect ? "可多选" : "单选";

        _questionBody.Children.Add(new TextBlock
        {
            Text = $"{prompt.Question}（{modeHint}）",
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
        });

        if (prompt.Options.Count > 0)
        {
            var optionsPanel = new StackPanel { Spacing = 6 };
            foreach (var opt in prompt.Options)
            {
                var capturedLabel = opt.Label;
                var textBlock = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                // 仅 _submitButton 使用 Primary，选项按钮统一用 Secondary + 强调边框区分选中态（遵守每屏一主按钮）
                var btn = new ArcButton
                {
                    Content = textBlock,
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
                btn.Click += (_, _) => ToggleOption(prompt.Id, capturedLabel);
                _activeOptionButtons[capturedLabel] = (btn, textBlock);

                if (string.IsNullOrWhiteSpace(opt.Description))
                {
                    optionsPanel.Children.Add(btn);
                }
                else
                {
                    var desc = new TextBlock
                    {
                        Text = opt.Description,
                        FontSize = 11,
                        Margin = new Thickness(4, 0, 0, 0),
                        TextWrapping = TextWrapping.Wrap,
                    };
                    DshTheme.Bind(desc, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
                    optionsPanel.Children.Add(new StackPanel
                    {
                        Spacing = 2,
                        Children = { btn, desc },
                    });
                }
            }

            SyncActiveOptionVisuals(prompt);
            _questionBody.Children.Add(optionsPanel);
        }

        if (prompt.AllowCustom)
        {
            var customBox = new Input
            {
                Text = _draft.GetCustomText(prompt.Id),
                Label = "补充说明",
                IsLabelVisible = false,
                PlaceholderText = "补充说明或自定义回答（自动保留草稿）…",
                Size = ControlSize.Small,
            };
            AutomationProperties.SetName(customBox, $"{prompt.Header} 补充说明");
            customBox.TextChanged += (_, _) =>
            {
                if (_resolved) return;
                SetCustomText(prompt.Id, customBox.Text ?? string.Empty);
            };
            customBox.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && _draft.IsComplete(_request.Questions))
                {
                    e.Handled = true;
                    Submit();
                }
            };
            _questionBody.Children.Add(customBox);
        }
    }

    private void SyncActiveOptionVisuals(UserQuestionPrompt prompt)
    {
        foreach (var (optionLabel, (btn, textBlock)) in _activeOptionButtons)
        {
            var isSelected = _draft.IsSelected(prompt.Id, optionLabel);
            textBlock.Text = isSelected ? $"✓ {optionLabel}" : optionLabel;
            btn.BorderBrush = isSelected ? DshTheme.Brush(DshTheme.Accent) : null;
            AutomationProperties.SetName(btn, isSelected ? $"{optionLabel}（已选中）" : optionLabel);
        }
    }

    private void UpdateProgressAndSubmit()
    {
        var answered = _draft.AnsweredCount(_request.Questions);
        var total = _request.Questions.Count;
        var complete = _draft.IsComplete(_request.Questions);

        _progressText.Text = answered > 0
            ? $"已答 {answered} / {total} 题 · 草稿已暂存"
            : $"共 {total} 题 · 请选择或填写后提交";

        _submitButton.IsEnabled = !IsResolved && complete;
        _cancelButton.IsEnabled = !IsResolved;
    }

    private void Complete(UserQuestionResponse response, bool expired = false)
    {
        _resolved = true;
        _timer.Stop();
        _draftStore.Remove(_request.RequestId);

        _tabsScroller.IsVisible = false;
        _questionTabs.IsVisible = false;
        _questionBody.IsVisible = false;
        _footerBar.IsVisible = false;

        _resolvedSummary.Text = UserQuestionDraft.SummarizeResponse(_request.Questions, response);
        _resolvedSummary.IsVisible = true;
        _timerText.Text = expired ? "已超时" : response.Cancelled ? "已跳过" : "已提交";

        Responded?.Invoke(response);
    }

    internal void Tick()
    {
        if (_resolved) return;

        var now = DateTimeOffset.Now;
        var remaining = _request.ExpiresAt - now;
        var elapsed = now - _createdAt;

        if (remaining <= TimeSpan.Zero)
        {
            Complete(new UserQuestionResponse(RequestId, [], Cancelled: true,
                CancelReason: "提问等待已超时"), expired: true);
            return;
        }

        _timerText.Text = UserQuestionTimer.Format(elapsed, remaining);
    }
}
