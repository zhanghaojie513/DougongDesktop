using AwA.Arc;
using AwAUI.UI;
using DougongDesktop.AwAFrontend.Extensions;
using DougongDesktop.Ui.Core;

namespace SampleAwAPlugin;

public sealed class SampleExtension : IAwAUiExtension, IContextMenuContributor
{
    public string Id => "sample.inspector";
    public string DisplayName => "目标查看器";
    private readonly State<string> _selection = new("右键选择文件、消息、会话或工作区");

    public IEnumerable<ExtensionPanel> GetPanels()
    {
        yield return new("inspect", "查看器", ReservedSlots.RightDockTabs, Build);
        yield return new("details", "选择详情", ReservedSlots.Main, Build);
        yield return new("overlay", "查看浮层", ReservedSlots.Overlay, Build);
        yield return new("sidebar", "扩展状态", ReservedSlots.Sidebar, _ => new Text("查看器已就绪"));
        yield return new("status", "最近选择", ReservedSlots.Bottom, _ => new Text(_selection.Value));
    }

    private Node Build(PanelContext context) => new Card
    {
        Children = [
            new CardHeader { Children = [new CardTitle { Children = [new Text("目标查看器")] }] },
            new CardContent { Children = [new Text($"{context.Workspace} · {_selection.Value}")] }
        ]
    };

    public IEnumerable<ContextMenuContribution> GetContextMenuContributions()
    {
        yield return new("sample.inspect", ContextMenuSurfaces.Any, "在查看器中标记",
            target => _selection.Value = $"已选择 {target.Surface} · {target.TargetId}",
            IsEnabled: target => target.TargetId is not null);
        const string workspace = ContextMenuSurfaces.SidebarWorkspace;
        yield return new("sample.fields", workspace, "查看目标字段", _ => { }, Order: 200,
            SubItemsProvider: _ =>
            [
                new("sample.name", workspace, "显示名称", t => _selection.Value = t.DisplayText ?? "",
                    IsEnabled: t => !string.IsNullOrEmpty(t.DisplayText)),
                new("sample.role", workspace, "消息角色", t => _selection.Value = t.Role ?? "",
                    IsEnabled: t => t.Role != null),
                new("sample.source", workspace, "来源信息", _ => { }, SubItemsProvider: _ =>
                [
                    new("sample.surface", workspace, "菜单位置", t => _selection.Value = "位置 · " + t.Surface),
                    new("sample.id", workspace, "目标标识", t => _selection.Value = "标识 · " + t.TargetId)
                ])
            ]);
    }
}
