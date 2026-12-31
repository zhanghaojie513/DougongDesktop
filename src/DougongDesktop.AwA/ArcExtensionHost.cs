using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using AwAUI.UI;
using DougongDesktop.Presentation;
using DougongDesktop.AwAFrontend.Extensions;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

/// <summary>All activation, panel and menu changes are serialized on the window dispatcher.</summary>
public sealed class ArcExtensionHost : IPackageActivation, IDisposable
{
    private sealed record Entry(string Id, string Name, string SourcePath, IAwAUiExtension Instance,
        AssemblyLoadContext? Context, Panel[] Panels, List<IDisposable> Menus) : IPackageExtension;

    public sealed record Panel(string Id, ExtensionPanel Definition)
    {
        // The public ID survives upgrades. The mount key must change even when
        // unload and rollback complete within the same render frame.
        public string MountKey { get; } = Guid.NewGuid().ToString("N");
        public string Title => Definition.Title;
        public string Slot => Definition.Slot;
    }

    private readonly List<Entry> _entries = [];
    private readonly State<int> _revision = new(0);
    private bool _disposed;
    public bool IsDisposed => _disposed;
    public IReadOnlyList<IPackageExtension> Loaded => _entries;
    public IReadOnlyList<ExtensionLoadResult> Diagnostics { get; private set; } = [];
    internal ContextMenuRegistry Menus { get; } = new();
    internal IEnumerable<(string Name, IPackageExtension Extension)> ActiveExtensions =>
        _entries.Select(x => ($"{x.Name} · {x.Id}", (IPackageExtension)x));
    public IEnumerable<string> Names => ActiveExtensions.Select(x => x.Name);
    internal event Action? DirectoryChanged;
    private ExtensionDirectoryWatch? _watch;
    private UIHost? _host;
    private string? _directory;

    internal void Watch(UIHost? host, string? directory)
    {
        _watch?.Dispose();
        _watch = null;
        _host = host;
        _directory = directory;
        if (host?.Dispatcher is not { } dispatcher || host.Root.Clock is not { } clock || directory == null || _disposed) return;
        try
        {
            _watch = new(directory, dispatcher, clock, () =>
            {
                Reload(directory);
                DirectoryChanged?.Invoke();
            });
        }
        catch (Exception ex) { Report("plugin-watch", ex); }
    }

    // Package activation and rollback already update the live host. Discard queued
    // filesystem callbacks from the old subscription before changing files.
    internal void ChangePackages(Action change)
    {
        _watch?.Dispose();
        _watch = null;
        try { change(); }
        finally { Watch(_host, _directory); }
        _workspace?.RefreshSkills();
    }
    public int Revision => _revision.Value;
    public event Action? Changed;
    public IEnumerable<Panel> Panels => _entries.SelectMany(x => x.Panels).Concat(_clientPanels).OrderBy(x => x.Definition.Order);
    public IEnumerable<Panel> DockPanels => Panels.Where(p => p.Slot is ReservedSlots.RightBar or ReservedSlots.RightDockTabs);
    public IEnumerable<Panel> At(string slot) => Panels.Where(p => p.Slot == slot);

    private Panel[] _clientPanels = [];
    private string? _listRequest;
    private bool _connected;
    private ConversationWorkspace? _workspace;

    internal void Attach(ConversationWorkspace workspace)
    {
        Detach();
        _workspace = workspace;
        workspace.Changed += ConnectionChanged;
        workspace.Requested += TrackList;
        workspace.ManagementReply += ClientReply;
        ConnectionChanged();
    }

    private void Detach()
    {
        if (_workspace is not { } workspace) return;
        workspace.Changed -= ConnectionChanged;
        workspace.Requested -= TrackList;
        workspace.ManagementReply -= ClientReply;
        _workspace = null;
        _connected = false;
        _listRequest = null;
        _clientPanels = [];
    }

    private void ConnectionChanged()
    {
        if (_workspace is not { } workspace || _connected == workspace.Connected) return;
        _connected = workspace.Connected;
        if (_connected) workspace.RequestManagement(new ListDshBundlesCommand { RequestId = Guid.NewGuid().ToString("N") });
        else
        {
            _listRequest = null;
            SetClientPanels([], null);
        }
    }

    private void TrackList(ClientCommand command)
    {
        if (command is ListDshBundlesCommand) _listRequest = command.RequestId;
    }

