using Avalonia.Controls;
using DougongDesktop.Ui.Core;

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

    /// <summary>按指定上下文目标重新填充菜单项，返回可见条目总数（分组间自动插 <see cref="Separator"/>）。</summary>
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
                var contribution = resolved.Contribution;
                var item = new MenuItem
                {
                    Header = contribution.Label,
                    IsEnabled = resolved.Enabled,
                    Tag = contribution.Id,
                };
                if (contribution.IsDanger && resolved.Enabled)
                    DshTheme.Bind(item, MenuItem.ForegroundProperty, () => DshTheme.Danger);

                item.Click += (_, _) => ContextMenuRegistry.ExecuteSafely(contribution, target, onError);
                menu.Items.Add(item);
                total++;
            }
        }

        return total;
    }
}
