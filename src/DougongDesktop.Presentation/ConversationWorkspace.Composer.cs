using DougongDesktop.Ui.Core;

namespace DougongDesktop.Presentation;

public sealed partial class ConversationWorkspace
{
    // Settings and the composer share global configuration. Only the newest read/write wins.
    private readonly Dictionary<Type, string> _latest = [];
    private void TrackConfig(ClientCommand command)
    {
        Type? reply = command switch
        {
            ListAgentPresetsCommand or ActivateAgentPresetCommand or SaveAgentPresetCommand or DeleteAgentPresetCommand => typeof(AgentPresetsListedEvent),
            ListModelsCommand => typeof(ModelsListedEvent),
            GetProviderConfigCommand or UpdateProviderConfigCommand or DeleteProviderProfileCommand => typeof(ProviderConfigEvent),
            ListPermissionPresetsCommand or SwitchPermissionPresetCommand => typeof(PermissionPresetListedEvent),
            GetBuiltInPluginsConfigCommand or UpdateBuiltInPluginsConfigCommand => typeof(BuiltInPluginsConfigEvent),
            _ => null
        };
        if (reply != null) _latest[reply] = command.RequestId;
    }
    private bool Latest(ServerEvent reply) => reply.RequestId == null || _latest.GetValueOrDefault(reply.GetType()) == reply.RequestId;

    private ProviderConfigSnapshot? _provider;
    private IReadOnlyList<ModelInfo> _catalog = [];
    private string? _skillsRequest;
    public IReadOnlyList<ModelInfo> Models { get; private set; } = [];
    public ModelInfo? ActiveModel => Models.FirstOrDefault(m => m.Id == _provider?.Model &&
        string.Equals(m.ProviderId, _provider.ActiveProviderId, StringComparison.OrdinalIgnoreCase));
    public string? ModelName => _provider?.Model ?? Current?.Model;
    public string? Effort { get; private set; }
    public PermissionPresetState? Permissions { get; private set; }
    public bool ReadAloudEnabled { get; private set; }
    public bool TranslationEnabled { get; private set; }
    public IReadOnlyList<SkillInfo> SkillCatalog { get; private set; } = [];
    public IReadOnlyList<SkillSlashCommand> Skills { get; private set; } = [];
    public bool Configuring => _pending.Values.Any(c => c is UpdateProviderConfigCommand or
        ActivateAgentPresetCommand or SwitchPermissionPresetCommand or UpdateBuiltInPluginsConfigCommand);
    public string? ComposerError { get; private set; }

    public void RefreshComposer()
    {
        if (!Connected) return;
        Send(new ListAgentPresetsCommand { RequestId = Id() });
        Send(new ListModelsCommand { RequestId = Id() });
        Send(new GetProviderConfigCommand { RequestId = Id() });
        Send(new GetBuiltInPluginsConfigCommand { RequestId = Id() });
        Send(new ListPermissionPresetsCommand { RequestId = Id() });
        RefreshSkills();
    }

    public void RefreshSkills()
    {
        Forget(_skillsRequest);
        Skills = [];
        SkillCatalog = [];
        if (!Connected) return;
        _skillsRequest = Id();
        Send(new ListSkillsCommand { RequestId = _skillsRequest, Workspace = Workspace });
        Notify();
    }

    public void SwitchModel(ModelInfo model)
    {
        if ((CanCompose || CanStartFromHome) && Models.Contains(model) && model != ActiveModel)
            Configure(new UpdateProviderConfigCommand { RequestId = Id(), Model = model.Id, ProviderId = model.ProviderId });
    }

    public void SwitchEffort(string key)
    {
        if (CanCompose && (key == "" || ComposerCatalog.Efforts(ActiveModel).Contains(key)))
            Configure(new UpdateBuiltInPluginsConfigCommand { RequestId = Id(), ReasoningEffort = key });
    }

    public void SwitchPermission(string key)
    {
        if (Connected && !Opening && Permissions is { } state && state.CurrentKey != key &&
            state.Options.Any(option => option.Key == key && option.Selectable))
            Configure(new SwitchPermissionPresetCommand { RequestId = Id(), Key = key });
    }

    private void Configure(ClientCommand command)
    {
        if (Configuring) return;
        ComposerError = null;
        Send(command);
        Notify();
    }

    private void RebuildModels() => Models = ComposerCatalog.Configured(_provider, _catalog);

    private (string Input, string? UserSkill) ExpandSkill(string text)
    {
        var parts = text.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !parts[0].StartsWith('/')) return (text, null);
        if (parts[0].Equals("/plan", StringComparison.OrdinalIgnoreCase))
            return (parts.Length == 1
                ? "请先调用 enter_plan_mode 进入计划模式，只读调研当前任务并提交完整方案供我审阅。"
                : $"请先调用 enter_plan_mode 进入计划模式，只读调研以下任务并通过 exit_plan_mode 提交完整实施计划：{parts[1]}", null);
        var skill = Skills.FirstOrDefault(s => s.Name.Equals(parts[0][1..], StringComparison.OrdinalIgnoreCase));
        if (skill == null) return (text, null);
        var arguments = parts.ElementAtOrDefault(1);
        return skill.ModelInvocable
            ? (SkillProjection.FormatInvocationPrompt(skill.Name, arguments), null)
            : ($"/{skill.Name} {arguments}".TrimEnd(), skill.Name);
    }

    public bool GoalPending(string id) => _pending.Values.OfType<UpdateGoalCommand>().Any(c => c.SessionId == id);

    public void ChangeGoal(GoalCommandAction action, string? objective = null)
    {
        if (!Connected || Opening || Current is not { } session || GoalPending(session.Id)) return;
        if (action is GoalCommandAction.Create or GoalCommandAction.Edit && string.IsNullOrWhiteSpace(objective)) return;
        session.GoalError = null;
        Send(new UpdateGoalCommand { RequestId = Id(), SessionId = session.Id, Action = action, Objective = objective?.Trim() });
        Notify();
    }

    public void Feedback(ConversationSession session, string item, FeedbackRating rating, string? reason = null)
    {
        if (!Connected || Opening || Current != session || session.Feedback.GetValueOrDefault(item)?.Sending == true) return;
        var request = new SubmitFeedbackCommand { RequestId = Id(), SessionId = session.Id, ItemId = item,
            Rating = rating, Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim() };
        session.Feedback[item] = new(rating, true);
        Send(request);
        Notify();
    }

    public void Translate(ConversationSession session, ReasoningItem item)
    {
        if (!Connected || Opening || !TranslationEnabled || Current != session || item.IsStreaming ||
            string.IsNullOrWhiteSpace(item.Text) || session.Translations.GetValueOrDefault(item.Id)?.Loading == true) return;
        session.Translations[item.Id] = new(item.Text, true);
        Send(new TranslateTextCommand { RequestId = Id(), SessionId = session.Id, ItemId = item.Id, Text = item.Text });
        Notify();
    }
}

public sealed record MessageFeedback(FeedbackRating Rating, bool Sending, string? Error = null);
public sealed record ReasoningTranslation(string Source, bool Loading, string? Text = null, string? Error = null);
