using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DougongDesktop.Ui.Core;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 工作区选择器工厂（对照 dsh 0.2.2-rc.3 <c>WorkspacePickerFactory</c> / <c>WorkspacePicker.tsx</c>）。
/// </summary>
/// <remarks>
/// <b>两个表面（空白会话 Hero / 新会话与侧栏）共用同一份 <see cref="WorkspacePickerOwner"/></b>，
/// 避免两处各自存状态产生分叉。菜单使用与模式/权限/模型统一的 <see cref="DshPopupSurface"/>
/// 不透明卡片：多工作区时带顶置搜索框、最多 6 行可视滚动区、同名目录路径后缀消歧、底部固定分隔线与
/// 「+ 添加工作区…」入口；当列表已就绪且没有可用工作区时，点击直接进入目录选择流。
/// </remarks>
public static class WorkspacePickerFactory
{
    public static WorkspacePickerControl Create(
        WorkspacePickerOwner owner,
        WorkspacePickerSurface surface) => new(owner, surface);
}

/// <summary>单个工作区选择器触发控件（由 <see cref="WorkspacePickerFactory"/> 创建）。</summary>
public sealed class WorkspacePickerControl : UserControl
{
    private const int VisibleWorkspaceRows = 6;
    private const double WorkspaceRowHeight = 34;

    private readonly WorkspacePickerOwner _owner;
    private readonly WorkspacePickerSurface _surface;
    private readonly ArcButton _button;
    private readonly TextBlock _label;
    private readonly Action _weakHandler;
    private Flyout? _activeFlyout;

