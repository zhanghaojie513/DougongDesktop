using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 消息输入区：文本 + 发送 / 停止 + 待决锁。
/// </summary>
/// <remarks>
/// <b>用 <see cref="AiComposer"/> 而不是自建 TextBox</b>：它已经把
/// "生成时发送键变停止键"、"空文本时不可发送"、"/ 命令与 @ 提及"、
/// 随文本增长的输入框这些做完了。自建至少要两三百行，而且键盘可达性与
/// 无障碍文案做不到一致。
/// <para>
/// <b>本类只负责三件 Arc 不管的事</b>：
/// <list type="number">
/// <item>把 Sent / StopRequested 转成宿主能懂的回调</item>
/// <item><b>待决锁</b>——有审批没答时禁用输入并说明原因（P6 判据）</item>
/// <item>正在生成时禁止再次发送（Arc 的发送键已变停止键，但仍要防键盘回车）</item>
/// </list>
/// </para>
/// <para>
/// <b>待决锁为什么必须有</b>：审批未答时用户再发一条，等于在一个"等授权"的
/// 回合上叠加新回合。引擎侧会拒绝（同一会话不能并发回合），但用户看到的是
/// "发不出去"，而不是"请先处理审批"。锁的意义是把原因说清楚。
/// </para>
/// </remarks>
public sealed class Composer : UserControl
{
    private readonly AiComposer _composer;
    private readonly Grid _lockHintRow;
    private readonly LucideIcon _lockIcon;
    private readonly TextBlock _lockHint;

    /// <summary>当前是否有未答复的审批。</summary>
    private bool _approvalPending;
    private string? _approvalToolName;

    /// <summary>当前是否有未答复的提问卡片（P8d D2）。</summary>
    private bool _questionPending;
    private string? _questionHeader;

    /// <summary>用户发出消息。参数是正文。</summary>
    public event Action<string>? Submitted;

    /// <summary>用户请求停止当前回合。</summary>
    public event Action? StopRequested;

    public Composer()
    {
        _composer = new AiComposer
        {
            Placeholder = "输入消息，Enter 发送，Shift+Enter 换行",
            MinLines = 1,
            MaxLines = 8,
            // P8b 起启用。加号 → 菜单 → "Upload file" 会调
            // AiComposer.BrowseAsync()，**它自己开系统选择器**
            // （内部走 TopLevel.StorageProvider）。
            // 所以不需要我们在外面注入 picker——查文档时差点白写一层抽象。
            IsAttachmentEnabled = true,

            // UploadHandler 保持 null：本地客户端没有上传服务，
            // 附件直接进入 Ready 状态。设一个假的进度条会让用户以为在上传网盘。
            UploadHandler = null,
            IsGenerating = false,
        };

        _composer.Sent += (_, e) =>
        {
            if (_approvalPending || _questionPending || _composer.IsGenerating) return;

            // 先看有没有命令 token：/clear 这类是**本地动作**，
            // 不该当成消息发给引擎。
            //
            // Arc 没有"命令被选中"的独立事件——命令以 token 形式随 Sent 一起回来。
            // 所以判断"这一条是命令还是普通消息"只能看 Tokens。
            if (TryRunCommand(e.Message))
            {
                _composer.Clear();
                return;
            }

            var text = e.Message?.Text?.Trim();
            if (string.IsNullOrEmpty(text)) return;

            _composer.Clear();
            Submitted?.Invoke(text);
        };

        _composer.StopRequested += (_, _) => StopRequested?.Invoke();

        _composer.ModelChanged += (_, e) =>
        {
            if (e.NewModel?.Id is { Length: > 0 } id) ModelChanged?.Invoke(id);
        };

        // 待决提示：不遮挡输入框，就压在输入框上方一行（带图标，不靠纯色表达）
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

        Content = new StackPanel
        {
            Spacing = 0,
            Children = { GoalStrip, _lockHintRow, _composer },
        };
    }

    /// <summary>输入区顶部的目标上下文条带（P8d D6，无目标时不占位）。</summary>
    public GoalStripBar GoalStrip { get; } = new();

