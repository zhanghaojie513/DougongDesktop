using System.Reflection;
using System.Runtime.Loader;
using Dougong.Agent;

namespace DougongDesktop.Framework;

/// <summary>
/// 传递给原生 .NET / NuGet 后端插件的会话上下文（当前会话 ID、工作区根目录与插件解包目录）。
/// </summary>
public sealed record DesktopAgentExtensionContext(
    string SessionId,
    string Workspace,
    string PackageDirectory);

/// <summary>
/// 斗拱桌面原生 .NET / NuGet（<c>.nupkg</c>）后端 AI 扩展契约：
/// 允许与前端 <c>IDesktopUiExtension</c> 打包在同一个 <c>.nupkg</c> 中（或独立后端包），
/// 由 <c>AgentHost</c> 在独立可回收 ALC 中加载，直接向 AI 引擎注册 C# 工具、系统提示词分节与技能目录。
/// </summary>
public interface IDesktopAgentExtension
{
    /// <summary>全局唯一扩展 ID（如 <c>port.toolkit.agent</c>）。</summary>
    string Id { get; }

    /// <summary>人类可读显示名称（如 <c>项目移植工具集</c>）。</summary>
    string DisplayName { get; }

    /// <summary>向当前会话注册模型可调用的 C# 工具（自动接入宿主审批与路径策略守卫）。</summary>
    IEnumerable<IAgentTool> CreateTools(DesktopAgentExtensionContext context) => [];

    /// <summary>向当前会话注入系统提示词分节。</summary>
    IEnumerable<ISystemPromptSection> CreatePromptSections(DesktopAgentExtensionContext context) => [];

    /// <summary>可选：返回额外的技能根目录（每个子目录含 <c>SKILL.md</c>）；包内 <c>skills/</c> 目录已自动发现。</summary>
    IEnumerable<string> GetSkillDirectories(DesktopAgentExtensionContext context) => [];
}

/// <summary>单条原生后端扩展加载诊断记录。</summary>
public sealed record AgentExtensionLoadDiagnostic(
    string AssemblyFile,
    string Status,
    string? ExtensionId = null,
    string? DisplayName = null,
    string? PackageDirectory = null,
    string? Reason = null);

/// <summary>
/// 斗拱桌面原生 .NET / NuGet 后端扩展加载器（无 Avalonia 依赖）：
/// 扫描 <c>~/.dougong-desktop/plugins</c>（或 <c>DOUGONG_UI_PLUGINS</c>）中所有受管 <c>.dougong-package.json</c>
/// 子目录与顶层 <c>*.dll</c>，在独立可回收 <see cref="AssemblyLoadContext"/> 中实例化 <see cref="IDesktopAgentExtension"/>，
/// 支持跨进程文件变更自动热重载、卸载零残留与异常隔离。
/// </summary>
public sealed class NativeAgentExtensionLoader : IDisposable
{
    private sealed class LoadedAgentExtension(
        IDesktopAgentExtension extension,
        AgentExtensionLoadContext context,
        string assemblyFile,
        string packageDirectory)
    {
        public IDesktopAgentExtension Extension { get; } = extension;
        public AgentExtensionLoadContext Context { get; } = context;
        public string AssemblyFile { get; } = assemblyFile;
        public string PackageDirectory { get; } = packageDirectory;
    }

    private sealed class AgentExtensionLoadContext(string assemblyPath) : AssemblyLoadContext(isCollectible: true)
    {
        private readonly AssemblyDependencyResolver _resolver = new(assemblyPath);
        private readonly string? _assemblyDir = Path.GetDirectoryName(assemblyPath);

        // Windows 的文件映射会阻止覆盖或卸载，旧会话仍持有插件时也要释放安装目录。
        public Assembly LoadManagedPlugin(string path)
        {
            if (!OperatingSystem.IsWindows()) return LoadFromAssemblyPath(path);
            using var stream = File.OpenRead(path);
            return LoadFromStream(stream);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // 共享契约程序集（Dougong.Agent / DougongDesktop.Framework / DougongDesktop.Ipc / Microsoft.Extensions.AI 等）
            // 必须复用宿主默认 ALC 实例，保证跨 ALC 的 IAgentTool / ISystemPromptSection / IDesktopAgentExtension 类型同一性。
            var shared = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase));
            if (shared is not null)
                return shared;

            var resolved = _resolver.ResolveAssemblyToPath(assemblyName);
            if (resolved is not null && File.Exists(resolved))
                return LoadManagedPlugin(resolved);

