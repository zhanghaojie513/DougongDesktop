using AwA.Arc.Terminal;
using AwAUI.Threading;
using DougongDesktop.App.Services;

namespace DougongDesktop.AwAFrontend;

public sealed class WorkspaceTerminal(string workspace, string directory, WorkspaceDesktop desktop) : IDisposable
{
    public string DirectoryPath => directory;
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
            var path = WorkspaceDesktop.Resolve(workspace, Path.GetRelativePath(workspace, directory), true);
            var session = desktop.StartTerminal(new(WorkingDirectory: path, Columns: Backend.Columns, Rows: Backend.Rows));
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

public sealed class WorkspaceTerminals : IDisposable
{
    private readonly string _workspace;
    private readonly WorkspaceDesktop _desktop;
    private readonly Dictionary<string, WorkspaceTerminal> _sessions = new(DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer);
    private readonly AwAUI.UI.State<string> _selected;
    public WorkspaceTerminals(string workspace, WorkspaceDesktop desktop)
    {
        _workspace = workspace;
        _desktop = desktop;
        _selected = new(workspace);
        Select(workspace);
    }

    public IEnumerable<string> Paths => _sessions.Keys;
    public WorkspaceTerminal Current => _sessions[_selected.Value];

    public void Select(string path)
    {
        if (!_sessions.ContainsKey(path)) _sessions.Add(path, new WorkspaceTerminal(_workspace, path, _desktop));
        _selected.Value = path;
    }

    public void Dispose()
    {
        foreach (var session in _sessions.Values) session.Dispose();
        _sessions.Clear();
    }
}
