using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.App.Services;
using DougongDesktop.Ui.Core;
using TKCode.Arc.Icons.Lucide;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 将 <see cref="ContextMenuRegistry"/> 绑定到任意 Avalonia 控件的右键菜单构建器（P8e E8）。
/// </summary>
/// <remarks>
/// <b>每次打开时按最新注册表动态构建</b>：第三方插件热加载或热卸载后无需重建宿主控件，
/// 下一次右键即可立刻反映新增项或移除项；无可见项时自动取消弹出，避免出现空白小框。
/// </remarks>
public static class ContextMenuBuilder
{
    /// <summary>为宿主控件挂接动态右键菜单。</summary>
    public static ContextMenu Attach(
        Control host,
        ContextMenuRegistry registry,
        Func<ContextMenuTarget> targetFactory,
        Action<string, Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(targetFactory);

        var menu = new ContextMenu();
        menu.Opening += (_, e) =>
        {
            ContextMenuTarget target;
            try
            {
                target = targetFactory();
            }
            catch (Exception ex)
            {
                onError?.Invoke("context-menu.target", ex);
                e.Cancel = true;
                return;
            }

            var count = Rebuild(menu, registry, target, onError);
            if (count == 0)
                e.Cancel = true;
        };

        host.ContextMenu = menu;
        return menu;
    }

    /// <summary>将注册表声明的语义图标键映射为 DSH 对齐的 <see cref="LucideIconKind"/>。</summary>
    public static LucideIconKind? ResolveIconKind(string? iconKey) => iconKey?.Trim().ToLowerInvariant() switch
    {
        "pin" => LucideIconKind.Pin,
        "unpin" => LucideIconKind.PinOff,
        "rename" => LucideIconKind.Pencil,
        "fork" => LucideIconKind.GitBranch,
        "copy" => LucideIconKind.Copy,
        "archive" => LucideIconKind.Archive,
        "unarchive" => LucideIconKind.ArchiveRestore,
        "reveal" => LucideIconKind.FolderOpen,
        "delete" or "trash" => LucideIconKind.Trash2,
        "new-session" => LucideIconKind.SquarePen,
        "open-in-app" => LucideIconKind.ArrowUpRight,
        _ => null,
    };

    /// <summary>若 <paramref name="iconKey"/> 为 <c>app:&lt;id&gt;</c>，返回已缓存的本地应用图标。</summary>
    public static IImage? ResolveAppIcon(string? iconKey)
    {
        if (string.IsNullOrWhiteSpace(iconKey) || !iconKey.StartsWith("app:", StringComparison.OrdinalIgnoreCase))
            return null;
        var appId = iconKey["app:".Length..];
        if (string.IsNullOrWhiteSpace(appId)) return null;
        return OpenInAppService.DetectInstalledTargets()
            .FirstOrDefault(t => string.Equals(t.Id, appId, StringComparison.OrdinalIgnoreCase))
            ?.Icon;
    }

    private static object? BuildIconControl(string? iconKey, bool isDanger, bool isEnabled)
    {
        if (ResolveAppIcon(iconKey) is { } appImage)
        {
            return new Image
            {
                Source = appImage,
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
        }

        var iconKind = ResolveIconKind(iconKey)
            ?? (iconKey?.StartsWith("app:", StringComparison.OrdinalIgnoreCase) == true
                ? LucideIconKind.ArrowUpRight
                : (LucideIconKind?)null);
        if (iconKind is not { } kind)
            return null;

        var icon = new LucideIcon
        {
            Kind = kind,
            Size = 14,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        DshTheme.Bind(icon, LucideIcon.ForegroundProperty, () =>
            isDanger && isEnabled ? DshTheme.Danger : DshTheme.LabelSecondary);
        return icon;
    }

    /// <summary>按指定上下文目标重新填充菜单项，返回可见条目总数（分组间自动插 <see cref="Separator"/>，支持快捷键提示与级联子菜单）。</summary>
    public static int Rebuild(
        ContextMenu menu,
        ContextMenuRegistry registry,
        ContextMenuTarget target,
        Action<string, Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(target);

        menu.Items.Clear();

        var groups = registry.ResolveGroups(target, onError);
        var total = 0;

        for (var g = 0; g < groups.Count; g++)
        {
            if (g > 0)
                menu.Items.Add(new Separator());

            foreach (var resolved in groups[g])
            {
                var item = BuildMenuItem(resolved.Contribution, resolved.Enabled, target, onError);
                menu.Items.Add(item);
                total++;
            }
        }

        return total;
    }

    private static MenuItem BuildMenuItem(
        ContextMenuContribution contribution,
        bool isEnabled,
        ContextMenuTarget target,
        Action<string, Exception>? onError)
    {
        var isDanger = contribution.IsDanger || string.Equals(contribution.Group, "danger", StringComparison.OrdinalIgnoreCase);
        var item = new MenuItem
        {
            Header = contribution.Label,
            Icon = BuildIconControl(contribution.IconKey, isDanger, isEnabled),
            IsEnabled = isEnabled,
            Tag = contribution.Id,
        };
        if (!string.IsNullOrWhiteSpace(contribution.ShortcutText))
            DshPopupSurface.SetShortcutHint(item, contribution.ShortcutText);
        if (isDanger && isEnabled)
            DshTheme.Bind(item, MenuItem.ForegroundProperty, () => DshTheme.Danger);

        IReadOnlyList<ContextMenuContribution>? subContributions = null;
        if (contribution.SubItemsProvider is not null)
        {
            try
            {
                subContributions = contribution.SubItemsProvider(target);
            }
            catch (Exception ex)
            {
                onError?.Invoke(contribution.Id, ex);
            }
        }

        if (subContributions is { Count: > 0 })
        {
            foreach (var sub in subContributions)
            {
                var subEnabled = true;
                if (sub.IsEnabled is not null)
                {
                    try { subEnabled = sub.IsEnabled(target); }
                    catch (Exception ex) { onError?.Invoke(sub.Id, ex); subEnabled = false; }
                }
                item.Items.Add(BuildMenuItem(sub, isEnabled && subEnabled, target, onError));
            }
        }
        else
        {
            item.Click += (_, _) => ContextMenuRegistry.ExecuteSafely(contribution, target, onError);
        }

        return item;
    }
}
