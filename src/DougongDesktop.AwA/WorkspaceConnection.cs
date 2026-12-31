using AwAUI.Threading;
using DougongDesktop.App.Services;
using DougongDesktop.Presentation;

namespace DougongDesktop.AwAFrontend;

/// <summary>Binds the existing IPC client to a workspace on the host dispatcher.</summary>
public sealed class WorkspaceConnection(ConversationWorkspace model, IEngineLocator? locator = null) : IAsyncDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    private EngineClient? _engine;
    private IDispatcher? _dispatcher;
    private Task _connect = Task.CompletedTask;
    private bool _disposed;

    public void Attach(IDispatcher dispatcher)
    {
        if (_dispatcher is not null) return;
        _dispatcher = dispatcher;
        model.Requested += Send;
        Retry();
    }

    public void Retry()
    {
        if (_disposed || !_connect.IsCompleted || _dispatcher is not { } dispatcher || model.Connected) return;
        model.ConfigureConnection(false, "正在连接引擎…");
        _connect = ConnectAsync(dispatcher);
    }

    private async Task ConnectAsync(IDispatcher dispatcher)
    {
        if (_engine is { } previous)
        {
            previous.EventReceived -= Receive;
            previous.StateChanged -= SetConnectionState;
            _engine = null;
            try { await previous.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { Console.Error.WriteLine($"释放旧引擎连接失败：{ex.Message}"); }
        }

        if (_disposed || _cancellation.IsCancellationRequested) return;
        var token = _cancellation.Token;
        var engine = new EngineClient(locator, Console.Error.WriteLine, dispatcher.Post);
        _engine = engine;
        engine.EventReceived += Receive;
        engine.StateChanged += SetConnectionState;
        try
        {
            await engine.ConnectAsync(ct: token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            dispatcher.Post(() =>
            {
                if (!_disposed) model.ConfigureConnection(false, ex.Message);
            });
        }
    }

    private void SetConnectionState(EngineConnectionState state, string? detail)
    {
        if (_disposed) return;
        switch (state)
        {
            case EngineConnectionState.Connected:
                model.ConfigureConnection(true, "引擎已连接");
                break;
            case EngineConnectionState.Failed:
            case EngineConnectionState.Disconnected:
                model.ConfigureConnection(false, detail ?? "引擎连接失败");
                break;
        }
    }

    private void Receive(ServerEvent message)
    {
        if (_disposed) return;
        model.Apply(message);
        if (_engine is { } engine) engine.AttachedSessionId = model.Current?.Id;
    }

    private void Send(ClientCommand command)
    {
        if (_disposed || _cancellation.IsCancellationRequested) return;
        CancellationToken token;
        try { token = _cancellation.Token; }
        catch (ObjectDisposedException) { return; }
        _ = SendAsync(command, token);
    }

    private async Task SendAsync(ClientCommand command, CancellationToken token)
    {
        try
        {
            if (_engine is not { } engine) throw new InvalidOperationException("引擎连接不可用");
            await engine.SendAsync(command, token).ConfigureAwait(false);
            _dispatcher?.Post(() =>
            {
                if (!_disposed) model.Delivered(command);
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _dispatcher?.Post(() =>
            {
                if (!_disposed) model.TransportFailed(command, ex.Message);
            });
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        model.Requested -= Send;
        await _cancellation.CancelAsync().ConfigureAwait(false);
        await _connect.ConfigureAwait(false);
        if (_engine is { } engine)
        {
            engine.EventReceived -= Receive;
            engine.StateChanged -= SetConnectionState;
            await engine.DisposeAsync().ConfigureAwait(false);
        }
        _cancellation.Dispose();
    }
}