    private void ClientReply(ServerEvent message)
    {
        if (!_connected) return;
        if (message is DshBundlesListedEvent { Error: null } list && _listRequest != null && list.RequestId == _listRequest)
        {
            _listRequest = null;
            SetClientPanels(list.Bundles, list.Environment.ClientHostUrl);
        }
        else if (message is DshBundleChangedEvent { Changed: true, Bundles: { } bundles, Environment: { } env })
            SetClientPanels(bundles, env.ClientHostUrl);
    }

    private void SetClientPanels(IReadOnlyList<DshBundleInfo> bundles, string? host)
    {
        if (_workspace is not { } workspace) return;
        var panels = DshSlotView.Project(bundles, host, workspace).DistinctBy(p => p.Id).ToArray();
        if (panels.Length == 0 && _clientPanels.Length == 0) return;
        _clientPanels = panels;
        Notify();
    }

    private int _batchDepth;
    private bool _batchDirty;

    private void Notify()
    {
        if (_batchDepth > 0)
        {
            _batchDirty = true;
            return;
        }
        _revision.Value = _revision.Peek() + 1;
        Changed?.Invoke();
    }

    public void Reload(string? directory)
    {
        if (_disposed) return;
        if (_host != null && _directory != directory) Watch(_host, directory);
        var previousDiagnostics = Diagnostics;
        _batchDepth++;
        try
        {
            foreach (var entry in _entries.Where(e => e.Context != null).ToArray()) Unload(entry);
            if (directory != null && Directory.Exists(directory)) LoadFromDirectory(directory);
            else Diagnostics = [];
            if (!previousDiagnostics.SequenceEqual(Diagnostics))
                _batchDirty = true;
        }
        finally
        {
            _batchDepth--;
            if (_batchDepth == 0 && _batchDirty)
            {
                _batchDirty = false;
                Notify();
            }
        }
        _workspace?.RefreshSkills();
    }

    public IReadOnlyList<ExtensionLoadResult> LoadFromDirectory(string directory)
    {
        var results = new List<ExtensionLoadResult>();
        try
        {
            var folders = NuGetPluginInstaller.ListInstalled(directory).Select(p => p.InstallDirectory).Prepend(directory);
            foreach (var path in folders.Distinct(WorkspaceCatalog.PathComparer)
                .Where(Directory.Exists)
                .SelectMany(dir => Directory.EnumerateFiles(dir, "*.dll"))
                .Order(StringComparer.OrdinalIgnoreCase))
            {
                var full = Path.GetFullPath(path);
                if (_entries.Any(x => WorkspaceCatalog.PathComparer.Equals(x.SourcePath, full))) continue;
                results.Add(LoadOne(full));
            }
        }
        catch (Exception ex) { results.Add(ExtensionLoadResult.Failed(directory, ex.Message)); }
        Diagnostics = results.Where(r => r.IsUserVisible).ToArray();
        return results;
    }

