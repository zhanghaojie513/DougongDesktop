using AwA.Arc.Terminal;
using AwAUI.Threading;
using DougongDesktop.App.Services;

namespace DougongDesktop.AwAFrontend;

public sealed class WorkspaceTerminal(string workspace, string directory, WorkspaceDesktop desktop) : IDisposable
{
    public string DirectoryPath => directory;
    private IPtySession? _session;
    public ManagedVtBackend Backend { get; } = new();
    private bool _disposed;
    public int Generation { get; private set; }
    public bool Running => _session?.IsRunning == true;
    public string Status { get; private set; } = "终端尚未启动";
    public event Action? Changed;

    public void Start(IDispatcher dispatcher)
    {
        if (_disposed || Running) return;
        Release();
        Generation++;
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
                Release();
                Status = $"终端已退出（{code}）";
                Changed?.Invoke();
            });
            if (session.IsRunning)
            {
                Status = session.ShellName;
            }
            else
            {
                var exitCode = session.ExitCode;
                Release();
                Status = $"终端已退出（{exitCode}）";
            }
        }
        catch (Exception ex)
        {
            Release();
            Status = $"终端启动失败。{ex.Message}";
        }
        Changed?.Invoke();
    }

    public void Write(byte[] data) => _session?.Write(data);
    public void Resize(int columns, int rows) => _session?.Resize(columns, rows);

    public void End(int generation, IDispatcher dispatcher, bool restart)
    {
        if (_disposed || !Running || generation != Generation) return;
        Release();
        Status = "终端已停止";
        if (restart) Start(dispatcher);
        else Changed?.Invoke();
    }

    private void Release()
    {
        var session = _session;
        _session = null;
        session?.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Release();
        Backend.Dispose();
    }
}

public sealed class WorkspaceTerminals : IDisposable
{
    private readonly string _workspace;
    private readonly WorkspaceDesktop _desktop;
    private readonly Dictionary<string, WorkspaceTerminal> _sessions = new(DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer);
    private readonly AwAUI.UI.State<string> _selected;
    public event Action? SelectionChanged;
    public WorkspaceTerminals(string workspace, WorkspaceDesktop desktop, IEnumerable<string> saved)
    {
        _workspace = workspace;
        _desktop = desktop;
        _selected = new(workspace);
        Select(workspace);
        var active = workspace;
        foreach (var (index, relative) in saved.Index())
        {
            try
            {
                var path = WorkspaceDesktop.Resolve(workspace, relative, true);
                if (index == 0) active = path;
                else Select(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        Select(active);
    }

    public string[] Snapshot()
    {
        var selected = _selected.Peek();
        return Paths
            .Where(p => !_sessions.Comparer.Equals(p, _workspace) && !_sessions.Comparer.Equals(p, selected))
            .Prepend(selected)
            .Select(path => Path.GetRelativePath(_workspace, path))
            .ToArray();
    }

    public IEnumerable<string> Paths => _sessions.Keys;
    public WorkspaceTerminal Current => _sessions[_selected.Value];

    public void Select(string path)
    {
        if (!_sessions.ContainsKey(path)) _sessions.Add(path, new WorkspaceTerminal(_workspace, path, _desktop));
        if (_sessions.Comparer.Equals(path, _selected.Peek())) return;
        _selected.Value = path;
        SelectionChanged?.Invoke();
    }

    public void Dispose()
    {
        foreach (var session in _sessions.Values) session.Dispose();
        _sessions.Clear();
    }
}
