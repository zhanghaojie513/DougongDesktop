using System.Diagnostics;
using AwA.Arc;
using AwA.Arc.Terminal;
using AwAUI.Threading;
using DougongDesktop.App.Services;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public sealed class WorkspaceTerminal : IDisposable
{
    private static readonly TerminalRgb[] s_default256 = TerminalPalette.CreateDefault256();
    private readonly string _workspace;
    private readonly string _directory;
    private readonly WorkspaceDesktop _desktop;
    private IPtySession? _session;
    private ArcDesignTokens? _appliedTokens;
    private bool _disposed;

    public WorkspaceTerminal(string workspace, string directory, WorkspaceDesktop desktop)
    {
        _workspace = workspace;
        _directory = directory;
        _desktop = desktop;
        Backend = new ManagedVtBackend();
        Backend.OutputReady += OnBackendOutputReady;
        Backend.TitleChanged += OnBackendTitleChanged;
    }

    public string DirectoryPath => _directory;
    public string DisplayDirectory => FormatDirectory(_workspace, _directory);
    public ManagedVtBackend Backend { get; }
    public int Generation { get; private set; }
    public bool Running => _session?.IsRunning == true;
    public string Status { get; private set; } = "终端尚未启动";
    public string? Error { get; private set; }
    public string? Title { get; private set; }
    public string DisplayStatus => Running && !string.IsNullOrWhiteSpace(Title) ? Title : Status;
    public int Columns => Backend.Columns;
    public int Rows => Backend.Rows;
    public event Action? Changed;

    public void Start(IDispatcher dispatcher)
    {
        if (_disposed || Running) return;
        Release();
        Generation++;
        Error = null;
        Title = null;
        Backend.Reset();
        try
        {
            var path = WorkspaceDesktop.Resolve(_workspace, Path.GetRelativePath(_workspace, _directory), true);
            var session = _desktop.StartTerminal(new(
                WorkingDirectory: path,
                Columns: Backend.Columns,
                Rows: Backend.Rows,
                PixelWidth: Backend.Columns * Backend.CellPixelWidth,
                PixelHeight: Backend.Rows * Backend.CellPixelHeight));
            _session = session;
            session.OutputReceived += data => dispatcher.Post(() =>
            {
                if (ReferenceEquals(_session, session)) Backend.Feed(data);
            });
            session.Exited += code => dispatcher.Post(() =>
            {
                if (!ReferenceEquals(_session, session)) return;
                Release();
                Title = null;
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
            Error = ex.Message;
            Status = $"终端启动失败。{ex.Message}";
        }
        Changed?.Invoke();
    }

    public void Write(byte[] data) => _session?.Write(data);

    public void Resize(int columns, int rows)
    {
        if (_disposed) return;
        var cols = Math.Max(2, columns);
        var r = Math.Max(1, rows);
        var changed = cols != Backend.Columns || r != Backend.Rows;
        if (changed) Backend.Resize(cols, r);
        _session?.Resize(cols, r, cols * Backend.CellPixelWidth, r * Backend.CellPixelHeight);
        if (changed) Changed?.Invoke();
    }

    public void ClearScreen()
    {
        if (_disposed) return;
        Backend.ClearSelection();
        if (Backend.IsAlternateScreen)
        {
            if (Running) _session?.Write("\x0c"u8);
            return;
        }
        Backend.Feed("\x1b[3J\x1b[2J\x1b[H");
        if (Running) _session?.Write("\x0c"u8);
    }

    public void DismissError()
    {
        if (_disposed || Error is null) return;
        Error = null;
        Changed?.Invoke();
    }

    public void ApplyTheme(ArcDesignTokens tokens)
    {
        if (_disposed || ReferenceEquals(_appliedTokens, tokens)) return;
        _appliedTokens = tokens;
        Backend.Palette = new TerminalPalette
        {
            Foreground = ToRgb(tokens.Foreground),
            Background = ToRgb(tokens.Background),
            Cursor = ToRgb(tokens.Foreground),
            SelectionBackground = ToRgb(tokens.Accent),
            Colors = s_default256,
        };
    }

    public void OpenLink(string url)
    {
        if (_disposed || WorkspaceDesktop.WebAddress(url) is null) return;
        _ = OpenLinkAsync(url);
    }

    public void End(int generation, IDispatcher dispatcher, bool restart)
    {
        if (_disposed || !Running || generation != Generation) return;
        Release();
        Error = null;
        Title = null;
        Status = "终端已停止";
        if (restart) Start(dispatcher);
        else Changed?.Invoke();
    }

    internal static string FormatDirectory(string workspace, string directory)
    {
        if (WorkspaceCatalog.PathComparer.Equals(directory, workspace)) return "工作区根目录";
        var relative = Path.GetRelativePath(workspace, directory);
        return string.IsNullOrEmpty(relative) || relative == "." ? "工作区根目录" : relative;
    }

    private void OnBackendOutputReady(object? sender, byte[] data) => Write(data);

    private void OnBackendTitleChanged(object? sender, string title)
    {
        if (_disposed || !Running) return;
        var trimmed = title.Trim();
        var next = trimmed.Length > 0 ? trimmed : null;
        if (string.Equals(Title, next, StringComparison.Ordinal)) return;
        Title = next;
        Changed?.Invoke();
    }

    private async Task OpenLinkAsync(string url)
    {
        try { await _desktop.OpenWeb(url).ConfigureAwait(false); }
        catch (Exception ex) { Debug.WriteLine($"[terminal] 打开链接失败：{ex.Message}"); }
    }

    private static TerminalRgb ToRgb(AwAUI.Color color) => new(
        (byte)Math.Clamp(MathF.Round(color.R * 255f), 0f, 255f),
        (byte)Math.Clamp(MathF.Round(color.G * 255f), 0f, 255f),
        (byte)Math.Clamp(MathF.Round(color.B * 255f), 0f, 255f));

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
        Backend.OutputReady -= OnBackendOutputReady;
        Backend.TitleChanged -= OnBackendTitleChanged;
        Release();
        Backend.Dispose();
    }
}

public sealed class WorkspaceTerminals : IDisposable
{
    private readonly string _workspace;
    private readonly WorkspaceDesktop _desktop;
    private readonly Dictionary<string, WorkspaceTerminal> _sessions = new(WorkspaceCatalog.PathComparer);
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
    public string DisplayName(string path) => WorkspaceTerminal.FormatDirectory(_workspace, path);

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