    public ExtensionLoadResult LoadOne(string assemblyPath)
    {
        var file = Path.GetFileName(assemblyPath);
#if !DOUGONG_NATIVEAOT
        PluginContext? context = null;
#endif
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var path = Path.GetFullPath(assemblyPath);
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (!pe.HasMetadata) return ExtensionLoadResult.Skipped(file, "原生依赖");
            var metadata = pe.GetMetadataReader();
            var contract = typeof(IAwAUiExtension).Assembly.GetName().Name;
            if (!metadata.AssemblyReferences.Any(h => metadata.GetString(metadata.GetAssemblyReference(h).Name) == contract))
            {
                var legacyUi = metadata.TypeReferences.Select(metadata.GetTypeReference).Any(reference =>
                    metadata.StringComparer.Equals(reference.Namespace, "DougongDesktop.Ui.Core") &&
                    metadata.StringComparer.Equals(reference.Name, "IDesktopUiExtension"));
                return legacyUi
                    ? new(file, ExtensionLoadStatus.Incompatible, Reason: "旧版 Avalonia 界面需要迁移到 AwAUI 或 DSH WebView。后端扩展由 AgentHost 独立加载。")
                    : ExtensionLoadResult.Skipped(file, "未引用 AwAUI 扩展契约");
            }

#if DOUGONG_NATIVEAOT
            return ExtensionLoadResult.Skipped(file, "NativeAOT 不支持动态 UI 程序集，请使用 DSH 网页扩展或随宿主编译。");
#else
            context = new PluginContext(path);
            stream.Position = 0;
            var types = context.LoadFromStream(stream).GetExportedTypes()
                .Where(t => !t.IsAbstract && typeof(IAwAUiExtension).IsAssignableFrom(t)).ToArray();
            if (types.Length == 0) return ExtensionLoadResult.Skipped(file, "无扩展入口");
            if (types.Length > 1) return ExtensionLoadResult.Rejected(file, "每个程序集只能有一个 IAwAUiExtension 入口");
            var instance = (IAwAUiExtension)Activator.CreateInstance(types[0])!;
            var owner = context;
            context = null;
            return Activate(path, instance, owner);
#endif
        }
        catch (Exception ex) { return ExtensionLoadResult.Failed(file, ex.GetBaseException().Message); }
#if !DOUGONG_NATIVEAOT
        finally { context?.Unload(); }
#endif
    }

    /// <summary>Register a UI extension linked at build time, without loading an assembly from disk.</summary>
    public ExtensionLoadResult RegisterCompiled(IAwAUiExtension instance) =>
        Activate("compiled/" + instance.GetType().Name, instance, null);

    private ExtensionLoadResult Activate(string path, IAwAUiExtension instance, AssemblyLoadContext? context)
    {
        var file = Path.GetFileName(path);
        var handles = new List<IDisposable>();
        var registered = false;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var id = instance.Id;
            var name = instance.DisplayName;
            if (string.IsNullOrWhiteSpace(id) || id.Contains('/') || id.StartsWith("dsh:", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(name) || _entries.Any(x => x.Id == id))
                return ExtensionLoadResult.Rejected(file, "扩展标识或名称无效，或标识重复");
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var panels = instance.GetPanels().Select(panel =>
            {
                if (string.IsNullOrWhiteSpace(panel.Key) || !keys.Add(panel.Key) || string.IsNullOrWhiteSpace(panel.Title)
                    || panel.Build is null || panel.Slot is not (ReservedSlots.Main or ReservedSlots.Sidebar or
                        ReservedSlots.RightBar or ReservedSlots.RightDockTabs or ReservedSlots.Bottom or ReservedSlots.Overlay)
                    || (panel.Slot == ReservedSlots.Main && panel.Key == ReservedSlots.Conversation))
                    throw new InvalidDataException($"无效、重复或保留的面板 {panel.Slot}/{panel.Key}");
                return new Panel(id + "/" + panel.Key, panel);
            }).ToArray();
            if (instance is IContextMenuContributor contributor)
                foreach (var item in contributor.GetContextMenuContributions())
                    handles.Add(Menus.Register(item with { Origin = SlotOccupantOrigin.Installed }));
            _entries.Add(new(id, name, path, instance, context, panels, handles));
            registered = true;
            Notify();
            return ExtensionLoadResult.Loaded(file, id, name);
        }
        catch (Exception ex) { return ExtensionLoadResult.Failed(file, ex.GetBaseException().Message); }
        finally
        {
            if (!registered) Release(instance, handles, context);
        }
    }

    public void Unload(IPackageExtension extension)
    {
        if (extension is not Entry entry || !_entries.Remove(entry)) return;
        foreach (var handle in entry.Menus) handle.Dispose();
        Notify();
        Release(entry.Instance, [], entry.Context);
    }

    private static void Release(IAwAUiExtension? instance, List<IDisposable> handles, AssemblyLoadContext? context)
    {
        foreach (var handle in handles) handle.Dispose();
        try { (instance as IDisposable)?.Dispose(); }
        catch (Exception ex) { Report("dispose", ex); }
        context?.Unload();
    }

    internal static void Report(string id, Exception error) => Console.Error.WriteLine($"[AwAUI] {id} · {error.Message}");

    public void Dispose()
    {
        _disposed = true;
        Watch(null, null);
        Detach();
        foreach (var entry in _entries.ToArray()) Unload(entry);
    }

#if !DOUGONG_NATIVEAOT
    private sealed class PluginContext(string path) : AssemblyLoadContext(isCollectible: true)
    {
        private readonly AssemblyDependencyResolver _resolver = new(path);
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name is null || name.Name.StartsWith("AwAUI.", StringComparison.Ordinal)
                || name.Name.StartsWith("AwA.Arc", StringComparison.Ordinal)
                || name.Name is "AwAUI" or "DougongDesktop.AwA.Extensions" or "DougongDesktop.Packages")
                return null;
            var dependency = _resolver.ResolveAssemblyToPath(name) ?? Path.Combine(Path.GetDirectoryName(path)!, name.Name + ".dll");
            if (!File.Exists(dependency)) return null;
            using var stream = File.OpenRead(dependency);
            return LoadFromStream(stream);
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var resolved = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return resolved is not null && File.Exists(resolved) ? LoadUnmanagedDllFromPath(resolved) : IntPtr.Zero;
        }
    }
#endif
}
