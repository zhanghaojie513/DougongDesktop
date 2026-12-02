using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 侧边栏：工作区导航 + 会话列表 + 设置入口。
/// </summary>
/// <remarks>
/// 用 <see cref="Sidebar"/>（Blocks 包）而不是自己拼列表，理由：
/// 折叠成图标栏、筛选框、选中标记滑动、键盘导航都是现成的，
/// 自建这些要几百行且很难做到同等质感。
/// <para>
/// <b>结构照 dsh</b>：工作区作为 section 头，会话作为其下的 item，
/// 设置固定在 <c>Footer</c>。这样会话多了以后仍能靠筛选框找到。
/// </para>
/// </remarks>
public static class SidebarView
{
    /// <summary>设置项固定用这个 key，便于 SelectKey 分派。</summary>
    public const string SettingsKey = "__settings";

    /// <summary>插件入口（dsh 的"插件"导航项）。</summary>
    public const string PluginsKey = "__plugins";

    /// <summary>自动化任务入口。</summary>
    public const string TasksKey = "__tasks";

    /// <summary>"更多"入口。</summary>
    public const string MoreKey = "__more";

    /// <summary>新建会话动作项。</summary>
    public const string NewSessionKey = "__new";

    /// <summary>
    /// 构建侧边栏。
    /// </summary>
    /// <param name="sessions">真实会话列表；null 表示引擎未连接。</param>
    /// <param name="connectionDetail">未连接时的原因，直接显示给用户。</param>
    /// <param name="selectedKey">当前选中的会话 id。</param>
    /// <param name="onSelect">选中回调（会话 id / __settings / __new）。</param>
    public static Sidebar Build(
        IReadOnlyList<SessionSummary>? sessions,
        string? connectionDetail,
        string? selectedKey,
        Action<string> onSelect) =>
        Build(sessions, connectionDetail, selectedKey, onSelect, workspaceOwner: null);