    public WorkspacePickerControl(WorkspacePickerOwner owner, WorkspacePickerSurface surface)
    {
        _owner = owner;
        _surface = surface;

        var isHero = surface == WorkspacePickerSurface.EmptyHero;

        // 对齐 DSH HeroShell.module.css:152-200：Hero 表面为无底色 Ghost chip（min-height 28, px 8, radius 6, 13px wt500）
        _label = new TextBlock
        {
            Text = owner.ActiveDisplayName,
            FontSize = isHero ? 13 : 12,
            FontWeight = isHero ? FontWeight.Medium : FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = isHero ? 320 : double.PositiveInfinity,
        };
        DshTheme.Bind(_label, TextBlock.ForegroundProperty, () =>
            isHero ? DshTheme.LabelPrimary : DshTheme.LabelSecondary);

        var folderIcon = new LucideIcon
        {
            Kind = isHero ? LucideIconKind.Folder : LucideIconKind.FolderOpen,
            Size = isHero ? 15 : 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(folderIcon, LucideIcon.ForegroundProperty, () =>
            isHero ? DshTheme.LabelPrimary : DshTheme.LabelSecondary);

        var chevronIcon = new LucideIcon
        {
            Kind = LucideIconKind.ChevronDown,
            Size = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(chevronIcon, LucideIcon.ForegroundProperty, () =>
            isHero ? DshTheme.LabelTertiary : DshTheme.LabelSecondary);

        var contentGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(folderIcon, 0);
        Grid.SetColumn(_label, 1);
        Grid.SetColumn(chevronIcon, 2);
        contentGrid.Children.Add(folderIcon);
        contentGrid.Children.Add(_label);
        contentGrid.Children.Add(chevronIcon);

        _button = new ArcButton
        {
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            MinWidth = 0,
            MinHeight = 0,
            Height = isHero ? 28 : Columns.SidebarControlRowHeight,
            HorizontalAlignment = isHero
                ? HorizontalAlignment.Left
                : HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(Columns.RadiusSm),
            Padding = new Thickness(8, 0),
            Content = contentGrid,
        };
        if (!isHero)
            DshPopupSurface.ApplyStretchButtonChrome(_button);
        AutomationProperties.SetAutomationId(_button, "DshWorkspacePickerTrigger");

        _button.Click += (_, _) => Activate();

        Content = _button;

        // 使用弱引用回调：既支持无头测试在不挂视觉树时同步刷新 LabelText，又不让孤立控件常驻内存
        var weakSelf = new WeakReference<WorkspacePickerControl>(this);
        Action? handler = null;
        handler = () =>
        {
            if (weakSelf.TryGetTarget(out var self))
                self.RefreshFromOwner();
            else if (handler is not null)
                owner.StateChanged -= handler;
        };
        _weakHandler = handler;

        _owner.StateChanged += _weakHandler;
        DetachedFromVisualTree += (_, _) =>
        {
            _activeFlyout?.Hide();
            _activeFlyout = null;
            _owner.StateChanged -= _weakHandler;
        };
        AttachedToVisualTree += (_, _) =>
        {
            _owner.StateChanged -= _weakHandler;
            _owner.StateChanged += _weakHandler;
            RefreshFromOwner();
        };

        RefreshFromOwner();
    }

    /// <summary>所属界面表面（EmptyHero / NewSession）。</summary>
    public WorkspacePickerSurface Surface => _surface;

    /// <summary>触发按钮（无头自检用）。</summary>
    public ArcButton TriggerButton => _button;

    /// <summary>当前显示的标签文本。</summary>
    public string LabelText => _label.Text ?? string.Empty;

    /// <summary>当前锚点是否有效（已附着视觉树且处于可视化宿主内）。</summary>
    public bool HasAnchor => TopLevel.GetTopLevel(_button) is not null;

    /// <summary>执行一次触发裁决（点击按钮或测试驱动）。</summary>
    public WorkspacePickerOpenAction Activate(bool? forceAnchor = null)
    {
        var hasAnchor = forceAnchor ?? HasAnchor;
        var action = _owner.TriggerPicker(_surface, hasAnchor);
        if (action == WorkspacePickerOpenAction.OpenMenu && HasAnchor)
            ShowMenu();

        return action;
    }

    private void ShowMenu()
    {
        _activeFlyout?.Hide();
        Flyout? flyout = null;
        var content = BuildMenuContent(closeMenu: () => flyout?.Hide());
        flyout = DshPopupSurface.CreateFlyout(content, PlacementMode.BottomEdgeAlignedLeft);
        _activeFlyout = flyout;
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeFlyout, flyout))
                _activeFlyout = null;
        };
        flyout.ShowAt(_button);
    }

    /// <summary>
    /// 构建 DSH 风格的工作区选择弹出菜单（对齐 <c>ui-workspace/WorkspacePicker.tsx:84-242</c>）：
    /// 多工作区顶置搜索框 + 最多 6 行可视滚动列表（同名目录附最短路径消歧后缀）+ 固定底部「+ 添加工作区…」。
    /// </summary>
    public Control BuildMenuContent(Action closeMenu)
    {
        var entries = _owner.Entries;
        var hasEntries = entries.Count > 0;
        var showSearch = entries.Count > 1;
        var suffixes = ComputeDistinguishingPathSuffixes(entries);

        var root = new StackPanel
        {
            Spacing = 2,
            MinWidth = 240,
            MaxWidth = 340,
        };

        var rowsPanel = new StackPanel { Spacing = 2 };

        void RenderRows(string query)
        {
            rowsPanel.Children.Clear();
            var q = query.Trim();
            var filtered = string.IsNullOrEmpty(q)
                ? entries
                : entries.Where(e =>
                    e.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || e.Path.Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray();

            if (filtered.Count == 0)
            {
                var emptyText = new TextBlock
                {
                    Text = !hasEntries && !_owner.IsReady ? "正在加载工作区…" : "未找到匹配的工作区",
                    FontSize = 12,
                    Margin = new Thickness(10, 8),
                };
                DshTheme.Bind(emptyText, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                rowsPanel.Children.Add(emptyText);
                return;
            }

            foreach (var entry in filtered)
            {
                suffixes.TryGetValue(entry.Path, out var suffix);
                rowsPanel.Children.Add(BuildWorkspaceRow(entry, suffix, closeMenu));
            }
        }

        if (showSearch)
        {
            var searchBox = new TextBox
            {
                PlaceholderText = "搜索工作区",
                FontSize = 12.5,
                MinHeight = 30,
                Height = 30,
                Padding = new Thickness(8, 4),
                Margin = new Thickness(2, 2, 2, 4),
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
            };
            DshTheme.Bind(searchBox, TextBox.BackgroundProperty, () => DshTheme.PageBackground);
            DshTheme.Bind(searchBox, TextBox.BorderBrushProperty, () => DshTheme.BorderL3);
            DshTheme.Bind(searchBox, TextBox.ForegroundProperty, () => DshTheme.LabelPrimary);
            AutomationProperties.SetAutomationId(searchBox, "DshWorkspaceSearchInput");
            AutomationProperties.SetName(searchBox, "搜索工作区");
            searchBox.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty)
                    RenderRows(searchBox.Text ?? string.Empty);
            };
            root.Children.Add(searchBox);
        }

        if (hasEntries || !_owner.IsReady)
        {
            RenderRows(string.Empty);

            var scroll = new ScrollViewer
            {
                MaxHeight = VisibleWorkspaceRows * (WorkspaceRowHeight + 2),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = rowsPanel,
            };
            root.Children.Add(scroll);

            var divider = new Border
            {
                Height = 1,
                Margin = new Thickness(6, 4),
            };
            DshTheme.Bind(divider, Border.BackgroundProperty, () => DshTheme.BorderL3);
            root.Children.Add(divider);
        }

        root.Children.Add(BuildAddWorkspaceRow(closeMenu));
        return root;
    }

    private Control BuildWorkspaceRow(WorkspaceEntry entry, string? pathSuffix, Action closeMenu)
    {
        var folderIcon = new LucideIcon
        {
            Kind = LucideIconKind.Folder,
            Size = 15,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(folderIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

        Control labelControl;
        if (string.IsNullOrEmpty(pathSuffix))
        {
            var titleBlock = new TextBlock
            {
                Text = entry.DisplayName,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(titleBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
            labelControl = titleBlock;
        }
        else
        {
            // 对齐 DSH WorkspacePicker.module.css:25-41：同名工作区标题优先收缩，消歧路径后缀保持可见
            var titleBlock = new TextBlock
            {
                Text = entry.DisplayName,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(titleBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

            var suffixBlock = new TextBlock
            {
                Text = pathSuffix,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 170,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(suffixBlock, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var disambigGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(titleBlock, 0);
            Grid.SetColumn(suffixBlock, 1);
            disambigGrid.Children.Add(titleBlock);
            disambigGrid.Children.Add(suffixBlock);
            labelControl = disambigGrid;
        }

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(folderIcon, 0);
        Grid.SetColumn(labelControl, 1);
        rowGrid.Children.Add(folderIcon);
        rowGrid.Children.Add(labelControl);

        if (entry.IsCurrent)
        {
            var check = new LucideIcon
            {
                Kind = LucideIconKind.Check,
                Size = 14,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DshTheme.Bind(check, LucideIcon.ForegroundProperty, () => DshTheme.LabelPrimary);
            Grid.SetColumn(check, 2);
            rowGrid.Children.Add(check);
        }

        var btn = DshPopupSurface.CreateMenuItem(
            content: rowGrid,
            minHeight: WorkspaceRowHeight,
            padding: new Thickness(8, 5));
        AutomationProperties.SetAutomationId(btn, $"DshWorkspaceOption:{entry.Path}");
        var targetPath = entry.Path;
        btn.Click += (_, _) =>
        {
            closeMenu();
            _owner.SelectWorkspace(targetPath);
        };
        return btn;
    }

    private Control BuildAddWorkspaceRow(Action closeMenu)
    {
        var plusIcon = new LucideIcon
        {
            Kind = LucideIconKind.Plus,
            Size = 15,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(plusIcon, LucideIcon.ForegroundProperty, () => DshTheme.LabelSecondary);

        var addLabel = new TextBlock
        {
            Text = "添加工作区…",
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(addLabel, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { plusIcon, addLabel },
        };
        var btn = DshPopupSurface.CreateMenuItem(
            content: row,
            minHeight: WorkspaceRowHeight,
            padding: new Thickness(8, 5));
        AutomationProperties.SetAutomationId(btn, "DshWorkspaceAddAction");
        btn.Click += (_, _) =>
        {
            closeMenu();
            _owner.RequestDirectoryFlow(_surface);
        };
        return btn;
    }

    /// <summary>
    /// 移植自 DSH <c>ui-workspace/src/client/path-suffix.ts</c>：
    /// 仅为同名工作区计算最短可区分尾部路径段，唯一名称不加后缀。
    /// </summary>
    internal static IReadOnlyDictionary<string, string> ComputeDistinguishingPathSuffixes(
        IReadOnlyList<WorkspaceEntry> entries)
    {
        var result = new Dictionary<string, string>(WorkspaceCatalog.PathComparer);
        if (entries.Count < 2) return result;

        var parsed = entries.Select(e => (Entry: e, Parts: SplitPreservingSeparators(e.Path))).ToArray();
        static string TailSuffix(string[] parts, int segmentCount)
        {
            var take = Math.Min(parts.Length, 2 * segmentCount - 1);
            return string.Concat(parts[^take..]);
        }

        foreach (var row in parsed)
        {
            var peers = parsed
                .Where(other => !ReferenceEquals(other.Entry, row.Entry)
                    && string.Equals(other.Entry.DisplayName, row.Entry.DisplayName, StringComparison.Ordinal))
                .ToArray();
            if (peers.Length == 0) continue;

            var count = 1;
            while (2 * count - 1 < row.Parts.Length)
            {
                var candidate = TailSuffix(row.Parts, count);
                if (candidate.Length > 0
                    && !peers.Any(p => string.Equals(TailSuffix(p.Parts, count), candidate, StringComparison.Ordinal)))
                {
                    break;
                }
                count++;
            }

            result[row.Entry.Path] = TailSuffix(row.Parts, count);
        }

        return result;
    }

    private static string[] SplitPreservingSeparators(string path)
    {
        var parts = new List<string>();
        var start = 0;
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] is '/' or '\\')
            {
                parts.Add(path[start..i]);
                parts.Add(path[i].ToString());
                start = i + 1;
            }
        }
        parts.Add(path[start..]);
        return [.. parts];
    }

    private void RefreshFromOwner()
    {
        _label.Text = _owner.ActiveDisplayName;
        AutomationProperties.SetName(_button, $"选择工作区：{_owner.ActiveDisplayName}");
    }
}
