namespace DougongDesktop.Presentation;

/// <summary>Projects the desktop IPC stream into session-scoped conversation and tool state.</summary>
public sealed partial class ConversationWorkspace(string initialDirectory)
{
    private readonly Dictionary<string, ConversationSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ClientCommand> _pending = new(StringComparer.Ordinal);
    private string? _opening;
    private string? _searchRequest;
    public string Query { get; private set; } = "";
    public SessionsSearchedEvent? SearchResults { get; private set; }
    public bool Searching => _searchRequest != null;
    public bool CanStartSession => Connected && !Opening && !Saving && !CanSave;
    public bool CanRename => CanRenameSession(Current?.Id);
    public bool HasSession(string? id) => !string.IsNullOrWhiteSpace(id) &&
        (Current?.Id == id || Sessions.Any(s => s.Id == id));
    public bool CanRenameSession(string? id) => Connected && !Opening && HasSession(id) &&
        !_pending.Values.OfType<RenameSessionCommand>().Any(c => c.SessionId == id);
    private string? _directoryRequest;
    private string? _fileRequest;
    private string? _saveRequest;

    public event Action? Changed;
    public event Action<ClientCommand>? Requested;
    public IReadOnlyList<SessionSummary> Sessions { get; private set; } = [];
    public ConversationSession? Current { get; private set; }
    public string Workspace { get; private set; } = initialDirectory;
    public string Status { get; private set; } = "正在连接引擎…";
    public bool Connected { get; private set; }
    public bool Opening => _opening is not null || _deleting != null;
    public bool CanCompose => Connected && !Opening && !Configuring && Current is { Running: false, Decision: null, Compaction: not { Pending: true } };
    public DirectoryListedEvent? Directory { get; private set; }
    public FileReadEvent? File { get; private set; }
    public string FileDraft
    {
        get;
        set
        {
            var dirty = CanSave;
            field = value;
            if (CanSave != dirty) Notify();
        }
    } = "";
    public string? FileStatus { get; private set; }
    public bool CanSave => _saveRequest is null && File is { TextContent: not null, Truncated: null, Error: null } &&
        !string.Equals(File.TextContent, FileDraft, StringComparison.Ordinal);
    public bool Saving => _saveRequest is not null;

    public void ConfigureConnection(bool connected, string status)
    {
        Connected = connected;
        Status = status;
        if (!connected)
        {
            foreach (var request in _pending.Values.ToArray())
                Reject(request, status);
            _pending.Clear();
            // IpcServer denies approvals and cancels questions on disconnect.
            foreach (var session in _sessions.Values) session.RetainTurn(null);
            Voice = null;
            VoiceEnabled = false;
            CancellingVoice = false;
            _voiceSequence = 0;
        }
        else
        {
            ComposerError = null;
            RefreshComposer();
            RefreshSessions();
            if (Current is { } current) Open(current.Id);
            else Browse("");
        }
        Notify();
    }

    public event Action? GoalEditorRequested;
    public void RequestGoalEditor() => GoalEditorRequested?.Invoke();

    public void ClearTranscript()
    {
        if (!CanCompose || Current == null) return;
        Current.ClearTranscript();
        Notify();
    }

    public void RefreshSessions() => Send(new ListSessionsCommand { RequestId = Id() });

    public void ChooseWorkspace(string path)
    {
        if (Saving || CanSave || Opening || !Path.IsPathFullyQualified(path)) return;
        Current = null;
        Workspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        ResetFiles();
        RefreshSkills();
        Browse("");
        Notify();
    }

    public void Open(string sessionId)
    {
        if (!Connected || Saving || CanSave || _deleting != null) return;
        _pluginDraft = null;
        if (_opening is { } opening) _pending.Remove(opening);
        _opening = Id();
        Status = "正在打开会话…";
        Send(new OpenSessionCommand { RequestId = _opening, SessionId = sessionId });
        Notify();
    }

    public void Create() => Create(null);

    private void Create(string? pluginPrompt, bool fromHome = false)
    {
        if (!CanStartSession) return;
        _opening = Id();
        _homeRequest = fromHome ? _opening : null;
        _pluginDraft = pluginPrompt == null ? null : new(_opening, Current, Workspace, pluginPrompt);
        Status = "正在创建会话…";
        Send(new CreateSessionCommand { RequestId = _opening, Workspace = Workspace });
        Notify();
    }