    /// <summary>用户在目标条带上点击暂停/继续/完成/清除动作。</summary>
    public event Action<GoalCommandAction>? GoalActionRequested;

    /// <summary>刷新输入区目标条带。</summary>
    public void SetGoal(SessionGoalSnapshot? goal) => GoalStrip.Apply(goal);

    /// <summary>
    /// 如果这条输入里带命令 token，执行它并返回 true。
    /// </summary>
    /// <remarks>
    /// <b>为什么用 token 而不是解析文本</b>：用户可能手打 "/clear" 当普通文本。
    /// token 是 Arc 在用户真正从命令列表里选中时才会产生的，用它区分
    /// "选中了命令"和"打了个像命令的词"。
    /// <para>
    /// <b>命令优先于正文</b>：带命令的输入不发给引擎。
    /// 这一条与 dsh 一致——斜杠命令是本地动作。
    /// </para>
    /// </remarks>
    private bool TryRunCommand(AiComposerMessage? message)
    {
        if (message?.Tokens is not { Count: > 0 }) return false;

        foreach (var token in message.Tokens)
        {
            // 只认命令类 token；提及（@）与命令不是一回事。
            // 强类型访问 Kind，不用反射——反射写错属性名只会静默返回 null，
            // 表现是"命令没反应"，那种 bug 极难查。
            if (token.Kind != AiComposerTokenKind.Command) continue;
            if (token.Id is not { Length: > 0 } id) continue;

            // 取出命令之外的用户补充文本（例如 `/review src/App.cs` 里的 `src/App.cs`）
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

    /// <summary>
    /// 取出这条输入里被 "&#64;" 引用的条目。
    /// </summary>
    /// <remarks>
    /// <b>引用与命令分开处理</b>：选命令是"执行一个动作"，选引用是"给正文加上下文"。
    /// 引用要和正文一起发给引擎，所以不能在 Sent 里提前返回。
    /// </remarks>
    public IReadOnlyList<AiPromptToken> ExtractMentions(AiComposerMessage? message) =>
        message?.Tokens is { Count: > 0 } tokens
            ? [.. tokens.Where(t => t.Kind == AiComposerTokenKind.Mention)]
            : [];

    /// <summary>用户从 "/" 列表选中并发送了一条命令。</summary>
    public event Action<string>? CommandInvoked;

    /// <summary>用户从 "/" 列表选中命令并附带补充文本（供 `/skill-name ...` 引用使用，P8d D7）。</summary>
    public event Action<string, string?>? CommandWithTextInvoked;

    /// <summary>底层控件，供诊断确认尺寸。</summary>
    public AiComposer Inner => _composer;

    /// <summary>
    /// 装上斜杠命令。
    /// </summary>
    /// <remarks>
    /// <b>命令由宿主提供而不是写死在这里</b>：命令的可用性取决于当前状态
    /// （引擎连上没有、有没有会话）。写死在 Composer 里会让它需要知道
    /// 这些状态，而它应当只负责输入。
    /// </remarks>
    public void SetCommands(IReadOnlyList<AiCommand> commands)
    {
        _composer.Commands.Clear();
        foreach (var c in commands) _composer.Commands.Add(c);
    }

    /// <summary>
    /// 装上模型清单与 provider 分组。
    /// </summary>
    /// <remarks>
    /// <b>空列表会隐藏模型 pill</b>（Arc 的行为）。这正是我们要的：
    /// 没连引擎时不该显示一个点不开的模型选择器。
    /// </remarks>
    public void SetModels(IReadOnlyList<AiModel> models, IReadOnlyList<AiModelProvider> providers)
    {
        _composer.Models.Clear();
        foreach (var m in models) _composer.Models.Add(m);

        _composer.Providers.Clear();
        foreach (var p in providers) _composer.Providers.Add(p);
    }

    /// <summary>选中某个模型（按 Id）。</summary>
    /// <remarks>
    /// <b>找不到时不报错</b>：模型清单可能滞后于当前配置
    /// （比如配置文件里的模型不在能力表里）。那时 pill 保持未选中状态，
    /// 比显示一个不存在的模型好。
    /// </remarks>
    public void SelectModel(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            _composer.SelectedModel = null;
            return;
        }

        _composer.SelectedModel = _composer.Models
            .FirstOrDefault(m => string.Equals(m.Id, modelId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 装上 "&#64;" 可引用的条目。
    /// </summary>
    /// <remarks>
    /// <b>工作区文件与目录都放进去</b>：用户想写 "看看 @src/Agent" 和
    /// "看看 @README.md" 是同一类需求，分成两个入口反而要他先想清楚。
    /// </remarks>
    /// <summary>
    /// 设 "&#64;" 列表的分组标题。
    /// </summary>
    /// <remarks>
    /// <b>必须显式设</b>：Arc 的默认是英文 "Files" 与 "Docs"，
    /// 不设就会在中文界面里露出英文分组名。
    /// </remarks>
    public void SetMentionGroups(IReadOnlyList<string> groups)
    {
        _composer.MentionGroups.Clear();
        foreach (var g in groups) _composer.MentionGroups.Add(g);
    }

    /// <summary>
    /// 追加一条 "&#64;" 引用项；已存在则跳过。
    /// </summary>
    /// <remarks>
    /// <b>去重按 Id</b>：右栏反复进出同一目录会重复产出同一批条目，
    /// 不去重会让下拉框里出现多个 "README.md"——用户分不清选哪个。
    /// </remarks>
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

    /// <summary>用户选了某个模型。</summary>
    public event Action<string>? ModelChanged;

    /// <summary>
    /// 已附加的文件路径。
    /// </summary>
    /// <remarks>
    /// <b>只记路径，不读内容</b>：读内容会带来大小上限、二进制判定、
    /// 编码猜测一整套问题，那不属于"挑文件"这一步。
    /// 真正发送给模型时再决定怎么带上（P8c/P8d）。
    /// </remarks>
    public IReadOnlyList<string> AttachedPaths =>
        [.. _composer.Attachments.Select(a => a.File?.TryGetLocalPath() ?? a.Name)];

    /// <summary>清空附件（发送后调用）。</summary>
    public void ClearAttachments() => _composer.Attachments.Clear();



    /// <summary>当前是否处于待决锁。</summary>
    public bool IsApprovalPending => _approvalPending;

    /// <summary>当前是否有待答复的用户提问卡片（P8d D2）。</summary>
    public bool IsQuestionPending => _questionPending;

    /// <summary>
    /// 进入 / 退出待决锁。
    /// </summary>
    /// <remarks>
    /// <b>锁的是"能不能发新消息"，不是"能不能输入"</b>：用户仍然应该能
    /// 先把下一条写好。把整个输入框禁掉会让人在等授权时无事可做，
    /// 而等待时间取决于他自己多久点确认——那不该连累打字。
    /// </remarks>
    public void SetApprovalPending(bool pending, string? toolName = null)
    {
        _approvalPending = pending;
        _approvalToolName = pending ? toolName : null;
        UpdateLockHint();
        UpdateSendState();
    }

    /// <summary>进入 / 退出用户提问待答锁（P8d D2）。</summary>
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

    /// <summary>
    /// 刷新可发送状态。
    /// </summary>
    /// <remarks>
    /// <b>Arc 的 <see cref="AiComposer.SendState"/> 是只读的</b>，它由"文本是否为空"
    /// 与 <c>IsGenerating</c> 自己算出来。待决锁是我们加的维度，Arc 不知道，
    /// 所以只能用 <c>IsEnabled</c> 叠加——保留 Arc 自己的 Empty/Blocked 判定，
    /// 只在锁生效时额外压制。
    /// <para>
    /// <b>不能只靠 IsEnabled</b>：键盘回车仍可能触发 Sent（Arc 在禁用态下已拦，
    /// 但依赖库行为不如自己再判一次）。Sent 处理里的 <c>_approvalPending</c>
    /// 判断就是第二道保险。
    /// </para>
    /// </remarks>
    private void UpdateSendState()
    {
        // 生成中允许"停止"，所以生成态不禁用；只有待决锁禁用发送
        _composer.IsEnabled = !(_approvalPending || _questionPending) || _composer.IsGenerating;
    }
}
