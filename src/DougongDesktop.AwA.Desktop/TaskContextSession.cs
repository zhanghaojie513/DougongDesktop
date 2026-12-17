using AwAUI.UI;
using AwAUI.Threading;
using DougongDesktop.App.Services;
using DougongDesktop.Presentation;

namespace DougongDesktop.AwAFrontend;

/// <summary>Connects the standalone task context page to an existing Dougong session.</summary>
internal sealed class TaskContextSession(TaskContextViewModel model, string sessionId, string workspace) : IDisposable
{
    private readonly CancellationTokenSource _closed = new();
    private Task? _connection;
    private EngineClient? _engine;
    private IDispatcher? _dispatcher;
    private bool _opened;
    private readonly string _openRequest = Guid.NewGuid().ToString("N");

    public void Attach(UIHost host)
    {
        if (_engine is not null) return;
        var dispatcher = host.Dispatcher ?? throw new InvalidOperationException("AwAUI 未提供桌面调度器。");
        _dispatcher = dispatcher;
        var engine = new EngineClient(log: Console.Error.WriteLine, dispatch: dispatcher.Post);
        _engine = engine;
        engine.EventReceived += OnServerEvent;
        engine.StateChanged += OnConnectionChanged;
        model.Requested += Send;
        _connection = ConnectAsync(engine, dispatcher);
    }

    private async Task ConnectAsync(EngineClient engine, IDispatcher dispatcher)
    {
        try
        {
            if (!await engine.ConnectAsync(ct: _closed.Token).ConfigureAwait(false))
            {
                dispatcher.Post(() => model.SetConnectionStatus("引擎连接失败。请启动 AgentHost 后重新打开此页。"));
                return;
            }
            engine.AttachedSessionId = sessionId;
            await engine.SendAsync(new OpenSessionCommand
            {
                RequestId = _openRequest,
                SessionId = sessionId,
            }, _closed.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch (Exception ex)
        {
            dispatcher.Post(() => model.SetConnectionStatus($"打开会话失败。{ex.Message}"));
        }
    }

    private void OnConnectionChanged(EngineConnectionState state, string? detail)
    {
        if (state != EngineConnectionState.Disconnected) return;
        _opened = false;
        model.SetSession(null, workspace);
        model.SetConnectionStatus(detail ?? "引擎连接已断开。");
    }

    private void OnServerEvent(ServerEvent message)
    {
        switch (message)
        {
            case CommandFailedEvent failed when failed.RequestId == _openRequest:
                model.SetConnectionStatus(failed.Message);
                break;
            case SessionOpenedEvent opened when opened.Snapshot.Id == sessionId && !_opened:
                if (!string.Equals(Path.TrimEndingDirectorySeparator(opened.Snapshot.Workspace), workspace,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    model.SetConnectionStatus("会话与指定工作区不一致。");
                    return;
                }
                _opened = true;
                model.SetSession(sessionId, opened.Snapshot.Workspace);
                if (opened.Snapshot.IsRunning && opened.Snapshot.Turns.LastOrDefault() is { } turn)
                    model.SetRunning(true, turn.Id);
                break;
            case TurnStartedEvent started when _opened && started.SessionId == sessionId:
                model.SetRunning(true, started.TurnId);
                break;
            case TaskContextEvent context when _opened:
                model.Apply(context);
                break;
            case TurnCompletedEvent completed when _opened && completed.SessionId == sessionId:
                model.SetRunning(false, completed.TurnId);
                break;
        }
    }

    private void Send(TaskContextCommand command) => _ = SendAsync(command);

    private async Task SendAsync(TaskContextCommand command)
    {
        try { await _engine!.SendAsync(command, _closed.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { }
        catch { _dispatcher?.Post(() => model.ShowTransportError(command.RequestId)); }
    }

    public void Dispose()
    {
        _closed.Cancel();
        model.Requested -= Send;
        _connection?.GetAwaiter().GetResult();
        if (_engine is not null)
        {
            _engine.EventReceived -= OnServerEvent;
            _engine.StateChanged -= OnConnectionChanged;
            _engine.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        _closed.Dispose();
    }
}
