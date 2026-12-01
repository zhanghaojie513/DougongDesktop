using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using ArcAlert = TKCode.Arc.Alert;
using ArcBadge = TKCode.Arc.Badge;
using ArcButton = TKCode.Arc.Button;
using ArcEmptyState = TKCode.Arc.EmptyState;
using ArcInput = TKCode.Arc.Input;
using ArcSearchField = TKCode.Arc.SearchField;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 插件管理与市场页（P8e E1 + E2 + E3）：主区 <c>plugins</c> 面板的真实实现。
/// </summary>
/// <remarks>
/// <b>复用 Arc <see cref="SettingsPage"/> 骨架</b>：与 <see cref="SettingsView"/> 共享
/// 左导航 + 分区内容 + 窄容器自动折叠的交互语言，独占主区（右栏临时让位），
/// 涵盖四大真实分区：
/// <list type="number">
///   <item>已安装与概览：筛选全部/第三方/内置、实时查看槽位与来源、支持第三方插件热卸载；</item>
///   <item>插件市场（E2 + E3）：检索 NuGet v3 / JSON 索引 / 本地目录源、一键安装/更新/卸载包，以及按包 ID 或本地 <c>.nupkg</c> 直接安装；</item>
///   <item>内置组合包：按槽位职责展示 <see cref="BuiltInModules.All"/> 成员（只读）；</item>
///   <item>目录与诊断：展示生效的插件目录与来源、选择目录/重新扫描/清除目录操作，以及最近一次扫描诊断。</item>
/// </list>
/// </remarks>
public sealed class PluginsView : UserControl
{
    private static readonly (PluginFilterKind Kind, string Value, string Label)[] FilterOptions =
    [
        (PluginFilterKind.All, "all", "全部"),
        (PluginFilterKind.Installed, "installed", "第三方"),
        (PluginFilterKind.BuiltIn, "builtin", "内置"),
    ];

    private readonly SettingsPage _page;
    private readonly TKCode.Arc.SegmentedControl _filterPicker = new();
    private readonly TextBlock _summaryText = Body("—");
    private readonly StackPanel _filteredList = new() { Spacing = 0 };
    private readonly StackPanel _bundlesHost = new() { Spacing = 12 };
    private readonly TextBlock _directoryText = Body("未配置");
    private readonly TextBlock _directorySourceText = Body("未配置");
    private readonly TextBlock _managedPackagesText = Body("0 个");
    private readonly StackPanel _diagnosticsList = new() { Spacing = 0 };
    private readonly ArcButton _browseButton;
    private readonly ArcButton _reloadButton;
    private readonly ArcButton _clearDirectoryButton;

    // ── E2 / E3 插件市场与 NuGet 安装器控件 ─────────────────────────
    private readonly ArcSearchField _marketSearchField;
    private readonly ArcButton _marketSearchButton;
    private readonly ArcInput _feedUrlInput;
    private readonly ArcButton _applyFeedButton;
    private readonly ArcButton _resetFeedButton;
    private readonly ArcAlert _marketAlert;
    private readonly TextBlock _marketMetaText = Body("尚未检索插件市场。点击「搜索」或输入关键词开始浏览。");
    private readonly StackPanel _marketResultsHost = new() { Spacing = 0 };
    private readonly ArcInput _packageIdInput;
    private readonly ArcInput _packageVersionInput;
    private readonly ArcButton _installNuGetButton;
    private readonly ArcButton _installLocalNupkgButton;

    private bool _updatingFilter;
    private PluginManagerSnapshot? _snapshot;
    private IReadOnlyList<InstalledPluginPackage> _installedPackages = [];
    private MarketplaceSearchResult? _lastSearchResult;
    private IReadOnlyList<MarketplaceCatalogItem> _marketplaceItems = [];
    private HashSet<string> _installingPackageIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>用户请求卸载某个已加载第三方插件（参数为插件 Id）。</summary>
    public event Action<string>? UnloadRequested;

    /// <summary>用户点击「选择目录…」。</summary>
    public event Action? BrowseDirectoryRequested;

