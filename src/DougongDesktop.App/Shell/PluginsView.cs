using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 插件管理页（P8e E1）：主区 <c>plugins</c> 面板的真实实现。
/// </summary>
/// <remarks>
/// <b>复用 Arc <see cref="SettingsPage"/> 骨架</b>：与 <see cref="SettingsView"/> 共享
/// 左导航 + 分区内容 + 窄容器自动折叠的交互语言，独占主区（右栏临时让位），
/// 涵盖三大真实分区：
/// <list type="number">
///   <item>已安装与概览：筛选全部/第三方/内置、实时查看槽位与来源、支持第三方插件热卸载；</item>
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
    private readonly StackPanel _diagnosticsList = new() { Spacing = 0 };
    private readonly ArcButton _browseButton;
    private readonly ArcButton _reloadButton;
    private readonly ArcButton _clearDirectoryButton;

    private bool _updatingFilter;
    private PluginManagerSnapshot? _snapshot;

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

    /// <summary>底层 Arc <see cref="SettingsPage"/>，供无头检查断言结构。</summary>
    public SettingsPage Page => _page;

    /// <summary>筛选分段控件，供无头检查驱动交互。</summary>
    public TKCode.Arc.SegmentedControl FilterPicker => _filterPicker;

    /// <summary>当前筛选范围。</summary>
    public PluginFilterKind CurrentFilter { get; private set; } = PluginFilterKind.All;

    /// <summary>最近一次应用的快照。</summary>
    public PluginManagerSnapshot? Snapshot => _snapshot;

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

        _page = new SettingsPage
        {
            Title = "插件",
            CompactWidth = 640,
            Items =
            {
                BuildOverviewSection(),
                BuildBundlesSection(),
                BuildDirectoryAndDiagnosticsSection(),
            },
        };

        Content = _page;
    }

    /// <summary>用投影快照刷新整页视图。</summary>
    public void Apply(PluginManagerSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _snapshot = snapshot;
        CurrentFilter = snapshot.Filter;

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

        RenderFilteredItems(snapshot);
        RenderBundles(snapshot);
        RenderDirectoryAndDiagnostics(snapshot);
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
            Description = "配置本地 UI 插件目录，查看最近一次扫描的加载、拒绝或失败明细。",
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

    private void RenderFilteredItems(PluginManagerSnapshot snapshot)
    {
        _filteredList.Children.Clear();

        if (snapshot.FilteredItems.Count == 0)
        {
            var emptyText = snapshot.Filter == PluginFilterKind.Installed
                ? "当前未加载第三方 UI 插件。可在「目录与诊断」选择本地插件目录，或设置环境变量 DOUGONG_UI_PLUGINS。"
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