    /// <summary>
    /// 构建侧边栏（支持 P8d D1 工作区选择器与分组/扁平会话行切换）。
    /// </summary>
    public static Sidebar Build(
        IReadOnlyList<SessionSummary>? sessions,
        string? connectionDetail,
        string? selectedKey,
        Action<string> onSelect,
        WorkspacePickerOwner? workspaceOwner, ContextMenuRegistry? contextMenus = null)
    {
        var sidebar = new Sidebar
        {
            // 对齐 dsh 桌面端：侧栏顶部不常驻独立筛选框，避免挤占「新会话」与导航区节奏（检索走 ⌘K 命令面板）
            IsFilterVisible = false,
            FilterPlaceholder = "筛选会话",
            NoMatchesText = "没有匹配的会话",
            // 折叠入口只在标题栏/topStrip 那一个：dsh 的侧栏里没有自带折叠按钮，
            // 两处都有会让用户以为是两个功能。
            IsCollapseButtonVisible = false,
            SelectedKey = selectedKey,
            // Arc 1.3.2 开放了 ExpandedWidth（不直接设 Width，避免锁死折叠动画）。
            ExpandedWidth = Columns.SidebarDefault,
        };
        DshTheme.Bind(sidebar, Sidebar.BackgroundProperty, () => DshTheme.SidebarFill);

        // 品牌行：dsh 是 52px 高，带负 margin 抵消根 padding 让分隔线通栏。
        var brandLogo = new Image
        {
            Width = 20,
            Height = 20,
            Stretch = Avalonia.Media.Stretch.Uniform,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var brandTitle = new TextBlock
        {
            Text = "DOUGONG",
            FontSize = 13,
            FontWeight = Avalonia.Media.FontWeight.Bold,
            LetterSpacing = 0.5,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var netLabel = new TextBlock
        {
            Text = "NET",
            FontSize = 10,
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
        };
        var netBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 1),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Child = netLabel,
        };
        DshTheme.Bind(brandLogo, () => brandLogo.Source = BrandAssets.Symbol(DshTheme.IsDark));
        DshTheme.Bind(netBadge, Border.BackgroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(netLabel, TextBlock.ForegroundProperty, () => DshTheme.SidebarFill);

        var expandedBrandHeight = OperatingSystem.IsMacOS() ? 36 : Columns.SidebarBrandRowHeight;
        var brandRow = new Border
        {
            Height = expandedBrandHeight,
            Padding = new Thickness(8, 0),
            Child = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Children = { brandLogo, brandTitle, netBadge },
            },
        };

        var newSessionLabel = new TextBlock
        {
            Text = "新会话",
            FontSize = 14,
            FontWeight = Avalonia.Media.FontWeight.Medium,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var newSessionShortcut = new TextBlock
        {
            Text = OperatingSystem.IsMacOS() ? "⌘N" : "Ctrl+N",
            FontSize = 11,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        DshTheme.Bind(newSessionShortcut, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        var (newSessionCard, newSessionContent) = BuildNewSessionCard(onSelect, newSessionLabel, newSessionShortcut);

        // Header = 品牌行 + 新会话卡片（严格对齐 dsh 桌面端：新会话下方不挂工作区下拉条，
        // 工作区切换在空白会话 Hero 中，工作区列表在下方会话分区中展示）。
        var headerStack = new StackPanel
        {
            Children = { brandRow, newSessionCard },
        };

        // 收起态自适应（保留给独立使用 Sidebar.IsCollapsed 的场景）
        const double railColumnWidth = 40;
        void SyncCollapsedHeader()
        {
            var collapsed = sidebar.IsCollapsed;
            brandTitle.IsVisible = !collapsed;
            netBadge.IsVisible = !collapsed;
            newSessionLabel.IsVisible = !collapsed;
            newSessionShortcut.IsVisible = !collapsed;

            brandRow.Width = collapsed ? railColumnWidth : double.NaN;
            brandRow.Height = collapsed ? 36 : expandedBrandHeight;
            brandRow.HorizontalAlignment = collapsed
                ? Avalonia.Layout.HorizontalAlignment.Left
                : Avalonia.Layout.HorizontalAlignment.Stretch;
            brandRow.Margin = collapsed ? new Thickness(0, 0, 0, 4) : default;
            brandRow.Padding = collapsed
                ? new Thickness(0)
                : new Thickness(8, 0);
            if (brandRow.Child is StackPanel bp)
            {
                bp.Spacing = collapsed ? 0 : 6;
                bp.HorizontalAlignment = collapsed
                    ? Avalonia.Layout.HorizontalAlignment.Center
                    : Avalonia.Layout.HorizontalAlignment.Left;
            }

            newSessionContent.ColumnSpacing = collapsed ? 0 : 8;
            newSessionCard.HorizontalAlignment = collapsed
                ? Avalonia.Layout.HorizontalAlignment.Left
                : Avalonia.Layout.HorizontalAlignment.Stretch;
            newSessionCard.HorizontalContentAlignment = collapsed
                ? Avalonia.Layout.HorizontalAlignment.Center
                : Avalonia.Layout.HorizontalAlignment.Stretch;
            newSessionCard.Width = collapsed ? railColumnWidth : double.NaN;
            newSessionCard.Height = Columns.SidebarNewSessionHeight;
            newSessionCard.Padding = collapsed ? new Thickness(0) : new Thickness(10, 0);
            newSessionCard.Margin = collapsed
                ? new Thickness(0, 0, 0, 6)
                : new Thickness(0, 4, 0, 8);
            newSessionCard.CornerRadius = new CornerRadius(collapsed ? Columns.RadiusSm : Columns.RadiusMd);
        }
        sidebar.PropertyChanged += (_, e) =>
        {
            if (e.Property == Sidebar.IsCollapsedProperty)
                SyncCollapsedHeader();
        };
        SyncCollapsedHeader();

        sidebar.Header = headerStack;

        // 底部：设置入口。
        // 注意：Arc.Sidebar.Footer 是通用内容槽，不走 Sections/ItemInvoked；
        // 放 SidebarItem 数据对象会变成点不动的死项，必须放可点击的 Button 并直接回调 onSelect(SettingsKey)。
        var settingsButton = BuildSettingsFooterButton(
            isSelected: string.Equals(selectedKey, SettingsKey, StringComparison.Ordinal),
            onClick: () =>
            {
                sidebar.SelectedKey = null;
                onSelect(SettingsKey);
            });
        sidebar.Footer = settingsButton;

        // 导航项：dsh 有「插件 / 自动化任务 / 更多」三项，在会话列表之前。
        // 它们不是会话，是全局入口，所以单列一个分区。
        var nav = new SidebarSection
        {
            Header = null,          // 无标题：dsh 的这三项直接跟在品牌行下方
            IsCollapsible = false,
        };

        nav.Items.Add(MakeItem(PluginsKey, "插件",
            TKCode.Arc.Icons.Lucide.LucideIconKind.Blocks));
        nav.Items.Add(MakeItem(TasksKey, "自动化任务",
            TKCode.Arc.Icons.Lucide.LucideIconKind.Clock));
        // 「更多」是动作项而非页面，设 IsAction=true：触发 ItemInvoked 但不抢走当前选中态。
        nav.Items.Add(MakeItem(MoreKey, "更多",
            TKCode.Arc.Icons.Lucide.LucideIconKind.LayoutGrid, isAction: true));

        sidebar.Sections.Add(nav);

        AppendSessionSections(sidebar, sessions, connectionDetail, workspaceOwner, contextMenus);

        // 用 Arc 1.3.2 的 ItemInvoked 事件：点击已选中项也会触发，
        // 不再需要手写 RelayCommand 包装 SelectCommand。
        sidebar.ItemInvoked += (_, e) =>
        {
            if (e.Item?.Key is { Length: > 0 } key)
            {
                if (!e.Item.IsAction)
                    settingsButton.Variant = ButtonVariant.Ghost;
                onSelect(key);
            }
        };

        return sidebar;
    }

    private static void AppendSessionSections(
        Sidebar sidebar,
        IReadOnlyList<SessionSummary>? sessions,
        string? connectionDetail,
        WorkspacePickerOwner? workspaceOwner, ContextMenuRegistry? contextMenus = null)
    {
        if (sessions is null)
        {
            var offline = new SidebarSection { Header = "工作区", IsCollapsible = true, IsExpanded = true };
            offline.Items.Add(new SidebarItem
            {
                Key = "__offline",
                Label = connectionDetail ?? "引擎未连接",
                IsEnabled = false,
            });
            sidebar.Sections.Add(offline);
            return;
        }

        if (sessions.Count == 0)
        {
            var empty = new SidebarSection { Header = "工作区", IsCollapsible = true, IsExpanded = true };
            empty.Items.Add(new SidebarItem
            {
                Key = "__empty",
                Label = "还没有会话",
                IsEnabled = false,
            });
            sidebar.Sections.Add(empty);
            return;
        }

        var mode = workspaceOwner?.ListMode ?? SessionListMode.Grouped;
        if (mode == SessionListMode.Flat)
        {
            var flat = new SidebarSection { Header = "全部会话", IsCollapsible = true, IsExpanded = true };
            var multiWorkspace = sessions
                .Select(s => WorkspaceCatalog.NormalizePath(s.Workspace))
                .Where(p => p.Length > 0)
                .Distinct(WorkspaceCatalog.PathComparer)
                .Skip(1)
                .Any();

            foreach (var s in WorkspaceCatalog.FlattenSessions(sessions))
            {
                var title = string.IsNullOrWhiteSpace(s.Title) ? s.Id : s.Title;
                var wsTag = multiWorkspace && !string.IsNullOrWhiteSpace(s.Workspace)
                    ? $"[{WorkspaceCatalog.DisplayNameOf(s.Workspace)}] "
                    : string.Empty;

                flat.Items.Add(new SidebarItem
                {
                    TrailingIcon = SessionMenuAnchor(s, contextMenus),
                    Key = s.Id,
                    Label = $"{wsTag}{title}",
                    Badge = FormatRelative(s.UpdatedAt),
                    IsUnread = s.HasPendingApproval,
                });
            }

            sidebar.Sections.Add(flat);
            return;
        }

        // 分组模式：每个工作区一个可折叠 SidebarSection
        var groups = WorkspaceCatalog.GroupSessions(sessions, workspaceOwner?.ActiveWorkspace);
        foreach (var group in groups)
        {
            var section = new SidebarSection
            {
                Header = group.DisplayName,
                IsCollapsible = true,
                IsExpanded = true,
            };

            foreach (var s in group.Sessions)
            {
                section.Items.Add(new SidebarItem
                {
                    TrailingIcon = SessionMenuAnchor(s, contextMenus),
                    Key = s.Id,
                    Label = string.IsNullOrWhiteSpace(s.Title) ? s.Id : s.Title,
                    Badge = FormatRelative(s.UpdatedAt),
                    IsUnread = s.HasPendingApproval,
                });
            }

            sidebar.Sections.Add(section);
        }
    }

    private static Control? SessionMenuAnchor(SessionSummary session, ContextMenuRegistry? menus)
    {
        if (menus is null) return null;
        // Arc 的 SidebarItem 是数据对象，行控件由模板创建。通过尾部插槽把菜单挂到整行。
        var anchor = new Border { IsVisible = false };
        TemplatedControl? attachedRow = null;
        anchor.AttachedToVisualTree += (_, _) =>
        {
            var row = anchor.FindAncestorOfType<TemplatedControl>();
            if (row is null || ReferenceEquals(row, attachedRow)) return;
            attachedRow = row;
            ContextMenuBuilder.Attach(row, menus, () => new ContextMenuTarget(
                ContextMenuSurfaces.SidebarSession, session.Id, session.Title));
        };
        return anchor;
    }

    private static (TKCode.Arc.Button Button, Grid Content) BuildNewSessionCard(
        Action<string> onSelect, TextBlock label, TextBlock shortcut)
    {
        // 对齐 dsh 桌面端规格：占满侧栏宽，左侧图标 + 文字，右侧快捷键提示
        var icon = new TKCode.Arc.Icons.Lucide.LucideIcon
        {
            Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.CirclePlus,
            Size = 15,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(label, 1);
        Grid.SetColumn(shortcut, 2);
        content.Children.Add(icon);
        content.Children.Add(label);
        content.Children.Add(shortcut);

        var button = new TKCode.Arc.Button
        {
            Content = content,
            Variant = ButtonVariant.Secondary,
            Height = Columns.SidebarNewSessionHeight,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(10, 0),
            Margin = new Thickness(0, 4, 0, 8),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            CornerRadius = new CornerRadius(Columns.RadiusMd),
        };
        AutomationProperties.SetName(button, "新会话");
        ToolTip.SetTip(button, OperatingSystem.IsMacOS() ? "新会话（⌘N）" : "新会话（Ctrl+N）");

        button.Click += (_, _) => onSelect(NewSessionKey);
        return (button, content);
    }

    /// <summary>侧栏底部的「设置」按钮（Arc.Sidebar.Footer 承载真实按钮而非 SidebarItem）。</summary>
    private static TKCode.Arc.Button BuildSettingsFooterButton(bool isSelected, Action onClick)
    {
        var content = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Children =
            {
                new TKCode.Arc.Icons.Lucide.LucideIcon
                {
                    Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.Settings,
                    Size = 16,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                },
                new TextBlock
                {
                    Text = "设置",
                    FontSize = 14,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                },
            },
        };

        var button = new TKCode.Arc.Button
        {
            Content = content,
            Variant = isSelected ? ButtonVariant.Secondary : ButtonVariant.Ghost,
            Height = Columns.SidebarSessionRowHeight,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(10, 0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            CornerRadius = new CornerRadius(Columns.RadiusSm),
        };
        AutomationProperties.SetName(button, "设置");
        ToolTip.SetTip(button, OperatingSystem.IsMacOS() ? "设置（⌘,）" : "设置（Ctrl+,）");

        button.Click += (_, _) =>
        {
            button.Variant = ButtonVariant.Secondary;
            onClick();
        };

        return button;
    }

    /// <summary>造一个侧边栏项。</summary>
    private static SidebarItem MakeItem(
        string key,
        string label,
        TKCode.Arc.Icons.Lucide.LucideIconKind? icon = null,
        bool isAction = false)
    {
        var item = new SidebarItem { Key = key, Label = label, IsAction = isAction };

        // Icon 是 object 类型，可以直接放控件。LucideIcon 是 ArcGlyph 派生，
        // 会跟随前景色与字号——比自己拼 Path 省事且缩放正确。
        if (icon is { } kind)
        {
            item.Icon = new TKCode.Arc.Icons.Lucide.LucideIcon
            {
                Kind = kind,
                Size = 16,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
        }

        return item;
    }

    /// <summary>
    /// 相对时间：dsh 的会话行尾显示"1小时""2小时""9天"这种。
    /// </summary>
    /// <remarks>
    /// <b>为什么不用绝对时间</b>：绝对时间要用户自己算"那是多久前"。
    /// 找回"刚才那个会话"时，相对时间更快。
    /// </remarks>
    private static string? FormatRelative(DateTimeOffset at)
    {
        var span = DateTimeOffset.Now - at;

        if (span < TimeSpan.Zero) return "刚刚";
        if (span.TotalMinutes < 1) return "刚刚";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes}分钟";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours}小时";
        if (span.TotalDays < 30) return $"{(int)span.TotalDays}天";

        return at.ToLocalTime().ToString("MM-dd");
    }
}