    /// <summary>用户点击「重新扫描」。</summary>
    public event Action? ReloadRequested;

    /// <summary>用户点击「清除目录」。</summary>
    public event Action? ClearDirectoryRequested;

    /// <summary>筛选范围改变时触发。</summary>
    public event Action<PluginFilterKind>? FilterChanged;

    /// <summary>用户在插件市场发起搜索（参数为关键词）。</summary>
    public event Action<string>? MarketplaceSearchRequested;

    /// <summary>用户更改插件源地址（null 表示恢复默认 nuget.org v3 源）。</summary>
    public event Action<string?>? MarketplaceFeedChanged;

    /// <summary>用户从市场列表点击安装/更新某个条目。</summary>
    public event Action<MarketplacePluginEntry>? MarketplaceInstallRequested;

    /// <summary>用户请求通过 NuGet Flat Container 按包 ID 与可选版本直接安装。</summary>
    public event Action<string, string?>? NuGetPackageInstallRequested;

    /// <summary>用户点击「从本地 .nupkg 安装…」。</summary>
    public event Action? InstallLocalPackageRequested;

    /// <summary>用户请求卸载并移除某个 NuGet 托管插件包（参数为 PackageId）。</summary>
    public event Action<string>? UninstallPackageRequested;

    /// <summary>底层 Arc <see cref="SettingsPage"/>，供无头检查断言结构。</summary>
    public SettingsPage Page => _page;

    /// <summary>筛选分段控件，供无头检查驱动交互。</summary>
    public TKCode.Arc.SegmentedControl FilterPicker => _filterPicker;

    /// <summary>市场搜索框，供无头检查断言与驱动。</summary>
    public ArcSearchField MarketplaceSearchField => _marketSearchField;

    /// <summary>插件源输入框，供无头检查断言与驱动。</summary>
    public ArcInput FeedUrlInput => _feedUrlInput;

    /// <summary>NuGet 包 ID 输入框，供无头检查断言与驱动。</summary>
    public ArcInput PackageIdInput => _packageIdInput;

    /// <summary>NuGet 版本输入框，供无头检查断言与驱动。</summary>
    public ArcInput PackageVersionInput => _packageVersionInput;

    /// <summary>市场状态提示条，供无头检查断言状态展示。</summary>
    public ArcAlert MarketplaceAlert => _marketAlert;

    /// <summary>当前筛选范围。</summary>
    public PluginFilterKind CurrentFilter { get; private set; } = PluginFilterKind.All;

    /// <summary>最近一次应用的管理快照。</summary>
    public PluginManagerSnapshot? Snapshot => _snapshot;

    /// <summary>当前展示的市场条目列表（已合并安装状态）。</summary>
    public IReadOnlyList<MarketplaceCatalogItem> MarketplaceItems => _marketplaceItems;