            if (!string.IsNullOrEmpty(_assemblyDir) && !string.IsNullOrEmpty(assemblyName.Name))
            {
                var sibling = Path.Combine(_assemblyDir, assemblyName.Name + ".dll");
                if (File.Exists(sibling))
                    return LoadManagedPlugin(sibling);
            }

            return null;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
        }
    }

    private readonly object _sync = new();
    private readonly string? _explicitRoot;
    private readonly Action<string> _log;
    private readonly List<LoadedAgentExtension> _loaded = [];
    private List<AgentExtensionLoadDiagnostic> _diagnostics = [];
    private string? _lastFingerprint;
    private bool _disposed;

    public NativeAgentExtensionLoader(string? pluginsRoot = null, Action<string>? log = null)
    {
        _explicitRoot = string.IsNullOrWhiteSpace(pluginsRoot) ? null : Path.GetFullPath(pluginsRoot.Trim());
        _log = log ?? (msg => Console.Error.WriteLine(msg));
    }

    /// <summary>当前生效的原生插件托管目录。</summary>
    public string PluginsDirectory => NativeNuGetPluginStore.ResolvePluginsDirectory(_explicitRoot);

    /// <summary>当前已加载的后端扩展列表（调用前自动检测目录指纹变化）。</summary>
    public IReadOnlyList<IDesktopAgentExtension> LoadedExtensions
    {
        get
        {
            EnsureFresh();
            lock (_sync)
                return [.. _loaded.Select(l => l.Extension)];
        }
    }

    /// <summary>最近一次扫描的诊断快照。</summary>
    public IReadOnlyList<AgentExtensionLoadDiagnostic> Diagnostics
    {
        get
        {
            EnsureFresh();
            lock (_sync)
                return [.. _diagnostics];
        }
    }

    /// <summary>
    /// 若插件目录的清单、程序集或技能文件指纹有变更，自动卸载旧 ALC 并重新加载。
    /// 返回 <c>true</c> 表示相较于上一次已初始化快照发生了实际变更（供宿主驱逐空闲会话以绑定新工具/提示词）。
    /// </summary>
    public bool EnsureFresh()
    {
        if (_disposed) return false;
        var root = PluginsDirectory;
        var fp = ComputeFingerprint(root);
        bool hadPrevious;
        lock (_sync)
        {
            if (string.Equals(fp, _lastFingerprint, StringComparison.Ordinal))
                return false;
            hadPrevious = _lastFingerprint is not null;
        }
        Reload();
        return hadPrevious;
    }

    /// <summary>强制卸载全部已加载扩展的 ALC 并重新扫描插件目录。</summary>
    public IReadOnlyList<AgentExtensionLoadDiagnostic> Reload()
    {
        lock (_sync)
        {
            if (_disposed) return [];
            UnloadAllLocked();

            var root = PluginsDirectory;
            _lastFingerprint = ComputeFingerprint(root);
            var diags = new List<AgentExtensionLoadDiagnostic>();

            if (!Directory.Exists(root))
            {
                _diagnostics = diags;
                return diags;
            }

            var candidates = new List<(string DllPath, string PackageDir)>();

            // 1. 顶层裸放的 *.dll
            foreach (var dll in Directory.EnumerateFiles(root, "*.dll", SearchOption.TopDirectoryOnly)
                         .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
            {
                candidates.Add((dll, root));
            }

            // 2. 受管 .dougong-package.json 子目录内的 *.dll（跳过 .staging-* / .backup-* 隐藏目录）
            foreach (var subDir in Directory.EnumerateDirectories(root)
                         .Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal))
                         .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var manifest in Directory.EnumerateFiles(subDir, NativeNuGetPluginStore.ManifestFileName, SearchOption.AllDirectories)
                             .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    var pkgDir = Path.GetDirectoryName(manifest);
                    if (string.IsNullOrEmpty(pkgDir)) continue;
                    foreach (var dll in Directory.EnumerateFiles(pkgDir, "*.dll", SearchOption.TopDirectoryOnly)
                                 .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
                    {
                        candidates.Add((dll, pkgDir));
                    }
                }
            }

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (dllPath, pkgDir) in candidates)
            {
                diags.Add(LoadOneLocked(dllPath, pkgDir, seenIds));
            }

            _diagnostics = diags;
            return [.. diags];
        }
    }

    /// <summary>卸载全部后端扩展并释放 ALC（供升级/卸载 .nupkg 前解除文件占用）。</summary>
    public void UnloadAll()
    {
        lock (_sync)
        {
            UnloadAllLocked();
            _lastFingerprint = null;
        }
    }

    /// <summary>在异常隔离下收集全部已加载扩展为当前会话提供的 C# 工具。</summary>
    public IReadOnlyList<IAgentTool> CreateToolsForSession(string sessionId, string workspace)
    {
        EnsureFresh();
        List<LoadedAgentExtension> snapshot;
        lock (_sync)
            snapshot = [.. _loaded];

        var tools = new List<IAgentTool>();
        foreach (var entry in snapshot)
        {
            try
            {
                var ctx = new DesktopAgentExtensionContext(sessionId, workspace, entry.PackageDirectory);
                foreach (var tool in entry.Extension.CreateTools(ctx))
                {
                    if (tool is not null)
                        tools.Add(tool);
                }
            }
            catch (Exception ex)
            {
                _log($"[native-agent-plugin] {entry.Extension.Id} 创建工具失败（已隔离）：{ex.Message}");
            }
        }
        return tools;
    }

    /// <summary>在异常隔离下收集全部已加载扩展为当前会话提供的系统提示词分节。</summary>
    public IReadOnlyList<ISystemPromptSection> CreatePromptSectionsForSession(string sessionId, string workspace)
    {
        EnsureFresh();
        List<LoadedAgentExtension> snapshot;
        lock (_sync)
            snapshot = [.. _loaded];

        var sections = new List<ISystemPromptSection>();
        foreach (var entry in snapshot)
        {
            try
            {
                var ctx = new DesktopAgentExtensionContext(sessionId, workspace, entry.PackageDirectory);
                foreach (var sec in entry.Extension.CreatePromptSections(ctx))
                {
                    if (sec is not null)
                        sections.Add(sec);
                }
            }
            catch (Exception ex)
            {
                _log($"[native-agent-plugin] {entry.Extension.Id} 构建系统提示词分节失败（已隔离）：{ex.Message}");
            }
        }
        return sections;
    }

    /// <summary>收集所有已安装 NuGet 包自带的 <c>skills/</c> 目录以及扩展动态声明的技能根目录。</summary>
    public IReadOnlyList<(string Source, string Path)> CollectSkillRoots(string workspace, string sessionId = "")
    {
        EnsureFresh();
        var roots = new List<(string Source, string Path)>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. 静态解包自 .nupkg 的 skills/ 目录（即使包内无 C# 后端类也能直接生效）
        foreach (var pkg in NativeNuGetPluginStore.ListInstalled(_explicitRoot))
        {
            var skillsDir = Path.Combine(pkg.EntryDirectory, "skills");
            if (Directory.Exists(skillsDir) && seenPaths.Add(Path.GetFullPath(skillsDir)))
                roots.Add(($"nuget:{pkg.PackageId}", skillsDir));
        }

        // 2. IDesktopAgentExtension 动态声明的技能目录
        List<LoadedAgentExtension> snapshot;
        lock (_sync)
            snapshot = [.. _loaded];

        foreach (var entry in snapshot)
        {
            try
            {
                var ctx = new DesktopAgentExtensionContext(sessionId, workspace, entry.PackageDirectory);
                foreach (var dir in entry.Extension.GetSkillDirectories(ctx))
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    var full = Path.GetFullPath(dir.Trim());
                    if (Directory.Exists(full) && seenPaths.Add(full))
                        roots.Add(($"nuget-ext:{entry.Extension.Id}", full));
                }
            }
            catch (Exception ex)
            {
                _log($"[native-agent-plugin] {entry.Extension.Id} 收集技能目录失败（已隔离）：{ex.Message}");
            }
        }

        return roots;
    }

    private AgentExtensionLoadDiagnostic LoadOneLocked(
        string assemblyPath,
        string packageDir,
        HashSet<string> seenIds)
    {
        var fileName = Path.GetFileName(assemblyPath);
        AgentExtensionLoadContext? context = null;
        try
        {
            context = new AgentExtensionLoadContext(assemblyPath);
            Assembly assembly;
            try
            {
                assembly = context.LoadManagedPlugin(assemblyPath);
            }
            catch (BadImageFormatException)
            {
                context.Unload();
                return new(fileName, "Skipped", PackageDirectory: packageDir, Reason: "不是 .NET 程序集");
            }

            var types = FindExtensionTypes(assembly);
            if (types.Count == 0)
            {
                context.Unload();
                return new(fileName, "Skipped", PackageDirectory: packageDir, Reason: "不含 IDesktopAgentExtension 实现");
            }

            var created = new List<LoadedAgentExtension>();
            var loadedIds = new List<string>();
            foreach (var type in types)
            {
                var ext = (IDesktopAgentExtension)Activator.CreateInstance(type)!;
                if (string.IsNullOrWhiteSpace(ext.Id))
                    throw new InvalidOperationException($"扩展类型 {type.FullName} 的 Id 不能为空。");
                if (!seenIds.Add(ext.Id))
                    throw new InvalidOperationException($"检测到重复的后端扩展 Id：{ext.Id}");

                created.Add(new LoadedAgentExtension(ext, context, fileName, packageDir));
                loadedIds.Add(ext.Id);
                _log($"[native-agent-plugin] 已加载 {ext.Id}（{ext.DisplayName}）← {fileName}");
            }

            _loaded.AddRange(created);
            return new(
                fileName,
                "Loaded",
                ExtensionId: string.Join(", ", loadedIds),
                DisplayName: created[^1].Extension.DisplayName,
                PackageDirectory: packageDir);
        }
        catch (Exception ex)
        {
            try { context?.Unload(); } catch { }
            _log($"[native-agent-plugin] 加载 {fileName} 失败（已隔离）：{ex.Message}");
            return new(fileName, "Failed", PackageDirectory: packageDir, Reason: $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static List<Type> FindExtensionTypes(Assembly assembly)
    {
        Type[] all;
        try
        {
            all = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            // 若同一程序集同时包含依赖 Avalonia 的 IDesktopUiExtension，缺失 UI 依赖的类型会自动被跳过，
            // 仅保留本进程可加载的 IDesktopAgentExtension 类型。
            all = [.. ex.Types.Where(t => t is not null)!];
        }

        return
        [
            .. all.Where(t =>
                typeof(IDesktopAgentExtension).IsAssignableFrom(t)
                && t is { IsAbstract: false, IsInterface: false }
                && t.GetConstructor(Type.EmptyTypes) is not null),
        ];
    }

    private void UnloadAllLocked()
    {
        var weakRefs = InitiateUnloadLocked();
        for (var i = 0; i < 8 && weakRefs.Any(w => w.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (weakRefs.Any(w => w.IsAlive))
                Thread.Sleep(20);
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private WeakReference[] InitiateUnloadLocked()
    {
        var seen = new HashSet<AgentExtensionLoadContext>();
        var weakRefs = new List<WeakReference>();
        foreach (var entry in _loaded)
        {
            if (seen.Add(entry.Context))
            {
                weakRefs.Add(new WeakReference(entry.Context, trackResurrection: true));
                try { entry.Context.Unload(); } catch { }
            }
        }
        _loaded.Clear();
        return weakRefs.ToArray();
    }

    private static string ComputeFingerprint(string root)
    {
        if (!Directory.Exists(root)) return "missing";
        try
        {
            var parts = new List<string>();
            foreach (var dll in Directory.EnumerateFiles(root, "*.dll", SearchOption.TopDirectoryOnly)
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var fi = new FileInfo(dll);
                parts.Add($"dll:{fi.Name}:{fi.Length}:{fi.LastWriteTimeUtc.Ticks}");
            }

            foreach (var subDir in Directory.EnumerateDirectories(root)
                         .Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal))
                         .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var manifest in Directory.EnumerateFiles(subDir, NativeNuGetPluginStore.ManifestFileName, SearchOption.AllDirectories)
                             .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    var fi = new FileInfo(manifest);
                    parts.Add($"pkg:{manifest}:{fi.Length}:{fi.LastWriteTimeUtc.Ticks}");

                    var pkgDir = Path.GetDirectoryName(manifest);
                    if (string.IsNullOrEmpty(pkgDir)) continue;

                    foreach (var pkgDll in Directory.EnumerateFiles(pkgDir, "*.dll", SearchOption.TopDirectoryOnly)
                                 .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    {
                        var dfi = new FileInfo(pkgDll);
                        parts.Add($"pkgdll:{pkgDll}:{dfi.Length}:{dfi.LastWriteTimeUtc.Ticks}");
                    }

                    var skillsDir = Path.Combine(pkgDir, "skills");
                    if (Directory.Exists(skillsDir))
                    {
                        foreach (var skillFile in Directory.EnumerateFiles(skillsDir, "SKILL.md", SearchOption.AllDirectories)
                                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                        {
                            var sfi = new FileInfo(skillFile);
                            parts.Add($"skill:{skillFile}:{sfi.Length}:{sfi.LastWriteTimeUtc.Ticks}");
                        }
                    }
                }
            }
            return string.Join('|', parts);
        }
        catch
        {
            return "error:" + DateTimeOffset.UtcNow.Ticks;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            UnloadAllLocked();
        }
    }
}