    public void SetQuery(string value)
    {
        Forget(_searchRequest);
        _searchRequest = null;
        SearchResults = null;
        Query = value;
        Notify();
    }

    public void SearchHistory()
    {
        if (!Connected || Searching || string.IsNullOrWhiteSpace(Query)) return;
        _searchRequest = Id();
        Send(new SearchSessionsCommand { RequestId = _searchRequest, Query = Query.Trim() });
        Notify();
    }

    public void Branch()
    {
        if (Current != null) Branch(Current.Id);
    }

    public void Branch(string sessionId)
    {
        if (!CanStartSession || !HasSession(sessionId)) return;
        _opening = Id();
        Status = "正在分叉会话…";
        Send(new BranchSessionCommand { RequestId = _opening, SessionId = sessionId });
        Notify();
    }

    public void Rename(string title)
    {
        if (Current != null) Rename(Current.Id, title);
    }

    public void Rename(string sessionId, string title)
    {
        if (!CanRenameSession(sessionId) || string.IsNullOrWhiteSpace(title)) return;
        Send(new RenameSessionCommand { RequestId = Id(), SessionId = sessionId, Title = title.Trim() });
        Notify();
    }

    public void Deselect()
    {
        if (Opening || Saving || CanSave) return;
        Current = null;
        Notify();
    }

    public bool Submit(string input, IReadOnlyList<string>? attachments) =>
        SubmitCore(input, attachments, fromDraft: false);

    private bool SubmitCore(string input, IReadOnlyList<string>? attachments, bool fromDraft)
    {
        if (!CanCompose || Current is not { } session ||
            (string.IsNullOrWhiteSpace(input) && attachments is not { Count: > 0 })) return false;

        var text = input.Trim();
        const string compact = "/compact";
        if (text.StartsWith(compact, StringComparison.OrdinalIgnoreCase) &&
            (text.Length == compact.Length || char.IsWhiteSpace(text[compact.Length])))
        {
            if (attachments is { Count: > 0 })
            {
                session.Draft = text;
                session.Compaction = new(text[compact.Length..].Trim(), null, "压缩仅处理已有对话，附件未发送。", true);
                Notify();
                return false;
            }
            session.Draft = "";
            return Compact(text[compact.Length..]);
        }

        session.Running = true;
        session.Diagnostic = null;
        session.SubmittedAttachments = fromDraft ? attachments : null;
        if (fromDraft) session.DraftAttachments = [];
        session.AttachmentNotice = null;
        session.SubmittedDraft = input;
        session.Draft = "";
        var (prompt, userSkill) = ExpandSkill(input);
        Send(new StartTurnCommand
        {
            RequestId = Id(), SessionId = session.Id, Input = prompt, UserSkill = userSkill, Attachments = attachments
        });
        Notify();
        return true;
    }

    public void Stop()
    {
        if (!CanStop || Current is not { } session) return;
        session.Stopping = true;
        Send(new CancelTurnCommand { RequestId = Id(), SessionId = session.Id });
        Notify();
    }

    public void Browse(string path)
    {
        if (!Connected || Saving || CanSave || _deleting != null) return;
        CancelFileResponse();
        _directoryRequest = Id();
        Send(new ListDirectoryCommand { RequestId = _directoryRequest, Workspace = Workspace, Path = path });
        Notify();
    }

    public void Parent() => Browse(RelativeParent(Directory?.Path ?? ""));
    public void RefreshDirectory() => Browse(Directory?.Path ?? "");

    public void SelectFile(DirectoryEntry entry)
    {
        if (!Connected || Saving || CanSave || _deleting != null) return;
        var directory = Directory?.Path ?? "";
        var path = directory.Length == 0 ? entry.Name : directory.TrimEnd('/', '\\') + "/" + entry.Name;
        if (entry.IsDirectory)
        {
            Browse(path);
            return;
        }
        ReadWorkspaceFile(path);
    }

    public sealed record FileLocation(string Path, int Line, int Column);
    public FileLocation? Location { get; private set; }

