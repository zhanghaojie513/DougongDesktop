namespace DougongDesktop.Presentation;

public sealed partial class ConversationWorkspace
{
    public string? SessionOperationStatus { get; private set; }
    public bool ManagingSession { get; private set; }
    public bool CanDeleteSession => !ManagingSession && CanStartSession && CanCompose && CanRename && Current != null && !Transcribing(Current.Id);
    public event Action<string>? SessionDeleted;
    private string? _deleting;
    private string? _exportPath;
    private Action<Action>? _dispatchExport;

    public void DeleteSession(string id)
    {
        if (!CanDeleteSession || Current?.Id != id) return;
        var command = new DeleteSessionCommand { SessionId = id, RequestId = Id() };
        _deleting = id;
        BeginOperation(command, "正在删除会话…");
    }

    private void FinishDelete(DeleteSessionCommand command, SessionListedEvent reply)
    {
        if (reply.Sessions.Any(s => s.Id == command.SessionId))
        {
            EndOperation("会话仍在列表中，删除未完成。");
            return;
        }
        _sessions.Remove(command.SessionId);
        if (Current?.Id == command.SessionId) Current = null;
        Forget(_searchRequest);
        _searchRequest = null;
        SearchResults = null;
        EndOperation("会话已删除。");
        Status = "会话已删除";
        SessionDeleted?.Invoke(command.SessionId);
    }

    public void ImportSessions(string path, string workspace)
    {
        if (!Connected || ManagingSession || Opening) return;
        BeginOperation(new ImportSessionsCommand { RequestId = Id(), ZipPath = path, Workspace = workspace },
            "正在导入会话…");
    }

    public void ExportLog(string sessionId, string format, string path, Action<Action> dispatch)
    {
        if (!Connected || ManagingSession || Opening || Current?.Id != sessionId || format is not ("zip" or "jsonl")) return;
        _exportPath = path;
        _dispatchExport = dispatch;
        BeginOperation(new ExportSessionLogCommand { RequestId = Id(), SessionId = sessionId, Format = format },
            "正在读取会话日志…");
    }

    private void BeginOperation(ClientCommand command, string message)
    {
        ManagingSession = true;
        SessionOperationStatus = message;
        Send(command);
        Notify();
    }

    private void EndOperation(string message)
    {
        SessionOperationStatus = message;
        ManagingSession = false;
        _deleting = null;
        _exportPath = null;
        _dispatchExport = null;
    }

    private async Task SaveExportAsync(ExportSessionLogCommand command, SessionLogExportedEvent result)
    {
        if (result.SessionId != command.SessionId || result.Error != null)
        {
            EndOperation("导出失败 · " + (result.Error ?? "会话不匹配"));
            return;
        }
        var path = _exportPath!;
        var dispatch = _dispatchExport!;
        SessionOperationStatus = "正在保存日志…";
        string message;
        try
        {
            await Task.Run(() => WriteLog(path, command.Format, result)).ConfigureAwait(false);
            var count = command.Format == "zip" ? $" · {result.ArchiveEntryCount} 个条目" : "";
            message = $"日志已保存到 {path}{count}";
        }
        catch (Exception ex) { message = "保存失败 · " + ex.Message; }
        dispatch(() => { EndOperation(message); Notify(); });
    }

    private static void WriteLog(string path, string format, SessionLogExportedEvent result)
    {
        var bytes = format switch
        {
            "zip" when !string.IsNullOrWhiteSpace(result.ZipBase64) => Convert.FromBase64String(result.ZipBase64),
            "jsonl" when result.Content != null => System.Text.Encoding.UTF8.GetBytes(result.Content),
            _ => throw new InvalidDataException("引擎未返回请求格式的日志。")
        };
        var temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) stream.Write(bytes);
            System.IO.File.Move(temp, path);
        }
        catch
        {
            System.IO.File.Delete(temp);
            throw;
        }
    }
}
