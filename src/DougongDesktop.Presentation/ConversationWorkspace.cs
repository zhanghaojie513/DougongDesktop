namespace DougongDesktop.Presentation;

/// <summary>Projects the desktop IPC stream into session-scoped conversation and tool state.</summary>
public sealed class ConversationWorkspace(string initialDirectory)
{
    private readonly Dictionary<string, ConversationSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ClientCommand> _pending = new(StringComparer.Ordinal);
    private string? _opening;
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
    public bool Opening => _opening is not null;
    public bool CanCompose => Connected && !Opening && Current is { Running: false };
    public DirectoryListedEvent? Directory { get; private set; }
    public FileReadEvent? File { get; private set; }
    public string FileDraft { get; set; } = "";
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
        }
        else
        {
            RefreshSessions();
            if (Current is { } current) Open(current.Id);
            else Browse("");
        }
        Notify();
    }

    public void RefreshSessions() => Send(new ListSessionsCommand { RequestId = Id() });

    public void ChooseWorkspace(string path)
    {
        if (Saving || Opening || !Path.IsPathFullyQualified(path)) return;
        Current = null;
        Workspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        ResetFiles();
        Browse("");
        Notify();
    }

    public void Open(string sessionId)
    {
        if (!Connected || Saving) return;
        if (_opening is { } opening) _pending.Remove(opening);
        _opening = Id();
        Status = "正在打开会话…";
        Send(new OpenSessionCommand { RequestId = _opening, SessionId = sessionId });
        Notify();
    }

    public void Create()
    {
        if (!Connected || Opening || Saving) return;
        _opening = Id();
        Status = "正在创建会话…";
        Send(new CreateSessionCommand { RequestId = _opening, Workspace = Workspace });
        Notify();
    }

    public bool Submit(string input, IReadOnlyList<string>? attachments)
    {
        if (!CanCompose || Current is not { } session ||
            (string.IsNullOrWhiteSpace(input) && attachments is not { Count: > 0 })) return false;

        session.Running = true;
        session.Diagnostic = null;
        session.Draft = "";
        Send(new StartTurnCommand { RequestId = Id(), SessionId = session.Id, Input = input, Attachments = attachments });
        Notify();
        return true;
    }

    public void Stop()
    {
        if (!Connected || Current is not { Running: true } session) return;
        Send(new CancelTurnCommand { RequestId = Id(), SessionId = session.Id });
    }

    public void Approve(string requestId, ApprovalDecision decision)
    {
        if (!Connected || Current is not { } session ||
            !session.Approvals.Any(item => item.RequestId == requestId) ||
            _pending.Values.OfType<RespondApprovalCommand>().Any(item => item.Response.RequestId == requestId)) return;
        Send(new RespondApprovalCommand { RequestId = Id(), Response = new(requestId, decision, null) });
    }

    public void Answer(UserQuestionResponse response)
    {
        if (!Connected || Current?.Question?.RequestId != response.RequestId ||
            _pending.Values.OfType<RespondUserQuestionCommand>().Any(item => item.Response.RequestId == response.RequestId)) return;
        Send(new RespondUserQuestionCommand { RequestId = Id(), Response = response });
    }

    public void Browse(string path)
    {
        if (!Connected || Saving) return;
        CancelFileResponse();
        _directoryRequest = Id();
        Send(new ListDirectoryCommand { RequestId = _directoryRequest, Workspace = Workspace, Path = path });
        Notify();
    }

    public void Parent() => Browse(RelativeParent(Directory?.Path ?? ""));
    public void RefreshDirectory() => Browse(Directory?.Path ?? "");

    public void SelectFile(DirectoryEntry entry)
    {
        if (!Connected || Saving) return;
        var directory = Directory?.Path ?? "";
        var path = directory.Length == 0 ? entry.Name : directory.TrimEnd('/', '\\') + "/" + entry.Name;
        if (entry.IsDirectory)
        {
            Browse(path);
            return;
        }
        Forget(_directoryRequest);
        _directoryRequest = null;
        CancelFileResponse();
        _fileRequest = Id();
        FileStatus = $"正在读取 {path}…";
        Send(new ReadFileCommand { RequestId = _fileRequest, Workspace = Workspace, Path = path });
        Notify();
    }

    public void CloseFile()
    {
        if (Saving) return;
        CancelFileResponse();
        Notify();
    }

    public void SaveFile()
    {
        if (!Connected || !CanSave || File is not { } file) return;
        _saveRequest = Id();
        FileStatus = "正在保存…";
        Send(new WriteFileCommand { RequestId = _saveRequest, Workspace = Workspace, Path = file.Path, Content = FileDraft });
        Notify();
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
        if (Connected) Requested?.Invoke(command);
        else TransportFailed(command, "请先连接引擎");
    }

    public void Apply(ServerEvent message)
    {
        ManagementReply?.Invoke(message);
        _pending.TryGetValue(message.RequestId ?? "", out var command);
        if (command is not null) _pending.Remove(command.RequestId);
        switch (message)
        {
            case CommandFailedEvent failed when command is not null:
                Reject(command, failed.Message);
                break;
            case EngineStatusEvent engine:
                Status = engine.Detail ?? engine.ModelName ?? (engine.State == EngineState.Ready ? "引擎已连接" : Status);
                break;
            case SessionListedEvent sessions:
                Sessions = sessions.Sessions;
                break;
            case SessionOpenedEvent opened:
                if (Opening ? opened.RequestId != _opening : Current?.Id != opened.Snapshot.Id) return;
                var previous = Current;
                _opening = null;
                var session = Get(opened.Snapshot.Id);
                session.Load(opened.Snapshot);
                session.Usage = opened.LatestUsage;
                Current = session;
                Workspace = session.Workspace;
                Status = "引擎已连接";
                if (!ReferenceEquals(previous, session))
                {
                    ResetFiles();
                    Browse("");
                }
                if (command is CreateSessionCommand) RefreshSessions();
                break;
            case TurnStartedEvent started:
                foreach (var request in _pending.Values.OfType<StartTurnCommand>().Where(x => x.SessionId == started.SessionId).ToArray())
                    Forget(request.RequestId);
                Get(started.SessionId).Start(started.TurnId);
                break;
            case ItemAddedEvent added:
                Get(added.SessionId).Put(added.TurnId, added.Item);
                break;
            case ItemUpdatedEvent updated:
                Get(updated.SessionId).Update(updated.Item);
                break;
            case TurnCompletedEvent completed:
                Get(completed.SessionId).Complete(completed);
                RefreshSessions();
                break;
            case ApprovalRequestedEvent approval:
                Get(approval.Request.SessionId).AddApproval(approval.Request);
                break;
            case UserQuestionRequestedEvent question:
                Get(question.Request.SessionId).Question = question.Request;
                break;
            case TaskContextEvent context:
                Get(context.SessionId).Context.Apply(context);
                break;
            case WorkspaceChangedEvent changes when (changes.SessionId ?? Current?.Id) is { } owner:
                Get(owner).Changes = changes;
                Get(owner).Diff = null;
                break;
            case UsageReportedEvent usage:
                Get(usage.SessionId).Usage = usage;
                break;
            case GoalUpdatedEvent goal:
                Get(goal.SessionId).Goal = goal.Goal;
                break;
            case DirectoryListedEvent listed when _directoryRequest is not null && listed.RequestId == _directoryRequest:
                _directoryRequest = null;
                Directory = listed;
                break;
            case FileReadEvent file when _fileRequest is not null && file.RequestId == _fileRequest:
                _fileRequest = null;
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
            case CancelTurnCommand:
                Forget(command.RequestId);
                break;
            case RespondApprovalCommand approval when _pending.Remove(command.RequestId):
                foreach (var session in _sessions.Values) session.RemoveApproval(approval.Response.RequestId);
                Notify();
                break;
            case RespondUserQuestionCommand answer when _pending.Remove(command.RequestId):
                foreach (var session in _sessions.Values)
                    if (session.Question?.RequestId == answer.Response.RequestId)
                        session.Question = null;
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
        Reject(command, error);
        Notify();
    }

    private void Reject(ClientCommand command, string error)
    {
        Status = error;
        if (_opening == command.RequestId) _opening = null;
        if (_directoryRequest == command.RequestId) _directoryRequest = null;
        if (_fileRequest == command.RequestId || _saveRequest == command.RequestId)
        {
            if (_fileRequest == command.RequestId) _fileRequest = null;
            else _saveRequest = null;
            FileStatus = error;
        }
        if (command is StartTurnCommand start)
        {
            var session = Get(start.SessionId);
            session.Running = false;
            session.Draft = start.Input;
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
        _pending[command.RequestId] = command;
        Requested?.Invoke(command);
    }

    private void CancelFileResponse()
    {
        Forget(_fileRequest);
        _fileRequest = null;
        File = null;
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

    private void Notify() => Changed?.Invoke();
    private static string Id() => Guid.NewGuid().ToString("N");
    private static string RelativeParent(string path)
    {
        var split = path.LastIndexOfAny(['/', '\\']);
        return split >= 0 ? path[..split] : "";
    }
}
