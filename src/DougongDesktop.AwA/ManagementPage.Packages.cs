using AwAUI.UI;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private object? _nativeOperation;
    private IReadOnlyList<InstalledPluginPackage> _packages = [];
    private IReadOnlyList<MarketplacePluginEntry> _entries = [];

    private void NativePackages(List<Node> content)
    {
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
            content.Add(Note("NativeAOT 桌面端支持 DSH 网页扩展和预编译面板。安装包中的动态 UI DLL 将跳过，后端扩展由独立引擎加载。"));
        PackageSources(content);
        if (Preferences.PluginDirectory is not { } directory)
        {
            content.Add(Note("未配置插件目录"));
            return;
        }
        content.Add(Block("查找原生包", Note("仅安装可信来源的包。JIT 开发宿主可动态加载 AwAUI 扩展。旧版 Avalonia 界面应迁移至 AwAUI 或 DSH WebView。"),
            Field("native-query", "关键词或包 ID"),
            Row(Btn("搜索", SearchPackages, "native-search", true, Busy),
                Btn("选择本地 .nupkg", PickPackage, "native-pick", disabled: Busy))));
        foreach (var entry in _entries)
        {
            var card = Block($"{entry.PackageId}   {entry.Version}", Note(entry.Description), Note(entry.LocalPackagePath ?? entry.SourceUrl),
                Confirm("install/" + entry.PackageId, "安装", () => InstallPackage(entry, directory), subject: entry.PackageId));
            card.Key = "entry:" + entry.PackageId;
            content.Add(card);
        }
        content.Add(Row(Heading($"已加载 UI 扩展 · {Extensions.Loaded.Count}"),
            Btn("重新加载扩展", () => { Extensions.Reload(directory); Refresh(); }, "extensions-reload", disabled: Busy)));
        foreach (var (name, extension) in Extensions.ActiveExtensions)
        {
            var row = Row(Note(name), Btn("卸载扩展", () =>
            {
                Extensions.Unload(extension);
                Status("已卸载扩展，保留安装文件。重新加载后可恢复。");
            }, "extension-unload", disabled: Busy));
            row.Key = "ext:" + name;
            content.Add(row);
        }
        foreach (var issue in Extensions.Diagnostics.Where(x => x.Status != ExtensionLoadStatus.Loaded))
            content.Add(Note($"{issue.AssemblyFile} · {issue.Reason}"));
        content.Add(Heading($"已安装原生包 · {_packages.Count}"));
        foreach (var package in _packages)
        {
            var card = Block($"{package.PackageId}   {package.Version}", Note(package.InstallDirectory),
                Confirm("remove/" + package.PackageId, "卸载", () =>
                    RemovePackage(directory, package.PackageId), danger: true, subject: package.PackageId));
            card.Key = "pkg:" + package.PackageId;
            content.Add(card);
        }
    }

    private void RemovePackage(string directory, string id)
    {
        if (Root?.Host?.Dispatcher is not { } dispatcher) return;
        RunPackageOperation(() =>
        {
            OnDispatcher(dispatcher, () =>
            {
                EnsureActiveDirectory(directory);
                Extensions.ChangePackages(() =>
                {
                    if (!NuGetPluginInstaller.Uninstall(directory, id, Extensions))
                        throw new IOException("卸载失败，请检查目录权限及文件占用");
                });
            });
            return Task.FromResult(NuGetPluginInstaller.ListInstalled(directory));
        }, packages => { _packages = packages; Status("已卸载"); });
    }

    // The installer must finish activation or rollback before its staging directory is released.
    private static void OnDispatcher(AwAUI.Threading.IDispatcher dispatcher, Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.Post(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
        });
        completion.Task.GetAwaiter().GetResult();
    }

    private void DirectoryChanged()
    {
        if (_section != Section.Packages) return;
        if (!Busy) ReadPackages("插件目录已更新");
        else Refresh();
    }

    private void ReadPackages(string message = "") => RunPackageOperation(
        () => Task.FromResult(NuGetPluginInstaller.ListInstalled(Preferences.PluginDirectory)),
        packages => { _packages = packages; Status(message); });

    private void SearchPackages()
    {
        var query = Get("native-query");
        if (!TryPackageFeed(out var feed)) return;
        _entries = [];
        RunPackageOperation(async () =>
        {
            using var client = new PluginMarketplaceClient();
            return await client.SearchAsync(query, feed);
        }, result =>
        {
            _entries = result.Entries;
            Status(result.Error ?? $"找到 {result.TotalHits} 个原生包");
        });
    }

    private async void PickPackage()
    {
        if (Busy || Root?.Platform.Files is not { IsSupported: true } storage || Root.Host?.Dispatcher is not { } dispatcher) return;
        var token = _nativeOperation = new();
        Refresh();
        string? file = null;
        string? error = null;
        try { file = (await storage.OpenFilesAsync(new() { Title = "选择 NuGet 插件包" })).FirstOrDefault()?.Path; }
        catch (Exception ex) { error = ex.Message; }
        dispatcher.Post(() =>
        {
            if (_nativeOperation != token) return;
            _nativeOperation = null;
            if (file is null) { Status(error ?? ""); return; }
            RunPackageOperation(() => Task.FromResult(NuGetPluginInstaller.ReadNuspecMetadataFromFile(file)), meta =>
            {
                if (meta is null) { Status("无法读取包清单"); return; }
                _entries = [new(meta.Id, meta.Version, meta.Title ?? meta.Id, meta.Description ?? "", meta.Authors ?? "",
                    meta.Tags, null, "本地文件", file, LocalPackagePath: file)];
                Status("请核对包名、版本和来源");
            });
        });
    }

    private void EnsureActiveDirectory(string directory)
    {
        if (directory != Preferences.PluginDirectory)
            throw new InvalidOperationException("插件目录已切换，请重新选择插件。");
    }

    private void InstallPackage(MarketplacePluginEntry entry, string directory)
    {
        if (Root?.Host?.Dispatcher is not { } dispatcher) return;
        RunPackageOperation(async () =>
        {
            using var installer = new NuGetPluginInstaller(activate: action => OnDispatcher(dispatcher, () =>
            {
                EnsureActiveDirectory(directory);
                Extensions.ChangePackages(action);
            }));
            var result = entry.LocalPackagePath is { } path
                ? installer.InstallFromNupkgFile(path, directory, loader: Extensions, expectedPackageId: entry.PackageId, expectedVersion: entry.Version)
                : await installer.InstallAsync(entry.PackageId, entry.Version, directory, entry.SourceUrl, loader: Extensions);
            if (!result.Succeeded) throw new IOException(result.Error ?? "安装失败");
            return NuGetPluginInstaller.ListInstalled(directory);
        }, packages => { _packages = packages; _entries = []; Status("已安装"); });
    }

    private async void RunPackageOperation<T>(Func<Task<T>> work, Action<T> apply)
    {
        if (Busy || Root?.Host?.Dispatcher is not { } dispatcher) return;
        var token = _nativeOperation = new();
        _confirmDialog = null;
        Progress("正在处理…");
        try
        {
            var result = await Task.Run(work).ConfigureAwait(false);
            dispatcher.Post(() =>
            {
                if (_nativeOperation != token) return;
                _nativeOperation = null;
                apply(result);
            });
        }
        catch (Exception ex)
        {
            dispatcher.Post(() =>
            {
                if (_nativeOperation != token) return;
                _nativeOperation = null;
                Status(ex.Message);
            });
        }
    }
}
