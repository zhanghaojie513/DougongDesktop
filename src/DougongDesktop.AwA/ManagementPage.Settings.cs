using AwA.Arc;
using AwAUI.UI;
using DougongDesktop.Presentation;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private string? _profile;
    private bool _custom;

    private bool _openingConfig;
    private const string ConfigError = "无法打开 provider-config.json，请检查文件权限和默认打开方式";
    private async void OpenProviderFile()
    {
        if (_openingConfig || Preferences.ProviderConfigPath is not { } path ||
            Root?.Host?.Dispatcher is not { } dispatcher) return;
        var section = _section;
        _openingConfig = true;
        if (Notices.Peek().Any(n => n.Id == "management" && n.Title == ConfigError)) Notices.Dismiss("management");
        Refresh();
        string? error = null;
        try { await Desktop.OpenProviderConfig(path); }
        catch (Exception) { error = ConfigError; }
        dispatcher.Post(() =>
        {
            if (!IsMounted) return;
            _openingConfig = false;
            if (error != null && section == _section) Status(error);
            else Refresh();
        });
    }

    private void WorkDetail(List<Node> content)
    {
        var current = Preferences.WorkDetail;
        void Save(TranscriptViewMode? mode = null, CollapseTiming? timing = null, FoldedReplies? replies = null)
        {
            try
            {
                Preferences.SetWorkDetail(mode ?? current.Mode, timing ?? current.CollapseTiming, replies ?? current.FoldedReplies);
                Status("已保存");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { Status("无法保存工作详情，请检查 ui.json"); }
        }
        Node Mode(string name, TranscriptViewMode value) => SelectedBtn(name, () => Save(mode: value),
            "work-" + ChatPresentation.ToKey(value), current.Mode == value);
        bool next = current.CollapseTiming == CollapseTiming.NextInput;
        bool final = current.FoldedReplies == FoldedReplies.Final;
        content.Add(Block("工作详情",
            Row(Mode("紧凑", TranscriptViewMode.Compact), Mode("标准", TranscriptViewMode.Standard),
                Mode("详细", TranscriptViewMode.Detailed), Mode("完整", TranscriptViewMode.Verbose)),
            Note(current.Mode switch
            {
                TranscriptViewMode.Compact => "收起工作过程，隐藏推理预览。",
                TranscriptViewMode.Standard => "收起工作过程，显示运行中的步骤和推理摘要。",
                TranscriptViewMode.Detailed => "展开运行中的步骤，历史轮次可折叠。",
                _ => "始终显示全部步骤和回复。"
            }),
            Note("轮次折叠时机"),
            Row(SelectedBtn("完成时折叠", () => Save(timing: CollapseTiming.Completion), "work-completion", !next, !current.FoldCompletedTurns),
                SelectedBtn("下一次输入时折叠", () => Save(timing: CollapseTiming.NextInput), "work-next", next, !current.FoldCompletedTurns)),
            Note("折叠时保留的回复"),
            Row(SelectedBtn("全部回复", () => Save(replies: FoldedReplies.All), "work-all", !final, !current.FoldCompletedTurns),
                SelectedBtn("仅最终答复", () => Save(replies: FoldedReplies.Final), "work-final", final, !current.FoldCompletedTurns))));
    }

    private void Appearance(List<Node> content)
    {
        void Save(ProbeAppearance appearance, bool reduced)
        {
            try { Preferences.Save(appearance, reduced); Status("已保存"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { Status("无法写入界面偏好，请检查 ui.json"); }
        }
        Node Theme(string title, ProbeAppearance value) =>
            SelectedBtn(title, () => Save(value, Preferences.Reduced), "theme-" + value, Preferences.Appearance == value);
        content.Add(Block("主题", Row(Theme("跟随系统", ProbeAppearance.System), Theme("浅色", ProbeAppearance.Light),
            Theme("深色", ProbeAppearance.Dark)),
            new Switch { Id = "reduce-motion", Label = "减少动态效果", Checked = Preferences.Reduced,
                CheckedChanged = value => Save(Preferences.Appearance, value) }));
        WorkDetail(content);
    }

    private void Settings(List<Node> content)
    {
        switch (_data)
        {
            case ProviderConfigEvent provider:
                Providers(content, provider.Config);
                break;
            case PermissionPresetListedEvent permissions:
                content.Add(Note("全局默认权限 · " + permissions.State.CurrentName));
                foreach (var option in permissions.State.Options)
                {
                    var current = option.Key == permissions.State.CurrentKey;
                    var card = Block(option.Name, Note(option.Description ?? ""),
                        Row(current ? BadgePill("当前策略", BadgeVariant.Success) :
                            !option.Selectable ? BadgePill("不可选") :
                        Confirm(option.Key, "切换到" + option.Name, () =>
                            Send(new SwitchPermissionPresetCommand { RequestId = Id(), Key = option.Key }),
                            description: $"全局默认权限将从「{permissions.State.CurrentName}」切换到「{option.Name}」。")));
                    card.Key = option.Key;
                    content.Add(card);
                }
                break;
            case AgentPresetsListedEvent presets:
                content.Add(Block("新建预设",
                    Field("preset-name", "名称"),
                    Field("preset-description", "描述（可选）"),
                    Field("preset-prompt", "系统提示（可选）", multiline: true),
                    Row(Btn("保存预设", () =>
                    {
                        if (Get("preset-name") == "") { Status("请填写名称"); return; }
                        Send(new SaveAgentPresetCommand { RequestId = Id(),
                            Preset = new(Id(), Get("preset-name"), Get("preset-description"), Get("preset-prompt")) }, DraftKind.Preset);
                    }, "save-preset", true, Busy))));
                if (presets.Presets.Count == 0) content.Add(Note("暂无智能体预设"));
                foreach (var preset in presets.Presets)
                {
                    bool active = preset.Id == presets.ActivePresetId || preset.IsActive;
                    var actions = new List<Node> { Btn(active ? "取消激活" : "激活", () =>
                        Send(new ActivateAgentPresetCommand { RequestId = Id(), Id = active ? null : preset.Id }), disabled: Busy) };
                    if (!preset.IsBuiltIn) actions.Add(Confirm(preset.Id, "删除", () =>
                        Send(new DeleteAgentPresetCommand { RequestId = Id(), Id = preset.Id }), danger: true, subject: $"{preset.Name} · {preset.Id}"));
                    actions.Insert(0, BadgePill(preset.IsBuiltIn ? "内置" : "自定义"));
                    if (active) actions.Insert(0, BadgePill("当前使用", BadgeVariant.Success));
                    var card = Block(preset.Name, Note(preset.Description), Row([.. actions]));
                    card.Key = preset.Id;
                    content.Add(card);
                }
                break;
            case MemoriesListedEvent memory:
                content.Add(Block("新增偏好记忆", Field("memory-key", "名称"), Field("memory-value", "内容", multiline: true),
                    Row(Btn("保存为个人记忆", () => SaveMemory(false), "save-memory", true, Busy),
                        Btn("保存到当前工作区", () => SaveMemory(true), disabled: Busy))));
                if (memory.Items.Count == 0)
                {
                    content.Add(Note("暂无偏好记忆"));
                }
                else
                {
                    var activeMemories = memory.Items.Where(x => x.IsActive).ToArray();
                    var inactiveMemories = memory.Items.Where(x => !x.IsActive).ToArray();
                    if (activeMemories.Length > 0 && inactiveMemories.Length > 0)
                    {
                        content.Add(SubGroupLabel("当前生效", activeMemories.Length));
                        foreach (var item in activeMemories) content.Add(BuildMemoryCard(item));
                        content.Add(SubGroupLabel("未生效", inactiveMemories.Length));
                        foreach (var item in inactiveMemories) content.Add(BuildMemoryCard(item));
                    }
                    else
                    {
                        if (activeMemories.Length == 0) content.Add(SubGroupLabel("未生效", inactiveMemories.Length));
                        foreach (var item in memory.Items) content.Add(BuildMemoryCard(item));
                    }
                }
                break;
        }
    }

    private Card BuildMemoryCard(MemoryEntryInfo item)
    {
        var isWorkspace = string.Equals(item.Scope, "workspace", StringComparison.OrdinalIgnoreCase);
        var scope = item.Scope switch { "user" => "个人", "workspace" => "工作区", _ => item.Scope };
        var workspacePath = string.IsNullOrWhiteSpace(item.Workspace) ? null : item.Workspace.Trim();
        var isOtherWorkspace = isWorkspace && workspacePath is not null && !item.IsActive &&
            !WorkspaceCatalog.PathComparer.Equals(
                WorkspaceCatalog.NormalizePath(workspacePath),
                WorkspaceCatalog.NormalizePath(Model.Workspace));

        var body = new List<Node>
        {
            ExpandableTextBlock("memory/" + item.ArtifactId, item.Value, "128px")
        };
        if (workspacePath is not null)
            body.Add(FactLine("工作区", workspacePath, mono: true));
        if (!item.IsActive)
        {
            var reason = string.IsNullOrWhiteSpace(item.InactiveReason) ? "当前未生效" : item.InactiveReason.Trim();
            body.Add(Note($"未生效原因：{reason}"));
        }

        var actions = new List<Node>
        {
            BadgePill(scope),
            BadgePill(item.IsActive ? "已生效" : "未生效", item.IsActive ? BadgeVariant.Success : BadgeVariant.Warning)
        };
        if (isOtherWorkspace)
            actions.Add(BadgePill("其他工作区", BadgeVariant.Warning));
        var subject = $"{item.Key} · {scope}";
        var confirmDescription = isOtherWorkspace
            ? $"将对其他工作区（{workspacePath}）的「{subject}」执行此操作。确认后立即生效。"
            : null;
        actions.Add(Confirm(item.ArtifactId, "停用", () =>
            Send(new DeleteMemoryCommand { RequestId = Id(), ArtifactId = item.ArtifactId, Workspace = Model.Workspace }),
            danger: true, subject: subject, description: confirmDescription));

        body.Add(Row([.. actions]));
        var card = Block(item.Key, [.. body]);
        card.Key = item.ArtifactId;
        return card;
    }

    private void SaveMemory(bool local)
    {
        if (Get("memory-key") == "" || Get("memory-value") == "") { Status("请填写名称和内容"); return; }
        Send(new SaveMemoryCommand { RequestId = Id(), Key = Get("memory-key"), Value = Get("memory-value"),
            Scope = local ? "workspace" : "user", Workspace = Model.Workspace }, DraftKind.Memory);
    }

    private void LoadProvider(ProviderConfigSnapshot config)
    {
        var active = config.Profiles?.FirstOrDefault(x => x.ProviderId == config.ActiveProviderId);
        Edit(config, config.ActiveProviderId, active?.DisplayName ?? config.ActiveProviderId ?? "", config.BaseUrl,
            config.Protocol, config.Model, active?.IsCustom == true, active?.CustomModels, active?.RetryPolicy);
    }

    private void Edit(ProviderConfigSnapshot config, string? id, string name, string url, string protocol, string? model, bool custom,
        IReadOnlyList<ProviderModelEntry>? models = null, string? retry = null)
    {
        _fields.Clear();
        _confirmDialog = null;
        _formDirty = false;
        _pendingNavigation = null;
        _discardPrompt = null;
        _profile = id;
        _custom = custom;
        var builtin = config.BuiltInProviders?.FirstOrDefault(p => p.ProviderId == id);
        ResetEditor(models, builtin, retry);
        // Older custom profiles may carry only a default ID, without a catalog.
        if (custom && _models.Count == 0 && !string.IsNullOrWhiteSpace(model))
        {
            var known = Model.Models.FirstOrDefault(m => m.ProviderId == id && m.Id == model);
            _models.Add(known == null ? new(model) : new(model, known.DisplayName, known.ContextWindow,
                known.MaxOutputTokens, true, known.SupportsImageInput, known.SupportsReasoning, known.ReasoningEfforts));
        }
        _fields["provider-name"] = name;
        _fields["provider-url"] = url;
        _fields["provider-model"] = model ?? "";
        _fields["protocol"] = protocol;
        Status("");
    }

    private void Providers(List<Node> content, ProviderConfigSnapshot config)
    {
        var profiles = config.Profiles ?? [];
        var selected = profiles.FirstOrDefault(x => x.ProviderId == _profile);
        var current = config.IsConfigured ? $"当前使用 {config.ActiveProviderId} · {config.Model}" : "尚未配置模型服务";
        var source = selected?.ApiKeySource ?? (_profile == config.ActiveProviderId ? config.ApiKeySource : null);
        var sourceLabel = source switch
        {
            "env" => "环境变量",
            "local" => "本地配置",
            { } label when label.StartsWith("本地配置", StringComparison.Ordinal) => "本地配置",
            { } label when label.StartsWith("环境变量", StringComparison.Ordinal) => "环境变量",
            _ => "未配置"
        };
        content.Add(Note(current));
        if (config.ContextWindowTokens > 0 || config.MaxOutputTokens > 0)
            content.Add(Note($"当前模型 · 上下文 {config.ContextWindowTokens} · 最大输出 {config.MaxOutputTokens} tokens"));
        var choices = new List<Node>();
        foreach (var profile in profiles)
        {
            var choice = SelectedBtn(profile.DisplayName ?? profile.ProviderId, () =>
                GuardUnsaved("切换服务商档案将放弃当前未保存的修改。", () => Edit(config, profile.ProviderId,
                    profile.DisplayName ?? profile.ProviderId, profile.BaseUrl, profile.Protocol, profile.DefaultModel,
                    profile.IsCustom, profile.CustomModels, profile.RetryPolicy)), "provider-profile-" + choices.Count,
                profile.ProviderId == _profile, Busy || EditingModel);
            choice.Key = profile.ProviderId;
            choices.Add(choice);
        }
        choices.Add(Btn("新增自定义", () =>
            GuardUnsaved("新增自定义服务将放弃当前未保存的修改。", () => Edit(config, "custom-" + Id()[..12], "", "", "openai", null, true)),
            "provider-new", disabled: Busy || EditingModel));
        content.Add(Row([.. choices]));
        Node Protocol(string name, string value) => SelectedBtn(name, () => { _fields["protocol"] = value; _formDirty = true; Refresh(); },
            "protocol-" + value, Get("protocol") == value, Busy);
        var fields = new List<Node> { Note("密钥来源 · " + sourceLabel) };
        if (_custom) fields.Add(Field("provider-name", "显示名称"));
        fields.Add(Row(Protocol("OpenAI", "openai"), Protocol("Anthropic", "anthropic"), Protocol("Responses", "responses")));
        fields.Add(Field("provider-url", "服务地址"));
        fields.Add(Field("provider-model", "默认模型"));
        fields.Add(Field("provider-key", selected?.HasApiKey == true || (_profile == config.ActiveProviderId && config.HasApiKey)
            ? "API Key（已配置，留空保留）" : "API Key", secret: true));
        RetryChoices(fields);
        var actions = new List<Node> { Btn("保存并应用", () => SaveProvider(false), "provider-save", true, Busy || EditingModel),
            Btn("获取模型", () => Send(new FetchProviderModelsCommand { RequestId = Id(), ProviderId = _profile,
                Protocol = Get("protocol"), BaseUrl = Get("provider-url"), ApiKey = Optional("provider-key") }), "provider-fetch", disabled: Busy || EditingModel) };
        if (selected is not null)
        {
            actions.Add(Confirm("clear", "清除密钥", () => SaveProvider(true), EditingModel, danger: true, subject: selected.ProviderId));
            actions.Add(Confirm("delete", "删除档案", () => Send(new DeleteProviderProfileCommand
                { RequestId = Id(), ProviderId = selected.ProviderId }), EditingModel, danger: true, subject: selected.ProviderId));
        }
        fields.Add(Row([..actions]));
        var heading = selected?.DisplayName ?? selected?.ProviderId ?? (_custom ? "自定义服务" : Get("provider-name"));
        content.Add(Block(string.IsNullOrWhiteSpace(heading) ? "模型服务" : heading, [..fields]));
        ModelList(content);
        if (config.BuiltInProviders is { Count: > 0 } builtIns)
            content.Add(Block("其他内置服务", Row([..builtIns.Where(x => profiles.All(p => p.ProviderId != x.ProviderId))
                .Select(x => Btn(x.DisplayName ?? x.ProviderId, () =>
                    GuardUnsaved("切换内置服务将放弃当前未保存的修改。", () => Edit(config, x.ProviderId, x.DisplayName ?? x.ProviderId,
                        x.BaseUrl, x.Protocol, x.DefaultModel, false)), disabled: Busy || EditingModel))])));
    }

    private void SaveProvider(bool clear)
    {
        if (!Uri.TryCreate(Get("provider-url"), UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http") ||
            Get("provider-model") == "" || (_custom && Get("provider-name") == ""))
        { Status("请填写有效的 HTTP 或 HTTPS 地址、模型和服务名称"); return; }
        if (EditingModel) return;
        if (_catalogEdited && !_resetModels && !_models.Any(m => SameModel(m.Id, Get("provider-model"))))
        { Status("请从模型列表中选择默认模型，或先添加该模型"); return; }
        Send(new UpdateProviderConfigCommand { RequestId = Id(), ProviderId = _profile, DisplayName = Optional("provider-name"),
            IsCustom = _custom, BaseUrl = Get("provider-url"), Protocol = Get("protocol"), Model = Get("provider-model"),
            RetryPolicy = _retryPolicy, ResetCustomModels = _resetModels,
            CustomModels = _catalogEdited && !_resetModels ? _models.ToArray() : null,
            ApiKey = clear ? null : Optional("provider-key"), ClearApiKey = clear });
    }
}
