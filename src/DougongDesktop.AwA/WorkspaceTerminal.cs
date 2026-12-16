using AwA.Arc.Terminal;
using AwAUI.Threading;
using DougongDesktop.App.Services;

namespace DougongDesktop.AwAFrontend;

public sealed class WorkspaceTerminal(string workspace) : IDisposable
{
    private IPtySession? _session;
    public ManagedVtBackend Backend { get; } = new();
    public bool Running => _session?.IsRunning == true;
    public string Status { get; private set; } = "终端尚未启动";
    public event Action? Changed;

    public void Start(IDispatcher dispatcher)
    {
        if (Running) return;
        _session?.Dispose();
        Backend.Reset();
        try
        {
            var session = PtySessionFactory.Start(new(WorkingDirectory: workspace, Columns: Backend.Columns, Rows: Backend.Rows));
            _session = session;
            session.OutputReceived += data => dispatcher.Post(() =>
            {
                if (ReferenceEquals(_session, session)) Backend.Feed(data);
            });
            session.Exited += code => dispatcher.Post(() =>
            {
                if (!ReferenceEquals(_session, session)) return;
                Status = $"终端已退出（{code}）";
                Changed?.Invoke();
            });
            Status = session.IsRunning ? session.ShellName : $"终端已退出（{session.ExitCode}）";
        }
        catch (Exception ex)
        {
            _session = null;
            Status = $"终端启动失败。{ex.Message}";
        }
        Changed?.Invoke();
    }

    public void Write(byte[] data) => _session?.Write(data);
    public void Resize(int columns, int rows) => _session?.Resize(columns, rows);

    public void Dispose()
    {
        var session = _session;
        _session = null;
        session?.Dispose();
        Backend.Dispose();
    }
}
