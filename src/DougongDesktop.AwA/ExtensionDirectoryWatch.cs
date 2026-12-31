using AwAUI.Threading;
using AwAUI.UI;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

/// <summary>Each subscription belongs to one directory and one mounted desktop.</summary>
internal sealed class ExtensionDirectoryWatch : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly IDispatcher _dispatcher;
    private readonly UIClock _clock;
    private readonly Action _changed;
    private IDisposable? _timer;
    private bool _disposed;

    public ExtensionDirectoryWatch(string directory, IDispatcher dispatcher, UIClock clock, Action changed)
    {
        _dispatcher = dispatcher;
        _clock = clock;
        _changed = changed;
        Directory.CreateDirectory(directory);
        _watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName
        };
        _watcher.Created += OnChange;
        _watcher.Deleted += OnChange;
        _watcher.Changed += OnChange;
        _watcher.Renamed += OnChange;
        _watcher.Error += (_, e) => ArcExtensionHost.Report("plugin-watch", e.GetException());
        try { _watcher.EnableRaisingEvents = true; }
        catch { _watcher.Dispose(); throw; }
    }

    private static bool IsStagingOrBackup(string path) =>
        path.StartsWith(".staging-", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(".backup-", StringComparison.OrdinalIgnoreCase);

    private static bool Relevant(string? path, WatcherChangeTypes changeType)
    {
        if (string.IsNullOrEmpty(path) || IsStagingOrBackup(path)) return false;
        string name = Path.GetFileName(path);
        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            name.Equals(NuGetPluginInstaller.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
            name.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
            return true;
        return changeType is WatcherChangeTypes.Deleted or WatcherChangeTypes.Renamed
            && string.IsNullOrEmpty(Path.GetExtension(name));
    }

    private void OnChange(object sender, FileSystemEventArgs e)
    {
        if (!Relevant(e.Name, e.ChangeType) && !(e is RenamedEventArgs rename && Relevant(rename.OldName, e.ChangeType))) return;
        _dispatcher.Post(() =>
        {
            if (_disposed) return;
            _timer?.Dispose();
            _timer = _clock.Schedule(TimeSpan.FromMilliseconds(400), () =>
            {
                if (!_disposed) _changed();
            });
        });
    }

    public void Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
        _watcher.Dispose();
    }
}