    public void LocateFile(string input)
    {
        if (Opening || Saving || _deleting != null) return;
        var raw = input.Trim();
        // Prefix the current path so even a one-character filename is distinct from a drive letter.
        if (File != null && raw.Length > 0 && raw.All(c => char.IsAsciiDigit(c) || c == ':'))
            raw = "./" + File.Path + ":" + raw;
        var (path, line, column) = Ui.Core.DocumentPreviewClassifier.ParseFileTarget(raw);
        if (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        if (line == null || path.Length == 0 || Path.IsPathRooted(path) || path.Contains(':') ||
            path.IndexOfAny(['\0', '\r', '\n']) >= 0 || path.Split('/', '\\').Contains(".."))
            FileStatus = "请输入工作区相对路径和行列，例如 src/main.cs:12:3 或 README.md#L5";
        else if (File?.Path == path && File.TextContent != null)
        {
            Location = new(path, line.Value, column ?? 1);
            FileStatus = File.Truncated;
        }
        else if (CanSave) FileStatus = "请先保存或放弃修改，再定位其他文件";
        else if (!Connected) FileStatus = "请先连接引擎";
        else
        {
            ReadWorkspaceFile(path, new(path, line.Value, column ?? 1));
            return;
        }
        Notify();
    }

    private void ReadWorkspaceFile(string path, FileLocation? location = null)
    {
        Forget(_directoryRequest);
        _directoryRequest = null;
        CancelFileResponse();
        Location = location;
        _fileRequest = Id();
        FileStatus = $"正在读取 {path}…";
        Send(new ReadFileCommand { RequestId = _fileRequest, Workspace = Workspace, Path = path });
        Notify();
    }

    public void CloseFile()
    {
        if (Saving || CanSave) return;
        CancelFileResponse();
        Notify();
    }

    public void DiscardFile(FileReadEvent original, string draft)
    {
        if (Saving || !ReferenceEquals(File, original) || draft != FileDraft) return;
        CancelFileResponse();
        Notify();
    }

    public event Action<string>? DockRequested;
    public event Action? ComposerFocusRequested;

    public bool CanPreviewChange(WorkspaceFileDiff file) =>
        Connected && !Opening && !Saving && !CanSave && file.Kind != WorkspaceFileChangeKind.Deleted &&
        Current?.Changes?.Files?.Contains(file) == true && !string.IsNullOrWhiteSpace(file.Path) &&
        !Path.IsPathRooted(file.Path) && !file.Path.Split('/', '\\').Contains("..");

    public void PreviewChange(WorkspaceFileDiff file)
    {
        if (!CanPreviewChange(file)) return;
        DockRequested?.Invoke("files");
        ReadWorkspaceFile(file.Path);
    }

    public void MentionFile(string? path)
    {
        if (!CanWriteDraft || Current is not { } session || string.IsNullOrWhiteSpace(path) ||
            path.Contains('\n') || path.Contains('\r')) return;
        AppendReference(session, $"@{path} ");
    }

    public void QuoteMessage(string? text)
    {
        if (!CanWriteDraft || Current is not { } session || string.IsNullOrWhiteSpace(text)) return;
        var snippet = text.Trim().ReplaceLineEndings("\n");
        if (snippet.Length > 240) snippet = snippet[..(char.IsHighSurrogate(snippet[239]) ? 239 : 240)] + "…";
        AppendReference(session, "> " + snippet.Replace("\n", "\n> ") + "\n\n", true);
    }

    private void AppendReference(ConversationSession session, string reference, bool newLine = false)
    {
        var separator = newLine && session.Draft.Length > 0 ? "\n\n" :
            session.Draft.Length > 0 && !char.IsWhiteSpace(session.Draft[^1]) ? " " : "";
        session.Draft += separator + reference;
        Notify();
        ComposerFocusRequested?.Invoke();
    }

    public void SaveFile()
    {
        if (!Connected || !CanSave || File is not { } file) return;
        _saveRequest = Id();
        FileStatus = "正在保存…";
        Send(new WriteFileCommand { RequestId = _saveRequest, Workspace = Workspace, Path = file.Path, Content = FileDraft });
        Notify();
    }

    public void DismissDeliverables(WorkspaceChangedEvent changes)
    {
        if (Current is not { } session || !ReferenceEquals(session.Changes, changes)) return;
        session.DeliverablesDismissed = true;
        Notify();
    }

    public void CompareDeliverable(WorkspaceFileDiff file)
    {
        if (Current?.Changes?.Files?.Contains(file) != true) return;
        OpenDiff(file);
        DockRequested?.Invoke("changes");
    }

    public void OpenDiff(WorkspaceFileDiff file)
    {
        if (Current is not { } session) return;
        session.Diff = file;
        Notify();
    }

    public void CloseDiff()
    {
        if (Current is not { } session) return;
        session.Diff = null;
        Notify();
    }

    public void SendContext(TaskContextCommand command) => Send(command);

    public event Action<ServerEvent>? ManagementReply;

    public void RequestManagement(ClientCommand command)
    {
        if (Connected) { TrackConfig(command); Requested?.Invoke(command); }
        else TransportFailed(command, "请先连接引擎");
    }

    public void Apply(ServerEvent message)
    {
        ManagementReply?.Invoke(message);
        _pending.TryGetValue(message.RequestId ?? "", out var command);
        if (command != null && !(command is PrepareVoiceModelCommand && message is VoiceStatusEvent { Preparing: true, Error: null }))
            _pending.Remove(command.RequestId);
        var plugin = _pluginDraft?.Request == command?.RequestId ? _pluginDraft : null;
        if (plugin != null) _pluginDraft = null;
        if (message is AgentPresetsListedEvent or ModelsListedEvent or ProviderConfigEvent or PermissionPresetListedEvent or BuiltInPluginsConfigEvent
            && !Latest(message))
        {
            if (command != null) Notify();
            return;
        }
        switch (message)
        {
            case CommandFailedEvent failed when command is not null:
                Reject(command, failed.Message);
                break;
            case JobsListedEvent or JobOutputEvent or SubagentsListedEvent or SubagentUpdatedEvent:
                ApplyTasks(message, command);
                break;
            case TaskHandoffsEvent resume when command is TaskHandoffCommand { Operation: "resume" }:
                _opening = null;
                Status = resume.Error ?? "接续未完成，请重新检查。";
                break;
            case ModelsListedEvent catalog:
                _catalog = catalog.Models;
                RebuildModels();
                break;
            case ProviderConfigEvent provider:
                if (provider.Error == null) { _provider = provider.Config; RebuildModels(); }
                ComposerError = provider.Error;
                break;
            case PermissionPresetListedEvent permission when permission.SessionId == null:
                Permissions = permission.State;
                ComposerError = permission.Error ?? (command is SwitchPermissionPresetCommand sw && sw.Key != Permissions.CurrentKey
                    ? $"权限切换未生效，当前为{Permissions.CurrentName}" : null);
                break;
            case VoiceStatusEvent voice when command is GetVoiceStatusCommand or UpdateVoiceConfigCommand
                or PrepareVoiceModelCommand or CancelVoicePrepareCommand:
                ApplyVoice(voice, command);
                break;
            case VoiceTranscribedEvent text when command is TranscribeVoiceCommand transcribe:
                ApplyTranscript(text, transcribe);
                break;
            case AgentPresetsListedEvent presets:
                if (presets.Error == null)
                {
                    AgentPresets = presets.Presets;
                    ActivePresetId = presets.ActivePresetId ?? presets.Presets.FirstOrDefault(p => p.IsActive)?.Id;
                }
                ComposerError = presets.Error;
                if (plugin != null && command is ActivateAgentPresetCommand && presets.Error == null)
                    ContinuePlugin(plugin);
                break;
            case BuiltInPluginsConfigEvent plugins:
                if (plugins.Error == null && plugins.Config.AgentTeamEnabled is { } team) TeamEnabled = team;
                if (plugins.Error == null) EnableVoice(plugins.Config.ExperimentalFlags?.GetValueOrDefault("voice-input") == true);
                Effort = plugins.Config.ReasoningEffort;
                if (plugins.Error == null) ReadAloudEnabled = plugins.Config.ExperimentalFlags?.GetValueOrDefault("read-aloud") == true;
                TranslationEnabled = plugins.Config.ExperimentalFlags?.GetValueOrDefault("cot-translation") == true;
                ComposerError = plugins.Error;
                break;
            case SkillsListedEvent skills when command is ListSkillsCommand request &&
                request.Workspace == Workspace && skills.RequestId == _skillsRequest:
                SkillCatalog = skills.Skills;
                Skills = DougongDesktop.Ui.Core.SkillProjection.ToSlashCommands(SkillCatalog)
                    .Where(skill => !BuiltIns.ContainsKey(skill.Name)).ToArray();
                _skillsRequest = null;
                if (skills.Error != null) ComposerError = skills.Error;
                break;
            case TextTranslatedEvent translation when command is TranslateTextCommand translate:
                var translations = Get(translate.SessionId).Translations;
                if (!translations.TryGetValue(translate.ItemId, out var pendingTranslation) || pendingTranslation.Source != translate.Text) return;
                if (translation.SessionId != translate.SessionId || translation.ItemId != translate.ItemId)
                    translations.Remove(translate.ItemId);
                else
                    translations[translate.ItemId] = new(translate.Text, false, translation.TranslatedText,
                        translation.Error ?? (string.IsNullOrWhiteSpace(translation.TranslatedText) ? "没有可用译文" : null));
                break;
            case EngineStatusEvent engine:
                Status = engine.Detail ?? engine.ModelName ?? (engine.State == EngineState.Ready ? "引擎已连接" : Status);
                break;
            case SessionsSearchedEvent result when result.RequestId == _searchRequest && command is SearchSessionsCommand:
                _searchRequest = null;
                if (result.Query == Query.Trim()) SearchResults = result;
                break;
            case SessionsImportedEvent imported when command is ImportSessionsCommand:
                EndOperation($"已导入 {imported.ImportedCount} 个会话" + (imported.Error == null ? "。" : " · " + imported.Error));
                if (imported.ImportedCount > 0) RefreshSessions();
                break;
            case SessionLogExportedEvent exported when command is ExportSessionLogCommand export:
                _ = SaveExportAsync(export, exported);
                break;
            case SessionListedEvent sessions:
                Sessions = sessions.Sessions;
                if (command is DeleteSessionCommand deleted) FinishDelete(deleted, sessions);
                if (Current is { } active && Sessions.FirstOrDefault(s => s.Id == active.Id) is { } summary)
                    active.Title = summary.Title;
                break;
            case SessionOpenedEvent opened:
                if (_deleting != null || (_opening != null ? opened.RequestId != _opening : Current?.Id != opened.Snapshot.Id)) return;
                var previous = Current;
                _opening = null;
                var session = Get(opened.Snapshot.Id);
                session.Load(opened.Snapshot);
                session.RestoreUsage(opened);
                Current = session;
                Workspace = session.Workspace;
                Status = "引擎已连接";
                if (!ReferenceEquals(previous, session))
                {
                    ResetFiles();
                    RefreshSkills();
                    Browse("");
                }
                if (command is CreateSessionCommand or TaskHandoffCommand) RefreshSessions();
                if (command is CreateSessionCommand created && created.RequestId == _homeRequest)
                {
                    _homeRequest = null;
                    if (created.Workspace == Workspace && session.Items.Count == 0 &&
                        _homeDrafts.Remove(Workspace, out var draft))
                    {
                        session.Draft = draft.Draft;
                        session.DraftAttachments = draft.DraftAttachments;
                        SubmitDraft(session, session.Draft);
                    }
                }
                if (plugin != null && command is CreateSessionCommand && plugin.Workspace == Workspace &&
                    session.Items.Count == 0 && CanCompose)
                    AppendReference(session, plugin.Prompt, newLine: true);
                if (command is TaskHandoffCommand { Operation: "resume" } && opened.HandoffInput is { Length: > 0 } input)
                {
                    session.Context.ExpectResume(command.RequestId);
                    if (!Submit(input, null)) session.Draft = input;
                }
                break;
            case TurnStartedEvent started:
                foreach (var request in _pending.Values.OfType<StartTurnCommand>().Where(x => x.SessionId == started.SessionId).ToArray())
                    Forget(request.RequestId);
                Get(started.SessionId).Start(started.TurnId, DecisionClock.GetUtcNow());
                break;
            case ItemAddedEvent added:
                var addedSession = Get(added.SessionId);
                addedSession.Put(added.TurnId, added.Item);
                addedSession.Trajectory.OnItemAdded(added.TurnId, added.Item);
                break;
            case ItemUpdatedEvent updated:
                var updatedSession = Get(updated.SessionId);
                updatedSession.Update(updated.Item);
                updatedSession.Trajectory.OnItemUpdated(updated.Item);
                break;
            case TurnCompletedEvent completed:
                FinishTurn(completed);
                RefreshSessions();
                break;
            case ApprovalRequestedEvent { Request: var a }:
                Get(a.SessionId).AddDecision(new(a.RequestId, a.TurnId, a.InvocationId, a.ExpiresAt, a, null));
                break;
            case UserQuestionRequestedEvent { Request: var q }:
                Get(q.SessionId).AddDecision(new(q.RequestId, q.TurnId, q.InvocationId, q.ExpiresAt, null, q));
                break;
            case TaskContextEvent context:
                Get(context.SessionId).Context.Apply(context);
                break;
            case WorkspaceChangedEvent changes when (changes.SessionId ?? Current?.Id) is { } owner:
                var changedSession = Get(owner);
                changedSession.Changes = changes;
                changedSession.DeliverablesDismissed = false;
                changedSession.Diff = null;
                break;
            case SessionCompactedEvent result when command is CompactSessionCommand compact:
                CompleteCompaction(compact, result);
                break;
            case UsageReportedEvent usage:
                Get(usage.SessionId).ReportUsage(usage);
                break;
            case GoalUpdatedEvent goal when goal.RequestId == null || command is UpdateGoalCommand update && update.SessionId == goal.SessionId:
                var ownerSession = Get(goal.SessionId);
                if (goal.Error == null) ownerSession.Goal = goal.Goal;
                ownerSession.GoalError = goal.Error;
                break;
            case DirectoryListedEvent listed when _directoryRequest is not null && listed.RequestId == _directoryRequest:
                _directoryRequest = null;
                Directory = listed;
                break;
            case FileReadEvent file when _fileRequest is not null && file.RequestId == _fileRequest:
                _fileRequest = null;
                if (Location?.Path != file.Path || file.TextContent == null) Location = null;
                File = file;
                FileDraft = file.TextContent ?? "";
                FileStatus = file.Error ?? file.Truncated;
                break;
            case FileSavedEvent saved when _saveRequest is not null && saved.RequestId == _saveRequest:
                _saveRequest = null;
                FileStatus = saved.Error ?? "文件已保存";
                if (saved.Error is null && File is { } original && command is WriteFileCommand written)
                    File = original with { TextContent = written.Content, SizeBytes = saved.SizeBytes };
                break;
            default:
                return;
        }
        Notify();
    }

    public void Delivered(ClientCommand command)
    {
        switch (command)
        {
            case CompactSessionCommand compact when Get(compact.SessionId).Compaction is { Pending: true } state &&
                state.RequestId == command.RequestId:
                Get(compact.SessionId).Compaction = state with { Status = "已发送，正在等待压缩结果…" };
                Notify();
                break;
            case SubmitFeedbackCommand feedback when _pending.Remove(command.RequestId):
                Get(feedback.SessionId!).Feedback[feedback.ItemId] = new(feedback.Rating, false);
                Notify();
                break;
            case CancelTurnCommand:
                Forget(command.RequestId);
                break;
            case RespondApprovalCommand or RespondUserQuestionCommand when _pending.Remove(command.RequestId):
                foreach (var session in _sessions.Values) session.RemoveDecision(ResponseId(command)!);
                Notify();
                break;
        }
    }

    public void TransportFailed(ClientCommand command, string error)
    {
        if (!_pending.Remove(command.RequestId))
        {
            ManagementReply?.Invoke(new CommandFailedEvent { Reason = CommandFailureReason.Failed, Sequence = 0, RequestId = command.RequestId, Message = error });
            return;
        }
        if (command is TaskHandoffCommand)
            ManagementReply?.Invoke(new CommandFailedEvent { Reason = CommandFailureReason.Failed, Sequence = 0, RequestId = command.RequestId, Message = error });
        Reject(command, error);
        Notify();
    }

    private void Reject(ClientCommand command, string error)
    {
        if (_pluginDraft?.Request == command.RequestId) _pluginDraft = null;
        if (ResponseId(command) is { } responseId)
        {
            foreach (var session in _sessions.Values)
                if (session.Decision is { } decision && decision.Id == responseId)
                    decision.Error = "答复发送失败，请重试 · " + error;
            return;
        }
        if (TaskSession(command) != null) { TaskFailed(command, error); return; }
        switch (command)
        {
            case GetVoiceStatusCommand or UpdateVoiceConfigCommand or PrepareVoiceModelCommand or CancelVoicePrepareCommand:
                VoiceNotice = error;
                if (command is CancelVoicePrepareCommand or PrepareVoiceModelCommand) CancellingVoice = false;
                if (command is PrepareVoiceModelCommand && Voice != null) Voice = Voice with { Preparing = false };
                return;
            case TranscribeVoiceCommand transcribe:
                Get(transcribe.SessionId).VoiceNotice = "语音转写失败 · " + error;
                return;
            case DeleteSessionCommand or ImportSessionsCommand or ExportSessionLogCommand:
                EndOperation("操作失败 · " + error);
                return;
            case CompactSessionCommand compact:
                Get(compact.SessionId).Compaction = new(compact.Instruction, null, "压缩失败 · " + error, true);
                return;
            case TranslateTextCommand translate:
                var translations = Get(translate.SessionId).Translations;
                if (translations.GetValueOrDefault(translate.ItemId)?.Source == translate.Text)
                    translations[translate.ItemId] = new(translate.Text, false, Error: error);
                return;
            case SubmitFeedbackCommand feedback:
                Get(feedback.SessionId!).Feedback[feedback.ItemId] = new(feedback.Rating, false, error);
                return;
            case UpdateGoalCommand goal:
                Get(goal.SessionId).GoalError = error;
                return;
            case ActivateAgentPresetCommand or SwitchPermissionPresetCommand or UpdateProviderConfigCommand or UpdateBuiltInPluginsConfigCommand:
                ComposerError = error;
                return;
        }
        Status = error;
        if (_searchRequest == command.RequestId) _searchRequest = null;
        if (_homeRequest == command.RequestId) _homeRequest = null;
        if (_opening == command.RequestId) _opening = null;
        if (_directoryRequest == command.RequestId) _directoryRequest = null;
        if (_fileRequest == command.RequestId || _saveRequest == command.RequestId)
        {
            if (_fileRequest == command.RequestId) _fileRequest = null;
            else _saveRequest = null;
            FileStatus = error;
        }
        if (command is CancelTurnCommand cancel)
        {
            var target = Get(cancel.SessionId);
            target.Stopping = false;
            target.PriorityId = null;
            target.Diagnostic = error;
        }
        if (command is StartTurnCommand start)
        {
            var session = Get(start.SessionId);
            session.Running = false;
            if (session.Approving is { } approval && approval.RequestId == start.RequestId)
            {
                session.Approving = null;
                session.Reviews.Remove(approval.ItemId);
                session.Diagnostic = error;
                return;
            }
            if (session.Dispatching is { } rejected)
            {
                session.Dispatching = null;
                session.Queue.Insert(0, rejected);
                session.QueueError = error;
                return;
            }
            session.Draft = session.SubmittedDraft ?? start.Input;
            if (session.SubmittedAttachments is { } files) session.DraftAttachments = files;
            session.SubmittedAttachments = null;
            session.SubmittedDraft = null;
            session.Diagnostic = error;
        }
        if (command is TaskContextCommand context)
            Get(context.SessionId).Context.ShowTransportError(command.RequestId);
    }

    private ConversationSession Get(string id)
    {
        if (_sessions.TryGetValue(id, out var existing)) return existing;
        var session = new ConversationSession(id);
        session.Context.Requested += SendContext;
        _sessions.Add(id, session);
        return session;
    }

    private void Send(ClientCommand command)
    {
        TrackConfig(command);
        _pending[command.RequestId] = command;
        Requested?.Invoke(command);
    }

    private void CancelFileResponse()
    {
        Forget(_fileRequest);
        _fileRequest = null;
        File = null;
        Location = null;
        FileDraft = "";
        FileStatus = null;
    }

    private void ResetFiles()
    {
        Forget(_directoryRequest);
        _directoryRequest = null;
        Directory = null;
        CancelFileResponse();
    }

    private void Forget(string? requestId)
    {
        if (requestId is not null) _pending.Remove(requestId);
    }

    private void Notify()
    {
        if (Current is { Decision: not null } session) session.ExpireDecisions(DecisionClock.GetUtcNow());
        Changed?.Invoke();
    }
    private static string Id() => Guid.NewGuid().ToString("N");
    private static string RelativeParent(string path)
    {
        var split = path.LastIndexOfAny(['/', '\\']);
        return split >= 0 ? path[..split] : "";
    }
}