    public PluginsView()
    {
        foreach (var (_, value, label) in FilterOptions)
        {
            _filterPicker.Items.Add(new TKCode.Arc.SegmentedOption
            {
                Value = value,
                Label = label,
            });
        }
        _filterPicker.SelectedIndex = 0;
        _filterPicker.SelectionChanged += (_, _) =>
        {
            if (_updatingFilter) return;
            var idx = _filterPicker.SelectedIndex;
            if (idx < 0 || idx >= FilterOptions.Length) return;
            ApplyFilterLocally(FilterOptions[idx].Kind);
        };

        _browseButton = new ArcButton
        {
            Content = "选择目录…",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _browseButton.Click += (_, _) => BrowseDirectoryRequested?.Invoke();

        _reloadButton = new ArcButton
        {
            Content = "重新扫描",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _reloadButton.Click += (_, _) => ReloadRequested?.Invoke();

        _clearDirectoryButton = new ArcButton
        {
            Content = "清除目录",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false,
        };
        _clearDirectoryButton.Click += (_, _) => ClearDirectoryRequested?.Invoke();

        // ── E2/E3 控件初始化 ──
        _marketSearchField = new ArcSearchField
        {
            Label = "搜索插件",
            IsLabelVisible = false,
            Placeholder = "输入关键词、标签或 NuGet 包名…",
            ClearText = "清空搜索",
            Size = ControlSize.Small,
            MinWidth = 180,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_filterPicker, "按来源筛选插件");
        _marketSearchField.SearchSubmitted += (_, e) =>
            MarketplaceSearchRequested?.Invoke(e.Query?.Trim() ?? string.Empty);

        _marketSearchButton = new ArcButton
        {
            Content = "搜索",
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _marketSearchButton.Click += (_, _) =>
            MarketplaceSearchRequested?.Invoke(_marketSearchField.Text?.Trim() ?? string.Empty);

        _feedUrlInput = new ArcInput
        {
            Label = "插件源",
            IsLabelVisible = false,
            Placeholder = NuGetPluginInstaller.DefaultServiceIndexUrl,
            Size = ControlSize.Small,
            MinWidth = 180,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _feedUrlInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var raw = _feedUrlInput.Text?.Trim();
                MarketplaceFeedChanged?.Invoke(string.IsNullOrWhiteSpace(raw) ? null : raw);
            }
        };

        _applyFeedButton = new ArcButton
        {
            Content = "应用源",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _applyFeedButton.Click += (_, _) =>
        {
            var raw = _feedUrlInput.Text?.Trim();
            MarketplaceFeedChanged?.Invoke(string.IsNullOrWhiteSpace(raw) ? null : raw);
        };

        _resetFeedButton = new ArcButton
        {
            Content = "默认源",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _resetFeedButton.Click += (_, _) =>
        {
            _feedUrlInput.Text = NuGetPluginInstaller.DefaultServiceIndexUrl;
            MarketplaceFeedChanged?.Invoke(null);
        };

        _marketAlert = new ArcAlert
        {
            IsOpen = false,
            IsDismissible = true,
            Tone = AlertTone.Info,
        };

        _packageIdInput = new ArcInput
        {
            Label = "NuGet 包 ID",
            IsLabelVisible = true,
            Placeholder = "例如 Sample.Dougong.Plugin",
            Size = ControlSize.Small,
            MinWidth = 180,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        _packageIdInput.TextChanged += (_, _) =>
        {
            if (_packageIdInput.IsInvalid)
            {
                _packageIdInput.IsInvalid = false;
                _packageIdInput.ErrorMessage = null;
            }
        };
        _packageIdInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                SubmitDirectNuGetInstall();
            }
        };

        _packageVersionInput = new ArcInput
        {
            Label = "版本号（可选）",
            IsLabelVisible = true,
            Placeholder = "留空自动选最新版",
            Size = ControlSize.Small,
            MinWidth = 130,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        _packageVersionInput.TextChanged += (_, _) =>
        {
            if (_packageVersionInput.IsInvalid)
            {
                _packageVersionInput.IsInvalid = false;
                _packageVersionInput.ErrorMessage = null;
            }
        };
        _packageVersionInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                SubmitDirectNuGetInstall();
            }
        };

        _installNuGetButton = new ArcButton
        {
            Content = "安装 NuGet 包",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        _installNuGetButton.Click += (_, _) => SubmitDirectNuGetInstall();

        _installLocalNupkgButton = new ArcButton
        {
            Content = "从本地 .nupkg 安装…",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _installLocalNupkgButton.Click += (_, _) => InstallLocalPackageRequested?.Invoke();

        _page = new SettingsPage
        {
            Title = "插件",
            CompactWidth = 640,
            Items =
            {
                BuildOverviewSection(),
                BuildMarketplaceSection(),
                BuildBundlesSection(),
                BuildDirectoryAndDiagnosticsSection(),
            },
        };

        RenderMarketplaceResults();
        Content = _page;
    }

    /// <summary>切换到指定分区索引（0=已安装与概览 1=插件市场 2=内置组合包 3=目录与诊断）。</summary>
    public void SelectSection(int index)
    {
        if (index < 0 || index >= _page.Items.Count) return;
        _page.SelectedIndex = index;
    }

    /// <summary>用投影快照刷新已安装/组合包/目录诊断视图，并同步已安装 NuGet 包列表。</summary>
    public void Apply(
        PluginManagerSnapshot snapshot,
        IReadOnlyList<InstalledPluginPackage>? installedPackages = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _snapshot = snapshot;
        CurrentFilter = snapshot.Filter;
        if (installedPackages is not null)
            _installedPackages = installedPackages;

        _updatingFilter = true;
        try
        {
            var idx = Array.FindIndex(FilterOptions, o => o.Kind == snapshot.Filter);
            _filterPicker.SelectedIndex = idx >= 0 ? idx : 0;
        }
        finally
        {
            _updatingFilter = false;
        }

        _summaryText.Text = snapshot.DiagnosticIssueCount > 0
            ? $"第三方 {snapshot.InstalledCount} 个 · 内置 {snapshot.BuiltInCount} 个 · 诊断异常 {snapshot.DiagnosticIssueCount} 条"
            : $"第三方 {snapshot.InstalledCount} 个 · 内置 {snapshot.BuiltInCount} 个";

        _managedPackagesText.Text = _installedPackages.Count == 0
            ? "0 个（通过市场或 NuGet 安装后会落盘在插件目录子文件夹）"
            : $"{_installedPackages.Count} 个（{string.Join("、", _installedPackages.Select(p => $"{p.PackageId} {p.Version}"))}）";

        RenderFilteredItems(snapshot);
        RenderBundles(snapshot);
        RenderDirectoryAndDiagnostics(snapshot);

        // 若市场已有检索结果，同步刷新每条的安装/更新按钮状态
        if (_lastSearchResult is not null)
        {
            _marketplaceItems = PluginMarketplaceClient.ProjectWithInstalledState(
                _lastSearchResult.Entries,
                _installedPackages,
                _installingPackageIds);
            RenderMarketplaceResults();
        }
    }

    /// <summary>回填当前生效的插件源地址。</summary>
    public void SetFeedUrl(string? feedUrl)
    {
        _feedUrlInput.Text = string.IsNullOrWhiteSpace(feedUrl)
            ? NuGetPluginInstaller.DefaultServiceIndexUrl
            : feedUrl.Trim();
    }

    /// <summary>标记市场正在检索或执行安装操作。</summary>
    public void SetMarketplaceLoading(bool isLoading, string? message = null)
    {
        _marketSearchButton.IsEnabled = !isLoading;
        _marketSearchField.IsEnabled = !isLoading;
        _applyFeedButton.IsEnabled = !isLoading;
        _resetFeedButton.IsEnabled = !isLoading;
        if (isLoading)
        {
            _marketMetaText.Text = string.IsNullOrWhiteSpace(message) ? "正在检索插件源…" : message;
        }
    }

    /// <summary>标记本地离线包安装中（防止双击重复解包）。</summary>
    public void SetLocalInstallBusy(bool busy)
    {
        _installLocalNupkgButton.IsEnabled = !busy;
        _installLocalNupkgButton.Content = busy ? "正在安装本地包…" : "从本地 .nupkg 安装…";
    }

    /// <summary>显示市场/安装器的事实性状态提示（成功/信息/警告/错误）。</summary>
    public void SetMarketplaceStatus(AlertTone tone, string title, string message)
    {
        _marketAlert.Tone = tone;
        _marketAlert.Title = title;
        _marketAlert.Content = message;
        _marketAlert.IsOpen = true;
    }

    /// <summary>隐藏市场状态提示条。</summary>
    public void ClearMarketplaceStatus()
    {
        _marketAlert.IsOpen = false;
    }

    /// <summary>标记某个包正在安装中（避免重复点击）。</summary>
    public void SetPackageInstalling(string packageId, bool installing)
    {
        if (string.IsNullOrWhiteSpace(packageId)) return;
        if (installing)
            _installingPackageIds.Add(packageId.Trim());
        else
            _installingPackageIds.Remove(packageId.Trim());

        if (_lastSearchResult is not null)
        {
            _marketplaceItems = PluginMarketplaceClient.ProjectWithInstalledState(
                _lastSearchResult.Entries,
                _installedPackages,
                _installingPackageIds);
            RenderMarketplaceResults();
        }
    }

    /// <summary>把市场搜索结果应用到页面，并与当前已安装 NuGet 包合并状态。</summary>
    public void ApplyMarketplaceResult(
        MarketplaceSearchResult result,
        IReadOnlyList<InstalledPluginPackage>? installedPackages = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        _lastSearchResult = result;
        if (installedPackages is not null)
            _installedPackages = installedPackages;

        SetMarketplaceLoading(false);

        if (!string.IsNullOrWhiteSpace(result.Error))
        {
            _marketplaceItems = [];
            _marketMetaText.Text = $"来源：{result.SourceLabel} · 检索失败";
            SetMarketplaceStatus(AlertTone.Warning, "插件源暂不可用", result.Error);
            RenderMarketplaceResults();
            return;
        }

        _marketplaceItems = PluginMarketplaceClient.ProjectWithInstalledState(
            result.Entries,
            _installedPackages,
            _installingPackageIds);

        var queryPart = string.IsNullOrWhiteSpace(result.Query)
            ? $"默认发现（{PluginMarketplaceClient.DefaultDiscoveryQuery}）"
            : $"关键词「{result.Query}」";
        _marketMetaText.Text = $"来源：{result.SourceLabel} · {queryPart} · 命中 {result.TotalHits} 条（展示 {result.Entries.Count} 条）";
        RenderMarketplaceResults();
    }

    /// <summary>代码切换筛选范围（会同步分段控件并重渲染列表）。</summary>
    public void SelectFilter(PluginFilterKind filter)
    {
        var idx = Array.FindIndex(FilterOptions, o => o.Kind == filter);
        if (idx < 0) return;

        _updatingFilter = true;
        try
        {
            _filterPicker.SelectedIndex = idx;
        }
        finally
        {
            _updatingFilter = false;
        }

        ApplyFilterLocally(filter);
    }

    private void SubmitDirectNuGetInstall()
    {
        var id = _packageIdInput.Text?.Trim() ?? string.Empty;
        var ver = _packageVersionInput.Text?.Trim();
        if (string.IsNullOrWhiteSpace(ver)) ver = null;

        if (!NuGetPluginInstaller.IsValidPackageId(id))
        {
            _packageIdInput.IsInvalid = true;
            _packageIdInput.ErrorMessage = "请输入合法的 NuGet 包 ID（字母/数字开头，仅含字母、数字、点、横线或下划线）。";
            return;
        }

        _packageIdInput.IsInvalid = false;
        _packageIdInput.ErrorMessage = null;

        if (ver is not null && !NuGetPluginInstaller.IsValidVersion(ver))
        {
            _packageVersionInput.IsInvalid = true;
            _packageVersionInput.ErrorMessage = "版本号格式无效，请使用标准 SemVer（如 1.0.0）或留空。";
            return;
        }

        _packageVersionInput.IsInvalid = false;
        _packageVersionInput.ErrorMessage = null;

        NuGetPackageInstallRequested?.Invoke(id, ver);
    }

    private void ApplyFilterLocally(PluginFilterKind filter)
    {
        CurrentFilter = filter;
        if (_snapshot is not null)
        {
            _snapshot = PluginManagerCatalog.WithFilter(_snapshot, filter);
            RenderFilteredItems(_snapshot);
        }

        FilterChanged?.Invoke(filter);
    }

    private SettingsSection BuildOverviewSection() => new()
    {
        Header = "已安装与概览",
        Description = "查看当前生效的第三方 UI 插件与内置模块。第三方插件支持运行时热卸载，卸载后不留 slot 残留。",
        Content = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new SettingsGroup
                {
                    Header = "概览与筛选",
                    Items =
                    {
                        RowWithControl("显示范围", "按来源过滤下方清单", _filterPicker),
                        Row("当前统计", "已加载第三方插件与内置模块计数", _summaryText),
                    },
                },
                new SettingsGroup
                {
                    Header = "插件清单",
                    Description = "第三方插件排在前列；内置模块由应用外壳管理，不可卸载。",
                    Items = { _filteredList },
                },
            },
        },
    };

    private SettingsSection BuildMarketplaceSection()
    {
        var searchControls = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _marketSearchField,
                _marketSearchButton,
            },
        };

        var feedControls = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _feedUrlInput,
                _applyFeedButton,
                _resetFeedButton,
            },
        };

        var directInstallControls = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            ItemSpacing = 8,
            LineSpacing = 6,
            VerticalAlignment = VerticalAlignment.Bottom,
            Children =
            {
                _packageIdInput,
                _packageVersionInput,
                _installNuGetButton,
            },
        };

        return new SettingsSection
        {
            Header = "插件市场",
            Description = "从 NuGet v3、自定义 JSON 索引或本地包目录发现并安装 UI 插件，下载 .nupkg 解包后立即热加载。",
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    _marketAlert,
                    new SettingsGroup
                    {
                        Header = "发现插件",
                        Description = "支持 nuget.org v3、私有 NuGet 源、JSON 市场索引或本地 .nupkg 目录路径。",
                        Items =
                        {
                            RowWithControl("搜索目录", "按包名、标签或描述检索，按回车或点击搜索", searchControls),
                            RowWithControl("插件源", "切换远程源或本地包目录后自动重新检索", feedControls),
                            Row("检索状态", "当前插件源与结果汇总", _marketMetaText),
                        },
                    },
                    new SettingsGroup
                    {
                        Header = "市场结果",
                        Description = "点击「安装」或「更新」会拉取 .nupkg 并解包到插件目录，安装完成后自动加载。",
                        Items = { _marketResultsHost },
                    },
                    new SettingsGroup
                    {
                        Header = "NuGet 直接安装",
                        Description = "直接通过 NuGet v3 Flat Container 按包 ID 下载安装，或选择本地 .nupkg 文件离线安装。",
                        Items =
                        {
                            RowWithControl("按包 ID 安装", "输入完整 NuGet 包 ID，版本留空时自动选最新稳定版", directInstallControls),
                            RowWithControl("本地离线包", "从磁盘选择 .nupkg 文件，防越界解包并立即加载", _installLocalNupkgButton),
                        },
                    },
                },
            },
        };
    }

    private SettingsSection BuildBundlesSection() => new()
    {
        Header = "内置组合包",
        Description = "按槽位职责分组展示 BuiltInModules 清单。第三方插件可通过更低 priority 覆盖非保留槽位。",
        Content = _bundlesHost,
    };

    private SettingsSection BuildDirectoryAndDiagnosticsSection()
    {
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _browseButton,
                _reloadButton,
                _clearDirectoryButton,
            },
        };

        return new SettingsSection
        {
            Header = "目录与诊断",
            Description = "配置本地 UI 插件目录，查看已安装 NuGet 包与最近一次扫描的加载、拒绝或失败明细。",
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new SettingsGroup
                    {
                        Header = "扫描配置",
                        Items =
                        {
                            Row("生效目录", "环境变量 DOUGONG_UI_PLUGINS 优先于本地持久化目录", _directoryText),
                            Row("配置来源", "说明当前生效目录的出处", _directorySourceText),
                            Row("NuGet 托管包", "通过插件市场或 NuGet 安装器落盘管理的包", _managedPackagesText),
                            RowWithControl("目录操作", "选择目录后立即持久化并重新扫描", actions),
                        },
                    },
                    new SettingsGroup
                    {
                        Header = "扫描诊断",
                        Description = "依赖库与非插件 DLL 会自动跳过；仅展示已加载与异常项。",
                        Items = { _diagnosticsList },
                    },
                },
            },
        };
    }

    private void RenderMarketplaceResults()
    {
        _marketResultsHost.Children.Clear();

        if (_marketplaceItems.Count == 0)
        {
            var title = _lastSearchResult is null
                ? "尚未浏览插件市场"
                : !string.IsNullOrWhiteSpace(_lastSearchResult.Error)
                    ? "无法加载插件列表"
                    : "没有找到匹配的插件";
            var description = _lastSearchResult is null
                ? "点击上方「搜索」查询插件源，或直接在下方输入 NuGet 包 ID / 选择本地 .nupkg 安装。"
                : !string.IsNullOrWhiteSpace(_lastSearchResult.Error)
                    ? "请查看上方提示信息，检查源地址后重试，或使用本地 .nupkg 离线安装。"
                    : "可以换一个关键词搜索，或在下方按 NuGet 包 ID 直接安装。";

            _marketResultsHost.Children.Add(new ArcEmptyState
            {
                Title = title,
                Description = description,
                Size = ControlSize.Small,
            });
            return;
        }

        foreach (var item in _marketplaceItems)
        {
            var entry = item.Entry;
            var header = string.Equals(entry.Title, entry.PackageId, StringComparison.OrdinalIgnoreCase)
                ? entry.PackageId
                : $"{entry.Title}（{entry.PackageId}）";

            var metaParts = new List<string> { $"v{entry.Version}", entry.Authors };
            var downloads = PluginMarketplaceClient.FormatDownloads(entry.Downloads);
            if (!string.IsNullOrEmpty(downloads)) metaParts.Add(downloads);
            if (!string.IsNullOrWhiteSpace(entry.SlotHint)) metaParts.Add($"槽位 {entry.SlotHint}");
            if (entry.Tags.Count > 0) metaParts.Add($"标签：{string.Join(", ", entry.Tags.Take(4))}");

            var descLine = string.IsNullOrWhiteSpace(entry.Description)
                ? string.Join(" · ", metaParts)
                : $"{entry.Description}\n{string.Join(" · ", metaParts)}";

            var (badgeText, badgeTone) = item.InstallState switch
            {
                MarketplaceInstallState.Installed => ($"已安装 v{item.InstalledVersion}", BadgeTone.Success),
                MarketplaceInstallState.UpdateAvailable => ($"可更新 {item.InstalledVersion} → {entry.Version}", BadgeTone.Info),
                MarketplaceInstallState.Installing => ("安装中…", BadgeTone.Warning),
                _ => ($"v{entry.Version}", BadgeTone.Neutral),
            };

            var statusBadge = new ArcBadge
            {
                Content = badgeText,
                Tone = badgeTone,
                Size = BadgeSize.Small,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var trailing = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { statusBadge },
            };

            if (item.InstallState == MarketplaceInstallState.Installing)
            {
                trailing.Children.Add(new ArcButton
                {
                    Content = "安装中…",
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    IsEnabled = false,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            else if (item.InstallState == MarketplaceInstallState.Installed)
            {
                var pkgId = entry.PackageId;
                var uninstallBtn = new ArcButton
                {
                    Content = "卸载包",
                    Variant = ButtonVariant.Danger,
                    Size = ControlSize.Small,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                uninstallBtn.Click += (_, _) => UninstallPackageRequested?.Invoke(pkgId);
                trailing.Children.Add(uninstallBtn);
            }
            else
            {
                var captured = entry;
                var actionBtn = new ArcButton
                {
                    Content = item.InstallState == MarketplaceInstallState.UpdateAvailable ? "更新" : "安装",
                    Variant = ButtonVariant.Secondary,
                    Size = ControlSize.Small,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                actionBtn.Click += (_, _) => MarketplaceInstallRequested?.Invoke(captured);
                trailing.Children.Add(actionBtn);
            }

            _marketResultsHost.Children.Add(RowWithControl(header, descLine, trailing));
        }
    }

    private void RenderFilteredItems(PluginManagerSnapshot snapshot)
    {
        _filteredList.Children.Clear();

        if (snapshot.FilteredItems.Count == 0)
        {
            var emptyText = snapshot.Filter == PluginFilterKind.Installed
                ? "当前未加载第三方 UI 插件。可在「插件市场」搜索并安装 NuGet 插件，或在「目录与诊断」选择本地插件目录。"
                : "没有匹配的插件条目。";
            _filteredList.Children.Add(Body(emptyText));
            return;
        }

        foreach (var item in snapshot.FilteredItems)
        {
            var header = string.Equals(item.Name, item.Id, StringComparison.Ordinal)
                ? item.Id
                : $"{item.Name}（{item.Id}）";
            var description = string.IsNullOrWhiteSpace(item.StatusNote)
                ? $"槽位 {item.SlotSummary} · {item.SourceLabel}"
                : $"槽位 {item.SlotSummary} · {item.SourceLabel} · {item.StatusNote}";

            Control trailing;
            if (item.CanUnload)
            {
                var pluginId = item.Id;
                var unloadButton = new ArcButton
                {
                    Content = "卸载",
                    Variant = ButtonVariant.Danger,
                    Size = ControlSize.Small,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                unloadButton.Click += (_, _) => UnloadRequested?.Invoke(pluginId);
                trailing = unloadButton;
            }
            else
            {
                trailing = Body("内置");
            }

            _filteredList.Children.Add(RowWithControl(header, description, trailing));
        }
    }

    private void RenderBundles(PluginManagerSnapshot snapshot)
    {
        _bundlesHost.Children.Clear();

        if (snapshot.BuiltInBundles.Count == 0)
        {
            _bundlesHost.Children.Add(Body("无内置组合包。"));
            return;
        }

        foreach (var bundle in snapshot.BuiltInBundles)
        {
            var group = new SettingsGroup
            {
                Header = $"{bundle.Title}（{bundle.Items.Count}）",
                Description = bundle.Description,
            };

            foreach (var item in bundle.Items)
            {
                var header = string.Equals(item.Name, item.Id, StringComparison.Ordinal)
                    ? item.Id
                    : $"{item.Name}（{item.Id}）";
                var description = string.IsNullOrWhiteSpace(item.StatusNote)
                    ? $"槽位 {item.SlotSummary}"
                    : $"槽位 {item.SlotSummary} · {item.StatusNote}";

                group.Items.Add(Row(header, description, Body(item.SourceLabel)));
            }

            _bundlesHost.Children.Add(group);
        }
    }

    private void RenderDirectoryAndDiagnostics(PluginManagerSnapshot snapshot)
    {
        _directoryText.Text = snapshot.PluginDirectory ?? "未配置";
        _directorySourceText.Text = snapshot.DirectorySource;
        _clearDirectoryButton.IsEnabled = snapshot.PluginDirectory is not null
            && string.Equals(snapshot.DirectorySource, "本地设置", StringComparison.Ordinal);

        _diagnosticsList.Children.Clear();

        if (snapshot.Diagnostics.Count == 0)
        {
            _diagnosticsList.Children.Add(Body(
                "尚无扫描诊断记录。配置插件目录并点击「重新扫描」后，这里会显示每个插件程序集的加载结果。"));
            return;
        }

        foreach (var diag in snapshot.Diagnostics)
        {
            var fileName = Path.GetFileName(diag.AssemblyFile);
            if (string.IsNullOrWhiteSpace(fileName)) fileName = diag.AssemblyFile;

            var statusLabel = PluginManagerCatalog.FormatStatus(diag.Status);
            var header = string.IsNullOrWhiteSpace(diag.DisplayName)
                ? fileName
                : $"{diag.DisplayName}（{fileName}）";

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(diag.ExtensionId))
                parts.Add($"Id: {diag.ExtensionId}");
            if (!string.IsNullOrWhiteSpace(diag.Reason))
                parts.Add(diag.Reason);
            if (diag.AmbiguousTypeNames is { Count: > 0 } types)
                parts.Add($"候选类型：{string.Join(", ", types)}");

            var description = parts.Count > 0 ? string.Join(" · ", parts) : diag.AssemblyFile;
            _diagnosticsList.Children.Add(Row(header, description, Body(statusLabel)));
        }
    }

    private static SettingsRow Row(string header, string description, Control value) => new()
    {
        Header = header,
        Description = description,
        Content = value,
    };

    private static SettingsRow RowWithControl(string header, string description, Control value)
    {
        value.VerticalAlignment = VerticalAlignment.Center;
        return new SettingsRow
        {
            Header = header,
            Description = description,
            Content = value,
        };
    }

    private static TextBlock Body(string text) => new()
    {
        Text = text,
        VerticalAlignment = VerticalAlignment.Center,
        Opacity = 0.75,
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
    };
}
